using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.ModEditor;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Views;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.ViewModels.Templates.ModEditor
{
    public partial class DevModEditorViewModel : ViewModelBase, IDisposable
    {
        [ObservableProperty]
        public DevModVersionsViewModel? versionsView;
        [ObservableProperty]
        public object? pkgMgrView;
        [ObservableProperty]
        public DevModFsoSettingsViewModel? fsoSettingsView;
        [ObservableProperty]
        public DevModDetailsViewModel? detailsView;
        [ObservableProperty]
        public DevModMembersMgrViewModel? membersView;
        internal IReadOnlyList<Tool> ToolItems { get; }
        internal bool HasTools => ToolItems.Count > 0;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanOpenTool))]
        internal Tool? selectedTool;
        internal bool CanOpenTool => SelectedTool != null;
        internal bool ToolsAvailable { get; } = !KnUtils.IsAndroid;

        internal int tabIndex = 0;
        internal int TabIndex
        {
            get => tabIndex;
            set
            {
                if (value != tabIndex)
                {
                    this.SetProperty(ref tabIndex, value);
                    if (tabIndex == 4) //Members
                    {
                        if(MembersView != null)
                        {
                            MembersView.UpdateUI();
                        }
                    }
                }
            }
        }

        [ObservableProperty]
        public string name = string.Empty;
        [ObservableProperty]
        public string version = string.Empty;
        [ObservableProperty]
        public bool isEngineBuild = false;

        [ObservableProperty]
        internal Bitmap? modImage;

        private List<Mod> mods;
        public Mod ActiveVersion { get; private set; }
        internal string ProjectId { get; }
        internal bool IsDlc { get; }
        internal double TileWidth => IsDlc ? 128 : 64;
        internal double TileMaxHeight => IsDlc ? 86 : double.PositiveInfinity;
        internal bool IsDisposed { get; private set; }
        private readonly HashSet<Action> pendingEdits = new();
        private CancellationTokenSource? saveDelay;
        private bool metadataDirty;
        [ObservableProperty]
        internal bool saveFailed;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanPlay))]
        [NotifyPropertyChangedFor(nameof(CanDebug))]
        [NotifyPropertyChangedFor(nameof(CanOpenFred))]
        [NotifyPropertyChangedFor(nameof(CanOpenFredDebug))]
        [NotifyPropertyChangedFor(nameof(CanOpenQtFred))]
        [NotifyPropertyChangedFor(nameof(CanOpenQtFredDebug))]
        [NotifyPropertyChangedFor(nameof(HasLaunchOptions))]
        private HashSet<FsoExecType> availableExecutables = new();
        internal bool CanPlay => AvailableExecutables.Contains(FsoExecType.Release);
        internal bool CanDebug => AvailableExecutables.Contains(FsoExecType.Debug);
        internal bool CanOpenFred => AvailableExecutables.Contains(FsoExecType.Fred2);
        internal bool CanOpenFredDebug => AvailableExecutables.Contains(FsoExecType.Fred2Debug);
        internal bool CanOpenQtFred => AvailableExecutables.Contains(FsoExecType.QtFred);
        internal bool CanOpenQtFredDebug => AvailableExecutables.Contains(FsoExecType.QtFredDebug);
        internal bool HasLaunchOptions => CanDebug || CanOpenFred || CanOpenFredDebug || CanOpenQtFred || CanOpenQtFredDebug;

        public DevModEditorViewModel(Mod project)
        {
            ProjectId = project.id;
            IsEngineBuild = project.type == ModType.engine;
            IsDlc = project.type == ModType.dlc;
            mods = GetInstalledVersions(project.id, project.type);
            if (mods.Count == 0) mods.Add(project);
            ActiveVersion = GetPreferredVersion();

            ToolItems = ToolsAvailable ? LoadTools() : Array.Empty<Tool>();
            SelectedTool = ToolItems.FirstOrDefault();
            VersionsView = new DevModVersionsViewModel(this);
            LoadActiveVersion();
        }

        internal static List<Mod> GetInstalledVersions(string id, ModType? type)
        {
            var installed = type switch
            {
                ModType.engine => Knossos.GetInstalledBuildsList(id).Select(build => build.modData).OfType<Mod>(),
                ModType.dlc => Knossos.GetInstalledDlcs(id),
                _ => Knossos.GetInstalledModList(id)
            };
            var versions = installed.Where(mod => mod.modSource == ModSource.nebula)
                                    .DistinctBy(mod => mod.version).ToList();
            versions.Sort(Mod.CompareVersion);
            return versions;
        }

        public IReadOnlyList<Mod> GetModList() => mods;

        internal void ApplyProjectTags(string tags)
        {
            ActiveVersion.tags = tags;
            var saved = true;
            foreach (var version in mods.Where(version => !ReferenceEquals(version, ActiveVersion) && version.tags != tags))
            {
                var previous = version.tags;
                version.tags = tags;
                if (!version.TrySaveJson())
                {
                    version.tags = previous;
                    saved = false;
                }
            }
            if (!saved) throw new IOException("Could not save tags to every local version of " + ProjectId);
        }

        private Mod GetPreferredVersion()
        {
            if (Knossos.globalSettings.GetDeveloperVersion(ProjectId) is { } version)
            {
                var match = mods.FirstOrDefault(mod => mod.version == version);
                if (match != null) return match;
                ForgetVersion(ProjectId);
            }
            return mods[^1];
        }

        internal static void ForgetVersion(string projectId) => Knossos.globalSettings.SetDeveloperVersion(projectId, null);

        internal void RefreshVersions(List<Mod> versions)
        {
            mods = versions;
            var active = versions.FirstOrDefault(mod => mod.version == ActiveVersion.version) ?? GetPreferredVersion();
            if (ReferenceEquals(active, ActiveVersion))
                VersionsView?.RefreshVersionList();
            else
                SetActiveVersion(active);
        }

        public void ChangeActiveVersion(Mod mod)
        {
            if (IsDisposed || ReferenceEquals(mod, ActiveVersion) || !mods.Contains(mod)) return;
            SetActiveVersion(mod);
            Knossos.globalSettings.SetDeveloperVersion(ProjectId, mod.version);
        }

        private void SetActiveVersion(Mod mod)
        {
            FlushEdits();
            pendingEdits.Clear();
            metadataDirty = false;
            SaveFailed = false;
            ActiveVersion = mod;
            LoadActiveVersion();
            VersionsView?.RefreshVersionList();
        }

        internal async Task DeleteVersion(Mod target)
        {
            if (IsDisposed || !mods.Contains(target)) return;
            FlushEdits();
            if (IsEngineBuild)
            {
                var build = Knossos.GetInstalledBuild(target.id, target.version);
                if (build != null && FsoBuildsViewModel.Instance is { } builds)
                    await builds.DeleteBuild(build, null);
            }
            else
            {
                Knossos.RemoveMod(target);
            }
        }

        public async Task DeleteAllVersions()
        {
            FlushEdits();
            if (IsEngineBuild && FsoBuildsViewModel.Instance is { } builds)
            {
                foreach (var build in Knossos.GetInstalledBuildsList(ProjectId))
                    await builds.DeleteBuild(build, null, false);
                MainViewModel.Instance?.RunModStatusChecks();
            }
            else if (!IsEngineBuild)
            {
                Knossos.RemoveMod(ProjectId, IsDlc ? ModType.dlc : ModType.mod);
            }
        }

        internal void RefreshHeader()
        {
            var mod = ActiveVersion;
            Name = mod.title;
            Version = mod.version;

            Bitmap? image = null;
            try
            {
                if (!string.IsNullOrEmpty(mod.tile) && File.Exists(Path.Combine(mod.fullPath, mod.tile)))
                    image = new Bitmap(Path.Combine(mod.fullPath, mod.tile));
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Warning, "DevModEditorViewModel.RefreshHeader()", ex);
            }

            image ??= new Bitmap(AssetLoader.Open(new Uri("avares://Knossos.NET/Assets/general/NebulaDefault.png")));
            var previous = ModImage;
            ModImage = image;
            previous?.Dispose();
        }

        private void LoadActiveVersion()
        {
            RefreshHeader();
            if (IsEngineBuild)
            {
                PkgMgrView = new DevBuildPkgMgrViewModel(this);
            }
            else
            {
                PkgMgrView = IsDlc ? new DevDlcPackagesViewModel(this) : new DevModPkgMgrViewModel(this);
                FsoSettingsView = new DevModFsoSettingsViewModel(this);
            }
            DetailsView = new DevModDetailsViewModel(this);
            if (MembersView == null)
                MembersView = new DevModMembersMgrViewModel(this);
            RefreshLaunchActions();
        }

        public void Dispose()
        {
            FlushEdits();
            IsDisposed = true;
            var image = ModImage;
            ModImage = null;
            image?.Dispose();
        }

        internal void RefreshLaunchActions()
        {
            AvailableExecutables = IsEngineBuild ? new() : IsDlc
                ? Mod.GetAvailableExecutables(DeveloperDlc.ResolveTestBuild(ActiveVersion, (PkgMgrView as DevDlcPackagesViewModel)?.TestTarget))
                : ActiveVersion.GetAvailableExecutables();
        }

        internal void RefreshLocalTargets()
        {
            (PkgMgrView as DevDlcPackagesViewModel)?.RefreshTargets();
            RefreshLaunchActions();
        }

        internal void QueueMetadataSave(Mod version, Action apply)
        {
            if (IsDisposed || !ReferenceEquals(version, ActiveVersion)) return;
            pendingEdits.Add(apply);
            CancelSaveDelay();
            saveDelay = new CancellationTokenSource();
            _ = SaveAfterDelayAsync(saveDelay.Token);
        }

        private async Task SaveAfterDelayAsync(CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(350, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (!cancellationToken.IsCancellationRequested) FlushEdits();
            });
        }

        private void CancelSaveDelay()
        {
            saveDelay?.Cancel();
            saveDelay?.Dispose();
            saveDelay = null;
        }

        internal void FlushEdits()
        {
            CancelSaveDelay();
            if (pendingEdits.Count == 0 && !metadataDirty) return;
            if (!Directory.Exists(ActiveVersion.fullPath))
            {
                pendingEdits.Clear();
                metadataDirty = false;
                return;
            }

            var edits = pendingEdits.ToArray();
            pendingEdits.Clear();
            var oldTitle = ActiveVersion.title;
            var oldTile = ActiveVersion.tile;
            foreach (var apply in edits)
            {
                try
                {
                    apply();
                }
                catch (Exception ex)
                {
                    pendingEdits.Add(apply);
                    Log.Add(Log.LogSeverity.Error, nameof(FlushEdits), ex);
                }
            }
            metadataDirty = !ActiveVersion.TrySaveJson();
            SaveFailed = metadataDirty || pendingEdits.Count > 0;
            RefreshLaunchActions();
            if (oldTitle != ActiveVersion.title || oldTile != ActiveVersion.tile)
            {
                RefreshHeader();
                DeveloperModsViewModel.Instance?.RefreshProject(ProjectId, ActiveVersion.type);
            }
        }
        /* Button Commands */
        internal async void PlayMod(object type)
        {
            try
            {
                FlushEdits();
                RefreshLaunchActions();
                var executable = (string)type switch
                {
                    "release" => FsoExecType.Release,
                    "fred2" => FsoExecType.Fred2,
                    "qtfred" => FsoExecType.QtFred,
                    "qtfreddebug" => FsoExecType.QtFredDebug,
                    "debug" => FsoExecType.Debug,
                    "fred2debug" => FsoExecType.Fred2Debug,
                    _ => FsoExecType.Unknown
                };
                if (IsDlc && PkgMgrView is DevDlcPackagesViewModel { TestTarget: { } target })
                    await Knossos.PlayDeveloperDlcAsync(ActiveVersion, target, executable);
                else if (!IsDlc && AvailableExecutables.Contains(executable))
                    Knossos.PlayMod(ActiveVersion, executable);
            }catch(Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "DevModEditorViewModel.PlayMod()", ex);
                if (IsDlc)
                    await MessageBox.Show(MainWindow.instance, "Could not start the DLC test. " + ex.Message,
                        "DLC test launch", MessageBox.MessageBoxButtons.OK);
            }
        }

        internal async void OpenTool()
        {
            if (IsDisposed || SelectedTool is not { } tool) return;
            try
            {
                await tool.Open(ActiveVersion.fullPath);
            }
            catch(Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "DevModEditorViewModel.OpenTool()", ex);
            }
        }

        internal void OpenModFolder()
        {
            try
            {
                KnUtils.OpenFolder(ActiveVersion.fullPath);
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "DevModEditorViewModel.OpenModFolder()", ex);
            }
        }

        private static IReadOnlyList<Tool> LoadTools()
        {
            try
            {
                return Knossos.GetTools()
                    .OrderByDescending(tool => tool.isFavorite)
                    .ThenBy(tool => tool.name, StringComparer.CurrentCulture)
                    .ToArray();
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "DevModEditorViewModel.LoadTools", ex);
                return Array.Empty<Tool>();
            }
        }


        /// <summary>
        /// If the mod editor is open this will refresh the listed build options in the Fso Settings tabs
        /// </summary>
        public void UpdateFsoSettingsComboBox()
        {
            RefreshLaunchActions();
            if (FsoSettingsView != null)
            {
                FsoSettingsView.UpdateFsoPicker();
            }
        }
    }
}
