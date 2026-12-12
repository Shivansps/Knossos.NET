using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.VisualTree;
using Knossos.NET;
using Knossos.NET.ViewModels;
using Knossos.NET.Views;

static partial class Program
{
    static void InstalledSizeChecks(string output)
    {
        const long mib = 1024L * 1024, gib = mib * 1024;
        var core = Pkg("core", "required", Dep("retained-assets"));
        core.files![0].extractedsize = 64 * mib;
        var voices = Pkg("voices", "optional", Dep("voice-assets"));
        voices.files![0].extractedsize = 2 * gib;
        var music = Pkg("music", "optional");
        var release = Make("size-estimate", "1.0.0", core, voices, music);

        var local = Copy(release);
        local.installed = true;
        local.packages.RemoveAll(package => package.name != "core");
        var retained = Make("retained-assets", "1.0.0", Pkg("core", "required"));
        retained.packages[0].files![0].extractedsize = 128 * mib;
        var installedDependency = Copy(retained);
        installedDependency.installed = true;
        var pendingDependency = Make("voice-assets", "1.0.0", Pkg("core", "required"));
        pendingDependency.packages[0].files![0].extractedsize = 4 * gib;

        var catalog = new Catalog { CanDevelop = false };
        catalog.Available.AddRange(new[] { release, retained, pendingDependency });
        catalog.Installed.AddRange(new[] { local, installedDependency });
        using var owner = new ModPropertiesViewModel(local,
            menuPageEntry: ModPropertiesViewModel.MenuPageEntry.Versions, catalog: catalog);
        var model = owner.Versions;
        Pump(model.CurrentLoad);
        var view = new ModPropertiesView { DataContext = owner };
        var window = new Window { Content = view, Width = 1280, Height = 720 };
        window.Show();
        Pump();
        try
        {
            var versions = view.GetVisualDescendants().OfType<ModVersionsView>().Single();
            var value = versions.FindControl<TextBlock>("InstalledSizeValue")!;
            Color? ColorOfValue() => (value.Foreground as ISolidColorBrush)?.Color;
            var normalColor = ColorOfValue();
            Check(value.Text == KnUtils.FormatBytes(0), "installed packages contribute zero to a plan with no downloads");

            var selections = model.Root!.Packages;
            var musicSelection = selections.Single(package => package.Name == "music");
            musicSelection.IsSelected = true;
            Pump();
            Check(value.Text == "Unknow" && ColorOfValue() == Color.Parse("#FF8A8A"),
                "a download with no extracted sizes shows the unknown state in red");

            selections.Single(package => package.Name == "voices").IsSelected = true;
            Pump(model.CurrentLoad);
            var knownBytes = 6 * gib;
            Check(value.Text == KnUtils.FormatBytes(knownBytes) + " +" && ColorOfValue() == Color.Parse("#FFD477"),
                "a mixed plan includes the missing dependency's known size and shows the lower bound in yellow");
            using (var image = window.CaptureRenderedFrame())
                image?.Save(Path.Combine(output, "installed-size-partial.png"), PngBitmapEncoderOptions.Default);

            musicSelection.IsSelected = false;
            Pump();
            Check(value.Text == KnUtils.FormatBytes(knownBytes) && ColorOfValue() == normalColor,
                "a complete estimate uses the total and the standard text color");

            model.CleanReinstall = true;
            Pump();
            Check(value.Text == KnUtils.FormatBytes(knownBytes + 64 * mib),
                "reinstalling adds installed packages of the selected version, excluding installed dependencies");
        }
        finally
        {
            window.Close();
        }

        catalog.Installed.Remove(local);
        using var fresh = new ModPropertiesViewModel(release,
            menuPageEntry: ModPropertiesViewModel.MenuPageEntry.Versions, catalog: catalog);
        Pump(fresh.Versions.CurrentLoad);
        Check(fresh.Versions.InstalledSize == KnUtils.FormatBytes(64 * mib),
            "a fresh installation includes the new mod's selected packages and skips installed dependencies");
    }
}
