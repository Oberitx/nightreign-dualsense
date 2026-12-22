using System.Diagnostics;
using System.Text.Json.Serialization;

namespace NightreignDualSense.Telemetry;

internal sealed record WeaponParamLayout(uint RepositorySlot, VtableDefinition RepositoryType,
    VtableDefinition ResourceType, VtableDefinition FileType, ushort DataVersion, uint RowSize,
    int MotionCategoryOffset, int WepTypeOffset, bool IncludeCapabilities = false);

internal sealed record WeaponClassReading(Evidence Evidence, EquipmentState State, int? BaseWeaponId, ushort? WepType,
    byte? MotionCategory, string? Category, string? Reason, sbyte? CastCapabilityByte105 = null,
    byte? CastCapabilityByte106 = null, int? BaseSwordArtsId = null)
{
    public static WeaponClassReading Unknown(int? id, string reason) =>
        new(Evidence.Unknown, EquipmentState.Unknown, id, null, null, "unknown", reason);
}

internal sealed record WeaponClassesReading(WeaponClassReading MainHand, WeaponClassReading OffHand,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MappedDetails>? Failures = null);

internal sealed class WeaponClassReader(MappedGame mapped, VerifiedTrace<WeaponParamLayout>? trace, Evidence grade,
    TextWriter? diagnostics = null)
{
    internal const string DestructorInfo = "INFO ParamFile deleting destructor (FileType+8) differs in memory. Verified FileType+0, anchors, and EQUIP_PARAM_WEAPON_ST invariants directly.";
    private bool destructorReported;
    private const int MaxFileBytes = 64 * 1024 * 1024;
    private const uint HeaderPrefix = 0x10;
    private const uint IndexEntrySize = 8;
    private const uint SoloResourceKind = 0;
    private const string IndexChanged = "paramIndexChanged";

    private Table? cachedTable;
    private Index? cachedIndex;
    private long retryAt;
    private long nextIndexNotice;

    public WeaponClassesReading Read(EquipmentReading equipment)
    {
        int? mainId = BaseWeaponId(equipment.MainHandId);
        int? offId = BaseWeaponId(equipment.OffHandId);
        if (mainId is null && offId is null)
            return Reject("weaponSlotUnknown");
        if (trace is null)
            return Reject("diskEvidenceMismatch");
        if (mapped.CheckGroup(trace.Evidence, out _, out bool destructorChanged) is { } failures)
        {
            cachedTable = null;
            cachedIndex = null;
            return Reject("mappedAnchorMismatch", failures);
        }

        var memory = mapped.Memory;
        var layout = trace.Layout;
        if (ReadTable(memory, layout, out var table) is string tableIssue)
        {
            cachedTable = null;
            cachedIndex = null;
            return Reject(tableIssue);
        }
        if (cachedTable is Table previous && previous != table)
        {
            cachedTable = null;
            cachedIndex = null;
            return Reject("paramBindingChanged");
        }
        if (cachedTable is null)
        {
            cachedTable = table;
            retryAt = 0;
        }
        if (cachedIndex is null)
        {
            long now = Stopwatch.GetTimestamp();
            if (now < retryAt)
                return Reject("paramIndexUnverified");
            if (ReadIndex(memory, layout, table, out cachedIndex) is string indexIssue)
            {
                retryAt = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
                return Reject(indexIssue);
            }
        }

        var main = ReadHand(mainId, equipment.MainHandStatus);
        var off = mainId is not null && mainId == offId ? main : ReadHand(offId, equipment.OffHandStatus);
        if (ReadTable(memory, layout, out var confirmed) is not null || table != confirmed)
        {
            cachedTable = null;
            cachedIndex = null;
            return Reject("paramBindingChanged");
        }
        if (main.Reason == IndexChanged || off.Reason == IndexChanged)
        {
            cachedIndex = null;
            retryAt = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
        }
        else if (destructorChanged && !destructorReported)
        {
            destructorReported = true;
            (diagnostics ?? Console.Error).WriteLine(DestructorInfo);
        }
        return new(main, off);

        WeaponClassReading ReadHand(int? id, EquipmentField status) =>
            id is int key ? Find(memory, layout, table, cachedIndex!, key, grade) : WithoutRow(status, null, "weaponSlotUnknown");

        WeaponClassesReading Reject(string reason, IReadOnlyList<MappedDetails>? details = null) =>
            new(WithoutRow(equipment.MainHandStatus, mainId, reason), WithoutRow(equipment.OffHandStatus, offId, reason), details);
    }

    private static WeaponClassReading WithoutRow(EquipmentField status, int? baseId, string reason) =>
        status.State == EquipmentState.Empty
            ? new(status.Evidence, EquipmentState.Empty, null, null, null, null, null)
            : WeaponClassReading.Unknown(baseId, baseId is null ? "weaponSlotUnknown" : reason);

    internal static int? BaseWeaponId(int? id) => id is >= 0 ? id.Value / 100 * 100 : null;

    private static string? ReadTable(MemoryView memory, WeaponParamLayout layout, out Table table)
    {
        table = default;
        Span<byte> slot = stackalloc byte[8];
        if (!memory.ReadImage(layout.RepositorySlot, slot).Complete)
            return "repositorySlotReadFailed";
        ulong repository = Le.U64(slot, 0);
        if (repository == 0)
            return "repositoryUnavailable";
        if (!memory.BoundedObject(repository, 0x90))
            return "repositoryPointerInvalid";
        var repositoryType = memory.ObjectType(repository, layout.RepositoryType);
        if (repositoryType != TelemetryIssue.None)
            return TypeIssue(repositoryType, "repositoryTypeMismatch", "repositoryReadFailed");

        Span<byte> pair = stackalloc byte[16];
        if (memory.Field(repository, 0x80, pair, 8) != TelemetryIssue.None)
            return "resourceSlotReadFailed";
        uint capacity = Le.U32(pair, 0);
        ulong resource = Le.U64(pair, 8);
        if (capacity > 8)
            return "resourceCapacityInvalid";
        if (capacity == 0 || resource == 0)
            return "paramResourceUnavailable";
        if (!memory.BoundedObject(resource, 0x88))
            return "resourcePointerInvalid";
        var resourceType = memory.ObjectType(resource, layout.ResourceType);
        if (resourceType != TelemetryIssue.None)
            return TypeIssue(resourceType, "resourceTypeMismatch", "resourceReadFailed");
        if (memory.Field(resource, 0x78, pair, 8) != TelemetryIssue.None)
            return "resourceReadFailed";
        if (Le.U32(pair, 0) != SoloResourceKind)
            return "resourceKindMismatch";
        ulong file = Le.U64(pair, 8);
        if (file == 0)
            return "paramFileUnavailable";
        if (!memory.BoundedObject(file, 0x88))
            return "paramFilePointerInvalid";
        var fileType = memory.ObjectType(file, layout.FileType);
        if (fileType != TelemetryIssue.None)
            return TypeIssue(fileType, "paramFileTypeMismatch", "paramFileReadFailed");
        if (memory.Field(file, 0x78, pair, 8) != TelemetryIssue.None)
            return "paramFileReadFailed";

        ulong fileSize = Le.U64(pair, 0);
        ulong data = Le.U64(pair, 8);
        if (data == 0 || fileSize == 0)
            return "paramDataUnavailable";
        if (fileSize is < 0x30 or > MaxFileBytes || data < HeaderPrefix || data % 16 != 0
            || !memory.ExternalRange(data - HeaderPrefix, (uint)fileSize + HeaderPrefix))
            return "paramExtentInvalid";

        Span<byte> block = stackalloc byte[(int)HeaderPrefix + 0x30];
        if (!memory.ReadExternal(data - HeaderPrefix, block))
            return "paramHeaderReadFailed";
        var header = block[(int)HeaderPrefix..];
        int rowCount = Le.U16(header, 0x0a);
        int prefixSize = Le.I32(block, 0);
        int indexCount = Le.I32(block, 4);
        if (prefixSize <= 0 || (ulong)prefixSize != fileSize || (uint)indexCount > (uint)rowCount)
            return "paramHeaderMismatch";
        if (rowCount == 0 || indexCount == 0)
            return "paramTableEmpty";
        if (header[0x2c] != 0 || Le.U16(header, 0x08) != layout.DataVersion)
            return "paramHeaderUnsupported";

        byte format = header[0x2d];
        byte flags = header[0x2e];
        int code = format & 0x7f;
        if (code is < 2 or > 5)
            return "paramHeaderUnsupported";
        bool wide = (flags & 2) != 0 && (code == 4 || (code == 5 && (format & 0x80) != 0));
        uint descriptorStart = code == 2 ? 0x30u : 0x40u;
        uint descriptorSize = wide ? 24u : 12u;
        uint descriptorsEnd = descriptorStart + (uint)rowCount * descriptorSize;
        if (descriptorsEnd > fileSize)
            return "paramDescriptorsOutOfBounds";

        ReadOnlySpan<byte> typeName = "EQUIP_PARAM_WEAPON_ST\0"u8;
        uint rowLimit = (uint)fileSize;
        if (code == 5)
        {
            ulong typeOffset = wide ? Le.U64(header, 0x10) : Le.U32(header, 0x0c);
            if (typeOffset < descriptorsEnd || typeOffset > fileSize - (uint)typeName.Length)
                return "paramTypeOffsetInvalid";
            Span<byte> actual = stackalloc byte[typeName.Length];
            if (!memory.ReadExternal(data + typeOffset, actual))
                return "paramTypeReadFailed";
            if (!actual.SequenceEqual(typeName))
                return "paramTypeMismatch";
            rowLimit = (uint)typeOffset;
        }
        else if (!header.Slice(0x0c, typeName.Length).SequenceEqual(typeName))
            return "paramTypeMismatch";

        // The native loader allocates the index after the padded payload, outside the file extent.
        uint indexOffset = ((uint)prefixSize + 15) & ~15u;
        uint totalLength = indexOffset + ((uint)rowCount + 1) * IndexEntrySize;
        if (!memory.ExternalRange(data, totalLength))
            return "paramIndexOutOfBounds";

        table = new(repository, capacity, resource, file, data, rowCount, indexCount, format, flags, descriptorStart,
            descriptorSize, descriptorsEnd, rowLimit, indexOffset, prefixSize);
        return null;
    }

    private static string TypeIssue(TelemetryIssue issue, string mismatch, string unreadable) =>
        issue == TelemetryIssue.ObjectTypeMismatch ? mismatch : unreadable;

    private bool ReadIndexBytes(MemoryView memory, Table table, string site, uint start, Span<byte> bytes)
    {
        if (memory.ReadExternalDetailed(table.Data + start, bytes, out var failure, out int offset))
            return true;

        long now = Stopwatch.GetTimestamp();
        if (now >= nextIndexNotice)
        {
            nextIndexNotice = now + Stopwatch.Frequency;
            int expected = Math.Min(PeImage.MaxHeaderSize, bytes.Length - offset);
            (diagnostics ?? Console.Error).WriteLine(FormattableString.Invariant(
                $"INFO ParamIndex read failed (site={site}, status={failure.Status}, offset={offset}, expected={expected}, actual={failure.Count}, winErr={failure.WindowsError ?? 0}, rows={table.RowCount}, indexCount={table.IndexCount}, descSize={table.DescriptorSize}, fileSize={table.FileSize}, indexOffset={table.IndexOffset}, fmt={table.Format}, flags={table.Flags})."));
        }
        return false;
    }

    private string? ReadIndex(MemoryView memory, WeaponParamLayout layout, Table table, out Index? index)
    {
        index = null;
        var order = new byte[(table.IndexCount + 1) * IndexEntrySize];
        var descriptors = new byte[table.RowCount * table.DescriptorSize];
        if (!ReadIndexBytes(memory, table, "order", table.IndexOffset, order))
            return "paramIndexOrderReadFailed";
        if (!ReadIndexBytes(memory, table, "descriptors", table.DescriptorStart, descriptors))
            return "paramIndexDescriptorsReadFailed";

        int sentinel = table.IndexCount * (int)IndexEntrySize;
        if (Le.U32(order, sentinel) != uint.MaxValue || Le.I32(order, sentinel + 4) != table.RowCount)
            return "paramIndexSentinelMismatch";

        uint previous = 0;
        for (int i = 0; i < table.IndexCount; i++)
        {
            int at = i * (int)IndexEntrySize;
            uint id = Le.U32(order, at);
            int rowIndex = Le.I32(order, at + 4);
            if (i > 0 && id <= previous)
                return "paramIndexUnsorted";
            if ((uint)rowIndex >= (uint)table.RowCount)
                return "paramRowIndexInvalid";
            if (Le.U32(descriptors, rowIndex * (int)table.DescriptorSize) != id)
                return "paramRowIdMismatch";
            previous = id;
        }

        var rowOffsets = new uint[table.RowCount];
        for (int i = 0; i < rowOffsets.Length; i++)
        {
            var descriptor = descriptors.AsSpan(i * (int)table.DescriptorSize, (int)table.DescriptorSize);
            ulong offset = table.DescriptorSize == 24 ? Le.U64(descriptor, 8) : Le.U32(descriptor, 4);
            if (offset < table.DescriptorsEnd || offset > table.RowLimit || layout.RowSize > table.RowLimit - offset)
                return "paramRowOutOfBounds";
            rowOffsets[i] = (uint)offset;
        }

        Array.Sort(rowOffsets);
        for (int i = 1; i < rowOffsets.Length; i++)
            if (rowOffsets[i] - rowOffsets[i - 1] < layout.RowSize)
                return "paramRowsOverlap";

        index = new(order, descriptors);
        return null;
    }

    private WeaponClassReading Find(MemoryView memory, WeaponParamLayout layout, Table table, Index index,
        int id, Evidence grade)
    {
        int lo = 0, hi = table.IndexCount - 1;
        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            uint candidate = Le.U32(index.Order, mid * (int)IndexEntrySize);
            if (candidate == (uint)id)
                return ReadRow(memory, layout, table, index, mid, id, grade);
            if (candidate < (uint)id)
                lo = mid + 1;
            else
                hi = mid - 1;
        }
        // Check the two bounding live entries before reporting absence in a reused index.
        string? issue = hi >= 0 ? CheckIndexEntry(memory, table, index, hi) : null;
        if (issue is null && lo < table.IndexCount)
            issue = CheckIndexEntry(memory, table, index, lo);
        return WeaponClassReading.Unknown(id, issue ?? "weaponRowMissing");
    }

    private string? CheckIndexEntry(MemoryView memory, Table table, Index index, int position)
    {
        int offset = position * (int)IndexEntrySize;
        Span<byte> actual = stackalloc byte[(int)IndexEntrySize];
        if (!ReadIndexBytes(memory, table, "entry", table.IndexOffset + (uint)offset, actual))
            return "paramIndexEntryReadFailed";
        return actual.SequenceEqual(index.Order.AsSpan(offset, (int)IndexEntrySize)) ? null : IndexChanged;
    }

    private WeaponClassReading ReadRow(MemoryView memory, WeaponParamLayout layout, Table table,
        Index index, int position, int id, Evidence grade)
    {
        if (CheckIndexEntry(memory, table, index, position) is string issue)
            return WeaponClassReading.Unknown(id, issue);
        uint row = Le.U32(index.Order, position * (int)IndexEntrySize + 4);
        uint descriptorOffset = row * table.DescriptorSize;
        ulong descriptorAddress = table.Data + table.DescriptorStart + descriptorOffset;
        var expected = index.Descriptors.AsSpan((int)descriptorOffset, (int)table.DescriptorSize);
        Span<byte> descriptor = stackalloc byte[(int)table.DescriptorSize];
        if (!memory.ReadExternal(descriptorAddress, descriptor))
            return WeaponClassReading.Unknown(id, "paramDescriptorReadFailed");
        if (!descriptor.SequenceEqual(expected))
            return WeaponClassReading.Unknown(id, IndexChanged);

        ulong offset = table.DescriptorSize == 24 ? Le.U64(descriptor, 8) : Le.U32(descriptor, 4);
        ulong fieldAddress = table.Data + offset + (uint)layout.MotionCategoryOffset;
        int typeAt = layout.WepTypeOffset - layout.MotionCategoryOffset;
        Span<byte> fields = stackalloc byte[typeAt + 2];
        Span<byte> confirmed = stackalloc byte[fields.Length];
        if (!memory.ReadExternal(fieldAddress, fields) || !memory.ReadExternal(fieldAddress, confirmed))
            return WeaponClassReading.Unknown(id, "weaponRowReadFailed");
        // All three fields fall within the existing motion category .. WEP_TYPE window.
        int castAt = 0x105 - layout.MotionCategoryOffset;
        int artAt = 0x198 - layout.MotionCategoryOffset;
        if (fields[0] != confirmed[0] || Le.U16(fields, typeAt) != Le.U16(confirmed, typeAt)
            || layout.IncludeCapabilities && (Le.U16(fields, castAt) != Le.U16(confirmed, castAt)
                || Le.I32(fields, artAt) != Le.I32(confirmed, artAt)))
            return WeaponClassReading.Unknown(id, "weaponRowUnstable");

        if (!memory.ReadExternal(descriptorAddress, descriptor))
            return WeaponClassReading.Unknown(id, "paramDescriptorReadFailed");
        if (!descriptor.SequenceEqual(expected))
            return WeaponClassReading.Unknown(id, IndexChanged);
        if (CheckIndexEntry(memory, table, index, position) is string changed)
            return WeaponClassReading.Unknown(id, changed);

        ushort type = Le.U16(fields, typeAt);
        string? category = WeaponCategoryName(type);
        return new(grade, category is null ? EquipmentState.Unknown : EquipmentState.Present, id,
            type, fields[0], category ?? "unknown", category is null ? "unrecognizedWepType" : null,
            layout.IncludeCapabilities ? unchecked((sbyte)fields[castAt]) : null,
            layout.IncludeCapabilities ? fields[castAt + 1] : null,
            layout.IncludeCapabilities ? Le.I32(fields, artAt) : null);
    }

    // Nightreign EquipParamWeapon WEP_TYPE. This is distinct from the motion category byte.
    internal static string? WeaponCategoryName(ushort type) => type switch
    {
        0 => "none",
        1 => "dagger",
        3 => "straightSword",
        5 => "greatsword",
        7 => "colossalSword",
        9 => "curvedSword",
        11 => "curvedGreatsword",
        13 => "katana",
        14 => "twinblade",
        15 => "thrustingSword",
        16 => "heavyThrustingSword",
        17 => "axe",
        19 => "greataxe",
        21 => "hammer",
        23 => "greatHammer",
        24 => "flail",
        25 => "spear",
        28 => "greatSpear",
        29 => "halberd",
        31 => "reaper",
        33 => "unarmed",
        35 => "fist",
        37 => "claw",
        39 => "whip",
        41 => "colossalWeapon",
        50 => "lightBow",
        51 => "bow",
        53 => "greatbow",
        55 => "crossbow",
        56 => "ballista",
        57 => "glintstoneStaff",
        61 => "sacredSeal",
        65 => "smallShield",
        67 => "mediumShield",
        69 => "greatshield",
        81 => "arrow",
        83 => "greatarrow",
        85 => "bolt",
        86 => "greatbolt",
        87 => "torch",
        88 => "handToHand",
        89 => "perfumeBottle",
        90 => "thrustingShield",
        92 => "backhandBlade",
        93 => "lightGreatsword",
        94 => "greatKatana",
        95 => "beastClaw",
        _ => null,
    };

    private readonly record struct Table(ulong Repository, uint Capacity, ulong Resource, ulong File, ulong Data,
        int RowCount, int IndexCount, byte Format, byte Flags, uint DescriptorStart, uint DescriptorSize, uint DescriptorsEnd,
        uint RowLimit, uint IndexOffset, int FileSize);

    private sealed record Index(byte[] Order, byte[] Descriptors);
}
