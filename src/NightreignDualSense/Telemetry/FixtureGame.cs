using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace NightreignDualSense.Telemetry;

internal sealed class FixtureGame : ITelemetryTarget
{
    private const ulong Base = 0x160000000;
    private const ulong PreferredBase = 0x140000000;
    internal const ulong World = 0x200000000;
    internal const ulong FirstPlayer = 0x200004000;
    internal const ulong SecondPlayer = 0x200008000;
    internal const uint BagAt = 0x80;
    internal const uint LocalAt = 0x18;
    internal const uint DataAt = 0x800;
    internal const uint BagBaseAt = 0x400;
    internal const uint ValueAt = 0x40;
    internal const uint EquippedAt = 0xa0;
    internal const uint ActionsAt = 0xa8;
    internal const uint RuntimeAssemblyAt = 0xb0;
    internal const uint PlayerDataBaseAt = 0xf00;
    internal const uint InlineEquipmentAt = 0xd0;
    internal const uint EquipmentOwnerAt = 8;
    internal const uint AssemblyBaseAt = 0x1600;
    internal const uint SpareAssemblyAt = 0x1800;
    internal const uint GearRowAt = 0x40;
    private const uint WorldRva = 0x3020;
    internal const ulong WorldSlot = Base + WorldRva;
    private const uint Marker = 0x1040;
    private const uint EquipmentMarker = 0x1080;
    private const uint CalibrationMarker = 0x10c0;
    private const int FirstCalibrationAnchorIndex = 37;
    private const int PauseAnchorCount = 9;
    private const int MenuAnchorCount = 4;
    internal const uint PauseRootRva = 0x3030;
    internal const uint MenuRootRva = 0x3038;
    internal const ulong PauseInstance = 0x20000b000;
    internal const ulong MenuInstance = 0x20000c000;
    private static readonly VtableDefinition WorldType = new(0x2020, 0x1000);
    private static readonly VtableDefinition PlayerType = new(0x2030, 0x1010);
    private static readonly VtableDefinition DataType = new(0x2040, 0x1020);
    private static readonly VtableDefinition RequestType = new(0x2050, 0x1030);
    private static readonly VtableDefinition PlayerDataType = new(0x2060, 0x1060);
    private static readonly VtableDefinition EquipmentType = new(0x2070, 0x1070, new VtableSlot(8, EquipmentMarker));
    private static readonly VtableDefinition PauseType = new(0x2088, 0x10a0);
    private static readonly VtableDefinition MenuType = new(0x2098, 0x10b0);
    internal const uint WeaponMarker = 0x11b0;
    internal const uint ActionMarker = 0x11c0;
    internal const uint FlaskMarker = 0x11d0;
    internal const uint BoltMarker = 0x11e0;
    internal const uint AnimationEndMarker = 0x11f0;
    internal const uint ParamRootRva = 0x3040;
    internal const ulong ParamRepository = 0x20000d000;
    internal const ulong ParamResource = 0x20000e000;
    internal const ulong ParamFile = 0x20000f000;
    internal const ulong ParamData = 0x200010010;
    internal const ushort ParamRowCount = 6;
    internal const int ParamRowSize = 0x2a8;
    internal const int ParamDescriptorSize = 24;
    internal const int ParamTypeOffset = 0x40 + ParamRowCount * (ParamDescriptorSize + ParamRowSize);
    internal const int ParamFileSize = ParamTypeOffset + 32;
    internal const ulong ParamIndex = ParamData + ((ParamFileSize + 15) & ~15u);
    internal const ulong ParamDescriptors = ParamData + 0x40;
    internal const ulong ParamRows = ParamDescriptors + ParamRowCount * ParamDescriptorSize;
    internal const uint RequestBaseAt = 0x1200;
    internal const uint RequestContextAt = 0x1380;
    internal const uint FlagBaseAt = 0x1c00;
    internal const uint HitStopAt = 0x900;
    internal const uint MagicAt = 0x940;
    internal const uint TimeActAt = 0xa00;
    internal const uint SwordArtsAt = 0xb00;
    internal const uint SkillAt = 0xb80;
    private static readonly ActionModules Modules = new(
        new(18, 8, new(0x2110, ActionMarker)), new(12, 8, new(0x2120, ActionMarker)),
        new(3, 8, new(0x2130, ActionMarker)), new(34, 8, new(0x2140, ActionMarker)),
        new(41, 8, new(0x2150, ActionMarker)));
    private static readonly VtableDefinition[] ModuleTypes =
        [Modules.HitStop.Type, Modules.Magic.Type, Modules.TimeAct.Type, Modules.SwordArts.Type, Modules.Skill.Type];
    internal const uint ThrowBaseAt = 0x1500;
    internal const uint InventoryBaseAt = PlayerDataBaseAt + InlineEquipmentAt + 0x80;
    internal const uint FlaskSlotAt = PlayerDataBaseAt + InlineEquipmentAt + 0x170;
    internal const uint LeadingInventoryAt = 0x1a00;
    internal const uint TrailingInventoryAt = 0x1b00;
    internal const uint BoltSlotsAt = AssemblyBaseAt + 0x124;
    private static readonly VtableDefinition RepoType = new(0x20a8, WeaponMarker);
    private static readonly VtableDefinition ParamResourceType = new(0x20b8, 0x1048);
    private static readonly VtableDefinition ParamFileType = new(0x20c8, 0x1058, new VtableSlot(8, 0x1050));
    private static readonly VtableDefinition FlagType = new(0x20e0, ActionMarker);
    private static readonly VtableDefinition ThrowType = new(0x20f0, 0x10f8);
    private static readonly VtableDefinition InventoryType = new(0x2100, FlaskMarker);
    private static readonly byte[] Code = [0x33, 0xc0, 0xc3];
    private readonly List<Block> blocks = [];

