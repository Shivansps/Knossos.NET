using CommunityToolkit.Mvvm.ComponentModel;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Views;
using Knossos.NET.ViewModels.Templates.ModEditor;
using Knossos.NET.ViewModels.Templates.NebulaAccount;
using System;
using System.Linq;
using Avalonia.Threading;
using System.Globalization;
using System.Collections.Generic;

namespace Knossos.NET.ViewModels
{
    /// <summary>
    /// Develop Tab View Model
    /// </summary>
    public partial class DeveloperModsViewModel : ViewModelBase
    {
        private enum SortType { Default, Name, ModType, UpdateDate }

        public static DeveloperModsViewModel? Instance;
        private readonly List<Mod> projects = new();
        private bool updatingList;
        private bool scanningLibrary;

        internal string[] SortOptions { get; } = { "Folder", "Name", "Type", "Last updated" };
        internal string[] FilterOptions { get; } = { "All", "Mod", "TC", "Engine", "DLC" };

        [ObservableProperty]
        internal IReadOnlyList<Mod> visibleMods = Array.Empty<Mod>();
        [ObservableProperty]
        internal DevModEditorViewModel? modEditor;
        [ObservableProperty]
        internal NebulaLoginViewModel nebulaLoginVM = new();
        [ObservableProperty]
        internal DevToolManagerViewModel devToolManager = new();
        [ObservableProperty]
        internal string searchText = string.Empty;
        [ObservableProperty]
        internal int filterIndex;
        internal bool ToolsAvailable { get; } = !KnUtils.IsAndroid;
        internal bool HasVisibleMods => VisibleMods.Count > 0;
        internal bool HasEditor => ModEditor != null;

        [ObservableProperty]
        public string latestStable = string.Empty;
        [ObservableProperty]
        public string latestNightly = string.Empty;
        [ObservableProperty]
        public bool nightlyInstalled;
        [ObservableProperty]
        public bool stableInstalled;

        private int tabIndex;
        internal int TabIndex
        {
            get => tabIndex;
            set
            {
                if (!SetProperty(ref tabIndex, value)) return;
                if (value == 1 && ToolsAvailable) DevToolManager.LoadTools();
                if (value == 2) NebulaLoginVM.UpdateUI();
            }
        }

        private int sortSelectedIndex;
        internal int SortSelectedIndex
        {
            get => sortSelectedIndex;
            set
            {
                if (value < 0 || value >= SortOptions.Length || !SetProperty(ref sortSelectedIndex, value)) return;
                RefreshList();
                Knossos.globalSettings.devModSort = value;
                Knossos.globalSettings.Save(false);
            }
        }

        private Mod? selectedMod;
        internal Mod? SelectedMod
        {
            get => selectedMod;
            set
            {
                if (scanningLibrary || updatingList || value == null || !VisibleMods.Contains(value)) return;
                if (SetProperty(ref selectedMod, value)) OpenProject(value);
            }
        }

        public DeveloperModsViewModel()
        {
            Instance = this;
        }

        partial void OnSearchTextChanged(string value) => RefreshList();
        partial void OnFilterIndexChanged(int value) => RefreshList();
        partial void OnVisibleModsChanged(IReadOnlyList<Mod> value) => OnPropertyChanged(nameof(HasVisibleMods));
        partial void OnModEditorChanged(DevModEditorViewModel? value) => OnPropertyChanged(nameof(HasEditor));

        public void MaybeChangeSorting()
        {
            if (TabIndex == 0) SortSelectedIndex = Knossos.globalSettings.devModSort;
        }

        private void OpenProject(Mod project)
        {
            if (ModEditor?.ProjectId == project.id) return;

            var editor = new DevModEditorViewModel(project);
            SetEditor(editor);
        }

        private void SetEditor(DevModEditorViewModel? editor)
        {
            var previous = ModEditor;
            ModEditor = editor;
            previous?.Dispose();
        }

