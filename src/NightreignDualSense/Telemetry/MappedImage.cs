using System.Text.Json.Serialization;

namespace NightreignDualSense.Telemetry;

internal sealed record MappedDetails(string Reason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] uint? Rva = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Field = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Expected = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Observed = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? SectionIndex = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SectionName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MemoryReadStatus? ReadStatus = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ExpectedBytes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ulong? ActualBytes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? WindowsError = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Anchor = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? AnchorIndex = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] uint? VtableRva = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] uint? SlotOffset = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] uint? ExpectedTargetRva = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] uint? ObservedTargetRva = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] uint? ReportedModuleSize = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MappedDetails>? PauseFailures = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MappedDetails>? MenuFailures = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FileTypeObservation? SlotObservation = null)
{
    public static MappedDetails ReadFailure(string reason, uint rva, int expectedBytes, MemoryRead read) =>
        new(reason, Rva: rva, ReadStatus: read.Status, ExpectedBytes: expectedBytes, ActualBytes: read.Count,
            WindowsError: read.WindowsError);
}

internal sealed record MappedFailure(TelemetryIssue Issue, MappedDetails? Details = null);
internal enum FileTypeObservation { NoStableRead, NullPointer, PreferredBaseExpected, OtherOutsideImage, WrongInImage }
internal enum MappedHeaderBase { DiskPreferred, ModuleBase }

internal sealed class MappedGame
{
    private readonly VerifiedImage image;
    private readonly ITelemetryTarget target;
    private readonly ulong imageBase;
    private readonly uint reportedSize;
    private readonly byte[] header;

    private readonly uint? diagnosticTable;

    public MappedGame(VerifiedImage image, ITelemetryTarget target, bool diagnoseFileType = false)
    {
        this.image = image;
        if (diagnoseFileType)
            diagnosticTable = image.WeaponTrace?.Layout.FileType.Rva;
        this.target = target;
        imageBase = target.ImageBase;
        reportedSize = target.ImageSize;
        header = new byte[image.Headers.SectionTableEnd];
        Memory = new MemoryView(target, imageBase, image.Headers.ImageSize);
    }

    public MemoryView Memory { get; }
    public VerifiedMenuCalibration? MenuCalibration => image.MenuCalibration;
    public MappedHeaderBase HeaderBase { get; private set; }

    public TelemetryIssue CheckIdentity() => target.CheckIdentity();

    public MappedFailure? Verify()
    {
        var identity = CheckIdentity();
        if (identity != TelemetryIssue.None)
            return new(identity);
        if (CheckRange() is MappedDetails range)
            return Failure(TelemetryIssue.MappedRangeInvalid, range);

        var headerRead = Memory.ReadImage(0, header);
        if (!headerRead.Complete)
            return Failure(TelemetryIssue.MappedHeaderMismatch, MappedDetails.ReadFailure("headerReadFailed", 0, header.Length, headerRead));
        if (PeImage.ParseMapped(header, out var problem) is not PeImage mapped)
            return HeaderFailure("headerParseFailed", problem!);
        if (image.Headers.FirstMappingDifference(mapped, imageBase) is PeFieldProblem difference)
            return HeaderFailure("headerFieldMismatch", difference);

        Span<byte> scratch = stackalloc byte[512];
        foreach (var anchor in image.Core.Anchors)
            if (CheckAnchor(anchor, scratch) is MappedDetails details)
                return Failure(TelemetryIssue.MappedAnchorMismatch, details);
        foreach (var entry in image.Core.VtableEntries)
            if (CheckVtableEntry(entry, scratch, false, out _) is MappedDetails details)
                return Failure(TelemetryIssue.MappedAnchorMismatch, details);
        HeaderBase = mapped.PreferredBase == image.Headers.PreferredBase ? MappedHeaderBase.DiskPreferred : MappedHeaderBase.ModuleBase;
        return null;
    }

    // Companion requires Core plus Menu; Pause is an independent calibration group.
    public MappedFailure? VerifyMenu(VerifiedCalibrationGroup menu)
    {
        if (Verify() is MappedFailure core)
            return core;
        var failures = CheckGroup(menu.Evidence);
        return failures is null ? null : Failure(TelemetryIssue.MappedAnchorMismatch,
            new("menuGroupRejected", MenuFailures: failures));
    }

    public MappedFailure? VerifyCalibration(VerifiedMenuCalibration calibration, out IReadOnlyList<MappedDetails>? pauseFailures,
        out IReadOnlyList<MappedDetails>? menuFailures)
    {
        pauseFailures = menuFailures = null;
        if (Verify() is MappedFailure failure)
            return failure;

        pauseFailures = CheckGroup(calibration.Pause.Evidence);
        menuFailures = CheckGroup(calibration.Menu.Evidence);
        return pauseFailures is not null && menuFailures is not null
            ? Failure(TelemetryIssue.MappedAnchorMismatch,
                new("calibrationGroupsRejected", PauseFailures: pauseFailures, MenuFailures: menuFailures))
            : null;
    }

    public IReadOnlyList<MappedDetails>? CheckGroup(MappedEvidence group) => CheckGroup(group, out _);

    public IReadOnlyList<MappedDetails>? CheckGroup(MappedEvidence group, out bool getterChanged) =>
        CheckGroup(group, out getterChanged, out _);

