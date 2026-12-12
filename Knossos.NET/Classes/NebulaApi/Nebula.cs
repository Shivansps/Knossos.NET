using System.Text.Json;
using System;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using System.Text;
using System.Net.Http;
using System.Threading.Tasks;
using Knossos.NET.ViewModels;
using System.Linq;
using System.Text.Json.Serialization;
using Avalonia.Threading;
using System.Collections.Generic;
using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.ModEditor;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Settings;
using System.Threading;
using System.Security.Cryptography;
using Knossos.NET.Views;

namespace Knossos.NET.Classes.NebulaApi
{
    /// <summary>
    /// Model to handle all the Nebula website operations.
    /// </summary>
    public static class Nebula
    {
        private class NewerModVersionsData
        {
            public string Id { get; set; } = string.Empty;
            public string Version { get; set; } = string.Empty;
        }

        private struct NebulaSettings
        {
            public string? repoV2Etag { get; set; }
            public string? repoV2Source { get; set; }
            public string? user { get; set; }
            public string? pass { get; set; }
            public bool logged { get; set; }
            public List<NewerModVersionsData> NewerModsVersions { get; set; }


            public NebulaSettings()
            {
                repoV2Etag = null;
                repoV2Source = null;
                user = null;
                pass = null;
                logged = false;
                NewerModsVersions = new List<NewerModVersionsData>();
            }
        }

        private struct NebulaCache
        { 
            public string modID { get; set; }
            public string modVersion { get; set; }
            public string modString { get; set; }
        }

        private static readonly string[] productionRepoUrls = {
                @"https://fsnebula.org/storage/repo_v2.json",
                @"https://cf.fsnebula.org/storage/repo_v2.json",
                @"https://fsnebula.space/storage/repo_v2.json"
        };
        private static readonly string[] developmentRepoUrls = { "https://dev.fsnebula.space/storage/repo_v2.json" };

        private static readonly string[] productionApiUrls = {
            @"https://api.fsnebula.org/api/1/",
            @"https://fsnebula.space/api/1/" 
        };
        private static readonly string[] developmentApiUrls = { "https://apidev.fsnebula.space/api/1/" };
        private static bool? useDevelopmentServer;
        internal static bool IsDevelopmentServer => useDevelopmentServer == true;
        private static string[] RepoUrls => IsDevelopmentServer ? developmentRepoUrls : productionRepoUrls;
        private static string[] ApiUrls => IsDevelopmentServer ? developmentApiUrls : productionApiUrls;
        private static string apiURL = productionApiUrls[0];

        private static string WebsiteUrl => IsDevelopmentServer ? "https://dev.fsnebula.space/" : "https://fsnebula.org/";
        private static string SettingsPath => Path.Combine(KnUtils.GetKnossosDataFolderPath(),
            IsDevelopmentServer ? "nebula_dev.json" : "nebula.json");
        private static string RepoPath => Path.Combine(KnUtils.GetKnossosDataFolderPath(),
            IsDevelopmentServer ? "repo_v2_dev.json" : "repo_v2.json");
        private static string TemporaryRepoPath => Path.Combine(KnUtils.GetKnossosDataFolderPath(),
            IsDevelopmentServer ? "repo_v2_dev_temp.json" : "repo_v2_temp.json");
        private static readonly bool listFS2Override = false;
        private static readonly SemaphoreSlim catalogRefreshLock = new(1, 1);
        private static CancellationTokenSource? cancellationToken = null;
        public static bool repoLoaded = false;
        private static NebulaSettings settings = new NebulaSettings();
        private static string? apiUserToken = null;
        public static bool userIsLoggedIn { get { return settings.logged; } }
        public static string? userName { get { return settings.user; } }
        public static string? userPass { get { return settings.pass != null ? KnUtils.StringDecryption(settings.pass) : null; } }
        private static Mod[]? privateMods;
        private static volatile NebulaCatalog? catalog;
        internal static bool IsCatalogAvailable => catalog != null;
        private static string MirrorSettingsKey => IsDevelopmentServer ? "development" : "production";
        internal static IReadOnlyList<NebulaCatalog.Mirror> CatalogMirrors =>
            catalog?.Mirrors ?? Array.Empty<NebulaCatalog.Mirror>();
        internal static bool IsCatalogMirror(Uri url) => CatalogMirrors.Any(mirror => mirror.Contains(url));

        internal static HashSet<string> GetDisabledMirrors(IReadOnlyList<NebulaCatalog.Mirror> mirrors)
        {
            var settings = Knossos.globalSettings;
            var disabled = settings.disabledNebulaMirrors.TryGetValue(MirrorSettingsKey, out var urls)
                ? new HashSet<string>(urls ?? Array.Empty<string>(), StringComparer.Ordinal)
                : mirrors.Where(mirror => settings.mirrorBlacklist?.Contains(mirror.Address.IdnHost,
                        StringComparer.OrdinalIgnoreCase) == true)
                    .Select(mirror => mirror.BaseUrl).ToHashSet(StringComparer.Ordinal);
            foreach (var group in mirrors.GroupBy(mirror => mirror.Type))
            {
                if (group.All(mirror => disabled.Contains(mirror.BaseUrl)))
                    disabled.Remove(group.First().BaseUrl);
            }
            return disabled;
        }

        internal static void SetDisabledMirrors(IEnumerable<string> urls)
        {
            Knossos.globalSettings.disabledNebulaMirrors = new(Knossos.globalSettings.disabledNebulaMirrors)
            {
                [MirrorSettingsKey] = urls.ToArray()
            };
        }

        internal static string[] SelectArchiveUrls(string[] urls)
        {
            var snapshot = catalog;
            return snapshot == null ? urls : snapshot.SelectArchiveUrls(urls, GetDisabledMirrors(snapshot.Mirrors)).ToArray();
        }
        private static string[]? editableIds;
        private static List<NebulaCache?> nebulaModDataCache = new List<NebulaCache?>();

        // Select the environment at startup so credentials and in-flight requests stay with it.
        internal static void ConfigureEnvironment(bool useDevelopmentServer)
        {
            if (Nebula.useDevelopmentServer.HasValue)
            {
                return;
            }

            Nebula.useDevelopmentServer = useDevelopmentServer;
            apiURL = ApiUrls[0];
        }

        /// <summary>
        /// Initial method
        /// Loads settings from nebula.json
        /// Check etag/gets repo.json
        /// parse repo json
        /// load nebula mods/fso builds to UI
        /// If user has saved credentials to Nebula, login and check private mods
        /// Displays mods updates to taskview (if any)
        /// </summary>
        public static async Task Trinity()
        {
            if (Knossos.inSingleTCMode && !CustomLauncher.UseNebulaServices)
            {
                repoLoaded = true;
                return;
            }

            await catalogRefreshLock.WaitAsync().ConfigureAwait(false);
            using var operation = new CancellationTokenSource();
            cancellationToken = operation;
            var token = operation.Token;
            repoLoaded = false;
            try
            {
                try
                {
                    nebulaModDataCache.Clear();
                    if (File.Exists(SettingsPath))
                        settings = JsonSerializer.Deserialize<NebulaSettings>(
                            await File.ReadAllTextAsync(SettingsPath, token).ConfigureAwait(false));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    Log.Add(Log.LogSeverity.Error, "Nebula.Trinity", ex);
                }
                settings.NewerModsVersions ??= new();
                var displayUpdates = settings.NewerModsVersions.Any() && !CustomLauncher.IsCustomMode;
                catalog = await TryReadCatalogAsync(RepoPath, token).ConfigureAwait(false);
                await ResolveApiMirror().ConfigureAwait(false);
                var description = CustomLauncher.IsCustomMode ? CustomLauncher.NebulaTextToolTip
                    : "The Nebula catalog contains available mods, engine builds and DLCs.";
                if (await RefreshPublicCatalogAsync(RepoPath, TemporaryRepoPath, description, operation).ConfigureAwait(false))
                    SaveSettings();
                else displayUpdates = false;

                await RefreshCatalogTagsAsync().ConfigureAwait(false);
                var updates = await InitialRepoLoad(token).ConfigureAwait(false);
                if (updates is { Count: > 0 })
                {
                    SaveSettings();
                    if (displayUpdates)
                        await Dispatcher.UIThread.InvokeAsync(() => TaskViewModel.Instance?.AddDisplayUpdatesTask(updates),
                            DispatcherPriority.Background);
                }
                token.ThrowIfCancellationRequested();
                if (userIsLoggedIn && (!Knossos.inSingleTCMode || CustomLauncher.MenuDisplayNebulaLoginEntry))
                    await LoadPrivateMods(operation).ConfigureAwait(false);
                repoLoaded = true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.Trinity", ex);
                repoLoaded = true;
            }
            finally
            {
                cancellationToken = null;
                try
                {
                    File.Delete(TemporaryRepoPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Add(Log.LogSeverity.Warning, "Nebula.Trinity", ex);
                }
                finally
                {
                    catalogRefreshLock.Release();
                }
            }
        }

        private static async Task<bool> RefreshPublicCatalogAsync(string repoPath, string temporaryPath, string description,
            CancellationTokenSource operation)
        {
            var token = operation.Token;
            var failedDownload = false;
            var unchanged = false;
            foreach (var url in RepoUrls)
            {
                var mirror = await ProbeRepoMirrorAsync(url, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (!mirror.Reachable) continue;
                if (catalog != null && mirror.ETag != null && mirror.ETag == settings.repoV2Etag && url == settings.repoV2Source)
                {
                    unchanged = true;
                    break;
                }
                if (TaskViewModel.Instance is not { } tasks) break;

                var task = CustomLauncher.IsCustomMode ? CustomLauncher.NebulaTextDownloading : "Downloading repo_v2.json";
                string? downloadedETag = null;
                var downloaded = await Dispatcher.UIThread.InvokeAsync(() =>
                    tasks.AddFileDownloadTask(url, temporaryPath, task, true, description, operation, etag => downloadedETag = etag),
                    DispatcherPriority.Background).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var candidate = downloaded == true
                    ? await TryReadCatalogAsync(temporaryPath, token).ConfigureAwait(false) : null;
                if (candidate != null)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        File.Move(temporaryPath, repoPath, overwrite: true);
                        catalog = candidate;
                        settings.repoV2Etag = downloadedETag;
                        settings.repoV2Source = url;
                        return true;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Log.Add(Log.LogSeverity.Error, nameof(RefreshPublicCatalogAsync), ex);
                    }
                }
                failedDownload = true;
            }

            var message = unchanged && !failedDownload
                ? CustomLauncher.IsCustomMode ? CustomLauncher.NebulaTextUpToDate : "Nebula: repo_v2.json is up to date!"
                : catalog != null ? "Nebula: Could not refresh the catalog. Using the last valid copy."
                : "Nebula: repo_v2.json is unavailable.";
            await Dispatcher.UIThread.InvokeAsync(() => TaskViewModel.Instance?.AddMessageTask(message, description),
                DispatcherPriority.Background);
            return false;
        }

