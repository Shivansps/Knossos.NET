using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Knossos.NET.Classes.Mods;
using Knossos.NET.ViewModels;
using Knossos.NET.Views;
using System.Text;
using System.Text.Json;

static partial class Program
{
    static bool AnswerFsoQuery(string[] args)
    {
        if (args.Length > 0 && args[0] == "-parse_cmdline_only" && File.Exists("test-play-profile"))
        {
            var profile = File.ReadAllText("test-play-profile");
            File.WriteAllText("test-play-started.tmp", File.Exists(profile) ? File.ReadAllText(profile) : string.Empty);
            File.Move("test-play-started.tmp", "test-play-started");
            return true;
        }

        if (args.Length < 2 || (args[0] != "-get_flags" && args[0] != "-get_options")) return false;
        File.AppendAllLines("fso-queries.log", new[] { JsonSerializer.Serialize(args) });
        if (args[0] == "-get_flags")
        {
            if (File.Exists("flags-failure")) Console.WriteLine("Simulated engine diagnostics, not a flags response.");
            else
            {
                var caps = File.Exists("supports-options") ? new[] { "GetOptions" } : Array.Empty<string>();
                var bootstrap_version = File.Exists("supports-bootstrap") ? 1 : 0;
                Console.WriteLine(JsonSerializer.Serialize(new { caps, pref_path = Environment.CurrentDirectory, bootstrap_version },
                    new JsonSerializerOptions { WriteIndented = true }));
            }
            Environment.ExitCode = 1;
        }
        else if (!args.Contains("-get_options_no_gpu"))
        {
            Console.Error.WriteLine("The simulated driver failed.");
            Environment.ExitCode = 1;
        }
        else
        {
            var bootstrap = Array.IndexOf(args, "-bootstrap");
            if (bootstrap >= 0) File.Copy(args[bootstrap + 1], "captured-settings-bootstrap.json", overwrite: true);
            Console.WriteLine("Driver message {this line is not engine JSON}");
            Console.WriteLine(File.ReadAllText("fso-options.json"));
        }
        return true;
    }

