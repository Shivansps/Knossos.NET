using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Knossos.NET;
using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.NebulaApi;
using Knossos.NET.ViewModels;
using Knossos.NET.Views;
using Knossos.NET.ViewModels.Templates.ModEditor;
using Knossos.NET.Views.Templates.ModEditor;
using System.Reflection;
using System.Text.Json;
using Knet = Knossos.NET.Knossos;

static partial class Program
{
    static void DeveloperDlcChecks(string output)
    {
        const BindingFlags internals = BindingFlags.Static | BindingFlags.NonPublic;
        var settings = Knet.globalSettings;
        var libraries = settings.libraryPaths;
        settings.libraryPaths = new() { output };
        var helper = typeof(Mod).Assembly.GetType("Knossos.NET.Classes.ModEditor.DeveloperDlc")!;
        var dlc = (Mod)helper.GetMethod("Create", internals)!.Invoke(null,
            new object[] { output, "test-voices", "Test Voices", "1.0.0", "test-tc" })!;
        Check(dlc.type == ModType.dlc && dlc.devMode && dlc.isPrivate &&
              dlc.packages.Single() is { name: "core", status: "required", folder: "core" } &&
              Directory.Exists(Path.Combine(output, "dlc", "test-voices-1.0.0", "core", "data")),
            "creating a DLC creates one private core workspace under the library dlc folder");
        Pump((Task)typeof(Knet).GetMethod("FolderSearchRecursive", internals)!
            .Invoke(null, new object[] { output, true, 0 })!);
        var local = (List<Mod>)typeof(Knet).GetMethod("GetInstalledDlcs", internals)!
            .Invoke(null, new object[] { dlc.id })!;
        Check(local.Count == 1 && !Knet.GetInstalledModList(null).Any(mod => mod.id == dlc.id),
            "the library scan reloads local DLC without exposing it as a normal installed mod");
        dlc = local.Single();

        Mod Register(string id, string version, ModType type, string? parent)
        {
            var folder = id + "-" + version;
            var mod = new Mod
            {
                id = id, title = id, version = version, type = type, parent = parent, installed = true,
                fullPath = Directory.CreateDirectory(Path.Combine(output, folder)).FullName + Path.DirectorySeparatorChar,
                folderName = folder, modFlag = new() { id }
            };
            Knet.AddMod(mod);
            return mod;
        }

        var root = Register("test-tc", "1.0.0", ModType.tc, "test-tc");
        var targetOld = Register("test-missions", "1.0.0", ModType.mod, root.id);
        var target = Register(targetOld.id, "2.0.0", ModType.mod, root.id);
        var otherRoot = Register("other-tc", "1.0.0", ModType.tc, null);
        target.modSettings.customBuildId = "DirectExec";
        target.modSettings.customBuildVersion = "99.0.0";
        target.modSettings.customBuildExec = Environment.ProcessPath!;
        var dev = new DeveloperModsViewModel();
        dev.AddMod(dlc);
        var view = new DeveloperModsView { DataContext = dev, Margin = new Thickness(150, 46, 0, 0) };
        var host = new Window { Width = 1280, Height = 720, Content = view };
        host.DataTemplates.Add(new ViewLocator());
        host.Show();
        Pump();
        try
        {
            var editor = view.GetVisualDescendants().OfType<DevModEditorView>().Single();
            var filter = view.GetVisualDescendants().OfType<ComboBox>()
                .Single(box => AutomationProperties.GetName(box) == "Filter project type");
            filter.SelectedIndex = 4;
            Pump();
            Check(dev.VisibleMods.SequenceEqual(new[] { dlc }), "the DLC filter lists the local DLC project");
            Check(editor.GetVisualDescendants().OfType<Button>()
                      .Any(button => Equals(button.Content, "Upload to Dev Nebula") && button.IsEffectivelyVisible)
                && !editor.GetVisualDescendants().OfType<Button>()
                      .Any(button => Equals(button.Content, "Install locally") && button.IsEffectivelyVisible),
                "DLC Versions offers dev upload and omits remote install");
            editor.GetVisualDescendants().OfType<TabControl>().Single().SelectedIndex = 2;
            Pump();
            var packages = editor.GetVisualDescendants().OfType<DevDlcPackagesView>().Single();
            ComboBox Picker(string name) => packages.GetVisualDescendants().OfType<ComboBox>()
                .Single(box => AutomationProperties.GetName(box) == name);
            var compatible = Picker("Compatible target");
            var testTarget = Picker("Local test target");
            IEnumerable<DevDlcPackagesViewModel.TargetChoice> Choices(ComboBox box) =>
                box.Items.OfType<DevDlcPackagesViewModel.TargetChoice>();
            Check(Choices(testTarget).Select(option => option.Mod).ToHashSet().SetEquals(new[] { root, targetOld, target })
                && !Choices(testTarget).Any(option => option.Mod == otherRoot),
                "without selectors the target picker includes the parent and its installed mods only");
            compatible.SelectedItem = Choices(compatible).Single(option => option.Mod == target);
            packages.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Add target"))
                .Command!.Execute(null);
            Pump(Task.Delay(450));
            Check(Choices(testTarget).Select(option => option.Mod).ToHashSet().SetEquals(new[] { targetOld, target }) &&
                new Mod(dlc.fullPath, dlc.folderName).packages.Single().dependencies!.Single().id == target.id,
                "adding a compatible ID saves it in core and offers all installed versions of that ID for testing");
            testTarget.SelectedItem = Choices(testTarget).Single(option => option.Mod == target);
            Pump();
            var reopened = new Mod(dlc.fullPath, dlc.folderName);
            Check(reopened.modSettings.DlcTestTarget == target.id && reopened.modSettings.DlcTestTargetVersion == target.version
                && editor.GetVisualDescendants().OfType<Button>().Any(button => Equals(button.Content, "Play") && button.IsEffectivelyVisible),
                "the exact local test version is saved and Play uses its FSO build");
            var tile = editor.FindControl<Border>("ProjectTile")!;
            var pickerBottom = testTarget.TranslatePoint(new Point(0, testTarget.Bounds.Height), editor);
            Check(tile.Bounds.Width > tile.Bounds.Height && pickerBottom is { } bottom && bottom.Y < editor.Bounds.Height - 8,
                "the DLC tile stays landscape and the test selector fits at 1280x720");
            host.InvalidateVisual();
            Pump();
            using var preview = host.CaptureRenderedFrame();
            preview?.Save(Path.Combine(output, "developer-dlc-packages.png"), PngBitmapEncoderOptions.Default);

            editor.GetVisualDescendants().OfType<TabControl>().Single().SelectedIndex = 1;
            Pump();
            var details = editor.GetVisualDescendants().OfType<DevModDetailsView>().Single();
            var expectedTags = new[] { "missions", "voices", "music", "textures", "models", "weapons" };
            var modFilterLabels = Enum.GetNames<ModTags.Filters>().Select(tag => tag.Replace('_', ' '));
            var presetLabels = expectedTags.Concat(modFilterLabels).ToHashSet();
            var tagButtons = details.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.Content is string label && presetLabels.Contains(label))
                .ToArray();
            Check(tagButtons.Select(button => (string)button.Content!).SequenceEqual(expectedTags),
                "DLC Details offers the six DLC tag presets");
            var tags = details.GetVisualDescendants().OfType<TextBox>().Single(box =>
                AutomationProperties.GetName(box) == "Tags" && box.IsEffectivelyVisible);
            tags.Text = "Custom";
            tagButtons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            tagButtons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(Task.Delay(450));
            Check(tags.Text == "Custom, missions" && new Mod(dlc.fullPath, dlc.folderName).tags == tags.Text,
                "a DLC tag preset is appended once and saved to mod.json");
            var detailsTile = details.FindControl<Image>("TilePreview")!;
            Check(detailsTile.Bounds.Width == 168 && detailsTile.Bounds.Height == 112
                && detailsTile.Stretch == Avalonia.Media.Stretch.UniformToFill
                && detailsTile.Source is { } fallback && fallback.Size.Width < fallback.Size.Height,
                "DLC Details crops the existing portrait fallback into a 3:2 preview");
            details.GetVisualDescendants().OfType<ScrollViewer>().First().Offset = new Vector(0, 200);
            host.InvalidateVisual();
            Pump();
            using var detailsPreview = host.CaptureRenderedFrame();
            detailsPreview?.Save(Path.Combine(output, "developer-dlc-details.png"), PngBitmapEncoderOptions.Default);

            var resolveBuild = helper.GetMethod("ResolveTestBuild", internals)!;
            Check(((FsoBuild)resolveBuild.Invoke(null, new[] { dlc, target })!).directExec == target.modSettings.customBuildExec,
                "Mod Default inherits the target's executable");
            dlc.modSettings.customBuildId = "DirectExec";
            dlc.modSettings.customBuildVersion = "99.0.0";
            dlc.modSettings.customBuildExec = Path.Combine(output, "local-override.exe");
            Check(((FsoBuild)resolveBuild.Invoke(null, new[] { dlc, target })!).directExec == dlc.modSettings.customBuildExec,
                "a DLC editor build override takes precedence for its test launch");

            var serialize = typeof(Nebula).GetMethod("SerializeUploadMetadata", internals)!;
            dlc.tags = "voices, missions";
            dlc.tile = "uploaded-image-checksum";
            using var payload = JsonDocument.Parse((string)serialize.Invoke(null, new object[] { dlc, true })!);
            var doc = payload.RootElement;
            var selector = doc.GetProperty("packages")[0].GetProperty("dependencies")[0];
            Check(doc.GetProperty("type").GetString() == "dlc" && doc.GetProperty("tags").GetString() == dlc.tags
                && selector.GetProperty("id").GetString() == target.id && selector.EnumerateObject().Count() == 1
                && !doc.TryGetProperty("mod_flag", out _) && !doc.TryGetProperty("cmdline", out _)
                && !doc.TryGetProperty("banner", out _) && !doc.TryGetProperty("dlc_test_target", out _)
                && !doc.TryGetProperty("custom_build", out _),
                "the API V1 payload uses ID-only selectors and omits local launch settings");
            using var preflight = JsonDocument.Parse((string)serialize.Invoke(null, new object[] { dlc, false })!);
            Check(!preflight.RootElement.TryGetProperty("tile", out _) && doc.GetProperty("tile").GetString() == dlc.tile,
                "preflight omits the local tile and the release sends its uploaded checksum");

            editor.GetVisualDescendants().OfType<TabControl>().Single().SelectedIndex = 2;
            Pump();
            packages = editor.GetVisualDescendants().OfType<DevDlcPackagesView>().Single();
            testTarget = Picker("Local test target");
            ComboBox[] Comparisons(string name) => packages.GetVisualDescendants().OfType<ComboBox>()
                .Where(box => AutomationProperties.GetName(box) == name).ToArray();
            ComboBox[] Versions() => Comparisons("DLC target version");
            ComboBox[] Operators() => Comparisons("DLC version comparison");
            Check(Versions().Single().Items.OfType<string>().SequenceEqual(new[] { "Any", target.version, targetOld.version })
                && Equals(Versions()[0].SelectedItem, "Any") && Equals(Operators()[0].SelectedValue, "=="),
                "the version dropdown starts at Any and lists the target's installed versions");
            Versions()[0].SelectedItem = targetOld.version;
            Pump(Task.Delay(450));
            Check(Choices(testTarget).Single().Mod == targetOld
                && new Mod(dlc.fullPath, dlc.folderName).packages.Single().dependencies!.Single().version == "==1.0.0",
                "an exact requirement survives saving and filters the local test versions");
            Operators()[0].SelectedValue = ">=";
            Versions()[0].SelectedItem = target.version;
            packages.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Add comparison"))
                .Command!.Execute(null);
            Pump();
            Versions()[1].SelectedItem = target.version;
            Pump(Task.Delay(450));
            using var ranged = JsonDocument.Parse((string)serialize.Invoke(null, new object[] { dlc, false })!);
            Check(Choices(testTarget).Single().Mod == target
                && ranged.RootElement.GetProperty("packages")[0].GetProperty("dependencies")[0].GetProperty("version").GetString()
                    == ">=2.0.0 && <=2.0.0"
                && new Mod(dlc.fullPath, dlc.folderName).packages.Single().dependencies!.Single().version == ">=2.0.0 && <=2.0.0",
                "the dropdowns write a bounded requirement with && to mod.json and the V1 payload");
            var editorModel = (DevModEditorViewModel)editor.DataContext!;
            dlc.packages.Single().dependencies!.Single().version = ">=2.0.0 <3.0.0";
            packages.DataContext = new DevDlcPackagesViewModel(editorModel);
            Pump();
            Check(Operators().Select(box => box.SelectedValue).SequenceEqual(new object[] { ">=", "<" })
                && Versions().Select(box => box.SelectedItem).SequenceEqual(new object[] { target.version, "3.0.0" }),
                "opening an existing range restores both comparisons even when a bound is not installed");
            dlc.SaveJson();
            Check(new Mod(dlc.fullPath, dlc.folderName).packages.Single().dependencies!.Single().version == ">=2.0.0 && <3.0.0",
                "saving an existing range rewrites it with &&");
            Versions()[0].SelectedItem = "Any";
            Pump(Task.Delay(450));
            Check(Versions().Length == 1 && Choices(testTarget).Count() == 2
                && new Mod(dlc.fullPath, dlc.folderName).packages.Single().dependencies!.Single().version == null,
                "choosing Any clears extra comparisons and saves the legacy unrestricted form");

            dlc.packages.Single().dependencies!.Single().version = ">=2.0.0 typo";
            packages.DataContext = new DevDlcPackagesViewModel(editorModel);
            Pump();
            var validate = helper.GetMethod("ValidateForUpload", internals)!;
            Check(!Choices(testTarget).Any() && Equals(Versions()[0].SelectedItem, ">=2.0.0 typo")
                && validate.Invoke(null, new object[] { dlc }) is string reason && reason.Contains("Invalid version requirement"),
                "opening a malformed saved condition keeps it visible and blocks testing and upload");
            Versions()[0].SelectedItem = "Any";
            Pump(Task.Delay(450));

            var matcher = typeof(Mod).Assembly.GetType("Knossos.NET.Classes.ModEditor.DlcVersionConstraint")!
                .GetMethod("Matches", internals)!;
            bool Matches(string expression, string version) =>
                (bool)matcher.Invoke(null, new object[] { expression, version })!;
            Check(Matches(">1.0.0&&<=2.0.0", "2.0.0") && !Matches(">1.0.0 && <=2.0.0", "1.0.0")
                && Matches(">1.0.0 <=2.0.0", "2.0.0") && !Matches(">1.0.0 &&", "2.0.0")
                && !Matches(">1.0.0 <=2.0.0 && <3.0.0", "2.0.0")
                && Matches("~2.1.0", "2.1.2") && !Matches("~2.1.0", "2.2.0"),
                "DLC version comparisons respect strict and inclusive bounds and tilde semantics");
            Check(Matches("==2.0.0+first", "2.0.0+second") && !Matches(">=2.0.0", "2.0.0-rc.1")
                && Matches(">2.0.0-rc.2", "2.0.0-rc.10") && !Matches(">=2.0.0-01", "2.0.0"),
                "DLC matching follows SemVer prerelease and build-metadata precedence");
            CheckDlcBootstrap(output, dlc, target);
        }
        finally
        {
            host.Close();
            settings.libraryPaths = libraries;
        }
    }

    static void CheckDlcBootstrap(string output, Mod dlc, Mod target)
    {
        var assembly = typeof(Mod).Assembly;
        var launchType = assembly.GetType("Knossos.NET.Classes.Fso.FsoModLaunch")!;
        var launch = launchType.GetMethod("Create")!.Invoke(null, new object[] { target, new List<Mod>(), false })!;
        launch = launchType.GetMethod("WithDeveloperDlc", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(launch, new[] { target, dlc })!;
        var run = assembly.GetType("Knossos.NET.Classes.Fso.FsoBootstrap")!
            .GetMethod("RunDeveloperDlcAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        var workingFolder = (string)launchType.GetProperty("WorkingFolder")!.GetValue(launch)!;
        var report = Path.Combine(workingFolder, CapturedArgumentsFile);
        var flags = Path.Combine(workingFolder, FlagsResponseFile);
        var settings = Knet.globalSettings;
        var oldPrefix = settings.prefixCMD;
        try
        {
            settings.prefixCMD = $"dotnet \"{typeof(Program).Assembly.Location}\" {CaptureBootstrapLaunchOption}";
            var build = new FsoBuild(Environment.ProcessPath!);
            var confirmations = 0;
            Task<FsoResult> Start(bool allowLimited) => (Task<FsoResult>)run.Invoke(null, new object[]
            {
                build, FsoExecType.Release, "-window", target, launch,
                (Func<Task<bool>>)(() => { confirmations++; return Task.FromResult(allowLimited); })
            })!;

            File.WriteAllText(flags, JsonSerializer.Serialize(new { bootstrap_version = 1, pref_path = Path.Combine(output, "prefs") }));
            var result = Start(false);
            Pump(result);
            Pump(WaitForCapturedArgumentsAsync(report));
            var args = JsonSerializer.Deserialize<string[]>(File.ReadAllText(report))!;
            using var manifest = JsonDocument.Parse(File.ReadAllText(args[^1]));
            var roots = manifest.RootElement.GetProperty("roots");
            Check(result.Result.IsSuccess && confirmations == 0 && args[1] == "-bootstrap"
                && manifest.RootElement.GetProperty("mod_id").GetString() == target.id
                && roots[0].GetProperty("metadata").GetProperty("id").GetString() == dlc.id
                && roots[1].GetProperty("metadata").GetProperty("id").GetString() == target.id,
                "bootstrap launches with the target's primary ID and mounts the DLC first");

            File.Delete(report);
            File.WriteAllText(flags, "{}");
            Pump(Start(false));
            Check(confirmations == 1 && !File.Exists(report), "declining the limited mode does not start FSO");
            result = Start(true);
            Pump(result);
            Pump(WaitForCapturedArgumentsAsync(report));
            args = JsonSerializer.Deserialize<string[]>(File.ReadAllText(report))!;
            Check(result.Result.IsSuccess && confirmations == 2 && args[1] == "-mod"
                && args[2].Split(',').SequenceEqual(new[] { target.folderName, Path.GetRelativePath(workingFolder, Path.Combine(dlc.fullPath, "core")) }),
                "limited mode launches after confirmation with the target before the DLC");
        }
        finally
        {
            settings.prefixCMD = oldPrefix;
        }
    }
}
