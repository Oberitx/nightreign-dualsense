namespace NightreignDualSense.Telemetry;

internal enum Evidence { StaticCandidate, Fixture, Unknown }
internal sealed record ResourceReading(int Current, int EffectiveMax, int NativeReference);
internal sealed record VitalsReading(Evidence Evidence, ResourceReading Hp, ResourceReading Fp, ResourceReading Stamina);
internal sealed record RequestReading(Evidence Evidence, string? PrimaryMaskHex, uint? RawStatus, string? Reason);
internal sealed record ActionReading(Evidence Evidence, bool? Requested, bool? Active, string? Reason);
internal sealed record ActionsReading(RequestReading RawRequests, ActionReading Bow, ActionReading Guard,
    ActionReading Roll, ActionReading Drink);
internal sealed record GameReading(VitalsReading Vitals, EquipmentReading Equipment, ActionsReading Actions,
    ActionCandidatesReading? ActionCandidates = null);
internal sealed record ChangeReading(string Field, object? Before, object? After, Evidence Evidence);
internal sealed record SampleReading(GameReading? Values, IReadOnlyList<ChangeReading> Changes, TelemetryIssue Issue,
    int Epoch, bool Terminal, MappedDetails? Details = null);
internal sealed record SamplerBinding(TelemetryIssue Issue, GameSampler? Sampler = null, MappedDetails? Details = null);

internal sealed class MemoryView(ITelemetryTarget target, ulong imageBase, uint imageSize)
{
    private const ulong MinUser = 0x10000;
    private const ulong UserEnd = 0x0000800000000000;
    private const uint MaxFieldOffset = 0x100000;

    public static bool Range(ulong address, ulong size) => address is >= MinUser and < UserEnd && size > 0 && size <= UserEnd - address;

    public static bool TryField(ulong owner, uint offset, int size, uint alignment, out ulong address)
    {
        address = 0;
        if (size <= 0 || alignment is not (4 or 8) || offset > MaxFieldOffset || !Range(owner, 1) || offset >= UserEnd - owner)
            return false;
        address = owner + offset;
        return address % alignment == 0 && Range(address, (uint)size);
    }

    public MemoryRead ReadImage(uint rva, Span<byte> destination) =>
        rva < imageSize && destination.Length <= imageSize - rva && imageBase <= ulong.MaxValue - rva
            ? ReadAddress(imageBase + rva, destination) : new(MemoryReadStatus.OutOfRange);

    public TelemetryIssue Field(ulong owner, uint offset, Span<byte> destination, uint alignment, uint ownerAlignment = 8) =>
        !IsHeapPointer(owner, ownerAlignment) || !TryField(owner, offset, destination.Length, alignment, out ulong address)
        || !OutsideImage(address, (uint)destination.Length)
            ? TelemetryIssue.InvalidPointer : ReadAddress(address, destination).Complete ? TelemetryIssue.None : TelemetryIssue.MemoryReadFailed;

    private bool IsHeapPointer(ulong value, uint alignment) =>
        alignment is 4 or 8 && Range(value, alignment) && value % alignment == 0 && OutsideImage(value, alignment);

    private bool OutsideImage(ulong address, uint size) => address + size <= imageBase || address >= imageBase + imageSize;

    public bool BoundedObject(ulong address, uint size) => address % 8 == 0 && Range(address, size) && OutsideImage(address, size);

    public TelemetryIssue CalibrationBytes(ulong owner, uint objectSize, uint offset, Span<byte> destination)
    {
        if (destination.Length is < 1 or > 4 || !BoundedObject(owner, objectSize)
            || offset > objectSize || (uint)destination.Length > objectSize - offset)
            return TelemetryIssue.InvalidPointer;
        return ReadAddress(owner + offset, destination).Complete ? TelemetryIssue.None : TelemetryIssue.MemoryReadFailed;
    }

    public TelemetryIssue HeapPointer(ulong owner, uint offset, out ulong pointer, uint pointeeAlignment = 8)
    {
        pointer = 0;
        Span<byte> value = stackalloc byte[8];
        var read = Field(owner, offset, value, 8);
        if (read != TelemetryIssue.None)
            return read;
        pointer = Le.U64(value, 0);
        return pointer == 0 || IsHeapPointer(pointer, pointeeAlignment) ? TelemetryIssue.None : TelemetryIssue.InvalidPointer;
    }