    static void IngameSettingsChecks(string output)
    {
        var root = Path.Combine(output, "ingame");
        var mod = Make("test-mod", "1.2.3");
        mod.installed = true;
        mod.folderName = "test-mod-1.2.3-DevEnv";
        mod.fullPath = Path.Combine(root, mod.folderName) + Path.DirectorySeparatorChar;
        mod.modFlag = new() { mod.id };
        mod.cmdline = "-test_flag \"with spaces\"";
        mod.modSettings.customBuildId = "DirectExec";
        mod.modSettings.customBuildVersion = "99.99.99";
        mod.modSettings.customBuildExec = Path.Combine(AppContext.BaseDirectory,
            OperatingSystem.IsWindows() ? "ModProperties.Checks.exe" : "ModProperties.Checks");
        Directory.CreateDirectory(mod.fullPath);
        var inherited = Path.Combine(root, "fs2_open.ini");
        var settings = Path.Combine(root, "data", "test-mod_settings.ini");
        const string untouched = "# Preserve this comment\n[Graphics]\r\nUntouched=\"existing\"\r\n[Player]\nCallsign=José";
        var inheritedBytes = Encoding.Latin1.GetBytes("[Input]\r\nDeadZone=5 ; Réglage\r\n" + untouched);
        File.WriteAllBytes(inherited, inheritedBytes);
        var reply = new
        {
            version = 1,
            mod = mod.folderName,
            in_game_options = true,
            settings_file = settings,
            settings_inherited = true,
            options = new object[]
            {
                new { key = "Input.DeadZone", title = "Joystick Dead Zone", category = "Input", type = "range",
                    description = "How far you can move the joystick before the game responds. Increase the dead zone if the centered stick registers movement on its own.",
                    range = new { min = 0, max = 45, integer = true }, saved = 5, effective = 5, @default = 10, restart_needed = true },
                new { key = "Input.Device.Primary", title = "Input Device", category = "Input", type = "selection",
                    values = new[] { new { value = "default", display = "Default flight stick with throttle, pedals and additional controls from the system" }, new { value = "Stick#1;Pro", display = "Flight stick" } },
                    saved = "default", effective = "default", @default = "default" },
                new { key = "Input.Locked", title = "Locked by Flag", category = "Input", type = "range",
                    range = new { min = 0, max = 10, integer = true }, saved = 3, effective = 4, @default = 2,
                    overridden_by = "cmdline", override_reason = "-test_flag" },
                new { key = "Input.Sensitivity", title = "Sensitivity", category = "Input", type = "range",
                    range = new { min = 0, max = 3, integer = false }, saved = 0.5, effective = 0.5, @default = 0.5 },
            }
        };
        File.WriteAllText(Path.Combine(root, "fso-options.json"), JsonSerializer.Serialize(reply));
        var trace = Path.Combine(root, "fso-queries.log");

        using var model = new ModPropertiesViewModel(mod);
        var view = new ModPropertiesView { DataContext = model };
        var window = new Window { Width = 1280, Height = 760, Content = view };
        window.Show();
        Pump();
        var navigation = view.GetVisualDescendants().OfType<Button>().Single(button =>
            button.CommandParameter is ModPropertiesViewModel.MenuPageEntry.IngameSettings);
        navigation.Command!.Execute(navigation.CommandParameter);
        var page = (ModIngameSettingsViewModel)model.CurrentPage!;
        WaitForIngameSettings(page);
        Check(page.Message?.Contains("does not support configuring") == true && page.Message.Contains(mod.modSettings.customBuildExec),
            "Ingame Settings names the selected engine when the capability is missing");
        Check(JsonSerializer.Deserialize<string[]>(File.ReadAllLines(trace).Single())!.SequenceEqual(new[] { "-get_flags", "json_v2" }),
            "an unsupported engine only receives the flags v2 query");

        var failure = Path.Combine(root, "flags-failure");
        File.WriteAllText(failure, "");
        navigation.Command.Execute(navigation.CommandParameter);
        WaitForIngameSettings(page);
        Check(page.Message?.Contains("exit code 1") == true && !page.Message.Contains("Simulated engine diagnostics"),
            "a failed flags query shows a concise error and leaves engine output in the log");
        File.Delete(failure);

        File.WriteAllText(Path.Combine(root, "supports-options"), "");
        navigation.Command.Execute(navigation.CommandParameter);
        WaitForIngameSettings(page);
        Check(page.Groups.Single().Name == "Input" && !page.HasMessage, "valid flags v2 JSON with exit code 1 still loads the options");
        Check(view.GetVisualDescendants().OfType<TextBlock>().Any(text =>
            text.IsVisible && text.Text == "Close FreeSpace Open before changing these settings."),
            "the settings page shows the running-game notice inline");
        var group = page.Groups.Single();
        var expander = view.GetVisualDescendants().OfType<Expander>().Single(item => ReferenceEquals(item.DataContext, group));
        var wasExpanded = Knossos.NET.Knossos.globalSettings.expandedIngameSettingsCategories.Contains(group.Name);
        Check(expander.IsExpanded == wasExpanded, "the category starts collapsed unless an expanded preference was saved");
        expander.IsExpanded = true;
        Pump();
        Check(group.IsExpanded, "expanding a category updates its preference draft");
        var optionPanel = expander.GetVisualDescendants().OfType<IngameSettingsPanel>().Single();
        var cells = optionPanel.Children;
        Check(cells[0].Bounds.Top == cells[1].Bounds.Top && cells[1].Bounds.Left >= cells[0].Bounds.Right &&
            cells[2].Bounds.Top >= cells[0].Bounds.Bottom && cells[2].Bounds.Left == cells[0].Bounds.Left,
            "wide Ingame Settings lays out options left to right in two columns with aligned rows");
        var longChoiceControls = cells[1].GetVisualDescendants().OfType<Grid>().Single(grid => grid.Classes.Contains("settingControls"));
        Check(longChoiceControls.Bounds.Right <= cells[1].Bounds.Width &&
            longChoiceControls.Children.OfType<Button>().Single().Bounds.Right <= longChoiceControls.Bounds.Width,
            "a long selection fits in its column with the restore button");
        var options = group.Options;
        var range = options.Single(option => option.Title == "Joystick Dead Zone");
        var device = options.Single(option => option.Title == "Input Device");
        var locked = options.Single(option => option.Title == "Locked by Flag");
        var sensitivity = options.Single(option => option.Title == "Sensitivity");
        Check(range.Min == 0 && range.Max == 45 && range.Number == 5 && locked.Number == 4 && !locked.CanEdit && locked.Status == "Set by -test_flag",
            "the editor honors exported bounds, effective values and command-line locks");
        Check(range.Status == null, "restart metadata does not add a repeated notice to each option");
        var queries = File.ReadAllLines(trace).Select(json => JsonSerializer.Deserialize<string[]>(json)!).ToArray();
        Check(queries.Length == 5 && queries[3].Take(2).SequenceEqual(new[] { "-get_options", "json_v1" }) &&
            queries[3].Contains(mod.folderName) && queries[3].Contains("with spaces") && queries[4].Contains("-get_options_no_gpu"),
            "engine queries retain the mod folder and launch argument boundaries");

        var control = view.GetVisualDescendants().OfType<NumericUpDown>().Single(input => input.Value == 5);
        control.GetVisualDescendants().OfType<TextBox>().Single().Text = "24";
        Pump();
        Check(range.Number == 24, "the futuristic settings page binds its range control to the draft");
        device.SelectedChoice = device.Choices.Single(choice => choice.Display == "Flight stick");
        sensitivity.Number = 1;
        Check(!File.Exists(settings), "editing alone creates no INI");
        var preview = window.CaptureRenderedFrame();
        preview?.Save(Path.Combine(output, "ingame-settings.png"), PngBitmapEncoderOptions.Default);
        preview?.Dispose();
        window.Width = 920;
        Pump();
        Check(cells[0].Bounds.Left == cells[1].Bounds.Left && cells[1].Bounds.Top >= cells[0].Bounds.Bottom &&
            cells[0].Bounds.Width == optionPanel.Bounds.Width, "resizing to a medium window gives each option the full row");
        window.Width = 430;
        Pump();
        Check(longChoiceControls.Children.OfType<Button>().Single().Bounds.Top >= longChoiceControls.Children.OfType<Grid>().Single().Bounds.Bottom &&
            cells[0].Bounds.Left == cells[1].Bounds.Left && cells[1].Bounds.Top >= cells[0].Bounds.Bottom,
            "on a phone the options stay in one column and the restore button moves below the input");
        var compactPreview = window.CaptureRenderedFrame();
        compactPreview?.Save(Path.Combine(output, "ingame-settings-compact.png"), PngBitmapEncoderOptions.Default);
        compactPreview?.Dispose();
        locked.Number = 9;

        model.NavigateCommand.Execute(ModPropertiesViewModel.MenuPageEntry.Information);
        model.NavigateCommand.Execute(ModPropertiesViewModel.MenuPageEntry.IngameSettings);
        WaitForIngameSettings(page);
        Check(page.Groups.Single().IsExpanded, "returning to Ingame Settings restores the draft expansion state");
        page.Groups.Single().IsExpanded = wasExpanded;
        model.NavigateCommand.Execute(ModPropertiesViewModel.MenuPageEntry.Information);
        view.Close();
        Pump();
        var saved = Encoding.Latin1.GetString(File.ReadAllBytes(settings));
        Check(saved.Contains("DeadZone=24 ; Réglage\r\n") && saved.Contains("Device.Primary=\"Stick\\u00231\\u003bPro\"") &&
            saved.Contains("Sensitivity=1.0") && !saved.Contains("Locked=") && saved.EndsWith(untouched, StringComparison.Ordinal) &&
            File.ReadAllBytes(inherited).SequenceEqual(inheritedBytes),
            "close writes the edited JSON values and preserves inherited legacy bytes and line endings");
        window.Close();
        CheckFailedIngameSave(mod, settings);
        CheckIngameSaveBeforeLaunch(root, mod, settings);
        CheckReportedIngameProfile(root, mod, inherited: true);
        CheckReportedIngameProfile(root, mod, inherited: false);
        CheckLegacyIngameProfile(root, mod);
        CheckMultilibIngameProfile(output, root, mod);
    }

