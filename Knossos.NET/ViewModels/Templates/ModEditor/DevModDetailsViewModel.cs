using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Knossos.NET.Classes.ModEditor;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.NebulaApi;
using Knossos.NET.Views;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace Knossos.NET.ViewModels.Templates.ModEditor
{
    public partial class DevModDetailsViewModel : ViewModelBase
    {
        /******************************************************************************************/
        public partial class DevModScreenshot : ObservableObject
        {
            DevModDetailsViewModel detailsView;
            [ObservableProperty]
            public Bitmap? bitmap;
            public string path;

            public DevModScreenshot(string modPath, string path, DevModDetailsViewModel detailsView)
            {
                this.detailsView = detailsView;
                this.path = path;
                try
                {
                    if (!string.IsNullOrEmpty(path))
                    {
                        if (!path.ToLower().Contains("http"))
                        {
                            Bitmap = new Bitmap(modPath + Path.DirectorySeparatorChar + path);
                        }
                        else
                        {
                            Task.Run(async () => {
                                using var response = await KnUtils.GetHttpClient().GetAsync(path).ConfigureAwait(false);
                                byte[] content = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                                using (Stream stream = new MemoryStream(content))
                                {
                                    Dispatcher.UIThread.Invoke(()=>{ Bitmap = new Bitmap(stream); });
                                }
                            });
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Add(Log.LogSeverity.Error, "DevModScreenshot.Constructor", ex);
                }
            }

            internal void ScUp()
            {
                detailsView.ScUp(this);
            }

            internal void ScDown()
            {
                detailsView.ScDown(this);
            }

            internal void ScDel()
            {
                detailsView.ScDel(this);
            }
        }
        /******************************************************************************************/
        private readonly DevModEditorViewModel? editor;
        private readonly Mod editedVersion = null!;
        internal bool IsDlc => editedVersion?.type == Classes.Mods.ModType.dlc;
        internal bool ShowTags => editedVersion?.SupportsTags == true;
        internal sealed record TagSuggestion(string Tag)
        {
            public string Label => Tag.Replace('_', ' ');
        }
        private static readonly TagSuggestion[] ModTagSuggestions =
            Classes.Mods.ModTags.PresetFilters.Select(tag => new TagSuggestion(tag)).ToArray();
        private static readonly TagSuggestion[] DlcTagSuggestions =
            Classes.Mods.ModTags.DlcPresetFilters
                .Select(tag => new TagSuggestion(tag)).ToArray();
        internal IReadOnlyList<TagSuggestion> SuggestedTags => IsDlc ? DlcTagSuggestions : ModTagSuggestions;
        internal string TileRequirements => IsDlc ? "225×150 · 300 KB max" : "150×225 · 300 KB max";
        private bool CanEdit => editor is { IsDisposed: false } && ReferenceEquals(editedVersion, editor.ActiveVersion);
        private bool initialized;
        private bool tagsEdited;
        private bool requestedPublishedTags;
        [ObservableProperty]
        internal string modName = string.Empty;
        [ObservableProperty]
        internal string modId = string.Empty;
        [ObservableProperty]
        internal string? modType = string.Empty;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasParent))]
        internal string? modParent = string.Empty;
        internal bool HasParent => !string.IsNullOrWhiteSpace(ModParent);
        [ObservableProperty]
        internal string modDescription = string.Empty;
        private string? modTags;
        internal string? ModTags
        {
            get => modTags;
            set
            {
                if (!SetProperty(ref modTags, value) || !initialized || !CanEdit || !ShowTags) return;
                tagsEdited = true;
                QueueSave();
            }
        }
        [ObservableProperty]
        internal string? modForumLink = string.Empty;
        [ObservableProperty]
        internal string? modVideos = string.Empty;
        [ObservableProperty]
        internal Bitmap? tileImage;
        [ObservableProperty]
        internal string? tileImagePath;
        [ObservableProperty]
        internal Bitmap? bannerImage;
        [ObservableProperty]
        internal string? bannerImagePath;
        [ObservableProperty]
        internal ObservableCollection<DevModScreenshot> screenshots = new ObservableCollection<DevModScreenshot>();

        public DevModDetailsViewModel() 
        { 
        }

        public DevModDetailsViewModel(DevModEditorViewModel devModEditorViewModel)
        {
            editor = devModEditorViewModel;
            editedVersion = devModEditorViewModel.ActiveVersion;
            ModName = editedVersion.title;
            ModId = editedVersion.id;
            ModType = editedVersion.type.ToString();
            ModParent = editedVersion.parent;
            ModDescription = editedVersion.description != null ? editedVersion.description : string.Empty;
            ModTags = editedVersion.tags ?? editor.GetModList().LastOrDefault(version => version.tags != null)?.tags;
            ModForumLink = editedVersion.releaseThread;
            if(editedVersion.videos != null && editedVersion.videos.Length > 0)
            {
                ModVideos = String.Join(Environment.NewLine, editedVersion.videos);
            }
            TileImagePath = editedVersion.tile;
            LoadTileImage();
            if (!IsDlc)
            {
                BannerImagePath = editedVersion.banner;
                LoadBannerImage();
            }
            if(editedVersion.screenshots != null)
            {
                foreach(var sc in editedVersion.screenshots)
                {
                    Screenshots.Add(new DevModScreenshot(editedVersion.fullPath, sc,this));
                }
            }
            Screenshots.CollectionChanged += (_, _) => QueueSave();
            initialized = true;
        }

        partial void OnModNameChanged(string value) => QueueSave();
        partial void OnModDescriptionChanged(string value) => QueueSave();
        internal void AddSuggestedTag(string tag)
        {
            if (!CanEdit || !ShowTags) return;
            var tags = Classes.Mods.ModTags.ParseTags(ModTags).ToList();
            if (!tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
                ModTags = string.Join(", ", tags.Append(tag));
        }

        internal async Task LoadPublishedTagsAsync()
        {
            if (!CanEdit || !ShowTags || ModTags != null || tagsEdited || requestedPublishedTags) return;
            requestedPublishedTags = true;
            Mod? published;
            if (IsDlc)
            {
                if (!Nebula.IsDevelopmentServer) return;
                published = await Nebula.GetDeveloperDlcData(ModId, editedVersion.version);
            }
            else
            {
                var versions = await Task.Run(() => Nebula.GetAllModsWithID(editedVersion.id));
                var match = versions.FirstOrDefault(version => version.version == editedVersion.version)
                    ?? versions.MaxBy(version => version, Comparer<Mod>.Create(Mod.CompareVersion));
                published = match is { tags: null } ? await Nebula.GetModData(ModId, match.version) : match;
            }
            if (CanEdit && ModTags == null && !tagsEdited && editedVersion.tags == null && published?.tags is { } tags)
                SetProperty(ref modTags, tags, nameof(ModTags));
        }
        partial void OnModForumLinkChanged(string? value) => QueueSave();
        partial void OnModVideosChanged(string? value) => QueueSave();
        partial void OnTileImagePathChanged(string? value) => QueueSave();
        partial void OnBannerImagePathChanged(string? value) => QueueSave();

        private void QueueSave()
        {
            if (initialized && CanEdit)
                editor!.QueueMetadataSave(editedVersion, ApplyChanges);
        }

        private void ApplyChanges()
        {
            if (CanEdit)
            {
                editedVersion.title = ModName;
                editedVersion.description = ModDescription;
                if (tagsEdited)
                {
                    editor!.ApplyProjectTags(string.Join(", ", Classes.Mods.ModTags.ParseTags(ModTags)));
                    tagsEdited = false;
                }
                editedVersion.releaseThread = ModForumLink;
                if(ModVideos != null && ModVideos.Trim() != string.Empty)
                {
                    editedVersion.videos = ModVideos.Split(Environment.NewLine,StringSplitOptions.RemoveEmptyEntries);
                }
                else
                {
                    editedVersion.videos = new string[0];
                }
                editedVersion.tile = TileImagePath;
                editedVersion.banner = BannerImagePath;
                if (Screenshots.Any())
                {
                    var scList = new List<string>();
                    foreach(var sc in Screenshots)
                    {
                        scList.Add(sc.path);
                    }
                    editedVersion.screenshots = scList.ToArray();
                }
                else
                {
                    editedVersion.screenshots = null;
                }
            }
        }

        internal async void OpenDescriptionEditor()
        {
            if (CanEdit)
            {
                var dialog = new DevModDescriptionEditorView();
                dialog.DataContext = new DevModDescriptionEditorViewModel(this, ModDescription);
                dialog.BindTextBox();
                await dialog.ShowDialog<DevModDescriptionEditorView?>(MainWindow.instance);
            }
        }

        public void UpdateDescription(string description)
        {
            if (CanEdit) ModDescription = description;
        }

        internal async void ChangeTileImage()
        {
            try
            {
                //get file
                FilePickerOpenOptions options = new FilePickerOpenOptions();
                options.AllowMultiple = false;
                options.FileTypeFilter = new List<FilePickerFileType> {
                    new("Image files (*.jpg, *.png)") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg" } }
                };

                var result = await KnUtils.GetTopLevel().StorageProvider.OpenFilePickerAsync(options);

                if (CanEdit && result != null && result.Count > 0)
                {
                    var filepath = result[0].Path.LocalPath.ToString();
                    if (IsDlc && !DeveloperDlc.HasValidTile(filepath))
                    {
                        await MessageBox.Show(MainWindow.instance, "Select a 225 × 150 PNG or JPEG up to 300 KB.",
                            "Invalid DLC tile", MessageBox.MessageBoxButtons.OK);
                        return;
                    }

                    //Get File Hash (new filename)
                    using (FileStream? file = new FileStream(filepath, FileMode.Open, FileAccess.Read))
                    {
                        //300kb limit
                        if(file.Length > 307200)
                        {
                            var length = file.Length;
                            file.Close();
                            Dispatcher.UIThread.Invoke(() => {
                                MessageBox.Notify(MainWindow.instance, "The image file size (" + length + " bytes) is over the max limit allowed (307200 bytes)", "Selected image file too is too big");
                            });
                            throw new Exception("The image file size (" + length + " bytes) is over the max limit allowed (307200 bytes)");
                        }
                        var filename = string.Empty;
                        using (SHA256 checksum = SHA256.Create())
                        {
                            filename = BitConverter.ToString(await checksum.ComputeHashAsync(file)).Replace("-", String.Empty).ToLower();
                        }
                        //Copy to new location
                        Directory.CreateDirectory(Path.Combine(editedVersion.fullPath, "kn_images"));

                        var extension = Path.GetExtension(filepath);

                        using (FileStream? dest = new FileStream(editedVersion.fullPath + Path.DirectorySeparatorChar + "kn_images" + Path.DirectorySeparatorChar + filename + extension, FileMode.Create, FileAccess.ReadWrite))
                        {
                            file.Position = 0;
                            await file.CopyToAsync(dest);
                            dest.Close();
                        }
                        file.Close();
                        TileImagePath = "kn_images" + Path.DirectorySeparatorChar + filename + extension;
                        LoadTileImage();
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "DevModDetailsViewModel.ChangeTileImage", ex);
            }
        }

        internal void RemoveTileImage()
        {
            TileImagePath = null;
            TileImage?.Dispose();
            TileImage = new Bitmap(AssetLoader.Open(new Uri("avares://Knossos.NET/Assets/general/NebulaDefault.png")));
        }

        internal async void ChangeBannerImage()
        {
            try
            {
                //get file
                FilePickerOpenOptions options = new FilePickerOpenOptions();
                options.AllowMultiple = false;
                options.FileTypeFilter = new List<FilePickerFileType> {
                    new("Image files (*.jpg, *.png)") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg" } }
                };

                var result = await KnUtils.GetTopLevel().StorageProvider.OpenFilePickerAsync(options);

                if (CanEdit && result != null && result.Count > 0)
                {
                    var filepath = result[0].Path.LocalPath.ToString();

                    //Get File Hash (new filename)
                    using (FileStream? file = new FileStream(filepath, FileMode.Open, FileAccess.Read))
                    {
                        //10MB limit
                        if (file.Length > 10485760)
                        {
                            var length = file.Length;
                            file.Close();
                            Dispatcher.UIThread.Invoke(() => {
                                MessageBox.Notify(MainWindow.instance, "The image file size (" + length + " bytes) is over the max limit allowed (10485760 bytes)", "Selected image file too is too big");
                            });
                            throw new Exception("The image file size (" + length + " bytes) is over the max limit allowed (10485760 bytes)");
                        }
                        var filename = string.Empty;
                        using (SHA256 checksum = SHA256.Create())
                        {
                            filename = BitConverter.ToString(await checksum.ComputeHashAsync(file)).Replace("-", String.Empty).ToLower();
                        }
                        //Copy to new location
                        Directory.CreateDirectory(Path.Combine(editedVersion.fullPath, "kn_images"));

                        var extension = Path.GetExtension(filepath);

                        using (FileStream? dest = new FileStream(editedVersion.fullPath + Path.DirectorySeparatorChar + "kn_images" + Path.DirectorySeparatorChar + filename + extension, FileMode.Create, FileAccess.ReadWrite))
                        {
                            file.Position = 0;
                            await file.CopyToAsync(dest);
                            dest.Close();
                        }
                        file.Close();
                        BannerImagePath = "kn_images" + Path.DirectorySeparatorChar + filename + extension;
                        LoadBannerImage();
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "DevModDetailsViewModel.ChangeBannerImage", ex);
            }
        }

        internal void RemoveBannerImage()
        {
            BannerImagePath = null;
            BannerImage?.Dispose();
            BannerImage = null;
        }

        private void LoadBannerImage()
        {
            try
            {
                if (!string.IsNullOrEmpty(BannerImagePath))
                {
                    if (!BannerImagePath.ToLower().Contains("http") && editor != null)
                    {
                        BannerImage = new Bitmap(editedVersion.fullPath + Path.DirectorySeparatorChar + BannerImagePath);
                    }
                    else
                    {
                        Task.Run(async () => {
                            
                            using var response = await KnUtils.GetHttpClient().GetAsync(TileImagePath).ConfigureAwait(false);
                            byte[] content = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                            using (Stream stream = new MemoryStream(content))
                            {
                                Dispatcher.UIThread.Invoke(() =>
                                {
                                    BannerImage = new Bitmap(stream);
                                });
                            }
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "DevModDetailsViewModel.LoadBannerImage", ex);
            }
        }

        private void LoadTileImage()
        {
            try
            {
                if (!string.IsNullOrEmpty(TileImagePath))
                {
                    if (!TileImagePath.ToLower().Contains("http") && editor != null)
                    {
                        TileImage = new Bitmap(editedVersion.fullPath + Path.DirectorySeparatorChar + TileImagePath);
                    }
                    else
                    {
                        Task.Run( async () => { 
                            using var response = await KnUtils.GetHttpClient().GetAsync(TileImagePath).ConfigureAwait(false);
                            byte[] content =  await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                            using (Stream stream = new MemoryStream(content))
                            {
                                Dispatcher.UIThread.Invoke(() =>
                                {
                                    TileImage = new Bitmap(stream);
                                }); 
                            }
                        });
                    }
                }
                else
                {
                    TileImage?.Dispose();
                    TileImage = new Bitmap(AssetLoader.Open(new Uri("avares://Knossos.NET/Assets/general/NebulaDefault.png")));
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "DevModDetailsViewModel.LoadTileImage", ex);
            }
        }

        internal async void NewScreenShot()
        {
            try
            {
                //get file
                FilePickerOpenOptions options = new FilePickerOpenOptions();
                options.AllowMultiple = false;
                options.FileTypeFilter = new List<FilePickerFileType> {
                    new("Image files (*.jpg, *.png)") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg" } }
                };

                var result = await KnUtils.GetTopLevel().StorageProvider.OpenFilePickerAsync(options);

                if (CanEdit && result != null && result.Count > 0)
                {
                    var filepath = result[0].Path.LocalPath.ToString();

                    //Get File Hash (new filename)
                    using (FileStream? file = new FileStream(filepath, FileMode.Open, FileAccess.Read))
                    {
                        //10MB limit
                        if (file.Length > 10485760)
                        {
                            var length = file.Length;
                            file.Close();
                            Dispatcher.UIThread.Invoke(() => {
                                MessageBox.Notify(MainWindow.instance, "The image file size (" + length + " bytes) is over the max limit allowed (10485760 bytes)", "Selected image file too is too big");
                            });
                            throw new Exception("The image file size (" + length + " bytes) is over the max limit allowed (10485760 bytes)");
                        }
                        var filename = string.Empty;
                        using (SHA256 checksum = SHA256.Create())
                        {
                            filename = BitConverter.ToString(await checksum.ComputeHashAsync(file)).Replace("-", String.Empty).ToLower();
                        }
                        //Copy to new location
                        Directory.CreateDirectory(Path.Combine(editedVersion.fullPath, "kn_images"));

                        var extension = Path.GetExtension(filepath);

                        using (FileStream? dest = new FileStream(editedVersion.fullPath + Path.DirectorySeparatorChar + "kn_images" + Path.DirectorySeparatorChar + filename + extension, FileMode.Create, FileAccess.ReadWrite))
                        {
                            file.Position = 0;
                            await file.CopyToAsync(dest);
                            dest.Close();
                        }
                        file.Close();
                        Screenshots.Add(new DevModScreenshot(editedVersion.fullPath,"kn_images" + Path.DirectorySeparatorChar + filename + extension,this));
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "DevModDetailsViewModel.NewScreenShot", ex);
            }
        }

        internal void ScUp(DevModScreenshot sc)
        {
            int index = Screenshots.IndexOf(sc);
            if (index > 0)
            {
                Screenshots.Move(index, index - 1);
            }
        }

        internal void ScDown(DevModScreenshot sc)
        {
            int index = Screenshots.IndexOf(sc);
            if (index + 1 < Screenshots.Count())
            {
                Screenshots.Move(index, index + 1);
            }
        }

        internal void ScDel(DevModScreenshot sc)
        {
            Screenshots.Remove(sc);
        }
    }
}
