using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace NightreignDualSense.Telemetry;

internal static class PreflightCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        if (args is ["--offline", var path])
        {
            var audit = PreflightAudit.Assess(File.ReadLines(path, new UTF8Encoding(false, true)), null);
            Console.WriteLine(audit.Report);
            return audit.Allow ? 0 : 3;
        }
        if (args is ["--live", ..] && LiveArgs(args[1..]) is { } flags)
        {
            string prefix = Path.Combine(Path.GetTempPath(), $"nightreign-preflight-{Guid.NewGuid():N}");
            Console.WriteLine($"Return to the game for five seconds. Log: {prefix}.jsonl");
            var audit = await CaptureAsync(prefix, flags, Environment.ProcessPath!);
            Console.WriteLine(audit.Report);
            return audit.Allow ? 0 : 3;
        }
        Console.WriteLine("preflight --live [--rate-hz 120|60] [--exe PATH] [--pid PID] | preflight --offline FILE.jsonl");
        return args is ["--help"] ? 0 : 2;
    }

    internal static string[]? LiveArgs(string[] args)
    {
        for (int i = 0; i < args.Length; i += 2)
            if (args[i] is not ("--rate-hz" or "--exe" or "--pid"))
                return null;
        string[] rate = args.Contains("--rate-hz") ? [] : ["--rate-hz", "120"];
        string[] flags = ["--weapon-classes", "--action-candidates", "--diagnose-file-type", "--seconds", "5", .. rate, .. args];
        return TelemetryOptions.Parse(flags) is { RateHz: 60 or 120 } ? flags : null;
    }

    internal static string SafeError(string line)
    {
        if (Regex.IsMatch(line,
            @"\AINFO ParamIndex read failed \(site=(order|descriptors|entry), status=(OutOfRange|Failed|ByteCountMismatch), " +
            @"offset=[0-9]{1,7}, expected=[0-9]{1,5}, actual=[0-9]{1,5}, winErr=-?[0-9]{1,10}, " +
            @"rows=[0-9]{1,5}, indexCount=[0-9]{1,5}, descSize=(12|24), fileSize=[0-9]{1,8}, " +
            @"indexOffset=[0-9]{1,8}, fmt=[0-9]{1,3}, flags=[0-9]{1,3}\)\.\z"))
            return line;
        if (line is ActionCandidateReader.GetterInfo or WeaponClassReader.DestructorInfo or TelemetryCommand.ModuleAccessDenied
            or "Telemetry: no running nightreign.exe matched the trusted image."
            or "Telemetry: multiple processes matched the trusted image. Select the exact PID with --pid.")
            return line;
        foreach (var issue in Enum.GetValues<TelemetryIssue>())
        {
            foreach (string stage in new[] { "disk", "process", "mappedImage" })
                if (line == $"Telemetry: {stage} gate stopped collection ({issue}).")
                    return line;
            if (line.StartsWith($"Telemetry mappedImage gate stopped ({issue}, ", StringComparison.Ordinal))
                return $"Telemetry mappedImage gate stopped ({issue}, [redacted]). See JSONL.";
        }
        return "[redacted]";
    }

    internal static async Task<PreflightResult> CaptureAsync(string prefix, string[] flags, string executable)
    {
        static FileStream New(string file) => new(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        string path = prefix + ".jsonl";
        using var summary = new StreamWriter(New(prefix + ".report.txt")) { AutoFlush = true };
        using var errors = new StreamWriter(New(prefix + ".stderr.txt"));
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(PreflightCommand).Assembly.Location);
        start.ArgumentList.Add("telemetry-log");
        foreach (string flag in flags)
            start.ArgumentList.Add(flag);
        int exit;
        await using (var file = New(path))
        {
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start telemetry.");
            var stderr = process.StandardError.ReadToEndAsync();
            await process.StandardOutput.BaseStream.CopyToAsync(file);
            await process.WaitForExitAsync();
            exit = process.ExitCode;
            summary.WriteLine($"telemetryExit={exit}");
            using var reader = new StringReader(await stderr);
            while (reader.ReadLine() is string line)
            {
                string safe = SafeError(line);
                errors.WriteLine(safe);
                if (safe == TelemetryCommand.ModuleAccessDenied)
                    Console.Error.WriteLine(safe);
            }
        }
        var audit = PreflightAudit.Assess(File.ReadLines(path, new UTF8Encoding(false, true)), exit);
        summary.WriteLine(audit.Report);
        return audit;
    }
}
