using System.Text.Json.Serialization;

namespace NightreignDualSense.Telemetry;

internal sealed record ModuleProbeLayout(uint Slot, uint Owner, VtableDefinition Type);
internal sealed record ActionModules(ModuleProbeLayout HitStop, ModuleProbeLayout Magic,
    ModuleProbeLayout TimeAct, ModuleProbeLayout SwordArts, ModuleProbeLayout Skill);
internal sealed record ActionTraceLayout(RequestsLayout Requests, ModuleProbeLayout Flags, ModuleProbeLayout ThrowCounter,
    ActionModules? Modules = null, bool ExtendedRequests = false,
    ModuleProbeLayout? Magic = null, ModuleProbeLayout? SwordArts = null, ModuleProbeLayout? Skill = null);

internal sealed record RequestContextReading(Evidence Evidence, int? Selector, int? EntryCount, string? MaskHex, string? Reason);
internal sealed record ExtendedRequestsReading(Evidence Evidence, string? Mask30Hex, byte? Gate158, RequestContextReading? Context,
    string? Reason, string? PrevHeldMaskHex = null, string? ReleaseMaskHex = null,
    float? HoldR1Sec = null, float? HoldR2Sec = null, float? HoldL1Sec = null, float? HoldL2Sec = null,
    float? HoldTriSec = null, float? HoldSkillSec = null, float? HoldUltSec = null);

internal sealed record HeroReading(Evidence Evidence, byte? HeroId, string? Reason);
internal sealed record SkillReading(Evidence Evidence, int? ParamId = null, float? UltCurrent = null,
    float? UltMax = null, float? UltTickAccum = null, float? UltPercent = null, bool? UltReady = null,
    byte? SkillChargesCur = null, byte? SkillChargesMax = null, byte? SkillChargesBase = null,
    float? SkillCdElapsed = null, float? SkillCdMax = null, float? SkillCdBase = null,
    float? SkillRemainingCdSec = null, bool? SkillReady = null, string? Flags30Hex = null,
    string? Flags31Hex = null, string? Reason = null);
internal sealed record ActionFlagsReading(Evidence Evidence, byte? RouteByte10, string? Mask58Hex, string? Reason,
    string? Flags30Hex = null);
internal sealed record HitStopReading(Evidence Evidence, float? RemainingSeconds, float? TotalSeconds, float? TimeScale,
    float? LastDt, byte? Stage, int? FxOrParamId, byte? ModeFlags, byte? Enabled, string? Reason);
internal sealed record MagicStateReading(Evidence Evidence, int? ActiveMagicId, int? RequestedMagicId, string? Reason);
internal sealed record TimeActReading(Evidence Evidence, int? StartIndex, int? CurrentIndex, int? CurrentAnimId,
    int? CurrentTag, byte? CurrentActive, string? Reason);
internal sealed record SwordArtsReading(Evidence Evidence, int? FpCost, bool? InsufficientFp, string? Reason);
internal sealed record ThrowCounterReading(Evidence Evidence, int? RawState, int? RawThrowId, string? Reason);
internal sealed record BoltHandReading(Evidence Evidence, bool? Loaded, string? Reason);
internal sealed record BoltLoadingReading(BoltHandReading MainHand, BoltHandReading OffHand,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MappedDetails>? Failures = null);
internal sealed record AnimationEndReading(Evidence Evidence, string? Mask220Hex, string? Reason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MappedDetails>? Failures = null);
internal sealed record ActionCandidatesReading(ExtendedRequestsReading Requests, ActionFlagsReading ActionFlags,
    ThrowCounterReading ThrowCounter, FlaskReading Flask, BoltLoadingReading BoltLoading, AnimationEndReading AnimationEnd,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MappedDetails>? Failures = null,
    HitStopReading? HitStop = null, MagicStateReading? MagicState = null, TimeActReading? TimeAct = null,
    SwordArtsReading? SwordArts = null, HeroReading? Hero = null, SkillReading? Skill = null);

