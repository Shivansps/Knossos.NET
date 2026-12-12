using Avalonia;
using TheArtOfDev.HtmlRenderer.Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Knossos.NET;
using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.ModEditor;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Settings;
using Knossos.NET.ViewModels;
using Knossos.NET.Views;
using Knossos.NET.ViewModels.Templates.ModEditor;
using Knossos.NET.Views.Templates.ModEditor;
using System.Reflection;
using System.Text.Json;
using Knet = Knossos.NET.Knossos;

static partial class Program
{
    static void DeveloperEditorChecks(string output)
    {
        var originalMode = Knet.inPortableMode;
        var originalSettings = Knet.globalSettings;
        var portableMode = typeof(Knet).GetProperty(nameof(Knet.inPortableMode))!;
        var settingsPath = Path.Combine(KnUtils.KnetFolderPath!, "kn_portable", "KnossosNET", "settings.json");
        if (File.Exists(settingsPath)) throw new IOException("The editor check requires its own portable settings file.");
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        portableMode.SetValue(null, true);
        Knet.globalSettings = new GlobalSettings { portableFsoPreferences = true };
        try
        {
            DeveloperEditorChecksWithSettings(output, settingsPath);
            UploadArchiveSizeChecks(output);
            CheckLimitedDlcWarningPreference();
        }
        finally
        {
            Knet.globalSettings = originalSettings;
            portableMode.SetValue(null, originalMode);
            File.Delete(settingsPath);
        }
    }