        private static async Task<NebulaCatalog?> TryReadCatalogAsync(string path, CancellationToken token)
        {
            if (!File.Exists(path)) return null;
            try
            {
                return await NebulaCatalog.ReadAsync(path, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.TryReadCatalogAsync", ex);
                return null;
            }
        }

        private static async Task RefreshCatalogTagsAsync()
        {
            var publicTags = catalog?.GetModTags() ?? Enumerable.Empty<(string Id, string? Tags)>();
            var privateTags = (privateMods ?? Array.Empty<Mod>()).Where(mod => mod.type is ModType.mod or ModType.tc)
                .Select(mod => (mod.id, mod.tags));
            ModTags.ReplaceCatalogTags(publicTags.Concat(privateTags));
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var model = MainViewModel.Instance;
                model?.tagFilter.RemoveAll(tag => !ModTags.IsPresetFilter(tag));
                model?.InstalledModsView?.ApplyFilters();
                model?.NebulaModsView?.ApplyFilters();
                model?.GlobalSettingsView?.RefreshNebulaMirrors();
                Knossos.NotifyDlcsChanged();
            });
        }

        /// <summary>
        /// Checks reachability and cache validator without reading the response body.
        /// </summary>
        private static async Task<(bool Reachable, string? ETag)> ProbeRepoMirrorAsync(string url, CancellationToken token)
        {
            try
            {
                using var client = KnUtils.GetHttpClient();
                client.Timeout = TimeSpan.FromSeconds(10);
                using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                return (response.IsSuccessStatusCode, response.Headers.ETag?.ToString().Replace("\"", ""));
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                Log.Add(Log.LogSeverity.Warning, nameof(ProbeRepoMirrorAsync), "Repo mirror unreachable: " + url + " -> " + ex.Message);
                return (false, null);
            }
        }

        /// <summary>
        /// Try apiURLs in order and set a apiURL targeting the first reachable server.
        /// Any HTTP response (even 404) is valid as reachable, only conection error is considered as failure.
        /// </summary>
        private static async Task ResolveApiMirror()
        {
            var apiURLs = ApiUrls;
            foreach (var baseUrl in apiURLs)
            {
                try
                {
                    using var client = KnUtils.GetHttpClient();
                    client.Timeout = TimeSpan.FromSeconds(10);
                    using var resp = await client.GetAsync(baseUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                    apiURL = baseUrl;
                    if (baseUrl != apiURLs[0])
                        Log.Add(Log.LogSeverity.Information, "Nebula.ResolveApiMirror()", "Using api backup: " + baseUrl);
                    return;
                }
                catch (Exception ex)
                {
                    Log.Add(Log.LogSeverity.Warning, "Nebula.ResolveApiMirror()", "Api host unreachable: " + baseUrl + " -> " + ex.Message);
                }
            }
            apiURL = apiURLs[0];
        }

        /// <summary>
        /// Gets private mods from nebula and display them on UI
        /// </summary>
        /// <param name="cancellationToken"></param>
        public static async Task LoadPrivateMods(CancellationTokenSource? cancellationToken = null)
        {
            try
            {
                privateMods = (await GetPrivateMods(false, includeDlc: true).ConfigureAwait(false))
                    ?.Where(mod => mod.type == ModType.dlc || !DeveloperDlc.IsLegacyCatalogEntry(mod.id, mod.parent)).ToArray();
                await RefreshCatalogTagsAsync().ConfigureAwait(false);
                if (privateMods != null && privateMods.Any())
                {
                    foreach (var mod in privateMods)
                    {
                        if (cancellationToken != null && cancellationToken!.IsCancellationRequested)
                        {
                            throw new TaskCanceledException();
                        }
                        if (mod.type == ModType.dlc)
                        {
                            var local = Knossos.GetInstalledDlcs(mod.id).FirstOrDefault(dlc => dlc.version == mod.version);
                            if (local != null)
                            {
                                local.inNebula = true;
                                await Dispatcher.UIThread.InvokeAsync(() => DeveloperModsViewModel.Instance?.UpdateVersionManager(mod.id));
                            }
                            continue;
                        }
                        if (mod.type == ModType.engine)
                        {
                            //This is already installed?
                            var isInstalled = Knossos.GetInstalledBuildsList(mod.id)?.FirstOrDefault(b => b.version == mod.version);
                            if (isInstalled == null)
                            {
                                //UpdateBuildUI replaces an existing entry, so this can run again after a later login
                                Dispatcher.UIThread.Invoke(() => FsoBuildsViewModel.Instance?.UpdateBuildUI(new FsoBuild(mod)), DispatcherPriority.Background);
                            }
                            else
                            {
                                if(isInstalled.modData != null)
                                {
                                    isInstalled.modData.inNebula = true;
                                    if (isInstalled.modData.devMode)
                                        DeveloperModsViewModel.Instance?.UpdateVersionManager(isInstalled.modData.id);
                                }
                            }
                        }
                        //Remove Installed and FS2 parent mods if FS2 root pack is not detected, Mark update available to installed ones
                        if (mod.type == ModType.tc || mod.type == ModType.mod && (listFS2Override || mod.parent != "FS2" || mod.parent == "FS2" && Knossos.retailFs2RootFound))
                        {

                            //This is already installed?
                            var isInstalled = Knossos.GetInstalledModList(mod.id);
                            if (isInstalled != null && isInstalled.Any())
                            {
                                var versionInNebula = isInstalled.FirstOrDefault(x => x.version == mod.version);
                                if (versionInNebula != null)
                                    versionInNebula.inNebula = true;
                                var newer = isInstalled.MaxBy(x => new SemanticVersion(x.version));
                                if (newer != null && ( new SemanticVersion(newer.version) < new SemanticVersion(mod.version) || newer.version == mod.version && newer.lastUpdate != mod.lastUpdate))
                                {
                                    Dispatcher.UIThread.Invoke(() => MainViewModel.Instance?.MarkAsUpdateAvailable(mod.id, true, mod.version), DispatcherPriority.Background);
                                }
                                if(isInstalled.First().devMode)
                                    DeveloperModsViewModel.Instance?.UpdateVersionManager(isInstalled.First().id);
                            }
                            else
                            {
                                Dispatcher.UIThread.Invoke(() => MainViewModel.Instance?.AddNebulaMod(mod), DispatcherPriority.Background);
                            }
                        }
                    }
                }
            } catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.LoadPrivateMods()", ex);
            }
        }

