using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.Mods;
using System.Reflection;
using System.Text.Json;

static partial class Program
{
    const string CaptureBootstrapLaunchOption = "--capture-fso-launch";
    const string CapturedArgumentsFile = "fso-arguments.json";
    const string FlagsResponseFile = "fso-test-flags.json";

    static bool CaptureBootstrapLaunch(string[] args)
    {
        if (args.Length == 0 || args[0] != CaptureBootstrapLaunchOption) return false;
        // Skip the probe option and the executable forwarded by the prefix command.
        var forwarded = args.Skip(2).ToArray();
        if (forwarded.Contains("-get_flags"))
        {
            Console.Write(File.ReadAllText(FlagsResponseFile));
            return true;
        }
        var temporary = CapturedArgumentsFile + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(forwarded));
        File.Move(temporary, CapturedArgumentsFile, overwrite: true);
        return true;
    }

    static void BootstrapLaunchChecks(string output)
    {
        var androidArgs = typeof(AndroidHelper).GetMethod("GetLaunchArguments", BindingFlags.NonPublic | BindingFlags.Static)!;
        const string androidPath = "/data/user/0/com.knossosnet.knossosnet/files/FSO prefs/bootstrap.json";
        var arguments = (List<string>)androidArgs.Invoke(null, new object?[] { " -window -aa", androidPath })!;
        Check(arguments.SequenceEqual(new[] { "-window", "-aa", "-bootstrap", androidPath }),
            "the Android launch passes -bootstrap and the full path as two arguments");
        arguments = (List<string>)androidArgs.Invoke(null, new object?[] { " -window -mod MVPS-3.8.2", null })!;
        Check(arguments.SequenceEqual(new[] { "-window", "-mod", "MVPS-3.8.2" }),
            "an Android legacy launch passes the ordinary -mod arguments");

        var workingFolder = Directory.CreateDirectory(Path.Combine(output, "launch workfolder")).FullName;
        var bootstrapPath = Path.Combine(output, "FSO preferences", "bootstrap.json");
        var settings = Knossos.NET.Knossos.globalSettings;
        var prefix = settings.prefixCMD;
        try
        {
            settings.prefixCMD = $"dotnet \"{typeof(Program).Assembly.Location}\" {CaptureBootstrapLaunchOption}";
            var build = new FsoBuild(Environment.ProcessPath!);
            var launch = build.RunFSO(FsoExecType.Release, "-window -aa", workingFolder,
                waitForExit: true, bootstrapPath: bootstrapPath);
            Pump(launch);
            var report = Path.Combine(workingFolder, CapturedArgumentsFile);
            Check(launch.Result.IsSuccess && File.Exists(report) &&
                JsonSerializer.Deserialize<string[]>(File.ReadAllText(report))!.SequenceEqual(
                    new[] { "-window", "-aa", "-bootstrap", bootstrapPath }),
                "the desktop process receives the explicit bootstrap path and retains its working folder");
        }
        finally
        {
            settings.prefixCMD = prefix;
        }
    }

    static void BootstrapManifestChecks(string firstLibrary, string secondLibrary)
    {
        var dependency = new Mod
        {
            id = "shared-content", type = ModType.mod, version = "1.4.0", title = "Shared Content",
            fullPath = Path.Combine(secondLibrary, "shared-content-1.4.0")
        };
        var primary = new Mod
        {
            id = "primary-tc", type = ModType.tc, version = "2.5.0", title = "Conversión Principal",
            parent = "primary-tc", devMode = true, fullPath = Path.Combine(firstLibrary, "primary-tc-2.5.0"),
            modFlag = new() { dependency.id, "primary-tc" },
            packages = new() { new ModPackage { name = "Audio", folder = "audio" }, new ModPackage { name = "Core", folder = "core" } }
        };

        var assembly = typeof(FsoBuild).Assembly;
        var launchType = assembly.GetType("Knossos.NET.Classes.Fso.FsoModLaunch")!;
        var launch = launchType.GetMethod("Create")!.Invoke(null, new object[] { primary, new List<Mod> { dependency }, false })!;
        Check((bool)launchType.GetProperty("UsesMultipleLibraries")!.GetValue(launch)!,
            "the dependency and primary package roots span two libraries");
        var legacyFlag = (string)launchType.GetMethod("GetLegacyModFlag")!.Invoke(launch, new object[] { primary })!;
        Check(legacyFlag == string.Join(",", Path.GetRelativePath(primary.fullPath, dependency.fullPath), "audio", "core"),
            "tracking root metadata preserves the original -mod ordering and paths");

        var serialize = assembly.GetType("Knossos.NET.Classes.Fso.FsoBootstrap")!
            .GetMethod("SerializeManifest", BindingFlags.NonPublic | BindingFlags.Static)!;
        var getPath = serialize.DeclaringType!.GetMethod("GetBootstrapPath", BindingFlags.NonPublic | BindingFlags.Static)!;
        var firstManifest = (string)getPath.Invoke(null, new object[] { firstLibrary, firstLibrary })!;
        var secondManifest = (string)getPath.Invoke(null, new object[] { firstLibrary, firstLibrary })!;
        Check(firstManifest != secondManifest && Path.GetDirectoryName(firstManifest) == Path.Combine(firstLibrary, "bootstrap"),
            "launches sharing a preferences directory receive separate bootstrap files");
        var enginePaths = new[] { @"Z:\\shared-content", @"Z:\\primary-tc\\audio", @"Z:\\primary-tc\\core" };
        using var json = JsonDocument.Parse((string)serialize.Invoke(null, new object[] { 1, primary.id, launch, enginePaths })!);
        var manifest = json.RootElement;
        Check(manifest.GetProperty("version").GetInt32() == 1 && manifest.GetProperty("mod_id").GetString() == primary.id &&
            manifest.GetProperty("workfolder").ValueKind == JsonValueKind.Null,
            "the structured manifest keeps version 1, the primary ID and the null workfolder");

        var roots = manifest.GetProperty("roots");
        var expectedMods = new[] { dependency, primary, primary };
        var userPaths = new[] { "shared-content-1.4.0", "audio", "core" };
        Check(roots.GetArrayLength() == expectedMods.Length, "the manifest contains one object for every mount path");
        for (var index = 0; index < expectedMods.Length; index++)
        {
            var mod = expectedMods[index];
            var metadata = roots[index].GetProperty("metadata");
            Check(roots[index].GetProperty("path").GetString() == enginePaths[index] &&
                roots[index].GetProperty("user_path").GetString() == userPaths[index] &&
                metadata.GetProperty("id").GetString() == mod.id && metadata.GetProperty("type").GetString() == mod.type.ToString() &&
                metadata.GetProperty("version").GetString() == mod.version && metadata.GetProperty("title").GetString() == mod.title,
                $"root {index + 1} preserves its user path and pairs its engine path with the owning mod's metadata");
        }

        var retail = new Mod { id = "FS2", type = ModType.tc, parent = "FS2", fullPath = Path.Combine(firstLibrary, "FS2") };
        var retailLaunch = launchType.GetMethod("Create")!.Invoke(null, new object[] { retail, new List<Mod>(), false })!;
        using var retailJson = JsonDocument.Parse((string)serialize.Invoke(null, new object[] { 1, retail.id, retailLaunch, Array.Empty<string>() })!);
        Check(retailJson.RootElement.GetProperty("mod_id").ValueKind == JsonValueKind.Null &&
            retailJson.RootElement.GetProperty("roots").GetArrayLength() == 0,
            "bootstrap keeps the default retail profile for FS2 without mods");

        var localDependency = new Mod { id = dependency.id, fullPath = Path.Combine(firstLibrary, "shared-content-1.4.0") };
        var localLaunch = launchType.GetMethod("Create")!.Invoke(null, new object[] { primary, new List<Mod> { localDependency }, false })!;
        Check(!(bool)launchType.GetProperty("UsesMultipleLibraries")!.GetValue(localLaunch)!,
            "the precedence fixture has both mods in a single library");
        BootstrapSelectionChecks(primary, localDependency, localLaunch, launch, serialize.DeclaringType!);
    }

    static void BootstrapSelectionChecks(Mod primary, Mod dependency, object localLaunch, object crossLibraryLaunch, Type bootstrapType)
    {
        var workingFolder = Directory.CreateDirectory(primary.fullPath).FullName;
        var preferences = Path.Combine(workingFolder, "FSO preferences");
        var flags = Path.Combine(workingFolder, FlagsResponseFile);
        var report = Path.Combine(workingFolder, CapturedArgumentsFile);
        var run = bootstrapType.GetMethod("RunAsync")!;
        var settings = Knossos.NET.Knossos.globalSettings;
        var prefix = settings.prefixCMD;
        try
        {
            settings.prefixCMD = $"dotnet \"{typeof(Program).Assembly.Location}\" {CaptureBootstrapLaunchOption}";
            var build = new FsoBuild(Environment.ProcessPath!);
            Task<FsoResult> Start(object launch) => (Task<FsoResult>)run.Invoke(null,
                new[] { build, (object)FsoExecType.Release, "-window", primary, launch })!;

            File.WriteAllText(flags, JsonSerializer.Serialize(new { bootstrap_version = 2, pref_path = preferences }));
            var result = Start(localLaunch);
            Pump(result);
            Check(result.Result.IsSuccess, "a compatible build launches from a single library");
            Pump(WaitForCapturedArgumentsAsync(report));
            var args = JsonSerializer.Deserialize<string[]>(File.ReadAllText(report))!;
            Check(args.Length == 3 && args[0] == "-window" && args[1] == "-bootstrap" && Path.IsPathFullyQualified(args[2]),
                "a compatible build receives bootstrap even when every root is in the same library");
            using var manifest = JsonDocument.Parse(File.ReadAllText(args[2]));
            var roots = manifest.RootElement.GetProperty("roots");
            Check(manifest.RootElement.GetProperty("version").GetInt32() == 1 &&
                manifest.RootElement.GetProperty("mod_id").GetString() == primary.id &&
                roots[0].GetProperty("metadata").GetProperty("id").GetString() == dependency.id &&
                roots[1].GetProperty("metadata").GetProperty("id").GetString() == primary.id,
                "single-library bootstrap negotiates the version and preserves the primary ID with a dependency first");

            File.Delete(report);
            File.WriteAllText(flags, "{}");
            result = Start(localLaunch);
            Pump(result);
            Check(result.Result.IsSuccess, "an older build can launch from one library");
            Pump(WaitForCapturedArgumentsAsync(report));
            args = JsonSerializer.Deserialize<string[]>(File.ReadAllText(report))!;
            var legacyRoots = string.Join(",", Path.GetRelativePath(workingFolder, dependency.fullPath), "audio", "core");
            Check(args.SequenceEqual(new[] { "-window", "-mod", legacyRoots }),
                "only a build without bootstrap support receives the legacy ordered mod list");

            File.Delete(report);
            result = Start(crossLibraryLaunch);
            Pump(result);
            Check(!result.Result.IsSuccess && result.Result.ErrorMessage!.Contains("multiple libraries") && !File.Exists(report),
                "an older build still rejects a multi-library launch");
        }
        finally
        {
            settings.prefixCMD = prefix;
        }
    }

    static async Task WaitForCapturedArgumentsAsync(string report)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!File.Exists(report))
            await Task.Delay(10, timeout.Token);
    }
}