internal sealed class ActionCandidateReader(MappedGame mapped, VerifiedImage image, Evidence grade, TextWriter? diagnostics = null)
{
    internal const string GetterInfo = "INFO GetHeroId body differs in memory. Reading verified PlayerGameData+0xc7 directly.";
    private bool reportedGetter;
    private readonly bool extended = image.ActionTrace?.Layout is { Modules: not null } or { Skill: not null };
    private const uint RequestGate = 0x158;
    private const int ContextEntrySize = 16;
    private const int MaxContextEntries = 64;
    private readonly MemoryView memory = mapped.Memory;

    public ActionCandidatesReading Read(ulong player, ulong bag, EquipmentSample equipment)
    {
        var flask = ReadFlask(player);
        var bolts = ReadBoltLoading(equipment);
        var animation = ReadAnimationEnd(player, bag);
        if (image.ActionTrace is not { } trace)
            return Rejected("diskEvidenceMismatch");
        if (mapped.CheckGroup(trace.Evidence, out bool getterChanged) is { } failures)
            return Rejected("mappedAnchorMismatch", failures);
        var layout = trace.Layout;
        var modules = layout.Modules;
        var magic = layout.Magic ?? modules?.Magic;
        var skill = layout.Skill ?? modules?.Skill;
        var arts = layout.SwordArts ?? modules?.SwordArts;
        return new(ReadRequests(player, bag, layout.Requests), ReadFlags(player, bag, layout.Flags),
            ReadThrowCounter(player, bag, layout.ThrowCounter), flask, bolts, animation,
            HitStop: modules is null ? null : ReadHitStop(player, bag, modules.HitStop),
            MagicState: magic is null ? null : ReadMagic(player, bag, magic),
            TimeAct: modules is null ? null : ReadTimeAct(player, bag, modules.TimeAct),
            SwordArts: arts is null ? null : ReadSwordArts(player, bag, arts),
            Hero: skill is null ? null : ReadHero(player, getterChanged),
            Skill: skill is null ? null : ReadSkill(player, bag, skill));

        ActionCandidatesReading Rejected(string reason, IReadOnlyList<MappedDetails>? details = null) =>
            new(UnknownRequests(reason), new(Evidence.Unknown, null, null, reason),
                new(Evidence.Unknown, null, null, reason), flask, bolts, animation, details);
    }

    private FlaskReading ReadFlask(ulong player)
    {
        if (image.FlaskTrace is not { } trace || image.Profile.Layout.Equipment is not { } layout)
            return new(Evidence.Unknown, null, null, "diskEvidenceMismatch");
        if (mapped.CheckGroup(trace.Evidence) is { } failures)
            return new(Evidence.Unknown, null, null, "mappedAnchorMismatch", failures);
        return FlaskCandidate.Read(memory, layout, trace.Layout, player, grade);
    }

    private BoltLoadingReading ReadBoltLoading(EquipmentSample equipment)
    {
        if (image.BoltTrace is not { } trace)
            return Unavailable("diskEvidenceMismatch");
        if (mapped.CheckGroup(trace.Evidence) is { } failures)
            return Unavailable("mappedAnchorMismatch", failures);
        if (equipment.Binding is not EquipmentBinding binding)
            return Unavailable("boltAssemblyUnverified");

        Span<byte> values = stackalloc byte[6];
        Span<byte> confirm = stackalloc byte[6];
        if (memory.Field(binding.RuntimeAssembly, trace.Layout, values, 4, ownerAlignment: 4) != TelemetryIssue.None
            || memory.Field(binding.RuntimeAssembly, trace.Layout, confirm, 4, ownerAlignment: 4) != TelemetryIssue.None)
            return Unavailable("boltSlotsReadFailed");
        return new(ReadBoltHand(equipment.Values.MainHandStatus, 1, values, confirm),
            ReadBoltHand(equipment.Values.OffHandStatus, 0, values, confirm));

        static BoltLoadingReading Unavailable(string reason, IReadOnlyList<MappedDetails>? details = null) =>
            new(new(Evidence.Unknown, null, reason), new(Evidence.Unknown, null, reason), details);
    }