    public IReadOnlyList<MappedDetails>? CheckGroup(MappedEvidence group, out bool getterChanged, out bool fileDestructorChanged)
    {
        fileDestructorChanged = false;
        getterChanged = false;
        Span<byte> scratch = stackalloc byte[512];
        List<MappedDetails>? failures = null;
        foreach (var anchor in group.Anchors)
        {
            if (CheckAnchor(anchor, scratch) is not MappedDetails details)
                continue;
            // ReadHero reads data directly. Only the disk-verified getter body may differ.
            if (details.Reason == "anchorByteMismatch" && anchor is { Index: 130, Bytes.Length: 20 }
                && group == image.ActionTrace?.Evidence && group.VtableEntries.Any(slot =>
                    slot.TableRva == image.Profile.Layout.PlayerVtable.Rva && slot.SlotOffset == 0x178
                    && slot.FunctionRva == anchor.Rva))
                getterChanged = true;
            else
                (failures ??= []).Add(details);
        }
        foreach (var entry in group.VtableEntries)
        {
            // ParamFile is read directly. Never call or follow the deleting destructor.
            bool destructor = ReferenceEquals(group, image.WeaponTrace?.Evidence)
                && entry.TableRva == image.WeaponTrace.Layout.FileType.Rva
                && entry is { SlotOffset: 8, FunctionRva: 0x12ff60 };
            if (CheckVtableEntry(entry, scratch, destructor, out bool changed) is MappedDetails details)
                (failures ??= []).Add(details);
            fileDestructorChanged |= changed;
        }
        return failures;
    }

    private MappedDetails? CheckAnchor(MappedAnchor anchor, Span<byte> scratch)
    {
        var bytes = scratch[..anchor.Bytes.Length];
        var read = Memory.ReadImage(anchor.Rva, bytes);
        if (!read.Complete)
            return MappedDetails.ReadFailure("anchorReadFailed", anchor.Rva, bytes.Length, read) with
            { Anchor = anchor.Name, AnchorIndex = anchor.Index };
        return bytes.SequenceEqual(anchor.Bytes) ? null
            : new("anchorByteMismatch", Rva: anchor.Rva, Anchor: anchor.Name, AnchorIndex: anchor.Index);
    }

    private MappedDetails? CheckVtableEntry(ImageFunctionPointer entry, Span<byte> scratch, bool destructor, out bool changed)
    {
        changed = false;
        const int pointerSize = 8;
        var read = Memory.ReadImage(entry.Rva, scratch[..pointerSize]);
        MappedDetails details;
        if (!read.Complete)
            details = MappedDetails.ReadFailure("vtableReadFailed", entry.Rva, pointerSize, read);
        else
        {
            ulong address = Le.U64(scratch, 0);
            // Always resolve relocated pointers from the checked module base.
            if (address < imageBase || address - imageBase >= image.Headers.ImageSize)
                details = new("vtableTargetOutsideImage");
            else
            {
                uint rva = (uint)(address - imageBase);
                if (rva == entry.FunctionRva)
                    return null;
                details = new("vtableTargetMismatch", ObservedTargetRva: rva);
            }
        }
        bool diagnose = entry.TableRva == diagnosticTable;
        if (diagnose || (destructor && details.Reason == "vtableTargetOutsideImage"))
        {
            var observation = FileTypeObservation.NoStableRead;
            if (read.Complete)
            {
                ulong first = Le.U64(scratch, 0);
                var repeat = Memory.ReadImage(entry.Rva, scratch[..pointerSize]);
                if (repeat.Complete && first == Le.U64(scratch, 0))
                    observation = first == 0 ? FileTypeObservation.NullPointer
                        : first == image.Headers.PreferredBase + entry.FunctionRva ? FileTypeObservation.PreferredBaseExpected
                        : details.ObservedTargetRva.HasValue ? FileTypeObservation.WrongInImage
                        : FileTypeObservation.OtherOutsideImage;
            }
            if (destructor && details.Reason == "vtableTargetOutsideImage"
                && observation == FileTypeObservation.OtherOutsideImage && MemoryView.Range(Le.U64(scratch, 0), 1))
            {
                changed = true;
                return null;
            }
            if (diagnose)
                details = details with { SlotObservation = observation, ObservedTargetRva = null };
        }
        return details with { Rva = entry.Rva, VtableRva = entry.TableRva, SlotOffset = entry.SlotOffset, ExpectedTargetRva = entry.FunctionRva };
    }

    private MappedDetails? CheckRange()
    {
        uint size = image.Headers.ImageSize;
        uint alignment = image.Headers.SectionAlignment;
        ulong roundedSize = ((ulong)size + alignment - 1) / alignment * alignment;
        if (reportedSize != size && reportedSize != roundedSize)
            return new("moduleExtentMismatch", Field: "moduleSize",
                Expected: $"{PeFieldProblem.Hex(size)} or {PeFieldProblem.Hex(roundedSize)}", Observed: PeFieldProblem.Hex(reportedSize));
        if (imageBase % 0x1000 != 0 || !MemoryView.Range(imageBase, reportedSize))
            return new("moduleAddressRangeInvalid");
        if (target.ImageBase != imageBase || target.ImageSize != reportedSize)
            return new("moduleRangeChanged");
        return null;
    }

    private MappedFailure Failure(TelemetryIssue issue, MappedDetails details) =>
        new(issue, details with { ReportedModuleSize = reportedSize });

    private MappedFailure HeaderFailure(string reason, PeFieldProblem problem) => Failure(TelemetryIssue.MappedHeaderMismatch,
        new(reason, Rva: 0, Field: problem.Field, Expected: problem.Expected, Observed: problem.Observed,
            SectionIndex: problem.SectionIndex, SectionName: problem.SectionName));
}
