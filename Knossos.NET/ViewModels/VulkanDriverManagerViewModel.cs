using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.VulkanDrivers;

namespace Knossos.NET.ViewModels;

public sealed class InstalledVulkanDriverRow
{
    internal InstalledVulkanDriverRow(InstalledVulkanDriver? driver, bool active)
    {
        Driver = driver;
        IsActive = active;
    }

    internal InstalledVulkanDriver? Driver { get; }
    public string Name => Driver?.Name ?? "System driver";
    public string? ZipName => Driver?.ZipName;
    public bool CanDelete => Driver != null;
    public bool IsActive { get; }
    public string ActivationLabel => IsActive ? "Active" : "Activate";
}

public sealed partial class VulkanDriverDownloadRow : ObservableObject
{
    public VulkanDriverDownloadRow(VulkanDriverReleaseZip zip) => Zip = zip;

    public VulkanDriverReleaseZip Zip { get; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DownloadLabel))]
    private bool isDownloaded;
    public string DownloadLabel => IsDownloaded ? "Downloaded" : "Download";
}

public sealed partial class VulkanDriverReleaseGroup : ObservableObject
{
    internal VulkanDriverReleaseGroup(VulkanDriverRelease release, bool expanded)
    {
        Id = release.Id;
        Name = release.Name;
        Files = release.Zips.Select(zip => new VulkanDriverDownloadRow(zip)).ToArray();
        isExpanded = expanded;
    }

    internal int Id { get; }
    public string Name { get; }
    public IReadOnlyList<VulkanDriverDownloadRow> Files { get; }
    [ObservableProperty] private bool isExpanded;
}

public partial class VulkanDriverManagerViewModel : ViewModelBase
{
    private readonly VulkanDriverStore? store = AndroidHelper.VulkanDrivers;
    private readonly Dictionary<string, IReadOnlyList<VulkanDriverReleaseGroup>> releaseCache = new(StringComparer.OrdinalIgnoreCase);
    private InstalledVulkanDriver? activePanVkDriver;
    private CancellationTokenSource? catalogRequest;
    private bool repositoriesLoaded;

    public bool SupportsCustomDrivers => store != null;
    public bool HasActivePanVk => activePanVkDriver != null;
    public int PanVkPresentModeIndex => activePanVkDriver?.PanVkCopyBack == true ? 1 : 0;
    public bool CanUseCatalog => !IsBusy && !IsCatalogLoading;

