using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Knossos.NET.Classes.GitHub;

namespace Knossos.NET.Classes.VulkanDrivers;

public sealed record VulkanDriverRepository(string Name, string GitHubPath, string? Compatibility)
{
    public string Label => string.IsNullOrWhiteSpace(Compatibility) ? Name : $"{Name} ({Compatibility})";
}

public sealed record VulkanDriverReleaseZip(string ZipName, string DownloadUrl, string? Digest);

internal sealed record VulkanDriverRelease(int Id, string Name, IReadOnlyList<VulkanDriverReleaseZip> Zips);

internal static class VulkanDriverCatalog
{
    private const string RepositoryListUrl =
        "https://raw.githubusercontent.com/KnossosNET/KNet-General-Resources-Repo/refs/heads/main/vulkan-repos.json";

    public static async Task<IReadOnlyList<VulkanDriverRepository>> GetRepositoriesAsync(CancellationToken cancellationToken)
    {
        using var client = KnUtils.GetHttpClient();
        var json = await GetCatalogJsonAsync(client, RepositoryListUrl, cancellationToken).ConfigureAwait(false);
        var entries = JsonSerializer.Deserialize<RepositoryEntry[]>(json);
        if (entries == null)
            throw new InvalidDataException("The Vulkan driver repository list is invalid.");

        var repositories = new List<VulkanDriverRepository>();
        foreach (var entry in entries)
        {
            if (!TryGetGitHubUrl(entry.repo, out var uri))
                continue;
            var segments = uri.AbsolutePath.Trim('/').Split('/');
            if (segments.Length != 3 || segments[2] != "releases")
                continue;
            var path = segments[0] + "/" + segments[1];
            repositories.Add(new VulkanDriverRepository(entry.name ?? path, path, entry.compatibility));
        }
        return repositories.DistinctBy(repository => repository.GitHubPath, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static async Task<IReadOnlyList<VulkanDriverRelease>> GetReleasesAsync(
        VulkanDriverRepository repository, CancellationToken cancellationToken)
    {
        const int pageSize = 100;
        var releases = new List<GitHubRelease>();
        using var client = KnUtils.GetHttpClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Knossos.NET");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

        for (int page = 1; ; page++)
        {
            var url = $"https://api.github.com/repos/{repository.GitHubPath}/releases?per_page={pageSize}&page={page}";
            var json = await GetCatalogJsonAsync(client, url, cancellationToken).ConfigureAwait(false);
            var batch = JsonSerializer.Deserialize<GitHubRelease[]>(json)
                ?? throw new InvalidDataException("GitHub returned an invalid release list.");
            releases.AddRange(batch);
            if (batch.Length < pageSize)
                break;
        }

        var groups = new List<VulkanDriverRelease>();
        foreach (var release in releases.Where(release => !release.draft)
                     .OrderByDescending(release => ParseDate(release.published_at ?? release.created_at)))
        {
            var zips = new List<VulkanDriverReleaseZip>();
            foreach (var asset in release.assets ?? Array.Empty<GitHubReleaseAsset>())
            {
                if (asset.name is not { } name || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                    !TryGetGitHubUrl(asset.browser_download_url, out var uri))
                    continue;

                zips.Add(new VulkanDriverReleaseZip(name, uri.AbsoluteUri, asset.digest));
            }
            if (zips.Count > 0)
                groups.Add(new VulkanDriverRelease(release.id, release.name ?? release.tag_name ?? zips[0].ZipName, zips));
        }
        return groups;
    }

    public static async Task DownloadAsync(VulkanDriverReleaseZip zip, VulkanDriverStore store)
    {
        using var client = KnUtils.GetHttpClient();
        using var response = await client.GetAsync(zip.DownloadUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        await store.InstallAsync(stream, zip.ZipName, zip.DownloadUrl, zip.Digest).ConfigureAwait(false);
    }

    private static async Task<string> GetCatalogJsonAsync(HttpClient client, string url, CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                return await client.GetStringAsync(url, timeout.Token).ConfigureAwait(false);
            }
            catch (HttpRequestException ex) when (attempt == 0 &&
                (ex.StatusCode is not { } code || code == HttpStatusCode.RequestTimeout || (int)code >= 500))
            {
                // Retry connection errors and temporary server failures once.
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                if (attempt != 0)
                    throw new TimeoutException("The Vulkan driver catalog request timed out.");
            }
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
        }
    }

    private static DateTimeOffset ParseDate(string? value) =>
        DateTimeOffset.TryParse(value, out var date) ? date : DateTimeOffset.MinValue;

    private static bool TryGetGitHubUrl(string? value, out Uri uri)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var parsed) &&
            parsed.Scheme == Uri.UriSchemeHttps && parsed.Host == "github.com")
        {
            uri = parsed;
            return true;
        }
        uri = null!;
        return false;
    }

    private sealed class RepositoryEntry
    {
        public string? repo { get; set; }
        public string? name { get; set; }
        public string? compatibility { get; set; }
    }
}
