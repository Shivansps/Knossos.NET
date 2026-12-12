using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Views;
using Knossos.NET.ViewModels.Templates.Mods;
using Knossos.NET.ViewModels.Templates.Shared;
using ObservableCollections;

namespace Knossos.NET.ViewModels
{
    public sealed record LibraryFilterOption(string? Path)
    {
        public string Name => Path ?? "All libraries";
    }

    /// <summary>Installed mod cards for the Play tab.</summary>
    public partial class ModListViewModel : ViewModelBase
    {
        [ObservableProperty]
        internal bool sorting = true;

        /// <summary>
        /// For the knossos Loading animation 
        /// </summary>
        [ObservableProperty]
        internal LoadingIconViewModel loadingAnimation;

        /// <summary>
        /// Current Sort Mode
        /// </summary>
        internal ModSortType localSort = ModSortType.name;

        [ObservableProperty]
        internal bool fs2Present = true;

        internal string search = string.Empty;
        internal string Search
        {
            get { return search; }
            set
            {
                if (value != Search)
                {
                    this.SetProperty(ref search, value);
                    ApplyFilters();
                }
            }
        }

        [ObservableProperty]
        internal String sortString = String.Empty;
        
        [ObservableProperty]
        internal String filterString = String.Empty;

        private static readonly LibraryFilterOption allLibraries = new(Path: null);

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ShowLibraryFilter))]
        internal IReadOnlyList<LibraryFilterOption> libraryFilters = new[] { allLibraries };

        [ObservableProperty]
        internal LibraryFilterOption? selectedLibraryFilter = allLibraries;

        internal bool ShowLibraryFilter => LibraryFilters.Count > 2;


        //The actual collection were the mods are
        private ObservableList<ModCardViewModel> Mods = new ObservableList<ModCardViewModel>();
        //A hook for the UI, do not access directly
        internal NotifyCollectionChangedSynchronizedViewList<ModCardViewModel> CardsView { get; set; }

        public ModListViewModel()
        {
            LoadingAnimation = new LoadingIconViewModel();
            CardsView = Mods.ToNotifyCollectionChangedSlim(SynchronizationContextCollectionEventDispatcher.Current);
        }

        partial void OnSelectedLibraryFilterChanged(LibraryFilterOption? value) => ApplyLibraryFilter();

        public void RefreshLibraryFilter()
        {
            var paths = Knossos.GetLibraryPaths();
            var selectedPath = SelectedLibraryFilter?.Path;
            if (!LibraryFilters.Skip(1).Select(option => option.Path!).SequenceEqual(paths, Knossos.LibraryPathComparer))
            {
                LibraryFilters = new[] { allLibraries }.Concat(paths.Select(path => new LibraryFilterOption(path))).ToArray();
                var selection = paths.Count > 1
                    ? LibraryFilters.FirstOrDefault(option => Knossos.LibraryPathComparer.Equals(option.Path, selectedPath))
                    : null;
                SelectedLibraryFilter = selection ?? allLibraries;
            }

            ApplyLibraryFilter();
        }

        private void ApplyLibraryFilter()
        {
            var path = SelectedLibraryFilter?.Path;
            bool orderChanged = false;
            foreach (var card in Mods)
            {
                orderChanged |= card.SetLibraryFilter(path);
            }
            if (orderChanged)
            {
                Mods.Sort();
            }
            ApplyFilters();
        }

        public void ApplyTagFilter(string tag)
        {
            if (!ModTags.IsPresetFilter(tag) || MainViewModel.Instance?.tagFilter is not { } filters) return;
            if (!filters.Contains(tag, StringComparer.OrdinalIgnoreCase)) filters.Add(tag);
            ApplyFilters();
        }

        public void RemoveTagFilter(string tag)
        {
            MainViewModel.Instance?.tagFilter.RemoveAll(filter => filter.Equals(tag, StringComparison.OrdinalIgnoreCase));
            ApplyFilters();
        }

        internal void ApplyFilters()
        {
            BuildFilterString();

            Parallel.ForEach(Mods, new ParallelOptions { MaxDegreeOfParallelism = 4 }, ApplyFilters);
        }

        private void ApplyFilters(ModCardViewModel card)
        {
            var term = Search.Trim();
            var filters = MainViewModel.Instance?.tagFilter;
            var matchesSearch = term.Length == 0 || card.Name?.Contains(term, StringComparison.CurrentCultureIgnoreCase) == true
                || ModTags.MatchesSearch(card.ID, term);
            var showHidden = filters?.Contains(nameof(ModTags.Filters.Hidden), StringComparer.OrdinalIgnoreCase) == true;
            var selectedTags = filters?.Where(tag => !tag.Equals(nameof(ModTags.Filters.Hidden), StringComparison.OrdinalIgnoreCase));
            card.Visible = card.MatchesLibraryFilter && matchesSearch && (showHidden || !ModTags.IsHiddenInLibrary(card.ID))
                && (selectedTags == null || !selectedTags.Any() || selectedTags.Any(tag => ModTags.MatchesFilter(card.ID, tag)));
        }

        private void BuildFilterString(){
            if (MainViewModel.Instance == null){
                FilterString = "No tag filters";
                return;
            }
            
            int externalCount = MainViewModel.Instance.tagFilter.Count;

            if (externalCount == 0 ){
                FilterString = "No tag filters";
                return;
            }

            int count = 0;
            FilterString = "Filtering for ";
            TextInfo myTI = new CultureInfo("en-US", false).TextInfo;

            foreach (var filter in MainViewModel.Instance.tagFilter) {
                if (count > 2){ 
                    FilterString += " and ...";
                    break;
                // easiest case, this handles a filter list of one and the start of all other cases
                } else if (count == 0){
                    if (Knossos.filterDisplayStrings.ContainsKey(filter.ToLower()))
                        FilterString += Knossos.filterDisplayStrings[filter.ToLower()];
                    else 
                        FilterString += myTI.ToTitleCase(filter.Replace("_", " "));
                // Last case except for 0 will always have an and
                } else if (count == externalCount - 1){
                    if (Knossos.filterDisplayStrings.ContainsKey(filter.ToLower()))
                        FilterString += " and " + Knossos.filterDisplayStrings[filter.ToLower()];
                    else 
                        FilterString += " and " + myTI.ToTitleCase(filter.Replace("_", " "));; // No Oxford commas here!
                // Other cases will always have a comma
                } else {
                    if (Knossos.filterDisplayStrings.ContainsKey(filter.ToLower()))
                        FilterString += ", " + Knossos.filterDisplayStrings[filter.ToLower()];
                    else 
                        FilterString += ", " + myTI.ToTitleCase(filter.Replace("_", " "));
                }

                count++;
            }
        }

        /// <summary>
        /// Used to signal the mod list view to update its "have you installed FS2" button
        /// </summary>
        public void UpdateFS2InstallButton()
        {
            Fs2Present = Knossos.retailFs2RootFound;
        }

        /// <summary>
        /// 
        /// </summary>
        public void OpenTab()
        {
            if (MainViewModel.Instance is { } main)
                SetProperty(ref search, main.sharedSearch, nameof(Search));
            RefreshLibraryFilter();

            if (Knossos.initIsComplete)
            {
                Fs2Present = Knossos.retailFs2RootFound;
            }

            SortString = "Sorted by " + localSort;
        }

        /// <summary>
        /// Reset currently selected filters
        /// </summary>
        public void ResetFilters()
        {
            ModListView.Instance?.GenerateFilterButtons();
            MainViewModel.Instance?.tagFilter.Clear();
            ApplyFilters();
        }

        public void CloseTab()
        {
            if (MainViewModel.Instance != null)
                MainViewModel.Instance.sharedSearch = Search;
            Parallel.ForEach(Mods, new ParallelOptions { MaxDegreeOfParallelism = 4 }, card =>
            {
                card.Visible = false;
            });
        }

        /// <summary>
        /// Clears all mods in view
        /// </summary>
        public void ClearView()
        {
            Mods.Clear();
            RefreshLibraryFilter();
        }

        /// <summary>
        /// Updates border color and status icons on all mod cards
        /// </summary>
        public void RunModStatusChecks()
        {
            Mods.ForEach(m => m.RefreshSpecialIcons());
            Mods.ForEach(m => m.CheckDependencyActiveVersion());
        }

        /// <summary>
        /// Adds a single mod into the view, it will be inserted in order depending on the current select sort mode
        /// </summary>
        /// <param name="modJson"></param>
        public void AddMod(Mod modJson)
        {
            var modCard = Mods.FirstOrDefault(m => m.ID == modJson.id);
            if (modCard == null)
            {
                modCard = new ModCardViewModel(modJson);
                modCard.SetLibraryFilter(SelectedLibraryFilter?.Path);
                int i;
                for (i = 0; i < Mods.Count; i++)
                {
                    if (Mods[i].ActiveVersion != null)
                    {
                        if(Mod.SortMods(Mods[i].ActiveVersion!,modJson) > 0)
                        {
                            break;
                        }
                    }
                }
                Mods.Insert(i, modCard);
            }
            else
            {
                modCard.AddModVersion(modJson);
            }

            ApplyFilters(modCard);
        }

        /// <summary>
        /// Change sorting mode and re-order the list of mods
        /// </summary>
        /// <param name="sort"></param>
        internal void ChangeSort(object sort)
        {
            Sorting = true;
            LoadingAnimation.Animate = true;
            var newSort = ModSortType.unsorted;
            if (sort is ModSortType)
            {
                newSort = (ModSortType)sort;
            }
            else
            {
                newSort = (ModSortType)Enum.Parse(typeof(ModSortType), (string)sort);
            }
            if (newSort != localSort)
            {
                localSort = newSort;
                Knossos.globalSettings.sortType = newSort;
                Mods.Sort(); //It will use ModCardViewModel.CompareTo()
            }
            SortString = "Sorted by " + newSort;
            LoadingAnimation.Animate = false;
            Sorting = false;
        }

        /// <summary>
        /// Calls a "UpdateIsAvailable(value)" on the mod card
        /// This would be a external way to telling the mod card that the mod has updates available
        /// </summary>
        /// <param name="id"></param>
        /// <param name="value"></param>
        public void UpdateIsAvailable(string id,bool value)
        {
            var modCard = Mods.FirstOrDefault(m => m.ID == id);
            if (modCard != null)
            {
                modCard.UpdateIsAvailable(value);
            }
        }

        /// <summary>
        /// Remove a mod card from view
        /// </summary>
        /// <param name="id"></param>
        public void RemoveMod(string id)
        {
            var modCard = Mods.FirstOrDefault(m => m.ID == id);
            if (modCard != null)
            {
                Mods.Remove(modCard);
            }
        }

        /// <summary>
        /// Deletes a specific mod version from the UI modcard version list
        /// IF this is the last version of a mod the modcard will be deleted instead
        /// </summary>
        /// <param name="mod"></param>
        public void RemoveModVersion(Mod mod)
        {
            var modCard = Mods.FirstOrDefault(m => m.ID == mod.id);
            if (modCard != null)
            {
                if(modCard.GetNumberOfModVersions() > 1)
                {
                    modCard.DeleteModVersion(mod);
                    ApplyFilters(modCard);
                }
                else
                {
                    Mods.Remove(modCard);
                }
            }
        }

        /// <summary>
        /// Open the retails FS2 installer window
        /// </summary>
        internal async void InstallFS2Command()
        {
            var dialog = new Fs2InstallerView();
            dialog.DataContext = new Fs2InstallerViewModel(dialog);

            await dialog.ShowDialog<Fs2InstallerView?>(MainWindow.instance);

            Fs2Present = Knossos.retailFs2RootFound;
        }

        /// <summary>
        /// Find if a modcard is added to this view by mod id, and return a reference to it
        /// </summary>
        /// <param name="modId"></param>
        /// <returns>ModcardViewModel or null</returns>
        public ModCardViewModel? GetModCardByID (string modId)
        {
            return Mods.FirstOrDefault (m => m.ID == modId);
        }
    }
}