    public TelemetryIssue ObjectType(ulong instance, VtableDefinition type)
    {
        Span<byte> value = stackalloc byte[8];
        var read = Field(instance, 0, value, 8);
        if (read != TelemetryIssue.None)
            return read;
        return Le.U64(value, 0) == imageBase + type.Rva ? TelemetryIssue.None : TelemetryIssue.ObjectTypeMismatch;
    }

    public bool ExternalRange(ulong address, uint size) => Range(address, size) && OutsideImage(address, size);

    public bool ReadExternal(ulong address, Span<byte> bytes) =>
        ReadExternalDetailed(address, bytes, out _, out _);

    public bool ReadExternalDetailed(ulong address, Span<byte> destination, out MemoryRead failure, out int failedOffset)
    {
        failedOffset = 0;
        failure = new(MemoryReadStatus.OutOfRange);
        if (!destination.IsEmpty && !ExternalRange(address, (uint)destination.Length))
            return false;

        for (int offset = 0; offset < destination.Length;)
        {
            int chunk = Math.Min(PeImage.MaxHeaderSize, destination.Length - offset);
            var read = ReadAddress(address + (ulong)offset, destination.Slice(offset, chunk));
            if (!read.Complete)
            {
                failure = read;
                failedOffset = offset;
                return false;
            }
            offset += chunk;
        }
        failure = new(MemoryReadStatus.Complete, (ulong)destination.Length);
        return true;
    }

    public TelemetryIssue ReadOwnedModule(ulong bag, uint slot, ulong player, uint ownerOffset,
        VtableDefinition table, out ulong module)
    {
        module = 0;
        if (bag == 0 || slot >= 64)
            return TelemetryIssue.InvalidSlot;
        var issue = HeapPointer(bag, slot * 8, out module);
        if (issue != TelemetryIssue.None || module == 0)
            return issue == TelemetryIssue.None ? TelemetryIssue.InvalidSlot : issue;
        issue = ObjectType(module, table);
        if (issue != TelemetryIssue.None)
            return issue;
        issue = HeapPointer(module, ownerOffset, out ulong owner);
        return issue == TelemetryIssue.None && owner != player ? TelemetryIssue.InvalidSlot : issue;
    }

    private MemoryRead ReadAddress(ulong address, Span<byte> destination)
    {
        if (!Range(address, (uint)destination.Length))
            return new(MemoryReadStatus.OutOfRange);
        var read = target.Read(address, destination);
        return read.Complete && read.Count != (uint)destination.Length
            ? new(MemoryReadStatus.ByteCountMismatch, read.Count) : read;
    }
}

internal sealed class GameSampler
{
    private static readonly ActionReading UnknownAction = new(Evidence.Unknown, null, null, "namedActionMappingUnverified");
    private readonly MappedGame mapped;
    private readonly MemoryView memory;
    private readonly TelemetryLayout layout;
    private readonly Evidence grade;
    private readonly WeaponClassReader? weaponClasses;
    private readonly ActionCandidateReader? actionCandidates;
    private Continuity? previousChain;
    private GameReading? previousReading;
    private int epoch;
    private TelemetryIssue terminalIssue;
    private MappedDetails? terminalDetails;
    private ulong? previousMenuRoot;

    private GameSampler(MappedGame mapped, VerifiedImage image, Evidence grade)
    {
        this.mapped = mapped;
        layout = image.Profile.Layout;
        memory = mapped.Memory;
        this.grade = grade;
        if (image.Profile.WeaponTrace is not null)
            weaponClasses = new(mapped, image.WeaponTrace, grade);
        if (image.Profile.ActionTrace is not null)
            actionCandidates = new(mapped, image, grade);
    }

    public MappedHeaderBase HeaderBase => mapped.HeaderBase;

    public static SamplerBinding Bind(ImageVerification disk, ITelemetryTarget target, Evidence grade, bool requireMenu = false,
        bool diagnoseFileType = false)
    {
        if (disk.Image is not VerifiedImage image || disk.Issue != TelemetryIssue.None)
            return new(disk.Issue == TelemetryIssue.None ? TelemetryIssue.InvalidPe : disk.Issue);
        var mapped = new MappedGame(image, target, diagnoseFileType);
        if (requireMenu && image.MenuCalibration is null)
            return new(TelemetryIssue.CalibrationUnsupported);
        var failure = requireMenu ? mapped.VerifyMenu(image.MenuCalibration!.Menu) : mapped.Verify();
        return failure is not null ? new(failure.Issue, Details: failure.Details)
            : new(TelemetryIssue.None, new GameSampler(mapped, image, grade));
    }