    public FixtureGame(bool rawRequestOnly = false, bool calibration = false, bool weaponClasses = false,
        bool actionCandidates = false)
    {
        RequestsLayout? requests = rawRequestOnly || actionCandidates ? new(16, 8, RequestType, 0x50, 0x20, 0x120) : null;
        var layout = new TelemetryLayout(WorldRva, LocalAt, WorldType, PlayerType,
            new(BagAt, 0, 8, DataType, ValueAt, 40, 0, 16, 28, 12),
            Requests: requests,
            Equipment: rawRequestOnly ? null : new(EquippedAt, PlayerDataType, InlineEquipmentAt, EquipmentType, EquipmentOwnerAt,
                RuntimeAssemblyAt, 8, 4, GearRowAt, 3, 0x0ffffffe, new GripLayout(0, 1, 2, 3)),
            FixtureActions: rawRequestOnly ? null : new(ActionsAt, 0));
        DiskBytes = MakeImage(rawRequestOnly, calibration, weaponClasses, actionCandidates);
        var anchors = new List<CodeEvidence> { new("fixture marker", Marker, Convert.ToHexString(Code)) };
        if (!rawRequestOnly)
            anchors.Add(new("fixture equipment marker", EquipmentMarker, Convert.ToHexString(Code)));
        // Preserve the observed anchor numbering in the synthetic calibration image.
        if (calibration)
            for (int index = anchors.Count; index < FirstCalibrationAnchorIndex; index++)
                anchors.Add(new($"fixture core anchor {index}", 0x1100u + 4u * (uint)index, "00"));
        MenuCalibrationLayout? menuTrace = calibration ? new(
            new(PauseRootRva, 0x10, PauseType, CalibrationAnchors(0, PauseAnchorCount)),
            new(MenuRootRva, 0x8d0, MenuType, CalibrationAnchors(PauseAnchorCount, MenuAnchorCount))) : null;
        string markerHash = Convert.ToHexString(SHA256.HashData(Code));
        TraceDefinition<WeaponParamLayout>? weaponTrace = weaponClasses ? new(
            new(ParamRootRva, RepoType, ParamResourceType, ParamFileType, 6, ParamRowSize, 0xe7, 0x1a6, IncludeCapabilities: true),
            [new(50, "fixture weapon marker", WeaponMarker, Code.Length, markerHash)],
            [RepoType, ParamResourceType, ParamFileType], ParamRootRva) : null;
        TraceDefinition<ActionTraceLayout>? actionTrace = actionCandidates ? new(
            new(requests!, new(1, 8, FlagType), new(47, 8, ThrowType), Modules),
            [new(60, "fixture action marker", ActionMarker, Code.Length, markerHash)], [FlagType, ThrowType, .. ModuleTypes]) : null;
        TraceDefinition<FlaskLayout>? flaskTrace = actionCandidates && !rawRequestOnly ? new(
            new(0x80, InventoryType, 0x170, 0x180),
            [new(78, "fixture flask marker", FlaskMarker, Code.Length, markerHash)], [InventoryType]) : null;
        TraceDefinition<uint>? boltTrace = actionCandidates ? new(0x124,
            [new(90, "fixture bolt marker", BoltMarker, Code.Length, markerHash)], []) : null;
        TraceDefinition<ModuleProbeLayout>? animationEndTrace = actionTrace is not null ? new(actionTrace.Layout.Flags,
            [new(95, "fixture animation end marker", AnimationEndMarker, Code.Length, markerHash)], [FlagType]) : null;
        Profile = new BuildProfile("offline-p1-fixture", new Version(0, 0, 0, 1), DiskBytes.Length,
            Convert.ToHexString(SHA256.HashData(DiskBytes)), layout, anchors, menuTrace, weaponTrace, actionTrace,
            flaskTrace, boltTrace, animationEndTrace);
        blocks.Add(new(Base, DiskBytes[..0x200]));
        blocks.Add(new(Base + 0x1000, DiskBytes[0x200..0x400]));
        blocks.Add(new(Base + 0x2000, DiskBytes[0x400..0x600]));
        blocks.Add(new(Base + 0x3000, DiskBytes[0x600..0x800]));
        blocks.Add(new(World, new byte[0x100]));
        blocks.Add(new(FirstPlayer, new byte[0x2000]));
        blocks.Add(new(SecondPlayer, new byte[0x2000]));
        BindType(Base, WorldType);
        BindType(Base, PlayerType);
        BindType(Base, DataType);
        if (requests is not null)
            BindType(Base, RequestType);
        if (!rawRequestOnly)
        {
            BindType(Base, PlayerDataType);
            BindType(Base, EquipmentType);
        }
        if (calibration)
        {
            blocks.Add(new(PauseInstance, new byte[0x10]));
            blocks.Add(new(MenuInstance, new byte[0x8d0]));
            BindType(Base, PauseType);
            BindType(Base, MenuType);
            PutPointer(PauseInstance, Base + PauseType.Rva);
            PutPointer(MenuInstance, Base + MenuType.Rva);
            AdvanceCalibration(0);
        }
        if (weaponClasses)
            SeedWeaponParams();
        if (actionCandidates)
        {
            BindType(Base, FlagType);
            BindType(Base, ThrowType);
            foreach (var type in ModuleTypes) BindType(Base, type);
            if (!rawRequestOnly)
                BindType(Base, InventoryType);
        }
        PutPointer(World, Base + WorldType.Rva);
        SeedPlayer(FirstPlayer, rawRequestOnly);
        SeedPlayer(SecondPlayer, rawRequestOnly);
        Advance(0);
    }

