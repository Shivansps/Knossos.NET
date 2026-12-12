using Avalonia.Threading;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.ModProperties;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Settings;
using Knossos.NET.Views;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.Classes.Fso
{
    public enum FsoExecType
    {
        Unknown,
        Release,
        Debug,
        Fred2,
        Fred2Debug,
        QtFred,
        QtFredDebug,
        Flags
    }

    public enum FsoExecArch
    {
        x86,
        x64,
        x86_avx,
        x64_avx,
        x86_avx2,
        x64_avx2,
        arm32,
        arm64,
        riscv32,
        riscv64,
        other
    }

    public enum FsoExecEnvironment
    {
        Windows,
        Linux,
        MacOSX,
        Android,
        Unknown
    }

    public enum FsoStability
    {
        Stable,
        RC,
        Nightly,
        Custom
    }

    public struct FsoResult
    {
        public bool IsSuccess;
        public string ErrorMessage;

        public FsoResult(WineResult wineResult)
        {
            IsSuccess = wineResult.IsSuccess;
            ErrorMessage = wineResult.ErrorMessage;
        }

        public FsoResult(bool isSuccess, string errorMessage)
        {
            IsSuccess = isSuccess;
            ErrorMessage = errorMessage;
        }

        public FsoResult (bool isSuccess)
        {
            IsSuccess = isSuccess;
            ErrorMessage = string.Empty;
        }
    }

    public class FsoBuild
    {
        public string id;
        public string? title;
        public string? description;
        public string version;
        public FsoStability stability;
        public List<FsoFile> executables = new List<FsoFile>();
        public string folderPath;
        public string? date = string.Empty;
        public string? directExec = null;
        public bool isInstalled = true;
        public bool devMode = false;
        public Mod? modData;
#pragma warning disable CS0414
        private static bool _flagErrorOneWarn = false;
#pragma warning restore CS0414

        /// <summary>
        /// This is a "DirectExec" FsoBuild
        /// Used when the user manually selects an FSO executable in Launch Options or the Develop editor.
        /// Version will be attempted to be parsed from the file name, if this fails 99.99.99-CurrentTimestamp will be used
        /// Stability is set to "Custom"
        /// </summary>
        /// <param name="directExecpath"></param>
        public FsoBuild(string directExecpath)
        {
            id = "DirectExec";
            title = "DirectExec";
            try
            {
                var parts = directExecpath.Split(Path.DirectorySeparatorChar);
                if (parts.Length > 1)
                {
                    var filename = parts[parts.Count() - 1];
                    parts = filename.Split('_');
                    if (parts.Length > 5)
                    {
                        version = parts[2] + "." + parts[3] + "." + parts[4] + "-" + KnUtils.GetTimestamp(DateTime.Now);
                    }
                    else
                    {
                        version = "99.99.99-" + KnUtils.GetTimestamp(DateTime.Now);
                    }
                }
                else
                {
                    version = "99.99.99-" + KnUtils.GetTimestamp(DateTime.Now);
                }
            }
            catch
            {
                version = "99.99.99-" + KnUtils.GetTimestamp(DateTime.Now);
            }
            try
            {
                FileInfo fi = new FileInfo(directExecpath);
                if(fi != null && fi.Directory != null)
                    folderPath = fi.Directory.FullName;
                else
                    folderPath = directExecpath;
            }
            catch
            {
                Log.Add(Log.LogSeverity.Error,"FsoBuid()","Unable to determine file folder for "+ directExecpath);
                folderPath = directExecpath;
            }
            stability = FsoStability.Custom;
            date = DateTime.Now.ToString();
            directExec = Path.Combine(Path.GetDirectoryName(directExecpath)!, FsoBuild.GetRealExeName(Path.GetDirectoryName(directExecpath)!, Path.GetFileName(directExecpath)));
        }
        
        /// <summary>
        /// Creates a new FsoBuild object from a Mod Json that is currently installed or it is on Nebula
        /// If the build is installed or it is a nebula build it is determined by the value of modJson.fullPath, if it is empty it is a Nebula build
        /// </summary>
        /// <param name="modJson"></param>
        public FsoBuild(Mod modJson)
        {
            if (modJson.fullPath == string.Empty)
            {
                //This is a nebula build
                isInstalled = false;
            }
            id = modJson.id;
            title = modJson.title;
            devMode = modJson.devMode;
            modData = modJson;
            description = modJson.description;
            version = modJson.version;
            folderPath = modJson.fullPath;
            stability = GetFsoStability(modJson.stability, modJson.id);
            date = modJson.lastUpdate;
            LoadExecutables(modJson);
        }

        /// <summary>
        /// Returns true if this build contains at least one executable
        /// that can be executed on this system.
        /// Note: pkg list must be already loaded
        /// </summary>
        public bool IsValidBuild()
        {
            if(executables.Count > 0 && executables.FirstOrDefault(x=>x.isValid) != null)
            {
                return true;
            }
            return false;
        }

        /// <summary>
        /// Updates Updates Build Json data
        /// This updates everything, including stability and the executables array
        /// </summary>
        /// <param name="modJson"></param>
        public void UpdateBuildData(Mod modJson)
        {
            if (modJson.fullPath == string.Empty)
            {
                //This is a nebula build
                isInstalled = false;
            }
            id = modJson.id;
            title = modJson.title;
            devMode = modJson.devMode;
            modData = modJson;
            description = modJson.description;
            version = modJson.version;
            folderPath = modJson.fullPath;
            stability = GetFsoStability(modJson.stability, modJson.id);
            date = modJson.lastUpdate;
            executables.Clear();
            LoadExecutables(modJson);
        }

        /// <summary>
        /// Run a FSO build
        /// Pass restested executable type, cmdline and a optional working folder and waitforexist before return
        /// </summary>
        /// <param name="executableType"></param>
        /// <param name="cmdline"></param>
        /// <param name="workingFolder"></param>
        /// <param name="waitForExit"></param>
        /// <param name="bootstrapPath">Absolute path to the bootstrap file as seen by the engine.</param>
        /// <returns>
        /// A FsoResult structure with IsSuccess = true if the FSO buld was executed fine
        /// or IsSuccess = false and a ErrorMessage with the reason if failed
        /// </returns>
        public async Task<FsoResult> RunFSO(FsoExecType executableType, string cmdline, string? workingFolder = null,
            bool waitForExit = false, string? bootstrapPath = null)
        {
            try
            {
                var executable = GetExecutable(executableType);
                var execPath = GetExecutablePath(executable);

                if (execPath == null)
                {
                    Log.Add(Log.LogSeverity.Error, "FsoBuild.RunFSO()", "Could not find a executable type for the requested fso build :" + executableType.ToString() + " Requested Type: " + executableType);
                    return new FsoResult(false, "Could not find a executable type for the requested fso build :" + executableType.ToString() + " Requested Type: " + executableType);
                }
                var launchCmdline = bootstrapPath == null ? cmdline :
                    $"{cmdline} {FsoBootstrap.CommandLineOption} {LaunchCommandLine.Quote(bootstrapPath, windows: true)}";
                Log.Add(Log.LogSeverity.Information, "FsoBuild.RunFSO()", "Used cmdLine : " + launchCmdline);
#if ANDROID
                AndroidHelper.LaunchFSO(execPath, workingFolder, cmdline, bootstrapPath);
                await Task.Delay(100);
                return new FsoResult(true);
#else
                if (executable != null && executable.useWine)
                {
                    //We can assume we are in Linux and this is a cpu arch compatible Fred2 Windows executable
                    //Lets TRY to run this with Wine
                    return new FsoResult(await Wine.RunFred2(execPath, launchCmdline, workingFolder, executable.arch, waitForExit));
                }
                else
                {
                    //In Linux and Mac make sure it is marked as executable
                    if (KnUtils.IsLinux || KnUtils.IsMacOS)
                    {
                        KnUtils.Chmod(execPath, "+x");
                    }

                    using (var fso = new Process())
                    {
                        SetProcessCommand(fso.StartInfo, execPath, launchCmdline, includePrefix: true);
                        fso.StartInfo.UseShellExecute = false;
                        if (workingFolder != null)
                            fso.StartInfo.WorkingDirectory = workingFolder;
                        SetProcessEnvironment(fso.StartInfo, includeGlobalVariables: true);
                        fso.Start();
                        if (waitForExit)
                            await fso.WaitForExitAsync();

                        return new FsoResult(true);
                    }
                }
#endif
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "FsoBuild.RunFSO()", ex);
                return new FsoResult(false, ex.ToString());
            }
        }

        /// <summary>
        /// Get FSO flags structure of this build using the JSON format V1
        /// </summary>
        /// <returns>A FlagsJsonV1 structure or null if failed</returns>
        public Task<FlagsJsonV1?> GetFlagsV1Async() => GetFlagsV1Async(CancellationToken.None);

        public async Task<FlagsJsonV1?> GetFlagsV1Async(CancellationToken cancellationToken, bool showErrors = true)
        {
            var executable = GetExecutablePath(GetExecutable(FsoExecType.Flags))
                ?? GetGameQueryExecutable();
            if (executable == null)
            {
                Log.Add(Log.LogSeverity.Error, "FsoBuild.GetFlagsV1", "No executable found for " + this);
                return null;
            }

            try
            {
#if ANDROID
                const string format = "json_v2";
#else
                const string format = "json_v1";
#endif
                var result = await RunLauncherQueryAsync(executable, new[] { "-get_flags", format }, folderPath, cancellationToken)
                    .ConfigureAwait(false);
                var flags = ReadFlagsJson(result.Output);
                if (flags != null) return flags;

                if (KnUtils.IsLinux && (result.Error.Contains("fuse", StringComparison.OrdinalIgnoreCase)
                    || result.Output.Contains("fuse", StringComparison.OrdinalIgnoreCase)) && !_flagErrorOneWarn && showErrors)
                {
                    _flagErrorOneWarn = true;
                    const string message = "libfuse is missing! FSO AppImages needs fuse to run. Install with:\n" +
                        "Ubuntu/Debian: sudo apt install libfuse2\nFedora: sudo dnf install fuse\nArch: sudo pacman -S fuse2";
                    await Dispatcher.UIThread.InvokeAsync(async () => await MessageBox.Show(MainWindow.instance, message,
                        "Unable to run FSO", MessageBox.MessageBoxButtons.OK));
                }
                var legacyFlags = Path.Combine(folderPath, "flags.lch");
                if (File.Exists(legacyFlags)) File.Delete(legacyFlags);
                Log.Add(Log.LogSeverity.Error, "FsoBuild.GetFlagsV1",
                    $"FSO exited with code {result.ExitCode} without flags JSON.\n{result.Error}\n{result.Output}");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Add(Log.LogSeverity.Error, "FsoBuild.GetFlagsV1", ex); }
            return null;
        }

        internal string? GetGameQueryExecutable() => GetExecutablePath(GetExecutable(FsoExecType.Release))
            ?? GetExecutablePath(GetExecutable(FsoExecType.Debug));

        internal FsoExecArch? GetWineArchitecture(FsoExecType executableType)
        {
            var executable = GetExecutable(executableType);
            return executable?.useWine == true ? executable.arch : null;
        }

        internal async Task<(int MaximumVersion, string? PreferencesPath)> GetBootstrapSupportAsync(
            FsoExecType executableType, string workingFolder, bool portableMode)
        {
            var executable = GetExecutable(executableType);
            var path = GetExecutablePath(executable);
            if (path == null) return (0, null);

            try
            {
                var flags = await GetFlagsV2Async(path, workingFolder, portableMode, CancellationToken.None,
                    executable?.useWine == true ? executable.arch : null, includePrefix: true).ConfigureAwait(false);
                return (flags?.BootstrapVersion ?? 0, flags?.pref_path);
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Warning, "FsoBuild.GetBootstrapSupportAsync", ex);
                return (0, null);
            }
        }

        internal async Task<FlagsJsonV1?> GetFlagsV2Async(string executable, string workingFolder, bool portableMode,
            CancellationToken token, FsoExecArch? wineArch = null, bool includePrefix = false)
        {
            var args = new List<string> { "-get_flags", "json_v2" };
            if (portableMode) args.Add("-portable_mode");
            var result = await RunLauncherQueryAsync(executable, args, workingFolder, token, useLaunchEnvironment: true,
                wineArch: wineArch, includePrefix: includePrefix).ConfigureAwait(false);
            // FSO can print valid flags and exit with 1 because the command-line handler stops normal startup.
            if (result.Output.Contains("OUTPUT TYPE NOT SUPPORTED", StringComparison.OrdinalIgnoreCase)) return null;
            var flags = ReadFlagsJson(result.Output);
            if (flags != null || result.ExitCode == 0)
                return flags;
            throw new IOException(QueryError(result, "get_flags"));
        }

        internal async Task<FsoOptionsJson> GetOptionsAsync(string executable, string workingFolder, IReadOnlyList<string> launchArgs, CancellationToken token)
        {
            var args = new List<string> { "-get_options", "json_v1" };
            args.AddRange(launchArgs);
            var skipGpuProbe = args.Contains("-get_options_no_gpu", StringComparer.OrdinalIgnoreCase);
#if ANDROID
            // The Android query activity does not run the game's graphics surface.
            if (!skipGpuProbe) args.Add("-get_options_no_gpu");
            skipGpuProbe = true;
#endif
            LauncherQueryResult result;
            try
            {
                result = await Query().ConfigureAwait(false);
            }
            catch (TimeoutException ex) when (!skipGpuProbe)
            {
                result = new LauncherQueryResult(string.Empty, ex.Message, -1);
            }
            var options = ReadOptions(result);
            if (options != null) return options;
            if (!skipGpuProbe)
            {
                // A driver may fail during the windowless GPU probe. Retry with the rest of the query intact.
                args.Add("-get_options_no_gpu");
                result = await Query().ConfigureAwait(false);
                options = ReadOptions(result);
            }
            return options ?? throw new IOException(QueryError(result, "get_options"));

            Task<LauncherQueryResult> Query() => RunLauncherQueryAsync(executable, args, workingFolder, token, useLaunchEnvironment: true);
            static FsoOptionsJson? ReadOptions(LauncherQueryResult reply) => reply.ExitCode == 0
                ? ReadLauncherJson<FsoOptionsJson>(reply.Output, json => json.Version == 1 && json.Options != null) : null;
        }

        private static string QueryError(LauncherQueryResult result, string query)
        {
            var detail = string.IsNullOrWhiteSpace(result.Error) ? result.Output : result.Error;
            var message = $"FSO did not return a valid {query} response (exit code {result.ExitCode}).";
            if (string.IsNullOrWhiteSpace(detail)) return message;
            Log.Add(Log.LogSeverity.Error, "FsoBuild." + query, message + "\n" + detail[..Math.Min(4096, detail.Length)].Trim());
            return message + " See the Knossos log for details.";
        }

        private static FlagsJsonV1? ReadFlagsJson(string output) => ReadLauncherJson<FlagsJsonV1>(output,
            flags => flags.version != null || flags.flags != null || flags.caps != null || flags.bootstrap_version != null);

        private static T? ReadLauncherJson<T>(string output, Func<T, bool> isResponse) where T : class
        {
            var start = output.IndexOf('{');
            var end = output.LastIndexOf('}');
            if (start < 0 || end <= start) return null;
            var response = Read(output.Substring(start, end - start + 1));
            if (response != null) return response;
            // Graphics drivers can print their own lines before or after the compact JSON reply.
            foreach (var line in output.Split('\n'))
            {
                if (!line.TrimStart().StartsWith('{')) continue;
                response = Read(line);
                if (response != null) return response;
            }
            return null;

            T? Read(string json)
            {
                try
                {
                    var item = JsonSerializer.Deserialize<T>(json);
                    return item != null && isResponse(item) ? item : null;
                }
                catch (JsonException) { return null; }
            }
        }

        private sealed record LauncherQueryResult(string Output, string Error, int ExitCode);

        private static async Task<LauncherQueryResult> RunLauncherQueryAsync(string executable, IReadOnlyList<string> args,
            string workingFolder, CancellationToken token, bool useLaunchEnvironment = false,
            FsoExecArch? wineArch = null, bool includePrefix = false)
        {
#if ANDROID
            var output = await AndroidHelper.QueryFSOAsync(executable, workingFolder, args, token).ConfigureAwait(false);
            return new LauncherQueryResult(output, string.Empty, 0);
#else
            token.ThrowIfCancellationRequested();
            var commandLine = string.Join(" ", args.Select(argument => LaunchCommandLine.Quote(argument, windows: true)));
            ProcessStartInfo start;
            if (wineArch.HasValue)
            {
                start = await Wine.PrepareFred2Async(executable, commandLine, workingFolder, wineArch.Value).ConfigureAwait(false);
            }
            else
            {
                if (KnUtils.IsLinux || KnUtils.IsMacOS) KnUtils.Chmod(executable, "+x");
                start = new ProcessStartInfo { WorkingDirectory = workingFolder };
                if (includePrefix)
                    SetProcessCommand(start, executable, commandLine, includePrefix: true);
                else
                {
                    start.FileName = executable;
                    foreach (var argument in args) start.ArgumentList.Add(argument);
                }
                SetProcessEnvironment(start, includeGlobalVariables: useLaunchEnvironment);
            }
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
            start.StandardOutputEncoding = new UTF8Encoding(false);
            if (KnUtils.IsWindows || wineArch.HasValue || includePrefix) start.Environment["FSO_KEEP_STDOUT"] = "1";

            token.ThrowIfCancellationRequested();
            using var process = new Process { StartInfo = start };
            process.Start();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var exit = process.WaitForExitAsync();
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            try
            {
                await Task.WhenAll(exit, stdout, stderr).WaitAsync(timeout.Token).ConfigureAwait(false);
                return new LauncherQueryResult(await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false), process.ExitCode);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
                {
                    if (!process.HasExited) throw new IOException("Unable to stop the FSO launcher query.", ex);
                }

                try
                {
                    await exit.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                }
                catch (TimeoutException ex)
                {
                    throw new IOException("The FSO launcher query did not exit after termination.", ex);
                }

                token.ThrowIfCancellationRequested();
                throw new TimeoutException("Timed out waiting for the FSO launcher query.");
            }
