using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Views;
using Knossos.NET.ViewModels.Templates.Fso;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Knossos.NET.ViewModels.Templates.ModEditor
{
    public partial class DevModFsoSettingsViewModel : ViewModelBase
    {
        private DevModEditorViewModel? editor;
        private readonly Mod editedVersion = null!;
        private bool initialized;
        private bool buildChanged;
        private bool commandChanged;
        private bool clearCustomCommand;
        private bool CanEdit => editor is { IsDisposed: false } && ReferenceEquals(editedVersion, editor.ActiveVersion);
        internal bool IsDlc => editedVersion?.type == ModType.dlc;
        [ObservableProperty]
        internal bool configureBuildOpen = false;
        [ObservableProperty]
        internal FsoBuildPickerViewModel? fsoPicker;
        [ObservableProperty]
        internal FsoFlagsViewModel? fsoFlags = null;
        [ObservableProperty]
        internal string? cmdLine = string.Empty;

        public DevModFsoSettingsViewModel()
        {

        }

        public DevModFsoSettingsViewModel(DevModEditorViewModel devModEditorViewModel)
        {
            editor = devModEditorViewModel;
            editedVersion = editor.ActiveVersion;
            LoadFsoPicker();
            initialized = true;
        }

        private void LoadFsoPicker()
        {
            if (editor != null)
            {
                if (FsoPicker != null) FsoPicker.PropertyChanged -= OnPickerChanged;
                if (editor.ActiveVersion.modSettings.customBuildId == null)
                {
                    FsoPicker = new FsoBuildPickerViewModel(null,null);
                }
                else
                {
                    if (editor.ActiveVersion.modSettings.customBuildExec != null)
                    {
                        FsoPicker = new FsoBuildPickerViewModel(new FsoBuild(editor.ActiveVersion.modSettings.customBuildExec), null);
                    }
                    else
                    {
                        var matchingBuilds = Knossos.GetInstalledBuildsList(editor.ActiveVersion.modSettings.customBuildId);
                        if (matchingBuilds.Any())
                        {
                            var theBuild = matchingBuilds.FirstOrDefault(build => build.version == editor.ActiveVersion.modSettings.customBuildVersion);
                            if (theBuild != null)
                            {
                                FsoPicker = new FsoBuildPickerViewModel(theBuild, null);
                            }
                            else
                            {
                                Log.Add(Log.LogSeverity.Warning, "DevModFsoSettingsViewModel.Constructor()", "Missing user-saved build version for mod: " + editor.ActiveVersion.tile + " - " + editor.ActiveVersion.version + " requested build id: " + editor.ActiveVersion.modSettings.customBuildId + " and version: " + editor.ActiveVersion.modSettings.customBuildVersion);
                                FsoPicker = new FsoBuildPickerViewModel(null, null);
                            }
                        }
                        else
                        {
                            Log.Add(Log.LogSeverity.Warning, "DevModFsoSettingsViewModel.Constructor()", "Missing user-saved build id for mod: " + editor.ActiveVersion.tile + " - " + editor.ActiveVersion.version + " requested build id: " + editor.ActiveVersion.modSettings.customBuildId);
                            FsoPicker = new FsoBuildPickerViewModel(null, null);
                        }
                    }
                }
                CmdLine = editor.ActiveVersion.cmdline;
                if (FsoPicker != null) FsoPicker.PropertyChanged += OnPickerChanged;
            }
        }

        private void OnPickerChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (!CanEdit || e.PropertyName != nameof(FsoBuildPickerViewModel.BuildSelectedIndex)
                || FsoPicker!.BuildSelectedIndex < 0) return;
            buildChanged = true;
            ConfigureBuildOpen = false;
            FsoFlags = null;
            editor!.QueueMetadataSave(editedVersion, ApplyChanges);
        }

        partial void OnCmdLineChanged(string? value)
        {
            if (!initialized || !CanEdit) return;
            commandChanged = true;
            editor!.QueueMetadataSave(editedVersion, ApplyChanges);
        }

        internal async void ConfigureBuild()
        {
            if (!CanEdit || IsDlc || FsoPicker == null)
                return;
            editor!.FlushEdits();
            ConfigureBuildOpen = true;
            var fsoBuild = editedVersion.ResolveInstalledBuild();

            if(fsoBuild != null)
            {
                var flagsV1 = await Task.Run(fsoBuild.GetFlagsV1Async);
                if (!CanEdit || !ConfigureBuildOpen) return;
                if(flagsV1 != null)
                {
                    var flags = new FsoFlagsViewModel(flagsV1, CmdLine);
                    flags.PropertyChanged += (_, e) =>
                    {
                        if (e.PropertyName != nameof(FsoFlagsViewModel.CmdLine) || FsoFlags != flags || !CanEdit) return;
                        clearCustomCommand = true;
                        CmdLine = flags.GetCmdLine();
                    };
                    FsoFlags = flags;
                }
                else
                {
                    ConfigureBuildOpen = false;
                    await Dispatcher.UIThread.InvokeAsync(async () =>
                    {
                        await MessageBox.Show(MainWindow.instance, "Unable to get flag data from build " + fsoBuild + " It might be below the minimal version supported (3.8.1) or some other error ocurred.", "Invalid flag data", MessageBox.MessageBoxButtons.OK);
                    });

                }
            }
            else
            {
                ConfigureBuildOpen = false;
                /* No valid build found, send message */
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    await MessageBox.Show(MainWindow.instance, "Unable to resolve FSO build dependency, download the correct one or manually select a FSO version. ", "Not engine build found", MessageBox.MessageBoxButtons.OK);
                });
            }
        }

        private void ApplyChanges()
        {
            if (!CanEdit || FsoPicker == null) return;
            if (buildChanged)
            {
                var customBuild = FsoPicker.GetSelectedFsoBuild();
                editedVersion.modSettings.customBuildId = customBuild?.id;
                editedVersion.modSettings.customBuildVersion = customBuild?.version;
                editedVersion.modSettings.customBuildExec = customBuild?.directExec;
            }
            if (commandChanged)
                editedVersion.cmdline = CmdLine;
            if (clearCustomCommand) editedVersion.modSettings.customCmdLine = null;
            if (buildChanged || clearCustomCommand)
            {
                editedVersion.modSettings.SetInitialFilePath(editedVersion.fullPath);
                if (!editedVersion.modSettings.TrySave())
                    throw new IOException("Could not save FSO overrides for " + editedVersion);
            }
            buildChanged = false;
            commandChanged = false;
            clearCustomCommand = false;
        }

        /// <summary>
        /// Updates the FSO picker combobox to display changes to installed fso builds
        /// Note: it actually destroys the current fso picker and it replaces it with a new one.
        /// </summary>
        public void UpdateFsoPicker()
        {
            //Run from UI thread
            Dispatcher.UIThread.Invoke(() =>
            {
                if (!CanEdit) return;
                editor!.FlushEdits();
                initialized = false;
                LoadFsoPicker();
                initialized = true;
            });
        }
    }
}