    private BoltHandReading ReadBoltHand(EquipmentField selected, int hand, ReadOnlySpan<byte> values, ReadOnlySpan<byte> confirm)
    {
        if (selected.State != EquipmentState.Present || selected.SelectedSlot is not (>= 0 and < 3))
            return new(Evidence.Unknown, null, "boltWeaponSlotUnavailable");
        int index = selected.SelectedSlot.Value * 2 + hand;
        byte raw = values[index];
        if (raw != confirm[index])
            return new(Evidence.Unknown, null, "boltSlotUnstable");
        return raw is 0 or 1 ? new(grade, raw == 1, null) : new(Evidence.Unknown, null, "boltSlotValueInvalid");
    }

    private AnimationEndReading ReadAnimationEnd(ulong player, ulong bag)
    {
        if (image.AnimationEndTrace is not { } trace)
            return new(Evidence.Unknown, null, "diskEvidenceMismatch");
        if (mapped.CheckGroup(trace.Evidence) is { } failures)
            return new(Evidence.Unknown, null, "mappedAnchorMismatch", failures);
        Span<byte> first = stackalloc byte[8];
        Span<byte> second = stackalloc byte[8];
        if (!ReadBoundPair(player, bag, trace.Layout, 0x220, first, second, out string? reason))
            return new(Evidence.Unknown, null, reason);
        return first.SequenceEqual(second) ? new(grade, Hex(Le.U64(first, 0)), null)
            : new(Evidence.Unknown, null, "candidateFieldsUnstable");
    }

    private ExtendedRequestsReading ReadRequests(ulong player, ulong bag, RequestsLayout layout)
    {
        if (memory.ReadOwnedModule(bag, layout.Slot, player, layout.Owner, layout.Vtable, out ulong module) != TelemetryIssue.None)
            return UnknownRequests("requestModuleUnverified");
        if (!ReadRequestState(module, layout.Self, out var first, out var input))
            return UnknownRequests("requestFieldsReadFailed");
        if (first.Self != module || first.Gate > 1)
            return UnknownRequests("requestFieldsInvalid");

        var context = ReadContext(first);
        var confirmContext = ReadContext(first);
        if (!ReadRequestState(module, layout.Self, out var second, out var confirmInput) || first != second
            || memory.ReadOwnedModule(bag, layout.Slot, player, layout.Owner, layout.Vtable, out ulong current) != TelemetryIssue.None
            || current != module)
            return UnknownRequests("requestFieldsUnstable");
        if (context != confirmContext)
            context = new(Evidence.Unknown, first.Selector, null, null, "requestContextUnstable");

        // Invalid hold timers must not suppress the independent masks or context.
        if (input is not { } stable || confirmInput is not { } check
            || stable.PrevHeld != check.PrevHeld || stable.Release != check.Release)
            return new(grade, Hex(first.Mask30), first.Gate, context, null);
        var holds = stable.Holds == check.Holds ? stable.Holds : null;
        return new(grade, Hex(first.Mask30), first.Gate, context, null, Hex(stable.PrevHeld), Hex(stable.Release),
            holds?.R1, holds?.R2, holds?.L1, holds?.L2,
            StableTimer(stable.Tri, check.Tri), StableTimer(stable.Skill, check.Skill), StableTimer(stable.Ult, check.Ult));

        static float? StableTimer(float? a, float? b) => a == b && a is float seconds && HoldTimes.InRange(seconds) ? a : null;
    }

    private bool ReadRequestState(ulong module, uint selfOffset, out RequestState state, out RequestInput? input)
    {
        state = default;
        input = null;
        bool readHolds = extended || image.ActionTrace?.Layout.ExtendedRequests == true;
        uint start = readHolds ? 0x18u : 0x30u;
        Span<byte> raw = stackalloc byte[(int)(RequestGate - start + 1)];
        if (memory.Field(module, start, raw, 8) != TelemetryIssue.None)
            return false;
        if (readHolds)
        {
            var timers = raw[(0xb8 - (int)start)..];
            var values = new HoldTimes(Float(timers, 0), Float(timers, 4), Float(timers, 8), Float(timers, 12));
            input = new(Le.U64(raw, 0), Le.U64(raw, 0x10), values.Valid ? values : null,
                extended ? Float(timers, 0x10) : null, extended ? Float(timers, 0x40) : null,
                extended ? Float(timers, 0x44) : null);
        }
        state = new(Le.U64(raw, (int)(selfOffset - start)), Le.U64(raw, 0x30 - (int)start), raw[^1],
            Le.I32(raw, 0x98 - (int)start), Le.U64(raw, 0x60 - (int)start),
            Le.U64(raw, 0x68 - (int)start), Le.U64(raw, 0x70 - (int)start));
        return true;
    }

