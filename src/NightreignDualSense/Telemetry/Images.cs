using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace NightreignDualSense.Telemetry;

internal enum TelemetryIssue
{
    None,
    ImageUnavailable, UnsupportedVersion, ImageSizeMismatch, FingerprintMismatch, InvalidPe, DiskEvidenceMismatch,
    ProcessListFailed, ProcessNotFound, AmbiguousProcess, UnverifiableProcess, ProcessAccessFailed,
    ProcessExited, IdentityChanged, IdentityReadFailed, ModuleListFailed, ModuleMissing, ModuleAmbiguous,
    MappedRangeInvalid, MappedHeaderMismatch, MappedAnchorMismatch,
    RootUnavailable, LocalPlayerUnavailable, ObjectTypeMismatch, InvalidPointer, InvalidSlot,
    MemoryReadFailed, InvalidVitals, InconsistentRead, RootChanged, CadenceGap, CalibrationUnsupported
}

internal static class Le
{
    public static ushort U16(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
    public static uint U32(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    public static ulong U64(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt64LittleEndian(data[offset..]);
    public static int I32(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);
}

internal sealed record PeSection(string Name, uint Rva, uint VirtualSize, uint FileOffset, uint FileSize, uint Flags)
{
    public bool IsExecutable => (Flags & 0x20000000) != 0;
    public bool IsReadable => (Flags & 0x40000000) != 0;
    public bool IsWritable => (Flags & 0x80000000) != 0;
    public uint Extent => Math.Max(VirtualSize, FileSize);
    public bool Contains(uint rva, uint size) => rva >= Rva && rva - Rva < Extent && size > 0 && size <= Extent - (rva - Rva);
}

internal sealed record PeFieldProblem(string Field, string Expected, string Observed, int? SectionIndex = null, string? SectionName = null)
{
    public static string Hex(ulong value) => $"0x{value:X}";
    public static string Label(string name) => string.Concat(name.Select(ch => ch is >= ' ' and <= '~' && ch != '\\'
        ? ch.ToString() : $"\\x{(int)ch:X2}"));
}

internal sealed record PeImage(uint Timestamp, ulong PreferredBase, uint ImageSize, uint HeaderSize, uint EntryRva,
    uint SectionAlignment, uint FileAlignment, ushort Characteristics, ushort DllCharacteristics, int PeOffset,
    int OptionalHeaderSize, int SectionTableEnd, IReadOnlyList<PeSection> Sections)
{
    public const int MaxHeaderSize = 64 * 1024;
    private const ushort DynamicBase = 0x0040;

    public PeSection? SectionAt(uint rva, uint size) => Sections.FirstOrDefault(section => section.Contains(rva, size));

    public long? FileOffset(uint rva, uint size)
    {
        var section = SectionAt(rva, size);
        if (section is null || rva - section.Rva >= section.FileSize || size > section.FileSize - (rva - section.Rva))
            return null;
        return (long)section.FileOffset + rva - section.Rva;
    }

    public PeFieldProblem? FirstMappingDifference(PeImage observed, ulong moduleBase)
    {
        var difference = Difference("peOffset", (uint)PeOffset, (uint)observed.PeOffset)
            ?? Difference("optionalHeaderSize", (uint)OptionalHeaderSize, (uint)observed.OptionalHeaderSize)
            ?? Difference("timestamp", Timestamp, observed.Timestamp)
            ?? ImageBaseDifference(observed.PreferredBase, moduleBase)
            ?? Difference("sizeOfImage", ImageSize, observed.ImageSize)
            ?? Difference("sizeOfHeaders", HeaderSize, observed.HeaderSize)
            ?? Difference("entryRva", EntryRva, observed.EntryRva)
            ?? Difference("sectionAlignment", SectionAlignment, observed.SectionAlignment)
            ?? Difference("fileAlignment", FileAlignment, observed.FileAlignment)
            ?? Difference("characteristics", Characteristics, observed.Characteristics)
            ?? Difference("dllCharacteristics", DllCharacteristics, observed.DllCharacteristics)
            ?? Difference("sectionCount", (uint)Sections.Count, (uint)observed.Sections.Count);
        if (difference is not null)
            return difference;

        for (int i = 0; i < Sections.Count; i++)
        {
            var expected = Sections[i];
            var actual = observed.Sections[i];
            if (expected.Name != actual.Name)
                return new("section.name", PeFieldProblem.Label(expected.Name), PeFieldProblem.Label(actual.Name),
                    i, PeFieldProblem.Label(expected.Name));
            difference = Difference("section.rva", expected.Rva, actual.Rva)
                ?? Difference("section.virtualSize", expected.VirtualSize, actual.VirtualSize)
                ?? Difference("section.fileOffset", expected.FileOffset, actual.FileOffset)
                ?? Difference("section.fileSize", expected.FileSize, actual.FileSize)
                ?? Difference("section.flags", expected.Flags, actual.Flags);
            if (difference is not null)
                return difference with { SectionIndex = i, SectionName = PeFieldProblem.Label(expected.Name) };
        }
        return null;

        static PeFieldProblem? Difference(string field, ulong expected, ulong actual) => expected == actual ? null
            : new(field, PeFieldProblem.Hex(expected), PeFieldProblem.Hex(actual));
    }

    private PeFieldProblem? ImageBaseDifference(ulong mappedImageBase, ulong moduleBase)
    {
        bool allowsDynamicBase = (DllCharacteristics & DynamicBase) != 0;
        // Ordinary Windows images can record the loaded base in this field after relocation.
        if (mappedImageBase == PreferredBase || (allowsDynamicBase && mappedImageBase == moduleBase))
            return null;
        string expected = allowsDynamicBase
            ? $"{PeFieldProblem.Hex(PreferredBase)} or the verified module base" : PeFieldProblem.Hex(PreferredBase);
        string observed = mappedImageBase >= moduleBase && mappedImageBase - moduleBase < ImageSize
            ? $"module RVA {PeFieldProblem.Hex(mappedImageBase - moduleBase)}" : "outside the verified image";
        return new("preferredImageBase", expected, observed);
    }

    public static PeImage? ParseDisk(ReadOnlySpan<byte> header, long fileSize) => ParseHeader(header, fileSize, out _);

    public static PeImage? ParseMapped(ReadOnlySpan<byte> header, out PeFieldProblem? problem) =>
        ParseHeader(header, null, out problem);

    private static PeImage? ParseHeader(ReadOnlySpan<byte> header, long? fileSize, out PeFieldProblem? problem)
    {
        problem = null;
        int available = Math.Min(header.Length, MaxHeaderSize);
        if (available < 0x40)
            return Invalid(out problem, "dosHeaderSize", "at least 0x40", (uint)available);
        ushort dos = Le.U16(header, 0);
        if (dos != 0x5a4d)
            return Invalid(out problem, "dosSignature", "0x5A4D", dos);
        int pe = Le.I32(header, 0x3c);
        if (pe < 0x40 || pe > available - 24)
            return Invalid(out problem, "peOffset", "COFF header within the verified header window", unchecked((uint)pe));
        uint signature = Le.U32(header, pe);
        if (signature != 0x4550)
            return Invalid(out problem, "peSignature", "0x4550", signature);
        ushort machine = Le.U16(header, pe + 4);
        if (machine != 0x8664)
            return Invalid(out problem, "machine", "0x8664 (AMD64)", machine);
        int count = Le.U16(header, pe + 6);
        int optionalSize = Le.U16(header, pe + 20);
        ushort characteristics = Le.U16(header, pe + 22);
        int optional = pe + 24;
        if (count is < 1 or > 96)
            return Invalid(out problem, "sectionCount", "1 through 96", (uint)count);
        if (optionalSize is < 112 or > 512)
            return Invalid(out problem, "optionalHeaderSize", "0x70 through 0x200", (uint)optionalSize);
        if ((characteristics & 2) == 0)
            return Invalid(out problem, "characteristics", "executable image bit set", characteristics);
        int sectionTable = optional + optionalSize;
        int tableEnd = sectionTable + count * 40;
        if (tableEnd > available)
            return Invalid(out problem, "sectionTableEnd", $"within {PeFieldProblem.Hex((uint)available)} bytes", (uint)tableEnd);
        ushort magic = Le.U16(header, optional);
        if (magic != 0x020b)
            return Invalid(out problem, "optionalHeaderMagic", "0x20B (PE32+)", magic);

        uint imageSize = Le.U32(header, optional + 56);
        uint headerSize = Le.U32(header, optional + 60);
        uint entry = Le.U32(header, optional + 16);
        ulong preferredBase = Le.U64(header, optional + 24);
        uint sectionAlignment = Le.U32(header, optional + 32);
        uint fileAlignment = Le.U32(header, optional + 36);
        ushort dllCharacteristics = Le.U16(header, optional + 70);
        if (headerSize < tableEnd || headerSize > MaxHeaderSize)
            return Invalid(out problem, "sizeOfHeaders", $"section table through {PeFieldProblem.Hex(MaxHeaderSize)}", headerSize);
        // A mapped header read only needs bytes through the section table. Check file coverage on disk only.
        if (fileSize is long diskSize && (headerSize > available || headerSize > diskSize))
            return Invalid(out problem, "sizeOfHeaders", "headers backed by the disk file", headerSize);
        if (imageSize < headerSize)
            return Invalid(out problem, "sizeOfImage", $"at least {PeFieldProblem.Hex(headerSize)}", imageSize);
        if (entry == 0 || entry >= imageSize)
            return Invalid(out problem, "entryRva", "nonzero RVA inside SizeOfImage", entry);
        if (preferredBase == 0)
            return Invalid(out problem, "preferredImageBase", "nonzero", preferredBase);
        if (!PowerOfTwo(sectionAlignment))
            return Invalid(out problem, "sectionAlignment", "power of two", sectionAlignment);
        if (!PowerOfTwo(fileAlignment))
            return Invalid(out problem, "fileAlignment", "power of two", fileAlignment);

        var sections = new PeSection[count];
        uint previousEnd = headerSize;
        for (int i = 0; i < count; i++)
        {
            var row = header.Slice(sectionTable + i * 40, 40);
            var name = Encoding.Latin1.GetString(row[..8]).TrimEnd('\0');
            var section = new PeSection(name, Le.U32(row, 12), Le.U32(row, 8), Le.U32(row, 20),
                Le.U32(row, 16), Le.U32(row, 36));
            if (section.Rva < previousEnd || section.Rva >= imageSize || section.Rva % sectionAlignment != 0)
                return Invalid(out problem, "section.rva", "aligned, after the previous range and inside SizeOfImage", section.Rva, i, name);
            if (section.Extent == 0 || section.Extent > imageSize - section.Rva)
                return Invalid(out problem, "section.extent", "nonzero range within SizeOfImage", section.Extent, i, name);
            if (section.FileSize > 0 && section.FileOffset < headerSize)
                return Invalid(out problem, "section.fileOffset", "raw data starts at or after SizeOfHeaders", section.FileOffset, i, name);
            ulong rawEnd = (ulong)section.FileOffset + section.FileSize;
            if (section.FileSize > 0 && fileSize is long length && rawEnd > (ulong)length)
                return Invalid(out problem, "section.fileEnd", "raw data ends inside the disk file", rawEnd, i, name);
            previousEnd = section.Rva + section.Extent;
            sections[i] = section;
        }
        if (!sections.Any(section => section.IsExecutable && section.Contains(entry, 1)))
            return Invalid(out problem, "entryRva", "inside an executable section", entry);
        return new PeImage(Le.U32(header, pe + 8), preferredBase, imageSize, headerSize, entry,
            sectionAlignment, fileAlignment, characteristics, dllCharacteristics, pe, optionalSize, tableEnd, sections);
    }

    private static PeImage? Invalid(out PeFieldProblem? problem, string field, string expected, ulong observed,
        int? sectionIndex = null, string? sectionName = null)
    {
        problem = new(field, expected, PeFieldProblem.Hex(observed), sectionIndex,
            sectionName is null ? null : PeFieldProblem.Label(sectionName));
        return null;
    }

    private static bool PowerOfTwo(uint value) => value != 0 && (value & (value - 1)) == 0;
}

internal sealed record VtableDefinition(uint Rva, uint FirstFunction, params VtableSlot[] AdditionalSlots);
internal readonly record struct VtableSlot(uint Offset, uint FunctionRva);
internal sealed record VitalsLayout(uint ModuleBag, uint Slot, uint Owner, VtableDefinition Vtable,
    uint StartOffset, int ReadLength, int Health, int Focus, int Stamina, int HealthReference);
internal sealed record RequestsLayout(uint Slot, uint Owner, VtableDefinition Vtable, uint Self, uint Primary, uint RawStatus);
internal sealed record GripLayout(uint Offset, int OneHanded, int TwoHandedOff, int TwoHandedMain);
internal sealed record EquipmentLayout(uint PlayerDataPointer, VtableDefinition PlayerDataType, uint EmbeddedEquipment,
    VtableDefinition EquipmentType, uint Owner, uint RuntimeAssemblyPointer, uint MainSelector, uint OffSelector, uint ParamRows,
    uint SlotsPerHand, int MaxWeaponId, GripLayout? Grip);
internal sealed record FixtureActionsLayout(uint Pointer, uint Mask);
internal sealed record TelemetryLayout(uint WorldSlot, uint LocalPlayer, VtableDefinition WorldVtable,
    VtableDefinition PlayerVtable, VitalsLayout Vitals, RequestsLayout? Requests = null,
    EquipmentLayout? Equipment = null, FixtureActionsLayout? FixtureActions = null);

internal sealed record CodeEvidence(string Name, uint Rva, string Hex);
internal sealed record BuildProfile(string Name, Version Version, long FileSize, string Sha256, TelemetryLayout Layout,
    IReadOnlyList<CodeEvidence> Anchors, MenuCalibrationLayout? MenuCalibration = null,
    TraceDefinition<WeaponParamLayout>? WeaponTrace = null, TraceDefinition<ActionTraceLayout>? ActionTrace = null,
    TraceDefinition<FlaskLayout>? FlaskTrace = null, TraceDefinition<uint>? BoltTrace = null,
    TraceDefinition<ModuleProbeLayout>? AnimationEndTrace = null);
internal sealed record ImageMetadata(string Name, string? Version, long? FileSize, string? Sha256, uint? ImageSize);
internal sealed record ImageVerification(TelemetryIssue Issue, ImageMetadata Metadata, VerifiedImage? Image = null);
internal sealed record VerifiedImage(BuildProfile Profile, PeImage Headers, MappedEvidence Core,
    VerifiedMenuCalibration? MenuCalibration, VerifiedTrace<WeaponParamLayout>? WeaponTrace = null,
    VerifiedTrace<ActionTraceLayout>? ActionTrace = null, VerifiedTrace<FlaskLayout>? FlaskTrace = null,
    VerifiedTrace<uint>? BoltTrace = null, VerifiedTrace<ModuleProbeLayout>? AnimationEndTrace = null);
internal sealed record TraceDefinition<T>(T Layout, CalibrationAnchor[] Anchors, VtableDefinition[] Tables,
    uint? RootRva = null);
internal sealed record VerifiedTrace<T>(T Layout, MappedEvidence Evidence);
internal sealed record MappedEvidence(IReadOnlyList<MappedAnchor> Anchors, IReadOnlyList<ImageFunctionPointer> VtableEntries);
internal sealed record VerifiedCalibrationGroup(CalibrationGroup Layout, MappedEvidence Evidence);
internal sealed record VerifiedMenuCalibration(VerifiedCalibrationGroup Pause, VerifiedCalibrationGroup Menu);
internal sealed record MappedAnchor(int Index, string Name, uint Rva, byte[] Bytes);
internal readonly record struct ImageFunctionPointer(uint Rva, uint FunctionRva, uint TableRva, uint SlotOffset);

internal static class ImageGate
{
    public static ImageVerification VerifyInstalled(ExecutableFile file, BuildProfile? profile = null, Func<Version?>? readVersion = null)
    {
        try
        {
            return Verify(file.Stream, readVersion is null ? file.ReadVersion() : readVersion(), profile ?? NightreignBuild.Supported);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return new(TelemetryIssue.ImageUnavailable, new(NightreignBuild.Supported.Name, null, null, null, null));
        }
    }

    public static ImageVerification Verify(Stream file, Version? actualVersion, BuildProfile profile)
    {
        var observed = new ImageMetadata(profile.Name, actualVersion?.ToString(), file.Length, null, null);
        if (profile.Version != actualVersion)
            return new(TelemetryIssue.UnsupportedVersion, observed);
        if (profile.FileSize != file.Length)
            return new(TelemetryIssue.ImageSizeMismatch, observed);

        byte[] header = new byte[(int)Math.Min(file.Length, PeImage.MaxHeaderSize)];
        file.Position = 0;
        file.ReadExactly(header);
        if (PeImage.ParseDisk(header, file.Length) is not PeImage headers)
            return new(TelemetryIssue.InvalidPe, observed);

        file.Position = 0;
        var fingerprint = Convert.ToHexString(SHA256.HashData(file));
        observed = observed with { Sha256 = fingerprint, ImageSize = headers.ImageSize };
        if (!string.Equals(fingerprint, profile.Sha256, StringComparison.OrdinalIgnoreCase))
            return new(TelemetryIssue.FingerprintMismatch, observed);

        var layout = profile.Layout;
        if (!WritableSlot(layout.WorldSlot) || profile.Anchors.Count == 0)
            return new(TelemetryIssue.DiskEvidenceMismatch, observed);

        var anchors = new List<MappedAnchor>(profile.Anchors.Count);
        for (int index = 0; index < profile.Anchors.Count; index++)
        {
            var definition = profile.Anchors[index];
            byte[] expected = Convert.FromHexString(definition.Hex);
            if (ReadAnchor(definition.Rva, expected.Length) is not byte[] actual || !actual.AsSpan().SequenceEqual(expected))
                return new(TelemetryIssue.DiskEvidenceMismatch, observed);
            anchors.Add(new(index, definition.Name, definition.Rva, expected));
        }

        var tables = new List<VtableDefinition> { layout.WorldVtable, layout.PlayerVtable, layout.Vitals.Vtable };
        if (layout.Requests is RequestsLayout requests)
            tables.Add(requests.Vtable);
        if (layout.Equipment is EquipmentLayout equipment)
        {
            tables.Add(equipment.PlayerDataType);
            tables.Add(equipment.EquipmentType);
        }
        var entries = new List<ImageFunctionPointer>();
        foreach (var table in tables)
            if (!VerifyVtable(table, entries))
                return new(TelemetryIssue.DiskEvidenceMismatch, observed);

        VerifiedMenuCalibration? menuCalibration = null;
        if (profile.MenuCalibration is MenuCalibrationLayout calibration)
        {
            if (VerifyCalibrationGroup(calibration.Pause) is not VerifiedCalibrationGroup pause
                || VerifyCalibrationGroup(calibration.Menu) is not VerifiedCalibrationGroup menu)
                return new(TelemetryIssue.DiskEvidenceMismatch, observed);
            menuCalibration = new(pause, menu);
        }
        return new(TelemetryIssue.None, observed, new VerifiedImage(profile, headers, new(anchors, entries), menuCalibration,
            VerifyTrace(profile.WeaponTrace), VerifyTrace(profile.ActionTrace), VerifyTrace(profile.FlaskTrace),
            VerifyTrace(profile.BoltTrace), VerifyTrace(profile.AnimationEndTrace)));

        VerifiedTrace<T>? VerifyTrace<T>(TraceDefinition<T>? definition) =>
            definition is not null && VerifyOptionalGroup(definition.RootRva, definition.Anchors, definition.Tables) is { } evidence
                ? new(definition.Layout, evidence) : null;

        VerifiedCalibrationGroup? VerifyCalibrationGroup(CalibrationGroup group) =>
            VerifyOptionalGroup(group.RootRva, group.Anchors, [group.Type]) is { } evidence ? new(group, evidence) : null;

        MappedEvidence? VerifyOptionalGroup(uint? rootRva, IReadOnlyList<CalibrationAnchor> definitions,
            IReadOnlyList<VtableDefinition> groupTables)
        {
            if ((rootRva is uint root && !WritableSlot(root)) || definitions.Count == 0)
                return null;
            var groupAnchors = new List<MappedAnchor>(definitions.Count);
            foreach (var anchor in definitions)
            {
                if (ReadAnchor(anchor.Rva, anchor.Size) is not byte[] actual
                    || !string.Equals(Convert.ToHexString(SHA256.HashData(actual)), anchor.Sha256, StringComparison.Ordinal))
                    return null;
                groupAnchors.Add(new(anchor.Index, anchor.Name, anchor.Rva, actual));
            }
            var groupEntries = new List<ImageFunctionPointer>();
            foreach (var table in groupTables)
                if (!VerifyVtable(table, groupEntries))
                    return null;
            return new(groupAnchors, groupEntries);
        }

        bool WritableSlot(uint rva) => rva % 8 == 0
            && headers.SectionAt(rva, 8) is { IsWritable: true, IsReadable: true, IsExecutable: false };

        byte[]? ReadAnchor(uint rva, int size)
        {
            if (size is < 1 or > 512 || headers.SectionAt(rva, (uint)size) is not { IsExecutable: true }
                || headers.FileOffset(rva, (uint)size) is not long offset)
                return null;
            byte[] actual = new byte[size];
            file.Position = offset;
            file.ReadExactly(actual);
            return actual;
        }

        bool VerifyVtable(VtableDefinition table, List<ImageFunctionPointer> verified)
        {
            if (!VerifyVtableEntry(table.Rva, 0, table.FirstFunction, verified))
                return false;
            foreach (var slot in table.AdditionalSlots)
                if (!VerifyVtableEntry(table.Rva, slot.Offset, slot.FunctionRva, verified))
                    return false;
            return true;
        }

        bool VerifyVtableEntry(uint tableRva, uint slotOffset, uint functionRva, List<ImageFunctionPointer> verified)
        {
            ulong entryRva = (ulong)tableRva + slotOffset;
            if (entryRva > uint.MaxValue)
                return false;
            uint rva = (uint)entryRva;
            if (rva % 8 != 0 || headers.SectionAt(rva, 8) is not
                { IsReadable: true, IsExecutable: false, IsWritable: false }
                || headers.SectionAt(functionRva, 1) is not { IsExecutable: true }
                || headers.FileOffset(rva, 8) is not long offset || headers.PreferredBase > ulong.MaxValue - functionRva)
                return false;
            Span<byte> slot = stackalloc byte[8];
            file.Position = offset;
            file.ReadExactly(slot);
            if (Le.U64(slot, 0) != headers.PreferredBase + functionRva)
                return false;
            verified.Add(new(rva, functionRva, tableRva, slotOffset));
            return true;
        }
    }
}