    static void CheckMultilibIngameProfile(string output, string root, Mod mod)
    {
        var otherLibrary = Directory.CreateDirectory(Path.Combine(output, "other ingame library")).FullName;
        var dependency = Make("ingame-multilib-dependency", "1.0.0");
        dependency.installed = true;
        dependency.fullPath = Directory.CreateDirectory(Path.Combine(otherLibrary, dependency.id)).FullName;
        Knossos.NET.Knossos.AddMod(dependency);
        mod.modFlag.Insert(0, dependency.id);
        var settings = Knossos.NET.Knossos.globalSettings;
        var libraries = settings.libraryPaths;
        settings.libraryPaths = new() { root, otherLibrary };
        try
        {
            using var model = new ModPropertiesViewModel(mod, menuPageEntry: ModPropertiesViewModel.MenuPageEntry.IngameSettings);
            var page = (ModIngameSettingsViewModel)model.CurrentPage!;
            WaitForIngameSettings(page);
            Check(page.Message?.Contains("does not report support for multiple libraries") == true,
                "in-game settings explains when an engine cannot read a cross-library mod");

            File.WriteAllText(Path.Combine(root, "supports-bootstrap"), "");
            model.NavigateCommand.Execute(ModPropertiesViewModel.MenuPageEntry.Information);
            model.NavigateCommand.Execute(ModPropertiesViewModel.MenuPageEntry.IngameSettings);
            WaitForIngameSettings(page);
            Check(page.Groups.Count > 0 && !page.HasMessage, "in-game settings can query a cross-library mod using bootstrap");
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "captured-settings-bootstrap.json")));
            Check(manifest.RootElement.GetProperty("mod_id").GetString() == mod.id &&
                manifest.RootElement.GetProperty("roots").EnumerateArray().Select(item => item.GetProperty("metadata").GetProperty("id").GetString())
                    .SequenceEqual(new[] { dependency.id, mod.id }), "the settings query uses the same root order and IDs as Play");

            var args = JsonSerializer.Deserialize<string[]>(File.ReadLines(Path.Combine(root, "fso-queries.log")).Last())!;
            var bootstrap = Array.IndexOf(args, "-bootstrap");
            Check(bootstrap >= 0 && !args.Contains("-mod") && !File.Exists(args[bootstrap + 1]),
                "the query cleans up its private manifest after FSO has read it");
        }
        finally
        {
            settings.libraryPaths = libraries;
            mod.modFlag.Remove(dependency.id);
        }
    }

    static void CheckIngameSaveBeforeLaunch(string root, Mod mod, string settings)
    {
        File.WriteAllText(Path.Combine(root, "test-play-profile"), settings);
        using var model = new ModPropertiesViewModel(mod, menuPageEntry: ModPropertiesViewModel.MenuPageEntry.IngameSettings);
        var page = (ModIngameSettingsViewModel)model.CurrentPage!;
        WaitForIngameSettings(page);
        page.Groups.Single().Options.Single(option => option.Title == "Joystick Dead Zone").Number = 31;
        model.NavigateCommand.Execute(ModPropertiesViewModel.MenuPageEntry.Information);

        var warn = Knossos.NET.Knossos.globalSettings.warnNewSettingsSystem;
        try
        {
            Knossos.NET.Knossos.globalSettings.warnNewSettingsSystem = false;
            model.Information.LaunchCommand.Execute("Release");
            var started = Path.Combine(root, "test-play-started");
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!File.Exists(started) && DateTime.UtcNow < deadline) Pump();
            Check(File.Exists(started) && File.ReadAllText(started).Contains("DeadZone=31"),
                "the game launched by Play sees the pending settings as soon as it starts");
        }
        finally { Knossos.NET.Knossos.globalSettings.warnNewSettingsSystem = warn; }
    }

    static void CheckFailedIngameSave(Mod mod, string settings)
    {
        var original = File.ReadAllText(settings);
        using var model = new ModPropertiesViewModel(mod, menuPageEntry: ModPropertiesViewModel.MenuPageEntry.IngameSettings);
        var view = new ModPropertiesView { DataContext = model };
        var owner = new Window();
        owner.Show();
        view.Show(owner);
        var window = (Window)TopLevel.GetTopLevel(view)!;
        var closed = false;
        view.Closed += (_, _) => closed = true;
        var page = (ModIngameSettingsViewModel)model.CurrentPage!;
        WaitForIngameSettings(page);
        var option = page.Groups.Single().Options.Single(item => item.Title == "Joystick Dead Zone");
        option.Number = 19;

        using (File.Open(settings, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            window.Close();
            Pump();
            Check(!closed && model.IsModalOpen && model.IsIngameSettingsSaveError, "a failed save keeps Mod Properties open and offers recovery");
            var keep = view.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Keep Editing"));
            Check(keep.IsVisible, "the save error shows a Keep Editing button");
            keep.Command!.Execute(null);
            Check(!model.IsModalOpen && option.Number == 19, "Keep Editing retains unsaved changes");

            view.Close();
            Pump();
            var discard = view.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Discard Changes and Close"));
            Check(discard.IsVisible && model.IsModalOpen, "a subsequent failed close offers to discard again");
            discard.Command!.Execute(null);
            Pump();
            Check(closed, "discarding unsaved settings closes Mod Properties even while the profile is locked");
        }

        Check(File.ReadAllText(settings) == original, "discarding the draft leaves the profile untouched");
        owner.Close();
    }

    static void CheckReportedIngameProfile(string root, Mod mod, bool inherited)
    {
        var folder = inherited ? "inherited-profile" : "fresh-profile";
        var preferences = Path.Combine(root, folder);
        Directory.CreateDirectory(preferences);
        var utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        const string seed = "[Input]\nDeadZone=7\n[Graphics]\nPreserved=true\nCallsign=José\n";
        File.WriteAllText(Path.Combine(preferences, "fs2_open.ini"), seed, utf8Bom);
        var advertisedPath = Path.Combine(folder, "data", "engine-picked.ini");
        var reply = new
        {
            version = 1, mod = mod.folderName, in_game_options = true,
            settings_file = advertisedPath, settings_inherited = inherited,
            options = new object[]
            {
                new { key = "Input.DeadZone", title = "Dead Zone", category = "Input", type = "range",
                    range = new { min = 0, max = 45, integer = true }, saved = 7, effective = 7, @default = 10 },
                new { key = "Input.Locked", title = "Locked", category = "Input", type = "range",
                    range = new { min = 0, max = 10, integer = true }, saved = 4, effective = 8, @default = 2,
                    overridden_by = "cmdline", override_reason = "-test_flag" },
                new { key = "Graphics.Hdr", title = "HDR", category = "Graphics", type = "range",
                    range = new { min = 0, max = 10, integer = true }, effective = 2, @default = 2,
                    requires = "vulkan", requires_support = "supported", requires_text = "Needs Vulkan" },
                new { key = "Graphics.Rtao", title = "RTAO", category = "Graphics", type = "range",
                    range = new { min = 0, max = 10, integer = true }, effective = 0, @default = 0,
                    requires = "raytracing", requires_support = "unsupported", requires_text = "Needs ray tracing" },
                new { key = "Graphics.Fsr", title = "FSR", category = "Graphics", type = "selection",
                    values = new[] { new { value = 0, display = "Off" } }, saved = 2, effective = 0, @default = 0,
                    requires = "fsr", requires_support = "unknown" },
                new { key = "Graphics.HdrPeak", title = "HDR Peak", category = "Graphics", type = "range",
                    range = new { min = 1, max = 10, integer = true }, effective = 5, @default = 5,
                    requires = "vulkan", requires_support = "unknown", requires_text = "Needs Vulkan" },
            }
        };
        File.WriteAllText(Path.Combine(root, "fso-options.json"), JsonSerializer.Serialize(reply));
        using var model = new ModPropertiesViewModel(mod, menuPageEntry: ModPropertiesViewModel.MenuPageEntry.IngameSettings);
        var view = new ModPropertiesView { DataContext = model };
        var page = (ModIngameSettingsViewModel)model.CurrentPage!;
        WaitForIngameSettings(page);
        var options = page.Groups.SelectMany(group => group.Options).ToDictionary(option => option.Title);
        Check(options["Dead Zone"].Number == 7 && options["Locked"].Number == 8 && !options["Locked"].CanEdit &&
            options["Locked"].SavedValueStatus == "Saved preference · 4", "the editor displays effective values and preserves the saved preference under an override");
        Check(options["HDR"].CanEdit && !options["RTAO"].CanEdit && !options["FSR"].CanEdit && options["HDR Peak"].CanEdit &&
            options["FSR"].Status?.Contains("could not be verified") == true, "requirement support controls editing and explains an unverified feature");

        options["Dead Zone"].Number = 15;
        view.Close();
        Pump();
        var profile = File.ReadAllBytes(Path.Combine(root, advertisedPath));
        if (inherited)
        {
            var expected = utf8Bom.GetPreamble().Concat(utf8Bom.GetBytes(seed.Replace("DeadZone=7", "DeadZone=15")));
            Check(profile.SequenceEqual(expected), "the inherited profile retains its UTF-8 BOM and updates the first section in place");
        }
        else
        {
            var text = Encoding.UTF8.GetString(profile);
            Check(text.Contains("DeadZone=15") && !text.Contains("Preserved=true"),
                "FSO's fresh profile contains only edited values");
        }
    }

    static void CheckLegacyIngameProfile(string root, Mod mod)
    {
        var reply = new
        {
            version = 1, mod = "legacy-profile-1.2.3-DevEnv", in_game_options = true,
            options = new[]
            {
                new { key = "Input.DeadZone", title = "Dead Zone", category = "Input", type = "range",
                    range = new { min = 0, max = 45, integer = true }, current = 5, @default = 10 }
            }
        };
        File.WriteAllText(Path.Combine(root, "fso-options.json"), JsonSerializer.Serialize(reply));
        using var model = new ModPropertiesViewModel(mod, menuPageEntry: ModPropertiesViewModel.MenuPageEntry.IngameSettings);
        var view = new ModPropertiesView { DataContext = model };
        var page = (ModIngameSettingsViewModel)model.CurrentPage!;
        WaitForIngameSettings(page);
        var option = page.Groups.Single().Options.Single();
        Check(option.Number == 5, "an older GetOptions reply can still supply the current value");
        option.Number = 18;
        view.Close();
        Pump();
        var profile = File.ReadAllText(Path.Combine(root, "data", "legacy-profile_settings.ini"));
        Check(profile.Contains("DeadZone=18") && profile.Contains("# Preserve this comment"),
            "an older GetOptions reply falls back to the mod profile name and inherited settings");
    }

    static void WaitForIngameSettings(ModIngameSettingsViewModel page)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (page.IsLoading && DateTime.UtcNow < deadline) Pump();
        Check(!page.IsLoading, "the in-game settings query completes");
        Pump();
    }
}
