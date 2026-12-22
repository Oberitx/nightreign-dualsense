using NightreignDualSense.Companion;

namespace NightreignDualSense.Tests;

public sealed class PortableTests
{
    [Fact]
    public void OnlyEmptyArgumentsStartWizard()
    {
        Assert.True(Portable.IsLaunch([]));
        foreach (var command in new[] { "--help", "probe", "companion", "telemetry-log", "unknown", "" })
            Assert.False(Portable.IsLaunch([command]));
        Assert.Null(CompanionOptions.Parse(["--seconds", "0"]));
        Assert.Equal(1800, CompanionOptions.Parse(["--seconds", "1800"])!.Telemetry.DurationSeconds);
        Assert.Equal(1800L * TimeSpan.TicksPerSecond, CompanionCommand.DurationTicks(1800, false));
        Assert.Equal(long.MaxValue, CompanionCommand.DurationTicks(1800, true));
    }

    [Fact]
    public void SteamReadsModernAndOlderLibrariesButSkipsAppIds()
    {
        var root = Path.GetPathRoot(AppContext.BaseDirectory)!;
        var escapedRoot = root.Replace(@"\", @"\\");
        var paths = Portable.Libraries($$"""
            "libraryfolders"
            {
                "0"
                {
                    "path"   "{{escapedRoot}}Games\\Steam Library"
                    "apps"
                    {
                        "123" "123456"
                    }
                }
                "1" "{{escapedRoot}}Library"
                "path" "relative"
            }
            """);
        Assert.Equal(new[] { root + @"Games\Steam Library", root + "Library" }, paths);
    }

    [Fact]
    public void BrokenSettingsAndMissingFilesFallBack()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "settings.json");
            var exe = Path.Combine(dir.FullName, "dsz.exe");
            Assert.Equal(new PortableConfig(), PortableConfig.Read(path));
            File.WriteAllText(path, "{");
            Assert.Equal(new PortableConfig(), PortableConfig.Read(path));
            var setting = new PortableConfig(null, exe);
            setting.Save(path);
            Assert.Equal(setting, PortableConfig.Read(path));
            Assert.Null(Portable.Find([null, exe], "dsz.exe"));
            File.WriteAllText(exe, "");
            Assert.Equal(exe, Portable.Find([null, path, Path.Combine(dir.FullName, "missing", "dsz.exe"), exe], "dsz.exe"));
        }
        finally { dir.Delete(true); }
    }
}
