using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using NightreignDualSense.Companion;
using NightreignDualSense.Telemetry;

namespace NightreignDualSense;

internal sealed record PortableConfig(string? Game = null, string? Dsz = null)
{
    public static PortableConfig Read(string path)
    {
        try { return JsonSerializer.Deserialize<PortableConfig>(File.ReadAllText(path)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this));
    }
}

internal static class Portable
{
    internal static bool IsLaunch(string[] args) => args.Length == 0;

    internal static IEnumerable<string> Libraries(string text) =>
        Regex.Matches(text, """(?im)^\s*"(?:path|\d+)"\s*"([^"\r\n]+)"\s*$""")
            .Select(m => m.Groups[1].Value.Replace(@"\\", @"\")).Where(Path.IsPathFullyQualified);

    internal static string? Find(IEnumerable<string?> paths, string name) =>
        paths.FirstOrDefault(p => p != null && Path.IsPathFullyQualified(p)
            && name.Equals(Path.GetFileName(p), StringComparison.OrdinalIgnoreCase)
            && WindowsEndpointResolver.IsLocalExe(p) && File.Exists(p));

    private static IEnumerable<string> Running(string name)
    {
        var paths = new List<string>();
        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                try { if (process.MainModule?.FileName is string file) paths.Add(file); }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException
                    or NotSupportedException or UnauthorizedAccessException) { }
            }
        }
        return paths;
    }

    private static IEnumerable<string> Steam()
    {
        if (!OperatingSystem.IsWindows()) yield break;
        foreach (var (key, value) in new[] { (@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath"),
            (@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath") })
        {
            string? root;
            try { root = Registry.GetValue(key, value, null) as string; }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException) { continue; }
            if (string.IsNullOrWhiteSpace(root)) continue;
            string vdf = "";
            try { vdf = File.ReadAllText(Path.Combine(root, @"steamapps\libraryfolders.vdf")); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
            foreach (var library in Libraries(vdf).Prepend(root))
                yield return Path.Combine(library.Replace('/', Path.DirectorySeparatorChar), @"steamapps\common\ELDEN RING NIGHTREIGN\Game\nightreign.exe");
        }
    }

    private static void Line(string message, ConsoleColor color = ConsoleColor.Cyan)
    {
        if (!Console.IsOutputRedirected) Console.ForegroundColor = color;
        Console.WriteLine("  " + message);
        if (!Console.IsOutputRedirected) Console.ResetColor();
    }

    private static string Ask(string prompt)
    {
        Line(prompt, ConsoleColor.Yellow);
        Console.Write("  > ");
        return Console.ReadLine()?.Trim().Trim('"') ?? throw new OperationCanceledException();
    }

    public static async Task<int> RunAsync()
    {
        Line("━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━");
        Line($"  NIGHTREIGN    /    黑夜君临     ·     DualSense   {typeof(Portable).Assembly.GetName().Version!.ToString(3)}", ConsoleColor.White);
        Line("━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━");
        Line("仅限获准的离线、无 EAC 环境。请先启动 DSZ 或旧版 DualSenseX。", ConsoleColor.Yellow);
        Line("外部只读 · 不注入 DLL · 不修改游戏内存", ConsoleColor.Gray);
        Line("Ctrl+C 或关闭窗口时尝试卸力停震，推荐使用 Ctrl+C。\n", ConsoleColor.Gray);
        try
        {
            int result = await StartAsync();
            if (result == 0) return 0;
            Line("连接已结束。请检查游戏版本、运行权限和后端连接，松开扳机后重试。", ConsoleColor.Yellow);
        }
        catch (OperationCanceledException) { return 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception or System.Net.Sockets.SocketException or ArgumentException)
        {
            Line($"启动失败（{e.GetType().Name}）。请核对路径、文件权限和 UDP 监听。", ConsoleColor.Yellow);
        }
        if (!Console.IsInputRedirected) Ask("按回车退出。");
        return 2;
    }

    private static async Task<int> StartAsync()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NightreignDualSense", "nightreign-dualsense.json");
        var config = PortableConfig.Read(path);
        bool remember = false;
        Line("01   连接手柄后端     /     UDP 6969");
        string? manual = null;
        bool legacy = false;
        Backend backend;
        string? dsz;
        while (true)
        {
            dsz = Find(Running("dsz").Cast<string?>().Concat([manual, CommandOptions.DefaultDsz,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"DSZ\dsz.exe"),
                config.Dsz]), "dsz.exe");
            using var resolver = new CommandOptions(6969, null, null, dsz, null, false, null).MakeResolver();
            if (resolver.Resolve(6969).Identity is EndpointIdentity owner && (!legacy || owner.Backend == Backend.Legacy))
            {
                backend = owner.Backend;
                Line($"     已连接 {backend}  {owner.Version}", ConsoleColor.White);
                break;
            }
            var input = Ask("请先启动 DSZ（打开 UDP 6969），回车重试。也可拖入 dsz.exe 或输入 legacy。");
            legacy = input.Equals("legacy", StringComparison.OrdinalIgnoreCase);
            if (input.Length > 0 && !legacy)
            {
                manual = Find([input], "dsz.exe");
                if (manual == null) Line("请选择本地磁盘上的 dsz.exe。", ConsoleColor.Yellow);
                else remember = true;
            }
            if (legacy) Line("请启动旧版 DualSenseX 并检查其位置文件。旧版无法查询设备。");
        }

        Line("\n  02   核对原版游戏     /     1.3.3.0");
        var game = Find(Running("nightreign").Concat(Steam()).Append(config.Game), "nightreign.exe");
        while (game == null)
        {
            game = Find([Ask("未找到游戏。请拖入或粘贴本地 nightreign.exe 完整路径。")], "nightreign.exe");
            remember = true;
        }
        using (var file = ExecutableFile.Open(game))
        {
            var issue = file == null ? TelemetryIssue.ImageUnavailable :
                ImageGate.VerifyInstalled(file, NightreignBuild.CompanionTrace).Issue;
            if (issue != TelemetryIssue.None)
            {
                Line($"镜像校验未通过（{issue}）。仅支持原版 1.3.3.0，已停止连接。", ConsoleColor.Yellow);
                return 2;
            }
        }
        Line("     版本与文件指纹一致", ConsoleColor.White);
        if (remember && Ask("记住本次路径？仅保存在本机。输入 y 保存，回车跳过。").Equals("y", StringComparison.OrdinalIgnoreCase))
        {
            try { new PortableConfig(game, dsz).Save(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { Line("无法保存配置，本次仍可继续。", ConsoleColor.Yellow); }
        }
        Line("     正在等待原版黑夜君临启动……（按 Ctrl+C 退出）");
        while (true)
        {
            var processes = Process.GetProcessesByName("nightreign");
            foreach (var process in processes) process.Dispose();
            if (processes.Length != 0) break;
            await Task.Delay(1000);
        }

        Line("\n  03   选择手柄");
        int? index = null;
        if (backend == Backend.Dsz)
        {
            using var resolver = new CommandOptions(6969, backend, null, dsz, null, false, null).MakeResolver();
            if (resolver.Resolve(6969).Identity is not EndpointIdentity { Backend: Backend.Dsz } current) return 2;
            var endpoint = new BoundEndpoint(resolver, current);
            using var udp = new GuardedUdp(endpoint);
            var reply = await udp.QueryAsync(TimeSpan.FromMilliseconds(200));
            if (!endpoint.Revalidate() || reply.Status is not DszStatus status || status.Devices.Count == 0)
            {
                Line("没有可用设备。请检查 DSZ 状态和手柄连接。", ConsoleColor.Yellow);
                return 2;
            }
            foreach (var device in status.Devices) Line($"     {device.Index}  ·  {device.Connection}  /  {device.Route}");
            if (status.Devices.Count == 1) index = status.Devices[0].Index;
            while (index == null)
                if (CompanionOptions.Index(Ask("输入上方的手柄序号。")) is int chosen && status.Devices.Any(d => d.Index == chosen))
                    index = chosen;
            if (status.Select(index) == null)
            {
                Line("无法确认手柄身份或扳机支持，请检查 DSZ 设备列表。", ConsoleColor.Yellow);
                return 2;
            }
        }
        else Line("     旧版只发送，无法核对手柄身份。");
        var telemetry = TelemetryOptions.Parse(["--exe", game])!;
        var options = new CompanionOptions(backend, index, telemetry, null, false, false, PulseRoute.Pcm,
            backend == Backend.Dsz ? dsz : null);
        Line("\n  正在启动伴侣   ·   请松开扳机并切回游戏   /   Ctrl+C 结束");
        using var stop = new CancellationTokenSource();
        using var done = new ManualResetEventSlim();
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Handler close = signal =>
        {
            if (signal != 2) return false;
            stop.Cancel();
            done.Wait(4000);
            return true;
        };
        Console.CancelKeyPress += cancel;
        bool registered = SetConsoleCtrlHandler(close, true);
        try { return await CompanionCommand.ObserveAsync(options, stop.Token, portable: true); }
        finally
        {
            done.Set();
            if (registered) SetConsoleCtrlHandler(close, false);
            Console.CancelKeyPress -= cancel;
        }
    }

    private delegate bool Handler(uint signal);
    [DllImport("kernel32.dll")]
    private static extern bool SetConsoleCtrlHandler(Handler handler, bool add);
}