    private RequestContextReading ReadContext(RequestState state)
    {
        if (state.Gate == 0)
            return Unavailable("requestContextDisabled");
        if (state.Selector < 0)
            return Unavailable("requestContextNotSelected");
        if (state is { Begin: 0, End: 0, Capacity: 0 })
            return Unavailable("requestContextMissing", 0);

        if (state.Begin % 8 != 0 || state.Begin > state.End || state.End > state.Capacity)
            return Unavailable("requestContextBoundsInvalid");
        ulong capacity = state.Capacity - state.Begin;
        ulong length = state.End - state.Begin;
        if (capacity is 0 or > MaxContextEntries * ContextEntrySize
            || capacity % ContextEntrySize != 0 || length % ContextEntrySize != 0
            || !memory.ExternalRange(state.Begin, (uint)capacity))
            return Unavailable("requestContextBoundsInvalid");

        int count = (int)length / ContextEntrySize;
        if (count == 0)
            return Unavailable("requestContextMissing", 0);
        Span<byte> entries = stackalloc byte[(int)length];
        if (!memory.ReadExternal(state.Begin, entries))
            return Unavailable("requestContextReadFailed", count);

        ulong? mask = null;
        for (int at = 0; at < entries.Length; at += ContextEntrySize)
        {
            if (Le.I32(entries, at) != state.Selector)
                continue;
            if (mask.HasValue)
                return Unavailable("requestContextAmbiguous", count);
            mask = Le.U64(entries, at + 8);
        }

        return mask is ulong value ? new(grade, state.Selector, count, Hex(value), null)
            : Unavailable("requestContextMissing", count);

        RequestContextReading Unavailable(string reason, int? entryCount = null) =>
            new(Evidence.Unknown, state.Selector, entryCount, null, reason);
    }

    private ActionFlagsReading ReadFlags(ulong player, ulong bag, ModuleProbeLayout layout)
    {
        Span<byte> value = stackalloc byte[0x50];
        Span<byte> confirm = stackalloc byte[0x50];
        if (!ReadBoundPair(player, bag, layout, 0x10, value, confirm, out string? reason))
            return new(Evidence.Unknown, null, null, reason);
        ulong mask = Le.U64(value, 0x48);
        uint flags = Le.U32(value, 0x20);
        return (!extended || flags == Le.U32(confirm, 0x20)) && value[0] == confirm[0] && mask == Le.U64(confirm, 0x48)
            ? new(grade, value[0], Hex(mask), null, extended ? $"0x{flags:x8}" : null)
            : new(Evidence.Unknown, null, null, "candidateFieldsUnstable");
    }

    private ThrowCounterReading ReadThrowCounter(ulong player, ulong bag, ModuleProbeLayout layout)
    {
        Span<byte> value = stackalloc byte[8];
        Span<byte> confirm = stackalloc byte[8];
        if (!ReadBoundPair(player, bag, layout, 0x10, value, confirm, out string? reason))
            return new(Evidence.Unknown, null, null, reason);
        if (!value.SequenceEqual(confirm))
            return new(Evidence.Unknown, null, null, "candidateFieldsUnstable");
        int state = Le.I32(value, 0);
        int id = Le.I32(value, 4);
        return (state == 0 && id == -1) || (state is 1 or 2 && id >= 0)
            ? new(grade, state, id, null)
            : new(Evidence.Unknown, null, null, "throwCounterValuesInvalid");
    }

    private static float Float(ReadOnlySpan<byte> bytes, int offset) =>
        BitConverter.Int32BitsToSingle(Le.I32(bytes, offset));