    public MenuCandidates ReadCompanionMenu()
    {
        if (mapped.MenuCalibration is not VerifiedMenuCalibration calibration)
            return Reject(TelemetryIssue.CalibrationUnsupported);
        if (mapped.VerifyMenu(calibration.Menu) is MappedFailure failure)
            return Reject(failure.Issue, failure.Details?.MenuFailures);
        var menu = MenuCalibrationReader.ReadMenu(memory, calibration.Menu.Layout, out ulong root);
        var identity = mapped.CheckIdentity();
        if (identity != TelemetryIssue.None)
            return Reject(identity);
        if (menu.Issue != TelemetryIssue.None)
            return Reject(menu.Issue);
        if (previousMenuRoot is ulong previous && previous != root)
            return Reject(TelemetryIssue.RootChanged);
        previousMenuRoot = root;
        return menu;

        MenuCandidates Reject(TelemetryIssue issue, IReadOnlyList<MappedDetails>? failures = null)
        {
            previousMenuRoot = null;
            return new(null, null, issue, failures);
        }
    }

    public SampleReading Sample()
    {
        if (terminalIssue != TelemetryIssue.None)
            return Gap(terminalIssue, true, terminalDetails);
        if (mapped.Verify() is MappedFailure failure)
            return Gap(failure.Issue, true, failure.Details);
        var root = ReadChain(out var first);
        if (root != TelemetryIssue.None)
            return FailedRead(root);
        var metrics = ReadVitals(first.Vitals, out var vitals);
        if (metrics != TelemetryIssue.None)
            return FailedRead(metrics);

        var equipped = EquipmentReader.Read(memory, layout.Equipment, first.Player, grade);
        var actions = ReadActions(first, out ulong actionReference);
        var classes = weaponClasses?.Read(equipped.Values);
        var candidates = actionCandidates?.Read(first.Player, first.Bag, equipped);
        bool equipmentStable = equipped == EquipmentReader.Read(memory, layout.Equipment, first.Player, grade);
        var confirm = ReadChain(out var last);
        bool consistent = confirm == TelemetryIssue.None && first == last && equipmentStable
            && ActionsStillBound(first, actionReference)
            && EquipmentReader.StillBound(memory, layout.Equipment, first.Player, equipped.Binding);
        var identity = mapped.CheckIdentity();
        if (identity != TelemetryIssue.None)
            return Gap(identity, true);
        if (!consistent)
            return Gap(TelemetryIssue.InconsistentRead);
        var current = new Continuity(first, equipped.Binding, actionReference);
        if (previousChain is Continuity previous && (previous.Root != current.Root
            || (previous.Equipment.HasValue && current.Equipment.HasValue && previous.Equipment != current.Equipment)
            || AddressChanged(previous.Actions, current.Actions)))
            return Gap(TelemetryIssue.RootChanged);

        var equipment = classes is null ? equipped.Values : equipped.Values with { WeaponClasses = classes };
        var values = new GameReading(vitals!, equipment, actions, candidates);
        var changes = previousReading is null ? [] : Differences(previousReading, values);
        previousChain = current;
        previousReading = values;
        return new SampleReading(values, changes, TelemetryIssue.None, epoch, false);
    }

    public SampleReading MissedWindow() => Gap(TelemetryIssue.CadenceGap);

    private TelemetryIssue ReadChain(out Chain chain)
    {
        chain = default;
        Span<byte> slot = stackalloc byte[8];
        if (!memory.ReadImage(layout.WorldSlot, slot).Complete)
            return TelemetryIssue.MemoryReadFailed;
        ulong world = Le.U64(slot, 0);
        if (world == 0)
            return TelemetryIssue.RootUnavailable;
        var issue = memory.ObjectType(world, layout.WorldVtable);
        if (issue != TelemetryIssue.None)
            return issue;

        issue = memory.HeapPointer(world, layout.LocalPlayer, out ulong player);
        if (issue != TelemetryIssue.None || player == 0)
            return issue == TelemetryIssue.None ? TelemetryIssue.LocalPlayerUnavailable : issue;
        issue = memory.ObjectType(player, layout.PlayerVtable);
        if (issue != TelemetryIssue.None)
            return issue;

        issue = memory.HeapPointer(player, layout.Vitals.ModuleBag, out ulong bag);
        if (issue != TelemetryIssue.None)
            return issue;
        issue = memory.ReadOwnedModule(bag, layout.Vitals.Slot, player, layout.Vitals.Owner, layout.Vitals.Vtable, out ulong vitals);
        if (issue != TelemetryIssue.None)
            return issue;
        chain = new Chain(world, player, bag, vitals);
        return TelemetryIssue.None;
    }

