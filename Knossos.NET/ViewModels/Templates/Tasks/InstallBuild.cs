using Avalonia.Threading;
using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.NebulaApi;
using Knossos.NET.Classes.Tasks;
using Knossos.NET.Views;
using Knossos.NET.ViewModels.Templates.Fso;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.ViewModels.Templates.Tasks
{
    public partial class TaskItemViewModel : ViewModelBase
    {
        private static (bool x86, bool x64) GetRequiredVCRedistArchitectures(FsoBuild build)
        {
            bool installx86 = false;
            bool install64 = false;
            //Developer builds can contain Android, Linux and macOS packages; only Windows binaries use VCRedist.
            foreach (var ex in build.executables.Where(ex => ex.env == FsoExecEnvironment.Windows))
            {
                if (ex.arch == FsoExecArch.x86 || ex.arch == FsoExecArch.x86_avx || ex.arch == FsoExecArch.x86_avx2)
                    installx86 = true;
                if (ex.arch == FsoExecArch.arm64 || ex.arch == FsoExecArch.x64 || ex.arch == FsoExecArch.x64_avx || ex.arch == FsoExecArch.x64_avx2)
                    install64 = true;
            }
            return (installx86, install64);
        }

        private async Task<bool> InstallVCRedist(bool is86 = false) {
            var fileTask = new TaskItemViewModel(); // Crete new task
            await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, fileTask)); //insert task into this job TaskList
            Info = "Tasks: " + ProgressCurrent + "/" + (++ProgressBarMax); //Update progress  
            var path = "";
            if (is86) { path = Path.Combine(KnUtils.GetKnossosDataFolderPath(), "vc_redist.x86.exe"); }
            else { path = Path.Combine(KnUtils.GetKnossosDataFolderPath(), "vc_redist.x64.exe"); }
            var fileUrl = "";
            if (is86)
            {
                fileUrl = "https://aka.ms/vc14/vc_redist.x86.exe";
            } //installs both x64 and arm versons
            else { fileUrl = "https://aka.ms/vc14/vc_redist.x64.exe"; }
            var result = await fileTask.DownloadFile(fileUrl, path, "Downloading VCRedist", false, null, cancellationTokenSource); // Start and await to finish
                                                                                                                                       //Always check for cancel before executing the file
            if (cancellationTokenSource != null && cancellationTokenSource.IsCancellationRequested)
            {
                throw new TaskCanceledException();
            }

            if (result.HasValue && result.Value)
            {
                //Assembly assembly = Assembly.GetExecutingAssembly();
                //using Stream resourceStream = assembly.GetManifestResourceStream(resourceName)??throw new Exception("Resource not found!");
                //Execute the installer
                Info = "Tasks: " + (++ProgressCurrent) + "/" + ProgressBarMax;
                //Retry a couple of times incase we get locked out by av temporealy
                int retries = 5;
                while (retries > 0)
                {
                    try
                    {     
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = path,
                            Arguments = "/install /quiet /norestart",
                            Verb = "runas",
                            UseShellExecute = true
                        })?.WaitForExit();
                        break; // Success!
                    }
                    catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 32) // Error code for "File in use"
                    {
                        retries--;
                        if (retries == 0) throw;
                        System.Threading.Thread.Sleep(500); // Wait 500ms for AV to finish scanning
                    }
                }

                if (File.Exists(path)) File.Delete(path);
                return true;
            }
            else
            {
                throw new Exception("Error while downloading file: " + fileUrl);
            }     
        }

        public async Task<FsoBuild?> InstallBuild(FsoBuild build, FsoBuildItemViewModel? sender, CancellationTokenSource? cancelSource = null, Mod? modJson = null, List<ModPackage>? modifyPkgs = null, bool cleanupOldVersions = false, bool installInDevMode = false, Action<string>? reportError = null, string? libraryPath = null)
        {
            string? modPath = null;
            bool installed = false;
            try
            {
                if (!TaskIsSet)
                {
                    TaskIsSet = true;
                    installID = build.id;
                    installVersion = build.version;
                    if (cancelSource != null)
                    {
                        cancellationTokenSource = cancelSource;
                    }
                    else
                    {
                        cancellationTokenSource = new CancellationTokenSource();
                    }
                    CancelButtonVisible = true;

                    Name = "Downloading " + build.ToString();
                    if (modifyPkgs != null)
                        Name = "Modifying " + build.ToString();

                    ShowProgressText = false;
                    await Dispatcher.UIThread.InvokeAsync(() => TaskRoot.Add(this));
                    Info = "In Queue";

                    //Wait in Queue
                    while (TaskViewModel.Instance!.taskQueue.Count > 0 && TaskViewModel.Instance!.taskQueue.Peek() != this)
                    {
                        await Task.Delay(1000);
                        if (cancellationTokenSource.IsCancellationRequested)
                        {
                            throw new TaskCanceledException();
                        }
                    }

                    cancellationTokenSource.Token.ThrowIfCancellationRequested();
                    // Recheck when this request reaches the head of the queue.
                    var existing = Knossos.GetInstalledBuild(build.id, build.version);
                    if (modifyPkgs == null && existing?.IsValidBuild() == true &&
                        existing.executables.Any(e => e.isValid && File.Exists(Path.Combine(existing.folderPath, e.filename))))
                    {
                        IsCompleted = true;
                        CancelButtonVisible = false;
                        Info = "Already installed";
                        return existing;
                    }
                    Info = "Starting";

                    //parse repo to get the data we need
                    if (modJson == null)
                    {
                        modJson = await Nebula.GetModData(build.id, build.version);
                    }

                    if (cancellationTokenSource.IsCancellationRequested)
                    {
                        throw new TaskCanceledException();
                    }

                    if (modJson != null)
                    {
                        if (modifyPkgs == null)
                        {
                            //Keep the build entry's metadata unchanged so cancelled/failed installs can be retried in either mode.
                            modJson = JsonSerializer.Deserialize<Mod>(JsonSerializer.Serialize(modJson))!;
                        }

                        /*
                            -Parse all files we need to download
                            -Delete all incompatible packages with system/cpu
                            -Generate the executable properties for valid packages
                            -Add all "ModFile" to a new list for easy access
                            -Create all folders
                            -Create the download token on the root of the mod.
                            -Set all the data needed here, number of tasks, etc for the progress bar and info
                            -Main progress max value is calculated as follows: ( Number of files to download * 2 ) + 1
                             (Download, Decompression, Download banner/tile images)
                        */
                        //Reject build metadata with traversal sequences in path-component fields. Without this guard a
                        //malicious Nebula response (id="..\\..\\..", version="../etc"...) would poison modPath itself,
                        //causing the IsSubPath checks on file.dest / file.filename below to validate against the poisoned base.
                        if (!KnUtils.IsSafePathComponent(modJson.id) ||
                            !KnUtils.IsSafePathComponent(modJson.version))
                        {
                            Log.Add(Log.LogSeverity.Error, "TaskItemViewModel.InstallBuild()", "Refusing to install: build has unsafe id/version: id=" + modJson.id + " version=" + modJson.version);
                            CancelTaskCommand();
                            throw new TaskCanceledException();
                        }
                        if (modifyPkgs == null)
                        {
                            //Automatic installs stay normal; developer mode requires an explicit choice and write access.
                            modJson.devMode = installInDevMode && Nebula.userIsLoggedIn &&
                                (await Nebula.GetEditableModIDs())?.Contains(modJson.id) == true;
                            if (cancellationTokenSource.IsCancellationRequested)
                            {
                                throw new TaskCanceledException();
                            }
                        }

                        foreach (var pkg in modJson.packages)
                        {
                            //Official builds may omit folder; dev installs need a separate directory per package.
                            if (modifyPkgs == null && modJson.devMode && string.IsNullOrEmpty(pkg.folder))
                            {
                                pkg.folder = pkg.name;
                            }
                            if (pkg.folder != null && !KnUtils.IsSafePathComponent(pkg.folder))
                            {
                                Log.Add(Log.LogSeverity.Error, "TaskItemViewModel.InstallBuild()", "Refusing to install: build " + modJson.id + " has unsafe package folder: " + pkg.folder);
                                CancelTaskCommand();
                                throw new TaskCanceledException();
                            }
                        }

                        List<ModFile> files = new List<ModFile>();
                        string modFolder = modJson.id + "-" + modJson.version;
                        var installedPath = modifyPkgs != null ? (existing ?? build).folderPath : existing?.folderPath;
                        var installedLibrary = Knossos.GetLibraryForPath(installedPath);
                        var destinationLibrary = installedLibrary ?? libraryPath ?? Knossos.GetKnossosLibraryPath();
                        if (destinationLibrary == null || modifyPkgs != null && installedLibrary == null)
                            throw new IOException("The build library is no longer configured.");
                        if (installedLibrary != null && !Directory.Exists(installedLibrary))
                            throw new IOException($"The installed build's library '{installedLibrary}' is unavailable.");
                        if (libraryPath != null && (!Knossos.LibraryPathComparer.Equals(destinationLibrary, libraryPath) ||
                            !Knossos.GetLibraryPaths().Contains(libraryPath, Knossos.LibraryPathComparer) || !Directory.Exists(libraryPath)))
                            throw new IOException($"The build cannot be installed in '{libraryPath}'. Check that the library is available and that the build is not already present in another library.");

                        var destination = installedLibrary != null
                            ? Path.TrimEndingDirectorySeparator(installedPath!)
                            : Path.Combine(destinationLibrary, "bin", modFolder);
                        if (!Knossos.IsPathInLibrary(destinationLibrary, destination) ||
                            Knossos.LibraryPathComparer.Equals(destination, destinationLibrary))
                            throw new IOException($"The build folder '{destination}' must be inside the library.");
                        if (libraryPath != null && installedLibrary == null && (Directory.Exists(destination) || File.Exists(destination)))
                            throw new IOException($"The build folder '{destination}' already exists.");
                        modPath = destination;
                        if (modifyPkgs != null)
                        {
                            //Modify Build
                            installed = true;
                            foreach (var pkg in modifyPkgs)
                            {
                                var installedPkg = modJson.packages.FirstOrDefault(p => p.name == pkg.name && p.folder == pkg.folder);

                                if (installedPkg != null && !pkg.isSelected)
                                {
                                    //If it is installed but not selected, delete it
                                    try
                                    {
                                        var deleteTask = new TaskItemViewModel();
                                        deleteTask.ShowMsg("Deleting pkg: " + pkg.name, null);
                                        await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, deleteTask));
                                        if (pkg.filelist != null)
                                        {
                                            foreach (var f in pkg.filelist)
                                            {
                                                if (File.Exists(modPath + Path.DirectorySeparatorChar + f.filename))
                                                {
                                                    File.Delete(modPath + Path.DirectorySeparatorChar + f.filename);
                                                }
                                            }
                                            deleteTask.IsCompleted = true;
                                        }
                                    }
                                    catch (Exception ex)
                                    {
                                        Log.Add(Log.LogSeverity.Warning, "TaskItemViewModel.InstallBuild()", ex);
                                    }
                                    modJson.packages.Remove(installedPkg);
                                    continue;
                                }

                                if (installedPkg == null && pkg.isSelected)
                                {
                                    //if it is not installed and selected, install it
                                    files.AddRange(pkg.files!);
                                    foreach (ModExecutable exec in pkg.executables!)
                                    {
                                        exec.properties = FsoBuild.FillProperties(pkg.environment!);
                                    }
                                    modJson.packages.Add(pkg);
                                }
                            }
                        }
                        else if (modJson.devMode)
                        {
                            //Keep every platform/architecture package in its own folder for editing and uploading.
                            foreach (var pkg in modJson.packages)
                            {
                                foreach (var file in pkg.files ?? Array.Empty<ModFile>())
                                {
                                    file.dest = Path.Combine(pkg.folder ?? string.Empty, file.dest ?? string.Empty);
                                    files.Add(file);
                                }
                                foreach (var exec in pkg.executables ?? new List<ModExecutable>())
                                {
                                    exec.properties = FsoBuild.FillProperties(pkg.environment ?? string.Empty);
                                }
                            }
                        }
                        else
                        {
                            var bestPackage = FsoBuild.SelectBestPackage(modJson.packages);
                            if (bestPackage == null) throw new InvalidOperationException("This build has no compatible platform package.");
                            modJson.packages = new List<ModPackage> { bestPackage };
                            files.AddRange(bestPackage.files ?? Array.Empty<ModFile>());
                            bestPackage.buildScore = FsoBuild.GetPackageScore(bestPackage);
                            foreach (var executable in bestPackage.executables ?? new List<ModExecutable>())
                            {
                                executable.properties = FsoBuild.FillProperties(bestPackage.environment ?? string.Empty);
                                executable.score = bestPackage.buildScore;
                            }
                        }

                        Directory.CreateDirectory(modPath);

                        foreach (var file in files)
                        {
                            if (file.dest != null && file.dest.Trim() != string.Empty)
                            {
                                if (!KnUtils.IsSubPath(modPath, file.dest))
                                {
                                    Log.Add(Log.LogSeverity.Error, "TaskItemViewModel.InstallBuild()", $"Unsafe dest path in build '{build.id}': {file.dest}");
                                    CancelTaskCommand();
                                    return null;
                                }
                                Directory.CreateDirectory(modPath + Path.DirectorySeparatorChar + file.dest);
                            }
                        }

                        ProgressBarMin = 0;
                        //sender.ProgressBarCurrent = ProgressCurrent = 0;
                        ProgressCurrent = 0;
                        //sender.ProgressBarMax = ProgressBarMax = (files.Count * 2) + 1;
                        ProgressBarMax = (files.Count * 2) + 1;
                        Info = "Tasks: 0/" + ProgressBarMax;

                        try
                        {
                            File.Create(modPath + Path.DirectorySeparatorChar + "knossos_net_download.token").Close();
                        }
                        catch { }

                        if (cancellationTokenSource.IsCancellationRequested)
                        {
                            throw new TaskCanceledException();
                        }

                        /*
                            -Use parallel to process this new list, the max parallelism is the max number of concurrent downloads
                            -Always check canceltask before executing something
                            -Download File -> Verify Checksum -> Extract file
                            -Increase main progress when: 
                             File starts to download, File finishes downloading, Decompression starts, Decompression ends, Image download completed
                        */
                        await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = Knossos.globalSettings.maxConcurrentSubtasks, CancellationToken = cancellationTokenSource.Token }, async (file, token) =>
                        {
                            if (cancellationTokenSource.IsCancellationRequested)
                            {
                                throw new TaskCanceledException();
                            }

                            //Download
                            var fileTask = new TaskItemViewModel();
                            await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, fileTask));
                            if (file.dest == null)
                            {
                                file.dest = string.Empty;
                            }

                            Info = "Tasks: " + ProgressCurrent + "/" + ProgressBarMax;
                            if (string.IsNullOrEmpty(file.filename) || !KnUtils.IsSubPath(modPath, file.filename))
                            {
                                Log.Add(Log.LogSeverity.Error, "TaskItemViewModel.InstallBuild()", $"Unsafe filename in build '{build.id}': {file.filename}");
                                CancelTaskCommand();
                                throw new TaskCanceledException();
                            }
                            var fileFullPath = modPath + Path.DirectorySeparatorChar + file.filename;
                            var result = await fileTask.DownloadFile(file.urls!, fileFullPath, "Downloading " + file.filename, false, null, cancellationTokenSource, applyMirrorPreferences: true);

                            if (cancellationTokenSource.IsCancellationRequested)
                            {
                                throw new TaskCanceledException();
                            }

                            if (result.HasValue && result.Value)
                            {
                                //sender.ProgressBarCurrent = ++ProgressCurrent;
                                ++ProgressCurrent;
                                Info = "Tasks: " + ProgressCurrent + "/" + ProgressBarMax;
                            }
                            else
                            {
                                throw new Exception("Error while downloading file: " + fileFullPath);
                            }

                            //Checksum
                            if (file.checksum != null && file.checksum.Count() > 0)
                            {
                                if (file.checksum[0].ToLower() == "sha256")
                                {
                                    using (FileStream? filehash = new FileStream(fileFullPath, FileMode.Open, FileAccess.Read))
                                    {
                                        using (SHA256 checksum = SHA256.Create())
                                        {
                                            filehash.Position = 0;
                                            var hashValue = BitConverter.ToString(await checksum.ComputeHashAsync(filehash)).Replace("-", String.Empty);
                                            filehash.Close();
                                            if (hashValue.ToLower() != file.checksum[1].ToLower())
                                            {
                                                //Nightlies Errata #1
                                                //All Nightlies older than 20230805 got their checksum changed when they got moved and data is not updated in the DB
                                                if (build.id == "FSO" && build.stability == FsoStability.Nightly && build.date != null && string.Compare("2023-08-05", build.date) >= 0)
                                                {
                                                    fileTask.Info += " Nightlies Errata #1";
                                                    Log.Add(Log.LogSeverity.Warning, "TaskItemViewModel.InstallBuild()", "The downloaded file hash was incorrect, expected: " + file.checksum[1] + " Calculated Hash: " + hashValue + " (Nightly Errata #1)");
                                                }
                                                else
                                                {
                                                    fileTask.Info += " Checksum Mismatch!";
                                                    throw new Exception("The downloaded file hash was incorrect, expected: " + file.checksum[1] + " Calculated Hash: " + hashValue);
                                                }
                                            }
                                            else
                                            {
                                                fileTask.Info += " Checksum OK!";
                                            }
                                        }
                                    }
                                }
                                else
                                {
                                    Log.Add(Log.LogSeverity.Warning, "TaskItemViewModel.InstallBuild()", "Unsupported checksum crypto, skipping checksum check :" + file.checksum[0]);
                                }
                            }

                            if (cancellationTokenSource.IsCancellationRequested)
                            {
                                throw new TaskCanceledException();
                            }

                            //Decompress
                            var decompressTask = new TaskItemViewModel();
                            await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, decompressTask));
                            var decompResult = await decompressTask.DecompressNebulaFile(fileFullPath, file.filename, modPath + Path.DirectorySeparatorChar + file.dest, cancellationTokenSource);
                            if (!decompResult)
                            {
                                Log.Add(Log.LogSeverity.Error, "TaskItemViewModel.InstallBuild()", "Error while decompressing the file " + fileFullPath);
                                CancelTaskCommand();
                                throw new TaskCanceledException();
                            }
                            //sender.ProgressBarCurrent = ++ProgressCurrent;
                            ++ProgressCurrent;
                            File.Delete(fileFullPath);
                        });
                        files.Clear();

                        /*
                            -Delete the download token.
                            -Download tile and banner images, update those file names on json, increase progress
                            -Add folder name and full path to the modJson before creating the fsobuild
                            -Set modJson installed to true before saving json
                            -Serialize json to folder
                            -Create the FsoBuild object and add it to the main list
                            -Return the same FsoObject so it can be updated on the FsoBuildView
                        */

                        if (cancellationTokenSource.IsCancellationRequested)
                        {
                            throw new TaskCanceledException();
                        }

                        //Download Tile Image
                        if (!string.IsNullOrEmpty(modJson.tile) && modifyPkgs == null)
                        {
                            Directory.CreateDirectory(modPath + Path.DirectorySeparatorChar + "kn_images");
                            var uri = new Uri(modJson.tile);
                            using (var fs = await KnUtils.GetRemoteResourceStream(modJson.tile))
                            {
                                var tileTask = new TaskItemViewModel();
                                await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, tileTask));
                                tileTask.ShowMsg("Getting tile image", null);
                                if (fs != null)
                                {
                                    using (var destImg = new FileStream(modPath + Path.DirectorySeparatorChar + "kn_images" + Path.DirectorySeparatorChar + Path.GetFileName(uri.LocalPath), FileMode.Create, FileAccess.Write))
                                    {
                                        await fs.CopyToAsync(destImg);
                                        fs.Close();
                                        destImg.Close();
                                    }
                                }
                            }
                            modJson.tile = "kn_images" + Path.DirectorySeparatorChar + Path.GetFileName(uri.LocalPath);
                        }


                        if (cancellationTokenSource.IsCancellationRequested)
                        {
                            throw new TaskCanceledException();
                        }


                        //Download Banner Image
                        if (!string.IsNullOrEmpty(modJson.banner) && modifyPkgs == null)
                        {
                            Directory.CreateDirectory(modPath + Path.DirectorySeparatorChar + "kn_images");
                            var uri = new Uri(modJson.banner);
                            using (var fs = await KnUtils.GetRemoteResourceStream(modJson.banner))
                            {
                                var bannerTask = new TaskItemViewModel();
                                await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, bannerTask));
                                bannerTask.ShowMsg("Getting banner image", null);
                                if (fs != null)
                                {
                                    using (var destImg = new FileStream(modPath + Path.DirectorySeparatorChar + "kn_images" + Path.DirectorySeparatorChar + Path.GetFileName(uri.LocalPath), FileMode.Create, FileAccess.Write))
                                    {
                                        await fs.CopyToAsync(destImg);
                                        fs.Close();
                                        destImg.Close();
                                    }
                                }
                            }
                            modJson.banner = "kn_images" + Path.DirectorySeparatorChar + Path.GetFileName(uri.LocalPath);
                        }

                        if (cancellationTokenSource.IsCancellationRequested)
                        {
                            throw new TaskCanceledException();
                        }

                        //Download Screenshots
                        if (modJson.screenshots != null && modJson.screenshots.Any() && modifyPkgs == null)
                        {
                            Directory.CreateDirectory(modPath + Path.DirectorySeparatorChar + "kn_images");
                            var scList = new List<string>();
                            foreach (var sc in modJson.screenshots)
                            {
                                if (cancellationTokenSource.IsCancellationRequested)
                                {
                                    throw new TaskCanceledException();
                                }
                                var uri = new Uri(sc);
                                using (var fs = await KnUtils.GetRemoteResourceStream(sc))
                                {
                                    var scTask = new TaskItemViewModel();
                                    await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, scTask));
                                    scTask.ShowMsg("Getting screenshot #" + scList.Count() + " image", null);
                                    if (fs != null)
                                    {
                                        using (var destImg = new FileStream(modPath + Path.DirectorySeparatorChar + "kn_images" + Path.DirectorySeparatorChar + Path.GetFileName(uri.LocalPath), FileMode.Create, FileAccess.Write))
                                        {
                                            await fs.CopyToAsync(destImg);
                                            fs.Close();
                                            destImg.Close();
                                        }
                                    }
                                }
                                scList.Add("kn_images" + Path.DirectorySeparatorChar + Path.GetFileName(uri.LocalPath));
                            }
                            modJson.screenshots = scList.ToArray();
                        }

                        if (cancellationTokenSource.IsCancellationRequested)
                        {
                            throw new TaskCanceledException();
                        }

                        /**/
                        //sender.ProgressBarCurrent = ++ProgressCurrent;
                        ++ProgressCurrent;
                        Info = "Tasks: " + ProgressCurrent + "/" + ProgressBarMax;
                        modJson.fullPath = modPath + Path.DirectorySeparatorChar;
                        modJson.folderName = Path.GetFileName(modPath);
                        modJson.installed = true;
                        modJson.inNebula = true;
                        modJson.SaveJson();
                        try
                        {
                            File.Delete(modJson.fullPath + Path.DirectorySeparatorChar + "knossos_net_download.token");
                        }
                        catch (Exception ex)
                        {
                            Log.Add(Log.LogSeverity.Error, "TaskItemViewModel.InstallBuild()", ex);
                        }
                        FsoBuild newBuild = new FsoBuild(modJson);
                        if (modifyPkgs == null)
                        {
                            // Replace any stale registration left by a previous failed request.
                            var previous = Knossos.GetInstalledBuild(newBuild.id, newBuild.version);
                            if (previous != null) Knossos.RemoveBuild(previous);
                            Knossos.AddBuild(newBuild);
                            DeveloperModsViewModel.Instance?.UpdateListedFsoBuildVersionsInEditor();
                        }
                        if (modJson.devMode)
                        {
                            await Dispatcher.UIThread.InvokeAsync(() => MainViewModel.Instance!.AddDevMod(modJson), DispatcherPriority.Background);
                            //Update version editor if needed
                            DeveloperModsViewModel.Instance?.UpdateVersionManager(modJson.id);
                        }
                        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                        {
                            //Use the architectures of Windows binaries in the build, not the host CPU architecture.
                            var (installx86, install64) = GetRequiredVCRedistArchitectures(newBuild);
                            if (installx86)
                            {
                                string keyPath = @"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x86";
                                using (RegistryKey? key = Registry.LocalMachine.OpenSubKey(keyPath))
                                {
                                    if (key != null)
                                    {
                                        // 'Bld' is a DWORD representing the build version
                                        object? bldValue = key.GetValue("Bld");
                                        if (bldValue != null && int.TryParse(bldValue.ToString(), out int bld))
                                        {
                                            // Example: 2022 runtimes typically have build numbers > 30000
                                            installx86 = false;
                                        }
                                    }
                                }
                            }
                            if (install64)
                            {
                                string keyPath = @"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64";
                                using (RegistryKey? key = Registry.LocalMachine.OpenSubKey(keyPath))
                                {
                                    if (key != null)
                                    {
                                        // 'Bld' is a DWORD representing the build version
                                        object? bldValue = key.GetValue("Bld");
                                        if (bldValue != null && int.TryParse(bldValue.ToString(), out int bld))
                                        {
                                            // Example: 2022 runtimes typically have build numbers > 30000
                                            install64 = false;
                                        }
                                    }
                                }
                            }
                            if (installx86)
                            {
                                await InstallVCRedist(true);
                            }
                            if (install64) { await InstallVCRedist(false); }                         
                        }
                    
                        IsCompleted = true;
                        CancelButtonVisible = false;
                        //Re-run Dependencies checks 
                        MainViewModel.Instance?.RunModStatusChecks();

                        // Clean old versions
                        if (cleanupOldVersions)
                        {
                            try
                            {
                                var versions = Knossos.GetInstalledBuildsList(build.id, build.stability);
                                if (versions != null)
                                {
                                    versions.Remove(build);
                                    if (versions.Any())
                                    {
                                        foreach (var version in versions.ToList())
                                        {
                                            //Check if it is inferior to the one we just installed
                                            if (SemanticVersion.Compare(build.version, version.version) >= 1)
                                            {
                                                bool inUse = ModInstallOperation.IsVersionPending(version.id, version.version);
                                                string inUseMods = inUse ? "a pending installation, " : "";
                                                foreach (var m in Knossos.GetInstalledModList(null))
                                                {
                                                    if (m != null && m.id != build.id)
                                                    {
                                                        var deps = m.GetModDependencyList();
                                                        if (deps != null)
                                                        {
                                                            foreach (var dep in deps)
                                                            {
                                                                var depMod = dep.SelectBuild();
                                                                if (depMod == version)
                                                                {
                                                                    inUse = true;
                                                                    inUseMods += m + ", ";
                                                                }
                                                            }
                                                        }
                                                    }
                                                }
                                                if (inUse)
                                                {
                                                    Log.Add(Log.LogSeverity.Information, "TaskItemViewModel.InstallBuild()", "Cleanup: " + version + " is in use by these mods: " + inUseMods + ". Skipping.");
                                                }
                                                else
                                                {
                                                    //Safe to delete
                                                    FsoBuildItemViewModel? uiItem = null;
                                                    switch (version.stability)
                                                    {
                                                        case FsoStability.Stable: uiItem = FsoBuildsViewModel.Instance!.StableItems.FirstOrDefault(x => x.build != null && x.build.version == version.version); break;
                                                        case FsoStability.RC: uiItem = FsoBuildsViewModel.Instance!.RcItems.FirstOrDefault(x => x.build != null && x.build.version == version.version); break;
                                                        case FsoStability.Nightly: uiItem = FsoBuildsViewModel.Instance!.NightlyItems.FirstOrDefault(x => x.build != null && x.build.version == version.version); break;
                                                        case FsoStability.Custom: uiItem = FsoBuildsViewModel.Instance!.CustomItems.FirstOrDefault(x => x.build != null && x.build.version == version.version); break;
                                                    }

                                                    if (uiItem != null)
                                                    {
                                                        Log.Add(Log.LogSeverity.Information, "TaskItemViewModel.InstallBuild()", "Cleanup: " + version + " is not in use, deleting...");
                                                        var msgtask = new TaskItemViewModel();
                                                        msgtask.ShowMsg("Cleanup: Deleting " + version.version, null);
                                                        await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, msgtask));
                                                        await FsoBuildsViewModel.Instance!.DeleteBuild(version, uiItem, false);
                                                        //If the build is custom and the dev editor is open and loaded this build id, reset it
                                                        if (version.stability == FsoStability.Custom)
                                                            await Dispatcher.UIThread.InvokeAsync(() => DeveloperModsViewModel.Instance!.ResetModEditor(version.id));
                                                    }
                                                    else
                                                    {
                                                        Log.Add(Log.LogSeverity.Error, "TaskItemViewModel.InstallBuild()", "Cleanup: Unable to find" + version + " in the UI items, so we can't auto delete.");
                                                    }
                                                }
                                            }
                                            else
                                            {
                                                Log.Add(Log.LogSeverity.Information, "TaskItemViewModel.InstallBuild()", "Cleanup: " + version + " is newer than " + build + ". Skipping.");
                                            }
                                        }
                                        MainViewModel.Instance?.RunModStatusChecks();
                                    }
                                    else
                                    {
                                        //Nothing to cleanup
                                        var msgtask = new TaskItemViewModel();
                                        msgtask.ShowMsg("Cleanup: Nothing to cleanup.", null);
                                        await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, msgtask));
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                var msgtask = new TaskItemViewModel();
                                msgtask.ShowMsg("Cleanup: An error has ocurred, check logs.", null);
                                await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, msgtask));
                                Log.Add(Log.LogSeverity.Error, "TaskItemViewModel.InstallMod()", ex);
                            }
                        }

                        // The queue slot is released in finally after all cleanup has finished.
                        /*
                            If flag data wasnt loaded, load it now
                        */
                        if (!Knossos.flagDataLoaded)
                        {
                            MainViewModel.Instance?.GlobalSettingsLoadData();
                        }
                        return newBuild;
                    }
                    else
                    {
                        cancellationTokenSource?.Cancel(); //if some error has ocurred cancel everything
                        Log.Add(Log.LogSeverity.Error, "TaskItemViewModel.InstallBuild()", "Unable to find mod in Nebula repo, requested id:" + build.id + " version: " + build.version);
                        return null;
                    }
                }
                else
                {
                    throw new Exception("The task is already set, it cant be changed or re-assigned.");
                }
            }
            catch (OperationCanceledException)
            {
                /*
                    Task cancel requested by user
                */
                IsCompleted = false;
                CancelButtonVisible = false;
                IsCancelled = true;
                Info = "Cancel Requested";
                await Task.Delay(2000); //give time for child tasks to cancel first
                Info = "Task Cancelled";
                try
                {
                    if (modPath != null && !installed)
                    {
                        Directory.Delete(modPath, true);
                    }
                }
                catch { }
                //Only dispose the token if it was created locally
                if (cancelSource == null)
                {
                    cancellationTokenSource?.Dispose();
                }
                return null;
            }
            catch (Exception ex)
            {
                /*
                    Task cancel forced due to a error
                */
                IsCompleted = false;
                IsCancelled = true;
                CancelButtonVisible = false;
                cancellationTokenSource?.Cancel();
                Info = "Cancel Requested";
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    //Messagebox is not thread safe!
                    if (reportError != null) reportError(build + ": " + ex.Message);
                    else await MessageBox.Show(MainWindow.instance, "An error was ocurred during the download of the mod: " + build.ToString() + ". Error: " + ex.Message, "Error", MessageBox.MessageBoxButtons.OK);
                });

                await Task.Delay(2000); //give time for child tasks to cancel first
                Info = "Task Failed";
                try
                {
                    if (modPath != null && !installed)
                    {
                        Directory.Delete(modPath, true);
                    }
                }
                catch { }
                //Only dispose the token if it was created locally
                if (cancelSource == null)
                {
                    cancellationTokenSource?.Dispose();
                }
                Log.Add(Log.LogSeverity.Error, "TaskItemViewModel.InstallBuild()", ex);
                return null;
            }
            finally { TaskViewModel.Instance?.CompleteQueuedTask(this); }
        }
    }
}