    private static CalibrationAnchor[] CalibrationAnchors(int start, int count)
    {
        string sha = Convert.ToHexString(SHA256.HashData(Code));
        return Enumerable.Range(start, count).Select(index => new CalibrationAnchor(FirstCalibrationAnchorIndex + index,
            index == 4 ? "Pause update invocation" : $"fixture calibration anchor {FirstCalibrationAnchorIndex + index}",
            CalibrationMarker + 4u * (uint)index, Code.Length, sha)).ToArray();
    }

    public BuildProfile Profile { get; }
    public byte[] DiskBytes { get; }
    public ulong ImageBase { get; set; } = Base;
    public uint ImageSize { get; set; } = 0x4000;
    public TelemetryIssue Identity { get; set; }
    public int ReadCount { get; private set; }
    public int IdentityCount { get; private set; }
    public Action<ulong>? BeforeRead { get; set; }
    public Action? BeforeIdentity { get; set; }
    public ulong? ShortAt { get; set; }
    public ulong? FailAt { get; set; }
    public MemoryRead FailureRead { get; set; } = new(MemoryReadStatus.Failed);

    public ImageVerification VerifyDisk()
    {
        using var stream = new MemoryStream(DiskBytes, writable: false);
        return ImageGate.Verify(stream, Profile.Version, Profile);
    }