    private TelemetryIssue ReadVitals(ulong module, out VitalsReading? vitals)
    {
        vitals = null;
        var offsets = layout.Vitals;
        Span<byte> block = stackalloc byte[offsets.ReadLength];
        var status = memory.Field(module, offsets.StartOffset, block, 4);
        if (status != TelemetryIssue.None)
            return status;
        var hp = ReadResource(block, offsets.Health, offsets.HealthReference);
        var fp = ReadResource(block, offsets.Focus, offsets.Focus + 8);
        var stamina = ReadResource(block, offsets.Stamina, offsets.Stamina + 8);
        if (!ValidResource(hp, 0, 524287, minimumMax: 1) || !ValidResource(fp, 0, 0x100000)
            || !ValidResource(stamina, -100, 0x100000))
            return TelemetryIssue.InvalidVitals;
        vitals = new VitalsReading(grade, hp, fp, stamina);
        return TelemetryIssue.None;
    }

    private static ResourceReading ReadResource(ReadOnlySpan<byte> block, int item, int reference) =>
        new(Le.I32(block, item), Le.I32(block, item + 4), Le.I32(block, reference));

    private static bool ValidResource(ResourceReading value, int minimum, int ceiling, int minimumMax = 0) =>
        value.EffectiveMax >= minimumMax && value.EffectiveMax <= ceiling
        && value.Current >= minimum && value.Current <= value.EffectiveMax && value.NativeReference is >= 0 and <= 0x100000;

    private ActionsReading ReadActions(Chain chain, out ulong verifiedReference)
    {
        if (layout.FixtureActions is FixtureActionsLayout fixture)
            return ReadFixtureActions(chain.Player, fixture, out verifiedReference);
        var requests = ReadRequests(chain, out verifiedReference);
        return new ActionsReading(requests, UnknownAction, UnknownAction, UnknownAction, UnknownAction);
    }

    private RequestReading ReadRequests(Chain chain, out ulong verifiedReference)
    {
        verifiedReference = 0;
        if (layout.Requests is not RequestsLayout request)
            return new(Evidence.Unknown, null, null, "requestLayoutUnverified");
        if (memory.ReadOwnedModule(chain.Bag, request.Slot, chain.Player, request.Owner, request.Vtable, out ulong module) != TelemetryIssue.None)
            return new(Evidence.Unknown, null, null, "requestModuleUnavailable");

        // The shipped layout covers one bounded span containing the mask, self pointer, and status.
        int span = checked((int)(request.RawStatus + 4 - request.Primary));
        Span<byte> raw = stackalloc byte[span];
        if (memory.Field(module, request.Primary, raw, 8) != TelemetryIssue.None
            || Le.U64(raw, (int)(request.Self - request.Primary)) != module)
            return new(Evidence.Unknown, null, null, "requestBlockUnverified");
        verifiedReference = module;
        return new RequestReading(grade, $"0x{Le.U64(raw, 0):x16}", Le.U32(raw, span - 4), null);
    }

    private ActionsReading ReadFixtureActions(ulong player, FixtureActionsLayout fixture, out ulong verifiedReference)
    {
        verifiedReference = 0;
        Span<byte> raw = stackalloc byte[8];
        if (memory.HeapPointer(player, fixture.Pointer, out ulong buffer) != TelemetryIssue.None
            || memory.Field(buffer, fixture.Mask, raw, 4) != TelemetryIssue.None)
            return new ActionsReading(new(Evidence.Unknown, null, null, "fixtureActionUnavailable"),
                UnknownAction, UnknownAction, UnknownAction, UnknownAction);
        uint masks = Le.U32(raw, 0);
        uint known = Le.U32(raw, 4);
        verifiedReference = buffer;
        return new ActionsReading(new(Evidence.Fixture, $"0x{masks & 0x0f:x16}", null, null),
            FixtureAction(masks, known, 0), FixtureAction(masks, known, 1),
            FixtureAction(masks, known, 2), FixtureAction(masks, known, 3));
    }

    private static ActionReading FixtureAction(uint masks, uint known, int channel) => (known & (1u << channel)) == 0
        ? new(Evidence.Unknown, null, null, "fixtureActionUnavailable")
        : new(Evidence.Fixture, (masks & (1u << channel)) != 0, (masks & (1u << (8 + channel))) != 0, null);

