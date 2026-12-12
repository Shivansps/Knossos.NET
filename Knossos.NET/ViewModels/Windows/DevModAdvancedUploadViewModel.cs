using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.NebulaApi;
using Knossos.NET.Views;
using Knossos.NET.ViewModels.Templates.ModEditor;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Knossos.NET.ViewModels
{
    public partial class DevModAdvancedUploadData : ObservableObject
    {
        [ObservableProperty]
        internal List<ComboBoxItem> otherVersions = new List<ComboBoxItem>();

        private int otherVersionsSelectedIndex;
        private int packageRequest;
        internal int OtherVersionsSelectedIndex
        {
            get => otherVersionsSelectedIndex;
            set
            {
                if (value < 0 || value >= OtherVersions.Count || !SetProperty(ref otherVersionsSelectedIndex, value))
                    return;

                var request = ++packageRequest;
                packageInNebula = null;
                CustomHash = value == 0 ? string.Empty : "Loading...";
                if (OtherVersions[value].DataContext is Mod selected)
                    _ = LoadPackageHashAsync(selected, request);
            }
        }

        private async Task LoadPackageHashAsync(Mod selected, int request)
        {
            try
            {
                var manifest = await Nebula.GetModData(selected.id, selected.version);
                if (request != packageRequest) return;
                var match = manifest?.packages.FirstOrDefault(candidate => candidate.name == PackageName);
                var hash = match?.files?.FirstOrDefault()?.Sha256;
                packageInNebula = hash != null ? match : null;
                CustomHash = hash ?? "Package hash was not found in the selected version.";
            }
            catch (Exception ex)
            {
                if (request == packageRequest)
                    CustomHash = "Error getting hash";
                Log.Add(Log.LogSeverity.Error, nameof(LoadPackageHashAsync), ex);
            }
        }

        internal bool upload = true;
        internal bool Upload
        {
            get { return upload; }
            set
            {
                if (upload != value)
                {
                    this.SetProperty(ref upload, value);
                    try
                    {
                        if (value == false)
                        {
                            //Enable all Versions listed in the combobox
                            OtherVersions.ForEach(o => o.IsEnabled = true);
                            OtherVersions[0].IsEnabled = false; // Disable "auto"
                            CustomHash = "";
                            //Select what should be the latest version of a mod id
                            if(OtherVersions.Count() >= 2)
                                OtherVersionsSelectedIndex = 1;
                            else
                                OtherVersionsSelectedIndex = 0;
                        }
                        else
                        {
                            //Disable all versions listed in the combobox
                            OtherVersions.ForEach(o => o.IsEnabled = false);
                            OtherVersions[0].IsEnabled = true; //Enable Auto
                            //Select Auto
                            OtherVersionsSelectedIndex = 0;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Add(Log.LogSeverity.Error, "DevModAdvancedUploadData(Upload.Setter)", ex);
                    }
                }
            }
        }
        
        [ObservableProperty]
        internal string customHash = "";

        public ModPackage? package;
        public ModPackage? packageInNebula = null;

        public string PackageName
        {
            get
            {
                if (package != null)
                    return package.name;
                else
                    return "package is null";
            }
        }


        public DevModAdvancedUploadData(ModPackage package, Mod mod, List<Mod> allVersionsOfMod)
        {
            this.package = package;

            //Fill Get Hash Combobox
            var auto = new ComboBoxItem();
            auto.Content = "Auto";
            auto.IsEnabled = true;
            OtherVersions.Add(auto);

            foreach (var o in allVersionsOfMod)
            {
                if (o.version != mod.version)
                {
                    //List version in the combobox
                    var item = new ComboBoxItem();
                    item.DataContext = o;
                    item.Content = o.version.ToString();
                    item.IsEnabled = false;
                    item.Foreground = o.isPrivate ? Brushes.Red : Brushes.Cyan;
                    OtherVersions.Add(item);
                }
            }
            OtherVersionsSelectedIndex = 0;
        }
    }

    /********************************************************************************/

    public partial class DevModAdvancedUploadViewModel : ViewModelBase
    {
        [ObservableProperty]
        internal string title = string.Empty;
        [ObservableProperty]
        internal bool loading = true;
        [ObservableProperty]
        internal int parallelCompressing = 1;
        [ObservableProperty]
        internal int parallelUploads = 1;
        [ObservableProperty]
        internal List<DevModAdvancedUploadData> modPackagesData  = new List<DevModAdvancedUploadData>();

        private Mod? uploadMod = null;
        private DevModAdvancedUploadView? dialog = null;
        private DevModVersionsViewModel? versionsViewModel = null;
        public DevModAdvancedUploadViewModel() 
        {
        }

        public DevModAdvancedUploadViewModel(Mod mod, DevModAdvancedUploadView? dialog, DevModVersionsViewModel? versionsViewModel)
        {
            this.dialog = dialog;
            this.versionsViewModel = versionsViewModel;
            Title = "Advanced Nebula Upload: " + mod;
            uploadMod = mod;
            _ = LazyLoading();
        }

        private async Task LazyLoading()
        {
            if (uploadMod is { packages: not null } mod)
            {
                var versions = await Task.Run(() => Nebula.GetAllModsWithID(mod.id));
                versions.Sort(Mod.CompareVersionNewerToOlder);
                ModPackagesData = mod.packages.Select(package =>
                    new DevModAdvancedUploadData(package, mod, versions)).ToList();
            }
            Loading = false;
        }

        internal async void UploadMod()
        {
            //We have to check that all packages we arent going to upload has a valid sha256 and that they had been uploaded to nebula
            //Basic check
            foreach (var data in ModPackagesData)
            {
                if (!data.upload)
                {
                    if (String.IsNullOrWhiteSpace(data.CustomHash) || data.CustomHash.Length == 0)
                    {
                        _ = MessageBox.Show(MainWindow.instance, "Package: " + data.PackageName + " is not set to upload but it lacks a defined sha256. Operation cancelled.", "Missing hash data", MessageBox.MessageBoxButtons.OK);
                        return;
                    }
                    else
                    {
                        //ensure it is in lowercase
                        data.CustomHash = data.CustomHash.ToLowerInvariant();
                    }

                    if(data.packageInNebula == null)
                    {
                        _ = MessageBox.Show(MainWindow.instance, "Package: " + data.PackageName + " is not set to upload but it lacks the package data from Nebula. Operation cancelled.", "Missing package data", MessageBox.MessageBoxButtons.OK);
                        return;
                    }
                }
            }

            //Check with nebula if the file is uploaded
            //Disabled, no need since we are getting the file hash from nebula the file HAS to be uploaded.
            /*
            foreach (var data in ModPackagesData)
            {
                if (!data.upload)
                {
                    if(await Nebula.IsFileUploaded(data.CustomHash) == false)
                    {
                        _ = MessageBox.Show(MainWindow.instance, "The provided sha256 hash for package: " + data.PackageName + " is not valid or not uploaded to Nebula, operation cancelled. Passed hash:" + data.CustomHash, "File hash is not uploaded to nebula (or it is incorrect)", MessageBox.MessageBoxButtons.OK);
                        Log.Add(Log.LogSeverity.Error,"DevModAdvancedUploadViewModel.UploadMod", "The provided sha256 hash for package: " + data.PackageName + " is not valid or not uploaded to Nebula, operation cancelled. Passed hash:"+data.CustomHash);
                        return;
                    }
                    await Task.Delay(1000);
                }
            }
            */

            //Send to upload and close window
            await Dispatcher.UIThread.InvokeAsync( ()=> { 
                versionsViewModel?.AdvancedUpload(ModPackagesData, ParallelCompressing, ParallelUploads);
                dialog?.Close();
            });
        }
    }
}