        /// <summary>
        /// Checks if a MOD version is
        /// newer than the saved version on NewWerModVersions
        /// for that ID.
        /// </summary>
        /// <param name="mod"></param>
        /// <returns>true/false</returns>
        private static bool IsModUpdate(Mod mod)
        {
            try
            {
                string id = mod.id;
                if (mod.type == ModType.engine)
                {
                    if (mod.stability == "rc")
                    {
                        id += "_RC";
                    }
                    else if (mod.stability == "nightly")
                    {
                        id += "_nightly";
                    }
                }
                var exist = settings.NewerModsVersions.FirstOrDefault(m => m.Id == id);
                if (exist != null)
                {
                    if (SemanticVersion.Compare(exist.Version, mod.version) < 0)
                    {
                        exist.Version = mod.version;
                        return true;
                    }
                }
                else
                {
                    settings.NewerModsVersions.Add(new NewerModVersionsData { Id = id, Version = mod.version });
                    mod.isNewMod = true;
                    return true;
                }
            } catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.IsModUpdate()", ex);
            }
            return false;
        }

        /// <summary>
        /// Loads the public V2 snapshot into the normal mod and engine views.
        /// </summary>
        private static async Task<List<Mod>?> InitialRepoLoad(CancellationToken token)
        {
            try
            {
                var allModsInRepo = catalog?.GetReleases();
                if (allModsInRepo == null)
                    return null;

                //Only keep the newerest version of each mod
                //Determine if it should be added to the update list to display repo changes in UI
                var modsByID = allModsInRepo.GroupBy(m => m.id);
                var newerestModVersionPerID = new List<Mod>();
                var modUpdates = new List<Mod>();
                foreach(var idGroup in modsByID)
                {
                    Mod? newerestOfID = idGroup.First();
                    if(idGroup.Count() > 1)
                    {
                        newerestOfID = idGroup.MaxBy(x => new SemanticVersion(x.version));
                    }
                    if (newerestOfID != null)
                    {
                        newerestModVersionPerID.Add(newerestOfID);
                        if (IsModUpdate(newerestOfID))
                        {
                            if (newerestOfID.type != ModType.engine || IsCatalogBuildCompatible(newerestOfID))
                                modUpdates.Add(newerestOfID);
                        }
                    }
                };

                token.ThrowIfCancellationRequested();
                var publicDlcs = GetCatalogDlcReleases();
                var publishedDlcs = publicDlcs.Select(dlc => (dlc.id, dlc.version)).ToHashSet();
                foreach (var installedDlc in Knossos.GetInstalledDlcs())
                    installedDlc.inNebula = publishedDlcs.Contains((installedDlc.id, installedDlc.version));

                //Mods, TCs
                var modsTcs = newerestModVersionPerID.Where( m => m.type == ModType.mod || m.type == ModType.tc ).ToList();
                //Remove Installed and FS2 parent mods if FS2 root pack is not detected, Mark update available to installed ones, set installed ones as inNebula
                foreach (var m in modsTcs.ToList())
                {
                    if (listFS2Override || ( m.parent != "FS2" || m.parent == "FS2" && Knossos.retailFs2RootFound ))
                    {
                        //This is already installed?
                        var isInstalled = Knossos.GetInstalledModList(m.id);
                        if (isInstalled != null && isInstalled.Any())
                        {
                            //Set installed mods that are uploaded to Nebula as "inNebula=true"
                            isInstalled.ForEach(mod =>
                            {
                                if (mod != null && allModsInRepo.FirstOrDefault(repo => repo.id == mod.id && repo.version == mod.version) != null)
                                {
                                    mod.inNebula = true;
                                }
                            });
                            var newer = isInstalled.MaxBy(x => new SemanticVersion(x.version));
                            if (newer != null && ( new SemanticVersion(newer.version) < new SemanticVersion(m.version) || newer.version == m.version && newer.lastUpdate != m.lastUpdate ))
                            {
                                await Dispatcher.UIThread.InvokeAsync(() => MainViewModel.Instance?.MarkAsUpdateAvailable(m.id, true, m.version), DispatcherPriority.Background);
                            }
                            modsTcs.Remove(m);
                        }
                    }
                    else
                    {
                        modsTcs.Remove(m);
                    }
                };

                await Dispatcher.UIThread.InvokeAsync(() => MainViewModel.Instance?.BulkLoadNebulaMods(modsTcs, true), DispatcherPriority.Background);

                //Engine Builds
                var builds = allModsInRepo.Where(m => m.type == ModType.engine).ToList();

                var newestNightly = string.Empty;
                var newestNightlyVersion = string.Empty;
                var newestStableVersion = string.Empty;
                

                foreach (var build in builds.ToList())
                {
                    if (!IsCatalogBuildCompatible(build))
                    {
                        builds.Remove(build);
                        var installedBuild = Knossos.GetInstalledBuild(build.id, build.version);
                        if (installedBuild?.modData is { } data) data.inNebula = true;
                        continue;
                    }

                    // Check if this is the most recent build, so we can store it in the main window model.
                    if (build.id == "FSO" && build.stability == "stable" && (string.IsNullOrEmpty(newestStableVersion) || SemanticVersion.Compare(build.version, newestStableVersion) > 0)){
                        newestStableVersion = build.version;

                    } else if (build.id == "FSO" && build.stability == "nightly" &&
                        (string.IsNullOrEmpty(newestNightlyVersion)
                            || string.CompareOrdinal(build.lastUpdate, newestNightly) > 0
                            || string.Equals(build.lastUpdate ?? string.Empty, newestNightly, StringComparison.Ordinal)
                            && SemanticVersion.Compare(build.version, newestNightlyVersion) > 0)){
                        newestNightly = build.lastUpdate ?? string.Empty;
                        newestNightlyVersion = build.version;
                    }

                    //This is already installed? Remove it!
                    //Also mark it as in inNebula
                    var isInstalled = Knossos.GetInstalledBuildsList(build.id)?.FirstOrDefault(b => b.version == build.version);
                    if (isInstalled != null)
                    {
                        builds.Remove(build);
                        if (isInstalled.modData != null)
                            isInstalled.modData.inNebula = true;
                    }
                }

                // If the latest of either of these is not installed, signal the main window
                var installed = Knossos.GetInstalledBuild("FSO", newestStableVersion);
                MainViewModel.Instance?.AddMostRecent((installed == null) ? newestStableVersion! : "", false);
                installed = Knossos.GetInstalledBuild("FSO", newestNightlyVersion);
                MainViewModel.Instance?.AddMostRecent((installed == null) ? newestNightlyVersion! : "", true);
                MainViewModel.Instance?.UpdateBuildInstallButtons();

                await Dispatcher.UIThread.InvokeAsync(() => FsoBuildsViewModel.Instance?.BulkLoadNebulaBuilds(builds), DispatcherPriority.Background);

                Log.Add(Log.LogSeverity.Information, "Nebula.InitialRepoLoad", $"Loaded {allModsInRepo.Count} mod and engine releases and {publicDlcs.Count} DLC releases.");
                return modUpdates;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.InitialRepoLoad", ex);
                return null;
            }
        }

        private static readonly HashSet<string> engineEnvironmentTerms = new(StringComparer.OrdinalIgnoreCase)
        {
            "windows", "linux", "macos", "macosx", "android", "x86", "x86_64", "arm64", "arm32",
            "riscv64", "riscv32", "sse", "sse2", "avx", "avx2"
        };

        internal static bool IsCatalogBuildCompatible(Mod build) =>
            build.CatalogCompatibility is not { Length: > 0 } environments || environments.Any(MatchesCatalogEnvironment);

        private static bool MatchesCatalogEnvironment(string? environment)
        {
            if (string.IsNullOrWhiteSpace(environment)) return true;
            var terms = environment.Split("&&").Select(term => term.Trim().Trim('(', ')').Trim()).ToArray();
            if (terms.Any(term => !engineEnvironmentTerms.Contains(term))) return true;
            return FsoBuild.IsEnviromentStringValidInstall(string.Join(" && ", terms.Select(term =>
                term.Equals("macos", StringComparison.OrdinalIgnoreCase) ? "macosx" : term)));
        }

        internal static List<Mod> GetCatalogDlcReleases(Mod? target = null)
        {
            var releases = catalog?.GetDlcs() ?? new();
            return target == null ? releases : releases.Where(dlc => DeveloperDlc.MatchesCatalogTarget(dlc, target)).ToList();
        }

        /// <summary>
        /// Cancel repo download
        /// </summary>
        public static void CancelOperations()
        {
            if (cancellationToken != null)
            {
                cancellationToken.Cancel();
            }
        }

        /// <summary>
        /// Checks if a mod ID is used in Nebula
        /// Uses NewerModVersions array, or, if user is logged in, the nebula api if not found on NewerModVersions.
        /// </summary>
        /// <param name="id"></param>
        /// <returns></returns>
        public static async Task<bool> IsModIdInNebula(string id)
        {
            //Use the mod list used for newer versions
            var exist = settings.NewerModsVersions.FirstOrDefault(x => x.Id.ToLower() == id.ToLower());
            if (exist != null || GetCatalogDlcReleases().Any(dlc => dlc.id.Equals(id, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
            //If we are logged in check using the api
            if (userIsLoggedIn)
            {
                return !await CheckIDAvailable(id);
            }
            return false;
        }

        /// <summary>
        /// Returns all mods versions of an id
        /// Includes private and public versions
        /// </summary>
        /// <param name="id"></param>
        /// <returns>List Mod or empty list</returns>
        public static Task<List<Mod>> GetAllModsWithID(string? id)
        {
            var releases = catalog?.GetReleases(id) ?? new();
            if (privateMods != null)
                releases.InsertRange(0, privateMods.Where(mod => mod.type != ModType.dlc && (id == null || mod.id == id)));
            return Task.FromResult(releases);
        }

        /// <summary>
        /// Waits for read access to the settings file.
        /// Returns when the file can be used or the task is cancelled
        /// </summary>
        /// <param name="filename"></param>
        private static async Task WaitForFileAccess(string filename)
        {
            try
            {
                if (!File.Exists(filename))
                {
                    return;
                }
                using (FileStream inputStream = File.Open(filename, FileMode.Open, FileAccess.Read))
                {
                    inputStream.Close();
                    return;
                }
            }
            catch (IOException)
            {
                _ = Log.WriteToConsole($"{Path.GetFileName(filename)} is in use. Waiting for file access...");
                await Task.Delay(500);
                if (cancellationToken != null && cancellationToken!.IsCancellationRequested)
                {
                    return;
                }
                await WaitForFileAccess(filename);
            }
        }

        /// <summary>
        /// Save nebula.json file
        /// </summary>
        public static async void SaveSettings()
        {
            try
            {
                await WaitForFileAccess(SettingsPath);
                var encoderSettings = new TextEncoderSettings();
                encoderSettings.AllowRange(UnicodeRanges.All);

                var options = new JsonSerializerOptions
                {
                    Encoder = JavaScriptEncoder.Create(encoderSettings),
                    WriteIndented = true
                };

                var json = JsonSerializer.Serialize(settings, options);
                File.WriteAllText(SettingsPath, json, Encoding.UTF8);
                Log.Add(Log.LogSeverity.Information, "Nebula.SaveSettings()", "Nebula settings have been saved.");
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.SaveSettings()", ex);
            }
        }

        /* Nebula API handling starts here */
        #region NebulaApi
        private struct ApiReply
        {
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
            public bool result { get; set; }

            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
            public string id { get; set; }

            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
            public string token { get; set; }

            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
            public string reason { get; set; }

            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
            public JsonElement[] mods { get; set; }

            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
            public ModMember[] members { get; set; }

            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
            public int[] finished_parts { get; set; }

            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
            public bool done { get; set; }

            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
            public bool gatewayTimeout { get; set; }

            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
            public Mod mod { get; set; }
        }

        private enum ApiMethod
        {
            POST,
            PUT,
            GET
        }

        /// <summary>
        /// Nebula Api call
        /// Resource url example: "mod/release"
        /// </summary>
        /// <param name="resourceUrl"></param>
        /// <param name="data"></param>
        /// <param name="needsLogIn"></param>
        /// <param name="timeoutSeconds"></param>
        /// <param name="method"></param>
        /// <param name="attempt"></param>
        /// <returns>
        /// apireply or null if the call failed completely
        /// It is difficult to point out exactly what the reply is because it changed from call to call
        /// Most api calls return a ApiReply.result true or false if successfull or not but this is not to case for every call
        /// If the nebula token is expired, the api call will attempt up to 3 times to renew it.
        /// </returns>
        private static async Task<ApiReply?> ApiCall(string resourceUrl, HttpContent? data, bool needsLogIn = false, int timeoutSeconds = 45, ApiMethod method = ApiMethod.POST, int attempt = 0)
        {
            //Custom mode with no nebula services
            if (Knossos.inSingleTCMode && !CustomLauncher.UseNebulaServices)
            {
                Log.Add(Log.LogSeverity.Warning, "Nebula.Trinity()", "Nebula services has been disabled.");
                return null;
            }
            using var request = new HttpRequestMessage();
            try
            {
                var client = KnUtils.GetHttpClient();
                if (needsLogIn)
                {
                    if (apiUserToken == null)
                    {
                        await Login();
                        if (apiUserToken == null)
                        {
                            Log.Add(Log.LogSeverity.Warning, "Nebula.ApiCall(" + resourceUrl + ")", "An api call that needed a login token was requested, but we were unable to log into the nebula service.");
                            return null;
                        }
                    }
                    request.Headers.Add("X-KN-TOKEN", apiUserToken);
                }
                client.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
                request.RequestUri = new Uri(apiURL + resourceUrl);
                request.Content = data;
                switch (method)
                {
                    case ApiMethod.POST:
                        {
                            if (data == null)
                            {
                                throw new ArgumentNullException(nameof(data));
                            }
                            request.Method = HttpMethod.Post;
                            var response = await client.SendAsync(request);
                            if (response.IsSuccessStatusCode)
                            {
                                data.Dispose();
                                var jsonReply = await response.Content.ReadAsStringAsync();
                                if (jsonReply == "OK") // multiupload/part hack
                                {
                                    var reply = new ApiReply();
                                    reply.result = true;
                                    return reply;
                                }
                                if (jsonReply != null)
                                {
                                    var reply = JsonSerializer.Deserialize<ApiReply>(jsonReply);
                                    if (!reply.result && resourceUrl != "mod/check_id")
                                        Log.Add(Log.LogSeverity.Error, "Nebula.ApiCall(" + resourceUrl + ")", "An error has ocurred during nebula api POST call. Status: " + response.StatusCode + "(" + (int)response.StatusCode + "). Reply: \n" + jsonReply + "\n");

                                    return reply;
                                }
                            }
                            else
                            {
                                /* Nebula responds with a HTTP status code 401 for expired tokens, so lets try this again */
                                if(needsLogIn && apiUserToken != null && response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                                {
                                    if (attempt <= 3)
                                    {
                                        attempt++;
                                        await Task.Delay(2000);
                                        Log.Add(Log.LogSeverity.Information, "Nebula.ApiCall()", $"Nebula: User login token is expired. Trying to renew #{attempt}");
                                        apiUserToken = null;
                                        return await ApiCall(resourceUrl, data, needsLogIn, timeoutSeconds, method, attempt);
                                    }
                                }
                                data.Dispose();
                                if (response.StatusCode == System.Net.HttpStatusCode.GatewayTimeout)
                                {
                                    if (resourceUrl == "multiupload/finish")
                                    {
                                        /* Finish() has retry + CheckUploadDone() verification for null replies — let it handle this */
                                        Log.Add(Log.LogSeverity.Warning, "Nebula.ApiCall(" + resourceUrl + ")", "A GatewayTimeout was received. Returning null so Finish() can verify server state.");
                                        return null;
                                    }
                                    if (resourceUrl == "mod/release" || resourceUrl == "mod/release/update" || resourceUrl == "mod/release/delete")
                                    {
                                        Log.Add(Log.LogSeverity.Warning, "Nebula.ApiCall(" + resourceUrl + ")", "A GatewayTimeout was received. Operation status is unknown — the server may have processed the request after the proxy timed out.");
                                        var reply = new ApiReply();
                                        reply.gatewayTimeout = true;
                                        return reply;
                                    }
                                }
                            }
                            Log.Add(Log.LogSeverity.Error, "Nebula.ApiCall(" + resourceUrl + ")", "An error has ocurred during nebula api POST call: " + response.StatusCode + "(" + (int)response.StatusCode + ")");
                        }
                        break;
                    case ApiMethod.PUT:
                        {
                            throw new NotImplementedException();
                        }
                    case ApiMethod.GET:
                        {
                            request.Method = HttpMethod.Get;
                            var response = await client.SendAsync(request);
                            if (response.IsSuccessStatusCode)
                            {
                                var json = await response.Content.ReadAsStringAsync();
                                if (json != null)
                                {
                                    var reply = JsonSerializer.Deserialize<ApiReply>(json);
                                    if (!reply.result)
                                    {
                                        if(reply.reason == "not_found")
                                            Log.Add(Log.LogSeverity.Warning, "Nebula.ApiCall(" + resourceUrl + ")", "GetMod returned: not_found");
                                        else
                                            Log.Add(Log.LogSeverity.Error, "Nebula.ApiCall(" + resourceUrl + ")", "An error has ocurred during nebula api GET call: " + response.StatusCode + "(" + (int)response.StatusCode + ")\n" + json);
                                    }

                                    return reply;
                                }
                            }
                            else
                            {
                                /* Nebula responds with a HTTP status code 401 for expired tokens, so lets try this again */
                                if (needsLogIn && apiUserToken != null && response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                                {
                                    Log.Add(Log.LogSeverity.Information, "Nebula.ApiCall()", "Nebula: User login token is expired.");
                                    apiUserToken = null;
                                    return await ApiCall(resourceUrl, data, needsLogIn, timeoutSeconds, method);
                                }
                            }
                            Log.Add(Log.LogSeverity.Error, "Nebula.ApiCall(" + resourceUrl + ")", "An error has ocurred during nebula api GET call: " + response.StatusCode + "(" + (int)response.StatusCode + ").");
                        }
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.ApiCall(" + resourceUrl + ")", ex);
            }
            return null;
        }

        /// <summary>
        /// Gets Mod data from Nebula for a specific mod id and version
        /// if not found it returns reason "not_found" 
        /// </summary>
        /// <param name="modid"></param>
        /// <param name="version"></param>
        /// <returns>Mod class or null</returns>
        public static async Task<Mod?> GetModData(string modid, string version)
        {
            try
            {
                if (privateMods != null && privateMods.Any())
                {
                    foreach (Mod mod in privateMods)
                    {
                        if (mod != null && mod.id == modid && mod.version == version)
                        {
                            return mod;
                        }
                    }
                }

                //Check if Mod and version we are looking for is stored in cache
                var inCache = nebulaModDataCache.FirstOrDefault(cache => cache.HasValue && cache.Value.modID == modid && cache.Value.modVersion == version);
                if (inCache != null)
                {
                    //Get mod data result from cache
                    try
                    {
                        Log.Add(Log.LogSeverity.Information, "Nebula.GetModJson", "Data for mod ID: " + modid + " Version: " + version + " was found in cache, skipping api call.");
                        return JsonSerializer.Deserialize<Mod>(inCache.Value.modString);
                    }
                    catch (Exception ex)
                    {
                        Log.Add(Log.LogSeverity.Error, "Nebula.GetModJson", "Error while getting api data from cache, doing the api call instead. " + ex.Message);
                    }
                }

                var reply = await ApiCall("mod/json/"+modid+"/"+version, null, false, 60, ApiMethod.GET);

                if (reply.HasValue)
                {
                    if (reply.Value.result)
                    {
                        try
                        {
                            //Saving result in temp cache
                            var cache = new NebulaCache();
                            cache.modID = reply.Value.mod.id;
                            cache.modVersion = reply.Value.mod.version;
                            //Note: we need to serialize and save as string to avoid object modification deeper in the code
                            cache.modString = JsonSerializer.Serialize(reply.Value.mod);
                            nebulaModDataCache.Add(cache);
                        }
                        catch(Exception ex)
                        {
                            Log.Add(Log.LogSeverity.Error, "Nebula.GetModJson", "Error while saving returned api data to cache." + ex.Message);
                        }
                        return reply.Value.mod;
                    }
                    else
                    {
                        if(reply.Value.reason == "not_found")
                            Log.Add(Log.LogSeverity.Warning, "Nebula.GetModJson", "Mod ID + Version not found on Nebula. ID: " + modid + " Version: " + version + " Reason: " + reply.Value.reason);
                        else
                            Log.Add(Log.LogSeverity.Error, "Nebula.GetModJson", "Unable to get mod json data. ID: " + modid + " Version: " + version + " Reason: " + reply.Value.reason);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.GetModJson", ex);
            }
            return null;
        }

        /// <summary>
        /// Upload fso log string to nebula
        /// And opens the browser on the returned URL
        /// </summary>
        /// <param name="logString"></param>
        /// <returns>true if successfull, false otherwise</returns>
        public static async Task<bool> UploadLog(string logString)
        {
            try
            {
                var data = new MultipartFormDataContent()
                {
                    { new StringContent(logString), "log" }
                };
                var reply = await ApiCall("log/upload", data);
                if (reply.HasValue)
                {
                    if (reply.Value.result)
                    {
                        Log.Add(Log.LogSeverity.Information, "Nebula.UploadLog", "Uploaded log file to Nebula: " + WebsiteUrl + "log/" + reply.Value.id);
                        KnUtils.OpenBrowserURL(WebsiteUrl + "log/" + reply.Value.id);
                        return true;
                    }
                    else
                    {
                        Log.Add(Log.LogSeverity.Error, "Nebula.UploadLog", "Error uploading log to Nebula, reason: " + reply.Value.reason);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.UploadLog", ex);
            }
            return false;
        }

        /// <summary>
        /// Reports a mod to nebula
        /// </summary>
        /// <param name="mod"></param>
        /// <param name="reason"></param>
        /// <returns>true if successfull, false otherwise</returns>
        public static async Task<bool> ReportMod(Mod mod, string reason)
        {
            try
            {
                var data = new MultipartFormDataContent()
                {
                    { new StringContent(mod.id), "mid" },
                    { new StringContent(mod.version), "version" },
                    { new StringContent(reason), "message" }
                };
                var reply = await ApiCall("mod/release/report", data, true);
                if (reply.HasValue)
                {
                    if (reply.Value.result)
                    {
                        Log.Add(Log.LogSeverity.Information, "Nebula.ReportMod", "Reported Mod: " + mod + " to fsnebula successfully.");
                        return true;
                    }
                    else
                    {
                        Log.Add(Log.LogSeverity.Error, "Nebula.ReportMod", "Error reporting mod to nebula, reason: " + reply.Value.reason);
                    }

                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.ReportMod", ex);
            }
            return false;
        }

        /// <summary>
        /// Log in to Nebula
        /// User password is decoded from base64
        /// </summary>
        /// <param name="user"></param>
        /// <param name="password"></param>
        /// <returns>true if successfull, false otherwise</returns>
        public static async Task<bool> Login(string? user = null, string? password = null)
        {
            try
            {
                if (apiUserToken != null)
                {
                    //Already logged in
                    return true;
                }
                if (user == null)
                    user = settings.user;
                if (password == null && settings.pass != null)
                    password = KnUtils.StringDecryption(settings.pass);

                if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(password))
                {
                    Log.Add(Log.LogSeverity.Warning, "Nebula.Login", "User or Password was null or empty.");
                    return false;
                }

                var data = new MultipartFormDataContent()
                {
                    { new StringContent(user), "user" },
                    { new StringContent(password), "password" }
                };
                var reply = await ApiCall("login", data);
                if (!reply.HasValue || string.IsNullOrEmpty(reply.Value.token))
                {
                    Log.Add(Log.LogSeverity.Warning, "Nebula.Login", "Nebula login failed.");
                    settings.logged = false;
                    apiUserToken = null;
                    SaveSettings();
                    return false;
                }
                else
                {
                    var encryptedPassword = KnUtils.StringEncryption(password);
                    if (settings.user != user || settings.pass != encryptedPassword || !settings.logged)
                    {
                        settings.user = user;
                        settings.pass = encryptedPassword;
                        settings.logged = true;
                        SaveSettings();
                    }
                    apiUserToken = reply.Value.token;
                    Log.Add(Log.LogSeverity.Information, "Nebula.Login", "Login successful, we got a token!");
                    return true;
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.Login", ex);
            }
            return false;
        }

        /// <summary>
        /// Register a new username in nebula
        /// </summary>
        /// <param name="user"></param>
        /// <param name="password"></param>
        /// <param name="email"></param>
        /// <returns>"ok" if successfull or reason for failure string</returns>
        public static async Task<string> Register(string user, string password, string email)
        {
            try
            {
                var data = new MultipartFormDataContent()
                {
                    { new StringContent(user), "name" },
                    { new StringContent(password), "password" },
                    { new StringContent(email), "email" }
                };
                var reply = await ApiCall("register", data);
                if (reply.HasValue)
                {
                    if (reply.Value.result)
                    {
                        Log.Add(Log.LogSeverity.Information, "Nebula.Register", "Registered new user to nebula.");
                        return "ok";
                    }
                    else
                    {
                        Log.Add(Log.LogSeverity.Information, "Nebula.Register", "Error registering new user to nebula. Reason: " + reply.Value.reason);
                        return reply.Value.reason;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.Register", ex);
            }
            return "unknown error";
        }

        /// <summary>
        /// Reset user password
        /// </summary>
        /// <param name="user"></param>
        /// <returns>"ok" if successfull or reason for failure string</returns>
        public static async Task<string> Reset(string user)
        {
            try
            {
                var data = new MultipartFormDataContent()
                {
                    { new StringContent(user), "user" }
                };
                var reply = await ApiCall("reset_password", data);
                if (reply.HasValue)
                {
                    if (reply.Value.result)
                    {
                        Log.Add(Log.LogSeverity.Information, "Nebula.Reset", "Requested password reset to nebula for username: " + user);
                        return "ok";
                    }
                    else
                    {
                        Log.Add(Log.LogSeverity.Information, "Nebula.Reset", "Error requesting password reset. Reason: " + reply.Value.reason);
                        return reply.Value.reason;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.Reset", ex);
            }
            return "unknown error";
        }

        /// <summary>
        /// Clears saved user data
        /// </summary>
        public static void LogOff()
        {
            settings.logged = false;
            apiUserToken = null;
            settings.user = null;
            settings.pass = null;
            editableIds = null;
            privateMods = null;
            _ = RefreshCatalogTagsAsync();
            SaveSettings();
        }

        /// <summary>
        /// Checks if the MODID is available in Nebula
        /// (Needs to be logged in)
        /// </summary>
        /// <param name="id"></param>
        /// <param name="title"></param>
        /// <returns>
        /// true if MODID is available, false if it is already in use
        /// </returns>
        public static async Task<bool> CheckIDAvailable(string id, string title = "None")
        {
            try
            {
                var data = new MultipartFormDataContent()
                {
                    { new StringContent(id), "id" },
                    { new StringContent(title), "title" }
                };
                //TODO: A potencially huge problem, for Nebula, modid is case sensitive!
                var reply = await ApiCall("mod/check_id", data, true);
                if (reply.HasValue)
                {
                    Log.Add(Log.LogSeverity.Information, "Nebula.CheckID", "Check Mod ID:" + id + " is available in Nebula: " + reply.Value.result);
                    return reply.Value.result;
                }
                else
                {
                    Log.Add(Log.LogSeverity.Error, "Nebula.CheckID", "Unable to check mod in in Nebula.");
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.CheckID", ex);
            }
            return false;
        }

        /// <summary>
        /// Checks if the user has write permissions to a modid
        /// </summary>
        /// <param name="id"></param>
        /// <returns>true if user has write access, false if not or not logged in</returns>
        public static async Task<bool> IsModEditable(string id)
        {
            try
            {
                var data = new MultipartFormDataContent()
                {
                    { new StringContent(id), "mid" }
                };

                var reply = await ApiCall("mod/is_editable", data, true);
                if (reply.HasValue)
                {
                    Log.Add(Log.LogSeverity.Information, "Nebula.IsModEditable", "Is mod id:" + id + " editable? " + reply.Value.result);
                    return reply.Value.result;
                }
                else
                {
                    Log.Add(Log.LogSeverity.Error, "Nebula.IsModEditable", "Unable to check if mod is editable.");
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.IsModEditable", ex);
            }
            return false;
        }

        /// <summary>
        /// Get an array of mods that the user has write access to.
        /// Only loaded once per session
        /// </summary>
        /// <returns>An array of Mods or null</returns>
        public static async Task<string[]?> GetEditableModIDs()
        {
            try
            {
                if(editableIds != null)
                    return editableIds;

                var reply = await ApiCall("mod/editable", null, true, 45, ApiMethod.GET);
                if (reply.HasValue)
                { 
                    if (reply.Value.mods != null && reply.Value.mods.Any())
                    {
                        var ids = reply.Value.mods.Select(x => x.Deserialize<string>()!).ToArray()!;
                        Log.Add(Log.LogSeverity.Information, "Nebula.GetEditableMods", "Editable mod ids in Nebula: " + string.Join(",", ids));
                        editableIds = ids;
                        return ids;
                    }
                    else
                    {
                        Log.Add(Log.LogSeverity.Information, "Nebula.GetEditableMods", "Returned an empty array.");
                    }
                }
                else
                {
                    Log.Add(Log.LogSeverity.Error, "Nebula.GetEditableMods", "Unable to check editable mod list.");
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.GetEditableMods", ex);
            }
            return null;
        }

        /// <summary>
        /// Get an array of private mods that the user has access to.
        /// </summary>
        /// <returns>An array of mods</returns>
        public static Task<Mod[]?> GetPrivateMods(bool tryUseCache = false) => GetPrivateMods(tryUseCache, false);

        private static async Task<Mod[]?> GetPrivateMods(bool tryUseCache, bool includeDlc)
        {
            try
            {
                if (tryUseCache && privateMods != null)
                    return includeDlc ? privateMods : privateMods.Where(mod => mod.type != ModType.dlc).ToArray();

                var reply = await ApiCall(includeDlc ? "mod/list_private?include_dlc=1" : "mod/list_private", null, true, 45, ApiMethod.GET);
                if (reply.Value.mods != null && reply.Value.mods.Any())
                {
                    var mods = reply.Value.mods.Select(x => x.Deserialize<Mod>()!).ToArray()!;
                    foreach (var mod in mods)
                    {
                        Log.Add(Log.LogSeverity.Information, "Nebula.GetPrivateMods", mod.ToString());
                    }
                    return mods;
                }
                else
                {
                    Log.Add(Log.LogSeverity.Information, "Nebula.GetPrivateMods", "Returned an empty array.");
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.GetPrivateMods", ex);
            }
            return null;
        }

        /// <summary>
        /// Gets all members in a mod
        /// Needs to be logged in
        /// </summary>
        /// <param name="modid"></param>
        /// <returns>An ModMember[] array or null if failed.</returns>
        public static async Task<ModMember[]?> GetTeamMembers(string modid)
        {
            try
            {
                var data = new MultipartFormDataContent()
                {
                    { new StringContent(modid), "mid" }
                };

                if (!userIsLoggedIn){
                    
                    return null;
                }

                var reply = await ApiCall("mod/team/fetch", data, true);
                if (reply.HasValue)
                {
                    if (reply.Value.result)
                    {
                        if (reply.Value.members != null)
                        {
                            var members = string.Empty;
                            foreach (var item in reply.Value.members)
                            {
                                members += item.user + "(" + item.role.ToString() + ") ";
                            }
                            Log.Add(Log.LogSeverity.Information, "Nebula.GetTeamMembers", "Mod ID: " + modid + " members: " + members);
                        }
                    }
                    else
                    {
                        Log.Add(Log.LogSeverity.Error, "Nebula.GetTeamMembers", "Error while getting mod members: " + reply.Value.reason);
                    }
                    return reply.Value.members;
                }
                else
                {
                    Log.Add(Log.LogSeverity.Error, "Nebula.GetTeamMembers", "Unable to check if this mod has team members.");
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.GetTeamMembers", ex);
            }
            return null;
        }

        /// <summary>
        /// Updates mod team members, the entire list must be passed here, owner included.
        /// </summary>
        /// <param name="modid"></param>
        /// <param name="members"></param>
        /// <returns>"ok" if successfull, a reason if we were unable to update members or null if the call failed</returns>
        public static async Task<string?> UpdateTeamMembers(string modid, ModMember[] members)
        {
            try
            {
                var newMembers = JsonSerializer.Serialize(members);

                var callString = "{\"mid\":\"" + modid + "\",\"members\": " + newMembers + "}";
                var reply = await ApiCall("mod/team/update", new StringContent(callString, Encoding.UTF8, "application/json"), true);
                if (reply.HasValue)
                {
                    if (reply.Value.result)
                    {
                        Log.Add(Log.LogSeverity.Information, "Nebula.UpdateTeamMembers", "Updated mod members for mod: " + modid + " New Members: " + newMembers);
                        return "ok";
                    }
                    else
                    {
                        Log.Add(Log.LogSeverity.Error, "Nebula.UpdateTeamMembers", "Error while updating mod members: " + reply.Value.reason + " Passed members: " + newMembers);
                        return reply.Value.reason;
                    }
                }
                else
                {
                    Log.Add(Log.LogSeverity.Error, "Nebula.UpdateTeamMembers", "Unable to update mod team members.");
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.UpdateTeamMembers", ex);
            }
            return null;
        }

        /// <summary>
        /// Deletes a given Mod Version release from Nebula
        /// Needs to be logged in and have write permissions
        /// </summary>
        /// <param name="mod"></param>
        /// <returns>returns "ok" if successfull, a reason if we were unable to delete the mod version or null if the call failed</returns>
        public static async Task<string?> DeleteModVersion(Mod mod)
        {
            try
            {
                var data = new MultipartFormDataContent()
                {
                    { new StringContent(mod.id), "mid" },
                    { new StringContent(mod.version), "version" }
                };

                var reply = await ApiCall("mod/release/delete", data, true, 300);
                if (reply.HasValue)
                {
                    if (reply.Value.result)
                    {
                        Log.Add(Log.LogSeverity.Information, "Nebula.DeleteModVersion", "Deleted mod/version : " + mod + " from Nebula.");
                        return "ok";
                    }
                    else if (reply.Value.gatewayTimeout)
                    {
                        Log.Add(Log.LogSeverity.Warning, "Nebula.DeleteModVersion", "Server timed out. The deletion may or may not have succeeded. Please verify on the Nebula website.");
                        return "Server timed out — please verify the deletion on the Nebula website.";
                    }
                    else
                    {
                        Log.Add(Log.LogSeverity.Error, "Nebula.DeleteModVersion", "Error while deleting mod/version: " + mod + " Reason: " + reply.Value.reason);
                        return reply.Value.reason;
                    }
                }
                else
                {
                    Log.Add(Log.LogSeverity.Error, "Nebula.DeleteModVersion", "Unable to delete mod version. ");
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.DeleteModVersion", ex);
            }
            return null;
        }

        /// <summary>
        /// Checks if a file is already uploaded to Nebula
        /// Checksum or contentChecksum must be provided
        /// TODO: Find out the difference
        /// </summary>
        /// <param name="checksum"></param>
        /// <param name="contentChecksum"></param>
        /// <returns>true if it exist, false otherwise</returns>
        public static async Task<bool> IsFileUploaded(string? checksum = null, string? contentChecksum = null)
        {
            try
            {
                if (checksum == null && contentChecksum == null)
                    throw new ArgumentNullException(nameof(checksum) + " " + nameof(contentChecksum));

                var data = new MultipartFormDataContent();
                if (checksum != null)
                {
                    data.Add(new StringContent(checksum), "checksum");
                }
                else
                {
                    data.Add(new StringContent(contentChecksum!), "content_checksum");
                }

                var reply = await ApiCall("upload/check", data, true);
                if (reply.HasValue)
                {
                    Log.Add(Log.LogSeverity.Information, "Nebula.IsFileUploaded", "Is file: " + checksum + contentChecksum + " uploaded? " + reply.Value.result);
                    return reply.Value.result;
                }
                else
                {
                    Log.Add(Log.LogSeverity.Error, "Nebula.IsFileUploaded", "Unable to check if a file is uploaded");
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.IsFileUploaded", ex);
            }
            return false;
        }

        /// <summary>
        /// Uploads an image file to Nebula
        /// It also checks if the image is already uploaded
        /// 10MB max limit
        /// </summary>
        /// <param name="path"></param>
        /// <returns>returns the file hash if successfull or null if failed</returns>
        public static async Task<string?> UploadImage(string path)
        {
            try
            {
                if (!File.Exists(path))
                    throw new Exception("File " + path + " dosent exist.");

                using (FileStream? file = new FileStream(path, FileMode.Open, FileAccess.Read))
                {
                    if (file.Length > 10485760)
                        throw new Exception("File " + path + " is over the 10MB limit.");

                    var checksumString = await KnUtils.GetFileHash(path);

                    if (checksumString == null)
                        return null;

                    if (await IsFileUploaded(checksumString))
                    {
                        //Already uploaded
                        return checksumString;
                    }

                    using (MemoryStream ms = new MemoryStream())
                    {
                        file.CopyTo(ms);
                        var imgBytes = ms.ToArray();

                        var data = new MultipartFormDataContent()
                        {
                            { new StringContent(checksumString), "checksum" },
                            { new ByteArrayContent(imgBytes, 0, imgBytes.Length), "file", "upload" }
                        };

                        var reply = await ApiCall("upload/file", data, true, 600);
                        if (reply.HasValue)
                        {
                            if (reply.Value.result)
                            {
                                Log.Add(Log.LogSeverity.Information, "Nebula.UploadImage", "File: " + path + " uploaded to Nebula with checksum: " + checksumString);
                                return checksumString;
                            }
                            else
                            {
                                Log.Add(Log.LogSeverity.Error, "Nebula.UploadImage", "Unable to upload File: " + path + " to Nebula. Reason: " + reply.Value.reason);
                            }
                        }
                        else
                        {
                            Log.Add(Log.LogSeverity.Error, "Nebula.UploadImage", "Unable upload image file: " + path);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.UploadImage", ex);
            }
            return null;
        }

        /// <summary>Finds an exact DLC version in the public catalog or the developer’s private releases.</summary>
        /// <param name="id">The DLC identifier.</param>
        /// <param name="version">The DLC version to retrieve.</param>
        /// <returns>The matching DLC, or <see langword="null"/> if it is unavailable.</returns>
        internal static async Task<Mod?> GetDeveloperDlcData(string id, string version)
        {
            var published = await GetModData(id, version);
            if (published?.type == ModType.dlc) return published;
            var releases = await GetPrivateMods(false, true);
            return releases?.FirstOrDefault(mod => mod.type == ModType.dlc && mod.id == id && mod.version == version);
        }

        internal static string SerializeUploadMetadata(Mod mod, bool includeDlcTile = true)
        {
            if (mod.type != ModType.dlc) return JsonSerializer.Serialize(mod);
            var metadata = JsonSerializer.SerializeToNode(mod)!.AsObject();
            foreach (var field in new[] { "banner", "logo", "mod_flag", "cmdline", "custom_build", "stability" })
                metadata.Remove(field);
            // Preflight happens before the image upload turns the local tile path into a checksum.
            if (!includeDlcTile) metadata.Remove("tile");
            if (DeveloperDlc.GetCore(mod) is { } core && metadata["packages"]?[0] is System.Text.Json.Nodes.JsonObject package)
            {
                package.Remove("environment");
                package.Remove("executables");
                package["dependencies"] = JsonSerializer.SerializeToNode(
                    (core.dependencies ?? Array.Empty<ModDependency>()).Select(dep =>
                    {
                        var target = new System.Text.Json.Nodes.JsonObject { ["id"] = dep.id };
                        if (!DlcVersionConstraint.TryNormalize(dep.version, out var version))
                            throw new InvalidOperationException($"Invalid version requirement for {dep.id}.");
                        if (version != null) target["version"] = version;
                        return target;
                    }));
            }
            return metadata.ToJsonString();
        }

        /// <summary>Checks release metadata with Nebula before uploading the mod.</summary>
        /// <param name="mod">The mod metadata to validate.</param>
        /// <returns><c>ok</c> on success, the server’s reason on rejection, or <see langword="null"/> if the check fails.</returns>
        public static async Task<string?> PreflightCheck(Mod mod)
        {
            try
            {
                var reply = await ApiCall("mod/release/preflight", new StringContent(SerializeUploadMetadata(mod, includeDlcTile: false), Encoding.UTF8, "application/json"), true);
                if (reply.HasValue)
                {
                    if (reply.Value.result)
                    {
                        Log.Add(Log.LogSeverity.Information, "Nebula.PreflightCheck", "PreflightCheck: " + mod + " OK!");
                        return "ok";
                    }
                    else
                    {
                        Log.Add(Log.LogSeverity.Error, "Nebula.PreflightCheck", "PreflightCheck: " + mod + " error. Reason: " + reply.Value.reason);
                        return reply.Value.reason;
                    }
                }
                else
                {
                    Log.Add(Log.LogSeverity.Error, "Nebula.PreflightCheck", "Unable to do a preflight check. ");
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.PreflightCheck", ex);
            }
            return null;
        }

        /// <summary>
        /// Creates a new mod in Nebula (if mod id does not exist)
        /// tile image hash must be included here too if set
        /// Only id, title, type, parent, tile, first_release fields
        /// </summary>
        /// <param name="mod"></param>
        /// <returns>"ok" if successfull, a reason if it fails (maybe), null if api call fails</returns>
        public static async Task<string?> CreateMod(Mod mod)
        {
            try
            {
                var json = SerializeUploadMetadata(mod);
                var reply = await ApiCall("mod/create", new StringContent(json, Encoding.UTF8, "application/json"), true);
                if (reply.HasValue)
                {
                    if (reply.Value.result)
                    {
                        Log.Add(Log.LogSeverity.Information, "Nebula.CreateMod", "CreateMod: " + mod + " OK!");
                        return "ok";
                    }
                    else
                    {
                        Log.Add(Log.LogSeverity.Error, "Nebula.CreateMod", "CreateMod: " + mod + " error. Reason: " + reply.Value.reason);
                        return reply.Value.reason;
                    }
                }
                else
                {
                    Log.Add(Log.LogSeverity.Error, "Nebula.CreateMod", "Unable to do create a new mod. ");
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.CreateMod", ex);
            }
            return null;
        }

        /// <summary>
        /// This updates mod tile image and title
        /// </summary>
        /// <param name="mod"></param>
        /// <returns>"ok" if successfull</returns>
        public static async Task<string?> UpdateMod(Mod mod)
        {
            try
            {
                var json = SerializeUploadMetadata(mod);
                var reply = await ApiCall("mod/update", new StringContent(json, Encoding.UTF8, "application/json"), true);
                if (reply.HasValue)
                {
                    if (reply.Value.result)
                    {
                        Log.Add(Log.LogSeverity.Information, "Nebula.UpdateMod", "UpdateMod: " + mod + " OK!");
                        return "ok";
                    }
                    else
                    {
                        Log.Add(Log.LogSeverity.Error, "Nebula.UpdateMod", "UpdateMod: " + mod + " error. Reason: " + reply.Value.reason);
                        return reply.Value.reason;
                    }
                }
                else
                {
                    Log.Add(Log.LogSeverity.Error, "Nebula.UpdateMod", "Unable to update a mod. ");
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.UpdateMod", ex);
            }
            return null;
        }

        /// <summary>
        /// Releases mod to Nebula
        /// </summary>
        /// <param name="mod"></param>
        /// <returns>"ok" if successfull, a reason if it fails (maybe), and null if modid is not found(api call returns 404 in that case) or any other problem</returns>
        public static async Task<string?> ReleaseMod(Mod mod)
        {
            try
            {
                var json = SerializeUploadMetadata(mod);
                var reply = await ApiCall("mod/release", new StringContent(json, Encoding.UTF8, "application/json"), true, 300);
                if (reply.HasValue)
                {
                    if (reply.Value.result)
                    {
                        Log.Add(Log.LogSeverity.Information, "Nebula.ReleaseMod", "ReleaseMod: " + mod + " OK!");
                        return "ok";
                    }
                    else if (reply.Value.gatewayTimeout)
                    {
                        Log.Add(Log.LogSeverity.Warning, "Nebula.ReleaseMod", "Server timed out. The release may or may not have succeeded. Please verify on the Nebula website.");
                        return "Server timed out — please verify the release on the Nebula website.";
                    }
                    else
                    {
                        Log.Add(Log.LogSeverity.Error, "Nebula.ReleaseMod", "ReleaseMod: " + mod + " error. Reason: " + reply.Value.reason);
                        return reply.Value.reason;
                    }
                }
                else
                {
                    Log.Add(Log.LogSeverity.Error, "Nebula.ReleaseMod", "Unable to do release mod. ");
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.ReleaseMod", ex);
            }
            return null;
        }

        /// <summary>
        /// Updates Released mod metadata
        /// </summary>
        /// <param name="mod"></param>
        /// <returns>"ok" if successfull, a reason if it fails (maybe), and null if modid is not found(api call returns 404 in that case) or any other problem</returns>
        public static async Task<string?> UpdateMetaData(Mod mod)
        {
            try
            {
                var json = SerializeUploadMetadata(mod);
                var reply = await ApiCall("mod/release/update", new StringContent(json, Encoding.UTF8, "application/json"), true, 300);
                if (reply.HasValue)
                {
                    if (reply.Value.result)
                    {
                        Log.Add(Log.LogSeverity.Information, "Nebula.UpdateMetaData", "UpdateMetaData: " + mod + " OK!");
                        return "ok";
                    }
                    else if (reply.Value.gatewayTimeout)
                    {
                        Log.Add(Log.LogSeverity.Warning, "Nebula.UpdateMetaData", "Server timed out. The metadata update may or may not have succeeded. Please verify on the Nebula website.");
                        return "Server timed out — please verify the metadata update on the Nebula website.";
                    }
                    else
                    {
                        Log.Add(Log.LogSeverity.Error, "Nebula.UpdateMetaData", "UpdateMetaData: " + mod + " error. Reason: " + reply.Value.reason);
                        return reply.Value.reason;
                    }
                }
                else
                {
                    Log.Add(Log.LogSeverity.Error, "Nebula.UpdateMetaData", "Unable to update mod meta data. ");
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Nebula.UpdateMetaData", ex);
            }
            return null;
        }

        /* Multipart Uploader */
        #region MultiPartUploader
        /// <summary>
        /// Multipart Nebula file uploader
        /// Call .Upload() to start
        /// Supports auto upload-resume and checks if the file is already uploaded
        /// Support upload cancel via token
        /// </summary>
        public class MultipartUploader
        {
            private static readonly int maxUploadParallelism = 3;
            private static readonly int maxUploadRetries = Knossos.globalSettings.maxUploadRetries;
            private static readonly long partMaxSize = 10485760; //10MB
            private List<FilePart> fileParts = new List<FilePart>();
            private CancellationTokenSource cancellationTokenSource;
            private Action<string, int, int>? progressCallback;
            private string? fileChecksum;
            private string fileFullPath;
            private long fileLenght = 0;
            private bool completed = false;
            private bool verified = false;

            public MultipartUploader(string filePath, CancellationTokenSource? cancellationTokenSource, Action<string, int, int>? progressCallback)
            {
                fileFullPath = filePath;
                this.progressCallback = progressCallback;
                if (cancellationTokenSource != null)
                {
                    this.cancellationTokenSource = cancellationTokenSource;
                }
                else
                {
                    this.cancellationTokenSource = new CancellationTokenSource();
                }
                fileLenght = new FileInfo(filePath).Length;
                var partIdx = 0;
                while(partIdx * partMaxSize < fileLenght)
                {
                    var partLengh = fileLenght - ( partIdx * partMaxSize ) < partMaxSize ? fileLenght - (partIdx * partMaxSize) : partMaxSize;
                    fileParts.Add(new FilePart(this, partIdx, partIdx * partMaxSize, partLengh));
                    partIdx++;
                }
            }

            /// <summary>
            /// Starts the upload process
            /// </summary>
            /// <returns>true if the upload completed successfully or file is already uploaded, false otherwise</returns>
            /// <exception cref="ObjectDisposedException"></exception>
            /// <exception cref="TaskCanceledException"></exception>
            public async Task<bool> Upload()
            {
                if (cancellationTokenSource.IsCancellationRequested)
                    throw new TaskCanceledException();

                if (progressCallback != null)
                    progressCallback.Invoke("Starting Checkup...", 0, fileParts.Count());

                var start = await Start();

                int maxProgress = fileParts.Count();
                int progress = 0;

                if (!start)
                {
                    if(progressCallback != null)
                        progressCallback.Invoke("Error while getting starting response.", 0, maxProgress);
                    return false;
                }
                
                //Upload was completed previously?
                if(completed)
                {
                    if (progressCallback != null)
                        progressCallback.Invoke("Already Uploaded", 1, 1);
                    return true;
                }

                await Parallel.ForEachAsync(fileParts, new ParallelOptions { MaxDegreeOfParallelism = maxUploadParallelism }, async (part, token) =>
                {
                    if (cancellationTokenSource.IsCancellationRequested)
                        throw new TaskCanceledException();
                    if (progressCallback != null)
                        progressCallback.Invoke("Part: " + progress + " / " + maxProgress, progress, maxProgress);
                    var partCompleted = false;
                    var attempt = 1;
                    do
                    {
                        if (attempt > 1)
                            await Task.Delay(500);
                        var result = await part.Upload();
                        await Task.Delay(200);
                        if (result)
                        {
                            partCompleted = await part.Verify();
                            await Task.Delay(100);
                        }
                    } 
                    while ( partCompleted != true && attempt++ <= maxUploadRetries);

                    if (partCompleted)
                    {
                        progress++;
                        if (progressCallback != null)
                            progressCallback.Invoke("Part: " + progress + " / " + maxProgress, progress, maxProgress);
                    }
                    else
                    {
                        cancellationTokenSource.Cancel();
                    }
                });

                if (cancellationTokenSource.IsCancellationRequested)
                    throw new TaskCanceledException();

                if (progressCallback != null)
                    progressCallback.Invoke("Verifying Upload...", maxProgress, maxProgress);

                int attempt = 1;
                do
                {
                    verified = await Finish();

                    if (verified && progressCallback != null)
                        progressCallback.Invoke("Verify: " + verified, maxProgress, maxProgress);

                    if (!verified && attempt <= maxUploadRetries)
                    {
                        Log.Add(Log.LogSeverity.Warning, "Nebula.Upload", "File failed nebula upload verify, retrying: " + fileFullPath);
                        if (progressCallback != null)
                            progressCallback.Invoke("Verify: Failed, Retrying... Retry #" + attempt, maxProgress, maxProgress);
                        await Task.Delay(2000);
                    }

                } while (!verified && attempt++ <= maxUploadRetries);

                return verified;
            }

            /// <summary>
            /// Call to complete the upload process
            /// Nebula will check the complete file checksum here
            /// Retries with exponential backoff, checking server state between attempts
            /// </summary>
            /// <returns>true if everything is fine, false otherwise</returns>
            private async Task<bool> Finish()
            {
                const int maxFinishRetries = 3;

                for (int attempt = 1; attempt <= maxFinishRetries; attempt++)
                {
                    var data = new MultipartFormDataContent()
                    {
                        { new StringContent(fileChecksum!), "id" },
                        { new StringContent(fileChecksum!), "checksum" },
                        { new StringContent("None"), "content_checksum" },
                        { new StringContent("None"), "vp_checksum" }
                    };

                    var reply = await ApiCall("multiupload/finish", data, true, 160);
                    if (reply.HasValue)
                    {
                        if (reply.Value.result)
                        {
                            Log.Add(Log.LogSeverity.Information, "MultipartUploader.Finish", "Multiupload: File uploaded to Nebula! " + fileFullPath);
                            completed = true;
                            return true;
                        }
                        else
                        {
                            Log.Add(Log.LogSeverity.Error, "MultipartUploader.Finish", "Unable to complete multipart upload to Nebula. Reason: " + reply.Value.reason);
                            if (progressCallback != null)
                                progressCallback.Invoke("Verify: " + reply.Value.reason, 0, 1);
                            completed = false;
                            return false;  // Definitive failure (e.g. checksum mismatch) — don't retry
                        }
                    }

                    // reply is null — network error, client timeout, or similar
                    Log.Add(Log.LogSeverity.Warning, "MultipartUploader.Finish",
                        "Finish attempt " + attempt + " of " + maxFinishRetries + " got no valid reply. Checking server state...");

                    await Task.Delay(2000 * attempt);  // Exponential backoff

                    // Check if the server actually completed the upload
                    if (await CheckUploadDone())
                    {
                        Log.Add(Log.LogSeverity.Information, "MultipartUploader.Finish",
                            "Server confirmed upload is complete after finish attempt " + attempt);
                        completed = true;
                        return true;
                    }

                    if (attempt < maxFinishRetries)
                    {
                        Log.Add(Log.LogSeverity.Warning, "MultipartUploader.Finish",
                            "Server says upload not done. Retrying finish (attempt " + (attempt + 1) + ")...");
                    }
                }

                Log.Add(Log.LogSeverity.Error, "MultipartUploader.Finish",
                    "All finish attempts exhausted for " + fileFullPath);
                completed = false;
                return false;
            }

            /// <summary>
            /// Calls multiupload/start to check if the server has already marked this upload as done.
            /// Used to verify whether a timed-out finish call actually succeeded server-side.
            /// </summary>
            private async Task<bool> CheckUploadDone()
            {
                var data = new MultipartFormDataContent()
                {
                    { new StringContent(fileChecksum!), "id" },
                    { new StringContent(fileLenght.ToString()), "size" },
                    { new StringContent(fileParts.Count().ToString()), "parts" }
                };

                var reply = await ApiCall("multiupload/start", data, true);
                return reply.HasValue && reply.Value.done;
            }

            /// <summary>
            /// Starts the file upload process
            /// Here we pass file checksum, file size and number of parts to Nebula
            /// </summary>
            /// <returns>true if everything is fine, false otherwise</returns>
            private async Task<bool> Start()
            {
                await GetChecksum();
                var data = new MultipartFormDataContent()
                {
                    { new StringContent(fileChecksum!), "id" },
                    { new StringContent(fileLenght.ToString()), "size" },
                    { new StringContent(fileParts.Count().ToString()), "parts" }
                };

                var reply = await ApiCall("multiupload/start", data, true);
                if (reply.HasValue)
                {
                    if (!reply.Value.result)
                    {
                        Log.Add(Log.LogSeverity.Error, "MultipartUploader.Start", "Unable to multi part upload process to Nebula. Reason: " + reply.Value.reason);
                    }
                    completed = reply.Value.done;
                    if(!completed && reply.Value.finished_parts != null)
                    {
                        foreach(var finished in reply.Value.finished_parts)
                        {
                            foreach (var part in fileParts.ToList())
                            {
                                if(part.GetID() == finished)
                                {
                                    var verify = await part.Verify();
                                    if (verify)
                                    {
                                        fileParts.Remove(part);
                                        Log.Add(Log.LogSeverity.Information, "MultipartUploader.Start", "Removing part id " + part.GetID() + " because it was already uploaded. Max parts: " + fileParts.Count());
                                    }
                                    else
                                    {
                                        Log.Add(Log.LogSeverity.Warning, "MultipartUploader.Start", "Part id " + part.GetID() + " is already uploaded, but the checksum is incorrect, re-uploading. Max parts: " + fileParts.Count());
                                    }
                                }
                            }
                        }
                    }
                    return reply.Value.result;
                }
                return false;
            }

            /// <summary>
            /// Return full path to file
            /// </summary>
            /// <returns>fullpath string</returns>
            public string GetFilePath()
            {
                return fileFullPath;
            }

            /// <summary>
            /// Get file hash
            /// </summary>
            /// <returns>file checksum or null</returns>
            /// <exception cref="ObjectDisposedException"></exception>
            internal async Task<string?> GetChecksum()
            {
                if(fileChecksum != null)
                {
                    return fileChecksum;
                }
                else
                {
                    fileChecksum = await KnUtils.GetFileHash(fileFullPath);

                    return fileChecksum;
                }
            }
        }

        internal class FilePart
        {
            private MultipartUploader uploader;
            private string? fileID;
            private byte[]? partBytes;
            private string? partChecksum;
            private long fileOffset;
            private long partLength;
            private int partIndex = 0;
            private bool verified = false;
            private bool completed = false;

            public FilePart(MultipartUploader uploader, int partID, long offset, long partLength)
            {
                this.partIndex = partID;
                this.uploader = uploader;
                this.partLength = partLength;
                fileOffset = offset;
            }

            private async Task ReadData()
            {
                if (partBytes == null)
                {
                    using (var fs = new FileStream(uploader.GetFilePath(), FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        fs.Seek(fileOffset, SeekOrigin.Begin);
                        partBytes = new byte[partLength];
                        if (await fs.ReadAsync(partBytes, 0, partBytes.Length) != partLength)
                            throw new Exception("Expected to read " + partLength + " bytes, but we read " + partBytes.Length + " instead.");
                    }
                }
            }

            public async Task<bool> Upload()
            {
                completed = false;
                if(fileID == null)
                {
                    fileID = await uploader.GetChecksum();
                }

                if (fileID != null)
                {
                    await ReadData();

                    if (partBytes != null)
                    {
                        var data = new MultipartFormDataContent()
                        {
                            { new StringContent(fileID), "id" },
                            { new StringContent(partIndex.ToString()), "part" },
                            { new ByteArrayContent(partBytes, 0, partBytes.Length), "file", "upload" }
                        };

                        var reply = await ApiCall("multiupload/part", data, true, 600);
                        if (reply.HasValue)
                        {
                            if (!reply.Value.result)
                            {
                                Log.Add(Log.LogSeverity.Error, "FilePart.Upload", "Unable to upload file part to Nebula. Reason: " + reply.Value.reason);
                            }
                            completed = reply.Value.result;
                            return reply.Value.result;
                        }
                    }
                }
                Log.Add(Log.LogSeverity.Error, "FilePart.Upload", "Unable upload file part.");
                return false;
            }

            public int GetID()
            {
                return partIndex;
            }

            public async Task<bool> Verify()
            {
                if (fileID == null)
                    fileID = await uploader.GetChecksum();

                await GetChecksum();
                if (fileID != null && partChecksum != null)
                {
                    var data = new MultipartFormDataContent()
                    {
                        { new StringContent(fileID), "id" },
                        { new StringContent(partIndex.ToString()), "part" },
                        { new StringContent(partChecksum), "checksum" },
                    };

                    var reply = await ApiCall("multiupload/verify_part", data, true, 120);
                    if (reply.HasValue)
                    {
                        if (!reply.Value.result)
                        {
                            Log.Add(Log.LogSeverity.Error, "FilePart.Verify", "Unable to verify file part. Reason: " + reply.Value.reason);
                        }
                        verified = reply.Value.result;
                        return reply.Value.result;
                    }
                }
                Log.Add(Log.LogSeverity.Error, "FilePart.Verify", "Unable to verify file part.");
                return false;
            }

            public async Task<string> GetChecksum()
            {
                if(partChecksum == null)
                {
                    if(partBytes == null)
                    {
                        await ReadData();
                    }
                }
                else
                {
                    return partChecksum;
                }
                if (partBytes != null)
                {
                    using (SHA256 sha256 = SHA256.Create())
                    {
                        partChecksum = BitConverter.ToString(sha256.ComputeHash(partBytes)).Replace("-", String.Empty).ToLower();
                        return partChecksum;
                    }
                }
                else
                {
                    throw new Exception("The byte array was null while attemping to generate a sha256 hash.");
                }
            }

            public bool IsCompleted()
            {
                return completed;
            }

            public bool IsVerified()
            { 
                return verified; 
            }
        }
        #endregion
        #endregion
    }
}