    private string? ReadStable(ulong player, ulong bag, ModuleProbeLayout layout, uint offset, Span<byte> bytes)
    {
        Span<byte> confirm = stackalloc byte[bytes.Length];
        if (!ReadBoundPair(player, bag, layout, offset, bytes, confirm, out string? reason))
            return reason;
        return bytes.SequenceEqual(confirm) ? null : "candidateFieldsUnstable";
    }

    private HeroReading ReadHero(ulong player, bool getterChanged)
    {
        if (image.Profile.Layout.Equipment is not { } layout)
            return new(Evidence.Unknown, null, "heroLayoutMissing");

        bool Bind(out ulong data) =>
            memory.HeapPointer(player, layout.PlayerDataPointer, out data) == TelemetryIssue.None && data != 0
            && memory.ObjectType(data, layout.PlayerDataType) == TelemetryIssue.None;

        if (!Bind(out ulong data))
            return new(Evidence.Unknown, null, "heroDataUnverified");
        // The aligned word ends with the HeroId byte at +0xc7.
        Span<byte> first = stackalloc byte[4];
        Span<byte> second = stackalloc byte[4];
        if (memory.Field(data, 0xc4, first, 4) != TelemetryIssue.None
            || memory.Field(data, 0xc4, second, 4) != TelemetryIssue.None)
            return new(Evidence.Unknown, null, "heroReadFailed");
        if (!Bind(out ulong current) || current != data || first[3] != second[3])
            return new(Evidence.Unknown, null, "heroUnstable");
        if (getterChanged && !reportedGetter)
        {
            reportedGetter = true;
            (diagnostics ?? Console.Error).WriteLine(GetterInfo);
        }
        return first[3] switch
        {
            0 => new(grade, 0, "heroUnselected"),
            <= 10 => new(grade, first[3], null),
            _ => new(Evidence.Unknown, null, "heroIdInvalid")
        };
    }

    private SkillReading ReadSkill(ulong player, ulong bag, ModuleProbeLayout layout)
    {
        Span<byte> data = stackalloc byte[0x22];
        if (ReadStable(player, bag, layout, 0x10, data) is string reason)
            return new(Evidence.Unknown, Reason: reason);

        int param = Le.I32(data, 0);
        float ult = Float(data, 4), max = Float(data, 8), tick = Float(data, 12);
        byte charges = data[0x10], limit = data[0x11], baseline = data[0x12];
        float elapsed = Float(data, 0x14), cd = Float(data, 0x18), baseCd = Float(data, 0x1c);
        byte flags = data[0x20];
        if (param < -1 || !Valid(max, 100000) || !Valid(ult, max) || !float.IsFinite(tick)
            || charges > 99 || limit > 99 || baseline > 99
            || !Valid(cd, 120) || !Valid(baseCd, 120) || !Valid(elapsed, Math.Max(cd, 120)))
            return new(Evidence.Unknown, Reason: "skillValuesInvalid");

        bool freeSkill = (flags & 1) != 0, freeUlt = (flags & 2) != 0;
        float percent = freeUlt ? 100f : max > 0 ? Math.Clamp(ult / max * 100f, 0f, 100f) : 0f;
        float remaining = freeSkill || charges >= limit ? 0f : Math.Max(0f, cd - elapsed);
        return new(grade, param, ult, max, tick, percent, freeUlt || (max > 0 && ult >= max),
            charges, limit, baseline, elapsed, cd, baseCd, remaining, freeSkill || charges > 0,
            $"0x{flags:x2}", $"0x{data[0x21]:x2}");

        static bool Valid(float value, float upper) => float.IsFinite(value) && value >= 0 && value <= upper;
    }

    private HitStopReading ReadHitStop(ulong player, ulong bag, ModuleProbeLayout layout)
    {
        Span<byte> data = stackalloc byte[0x1a];
        if (ReadStable(player, bag, layout, 0x10, data) is string reason)
            return Unknown(reason);
        float remaining = Float(data, 0), total = Float(data, 4), scale = Float(data, 8), dt = Float(data, 12);
        if (!Valid(remaining) || !Valid(total) || !Valid(scale) || !Valid(dt) || data[16] > 3 || data[25] > 1)
            return Unknown("hitStopValuesInvalid");
        return new(grade, remaining, total, scale, dt, data[16], Le.I32(data, 20), data[24], data[25], null);

        static bool Valid(float value) => float.IsFinite(value) && value is >= 0 and <= 10;
        static HitStopReading Unknown(string reason) =>
            new(Evidence.Unknown, null, null, null, null, null, null, null, null, reason);
    }

