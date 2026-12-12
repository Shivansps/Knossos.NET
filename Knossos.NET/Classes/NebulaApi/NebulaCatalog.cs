using Knossos.NET.Classes.ModEditor;
using Knossos.NET.Classes.Mods;
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.Classes.NebulaApi
{
    internal sealed class NebulaCatalog
    {
        private sealed record Release(string id, string version, string? last_update, string? stability, string[]? compatibility);
        private sealed record Identity(string id, string? title, string? tile, string? parent, string? first_release,
            [property: JsonConverter(typeof(JsonStringEnumConverter))] ModType type, string? tags);
        private sealed record MirrorEntry(string url, string type);
        internal sealed record Mirror(Uri Address, string Type)
        {
            internal string BaseUrl => Address.AbsoluteUri.TrimEnd('/');

            internal bool Contains(Uri file)
            {
                if (!file.Scheme.Equals(Address.Scheme, StringComparison.OrdinalIgnoreCase)
                    || !file.IdnHost.Equals(Address.IdnHost, StringComparison.OrdinalIgnoreCase)
                    || file.Port != Address.Port) return false;
                var root = Address.AbsolutePath.TrimEnd('/');
                return file.AbsolutePath.Equals(root, StringComparison.Ordinal)
                    || file.AbsolutePath.StartsWith(root + "/", StringComparison.Ordinal);
            }
        }

        private readonly Dictionary<string, Identity> identities;
        private readonly Release[] releases;
        private readonly FrozenDictionary<string, Release[]> releasesById;
        private readonly Release[] dlcs;
        internal IReadOnlyList<Mirror> Mirrors { get; }

        private NebulaCatalog(JsonElement document)
        {
            var data = RequiredArray(document, "data");
            var mods = RequiredArray(document, "mods");
            var engines = RequiredArray(document, "engines");
            var dlcReleases = RequiredArray(document, "dlcs");

            identities = new Dictionary<string, Identity>(StringComparer.Ordinal);
            foreach (var row in data.EnumerateArray())
                if (ReadEntry<Identity>(row) is { } identity && row.TryGetProperty("type", out var type)
                    && type.ValueKind == JsonValueKind.String && KnUtils.IsSafePathComponent(identity.id)
                    && identity.type is ModType.mod or ModType.tc or ModType.engine or ModType.dlc)
                    identities.TryAdd(identity.id, identity);

            releases = ReadReleases(mods, ModType.mod, ModType.tc).Concat(ReadReleases(engines, ModType.engine)).ToArray();
            dlcs = ReadReleases(dlcReleases, ModType.dlc).ToArray();
            var releaseCount = mods.GetArrayLength() + engines.GetArrayLength() + dlcReleases.GetArrayLength();
            if (releaseCount > 0 && releases.Length + dlcs.Length == 0)
                throw new JsonException("The Nebula V2 catalog contains releases but none are valid.");

            releasesById = releases.GroupBy(release => release.id, StringComparer.Ordinal)
                .ToFrozenDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);

            var mirrors = new Dictionary<string, Mirror>(StringComparer.Ordinal);
            if (document.TryGetProperty("mirrors", out var mirrorRows) && mirrorRows.ValueKind == JsonValueKind.Array)
                foreach (var row in mirrorRows.EnumerateArray())
                    if (ReadEntry<MirrorEntry>(row) is { } entry && ReadMirror(entry) is { } mirror)
                        mirrors.TryAdd(mirror.BaseUrl, mirror);
            Mirrors = mirrors.Values.ToArray();

            var discarded = data.GetArrayLength() - identities.Count + releaseCount - releases.Length - dlcs.Length;
            if (mirrorRows.ValueKind == JsonValueKind.Array) discarded += mirrorRows.GetArrayLength() - Mirrors.Count;
            if (discarded > 0)
                Log.Add(Log.LogSeverity.Warning, nameof(NebulaCatalog), $"Skipped {discarded} invalid or duplicate catalog entries.");
            if (!Mirrors.Any(mirror => mirror.Type == "main"))
                Log.Add(Log.LogSeverity.Warning, nameof(NebulaCatalog), "No main mirrors in the catalog. Archive URLs still come from the release manifest.");
        }

        internal static async Task<NebulaCatalog> ReadAsync(string path, CancellationToken cancellationToken)
        {
            using var stream = File.OpenRead(path);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            return new NebulaCatalog(document.RootElement);
        }

        private static JsonElement RequiredArray(JsonElement document, string name) =>
            document.ValueKind == JsonValueKind.Object && document.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.Array ? value : throw new JsonException($"Missing catalog array '{name}'.");

        private static T? ReadEntry<T>(JsonElement row) where T : class
        {
            if (row.ValueKind != JsonValueKind.Object) return null;
            try { return row.Deserialize<T>(); }
            catch (JsonException) { return null; }
        }

        internal List<Mod> GetReleases(string? id = null)
        {
            var matches = id == null ? releases : releasesById.GetValueOrDefault(id, Array.Empty<Release>());
            return matches.Where(release => !DeveloperDlc.IsLegacyCatalogEntry(release.id, identities[release.id].parent))
                .Select(CreateMod).ToList();
        }

        internal List<Mod> GetDlcs() => dlcs.Select(CreateMod).ToList();

        internal IEnumerable<string> SelectArchiveUrls(IEnumerable<string> urls, IReadOnlySet<string> disabled)
        {
            foreach (var url in urls)
            {
                var mirror = Uri.TryCreate(url, UriKind.Absolute, out var address)
                    ? Mirrors.Where(candidate => candidate.Contains(address)).MaxBy(candidate => candidate.Address.AbsolutePath.Length)
                    : null;
                if (mirror == null || !disabled.Contains(mirror.BaseUrl)) yield return url;
            }
        }

        internal IEnumerable<(string Id, string? Tags)> GetModTags() => identities.Values
            .Where(identity => identity.type is ModType.mod or ModType.tc)
            .Select(identity => (identity.id, identity.tags));

        private IEnumerable<Release> ReadReleases(JsonElement entries, params ModType[] types)
        {
            var seen = new HashSet<(string Id, string Version)>();
            foreach (var row in entries.EnumerateArray())
            {
                if (ReadEntry<Release>(row) is not { } entry || !KnUtils.IsSafePathComponent(entry.id)
                    || !KnUtils.IsSafePathComponent(entry.version)
                    || !identities.TryGetValue(entry.id, out var identity) || !types.Contains(identity.type))
                    continue;
                var valid = entry;
                if (identity.type == ModType.dlc)
                {
                    if (entry.compatibility == null) continue;
                    var selectors = entry.compatibility.Select(DeveloperDlc.NormalizeCatalogSelector)
                        .OfType<string>().ToArray();
                    if (selectors.Length < entry.compatibility.Length)
                        Log.Add(Log.LogSeverity.Warning, nameof(NebulaCatalog),
                            $"Skipped {entry.compatibility.Length - selectors.Length} invalid DLC selectors for {entry.id} {entry.version}.");
                    if (selectors.Length == 0 && entry.compatibility.Length > 0) continue;
                    valid = entry with { compatibility = selectors };
                }
                if (seen.Add((valid.id, valid.version))) yield return valid;
            }
        }

        private Mod CreateMod(Release release)
        {
            var identity = identities[release.id];
            return new Mod
            {
                id = release.id,
                version = release.version,
                title = string.IsNullOrWhiteSpace(identity.title) ? identity.id : identity.title,
                tile = identity.tile,
                parent = identity.parent,
                type = identity.type,
                firstRelease = identity.first_release,
                lastUpdate = release.last_update,
                stability = release.stability,
                tags = identity.tags,
                CatalogCompatibility = release.compatibility?.ToArray()
            };
        }

        private static Mirror? ReadMirror(MirrorEntry entry)
        {
            if (entry == null || entry.type is not ("main" or "cold")
                || !Uri.TryCreate(entry.url, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https")
                || string.IsNullOrEmpty(address.Host) || address.UserInfo.Length != 0
                || address.Query.Length != 0 || address.Fragment.Length != 0)
                return null;
            return new Mirror(address, entry.type);
        }
    }
}
