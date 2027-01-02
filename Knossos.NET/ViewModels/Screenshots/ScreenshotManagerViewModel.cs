using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Knossos.NET.Classes.Screenshots;

namespace Knossos.NET.ViewModels.Screenshots;

public sealed partial class ScreenshotManagerViewModel : ViewModelBase
{
    internal string Folder { get; }
    public bool CanOpenFolder => !KnUtils.IsAndroid && !KnUtils.IsBrowser;
    public bool CanOpenExternal => !KnUtils.IsBrowser;
    public string ExternalAction => KnUtils.IsAndroid ? "Share" : "Open externally";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScreenshots))]
    private IReadOnlyList<ScreenshotFile> screenshots = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private ScreenshotFile? selectedScreenshot;

    [ObservableProperty]
    private string? galleryStatus = "Loading screenshots…";

    public bool HasScreenshots => Screenshots.Count > 0;
    public bool HasSelection => SelectedScreenshot != null;

    internal ScreenshotManagerViewModel(string folder) => Folder = folder;

    internal async Task LoadAsync(CancellationToken token)
    {
        try
        {
            var files = await Task.Run(() => ScreenshotFile.ReadFolder(Folder, token), token);
            token.ThrowIfCancellationRequested();
            Screenshots = files;
            SelectedScreenshot = files.Length > 0 ? files[0] : null;
            GalleryStatus = files.Length == 0 ? "No screenshots yet." : null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log.Add(Log.LogSeverity.Error, "ScreenshotManagerViewModel.LoadAsync", ex);
            GalleryStatus = "Couldn't read the screenshots folder.";
        }
    }
}