        private void RefreshList(int? replacementIndex = null)
        {
            var words = SearchText?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) ?? Array.Empty<string>();
            var filter = FilterIndex > 0 && FilterIndex < FilterOptions.Length ? FilterOptions[FilterIndex] : null;
            var matches = projects.Where(mod =>
                (filter == null || string.Equals(mod.type?.ToString(), filter, StringComparison.OrdinalIgnoreCase))
                && words.All(word => mod.title.Contains(word, StringComparison.CurrentCultureIgnoreCase)
                                  || mod.id.Contains(word, StringComparison.OrdinalIgnoreCase)));

            var ordered = (SortType)SortSelectedIndex switch
            {
                SortType.Name => matches.OrderBy(mod => mod.title, StringComparer.CurrentCultureIgnoreCase),
                SortType.ModType => matches.OrderBy(mod => mod.type?.ToString(), StringComparer.OrdinalIgnoreCase)
                                           .ThenBy(mod => mod.title, StringComparer.CurrentCultureIgnoreCase),
                SortType.UpdateDate => matches.OrderByDescending(mod =>
                    DateTime.TryParse(mod.lastUpdate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                        ? date : DateTime.MinValue).ThenBy(mod => mod.title, StringComparer.CurrentCultureIgnoreCase),
                _ => matches.OrderBy(mod => mod.folderName, StringComparer.CurrentCultureIgnoreCase)
            };

            updatingList = true;
            try
            {
                VisibleMods = ordered.ToArray();
                var selection = VisibleMods.FirstOrDefault(mod => mod.id == ModEditor?.ProjectId);
                if (selection == null && ModEditor == null && VisibleMods.Count > 0 && !scanningLibrary)
                {
                    selection = VisibleMods[Math.Clamp(replacementIndex ?? 0, 0, VisibleMods.Count - 1)];
                    OpenProject(selection);
                }

                selectedMod = selection;
                OnPropertyChanged(nameof(SelectedMod));
            }
            finally
            {
                updatingList = false;
            }
        }

        public void AddMod(Mod mod)
        {
            if (mod.modSource != ModSource.nebula) return;
            UpdateProject(mod.id, mod.type, mod);
        }

