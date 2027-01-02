using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Knossos.NET.Classes.Screenshots;

namespace Knossos.NET.Views.Screenshots;

public sealed class ScreenshotImage : Image
{
    public static readonly StyledProperty<ScreenshotFile?> ScreenshotProperty =
        AvaloniaProperty.Register<ScreenshotImage, ScreenshotFile?>(nameof(Screenshot));

    public static readonly StyledProperty<string?> StatusProperty =
        AvaloniaProperty.Register<ScreenshotImage, string?>(nameof(Status));

    public ScreenshotFile? Screenshot
    {
        get => GetValue(ScreenshotProperty);
        set => SetValue(ScreenshotProperty, value);
    }

    public string? Status => GetValue(StatusProperty);
    public int DecodeWidth { get; set; }

    private static readonly SemaphoreSlim decodeSlots = new(2);
    private CancellationTokenSource? request;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Reload();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Release();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ScreenshotProperty && this.IsAttachedToVisualTree())
            Reload();
    }

    private void Reload()
    {
        Release();
        if (Screenshot is { } screenshot)
            _ = LoadAsync(screenshot.Path, DecodeWidth);
    }

    private void Release()
    {
        request?.Cancel();
        var previous = Source as Bitmap;
        Source = null;
        previous?.Dispose();
        SetValue(StatusProperty, null);
    }

    private async Task LoadAsync(string path, int width)
    {
        using var current = new CancellationTokenSource();
        request = current;
        var token = current.Token;
        SetValue(StatusProperty, "Loading image…");
        try
        {
            var bitmap = await Task.Run(async () =>
            {
                await decodeSlots.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    token.ThrowIfCancellationRequested();
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    return width > 0 ? Bitmap.DecodeToWidth(stream, width) : new Bitmap(stream);
                }
                finally
                {
                    decodeSlots.Release();
                }
            }, token);

            if (token.IsCancellationRequested)
                bitmap.Dispose();
            else
            {
                Source = bitmap;
                SetValue(StatusProperty, null);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                Log.Add(Log.LogSeverity.Warning, nameof(ScreenshotImage), ex);
                SetValue(StatusProperty, "Couldn't load this image.");
            }
        }
        finally
        {
            if (request == current) request = null;
        }
    }
}
