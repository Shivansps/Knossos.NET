using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using Knossos.NET.ViewModels.Screenshots;
using Knossos.NET.Views.Screenshots;

partial class Program
{
    static void ScreenshotManagerChecks(string output)
    {
        var folder = Path.Combine(output, "screenshots");
        var empty = new ScreenshotManagerViewModel(folder);
        Pump(empty.LoadAsync(CancellationToken.None));
        Check(!empty.HasScreenshots && empty.GalleryStatus == "No screenshots yet." && !Directory.Exists(folder),
            "screenshot manager handles a missing folder without creating it");

        Directory.CreateDirectory(folder);
        var now = DateTime.UtcNow;
        for (var index = 0; index < 24; index++)
        {
            var path = Path.Combine(folder, $"capture {index:00}.PNG");
            using var input = AssetLoader.Open(new Uri("avares://Knossos.NET/Assets/general/screenshot.png"));
            using (var image = File.Create(path)) input.CopyTo(image);
            File.SetLastWriteTimeUtc(path, now.AddMinutes(index));
        }
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "ignored");
        File.WriteAllText(Path.Combine(folder, "broken.png"), "invalid image");
        File.SetLastWriteTimeUtc(Path.Combine(folder, "broken.png"), now.AddMinutes(-1));

        var model = new ScreenshotManagerViewModel(folder);
        Pump(model.LoadAsync(CancellationToken.None));
        Check(model.Screenshots.Count == 25 && model.SelectedScreenshot?.Name == "capture 23.PNG" &&
              model.Screenshots[^2].Name == "capture 00.PNG", "the gallery filters files and selects the latest capture by modification time");

        foreach (var width in new[] { 940, 300 })
        {
            model.SelectedScreenshot = model.Screenshots[0];
            var view = new ScreenshotManagerView { DataContext = model };
            var host = new Window { Content = view, Width = width, Height = 620 };
            host.Show();
            try
            {
                var list = view.FindControl<ListBox>("Thumbnails")!;
                var preview = view.FindControl<ScreenshotImage>("Preview")!;
                WaitForBrowser(() => preview.Source != null &&
                    list.GetVisualDescendants().OfType<ScreenshotImage>().Any(image => image.Source != null));
                var thumbnails = list.GetVisualDescendants().OfType<ScreenshotImage>().ToArray();
                var viewport = list.GetVisualDescendants().OfType<ScrollViewer>().Single();
                var previewPanel = preview.FindAncestorOfType<Border>()!;
                Check(preview.Source != null && thumbnails.Any(image => image.Source != null) &&
                      thumbnails.Length < model.Screenshots.Count, $"the preview and visible thumbnails load at {width}px");
                using var frame = host.CaptureRenderedFrame();
                frame?.Save(Path.Combine(output, $"screenshot-manager-{width}.png"), PngBitmapEncoderOptions.Default);
                Check(previewPanel.Bounds.Height > 300 && preview.Bounds.Width > 104 &&
                      list.Bounds.Width <= width && viewport.Extent.Width > viewport.Viewport.Width,
                    $"the preview and scrolling thumbnail strip fit at {width}px ({previewPanel.Bounds.Height}px preview panel, " +
                    $"{list.Bounds.Width}px strip, {viewport.Viewport.Width}px of {viewport.Extent.Width}px visible)");
                var horizontalBar = viewport.GetVisualDescendants().OfType<ScrollBar>()
                    .Single(bar => bar.Orientation == Orientation.Horizontal);
                var barTop = horizontalBar.TranslatePoint(new Point(), list)!.Value.Y;
                Check(horizontalBar.IsVisible && thumbnails.All(thumbnail =>
                        thumbnail.TranslatePoint(new Point(0, thumbnail.Bounds.Height), list)!.Value.Y + 4 <= barTop),
                    $"the horizontal scrollbar leaves space below the thumbnails at {width}px");

                list.SelectedIndex = model.Screenshots.Count - 1;
                WaitForBrowser(() => preview.Status == "Couldn't load this image.");
                Check(model.SelectedScreenshot?.Name == "broken.png" && preview.Source == null &&
                      preview.Status == "Couldn't load this image.", "selecting a damaged capture replaces the previous preview with an error");
                list.SelectedIndex = 0;
                WaitForBrowser(() => preview.Source != null);
                Check(preview.Source != null && preview.Status == null, "the viewer recovers when a valid capture is selected");
            }
            finally
            {
                host.Close();
                Pump();
            }
        }
    }
}