    public TelemetryIssue CheckIdentity()
    {
        IdentityCount++;
        BeforeIdentity?.Invoke();
        return Identity;
    }

    public MemoryRead Read(ulong address, Span<byte> destination)
    {
        ReadCount++;
        BeforeRead?.Invoke(address);
        if (address == FailAt)
            return FailureRead;
        var block = Find(address, destination.Length);
        if (block is null)
            return new(MemoryReadStatus.Failed);
        if (address == ShortAt)
            return new(MemoryReadStatus.ByteCountMismatch, (ulong)destination.Length - 1);
        block.Bytes.AsSpan((int)(address - block.Start), destination.Length).CopyTo(destination);
        return new(MemoryReadStatus.Complete, (ulong)destination.Length);
    }

    public void Advance(int frame)
    {
        int step = frame % 12;
        ulong player = step >= 9 ? SecondPlayer : FirstPlayer;
        PutPointer(WorldSlot, step == 6 ? 0 : World);
        PutPointer(World + LocalAt, player);
        ulong data = player + DataAt + ValueAt;
        PutInt(data, step switch { 0 => 600, 1 => 580, >= 9 => 430, _ => 550 });
        PutInt(data + 16, step >= 9 ? 22 : 35);
        PutInt(data + 28, step is 2 or 4 ? 68 : 95);
        PutInt(data + 32, step >= 9 ? 110 : 120);

        if (Profile.Layout.Equipment is not null)
        {
            ulong assembly = player + AssemblyBaseAt;
            PutInt(assembly, step is >= 3 and <= 5 ? 3 : 1);
            PutInt(assembly + 4, step switch { 2 or 3 => 1, 8 => 3, _ => 0 });
            PutInt(assembly + 8, step >= 3 ? 2 : 0);
            PutInt(assembly + GearRowAt, step is 5 or >= 9 ? -1 : 2100);
            if (Profile.WeaponTrace is not null)
                PutInt(assembly + GearRowAt + 4, step == 1 ? 1002 : 1001);
        }
        ulong actions = player + 0x1100;
        uint mask = step switch
        {
            1 => 2, 2 => 0x203, 3 => 0x101, 4 => 4, 5 => 0x408, 7 => 8, 8 => 0x808, 9 or 10 => 0x101, _ => 0
        };
        PutInt(actions, (int)mask);
        PutInt(actions + 4, step == 7 ? 0x7 : 0xf);
        if (Profile.Layout.Requests is not null)
            PutPointer(player + RequestBaseAt + 0x20, mask & 0x0f);
        if (Profile.ActionTrace is not null)
        {
            PutPointer(player + RequestBaseAt + 0x30, mask & 0xf0f);
            PutByte(player + RequestBaseAt + 0x158, step == 1 ? (byte)0 : (byte)1);
            PutInt(player + RequestBaseAt + 0x98, step == 5 ? -1 : step % 2 == 0 ? 7 : 3);
            PutByte(player + FlagBaseAt + 0x10, (byte)(step & 1));
            PutPointer(player + FlagBaseAt + 0x58, step == 4 ? 1UL << 51 : 0);
            PutPointer(player + FlagBaseAt + 0x220, step switch { 2 => 2, 4 => 5, _ => 0 });
            PutInt(player + ThrowBaseAt + 0x10, step is 3 or 4 ? step - 2 : 0);
            PutInt(player + ThrowBaseAt + 0x14, step is 3 or 4 ? 100 : -1);
            PutByte(player + BoltSlotsAt + 5, step is 3 or 5 ? (byte)1 : (byte)0);
            if (Profile.FlaskTrace is not null)
            {
                PutInt(player + FlaskSlotAt, step switch { 7 => 0, 8 => 0x40000011, _ => 0x40000010 });
                PutInt(player + FlaskSlotAt + 4, step switch { 7 => -1, 8 => 4, _ => 0 });
                PutInt(player + LeadingInventoryAt + 8, step switch { 2 or 3 => 2, 4 => 1, 5 => 0, _ => 3 });
            }
        }
    }