    private MagicStateReading ReadMagic(ulong player, ulong bag, ModuleProbeLayout layout)
    {
        Span<byte> data = stackalloc byte[12];
        if (ReadStable(player, bag, layout, 0x10, data) is string reason)
            return new(Evidence.Unknown, null, null, reason);
        int active = Le.I32(data, 0), requested = Le.I32(data, 8);
        return active >= -1 && requested >= -1 ? new(grade, active, requested, null)
            : new(Evidence.Unknown, null, null, "magicIdsInvalid");
    }

    private TimeActReading ReadTimeAct(ulong player, ulong bag, ModuleProbeLayout layout)
    {
        Span<byte> data = stackalloc byte[0xf0 - 0x20];
        if (ReadStable(player, bag, layout, 0x20, data) is string reason)
            return Unknown(reason);
        int start = Le.I32(data, 0xe8 - 0x20), current = Le.I32(data, 0xec - 0x20);
        if (start is < 0 or > 9 || current is < 0 or > 9)
            return Unknown("timeActIndexInvalid");
        var entry = data.Slice(current * 0x14, 0x14);
        return entry[0x10] <= 1
            ? new(grade, start, current, Le.I32(entry, 0), Le.I32(entry, 8), entry[0x10], null)
            : Unknown("timeActActiveInvalid");

        static TimeActReading Unknown(string reason) => new(Evidence.Unknown, null, null, null, null, null, reason);
    }

    private SwordArtsReading ReadSwordArts(ulong player, ulong bag, ModuleProbeLayout layout)
    {
        Span<byte> data = stackalloc byte[5];
        if (ReadStable(player, bag, layout, 0x10, data) is string reason)
            return new(Evidence.Unknown, null, null, reason);
        int cost = Le.I32(data, 0);
        return cost >= 0 && data[4] <= 1 ? new(grade, cost, data[4] == 1, null)
            : new(Evidence.Unknown, null, null, "swordArtsValuesInvalid");
    }

    private bool ReadBoundPair(ulong player, ulong bag, ModuleProbeLayout layout, uint offset,
        Span<byte> first, Span<byte> second, out string? reason)
    {
        reason = null;
        if (memory.ReadOwnedModule(bag, layout.Slot, player, layout.Owner, layout.Type, out ulong module) != TelemetryIssue.None)
            reason = "candidateModuleUnverified";
        else if (memory.Field(module, offset, first, 8) != TelemetryIssue.None
            || memory.Field(module, offset, second, 8) != TelemetryIssue.None)
            reason = "candidateFieldsReadFailed";
        else if (memory.ReadOwnedModule(bag, layout.Slot, player, layout.Owner, layout.Type, out ulong current) != TelemetryIssue.None
            || current != module)
            reason = "candidateModuleChanged";
        return reason is null;
    }

    private static ExtendedRequestsReading UnknownRequests(string reason) => new(Evidence.Unknown, null, null, null, reason);
    private static string Hex(ulong value) => $"0x{value:x16}";

    private readonly record struct RequestState(ulong Self, ulong Mask30, byte Gate, int Selector,
        ulong Begin, ulong End, ulong Capacity);

    private readonly record struct RequestInput(ulong PrevHeld, ulong Release, HoldTimes? Holds,
        float? Tri, float? Skill, float? Ult);

    private readonly record struct HoldTimes(float R1, float R2, float L1, float L2)
    {
        public bool Valid => InRange(R1) && InRange(R2) && InRange(L1) && InRange(L2);
        // Allow holds spanning a full 1800-second recording with room for a pre-existing hold.
        public static bool InRange(float seconds) => float.IsFinite(seconds) && seconds is >= 0 and <= 3600;
    }
}