#endif
        }

        internal static async Task<(string Output, string Error, int ExitCode)> ReadProcessOutputAsync(
            ProcessStartInfo startInfo, CancellationToken cancellationToken)
        {
            startInfo.UseShellExecute = false;
            startInfo.CreateNoWindow = true;
            startInfo.RedirectStandardOutput = true;
            startInfo.RedirectStandardInput = true;
            startInfo.RedirectStandardError = true;
            startInfo.StandardOutputEncoding = new UTF8Encoding(false);
            using var cmd = new Process { StartInfo = startInfo };
            cancellationToken.ThrowIfCancellationRequested();
            cmd.Start();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var registration = timeout.Token.Register(() =>
            {
                try { if (!cmd.HasExited) cmd.Kill(true); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            });
            // Drain both pipes concurrently so large diagnostics cannot block the process.
            var stdout = cmd.StandardOutput.ReadToEndAsync();
            var stderr = cmd.StandardError.ReadToEndAsync();
            await Task.WhenAll(stdout, stderr).WaitAsync(timeout.Token).ConfigureAwait(false);
            await cmd.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return (stdout.Result, stderr.Result, cmd.ExitCode);
        }

#if !ANDROID
        private static void SetProcessCommand(ProcessStartInfo startInfo, string executable, string args, bool includePrefix)
        {
            var prefix = Knossos.globalSettings.prefixCMD;
            if (!includePrefix || prefix.Length == 0)
            {
                startInfo.FileName = executable;
                startInfo.Arguments = args;
                return;
            }

            var parts = prefix.Split(" ", 2);
            startInfo.FileName = parts[0];
            startInfo.Arguments = parts.Length > 1
                ? $"{parts[1]} \"{executable}\" {args}"
                : $"\"{executable}\" {args}";
        }

        private static void SetProcessEnvironment(ProcessStartInfo startInfo, bool includeGlobalVariables)
        {
            var prefPath = GetPreferencesPathOverride();
            if (prefPath != null)
                startInfo.EnvironmentVariables["FSO_PREFERENCES_PATH"] = prefPath;

            if (!includeGlobalVariables)
                return;

            foreach (var envVar in Knossos.globalSettings.envVars.Split(","))
            {
                var parts = envVar.Split("=");
                if (parts.Length == 2)
                    startInfo.EnvironmentVariables[parts[0]] = parts[1];
            }
        }
#endif

        internal static string? GetPreferencesPathOverride()
        {
            if (KnUtils.IsAndroid)
                return null;

            if (Knossos.inPortableMode && Knossos.globalSettings.portableFsoPreferences ||
                CustomLauncher.IsCustomMode && CustomLauncher.UseCustomFSODataFolder)
            {
                var path = KnUtils.GetFSODataFolderPath();
                return Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;
            }

            return null;
        }

        /// <summary>
        /// Return the best FsoFile/executable that is valid for user system and requested type.
        /// </summary>
        /// <param name="type"></param>
        /// <returns>FsoFile or null if no a valid executable is found</returns>
        public FsoFile? GetExecutable(FsoExecType type)
        {
            if (directExec != null)
            {
                return null;
            }

            var validExecs = executables.Where(b => b.isValid && b.type == type);

            if(validExecs.Any())
            {
                foreach(var exe in validExecs)
                {
                    //Make score adjustments to force SSE2
                    if (Knossos.globalSettings.forceSSE2)
                    {
                        if (exe.arch == FsoExecArch.x64 || exe.arch == FsoExecArch.x86)
                        {
                            if (exe.score < 200)
                                exe.score += 200;
                        }
                    }
                    else
                    {
                        //If SSE2 was previously enabled on this session and its not anymore return the score to normal if it was altered
                        if (exe.arch == FsoExecArch.x64 || exe.arch == FsoExecArch.x86)
                        {
                            if (exe.score > 200)
                                exe.score -= 200;
                        }
                    }
                }
                return validExecs.MaxBy(b => b.score);
            }
            return null;
        }

        /// <summary>
        /// Return the fsofile executable fullpath
        /// </summary>
        /// <param name="fsoFile"></param>
        /// <returns>Fullpath to executable or null</returns>
        public string? GetExecutablePath(FsoFile? fsoFile)
        {
            if (directExec != null)
            {
                return directExec;
            }
            if (fsoFile == null)
                return null;
            return folderPath + fsoFile.filename;
        }

        /// <summary>
        /// Loads the Build executable list
        /// sets the correct cpu arch, os, exec type and fullpath depending if it is devmode path or not
        /// Uses the package enviroment string and completely ignores executable propeties in json
        /// In fact properties are generated here at runtime
        /// </summary>
        /// <param name="modJson"></param>
        private void LoadExecutables(Mod modJson)
        {
            if (modJson.packages != null)
            {
                foreach (var package in modJson.packages)
                {
                    FsoExecEnvironment env = GetExecEnvironment(package.environment);
                    if (package.executables != null)
                    {
                        foreach (var exec in package.executables)
                        {
                            if (exec.file != null)
                            {
                                if(!isInstalled && package.environment != null)
                                {
                                    exec.properties = FillProperties(package.environment);
                                }
                                string filename = exec.file;
                                FsoExecType type = GetExecType(exec.label);
                                FsoExecArch arch = GetExecArch(exec.properties);
                                if(modJson.devMode)
                                    executables.Add(new FsoFile(package.folder+Path.DirectorySeparatorChar+exec.file.Replace(@"./",""), folderPath, type, arch, env));
                                else
                                    executables.Add(new FsoFile(exec.file, folderPath, type, arch, env));
                            }
                            else
                            {
                                Log.Add(Log.LogSeverity.Warning, "FsoBuild.LoadExecutables", "One filename in the packages list was null and ignored " + folderPath);
                            }
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Complete mod executable properties from the enviroment string
        /// </summary>
        /// <param name="environment"></param>
        /// <returns>ModProperties</returns>
        public static ModProperties FillProperties(string environment)
        {
            var properties = new ModProperties();
            if (environment.ToLower().Contains("arm64"))
            {
                properties.arm64 = true;
                return properties;
            }
            if (environment.ToLower().Contains("arm32"))
            {
                properties.arm32 = true;
                return properties;
            }
            if (environment.ToLower().Contains("riscv64"))
            {
                properties.riscv64 = true;
                return properties;
            }
            if (environment.ToLower().Contains("riscv32"))
            {
                properties.riscv32 = true;
                return properties;
            }
            if (!environment.ToLower().Contains("avx"))
            {
                properties.sse2 = true;
            }
            if (environment.ToLower().Contains("x86_64") || environment.ToLower().Contains("x64"))
            {
                properties.x64 = true;
            }
            if (environment.ToLower().Contains("avx2"))
            {
                properties.avx2 = true;
            }
            else
            {
                if (environment.ToLower().Contains("avx"))
                {
                    properties.avx = true;
                }
            }
            return properties;
        }

        /// <summary>Returns the same single platform package used by the normal build installer.</summary>
        public static ModPackage? SelectBestPackage(IEnumerable<ModPackage> packages)
            => packages.Where(p => IsEnviromentStringValidInstall(p.environment)).MaxBy(GetPackageScore);

        public static int GetPackageScore(ModPackage package)
        {
            if (package.executables?.Count == 0 || package.executables == null) return 0;
            var arch = GetExecArch(FillProperties(package.environment ?? string.Empty));
            return DetermineScoreFromArch(arch, KnUtils.CpuArch == "X86" || KnUtils.CpuArch == "X64");
        }

        /// <summary>
        /// Determines if the current environment string is valid to download for the current system
        /// Used to determine witch packages to install for each build
        /// </summary>
        /// <param name="enviroment"></param>
        /// <returns>true if valid, false otherwise</returns>
        public static bool IsEnviromentStringValidInstall(string? enviroment)
        {
            if (enviroment == null || enviroment.Trim() == string.Empty)
            {
                return false;
            }

            if (enviroment.ToLower().Contains("windows") && !KnUtils.IsWindows || enviroment.ToLower().Contains("linux") && !KnUtils.IsLinux || enviroment.ToLower().Contains("macosx") && !KnUtils.IsMacOS || enviroment.ToLower().Contains("android") && !KnUtils.IsAndroid)
            {
                return false;
            }

            if (enviroment.ToLower().Contains("avx2") && !KnUtils.CpuAVX2 || enviroment.ToLower().Contains("avx") && !KnUtils.CpuAVX)
            {
                return false;
            }

            if (enviroment.ToLower().Contains("x86_64") && KnUtils.CpuArch == "X64")
            {
                return true;
            }
            if (enviroment.ToLower().Contains("arm64") && KnUtils.CpuArch == "Arm64")
            {
                return true;
            }
            if (enviroment.ToLower().Contains("arm32") && (KnUtils.CpuArch == "Armv6" || KnUtils.CpuArch == "Arm"))
            {
                return true;
            }
            if (enviroment.ToLower().Contains("riscv64") && KnUtils.CpuArch == "RiscV64")
            {
                return true;
            }
            if (enviroment.ToLower().Contains("riscv32") && KnUtils.CpuArch == "RiscV32")
            {
                return true;
            }
            if (KnUtils.CpuArch == "X86" && !enviroment.ToLower().Contains("x86_64") && !enviroment.ToLower().Contains("arm64") && !enviroment.ToLower().Contains("arm32"))
            {
                return true;
            }
            if (KnUtils.CpuArch == "X64" && !enviroment.ToLower().Contains("x86_64") && !enviroment.ToLower().Contains("arm64") && !enviroment.ToLower().Contains("arm32"))
            {
                return true;
            }

            if (KnUtils.CpuArch == "Arm64" && (KnUtils.IsMacOS || KnUtils.IsWindows) && !enviroment.ToLower().Contains("arm32") && !enviroment.ToLower().Contains("avx"))
            {
                return true;
            }

            return false;
        }

        /// <summary>
        /// Determine the operating system this build file is compiled for, using the enviroment string
        /// </summary>
        /// <param name="enviroment"></param>
        /// <returns>
        /// FsoExecEnvironment
        /// </returns>
        public static FsoExecEnvironment GetExecEnvironment(string? enviroment)
        {
            if (enviroment == null)
            {
                Log.Add(Log.LogSeverity.Warning, "FsoBuild.GetExecEnvironment", "Unable to determine the proper build enviroment. Env: null");
                return FsoExecEnvironment.Unknown;
            }

            if (enviroment.ToLower().Contains("windows"))
                return FsoExecEnvironment.Windows;
            if (enviroment.ToLower().Contains("linux"))
                return FsoExecEnvironment.Linux;
            if (enviroment.ToLower().Contains("mac"))
                return FsoExecEnvironment.MacOSX;
            if (enviroment.ToLower().Contains("android"))
                return FsoExecEnvironment.Android;

            Log.Add(Log.LogSeverity.Information, "FsoBuild.GetExecEnvironment", "Unable to determine the proper build enviroment. Env: " + enviroment);
            return FsoExecEnvironment.Unknown;
        }

        /// <summary>
        /// Determine the CPU arch this build file is compiled for from properties
        /// Note: FsoBuild properties are always generated at runtime from the enviroment string and not read from the json
        /// </summary>
        /// <param name="properties"></param>
        /// <returns>FsoExecArch</returns>
        public static FsoExecArch GetExecArch(ModProperties? properties)
        {
            if (properties == null || properties.other)
                return FsoExecArch.other;

            if (properties.arm32)
                return FsoExecArch.arm32;

            if (properties.arm64)
                return FsoExecArch.arm64;

            if (properties.riscv32)
                return FsoExecArch.riscv32;

            if (properties.riscv64)
                return FsoExecArch.riscv64;

            if (properties.x64)
            {
                if (properties.avx2)
                    return FsoExecArch.x64_avx2;
                else if (properties.avx)
                    return FsoExecArch.x64_avx;
                else
                    return FsoExecArch.x64;
            }
            else
            {
                if (properties.avx2)
                    return FsoExecArch.x86_avx2;
                else if(properties.avx)
                    return FsoExecArch.x86_avx;
                else
                    return FsoExecArch.x86;
            }
        }

        /// <summary>
        /// Gets the right FsoExecType from the label string
        /// Label = null => Release
        /// </summary>
        /// <param name="label"></param>
        /// <returns>FsoExecType</returns>
        public static FsoExecType GetExecType(string? label)
        {
            if (label == null)
                return FsoExecType.Release;

            switch (label.ToLower())
            {
                case "release": return FsoExecType.Release;

                case "debug":
                case "fastdebug":
                case "rollback build":
                case "fast debug": return FsoExecType.Debug;

                case "fred fastdebug":
                case "fred fast debug":
                case "fred debug":
                case "fred2debug":
                case "fred2 debug": return FsoExecType.Fred2Debug;

                case "fred":
                case "fred2": return FsoExecType.Fred2;

                case "qtfred fastdebug":
                case "qtfreddebug":
                case "qtfred debug": return FsoExecType.QtFredDebug;

                case "qtfred": return FsoExecType.QtFred;

                case "flags": return FsoExecType.Flags;

                default:
                    Log.Add(Log.LogSeverity.Warning, "FsoBuild.GetExecType", "Unable to determine FSO Exec Type. Label: " + label);
                    return FsoExecType.Unknown;
            }
        }

        /// <summary>
        /// Converts FsoExecType enum value to the right label string value
        /// </summary>
        /// <param name="fsoExecType"></param>
        /// <returns>label string</returns>
        public static string? GetLabelString(FsoExecType fsoExecType)
        {
            switch (fsoExecType)
            {
                case FsoExecType.Release: return null;
                case FsoExecType.Debug: return "debug";
                case FsoExecType.Fred2: return "fred2";
                case FsoExecType.Fred2Debug: return "fred2 debug";
                case FsoExecType.QtFred: return "qtfred";
                case FsoExecType.QtFredDebug: return "qtfred debug";
                case FsoExecType.Flags: return "flags";
            }
            return null;
        }

        /// <summary>
        /// Official FSO builds from nebula use "FSO" as id, only check stability on those.
        /// For all others the stability is "custom" since we cant really know.
        /// </summary>
        /// <param name="stability"></param>
        /// <param name="modId"></param>
        /// <returns>FsoStability</returns>
        public static FsoStability GetFsoStability(string? stability, string? modId)
        {
            if (modId == null || stability == null)
            {
                Log.Add(Log.LogSeverity.Warning, "FsoBuild.GetFsoStability", "Unable to determine the proper build stability for " + modId);
                return FsoStability.Stable;
            }

            if (modId != "FSO")
                return FsoStability.Custom;

            switch (stability)
            {
                case "stable": return FsoStability.Stable;
                case "rc": return FsoStability.RC;
                case "nightly": return FsoStability.Nightly;

                default:
                    Log.Add(Log.LogSeverity.Warning, "FsoBuild.GetFsoStability", "Unable to determine the proper build stability: " + stability);
                    return FsoStability.Stable;
            }
        }

        /// <summary>
        /// Gets the right enviroment string from exec arch and operative system
        /// </summary>
        /// <param name="arch"></param>
        /// <param name="os"></param>
        /// <returns>Enviroment String</returns>
        public static string GetEnviromentString(FsoExecArch arch, FsoExecEnvironment os)
        {
            string env = os.ToString().ToLower();

            switch(arch)
            {
                case FsoExecArch.x86: env += " && x86"; break;
                case FsoExecArch.x86_avx: env += " && x86 && avx"; break;
                case FsoExecArch.x86_avx2: env += " && x86 && avx2"; break;
                case FsoExecArch.x64: env += " && x86_64"; break;
                case FsoExecArch.x64_avx: env += " && x86_64 && avx"; break;
                case FsoExecArch.x64_avx2: env += " && x86_64 && avx2"; break;
                case FsoExecArch.arm32: env += " && arm32"; break;
                case FsoExecArch.arm64: env += " && arm64"; break;
                case FsoExecArch.riscv32: env += " && riscv32"; break;
                case FsoExecArch.riscv64: env += " && riscv64"; break;
            }

            return env;
        }

        /// <summary>
        /// Get the Title + Version string
        /// or fullpath in case of "DirectExec"
        /// </summary>
        /// <returns>string</returns>
        public override string ToString()
        {
            if(directExec != null)
                return directExec;
            return title + " " + version;
        }

        /// <summary>
        /// To use with the List .Sort()
        /// </summary>
        public static int CompareDatesAsTimestamp(FsoBuild build1, FsoBuild build2)
        {
            if(build1.date == null && build2.date == null)
                return 0;
            if(build1.date == null)
                return -1;
            if(build2.date == null) 
                return 1;
            return string.Compare(build2.date.Replace("-", "").Trim(), build1.date.Replace("-", "").Trim());
        }

        /// <summary>
        /// To use with the List .Sort()
        /// </summary>
        public static int CompareVersion(FsoBuild build1, FsoBuild build2)
        {
            //inverted
            return SemanticVersion.Compare(build2.version, build1.version);
        }

        /// <summary>
        /// Used to fix up the executable name for macOS app bundles. Takes as arguments
        /// the full path to the directory containing the current exe and the name of what
        /// is currently considered the exe.
        /// </summary>
        /// <param name="pathName"></param>
        /// <param name="fileName"></param>
        /// <returns>string</returns>
        public static string GetRealExeName(string pathName, string fileName)
        {
            try {
                if (KnUtils.IsMacOS)
                {
                    var exe = new FileInfo(Path.Combine(pathName, fileName));
                    if (exe != null && ((exe.Attributes & FileAttributes.Directory) == FileAttributes.Directory))
                    {
                        var files = Directory.GetFiles(Path.Combine(exe.FullName, "Contents/MacOS"));
                        foreach(string file in files)
                        {
                            var fi = new FileInfo(file);
                            if (fi != null && (fi.Name.ToLower().Contains("fs2_open") || fi.Name.ToLower().Contains("fred2_open") || fi.Name.ToLower().Contains("qtfred")))
                            {
                                return exe.Name + "/Contents/MacOS/" + fi.Name;
                            }
                        }
                    }
                }
            }
            catch(Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "AddUserBuildViewModel.GetExeName()", ex);
            }

            return fileName;
        }

        /// <summary>
        /// Calculate the score, keep in mind in Windows and MAC x86 can run on x64 and X86/X64 can run on ARM64
        /// No support for 32 bits ARM on Windows/Mac, also no support for x86/x64 AVX on Windows ARM
        /// If checkForceSSE2 is true then x86/x64 non AVX builds gets 100 points bonus 
        /// </summary>
        /// <param name="arch"></param>
        /// <returns>score value from 0 to 100 normally, or higher in case of SSE2 builds if they are forced</returns>
        public static int DetermineScoreFromArch(FsoExecArch arch, bool checkForceSSE2 = false)
        {
            int score = 0;
            if (KnUtils.IsWindows || KnUtils.IsMacOS)
            {
                switch (arch)
                {
                    case FsoExecArch.x64_avx2:
                        switch (KnUtils.CpuArch)
                        {
                            case "X64":
                                score += KnUtils.CpuAVX2 ? 100 : 0;
                                break;
                            case "X86":
                                break;
                            case "Arm64":
                                //score += 50;
                                break;
                            case "Arm":
                            case "Armv6":
                                break;
                            case "RiscV32":
                                break;
                            case "RiscV64":
                                break;
                        }
                        break;
                    case FsoExecArch.x64_avx:
                        switch (KnUtils.CpuArch)
                        {
                            case "X64":
                                score += KnUtils.CpuAVX ? 90 : 0;
                                break;
                            case "X86":
                                break;
                            case "Arm64":
                                //score += 45;
                                break;
                            case "Arm":
                            case "Armv6":
                                break;
                            case "RiscV32":
                                break;
                            case "RiscV64":
                                break;
                        }
                        break;
                    case FsoExecArch.x64:
                        switch (KnUtils.CpuArch)
                        {
                            case "X64":
                                score += 80;
                                if (checkForceSSE2 && Knossos.globalSettings.forceSSE2)
                                    score += 100;
                                break;
                            case "X86":
                                break;
                            case "Arm64":
                                score += 60;
                                break;
                            case "Arm":
                            case "Armv6":
                                break;
                            case "RiscV32":
                                break;
                            case "RiscV64":
                                break;
                        }
                        break;
                    case FsoExecArch.x86_avx2:
                        switch (KnUtils.CpuArch)
                        {
                            case "X64":
                                score += KnUtils.CpuAVX2 ? 50 : 0;
                                break;
                            case "X86":
                                score += KnUtils.CpuAVX2 ? 100 : 0;
                                break;
                            case "Arm64":
                                //score += 25;
                                break;
                            case "Arm":
                            case "Armv6":
                                break;
                            case "RiscV32":
                                break;
                            case "RiscV64":
                                break;
                        }
                        break;
                    case FsoExecArch.x86_avx:
                        switch (KnUtils.CpuArch)
                        {
                            case "X64":
                                score += KnUtils.CpuAVX ? 45 : 0;
                                break;
                            case "X86":
                                score += KnUtils.CpuAVX ? 90 : 0;
                                break;
                            case "Arm64":
                                //score += 15;
                                break;
                            case "Arm":
                            case "Armv6":
                                break;
                            case "RiscV32":
                                break;
                            case "RiscV64":
                                break;
                        }
                        break;
                    case FsoExecArch.x86:
                        switch (KnUtils.CpuArch)
                        {
                            case "X64":
                                score += 40;
                                if (checkForceSSE2 && Knossos.globalSettings.forceSSE2)
                                    score += 100;
                                break;
                            case "X86":
                                score += 80;
                                if (checkForceSSE2 && Knossos.globalSettings.forceSSE2)
                                    score += 100;
                                break;
                            case "Arm64":
                                score += 30;
                                break;
                            case "Arm":
                            case "Armv6":
                                break;
                            case "RiscV32":
                                break;
                            case "RiscV64":
                                break;
                        }
                        break;
                    case FsoExecArch.arm64:
                        switch (KnUtils.CpuArch)
                        {
                            case "X64":
                                break;
                            case "X86":
                                break;
                            case "Arm64":
                                score += 100;
                                break;
                            case "Arm":
                            case "Armv6":
                                break;
                            case "RiscV32":
                                break;
                            case "RiscV64":
                                break;
                        }
                        break;
                    case FsoExecArch.arm32:
                        switch (KnUtils.CpuArch)
                        {
                            case "X64":
                                break;
                            case "X86":
                                break;
                            case "Arm64":
                                break;
                            case "Arm":
                            case "Armv6":
                                score += 100;
                                break;
                            case "RiscV32":
                                break;
                            case "RiscV64":
                                break;
                        }
                        break;
                    case FsoExecArch.riscv32:
                        switch (KnUtils.CpuArch)
                        {
                            case "X64":
                                break;
                            case "X86":
                                break;
                            case "RiscV64":
                                break;
                            case "RiscV32":
                                score += 100;
                                break;
                            case "Arm64":
                                break;
                            case "Arm":
                            case "Armv6":
                                break;
                        }
                        break;
                    case FsoExecArch.riscv64:
                        switch (KnUtils.CpuArch)
                        {
                            case "X64":
                                break;
                            case "X86":
                                break;
                            case "RiscV32":
                                break;
                            case "RiscV64":
                                score += 100;
                                break;
                            case "Arm64":
                                break;
                            case "Arm":
                            case "Armv6":
                                break;
                        }
                        break;
                    default:
                        Log.Add(Log.LogSeverity.Error, "FsoFile.DetermineScore", "FsoFile.DetermineScore() is missing the case for: " + arch);
                        break;
                }
            }
            else
            {
                //Linux and Android
                switch (arch)
                {
                    case FsoExecArch.x64_avx2:
                        switch (KnUtils.CpuArch)
                        {
                            case "X64":
                                score += KnUtils.CpuAVX2 ? 100 : 0;
                                break;
                            case "X86":
                                break;
                            case "Arm64":
                                break;
                            case "Arm":
                            case "Armv6":
                                break;
                            case "RiscV32":
                                break;
                            case "RiscV64":
                                break;
                        }
                        break;
                    case FsoExecArch.x64_avx:
                        switch (KnUtils.CpuArch)
                        {
                            case "X64":
                                score += KnUtils.CpuAVX ? 90 : 0;
                                break;
                            case "X86":
                                break;
                            case "Arm64":
                                break;
                            case "Arm":
                            case "Armv6":
                                break;
                            case "RiscV32":
                                break;
                            case "RiscV64":
                                break;
                        }
                        break;
                    case FsoExecArch.x64:
                        switch (KnUtils.CpuArch)
                        {
                            case "X64":
                                score += 80;
                                break;
                            case "X86":
                                break;
                            case "Arm64":
                                break;
                            case "Arm":
                            case "Armv6":
                                break;
                            case "RiscV32":
                                break;
                            case "RiscV64":
                                break;
                        }
                        break;
                    case FsoExecArch.x86_avx2:
                        switch (KnUtils.CpuArch)
                        {
                            case "X64":
                                break;
                            case "X86":
                                score += KnUtils.CpuAVX2 ? 100 : 0;
                                break;
                            case "Arm64":
                                break;
                            case "Arm":
                            case "Armv6":
                                break;
                            case "RiscV32":
                                break;
                            case "RiscV64":
                                break;
                        }
                        break;
                    case FsoExecArch.x86_avx:
                        switch (KnUtils.CpuArch)
                        {
                            case "X64":
                                break;
                            case "X86":
                                score += KnUtils.CpuAVX ? 90 : 0;
                                break;
                            case "Arm64":
                                break;
                            case "Arm":
                            case "Armv6":
                                break;
                            case "RiscV32":
                                break;
                            case "RiscV64":
                                break;
                        }
                        break;
                    case FsoExecArch.x86:
                        switch (KnUtils.CpuArch)
                        {
                            case "X64":
                                break;
                            case "X86":
                                score += 80;
                                break;
                            case "Arm64":
                                break;
                            case "Arm":
                            case "Armv6":
                                break;
                            case "RiscV32":
                                break;
                            case "RiscV64":
                                break;
                        }
                        break;
                    case FsoExecArch.arm64:
                        switch (KnUtils.CpuArch)
                        {
                            case "X64":
                                break;
                            case "X86":
                                break;
                            case "Arm64":
                                score += 100;
                                break;
                            case "Arm":
                            case "Armv6":
                                break;
                            case "RiscV32":
                                break;
                            case "RiscV64":
                                break;
                        }
                        break;
                    case FsoExecArch.arm32:
                        switch (KnUtils.CpuArch)
                        {
                            case "X64":
                                break;
                            case "X86":
                                break;
                            case "Arm64":
                                break;
                            case "Arm":
                            case "Armv6":
                                score += 100;
                                break;
                            case "RiscV32":
                                break;
                            case "RiscV64":
                                break;
                        }
                        break;
                    case FsoExecArch.riscv32:
                        switch (KnUtils.CpuArch)
                        {
                            case "X64":
                                break;
                            case "X86":
                                break;
                            case "Arm64":
                                break;
                            case "Arm":
                            case "Armv6":
                                break;
                            case "RiscV32":
                                score += 100;
                                break;
                            case "RiscV64":
                                break;
                        }
                        break;
                    case FsoExecArch.riscv64:
                        switch (KnUtils.CpuArch)
                        {
                            case "X64":
                                break;
                            case "X86":
                                break;
                            case "Arm64":
                                break;
                            case "Arm":
                            case "Armv6":
                                break;
                            case "RiscV32":
                                break;
                            case "RiscV64":
                                score += 100;
                                break;
                        }
                        break;
                    default:
                        Log.Add(Log.LogSeverity.Error, "FsoFile.DetermineScore", "FsoFile.DetermineScore() is missing the case for: " + arch);
                        break;
                }
            }
            return score;
        }
    }

    public class FsoFile
    {
        public string filename;
        public FsoExecType type;
        public FsoExecArch arch;
        public FsoExecEnvironment env;
        public bool isValid = false;
        public bool useWine = false;
        public int score { get; internal set; } = 0;

        public FsoFile(string filename, string modpath, FsoExecType type, FsoExecArch arch, FsoExecEnvironment env)
        {
            this.filename = filename;
            this.type = type;
            this.arch = arch;
            this.env = env;
            this.score = DetermineScore(modpath);
            if(score > 0)
                isValid = true;
        }

        /// <summary>
        /// Determine FSO File score based on OS and CPU Arch
        /// </summary>
        /// <param name="modpath"></param>
        /// <returns>int score from 0 to 100</returns>
        private int DetermineScore(string modpath)
        {
            int score = 0;
            string filePath = string.Empty;
            if (modpath != string.Empty)
                filePath = Path.Combine(modpath, filename);
            /* First the cases that are an instant 0 */
            if (arch == FsoExecArch.other || env == FsoExecEnvironment.Unknown || type == FsoExecType.Unknown)
            {
                if (modpath != string.Empty)
                    Log.Add(Log.LogSeverity.Warning, "FsoFile.DetermineScore", "File: " + filePath + " has an unknown cpu arch, build or enviroment type in json.");
                return 0;
            }
            // get exe name here for exists check
            if (modpath != string.Empty && !File.Exists(filePath))
            {
                if (modpath != string.Empty)
                    Log.Add(Log.LogSeverity.Warning, "FsoFile.DetermineScore", "File: " + filePath + " does not exist!");
                return 0;
            }

            if ((env == FsoExecEnvironment.Windows && !KnUtils.IsWindows) || (env == FsoExecEnvironment.Linux && !KnUtils.IsLinux) || (env == FsoExecEnvironment.MacOSX && !KnUtils.IsMacOS) || (env == FsoExecEnvironment.Android && !KnUtils.IsAndroid))
            {
                //Fred2 on Linux over Wine exception
                //Note: this will only be valid if the exec arch matches the host cpu arch, otherwise DetermineScoreFromArch() will return 0 anyway.
                //Example: 32 bits Fred2.exe will get 0 score on a x64 cpu
                if (KnUtils.IsLinux && env == FsoExecEnvironment.Windows && (type == FsoExecType.Fred2 || type == FsoExecType.Fred2Debug))
                {
                    useWine = true;
                }
                else
                {
                    if (modpath != string.Empty)
                        Log.Add(Log.LogSeverity.Warning, "FsoFile.DetermineScore", "File: " + filePath + " is not valid for this OS. Detected: " + env);
                    return 0;
                }
            }
            
            score = FsoBuild.DetermineScoreFromArch(arch);

            return score;
        }
    }
}
