// Legacy JSON schema only. Original-game telemetry always emits null.
namespace NightreignDualSense.Telemetry;

internal sealed record RuntimeDiagnostic(string Name, string? Version, bool? Present, bool? HashMatchedAtPreflight);
internal sealed record RunDiagnostic(bool SourceProfilePresent, string? SourceProfileFormat, int? PackageSections,
    int? NativeSections, string? Provider, string? ProviderVersion, string? ProviderStatus,
    bool? RuntimeProfilePresent, bool LoadContractPresent, string? Materialization,
    bool? RecordedGameMatchesDisk, DateTimeOffset? PreflightUtc, IReadOnlyList<RuntimeDiagnostic> Runtime);
internal sealed record LauncherDiagnostic(string Attribution, string? ReleaseVersion, string? ContentVersion,
    string? ActiveProfile, string? ProfileMode, RunDiagnostic? LatestInspectedRun);