    [ObservableProperty] private bool isExpanded;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanUseCatalog))] private bool isBusy;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanUseCatalog))] private bool isCatalogLoading;
    [ObservableProperty] private string? status;
    [ObservableProperty] private string? catalogStatus = "Reload releases to browse drivers.";
    [ObservableProperty] private IReadOnlyList<InstalledVulkanDriverRow> installedDrivers =
        new[] { new InstalledVulkanDriverRow(null, active: true) };
    [ObservableProperty] private IReadOnlyList<VulkanDriverRepository> repositories = Array.Empty<VulkanDriverRepository>();
    [ObservableProperty] private VulkanDriverRepository? selectedRepository;
    [ObservableProperty] private IReadOnlyList<VulkanDriverReleaseGroup> availableReleases = Array.Empty<VulkanDriverReleaseGroup>();

    public Task LoadInstalledAsync() => RunAsync("Reading installed drivers…", RefreshInstalledAsync);

    public Task ImportAsync(IStorageProvider storage) => RunAsync("Importing driver…", async () =>
    {
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import a Vulkan driver ZIP",
            FileTypeFilter = new[]
            {
                new FilePickerFileType("ZIP archives")
                {
                    Patterns = new[] { "*.zip" },
                    MimeTypes = new[] { "application/zip", "application/x-zip-compressed" }
                }
            }
        });
        if (files.Count == 0)
            return;

        using var file = files[0];
        using var stream = await file.OpenReadAsync();
        await Task.Run(() => store!.InstallAsync(stream, file.Name));
        await RefreshInstalledAsync();
        Status = $"Installed {file.Name}.";
    });

    public Task ActivateAsync(InstalledVulkanDriverRow row) => RunAsync("Changing Vulkan driver…", async () =>
    {
        await Task.Run(() => store!.SetActive(row.Driver?.Id));
        await RefreshInstalledAsync();
        Status = $"{row.Name} will be used the next time FSO starts.";
    });

    public async Task SetPanVkCopyBackAsync(bool enabled)
    {
        if (activePanVkDriver is not { } driver || driver.PanVkCopyBack == enabled)
            return;

        await RunAsync("Changing PanVK mode…", async () =>
        {
            await Task.Run(() => store!.SetPanVkCopyBack(driver.Id, enabled));
            activePanVkDriver = driver with { PanVkCopyBack = enabled };
            Status = "The PanVK mode will apply the next time FSO starts.";
        });
        OnPropertyChanged(nameof(PanVkPresentModeIndex));
    }

    public Task DeleteAsync(InstalledVulkanDriverRow row) => row.Driver is not { } driver ? Task.CompletedTask :
        RunAsync("Deleting driver…", async () =>
        {
            await Task.Run(() => store!.Delete(driver.Id));
            await RefreshInstalledAsync();
            Status = $"Deleted {driver.Name}.";
        });

    partial void OnIsExpandedChanged(bool value)
    {
        if (value)
        {
            if (!repositoriesLoaded && (!IsBusy || Repositories.Count == 0))
                _ = RunCatalogRequestAsync("Loading driver repositories…", LoadRepositoriesAsync, RepositoryLoadError);
            return;
        }

        if (catalogRequest is { } request)
        {
            catalogRequest = null;
            request.Cancel();
            IsCatalogLoading = false;
            UpdateCatalogStatus();
        }
    }

    public Task ReloadReleasesAsync()
    {
        if (!CanUseCatalog)
            return Task.CompletedTask;

        VulkanDriverRepository? requested = null;
        return RunCatalogRequestAsync("Loading driver releases…", async cancellationToken =>
        {
            if (SelectedRepository == null)
                await LoadRepositoriesAsync(cancellationToken);
            requested = SelectedRepository;
            if (requested is not { } repository)
                return;

            CatalogStatus = $"Loading releases from {repository.Name}…";
            var releases = await VulkanDriverCatalog.GetReleasesAsync(repository, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            releaseCache.TryGetValue(repository.GitHubPath, out var previous);
            var expandedIds = previous?.Where(group => group.IsExpanded).Select(group => group.Id).ToHashSet();
            releaseCache[repository.GitHubPath] = releases.Select(release =>
                new VulkanDriverReleaseGroup(release, expandedIds?.Contains(release.Id) == true)).ToArray();
            UpdateAvailableReleases();
        }, () => requested is not { } repository ? RepositoryLoadError() :
            SelectedRepository?.GitHubPath == repository.GitHubPath && releaseCache.ContainsKey(repository.GitHubPath)
                ? "Could not refresh releases. Showing the last loaded list."
                : $"Could not load releases from {repository.Name}. Tap Reload releases to retry.");
    }

    public Task DownloadAsync(VulkanDriverDownloadRow row) => row.IsDownloaded || !CanUseCatalog ? Task.CompletedTask :
        RunAsync($"Downloading {row.Zip.ZipName}…", async () =>
        {
            await VulkanDriverCatalog.DownloadAsync(row.Zip, store!);
            await RefreshInstalledAsync();
            CatalogStatus = $"Installed {row.Zip.ZipName}.";
        }, catalog: true);

    partial void OnSelectedRepositoryChanged(VulkanDriverRepository? value)
    {
        UpdateAvailableReleases();
        if (!IsCatalogLoading)
            UpdateCatalogStatus();
    }

    private async Task RefreshInstalledAsync()
    {
        var (rows, active) = await Task.Run(() =>
        {
            var current = store!.GetActive();
            var installed = store.GetInstalled();
            var installedRows = new[] { new InstalledVulkanDriverRow(null, current == null) }
                .Concat(installed.Select(driver => new InstalledVulkanDriverRow(driver, current?.Id == driver.Id)))
                .ToArray();
            return (installedRows, current);
        });
        InstalledDrivers = rows;
        activePanVkDriver = active?.IsPanVk == true ? active : null;
        OnPropertyChanged(nameof(PanVkPresentModeIndex));
        OnPropertyChanged(nameof(HasActivePanVk));
        UpdateDownloadedFiles();
    }

    private async Task LoadRepositoriesAsync(CancellationToken cancellationToken)
    {
        if (Repositories.Count == 0)
        {
            var saved = await store!.ReadCachedRepositoriesAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            ApplyRepositories(saved);
        }
        var repositories = await VulkanDriverCatalog.GetRepositoriesAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        ApplyRepositories(repositories);
        repositoriesLoaded = true;
        await Task.Run(() => store!.CacheRepositories(repositories), cancellationToken);
    }

    private void ApplyRepositories(IReadOnlyList<VulkanDriverRepository> repositories)
    {
        if (Repositories.SequenceEqual(repositories))
            return;
        var previousPath = SelectedRepository?.GitHubPath;
        Repositories = repositories;
        SelectedRepository = repositories.FirstOrDefault(repo =>
            repo.GitHubPath.Equals(previousPath, StringComparison.OrdinalIgnoreCase)) ?? repositories.FirstOrDefault();
    }

    private string RepositoryLoadError() => Repositories.Count > 0
        ? "Could not refresh the repository list. Using saved repositories."
        : "Could not load repositories. Tap Reload releases to retry.";

    private void UpdateCatalogStatus()
    {
        CatalogStatus = SelectedRepository == null ? "No Vulkan driver repositories are available."
            : !releaseCache.ContainsKey(SelectedRepository.GitHubPath) ? "Reload releases to browse drivers."
            : AvailableReleases.Count == 0 ? "This repository has no ZIP assets." : null;
    }

    private void UpdateAvailableReleases()
    {
        AvailableReleases = SelectedRepository != null &&
            releaseCache.TryGetValue(SelectedRepository.GitHubPath, out var releases)
            ? releases : Array.Empty<VulkanDriverReleaseGroup>();
        UpdateDownloadedFiles();
    }

    private void UpdateDownloadedFiles()
    {
        var installedUrls = InstalledDrivers.Select(row => row.Driver?.DownloadUrl).OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        foreach (var file in AvailableReleases.SelectMany(release => release.Files))
            file.IsDownloaded = installedUrls.Contains(file.Zip.DownloadUrl);
    }

    private async Task RunCatalogRequestAsync(string progress, Func<CancellationToken, Task> operation, Func<string> failure)
    {
        if (store == null || catalogRequest != null)
            return;
        using var request = new CancellationTokenSource();
        catalogRequest = request;
        IsCatalogLoading = true;
        CatalogStatus = progress;
        try
        {
            await operation(request.Token);
            if (!request.IsCancellationRequested)
                UpdateCatalogStatus();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested)
            {
                Log.Add(Log.LogSeverity.Warning, nameof(VulkanDriverManagerViewModel), ex);
                CatalogStatus = failure();
            }
        }
        finally
        {
            if (ReferenceEquals(catalogRequest, request))
            {
                catalogRequest = null;
                IsCatalogLoading = false;
            }
        }
    }

    private async Task RunAsync(string progress, Func<Task> operation, bool catalog = false)
    {
        if (store == null || IsBusy)
            return;
        IsBusy = true;
        if (catalog)
            CatalogStatus = progress;
        else
            Status = progress;
        try
        {
            await operation();
        }
        catch (Exception ex)
        {
            Log.Add(Log.LogSeverity.Warning, nameof(VulkanDriverManagerViewModel), ex);
            if (catalog)
                CatalogStatus = ex.Message;
            else
                Status = ex.Message;
        }
        finally
        {
            IsBusy = false;
            if (Status == progress)
                Status = null;
            if (CatalogStatus == progress)
                CatalogStatus = null;
        }
    }
}