    public void PutPointer(ulong address, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(Writable(address, 8), value);
    public void PutInt(ulong address, int value) => BinaryPrimitives.WriteInt32LittleEndian(Writable(address, 4), value);
    public void PutByte(ulong address, byte value) => Writable(address, 1)[0] = value;
    public void PutU16(ulong address, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(Writable(address, 2), value);
    public void AlterAnchor() => Writable(Base + Marker, 1)[0] ^= 0xff;
    public void AlterEquipmentAnchor() => Writable(Base + EquipmentMarker, 1)[0] ^= 0xff;

    public void AdvanceCalibration(int frame)
    {
        int phase = frame % 10;
        PutPointer(Base + PauseRootRva, PauseInstance);
        PutPointer(Base + MenuRootRva, phase == 5 ? 0 : MenuInstance);
        Writable(PauseInstance + 0x08, 1)[0] = (byte)(phase == 3 ? 1 : 0);
        Writable(PauseInstance + 0x09, 1)[0] = (byte)(phase == 5 ? 1 : 0);
        Writable(MenuInstance + 0x42, 1)[0] = 1;
        PutInt(MenuInstance + 0x48, phase switch { 1 => 0x11, 3 => 0x2010, 6 => 0x10, 7 => 0x200004, 8 => 0x11, _ => 0 });
    }

    public static nint CalibrationForeground(int frame) => frame % 10 == 4 ? nint.Zero : 1;

    public static string CalibrationPhase(int frame) => (frame % 10) switch
    {
        0 => "idle",
        1 => "menuOpened",
        2 => "menuClosed",
        3 => "paused",
        4 => "unfocused",
        5 => "menuUnavailable",
        6 => "detail",
        7 => "fade",
        8 => "menuTransition",
        _ => "idleRestored"
    };

    private void SeedPlayer(ulong player, bool rawRequestOnly)
    {
        PutPointer(player, Base + PlayerType.Rva);
        PutPointer(player + BagAt, player + BagBaseAt);
        PutPointer(player + BagBaseAt, player + DataAt);
        PutPointer(player + DataAt, Base + DataType.Rva);
        PutPointer(player + DataAt + 8, player);
        ulong data = player + DataAt + ValueAt;
        PutInt(data + 4, 600);
        PutInt(data + 12, 600);
        PutInt(data + 20, 50);
        PutInt(data + 24, 50);
        PutInt(data + 36, 120);
        PutPointer(player + ActionsAt, player + 0x1100);
        if (!rawRequestOnly)
        {
            ulong playerData = player + PlayerDataBaseAt;
            ulong equipment = playerData + InlineEquipmentAt;
            PutPointer(player + EquippedAt, playerData);
            PutPointer(playerData, Base + PlayerDataType.Rva);
            PutPointer(equipment, Base + EquipmentType.Rva);
            PutPointer(equipment + EquipmentOwnerAt, playerData);
            PutPointer(player + RuntimeAssemblyAt, player + AssemblyBaseAt);
            SeedAssembly(player + AssemblyBaseAt);
            SeedAssembly(player + SpareAssemblyAt);
        }
        if (Profile.Layout.Requests is null)
            return;
        ulong requests = player + RequestBaseAt;
        PutPointer(player + BagBaseAt + 16 * 8, requests);
        PutPointer(requests, Base + RequestType.Rva);
        PutPointer(requests + 8, player);
        PutPointer(requests + 0x50, requests);
        PutInt(requests + 0x120, 0x800);
        if (Profile.ActionTrace is null)
            return;
        SeedModule(Modules.HitStop, HitStopAt);
        SeedModule(Modules.Magic, MagicAt);
        SeedModule(Modules.TimeAct, TimeActAt);
        SeedModule(Modules.SwordArts, SwordArtsAt);
        SeedModule(Modules.Skill, SkillAt);
        PutByte(player + PlayerDataBaseAt + 0xc7, 1);
        PutInt(player + SkillAt + 0x10, 1100);
        PutInt(player + SkillAt + 0x14, BitConverter.SingleToInt32Bits(25f));
        PutInt(player + SkillAt + 0x18, BitConverter.SingleToInt32Bits(100f));
        PutInt(player + SkillAt + 0x1c, BitConverter.SingleToInt32Bits(0.5f));
        PutByte(player + SkillAt + 0x20, 1);
        PutByte(player + SkillAt + 0x21, 2);
        PutByte(player + SkillAt + 0x22, 1);
        PutInt(player + SkillAt + 0x24, BitConverter.SingleToInt32Bits(3f));
        PutInt(player + SkillAt + 0x28, BitConverter.SingleToInt32Bits(10f));
        PutInt(player + SkillAt + 0x2c, BitConverter.SingleToInt32Bits(12f));
        PutInt(requests + 0xc8, BitConverter.SingleToInt32Bits(1.25f));
        PutInt(requests + 0xf8, BitConverter.SingleToInt32Bits(0.5f));
        PutInt(requests + 0xfc, BitConverter.SingleToInt32Bits(0.75f));
        void SeedModule(ModuleProbeLayout probe, uint at)
        {
            PutPointer(player + BagBaseAt + probe.Slot * 8, player + at);
            PutPointer(player + at, Base + probe.Type.Rva);
            PutPointer(player + at + probe.Owner, player);
        }

        PutPointer(requests + 0x18, 0x1000000008);
        PutPointer(requests + 0x28, 2);
        for (uint i = 0; i < 4; i++)
            PutInt(requests + 0xb8 + 4 * i, BitConverter.SingleToInt32Bits((i + 1) * 0.25f));
        PutInt(player + FlagBaseAt + 0x30, 0x60);
        PutInt(player + HitStopAt + 0x10, BitConverter.SingleToInt32Bits(0.025f));
        PutInt(player + HitStopAt + 0x14, BitConverter.SingleToInt32Bits(0.05f));
        PutInt(player + HitStopAt + 0x18, BitConverter.SingleToInt32Bits(0.008f));
        PutInt(player + HitStopAt + 0x1c, BitConverter.SingleToInt32Bits(0.016f));
        PutByte(player + HitStopAt + 0x20, 3);
        PutInt(player + HitStopAt + 0x24, 123);
        PutByte(player + HitStopAt + 0x28, 2);
        PutByte(player + HitStopAt + 0x29, 1);
        PutInt(player + MagicAt + 0x10, 42);
        PutInt(player + MagicAt + 0x18, -1);
        PutInt(player + TimeActAt + 0xe8, 8);
        PutInt(player + TimeActAt + 0xec, 9);
        ulong entry = player + TimeActAt + 0x20 + 9 * 0x14;
        PutInt(entry, 429045000);
        PutInt(entry + 8, 17);
        PutByte(entry + 0x10, 1);
        PutInt(player + SwordArtsAt + 0x10, 12);
        PutByte(player + SwordArtsAt + 0x14, 1);
        ulong context = player + RequestContextAt;
        PutPointer(requests + 0x60, context);
        PutPointer(requests + 0x68, context + 32);
        PutPointer(requests + 0x70, context + 32);
        PutInt(context, 3);
        PutPointer(context + 8, 0x10);
        PutInt(context + 16, 7);
        PutPointer(context + 24, 0x200);
        ulong flags = player + FlagBaseAt;
        PutPointer(player + BagBaseAt + 8, flags);
        PutPointer(flags, Base + FlagType.Rva);
        PutPointer(flags + 8, player);
        ulong counter = player + ThrowBaseAt;
        PutPointer(player + BagBaseAt + 47 * 8, counter);
        PutPointer(counter, Base + ThrowType.Rva);
        PutPointer(counter + 8, player);
        PutInt(counter + 0x14, -1);
        if (Profile.FlaskTrace is not null)
            SeedFlask(player);
    }

    private void SeedFlask(ulong player)
    {
        ulong inventory = player + InventoryBaseAt;
        PutPointer(inventory, Base + InventoryType.Rva);
        PutPointer(player + FlaskSlotAt + 0x10, inventory);
        PutInt(inventory + 8, 8);
        PutInt(inventory + 0x1c, 4);
        PutPointer(inventory + 0x30, player + TrailingInventoryAt);
        PutPointer(inventory + 0x40, player + LeadingInventoryAt);
        PutInt(inventory + 0x70, 4);
        PutInt(player + LeadingInventoryAt, 0x40000010);
        PutInt(player + LeadingInventoryAt + 4, 0x400003e9);
        PutInt(player + TrailingInventoryAt, 0x40000011);
        PutInt(player + TrailingInventoryAt + 4, 0x400003e8);
        PutInt(player + TrailingInventoryAt + 8, 2);
    }

    private void SeedWeaponParams()
    {
        blocks.Add(new(ParamRepository, new byte[0x90]));
        blocks.Add(new(ParamResource, new byte[0x88]));
        blocks.Add(new(ParamFile, new byte[0x88]));
        blocks.Add(new(ParamData - 0x10, new byte[(int)(ParamIndex - ParamData) + 0x10 + (ParamRowCount + 1) * 8]));
        BindType(Base, RepoType);
        BindType(Base, ParamResourceType);
        BindType(Base, ParamFileType);
        PutPointer(Base + ParamRootRva, ParamRepository);
        PutPointer(ParamRepository, Base + RepoType.Rva);
        PutInt(ParamRepository + 0x80, 1);
        PutPointer(ParamRepository + 0x88, ParamResource);
        PutPointer(ParamResource, Base + ParamResourceType.Rva);
        PutPointer(ParamResource + 0x80, ParamFile);
        PutPointer(ParamFile, Base + ParamFileType.Rva);
        PutPointer(ParamFile + 0x78, ParamFileSize);
        PutPointer(ParamFile + 0x80, ParamData);
        PutInt(ParamData - 0x10, ParamFileSize);
        PutInt(ParamData - 0x0c, ParamRowCount);
        PutU16(ParamData + 8, 6);
        PutU16(ParamData + 0x0a, ParamRowCount);
        PutPointer(ParamData + 0x10, ParamTypeOffset);
        PutByte(ParamData + 0x2d, 0x85);
        PutByte(ParamData + 0x2e, 2);
        ReadOnlySpan<byte> typeName = "EQUIP_PARAM_WEAPON_ST\0"u8;
        typeName.CopyTo(Writable(ParamData + ParamTypeOffset, typeName.Length));

        (int Id, int Row, ushort Type)[] entries =
        [
            (1000, 1, 50), (1200, 0, 51), (2100, 3, 65),
            (2200, 5, 69), (2300, 4, 0xa55a), (2400, 2, 55),
        ];
        for (uint i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            ulong descriptor = ParamDescriptors + (uint)entry.Row * ParamDescriptorSize;
            ulong data = ParamRows + (uint)entry.Row * ParamRowSize;
            PutInt(ParamIndex + i * 8, entry.Id);
            PutInt(ParamIndex + i * 8 + 4, entry.Row);
            PutInt(descriptor, entry.Id);
            PutPointer(descriptor + 8, data - ParamData);
            PutByte(data + 0x105, 0x80);
            PutByte(data + 0x106, 3);
            PutInt(data + 0x198, 456);
            PutByte(data + 0xe7, (byte)(i + 10));
            PutU16(data + 0x1a6, entry.Type);
        }
        PutInt(ParamIndex + ParamRowCount * 8, -1);
        PutInt(ParamIndex + ParamRowCount * 8 + 4, ParamRowCount);
    }

    private void SeedAssembly(ulong assembly)
    {
        PutInt(assembly, 1);
        PutInt(assembly + GearRowAt, 2100);
        PutInt(assembly + GearRowAt + 4, 1001);
        PutInt(assembly + GearRowAt + 8, 2200);
        PutInt(assembly + GearRowAt + 12, 1201);
        PutInt(assembly + GearRowAt + 16, 2300);
        PutInt(assembly + GearRowAt + 20, 2401);
    }

    private void BindType(ulong imageBase, VtableDefinition table)
    {
        PutPointer(imageBase + table.Rva, imageBase + table.FirstFunction);
        foreach (var slot in table.AdditionalSlots)
            PutPointer(imageBase + table.Rva + slot.Offset, imageBase + slot.FunctionRva);
    }

    private Span<byte> Writable(ulong address, int count)
    {
        var block = Find(address, count) ?? throw new InvalidOperationException("The fixture address is not declared.");
        return block.Bytes.AsSpan((int)(address - block.Start), count);
    }

    private Block? Find(ulong address, int count) => blocks.FirstOrDefault(block =>
        address >= block.Start && address - block.Start < (ulong)block.Bytes.Length
        && (ulong)count <= (ulong)block.Bytes.Length - (address - block.Start));

    private static byte[] MakeImage(bool rawRequestOnly, bool calibration, bool weaponClasses, bool actionCandidates)
    {
        byte[] file = new byte[0x800];
        U16(0, 0x5a4d);
        U32(0x3c, 0x80);
        U32(0x80, 0x4550);
        U16(0x84, 0x8664);
        U16(0x86, 3);
        U32(0x88, 100);
        U16(0x94, 0x70);
        U16(0x96, 0x22);
        U16(0x98, 0x20b);
        U32(0xa8, 0x1000);
        U64(0xb0, PreferredBase);
        U32(0xb8, 0x1000);
        U32(0xbc, 0x200);
        U32(0xd0, 0x4000);
        U32(0xd4, 0x200);
        Section(0x108, ".text", 0x1000, 0x200, 0x60000020);
        Section(0x130, ".rdata", 0x2000, 0x400, 0x40000040);
        Section(0x158, ".data", 0x3000, 0x600, 0xc0000040);
        StoreTable(WorldType);
        StoreTable(PlayerType);
        StoreTable(DataType);
        if (rawRequestOnly || actionCandidates)
            StoreTable(RequestType);
        if (!rawRequestOnly)
        {
            StoreTable(PlayerDataType);
            StoreTable(EquipmentType);
            Code.CopyTo(file, 0x200 + (int)EquipmentMarker - 0x1000);
        }
        if (calibration)
        {
            StoreTable(PauseType);
            StoreTable(MenuType);
            for (int index = 0; index < PauseAnchorCount + MenuAnchorCount; index++)
                Code.CopyTo(file, 0x200 + (int)CalibrationMarker - 0x1000 + 4 * index);
        }
        if (weaponClasses)
        {
            StoreTable(RepoType);
            StoreTable(ParamResourceType);
            StoreTable(ParamFileType);
            Code.CopyTo(file, 0x200 + (int)WeaponMarker - 0x1000);
        }
        if (actionCandidates)
        {
            StoreTable(FlagType);
            StoreTable(ThrowType);
            foreach (var type in ModuleTypes) StoreTable(type);
            Code.CopyTo(file, 0x200 + (int)ActionMarker - 0x1000);
            Code.CopyTo(file, 0x200 + (int)BoltMarker - 0x1000);
            Code.CopyTo(file, 0x200 + (int)AnimationEndMarker - 0x1000);
            if (!rawRequestOnly)
            {
                StoreTable(InventoryType);
                Code.CopyTo(file, 0x200 + (int)FlaskMarker - 0x1000);
            }
        }
        Code.CopyTo(file, 0x200 + (int)Marker - 0x1000);
        return file;

        void StoreTable(VtableDefinition table)
        {
            int fileOffset = 0x400 + (int)table.Rva - 0x2000;
            U64(fileOffset, PreferredBase + table.FirstFunction);
            foreach (var slot in table.AdditionalSlots)
                U64(fileOffset + (int)slot.Offset, PreferredBase + slot.FunctionRva);
        }
        void Section(int at, string name, uint rva, uint offset, uint flags)
        {
            Encoding.ASCII.GetBytes(name).CopyTo(file, at);
            U32(at + 8, 0x200);
            U32(at + 12, rva);
            U32(at + 16, 0x200);
            U32(at + 20, offset);
            U32(at + 36, flags);
        }
        void U16(int at, ushort x) => BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at), x);
        void U32(int at, uint x) => BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), x);
        void U64(int at, ulong x) => BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(at), x);
    }

    private sealed record Block(ulong Start, byte[] Bytes);
}