    private bool ActionsStillBound(Chain chain, ulong reference)
    {
        if (reference == 0)
            return true;
        if (layout.FixtureActions is FixtureActionsLayout fixture)
            return memory.HeapPointer(chain.Player, fixture.Pointer, out ulong fixtureCurrent) == TelemetryIssue.None
                && fixtureCurrent == reference;
        return layout.Requests is RequestsLayout offsets
            && memory.ReadOwnedModule(chain.Bag, offsets.Slot, chain.Player, offsets.Owner, offsets.Vtable, out ulong current) == TelemetryIssue.None
            && current == reference;
    }

    private SampleReading Gap(TelemetryIssue issue, bool stop = false, MappedDetails? details = null)
    {
        if (previousReading is not null)
            epoch++;
        previousChain = null;
        previousReading = null;
        if (stop)
        {
            terminalIssue = issue;
            terminalDetails = details;
        }
        return new SampleReading(null, [], issue, epoch, stop, details);
    }

    private SampleReading FailedRead(TelemetryIssue readIssue)
    {
        var identity = mapped.CheckIdentity();
        return identity == TelemetryIssue.None ? Gap(readIssue) : Gap(identity, true);
    }

    private static bool AddressChanged(ulong before, ulong after) => before != 0 && after != 0 && before != after;

    private static IReadOnlyList<ChangeReading> Differences(GameReading before, GameReading after)
    {
        var changes = new List<ChangeReading>();
        AddResource(changes, "hp", before.Vitals.Hp, after.Vitals.Hp, after.Vitals.Evidence);
        AddResource(changes, "fp", before.Vitals.Fp, after.Vitals.Fp, after.Vitals.Evidence);
        AddResource(changes, "stamina", before.Vitals.Stamina, after.Vitals.Stamina, after.Vitals.Evidence);
        AddEquipment(changes, "equipment.mainHandId", before.Equipment.MainHandId, after.Equipment.MainHandId,
            before.Equipment.MainHandStatus, after.Equipment.MainHandStatus);
        AddEquipment(changes, "equipment.offHandId", before.Equipment.OffHandId, after.Equipment.OffHandId,
            before.Equipment.OffHandStatus, after.Equipment.OffHandStatus);
        if (before.Equipment.StanceStatus.ComparableWith(after.Equipment.StanceStatus))
            AddChange(changes, "equipment.stance", before.Equipment.Stance, after.Equipment.Stance, after.Equipment.StanceStatus.Evidence);
        AddChange(changes, "actions.rawRequests.primaryMaskHex", before.Actions.RawRequests.PrimaryMaskHex,
            after.Actions.RawRequests.PrimaryMaskHex, after.Actions.RawRequests.Evidence);
        AddAction(changes, "bow", before.Actions.Bow, after.Actions.Bow);
        AddAction(changes, "guard", before.Actions.Guard, after.Actions.Guard);
        AddAction(changes, "roll", before.Actions.Roll, after.Actions.Roll);
        AddAction(changes, "drink", before.Actions.Drink, after.Actions.Drink);
        return changes;
    }

    private static void AddResource(List<ChangeReading> changes, string name, ResourceReading before, ResourceReading after,
        Evidence evidence)
    {
        AddChange(changes, $"vitals.{name}.current", before.Current, after.Current, evidence);
        AddChange(changes, $"vitals.{name}.effectiveMax", before.EffectiveMax, after.EffectiveMax, evidence);
    }

    private static void AddAction(List<ChangeReading> changes, string name, ActionReading before, ActionReading after)
    {
        if (before.Evidence != after.Evidence)
            return;
        AddChange(changes, $"actions.{name}.requested", before.Requested, after.Requested, after.Evidence);
        AddChange(changes, $"actions.{name}.active", before.Active, after.Active, after.Evidence);
    }

    private static void AddEquipment(List<ChangeReading> changes, string field, int? before, int? after,
        EquipmentField beforeStatus, EquipmentField afterStatus)
    {
        if (before != after && beforeStatus.ComparableWith(afterStatus))
            changes.Add(new ChangeReading(field, before, after, afterStatus.Evidence));
    }

    private static void AddChange<T>(List<ChangeReading> changes, string field, T before, T after, Evidence evidence)
    {
        if (before is not null && after is not null && !EqualityComparer<T>.Default.Equals(before, after))
            changes.Add(new ChangeReading(field, before, after, evidence));
    }

    private readonly record struct Chain(ulong World, ulong Player, ulong Bag, ulong Vitals);
    private readonly record struct Continuity(Chain Root, EquipmentBinding? Equipment, ulong Actions);
}
