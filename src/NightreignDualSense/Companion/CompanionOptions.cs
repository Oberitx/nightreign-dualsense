using System.Globalization;
using NightreignDualSense.Telemetry;

namespace NightreignDualSense.Companion;

internal sealed record CompanionOptions(Backend? RequestedBackend, int? DeviceIndex, TelemetryOptions Telemetry, string? ReplayPath,
    bool AssumeRoundtable, bool MockReleased, PulseRoute MockRoute, string? DszOverride = null)
{
    public static CompanionOptions? Parse(string[] args)
    {
        Backend? backend = null;
        string? dsz = null;
        int? deviceIndex = null;
        string? replay = null;
        PulseRoute? route = null;
        bool roundtable = false, released = false;
        var telemetryArgs = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i++)
        {
            string flag = args[i];
            if (!seen.Add(flag))
                return null;
            if (flag is "--assume-roundtable" or "--mock-released")
            {
                roundtable |= flag == "--assume-roundtable";
                released |= flag == "--mock-released";
                continue;
            }
            if (++i >= args.Length)
                return null;
            string value = args[i];
            switch (flag)
            {
                case "--backend" when value == "auto": break;
                case "--backend" when CommandOptions.ParseBackend(value) is Backend known: backend = known; break;
                case "--dsz-path" when CommandOptions.DszPath(value) is string path: dsz = path; break;
                case "--device-index" when Index(value) is int index: deviceIndex = index; break;
                case "--replay" when !string.IsNullOrWhiteSpace(value): replay = value; break;
                case "--mock-route" when Route(value) is PulseRoute mock: route = mock; break;
                case "--seconds" or "--exe" or "--pid": telemetryArgs.AddRange([flag, value]); break;
                default: return null;
            }
        }
        if (dsz is not null && (backend != Backend.Dsz || replay is not null))
            return null;
        if (replay is null ? roundtable || released || route.HasValue || backend == Backend.Legacy && deviceIndex.HasValue
            : telemetryArgs.Count != 0 || deviceIndex.HasValue || route.HasValue && backend == Backend.Legacy
              || released && !roundtable)
            return null;
        return TelemetryOptions.Parse([.. telemetryArgs]) is TelemetryOptions telemetry
            ? new(backend, deviceIndex, telemetry, replay, roundtable, released, route ?? PulseRoute.Pcm, dsz) : null;
    }

    public static int? Index(string value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int index)
        && index is >= 0 and < 32 ? index : null;

    private static PulseRoute? Route(string value) => value switch
    {
        "bt" => PulseRoute.Pcm,
        "usb" => PulseRoute.UsbRumble,
        "bt-inactive" => PulseRoute.UnconfirmedPcmRumble,
        _ => null
    };

    public static EndpointIdentity? SelectOwner(OwnerObservation observation, Backend? requested, int? deviceIndex) =>
        observation is { State: OwnerState.Verified, Identity: { Port: CommandOptions.DefaultPort } owner }
        && (requested is null || requested == owner.Backend) && (deviceIndex is null || owner.Backend == Backend.Dsz)
        ? owner : null;
}