        public void RefreshProject(string modId, ModType? type)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => RefreshProject(modId, type));
                return;
            }
            if (projects.Any(mod => mod.id == modId)) UpdateProject(modId, type);
            ModEditor?.RefreshLocalTargets();
        }

        private void UpdateProject(string modId, ModType? type, Mod? added = null)
        {
            var index = projects.FindIndex(mod => mod.id == modId);
            var versions = DevModEditorViewModel.GetInstalledVersions(modId, type);
            if (added != null && versions.All(mod => mod.version != added.version))
            {
                versions.Add(added);
                versions.Sort(Mod.CompareVersion);
            }
            // Prefer published versions as the row representative, since DevEnv has no release date.
            var representative = versions.LastOrDefault(mod => mod.version != "999.0.0-DevEnv") ?? versions.LastOrDefault();
            var editor = ModEditor?.ProjectId == modId ? ModEditor : null;
            int? replacementIndex = null;

            if (representative == null)
            {
                if (index < 0) return;
                if (editor != null)
                {
                    replacementIndex = VisibleMods.ToList().FindIndex(mod => mod.id == modId);
                    SetEditor(null);
                }
                projects.RemoveAt(index);
                DevModEditorViewModel.ForgetVersion(modId);
            }
            else
            {
                if (index < 0) projects.Add(representative);
                else projects[index] = representative;
                editor?.RefreshVersions(versions);
            }

            RefreshList(replacementIndex);
        }

        public void UpdateVersionManager(string? modId = null)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => UpdateVersionManager(modId));
                return;
            }
            if (modId == null || ModEditor?.ProjectId == modId)
                ModEditor?.VersionsView?.RefreshVersionList();
        }

        public void UpdateListedFsoBuildVersionsInEditor()
        {
            if (Dispatcher.UIThread.CheckAccess())
                ModEditor?.UpdateFsoSettingsComboBox();
            else
                Dispatcher.UIThread.Post(UpdateListedFsoBuildVersionsInEditor);
        }

        public void ResetModEditor(string? modId = null)
        {
            var editor = ModEditor;
            if (editor != null && (modId == null || editor.ProjectId == modId))
                RefreshProject(editor.ProjectId, editor.ActiveVersion.type);
        }

        internal void ClearView()
        {
            projects.Clear();
            SetEditor(null);
            RefreshList();
        }

        internal void BeginLibraryScan() => scanningLibrary = true;

        internal void EndLibraryScan()
        {
            if (!scanningLibrary) return;
            scanningLibrary = false;
            RefreshList();
            ModEditor?.RefreshLaunchActions();
        }
        /* Buttons */

        /// <summary>
        /// Open Create Mod dialog
        /// </summary>
        internal async void CreateMod()
        {
            var dialog = new DevModCreateNewView();
            dialog.DataContext = new DevModCreateNewViewModel(dialog);
            await dialog.ShowDialog<DevModCreateNewView?>(MainWindow.instance);
        }

        public void UpdateBuildNames(string stableIn, string nightlyIn)
        {
            LatestStable = stableIn;
            LatestNightly = nightlyIn;
            UpdateBuildInstallButtons();
        }

        public void UpdateBuildInstallButtons(){
            if (LatestStable == "")
            {
                StableInstalled = true;
            }
            else 
            {
                var installed = Knossos.GetInstalledBuild("FSO", LatestStable);
                StableInstalled = (installed != null);
                if (StableInstalled)
                    LatestStable = "";
            }
            if (LatestNightly == "")
            {
                NightlyInstalled = true;
            }
            else 
            {
                var installed = Knossos.GetInstalledBuild("FSO", LatestNightly);
                NightlyInstalled = (installed != null);
                if (NightlyInstalled)
                    LatestNightly = "";
            }
        }

        public void InstallLatestNightly()
        {
            if (LatestNightly != ""){
                var nightly = new Mod();
                nightly.id = "FSO";
                nightly.version = LatestNightly;
                nightly.type = ModType.engine;
                nightly.stability = "nightly";

                MainViewModel.Instance!.FsoBuildsView!.RelayInstallBuild(nightly);

                var installed = Knossos.GetInstalledBuild("FSO", LatestNightly);
                if (installed != null){
                    LatestNightly = "";
                    UpdateBuildInstallButtons();
                }
            }
        }

        public void InstallLatestStable()
        {
            if (LatestStable != ""){
                var stable = new Mod();
                stable.id = "FSO";
                stable.version = LatestStable;
                stable.type = ModType.engine;
                stable.stability = "stable";

                MainViewModel.Instance!.FsoBuildsView!.RelayInstallBuild(stable);

                var installed = Knossos.GetInstalledBuild("FSO", LatestStable);
                if (installed != null){
                    LatestStable = "";
                    UpdateBuildInstallButtons();
                }
            }
        }

        internal async void OpenAddToolGuide()
        {
            try
            {
                var text = "If you want to add or update your tool to Knossos.NET tool section, you will need to make a PR in the tool repo: https://github.com/KnossosNET/Knet-Tool-Repo." +
                    "\nEditing the 'knet_tools.json' to add or modify your tool. The download must be in a direct-download storage (like a Github release), no google drive support." +
                    "\nIf you dont know how to do this, please create an 'issue' instead in that same repo, providing the tool data and download link." +
                    "\nIf you press continue you will be taken to the repo.";
                var resp = await MessageBox.Show(MainWindow.instance, text, "Adding tools to Knossos.NET", MessageBox.MessageBoxButtons.ContinueCancel);
                if (resp == MessageBox.MessageBoxResult.Continue)
                    KnUtils.OpenBrowserURL("https://github.com/KnossosNET/Knet-Tool-Repo");
            }
            catch(Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "DeveloperModsViewModel.OpenAddToolGuide", ex);
            }
        }
    }
}
