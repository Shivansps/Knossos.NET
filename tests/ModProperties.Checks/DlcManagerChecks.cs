using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.NebulaApi;
using Knossos.NET.Classes.Settings;
using Knossos.NET.ViewModels;
using Knossos.NET.Views;
using System.IO.Compression;
using System.Net;
using Knossos.NET;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Knet = Knossos.NET.Knossos;

static partial class Program
{
    static void DlcManagerChecks(string output)
    {
        const BindingFlags staticPrivate = BindingFlags.NonPublic | BindingFlags.Static;
        const BindingFlags instancePrivate = BindingFlags.NonPublic | BindingFlags.Instance;
        var nebulaCatalog = typeof(Nebula).GetField("catalog", staticPrivate)!;
        var nebulaApi = typeof(Nebula).GetField("apiURL", staticPrivate)!;
        var nebulaSettings = typeof(Nebula).GetField("settings", staticPrivate)!;
        var nebulaToken = typeof(Nebula).GetField("apiUserToken", staticPrivate)!;
        var nebulaEditable = typeof(Nebula).GetField("editableIds", staticPrivate)!;
        var previousCatalog = nebulaCatalog.GetValue(null);
        var previousApi = nebulaApi.GetValue(null);
        var previousNebulaSettings = nebulaSettings.GetValue(null);
        var previousToken = nebulaToken.GetValue(null);
        var previousEditable = nebulaEditable.GetValue(null);
        var previousSettings = Knet.globalSettings;
        var previousEditor = DeveloperModsViewModel.Instance;
        var httpFactory = typeof(KnUtils).GetField("httpClientFactory", staticPrivate)!;
        var previousHttp = httpFactory.GetValue(null);
        var library = Path.Combine(output, "dlc-library");
        Directory.CreateDirectory(library);
        Knet.globalSettings = new GlobalSettings { basePath = library };
        _ = new TaskViewModel();

        Mod Target(string id, string version, string? parent)
        {
            var mod = Make(id, version, Pkg("core", "required"));
            mod.type = parent == null ? ModType.tc : ModType.mod;
            mod.parent = parent;
            mod.installed = true;
            mod.folderName = id + "-" + version;
            mod.fullPath = Path.Combine(library, parent ?? id, mod.folderName);
            mod.modFlag = new List<string> { id };
            Directory.CreateDirectory(mod.fullPath);
            mod.modSettings.Load(mod.fullPath);
            Knet.AddMod(mod);
            return mod;
        }

        var retail = Target("FS2", "1.20.0", null);
        var oldTarget = Target("ManagerTarget", "4.9.0", "FS2");
        var target = Target("ManagerTarget", "4.10.0", "FS2");
        var differentMod = Target("OtherMod", "4.10.0", "FS2");
        var otherRoot = Target("OtherRoot", "4.10.0", null);
        var catalogPath = Path.Combine(output, "dlc-manager-repo_v2.json");
        File.WriteAllText(catalogPath, @"
            {
              ""mods"": [], ""engines"": [],
              ""dlcs"": [
                {""id"":""ManagerDlc"", ""version"":""1.9.0"",""compatibility"":[""ManagerTarget""]},
                {""id"":""ManagerDlc"", ""version"":""1.10.0"",""compatibility"":[""ManagerTarget && >=4.10.0 && <5.0.0""]},
                {""id"":""ManagerDlc"", ""version"":""2.0.0"",""compatibility"":[""ManagerTarget && >=5.0.0""]},
                {""id"":""RootDlc"", ""version"":""1.0.0"",""compatibility"":[]},
                {""id"":""DifferentRootDlc"", ""version"":""1.0.0"",""compatibility"":[]}
              ],
              ""data"": [
                {""id"":""ManagerDlc"",""type"":""dlc"",""title"":""Voice Pack"",""parent"":""FS2"",""tags"":""voices, Galactic Radio""},
                {""id"":""RootDlc"",""type"":""dlc"",""title"":""Campaign Pack"",""parent"":""FS2"",""tags"":""missions, Music""},
                {""id"":""DifferentRootDlc"",""type"":""dlc"",""title"":""Different TV"",""parent"":""OtherRoot"",""tags"":""textures""}
              ],
              ""mirrors"": [{""type"":""main"",""url"":""https://files.example/storage""}]
            }
            ");
        var read = nebulaCatalog.FieldType.GetMethod("ReadAsync", staticPrivate)!;
        var catalogRead = (Task)read.Invoke(null, new object[] { catalogPath, CancellationToken.None })!;
        Pump(catalogRead);
        nebulaCatalog.SetValue(null, catalogRead.GetType().GetProperty("Result")!.GetValue(catalogRead));

        var requests = new List<string>();
        var editableId = "ManagerTarget";
        const string url = "https://example.invalid/";
        nebulaApi.SetValue(null, url);
        var loggedIn = nebulaSettings.GetValue(null)!;
        nebulaSettings.FieldType.GetProperty("logged")!.SetValue(loggedIn, true);
        nebulaSettings.SetValue(null, loggedIn);
        nebulaToken.SetValue(null, "dlc-test-token");
        nebulaEditable.SetValue(null, null);
        byte[] Archive(string version)
        {
            using var content = new MemoryStream();
            using (var archive = new ZipArchive(content, ZipArchiveMode.Create, leaveOpen: true))
            using (var writer = new StreamWriter(archive.CreateEntry("data/missions/extra.fs2").Open()))
                writer.Write("DLC " + version);
            return content.ToArray();
        }
        var releases = new[] { "1.9.0", "1.10.0" }.ToDictionary(version => version, Archive);
        Mod Manifest(string version)
        {
            var requirement = new ModDependency { id = target.id, version = version == "1.9.0" ? null : ">=4.10.0 && <5.0.0" };
            var release = Make("ManagerDlc", version, Pkg("core", "required", requirement));
            release.type = ModType.dlc;
            release.parent = "FS2";
            release.title = "Voice Pack";
            release.tags = "voices, Galactic Radio";
            release.description = "Extra mission and voice acting.";
            release.packages[0].folder = "core";
            var archive = releases[version];
            release.packages[0].files = new[] { new ModFile { filename = "core.zip", dest = "",
                filesize = archive.LongLength, extractedsize = 16, urls = new[] { url + "archive/" + version },
                checksum = new[] { "sha256", Convert.ToHexString(SHA256.HashData(archive)) } } };
            return release;
        }

        httpFactory.SetValue(null, new DlcHttpFactory(path =>
        {
            lock (requests) requests.Add(path);
            if (path == "/mod/editable")
                return JsonSerializer.SerializeToUtf8Bytes(new { result = true, mods = new[] { editableId } });
            var version = path.Split('/')[^1];
            return path.StartsWith("/archive/", StringComparison.Ordinal) ? releases[version]
                : JsonSerializer.SerializeToUtf8Bytes(new { result = true, mod = Manifest(version) });
        }));
        try
        {
            using var properties = new ModPropertiesViewModel(new List<Mod> { oldTarget, target }, 0, null,
                menuPageEntry: ModPropertiesViewModel.MenuPageEntry.DLC);
            var model = properties.Dlc;
            ModDlcItem Voices() => model.VisibleDlcs.Single(row => row.Title == "Voice Pack");
            Check(properties.IsDlcSelected && Voices().Version == "1.9.0" && model.VisibleDlcs.Count == 2,
                "DLC page shows only compatible versions and includes parent-wide releases");

            var window = new Window { Content = new ModPropertiesView { DataContext = properties }, Width = 1280, Height = 720 };
            window.Show(); Pump();
            var page = ((ModPropertiesView)window.Content!).GetVisualDescendants().OfType<ModDlcView>().Single();
            var search = page.FindControl<TextBox>("DlcSearch")!;
            search.Text = "galactic RADIO";
            Pump();
            Check(model.VisibleDlcs.Count == 1 && Voices().Title == "Voice Pack",
                "the search textbox finds custom tags without case sensitivity");
            Check(model.Filters.Select(filter => filter.Tag).SequenceEqual(new[] { "missions", "voices", "music", "textures", "models", "weapons" }),
                "only the six preset DLC categories are offered as filters");
            var musicFilter = model.Filters.Single(filter => filter.Tag == "music");
            musicFilter.Selected = true;
            Check(model.IsEmpty, "preset filters combine with the text search");
            search.Text = "campaign"; Pump();
            Check(model.VisibleDlcs.Single().Title == "Campaign Pack", "title search combines with a case-insensitive preset");
            musicFilter.Selected = false;
            search.Text = string.Empty; Pump();

            Pump(Voices().InfoCommand.ExecuteAsync(null));
            Check(Voices().Description.Contains("Extra mission") && Voices().DownloadSize != "—",
                "Info loads the full V1 manifest and reports the archive size");
            Pump(Voices().DownloadCommand.ExecuteAsync(null));
            var firstPath = Path.Combine(library, "dlc", "ManagerDlc-1.9.0");
            Check(File.ReadAllText(Path.Combine(firstPath, "data", "missions", "extra.fs2")) == "DLC 1.9.0"
                && Voices().IsInstalled && !Voices().IsEnabled && Voices().CanDelete
                && Knet.GetInstalledModList("ManagerDlc").Count == 0,
                "edit access to the base mod still installs a non-editable DLC in normal mode");
            lock (requests)
                Check(requests.Contains("/mod/editable") && requests.Contains("/mod/json/ManagerDlc/1.9.0")
                    && requests.Contains("/archive/1.9.0"),
                    "the download checks editable IDs and uses the V1 manifest and its archive URL");

            Voices().ToggleCommand.Execute(null); Pump();
            var saved = new ModSettings();
            saved.Load(oldTarget.fullPath);
            Check(Voices().IsEnabled && saved.EnabledDlcs?["ManagerDlc"] == "1.9.0"
                && !Directory.EnumerateFiles(oldTarget.fullPath, "mod_settings.json.*.tmp").Any(),
                "enable writes an exact version atomically into the active mod version's settings");
            properties.SelectedVersionIndex = 1; Pump();
            Check(!Voices().IsEnabled && Voices().HasUpdate && Voices().Version == "1.10.0",
                "switching the active version reloads SemVer-compatible DLC and independent activation");
            Voices().ToggleCommand.Execute(null); Pump();
            Pump(Voices().DownloadCommand.ExecuteAsync(null));
            Check(Voices().IsEnabled && !Voices().HasUpdate && target.modSettings.EnabledDlcs?["ManagerDlc"] == "1.10.0"
                && oldTarget.modSettings.EnabledDlcs?["ManagerDlc"] == "1.9.0"
                && File.Exists(Path.Combine(firstPath, "mod.json")),
                "updating an enabled DLC changes only this target version and preserves the shared older download");
            using (var frame = window.CaptureRenderedFrame()) frame?.Save(Path.Combine(output, "dlc-manager.png"), PngBitmapEncoderOptions.Default);

            var helper = typeof(Knet).Assembly.GetType("Knossos.NET.Classes.ModEditor.DeveloperDlc")!;
            var getEnabled = helper.GetMethod("GetEnabledForLaunch", staticPrivate)!;
            Mod[] EnabledFor(Mod mod) => (Mod[])getEnabled.Invoke(null, new object[] { mod })!;
            var mount = EnabledFor(target).Single();
            Check(mount.version == "1.10.0" && EnabledFor(oldTarget).Single().version == "1.9.0"
                && EnabledFor(differentMod).Length == 0, "launch resolution reads the compatible pin from each exact target version");
            var launchType = typeof(Knet).Assembly.GetType("Knossos.NET.Classes.Fso.FsoModLaunch")!;
            var launch = launchType.GetMethod("Create")!.Invoke(null, new object[] { target, new List<Mod>(), false })!;
            launch = launchType.GetMethod("WithDlcs", instancePrivate)!.Invoke(launch, new object[] { target, new[] { mount } })!;
            var bootstrap = typeof(Knet).Assembly.GetType("Knossos.NET.Classes.Fso.FsoBootstrap")!;
            var write = (Task<(string Path, string ArgumentPath)>)bootstrap.GetMethod("WriteManifestAsync", staticPrivate)!
                .Invoke(null, new object?[] { 1, Path.Combine(output, "prefs"), false, null, target, launch })!;
            Pump(write);
            using (var json = JsonDocument.Parse(File.ReadAllText(write.Result.Path)))
                Check(json.RootElement.GetProperty("mod_id").GetString() == target.id
                    && Path.TrimEndingDirectorySeparator(Path.GetFullPath(json.RootElement.GetProperty("roots")[0].GetProperty("path").GetString()!)) ==
                        Path.TrimEndingDirectorySeparator(Path.GetFullPath(mount.fullPath)),
                    "the bootstrap keeps the primary mod ID while mounting the downloaded DLC first");
            var legacy = (string)launchType.GetMethod("GetDlcLegacyFlag", instancePrivate)!.Invoke(launch, new[] { target })!;
            var workingFolder = (string)launchType.GetProperty("WorkingFolder")!.GetValue(launch)!;
            Check(legacy.Split(',').SequenceEqual(new[] { target.folderName,
                    Path.TrimEndingDirectorySeparator(Path.GetRelativePath(workingFolder, mount.fullPath)) }),
                "limited mode puts the primary mod ahead of the downloaded DLC");
            Voices().ToggleCommand.Execute(null); Pump();
            Check(EnabledFor(target).Length == 0 && File.Exists(Path.Combine(mount.fullPath, "mod.json")),
                "disabling removes the DLC from launch while keeping its download");
            var deletion = Voices().DeleteCommand.ExecuteAsync(null);
            Pump();
            Check(properties.IsConfirmationModal, "deleting a shared download asks for confirmation");
            properties.CloseModalCommand.Execute(null);
            Pump(deletion);
            Check(File.Exists(Path.Combine(mount.fullPath, "mod.json")), "cancelling deletion keeps the DLC download");
            deletion = Voices().DeleteCommand.ExecuteAsync(null);
            Pump();
            properties.ConfirmModalCommand.Execute(null);
            Pump(deletion);
            Check(!Directory.Exists(mount.fullPath) && File.Exists(Path.Combine(firstPath, "mod.json"))
                && EnabledFor(oldTarget).Single().version == "1.9.0",
                "deleting the chosen DLC version keeps the version enabled by another mod release");

            var editor = new DeveloperModsViewModel();
            editableId = "ManagerDlc";
            nebulaEditable.SetValue(null, null);
            Pump(Voices().DownloadCommand.ExecuteAsync(null));
            var project = editor.VisibleMods.Single(mod => mod.id == "ManagerDlc");
            var projectCore = Path.Combine(project.fullPath, "core");
            Check(!properties.IsModalOpen && project.version == "1.10.0" && project.devMode
                && new Mod(project.fullPath, project.folderName).devMode
                && File.ReadAllText(Path.Combine(projectCore, "data", "missions", "extra.fs2")) == "DLC 1.10.0",
                "an editable DLC installs directly into its developer core and appears in the editor without confirmation");
            var projectRow = Voices();
            Check(projectRow.IsInstalled && projectRow.Version == project.version && projectRow.CanToggle &&
                !projectRow.CanDownload && !projectRow.CanDelete && !projectRow.DeleteCommand.CanExecute(null),
                "a published DLC already present as a developer project offers only local activation");
            var requestsBeforeActivation = requests.Count;
            projectRow.ToggleCommand.Execute(null); Pump();
            saved.Load(target.fullPath);
            Check(Voices().IsEnabled && saved.EnabledDlcs?[project.id] == project.version &&
                EnabledFor(target).Single() == project && requests.Count == requestsBeforeActivation,
                "enabling a local developer DLC saves its version and resolves it for launch without downloading");
            var projectLaunch = launchType.GetMethod("Create")!.Invoke(null, new object[] { target, new List<Mod>(), false })!;
            projectLaunch = launchType.GetMethod("WithDlcs", instancePrivate)!
                .Invoke(projectLaunch, new object[] { target, EnabledFor(target) })!;
            var projectLegacy = (string)launchType.GetMethod("GetDlcLegacyFlag", instancePrivate)!
                .Invoke(projectLaunch, new[] { target })!;
            Check(projectLegacy.Split(',').Last() == Path.GetRelativePath(workingFolder, projectCore),
                "FSO mounts the core folder of the developer DLC from the manager");
            Pump(Voices().DeleteCommand.ExecuteAsync(null));
            Check(!properties.IsModalOpen && File.Exists(Path.Combine(project.fullPath, "mod.json")),
                "a direct delete command cannot remove the developer project");
            Voices().ToggleCommand.Execute(null); Pump();
            Check(!Voices().IsEnabled && EnabledFor(target).Length == 0 && Directory.Exists(projectCore),
                "disabling a developer DLC stops loading it and leaves the project intact");

            var blockedSettingsPath = Path.Combine(output, "blocked-dlc-settings");
            Directory.CreateDirectory(Path.Combine(blockedSettingsPath, "mod_settings.json"));
            var blockedSettings = new ModSettings
            {
                EnabledDlcs = new Dictionary<string, string> { [project.id] = "1.9.0" }
            };
            blockedSettings.SetInitialFilePath(blockedSettingsPath);
            var saveDlc = typeof(ModSettings).GetMethod("TrySetEnabledDlc", instancePrivate)!;
            Check(!(bool)saveDlc.Invoke(blockedSettings, new object[] { project.id, "1.10.0" })!
                && blockedSettings.EnabledDlcs[project.id] == "1.9.0"
                && !Directory.EnumerateFiles(blockedSettingsPath, "*.tmp").Any(),
                "a failed atomic replace rolls back DLC activation and removes the temporary file");

            using var retailProperties = new ModPropertiesViewModel(retail, menuPageEntry: ModPropertiesViewModel.MenuPageEntry.DLC);
            using var otherProperties = new ModPropertiesViewModel(otherRoot, menuPageEntry: ModPropertiesViewModel.MenuPageEntry.DLC);
            Check(retailProperties.Dlc.VisibleDlcs.Single().Title == "Campaign Pack"
                && otherProperties.Dlc.VisibleDlcs.Single().Title == "Different TV",
                "retail and other TC roots show their own unrestricted DLC");
            window.Width = 540; Pump();
            Check(page.FindControl<StackPanel>("PageLayout")!.Bounds.Width <= page.Bounds.Width,
                "the narrow DLC view fits without horizontal scrolling");
            window.Close();
        }
        finally
        {
            httpFactory.SetValue(null, previousHttp);
            nebulaCatalog.SetValue(null, previousCatalog);
            nebulaApi.SetValue(null, previousApi);
            nebulaSettings.SetValue(null, previousNebulaSettings);
            nebulaToken.SetValue(null, previousToken);
            nebulaEditable.SetValue(null, previousEditable);
            DeveloperModsViewModel.Instance = previousEditor;
            Knet.globalSettings = previousSettings;
        }
    }

    private sealed class DlcHttpFactory : IHttpClientFactory
    {
        private readonly Func<string, byte[]> response;
        internal DlcHttpFactory(Func<string, byte[]> response) => this.response = response;
        public HttpClient CreateClient(string name) => new(new DlcHttpHandler(response));
    }

    private sealed class DlcHttpHandler : HttpMessageHandler
    {
        private readonly Func<string, byte[]> response;
        internal DlcHttpHandler(Func<string, byte[]> response) => this.response = response;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(response(request.RequestUri!.AbsolutePath))
            });
    }
}
