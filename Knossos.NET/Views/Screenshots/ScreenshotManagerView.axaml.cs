using System;
using System.IO;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.ViewModels.Screenshots;

namespace Knossos.NET.Views.Screenshots;

public partial class ScreenshotManagerView : KnossosWindow
{
    private bool openingExternally;

    public ScreenshotManagerView()
    {
        AvaloniaXamlLoader.Load(this);
        Opened += LoadScreenshots;
    }

    private async void LoadScreenshots(object? sender, EventArgs e)
    {
        if (DataContext is not ScreenshotManagerViewModel model) return;
        using var cancellation = new CancellationTokenSource();
        void CancelLoad(object? sender, EventArgs args) => cancellation.Cancel();

        Closed += CancelLoad;
        try
        {
            await model.LoadAsync(cancellation.Token);
            if (!cancellation.IsCancellationRequested && model.HasScreenshots)
                this.FindControl<ListBox>("Thumbnails")?.Focus();
        }
        finally
        {
            Closed -= CancelLoad;
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }

    private void OnOpenFolder(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ScreenshotManagerViewModel { CanOpenFolder: true } model) return;
        try
        {
            Directory.CreateDirectory(model.Folder);
            KnUtils.OpenFolder(model.Folder);
        }
        catch (Exception ex)
        {
            Log.Add(Log.LogSeverity.Error, "ScreenshotManagerView.OnOpenFolder", ex);
            MessageBox.Notify(KnUtils.GetActiveWindow(), "Couldn't open the screenshots folder.", Title!);
        }
    }

    private async void OnOpenExternal(object? sender, RoutedEventArgs e)
    {
        if (openingExternally || DataContext is not ScreenshotManagerViewModel
            { CanOpenExternal: true, SelectedScreenshot: { } screenshot }) return;

        openingExternally = true;
        try
        {
            if (KnUtils.IsAndroid)
            {
                await AndroidHelper.ShareFileAsync(screenshot.Path, screenshot.MimeType, useShareSheet: true);
            }
            else if (TopLevel.GetTopLevel(this) is { } topLevel &&
                     !await topLevel.Launcher.LaunchFileInfoAsync(new FileInfo(screenshot.Path)))
            {
                throw new IOException($"Couldn't launch '{screenshot.Path}'.");
            }
        }
        catch (Exception ex)
        {
            Log.Add(Log.LogSeverity.Error, "ScreenshotManagerView.OnOpenExternal", ex);
            if (TopLevel.GetTopLevel(this) != null)
                MessageBox.Notify(KnUtils.GetActiveWindow(), $"Couldn't open or share {screenshot.Name}.", Title!);
        }
        finally
        {
            openingExternally = false;
        }
    }
}
