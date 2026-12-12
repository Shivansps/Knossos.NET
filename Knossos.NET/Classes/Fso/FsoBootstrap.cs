using Knossos.NET.Classes.ModProperties;
using Knossos.NET.Classes.Mods;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.Classes.Fso
{
    internal static class FsoBootstrap
    {
        internal const string CommandLineOption = "-bootstrap";
        private const int LatestSupportedVersion = 1;
        private static readonly SemaphoreSlim LaunchGate = new(1, 1);

        public static Task<FsoResult> RunAsync(
            FsoBuild build, FsoExecType executableType, string cmdline, Mod mod, FsoModLaunch launch)
            => RunCoreAsync(build, executableType, cmdline, mod, launch, null);

        internal static Task<FsoResult> RunDeveloperDlcAsync(FsoBuild build, FsoExecType executableType,
            string cmdline, Mod target, FsoModLaunch launch, Func<Task<bool>> confirmLimitedMode)
            => RunDlcAsync(build, executableType, cmdline, target, launch, confirmLimitedMode);

        internal static Task<FsoResult> RunDlcAsync(FsoBuild build, FsoExecType executableType,
            string cmdline, Mod target, FsoModLaunch launch, Func<Task<bool>> confirmLimitedMode)
            => RunCoreAsync(build, executableType, cmdline, target, launch, confirmLimitedMode);

        private static async Task<FsoResult> RunCoreAsync(FsoBuild build, FsoExecType executableType,
            string cmdline, Mod mod, FsoModLaunch launch, Func<Task<bool>>? confirmLimitedMode)
        {
            await LaunchGate.WaitAsync().ConfigureAwait(false);
            string? writtenPath = null;
            try
            {
                var workingFolder = launch.WorkingFolder;
                var portableMode = LaunchCommandLine.SplitArguments(cmdline).Contains("-portable_mode", StringComparer.OrdinalIgnoreCase);
                var (maximumVersion, preferencesPath) = await build.GetBootstrapSupportAsync(executableType, workingFolder, portableMode)
                    .ConfigureAwait(false);
                if (maximumVersion == 0)
                {
                    if (launch.UsesMultipleLibraries)
                    {
                        return new FsoResult(false, UnsupportedLibraryMessage(build));
                    }

                    if (confirmLimitedMode != null)
                    {
                        if (!await confirmLimitedMode().ConfigureAwait(false))
                            return new FsoResult(true);
                        var legacyFlags = launch.GetDlcLegacyFlag(mod);
                        cmdline += " -mod " + LaunchCommandLine.Quote(legacyFlags, windows: true);
                        return await build.RunFSO(executableType, cmdline, workingFolder).ConfigureAwait(false);
                    }

                    if (launch.Roots.Count > 0)
                        cmdline += " -mod " + LaunchCommandLine.Quote(launch.GetLegacyModFlag(mod), windows: true);
                    return await build.RunFSO(executableType, cmdline, workingFolder).ConfigureAwait(false);
                }

                var wineArch = build.GetWineArchitecture(executableType);
                var manifest = await WriteManifestAsync(maximumVersion, preferencesPath, portableMode, wineArch, mod, launch)
                    .ConfigureAwait(false);
                writtenPath = manifest.Path;

                var result = await build.RunFSO(executableType, cmdline, workingFolder, bootstrapPath: manifest.ArgumentPath)
                    .ConfigureAwait(false);
                // The editor can reuse this exact file when it invokes Run FreeSpace.
                if (result.IsSuccess)
                    writtenPath = null;
                return result;
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "FsoBootstrap", ex);
                return new FsoResult(false, "Unable to prepare the FSO bootstrap file. " + ex.Message);
            }
            finally
            {
                if (writtenPath != null) DeleteManifest(writtenPath);
                LaunchGate.Release();
            }
        }

        internal static string UnsupportedLibraryMessage(FsoBuild build) =>
            $"This mod uses content from multiple libraries, and FSO {build.version} does not report support for multiple libraries. " +
            "Select a compatible engine build or move the mod and its dependencies into the same library.";

        internal static async Task<(string Path, string ArgumentPath)> WriteManifestAsync(int maximumVersion,
            string? preferencesPath, bool portableMode, FsoExecArch? wineArch, Mod mod, FsoModLaunch launch)
        {
            var workingFolder = launch.WorkingFolder;
            var path = await ResolveBootstrapPathAsync(preferencesPath, workingFolder, portableMode, wineArch)
                .ConfigureAwait(false);
            var roots = launch.Roots.Select(root => root.Path);
            var winePaths = wineArch.HasValue
                ? await Wine.ConvertPathsAsync(workingFolder, wineArch.Value, toWindows: true,
                    roots.Prepend(path).Select(Path.GetFullPath).ToArray()).ConfigureAwait(false)
                : null;
            var rootPaths = winePaths != null ? winePaths[1..] : roots.Select(FormatEnginePath).ToArray();
            var version = Math.Min(maximumVersion, LatestSupportedVersion);
            WriteFileAtomically(path, SerializeManifest(version, mod.id, launch, rootPaths));
            Log.Add(Log.LogSeverity.Information, "FsoBootstrap", "Used bootstrap file: " + path);
            Log.Add(Log.LogSeverity.Information, "FsoBootstrap", $"Using bootstrap version: {version}");
            Log.Add(Log.LogSeverity.Information, "FsoBootstrap", $"Using mod ID: {mod.id}");
            Log.Add(Log.LogSeverity.Information, "FsoBootstrap", $"Using roots (in order, count: {rootPaths.Length})");
            for (var index = 0; index < rootPaths.Length; index++)
                Log.Add(Log.LogSeverity.Information, "FsoBootstrap", $"Root {index + 1}: {rootPaths[index]}");
            return (path, winePaths?[0] ?? path);
        }

        internal static void DeleteManifest(string path)
        {
            try { File.Delete(path); }
            catch (Exception ex) { Log.Add(Log.LogSeverity.Warning, "FsoBootstrap", ex); }
        }

        private static string SerializeManifest(int version, string modId, FsoModLaunch launch, string[] rootPaths)
        {
            return JsonSerializer.Serialize(new
            {
                version,
                // A retail launch with no mods keeps the default FSO profile.
                mod_id = modId == "FS2" && launch.Roots.Count == 0 ? null : modId,
                workfolder = (string?)null,
                roots = launch.Roots.Select((root, index) => new
                {
                    path = rootPaths[index],
                    user_path = launch.GetRootUserPath(root, modId),
                    metadata = new
                    {
                        id = root.Mod.id,
                        type = (root.Mod.type ?? ModType.mod).ToString(),
                        version = root.Mod.version,
                        title = root.Mod.title
                    }
                })
            });
        }

        private static async Task<string> ResolveBootstrapPathAsync(
            string? reportedPath, string workingFolder, bool portableMode, FsoExecArch? wineArch)
        {
            if (string.IsNullOrWhiteSpace(reportedPath))
            {
                if (portableMode)
                    return GetBootstrapPath(workingFolder, workingFolder);
                if (wineArch.HasValue)
                    throw new IOException("The Windows FRED build did not report its Wine preferences directory.");
                return GetBootstrapPath(GetConfiguredPreferences(), workingFolder);
            }

            if (wineArch.HasValue)
            {
                var converted = await Wine.ConvertPathsAsync(workingFolder, wineArch.Value, toWindows: false, reportedPath)
                    .ConfigureAwait(false);
                reportedPath = converted[0];
            }
            return GetBootstrapPath(reportedPath, workingFolder);
        }

        private static string GetConfiguredPreferences()
        {
            if (!KnUtils.IsAndroid)
            {
                const string preferenceSetting = "FSO_PREFERENCES_PATH";
                foreach (var envVar in Knossos.globalSettings.envVars.Split(',').Reverse())
                {
                    var parts = envVar.Split('=');
                    if (parts.Length == 2 && parts[0] == preferenceSetting && !string.IsNullOrWhiteSpace(parts[1]))
                        return parts[1];
                }
                var overridden = FsoBuild.GetPreferencesPathOverride() ?? Environment.GetEnvironmentVariable(preferenceSetting);
                if (!string.IsNullOrWhiteSpace(overridden))
                    return overridden;
            }
            return KnUtils.GetFSODataFolderPath();
        }

        private static string GetBootstrapPath(string preferencesFolder, string workingFolder) =>
            Path.GetFullPath(Path.Combine(preferencesFolder, "bootstrap", $"bootstrap-{Guid.NewGuid():N}.json"),
                Path.GetFullPath(workingFolder));

        private static string FormatEnginePath(string path) =>
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).Replace(Path.DirectorySeparatorChar, '/');

        private static void WriteFileAtomically(string path, string contents)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, contents);
                File.Move(temporary, path);
            }
            finally
            {
                File.Delete(temporary);
            }
        }
    }
}