    static void CheckLimitedDlcWarningPreference()
    {
        var actions = new List<(MessageBox.MessageBoxResult Result, bool IsCancel)>();
        Action<string, MessageBox.MessageBoxResult, bool, string?, double?> add =
            (_, result, isCancel, _, _) => actions.Add((result, isCancel));
        typeof(MessageBox).GetMethod("ButtonCreation", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, new object[] { add, MessageBox.MessageBoxButtons.ContinueCancelDontWarnAgain });
        Check(actions.SequenceEqual(new[]
        {
            (MessageBox.MessageBoxResult.Continue, false),
            (MessageBox.MessageBoxResult.Cancel, true),
            (MessageBox.MessageBoxResult.DontWarnAgain, false)
        }), "the limited DLC dialog offers continue, cancel and don't warn again");

        typeof(GlobalSettings).GetMethod("SuppressLimitedDlcTestWarning", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(Knet.globalSettings, null);
        var loaded = new GlobalSettings();
        loaded.Load();
        Check(!loaded.warnLimitedDlcTestMode && JsonSerializer.Deserialize<GlobalSettings>("{}")!.warnLimitedDlcTestMode,
            "the DLC warning preference survives reloading and defaults to enabled in older settings");

        var confirm = (Task<bool>)typeof(Knet).GetMethod("ConfirmLimitedDlcTestModeAsync", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, null)!;
        Pump(confirm);
        Check(confirm.Result, "suppressing the DLC warning permits a later limited launch without a dialog");
    }

    static void DeveloperEditorChecksWithSettings(string output, string settingsPath)
    {
        var dev = new DeveloperModsViewModel();
        void CallEditor(string method) => typeof(DeveloperModsViewModel)
            .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dev, null);

        Mod Add(string id, string title, string version, ModType type = ModType.mod)
        {
            var mod = Make(id, version, Pkg("Core", "required", Dep("editor-assets")));
            mod.title = title;
            mod.type = type;
            mod.devMode = true;
            mod.installed = true;
            mod.folderName = (id == "editor-roswell" ? "a-" : "b-") + id + "-" + version;
            mod.fullPath = Path.Combine(output, mod.folderName) + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(mod.fullPath);
            if (type == ModType.engine)
                Knet.AddBuild(new FsoBuild(mod));
            else
                Knet.AddMod(mod);
            dev.AddMod(mod);
            return mod;
        }

        var regularTool = new Tool { name = "AniBuilder32" };
        var favoriteTool = new Tool { name = "VP Viewer", isFavorite = true };
        Knet.AddTool(regularTool);
        Knet.AddTool(favoriteTool);
        CallEditor("BeginLibraryScan");
        var main = Add("editor-roswell", "Roswell Campaign", "1.0.0");
        Check(dev.ModEditor == null, "the first project waits while its local versions are being discovered");
        var first = Add("editor-assets", "Alliance Assets", "1.0.0", ModType.tc);
        Knet.globalSettings.devEditorVersions[first.id] = "9.9.9";
        var latest = Add(main.id, main.title, "2.0.0");
        var olderEngine = Add("editor-engine", "FSO Workshop Build", "24.0.0", ModType.engine);
        var engine = Add(olderEngine.id, olderEngine.title, "24.1.0", ModType.engine);
        void AddExecutable(Mod buildMod, FsoExecType type)
        {
            var name = type + ".exe";
            File.WriteAllText(Path.Combine(buildMod.fullPath, name), "");
            var build = Knet.GetInstalledBuild(buildMod.id, buildMod.version)!;
            build.executables.Add(new FsoFile(name, build.folderPath, type, FsoExecArch.other, FsoExecEnvironment.Unknown) { isValid = true });
        }

        AddExecutable(olderEngine, FsoExecType.Release);
        AddExecutable(engine, FsoExecType.Debug);
        main.modSettings.customBuildId = olderEngine.id;
        main.modSettings.customBuildVersion = olderEngine.version;
        latest.modSettings.customBuildId = engine.id;
        latest.modSettings.customBuildVersion = engine.version;
        CallEditor("EndLibraryScan");

        // Reserve the same width as the expanded app menu and space for the window chrome.
        var view = new DeveloperModsView { DataContext = dev, Margin = new Thickness(150, 46, 0, 0) };
        var window = new Window { Width = 1280, Height = 720, Content = view };
        window.DataTemplates.Add(new ViewLocator());
        window.Show();
        Pump();
        try
        {
            var projects = view.GetVisualDescendants().OfType<ListBox>()
                .Single(box => AutomationProperties.GetName(box) == "Projects");
            var search = view.GetVisualDescendants().OfType<TextBox>()
                .Single(box => AutomationProperties.GetName(box) == "Search projects");
            var filter = view.GetVisualDescendants().OfType<ComboBox>()
                .Single(box => AutomationProperties.GetName(box) == "Filter project type");
            var editor = dev.ModEditor!;
            var primaryTabs = view.GetVisualDescendants().OfType<TabControl>()
                .Single(tabs => tabs.Classes.Contains("primaryTabs"));
            var headers = primaryTabs.Items.OfType<TabItem>().ToArray();
            Check(headers.Length == 3 && headers.All(tab => tab.FontSize == 26 && tab.Bounds.Height >= 50)
                && headers.Sum(tab => tab.Bounds.Width) <= primaryTabs.Bounds.Width,
                "the large primary tabs fit the 1280x720 viewport");

            Check(editor.ActiveVersion == latest && projects.SelectedItem == latest
                && !Knet.globalSettings.devEditorVersions.ContainsKey(main.id),
                "the initial project selects its newest version without saving the default");
            var editorView = view.GetVisualDescendants().OfType<DevModEditorView>().Single();
            Button HeaderButton(string content) => editorView.GetVisualDescendants().OfType<Button>()
                .Single(button => Equals(button.Content, content));
            var play = HeaderButton("Play");
            var launchOptions = HeaderButton("Launch options");
            Check(!play.IsVisible && launchOptions.IsVisible, "a debug-only build hides Play and keeps Launch options");
            var launchFlyout = (Flyout)launchOptions.Flyout!;
            launchFlyout.ShowAt(launchOptions);
            Pump();
            Check(((StackPanel)launchFlyout.Content!).Children.OfType<Button>()
                .Where(button => button.IsVisible).Select(button => button.Content).SequenceEqual(new object[] { "Debug" }),
                "Launch options exposes only the executable types in the resolved build");
            launchFlyout.Hide();
            Pump();
            AddExecutable(engine, FsoExecType.Fred2);
            AddExecutable(engine, FsoExecType.Fred2Debug);
            dev.UpdateListedFsoBuildVersionsInEditor();
            launchFlyout.ShowAt(launchOptions);
            Pump();
            var actions = ((StackPanel)launchFlyout.Content!).Children.OfType<Button>()
                .Where(button => button.IsVisible).ToArray();
            Check(actions.Length == 3 && actions[0].Bounds.Width > 0 && actions[0].Bounds.Height > 0
                && actions.All(button => button.Bounds.Size == actions[0].Bounds.Size
                    && button.HorizontalContentAlignment == HorizontalAlignment.Center),
                "visible launch actions share the widest button size and center their labels");
            launchFlyout.Hide();
            Pump();
            CheckToolsFlyout(view.GetVisualDescendants().OfType<DevModEditorView>().Single(),
                favoriteTool, regularTool);
            search.Text = "roswell CAMPAIGN";
            Pump();
            Check(dev.VisibleMods.SequenceEqual(new[] { latest }) && dev.ModEditor == editor,
                "search matches multiple words case insensitively and keeps the session");
            filter.SelectedIndex = 2;
            Pump();
            Check(dev.VisibleMods.Count == 0 && projects.SelectedItem == null && dev.ModEditor == editor,
                "combined filters do not switch an active project hidden by the query");
            search.Text = "";
            Pump();
            Check(dev.VisibleMods.SequenceEqual(new[] { first }), "TC filter shows only total conversions");
            filter.SelectedIndex = 3;
            Pump();
            Check(dev.VisibleMods.SequenceEqual(new[] { engine }), "engine filter shows only engine projects");
            filter.SelectedIndex = 4;
            Pump();
            Check(dev.VisibleMods.Count == 0, "DLC filter is available before DLC projects can be installed");
            filter.SelectedIndex = 1;
            Pump();
            Check(dev.VisibleMods.SequenceEqual(new[] { latest }) && projects.SelectedItem == latest,
                "the Mod filter restores the active project selection");
            filter.SelectedIndex = 0;
            Pump();

            var versionList = view.GetVisualDescendants().OfType<ListBox>()
                .Single(box => AutomationProperties.GetName(box) == "Local versions");
            versionList.SelectedIndex = 0;
            Pump();
            Check(editor.ActiveVersion == main && play.IsVisible && !launchOptions.IsVisible,
                "selecting a version with a release-only build shows Play and hides the empty menu");
            var loadedSettings = new GlobalSettings();
            loadedSettings.Load();
            Check(loadedSettings.devEditorVersions.GetValueOrDefault(main.id) == main.version
                && File.Exists(settingsPath), "the developer version preference round-trips through settings.json");
            dev.AddMod(latest);
            Pump();
            Check(editor.GetModList().Count == 2 && editor.ActiveVersion == main,
                "registering the same version twice leaves one row and the active version intact");

            window.CaptureRenderedFrame()!.Save(Path.Combine(output, "editor-1280x720.png"), PngBitmapEncoderOptions.Default);
            TabControl EditorTabs() => view.GetVisualDescendants().OfType<DevModEditorView>().Single()
                .GetVisualDescendants().OfType<TabControl>().Single();
            Check(EditorTabs().Items.OfType<TabItem>().All(tab => tab.FontSize == 15),
                "editor sections use 15-point tabs");
            EditorTabs().SelectedIndex = 1;
            Pump();
            Check(view.GetVisualDescendants().OfType<DevModDetailsView>().Any(v => v.IsEffectivelyVisible),
                "Details opens for the active version in the desktop layout");
            var description = view.GetVisualDescendants().OfType<TextBox>().Single(box =>
                AutomationProperties.GetName(box) == "Description" && box.IsEffectivelyVisible);
            description.Text = "Autosaved developer description";
            Pump(Task.Delay(450));
            Check(editor.DetailsView?.ModDescription == description.Text, "description changes bind before the field loses focus");
            Mod ReadMetadata(Mod mod) => JsonSerializer.Deserialize<Mod>(
                File.ReadAllText(Path.Combine(mod.fullPath, "mod.json")))!;
            Check(ReadMetadata(main).description == description.Text && latest.description != description.Text,
                "editing a description saves just the active version");
            Check(ReadMetadata(main).tags == null, "editing other details leaves missing tags unspecified");
            var tags = view.GetVisualDescendants().OfType<TextBox>().Single(box =>
                AutomationProperties.GetName(box) == "Tags" && box.IsEffectivelyVisible);
            tags.Text = "Campaign, multiplayer";
            void PressTag(string filter) => view.GetVisualDescendants().OfType<Button>()
                .Single(button => Equals(button.Content, filter) && button.IsEffectivelyVisible)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PressTag("Multiplayer");
            PressTag("Asset Pack");
            PressTag("Asset Pack");
            Pump(Task.Delay(450));
            Check(tags.Text == "Campaign, multiplayer, Asset_Pack"
                && ReadMetadata(main).tags == tags.Text && ReadMetadata(latest).tags == tags.Text,
                "tag buttons append once and tags autosave across local versions of the mod");
            tags.Text = string.Empty;
            Pump(Task.Delay(450));
            Check(ReadMetadata(main).tags == string.Empty && ReadMetadata(latest).tags == string.Empty,
                "clearing tags preserves an explicit empty list for publication");
            if (KnUtils.IsWindows)
            {
                var metadataPath = Path.Combine(main.fullPath, "mod.json");
                using (var reader = new FileStream(metadataPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    description.Text = "Changed while the file is locked";
                    Pump(Task.Delay(450));
                    Check(editor.SaveFailed && ReadMetadata(main).description == "Autosaved developer description"
                        && !Directory.EnumerateFiles(main.fullPath, "mod.json.*.tmp").Any(),
                        "a failed atomic replacement leaves the previous mod.json intact");
                }
                description.Text = "Autosaved after retry";
                Pump(Task.Delay(450));
                Check(!editor.SaveFailed && ReadMetadata(main).description == description.Text,
                    "the next edit saves after a temporary write failure");
            }
            window.CaptureRenderedFrame()!.Save(Path.Combine(output, "editor-details-1280x720.png"), PngBitmapEncoderOptions.Default);
            EditorTabs().SelectedIndex = 2;
            Pump();
            Check(view.GetVisualDescendants().OfType<DevModPkgMgrView>().Any(v => v.IsEffectivelyVisible),
                "Packages opens on the compact desktop viewport");
            var packVp = view.GetVisualDescendants().OfType<CheckBox>()
                .Single(box => Equals(box.Content, "Pack as VP") && box.IsEffectivelyVisible);
            packVp.IsChecked = true;
            Pump(Task.Delay(450));
            Check(ReadMetadata(main).packages.Single().isVp, "changing a package option automatically saves mod.json");
            var addDependency = view.GetVisualDescendants().OfType<Button>()
                .Single(button => Equals(button.Content, "Add dependency") && button.IsEffectivelyVisible);
            addDependency.Command!.Execute(null);
            Pump();
            var newDependency = view.GetVisualDescendants().OfType<ComboBox>().Last(box =>
                AutomationProperties.GetName(box) == "Dependency mod" && box.IsEffectivelyVisible);
            newDependency.SelectedItem = newDependency.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, engine.id));
            Pump(Task.Delay(450));
            Check(ReadMetadata(main).packages.Single().dependencies!.Any(dep => dep.id == engine.id),
                "adding and choosing a dependency saves it without an explicit save");
            window.CaptureRenderedFrame()!.Save(Path.Combine(output, "editor-packages-1280x720.png"), PngBitmapEncoderOptions.Default);
            EditorTabs().SelectedIndex = 3;
            Pump();
            Check(view.GetVisualDescendants().OfType<DevModFsoSettingsView>().Any(v => v.IsEffectivelyVisible),
                "FSO Settings opens on the compact desktop viewport");
            var buildSelector = view.GetVisualDescendants().OfType<ComboBox>().Single(box =>
                box.IsEffectivelyVisible && box.Items.OfType<ComboBoxItem>().Any(item => item.Content is FsoBuild));
            buildSelector.SelectedItem = buildSelector.Items.OfType<ComboBoxItem>().Single(item =>
                item.Content is FsoBuild build && build.version == engine.version);
            Pump(Task.Delay(450));
            Check(!play.IsVisible && launchOptions.IsVisible &&
                JsonSerializer.Deserialize<ModSettings>(File.ReadAllText(Path.Combine(main.fullPath, "mod_settings.json")))!
                    .customBuildVersion == engine.version, "changing the FSO override saves it and updates the launch menu");
            var launchArguments = view.GetVisualDescendants().OfType<TextBox>().Single(box =>
                AutomationProperties.GetName(box) == "Launch arguments" && box.IsEffectivelyVisible);
            launchArguments.Text = "-window";
            EditorTabs().SelectedIndex = 4;
            Pump();
            Check(view.GetVisualDescendants().OfType<DevModMembersMgrView>().Any(v => v.IsEffectivelyVisible),
                "Members opens on the compact desktop viewport");
            EditorTabs().SelectedIndex = 2;
            window.Width = 1600;
            window.Height = 900;
            Pump();
            Check(view.Bounds.Width >= 1440, "the editor expands with the desktop window");
            window.CaptureRenderedFrame()!.Save(Path.Combine(output, "editor-1600x900.png"), PngBitmapEncoderOptions.Default);

            projects.SelectedItem = engine;
            Pump();
            Check(dev.ModEditor?.IsEngineBuild == true && dev.ModEditor != editor, "switching projects opens a distinct editor session");
            Check(ReadMetadata(main).cmdline == "-window", "launch arguments are saved when leaving the edited project");
            EditorTabs().SelectedIndex = 2;
            Pump();
            Check(view.GetVisualDescendants().OfType<DevBuildPkgMgrView>().Any(v => v.IsEffectivelyVisible),
                "engine projects open the engine package editor");
            Knet.RemoveBuild(Knet.GetInstalledBuild(engine.id, engine.version)!);
            Pump();
            Check(dev.ModEditor?.ActiveVersion == olderEngine && projects.SelectedItem == olderEngine,
                "removing the active version preserves the project and selects a remaining version");
            Knet.RemoveBuild(Knet.GetInstalledBuild(olderEngine.id, olderEngine.version)!);
            Pump();
            Check(dev.ModEditor != null && dev.ModEditor.ActiveVersion.id != engine.id
                && !dev.VisibleMods.Contains(engine), "removing the selected build opens an existing project");
            DeveloperDialogChecks(output, main, latest);
            CheckModdingToolDescriptions(output);
            projects.SelectedItem = first;
            Pump();
            Check(dev.ModEditor?.ActiveVersion == first && !Knet.globalSettings.devEditorVersions.ContainsKey(first.id),
                "opening a project with a missing stored version clears the preference and chooses its newest version");
            projects.SelectedItem = latest;
            Pump();
            Check(dev.ModEditor?.ActiveVersion == main, "reopening the project restores its saved developer version");
            Knet.RemoveMod(main);
            Pump();
            Check(dev.ModEditor?.ActiveVersion == latest && dev.ModEditor.GetModList().SequenceEqual(new[] { latest })
                && projects.SelectedItem == latest, "removing a regular mod version updates its editor without switching projects");
            Check(!JsonSerializer.Deserialize<GlobalSettings>(File.ReadAllText(settingsPath))!
                .devEditorVersions.ContainsKey(main.id), "removing the saved version clears it from settings.json");
            Knet.RemoveMod(main.id);
            Pump();
            Check(dev.ModEditor?.ActiveVersion == first && projects.SelectedItem == first,
                "removing all versions of the active mod selects the remaining project");
            CallEditor("ClearView");
            Pump();
            Check(dev.ModEditor == null && dev.VisibleMods.Count == 0 && projects.SelectedItem == null,
                "clearing the library clears the selection and editor");
        }
        finally
        {
            window.Close();
            Knet.RemoveTool(regularTool);
            Knet.RemoveTool(favoriteTool);
        }
    }

    static void CheckModdingToolDescriptions(string output)
    {
        var first = new DevToolManagerViewModel.ToolItem(new Tool
        {
            name = "ANIBuilder32", version = "1.0.0", lastUpdate = "2000-08-03",
            description = "Creates ANI files for the game."
        }, null);
        var second = new DevToolManagerViewModel.ToolItem(new Tool
        {
            name = "VP Viewer", version = "2.0.0", lastUpdate = "2026-08-10",
            description = "Opens VP archives and lists their contents."
        }, null);
        var model = new DevToolManagerViewModel();
        model.Tools.Add(first);
        model.Tools.Add(second);
        var view = new DevToolManagerView { DataContext = model };
        var host = new Window { Width = 850, Height = 450, Content = view };
        host.Show();
        Pump();
        try
        {
            var toggles = view.GetVisualDescendants().OfType<ToggleButton>().Where(button =>
                AutomationProperties.GetName(button) == "Tool description").ToArray();
            bool Shows(string text) => view.GetVisualDescendants().OfType<TextBlock>()
                .Any(label => label.IsEffectivelyVisible && label.Text == text);
            Check(toggles.Length == 2 && !Shows(first.Tool.description), "tool descriptions start collapsed");
            toggles[0].IsChecked = true;
            Pump();
            Check(Shows(first.Tool.description) && Shows("Last updated: 2000-08-03") && !Shows(second.Tool.description),
                "opening a tool description shows its own text and date inline");
            host.CaptureRenderedFrame()!.Save(Path.Combine(output, "modding-tools-description.png"), PngBitmapEncoderOptions.Default);
            toggles[0].IsChecked = false;
            Pump();
            Check(!Shows(first.Tool.description), "the chevron collapses the same tool description");
        }
        finally
        {
            host.Close();
        }
    }

    static void CheckToolsFlyout(DevModEditorView editor, Tool favorite, Tool regular)
    {
        var button = editor.FindControl<Button>("ToolsButton")!;
        var flyout = (Flyout)button.Flyout!;
        var contents = (StackPanel)flyout.Content!;
        var list = contents.Children.OfType<ListBox>().Single();
        var launch = contents.Children.OfType<Button>().Single();

        flyout.ShowAt(button);
        Pump();
        Check(list.Items.SequenceEqual(new[] { favorite, regular }) && list.SelectedItem == favorite,
            "Tools lists installed tools with favorites first");
        list.SelectedItem = regular;
        flyout.Hide();
        Pump();

        flyout.ShowAt(button);
        Pump();
        Check(list.GetVisualDescendants().OfType<TextBlock>().Any(label =>
            label.IsEffectivelyVisible && label.Text == favorite.name)
            && list.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                label.IsEffectivelyVisible && label.Text == regular.name),
            "reopening Tools renders both tool names");
        Check(list.SelectedItem == regular && launch.Command != null && launch.IsEffectivelyEnabled,
            "reopening Tools preserves the selection and its launch action");
        flyout.Hide();
        Pump();
    }

    static void DeveloperDialogChecks(string output, Mod main, Mod latest)
    {
        void Inspect(KnossosWindow dialog, string name, Action verify)
        {
            var window = new Window { Width = dialog.WindowWidth, Height = dialog.WindowHeight, Content = dialog };
            window.Show();
            Pump();
            try
            {
                verify();
                Check(dialog.GetVisualDescendants().OfType<ScrollViewer>()
                    .Where(view => view.IsEffectivelyVisible)
                    .All(view => view.Extent.Width <= view.Viewport.Width + 1),
                    $"{name} fits without horizontal scrolling");
                window.CaptureRenderedFrame()!.Save(Path.Combine(output, $"editor-{name}.png"), PngBitmapEncoderOptions.Default);
            }
            finally
            {
                window.Close();
            }
        }

        var create = new DevModCreateNewView();
        create.DataContext = new DevModCreateNewViewModel(create);
        Inspect(create, "new-mod", () =>
        {
            Check(create.GetVisualDescendants().OfType<TextBox>().Any(box =>
                box.IsEffectivelyVisible && AutomationProperties.GetName(box) == "Project name"),
                "New Mod shows the project form");
        });

        var descriptionModel = new DevModDescriptionEditorViewModel(new DevModDetailsViewModel(),
            "[b]Roswell Campaign[/b]\n\nFollow the Alliance patrol through the Vega system.");
        var description = new DevModDescriptionEditorView { DataContext = descriptionModel };
        description.BindTextBox();
        Inspect(description, "description", () =>
        {
            Check(descriptionModel.inputControl is { IsEffectivelyVisible: true, TextWrapping: Avalonia.Media.TextWrapping.Wrap }
                && description.GetVisualDescendants().OfType<HtmlPanel>().Any(preview =>
                    preview.IsEffectivelyVisible && preview.DesiredSize.Height > 0 &&
                    preview.Text?.Contains("Roswell Campaign", StringComparison.Ordinal) == true),
                "Description Editor displays a wrapped text field alongside the preview");
        });

        var upload = new DevModAdvancedUploadView
        {
            DataContext = new DevModAdvancedUploadViewModel
            {
                Title = "Advanced Nebula Upload",
                Loading = false,
                ModPackagesData = main.packages.Select(package =>
                    new DevModAdvancedUploadData(package, main, new List<Mod> { main, latest })).ToList()
            }
        };
        Inspect(upload, "advanced-upload", () =>
        {
            Check(upload.GetVisualDescendants().OfType<ComboBox>().Any(box =>
                box.IsEffectivelyVisible && AutomationProperties.GetName(box) == "Version for package hash"),
                "Advanced Upload displays the per-package hash version selector");
        });
    }
}
