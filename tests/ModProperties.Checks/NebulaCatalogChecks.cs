using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Knossos.NET;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.NebulaApi;
using Knossos.NET.Classes.Settings;
using Knossos.NET.ViewModels;

static partial class Program
{
    static void NebulaCatalogChecks(string output, string? downloadedCatalog)
    {
        const BindingFlags staticInternals = BindingFlags.Static | BindingFlags.NonPublic;
        const BindingFlags instanceInternals = BindingFlags.Instance | BindingFlags.NonPublic;
        var catalogType = typeof(Nebula).Assembly.GetType("Knossos.NET.Classes.NebulaApi.NebulaCatalog")!;
        var read = catalogType.GetMethod("ReadAsync", staticInternals)!;
        object Read(string path)
        {
            var task = (Task)read.Invoke(null, new object[] { path, CancellationToken.None })!;
            Pump(task);
            return task.GetType().GetProperty("Result")!.GetValue(task)!;
        }
        List<Mod> Releases(object snapshot, string? id = null) =>
            (List<Mod>)catalogType.GetMethod("GetReleases", instanceInternals)!.Invoke(snapshot, new object?[] { id })!;
        List<Mod> Dlcs(object snapshot) =>
            (List<Mod>)catalogType.GetMethod("GetDlcs", instanceInternals)!.Invoke(snapshot, null)!;

        var incompatibleOs = KnUtils.IsWindows ? "linux" : "windows";
        var path = Path.Combine(output, "repo_v2.json");
        File.WriteAllText(path, @"
        {
          ""mods"": [
            {""id"":""Target"",""version"":""4.10.0"",""last_update"":""2026-12-07""},
            {""id"":""Target"",""version"":""4.9.0"",""last_update"":""2026-10-07""},
            {""id"":""OtherTC"",""version"":""1.0.0""}
          ],
          ""engines"": [
            {""id"":""FSO"",""version"":""1.0.0"",""stability"":""stable"",""compatibility"":[""OTHER_OS && x86_64""]},
            {""id"":""FSO"",""version"":""2.0.0"",""stability"":""stable"",""compatibility"":[""OTHER_OS && x86_64"",""""]}
          ],
          ""dlcs"": [
            {""id"":""SampleDlc"",""version"":""1.0.0"",""compatibility"":[""Target && >=4.3.3 && <=4.9.0""]},
            {""id"":""SampleDlc"",""version"":""1.1.0"",""compatibility"":[]}
          ],
          ""data"": [
            {""id"":""Target"",""type"":""mod"",""title"":""Target Title"",""parent"":""FS2"",""tile"":""target.png"",
             ""tags"":""Campaign, voice acting, campaign, multiplayer"",""first_release"":""2026-01-01""},
            {""id"":""OtherTC"",""type"":""tc"",""title"":""Other TC"",""parent"":null,""tags"":""Conversion""},
            {""id"":""FSO"",""type"":""engine"",""title"":""FreeSpace Open""},
            {""id"":""SampleDlc"",""type"":""dlc"",""title"":""Sample DLC"",""parent"":""FS2"",""tags"":""missions, weapons""}
          ],
          ""mirrors"": [
            {""type"":""main"",""url"":""https://files.example/storage""},
            {""type"":""main"",""url"":""https://backup.example/storage""},
            {""type"":""cold"",""url"":""https://files.example/storage/cold""}
          ]
        }".Replace("OTHER_OS", incompatibleOs));
        var catalog = Read(path);
        var mods = Releases(catalog);
        var dlcs = Dlcs(catalog);
        var newest = mods.Single(mod => mod.id == "Target" && mod.version == "4.10.0");
        Check(newest.title == "Target Title" && newest.parent == "FS2" && newest.tile == "target.png"
            && newest.firstRelease == "2026-01-01" && newest.lastUpdate == "2026-12-07"
            && mods.Count(mod => mod.id == "Target") == 2 && mods.All(mod => mod.type != ModType.dlc)
            && dlcs.Count == 2 && dlcs.All(dlc => dlc.tags == "missions, weapons"),
            "V2 joins shared metadata by ID and keeps DLC releases in their own inventory");
        Check(Releases(catalog, "Target").Select(mod => mod.version).SequenceEqual(new[] { "4.10.0", "4.9.0" })
            && Releases(catalog, "target").Count == 0
            && Releases(catalog, "SampleDlc").Count == 0,
            "the release index preserves catalog order and exact ID matching");
        newest.tags = "a local change";
        Check(Releases(catalog, newest.id)[0].tags == "Campaign, voice acting, campaign, multiplayer",
            "editing a client model cannot mutate the catalog");
        var engines = mods.Where(mod => mod.type == ModType.engine).ToArray();
        var compatible = typeof(Nebula).GetMethod("IsCatalogBuildCompatible", staticInternals)!;
        Check(!(bool)compatible.Invoke(null, new object[] { engines[0] })!
            && (bool)compatible.Invoke(null, new object[] { engines[1] })!,
            "the catalog hides known incompatible builds and retains builds with incomplete platform metadata");

        var savedCatalog = typeof(Nebula).GetField("catalog", staticInternals)!;
        var originalCatalog = savedCatalog.GetValue(null);
        var originalSettings = Knossos.NET.Knossos.globalSettings;
        savedCatalog.SetValue(null, catalog);
        try
        {
            var matching = typeof(Nebula).GetMethod("GetCatalogDlcReleases", staticInternals)!;
            List<Mod> ForTarget(Mod target) => (List<Mod>)matching.Invoke(null, new object[] { target })!;
            Check(ForTarget(newest).Select(mod => mod.version).SequenceEqual(new[] { "1.1.0" })
                && ForTarget(mods.Single(mod => mod.version == "4.9.0")).Count == 2
                && ForTarget(mods.Single(mod => mod.id == "OtherTC")).Count == 0
                && Nebula.GetAllModsWithID(null).Result.All(mod => mod.type != ModType.dlc),
                "DLC lookup applies the parent and the SemVer rules of each release");

            Knossos.NET.Knossos.globalSettings = new GlobalSettings { mirrorBlacklist = new[] { "files.example" } };
            var settings = new GlobalSettingsViewModel();
            typeof(GlobalSettingsViewModel).GetMethod("RefreshNebulaMirrors", instanceInternals)!
                .Invoke(settings, new object[] { true });
            var onlyCold = settings.ColdMirrors.Single();
            var lastMain = settings.MainMirrors.Single(mirror => mirror.Enabled);
            Check(onlyCold.Enabled && !onlyCold.CanToggle && !lastMain.CanToggle,
                "legacy mirror preferences migrate by host and keep an active mirror in each V2 group");
            onlyCold.Enabled = false;
            lastMain.Enabled = false;
            Check(onlyCold.Enabled && lastMain.Enabled, "Settings prevents disabling the last mirror of either type");
        }
        finally
        {
            savedCatalog.SetValue(null, originalCatalog);
            Knossos.NET.Knossos.globalSettings = originalSettings;
        }

        var getTags = catalogType.GetMethod("GetModTags", instanceInternals)!;
        var replaceTags = typeof(ModTags).GetMethod("ReplaceCatalogTags", staticInternals)!;
        var presets = typeof(ModTags).GetProperty("PresetFilters", staticInternals)!;
        var matchesTags = typeof(ModTags).GetMethod("MatchesSearch", staticInternals)!;
        var matchesFilter = typeof(ModTags).GetMethod("MatchesFilter", staticInternals)!;
        replaceTags.Invoke(null, new[] { getTags.Invoke(catalog, null) });
        try
        {
            Check(((IEnumerable<string>)presets.GetValue(null)!).SequenceEqual(Enum.GetNames<ModTags.Filters>())
                && (bool)matchesFilter.Invoke(null, new object[] { "Target", "Multiplayer" })!
                && !(bool)matchesFilter.Invoke(null, new object[] { "Target", "Campaign" })!,
                "only preset filters are offered and matched against catalog tags");
            Check((bool)matchesTags.Invoke(null, new object[] { "Target", "VOICE" })!
                && (bool)matchesTags.Invoke(null, new object[] { "OtherTC", "conversion" })!
                && (bool)matchesTags.Invoke(null, new object[] { "Target", "multi" })!,
                "text search finds custom and preset catalog tags");
        }
        finally
        {
            replaceTags.Invoke(null, new object[] { Array.Empty<(string, string?)>() });
        }

        var selectUrls = catalogType.GetMethod("SelectArchiveUrls", instanceInternals)!;
        var main = "https://files.example/storage/coldish/file.7z";
        var cold = "https://files.example/storage/cold/file.7z";
        var thirdParty = "https://other.example/storage/cold/file.7z";
        var urls = (IEnumerable<string>)selectUrls.Invoke(catalog, new object[]
        {
            new[] { main, cold, thirdParty }, new HashSet<string> { "https://files.example/storage/cold" }
        })!;
        Check(urls.SequenceEqual(new[] { main, thirdParty }),
            "archive mirror preferences use the most specific base path and leave external URLs eligible");
        Check(!((IEnumerable<string>)selectUrls.Invoke(catalog, new object[]
        {
            new[] { cold }, new HashSet<string> { "https://files.example/storage/cold" }
        })!).Any(), "an archive with only a disabled URL has no download candidates");

        var validCatalogJson = File.ReadAllText(path);
        var damaged = JsonNode.Parse(validCatalogJson)!.AsObject();
        damaged["mods"]!.AsArray().Add(JsonNode.Parse(@"{""id"":""Target"",""version"":42}"));
        damaged["mods"]!.AsArray().Add(JsonNode.Parse(@"{""id"":""MissingIdentity"",""version"":""1.0.0""}"));
        damaged["mods"]!.AsArray().Add(JsonNode.Parse(@"{""id"":""MissingType"",""version"":""1.0.0""}"));
        damaged["data"]!.AsArray().Add(JsonNode.Parse(damaged["data"]![0]!.ToJsonString()));
        damaged["data"]!.AsArray().Add(JsonNode.Parse(@"{""id"":""MissingType""}"));
        damaged["data"]!.AsArray().Add(JsonNode.Parse(@"{""id"":""DLC"",""type"":""tc""}"));
        damaged["mods"]!.AsArray().Add(JsonNode.Parse(@"{""id"":""DLC"",""version"":""1.0.0""}"));
        damaged["dlcs"]![0]!["compatibility"]!.AsArray().Add("Target && nonsense");
        damaged["dlcs"]!.AsArray().Add(JsonNode.Parse(@"{""id"":""SampleDlc"",""version"":""2.0.0"",""compatibility"":[""Target &&""]}"));
        damaged["mirrors"]!.AsArray().Add(JsonNode.Parse(@"{""type"":""cold"",""url"":""file:///storage""}"));
        File.WriteAllText(path, damaged.ToJsonString());
        var recovered = Read(path);
        Check(Releases(recovered).Count == mods.Count && Dlcs(recovered).Count == dlcs.Count,
            "valid releases survive bad rows and the legacy DLC root stays out of the catalog list");
        Check(((System.Collections.ICollection)catalogType.GetProperty("Mirrors", instanceInternals)!.GetValue(recovered)!).Count == 3,
            "an invalid mirror preserves the usable mirror set");
        damaged.Remove("mirrors");
        File.WriteAllText(path, damaged.ToJsonString());
        Check(Releases(Read(path)).Count == mods.Count, "catalog browsing works when the mirror list is omitted");

        File.WriteAllText(path, @"{""mods"":[]}");
        try
        {
            Read(path);
            Check(false, "a legacy-shaped catalog must be rejected");
        }
        catch (JsonException)
        {
            Check(true, "a legacy-shaped catalog is rejected");
        }
        CheckCatalogMirrorRefresh(output, validCatalogJson);
        if (downloadedCatalog != null)
        {
            var live = Read(downloadedCatalog);
            Console.WriteLine($"Dev catalog contains {Releases(live).Count} mod and engine releases and {Dlcs(live).Count} DLC releases.");
            Check(Releases(live).Any(mod => mod.type == ModType.engine) && Dlcs(live).Count > 0,
                "the live Dev Nebula export loads through the V2 client parser");
        }
    }

    static void CheckCatalogMirrorRefresh(string output, string validCatalog)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        var refresh = typeof(Nebula).GetMethod("RefreshPublicCatalogAsync", flags)!;
        var catalogField = typeof(Nebula).GetField("catalog", flags)!;
        var settingsField = typeof(Nebula).GetField("settings", flags)!;
        var httpFactory = typeof(KnUtils).GetField("httpClientFactory", flags)!;
        var saved = new[] { catalogField.GetValue(null), settingsField.GetValue(null), httpFactory.GetValue(null) };
        var savedTasks = TaskViewModel.Instance;
        var path = Path.Combine(output, "cached-catalog.json");
        var temporary = Path.Combine(output, "candidate-catalog.json");
        var transfers = new List<string>();
        var primaryAvailable = true;
        var primaryValid = false;
        var secondaryAvailable = true;
        var secondaryProbe = "probe-validator";
        using var operation = new CancellationTokenSource();
        bool Refresh()
        {
            var task = (Task<bool>)refresh.Invoke(null, new object[] { path, temporary, "Test catalog", operation })!;
            Pump(task);
            return task.Result;
        }

        try
        {
            catalogField.SetValue(null, null);
            settingsField.SetValue(null, Activator.CreateInstance(settingsField.FieldType));
            _ = new TaskViewModel();
            httpFactory.SetValue(null, new CatalogHttpFactory(request =>
            {
                var host = request.RequestUri!.Host;
                var download = request.Headers.AcceptEncoding.Count > 0;
                if (download) transfers.Add(host);
                var primary = host == "fsnebula.org";
                if (primary ? !primaryAvailable : host != "cf.fsnebula.org" || !secondaryAvailable)
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                var etag = primary ? "new-catalog" : download ? "backup-catalog" : secondaryProbe;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Headers = { ETag = new EntityTagHeaderValue("\"" + etag + "\"") },
                    Content = new StringContent(primary && !primaryValid ? "{}" : validCatalog, Encoding.UTF8, "application/json")
                };
            }));

            Check(Refresh() && File.ReadAllText(path) == validCatalog
                && transfers.SequenceEqual(new[] { "fsnebula.org", "cf.fsnebula.org" }),
                "an invalid primary response falls back to a valid secondary catalog");
            secondaryProbe = "backup-catalog";
            primaryAvailable = false;
            Check(!Refresh() && transfers.Count == 2,
                "the secondary mirror's actual download ETag prevents transferring its unchanged catalog again");
            primaryAvailable = true;
            secondaryAvailable = false;
            Check(!Refresh() && File.ReadAllText(path) == validCatalog && catalogField.GetValue(null) != null,
                "a failed refresh retains the last good catalog");
            primaryValid = true;
            Check(Refresh() && transfers.Count == 4,
                "a failed catalog download does not mark its ETag as accepted");
        }
        finally
        {
            catalogField.SetValue(null, saved[0]);
            settingsField.SetValue(null, saved[1]);
            httpFactory.SetValue(null, saved[2]);
            typeof(TaskViewModel).GetProperty(nameof(TaskViewModel.Instance))!.SetValue(null, savedTasks);
        }
    }

    private sealed class CatalogHttpFactory : IHttpClientFactory
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> respond;
        internal CatalogHttpFactory(Func<HttpRequestMessage, HttpResponseMessage> respond) => this.respond = respond;
        public HttpClient CreateClient(string name) => new(new CatalogHttpHandler(respond));
    }

    private sealed class CatalogHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> respond;
        internal CatalogHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => this.respond = respond;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
