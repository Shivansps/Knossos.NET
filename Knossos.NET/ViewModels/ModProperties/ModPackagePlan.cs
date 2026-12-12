using CommunityToolkit.Mvvm.ComponentModel;
using Knossos.NET.Classes.ModProperties;
using Knossos.NET.Classes.Mods;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace Knossos.NET.ViewModels
{
    public sealed class ModVersionChoice
    {
        public Mod Mod { get; }
        public string Label { get; }
        public string Color => Mod.isPrivate ? "#E9B66F" : "#89C8FF";
        public ModVersionChoice(Mod mod, bool latest, bool installed)
        {
            Mod = mod;
            Label = mod.version + (latest ? " · Latest" : "") + (installed ? " · Installed" : "") + (mod.isPrivate ? " · Private" : " · Public");
        }
    }

    public partial class ModPackageSelectionViewModel : ViewModelBase
    {
        private readonly Action<ModPackageSelectionViewModel> changed;
        private bool forcing;
        private readonly bool keepSelected;
        public ModPackage Package { get; }
        public string Key { get; }
        public string Name => Package.name;
        public string Notes => Package.notes ?? string.Empty;
        public string Size => KnUtils.FormatBytes(Package.files?.Sum(f => f.filesize) ?? 0);
        public bool Installed { get; }
        public bool Developer { get; }
        public string History { get; }
        public string HistoryColor { get; }
        [ObservableProperty] private bool isDetailsExpanded;
        [ObservableProperty] private bool isSelected;
        [ObservableProperty] private bool isRequired;
        [ObservableProperty] private string requiredBy = string.Empty;
        public bool HasNotes => !string.IsNullOrWhiteSpace(Notes);
        public bool HasHistory => History.Length > 0;
        public bool HasRequiredBy => RequiredBy.Length > 0;
        public string DetailsLabel => "Details for " + Name;
        public bool CanToggle => !IsRequired && !keepSelected;
        public string Kind => IsRequired ? "Required" : Package.status == "optional" ? "Optional" : "Recommended";
        public string Color => RequiredBy.Length > 0 ? "#FFB65B" : IsRequired ? "#CFDCE8" : HistoryColor;
        public string Action => Developer && Installed ? (IsSelected ? "Active · files kept" : "Inactive · files kept") :
            Developer ? (IsSelected ? "Will be installed · active" : "Will be installed · inactive") :
            Installed ? (IsSelected ? "Installed" : "Will be removed") : IsSelected ? "Will be installed" : "Not selected";
        public ModPackageSelectionViewModel(Mod mod, ModPackage package, Mod? installed, bool developer,
            bool selected, string history, string color, Action<ModPackageSelectionViewModel> changed, bool addOnly = false)
        {
            Package = package;
            Key = ModPackageCatalog.Key(mod) + "/" + package.name;
            Installed = installed?.packages.Any(p => p.name == package.name) == true;
            Developer = developer;
            keepSelected = addOnly && Installed && (!developer || installed!.packages.First(p => p.name == package.name).isEnabled);
            isSelected = selected || keepSelected;
            History = history;
            HistoryColor = color;
            this.changed = changed;
        }
        partial void OnIsSelectedChanged(bool value)
        {
            if ((IsRequired || keepSelected) && !value) { IsSelected = true; return; }
            OnPropertyChanged(nameof(Action));
            if (!forcing) changed(this);
        }
        public void UpdateFrom(ModPackageSelectionViewModel source)
        {
            var requiredChanged = IsRequired != source.IsRequired;
            var reasonChanged = RequiredBy != source.RequiredBy;
            forcing = true;
            IsRequired = source.IsRequired;
            RequiredBy = source.RequiredBy;
            IsSelected = source.IsSelected;
            forcing = false;
            if (requiredChanged) { OnPropertyChanged(nameof(CanToggle)); OnPropertyChanged(nameof(Kind)); }
            if (requiredChanged || reasonChanged) OnPropertyChanged(nameof(Color));
            if (reasonChanged) OnPropertyChanged(nameof(HasRequiredBy));
        }
        public void Require(string reason)
        {
            // Forced selection must not overwrite the user's preference for a later, independent plan.
            forcing = true;
            IsSelected = true;
            forcing = false;
            IsRequired = true;
            if (!string.IsNullOrEmpty(reason) && !RequiredBy.Contains(reason)) RequiredBy += (RequiredBy.Length == 0 ? "" : "\n") + reason;
            OnPropertyChanged(nameof(IsSelected));
            OnPropertyChanged(nameof(CanToggle));
            OnPropertyChanged(nameof(HasRequiredBy));
            OnPropertyChanged(nameof(Kind));
            OnPropertyChanged(nameof(Color));
            OnPropertyChanged(nameof(Action));
        }
    }

    /// <summary>A display occurrence; shared selections may appear below more than one parent.</summary>
    public partial class ModPackageTreeItem : ViewModelBase
    {
        public string Key { get; }
        [ObservableProperty] private string title = string.Empty;
        [ObservableProperty] private string subtitle = string.Empty;
        [ObservableProperty] private bool isExpanded;
        public ModPackageSelectionViewModel? Selection { get; }
        public bool IsPackage => Selection != null;
        public bool IsGroup => !IsPackage;
        public ObservableCollection<ModPackageTreeItem> Children { get; } = new();
        public ModPackageTreeItem(ModPackagePlanNode node, string origin, HashSet<string>? ancestors = null)
        {
            Key = "mod:" + ModPackageCatalog.Key(node.Mod);
            Update(node, origin, ancestors ?? new());
        }
        private ModPackageTreeItem(ModPackageSelectionViewModel package)
        { Key = "pkg:" + package.Key; Selection = package; Title = package.Name; Subtitle = package.Notes; }
        private void Update(ModPackagePlanNode node, string origin, HashSet<string> ancestors)
        {
            Title = node.Mod.title + "  " + node.Mod.version;
            Subtitle = (node.Installed != null ? "Installed · " : "") + origin;
            ancestors = new(ancestors);
            if (!ancestors.Add(ModPackageCatalog.Key(node.Mod)))
            { Subtitle += " · See earlier occurrence"; Children.Clear(); return; }
            var desired = new List<ModPackageTreeItem>();
            foreach (var package in node.Packages)
                desired.Add(Children.FirstOrDefault(c => c.Key == "pkg:" + package.Key) ?? new ModPackageTreeItem(package));
            foreach (var edge in node.Dependencies)
            {
                var existing = Children.FirstOrDefault(c => c.Key == "mod:" + ModPackageCatalog.Key(edge.Node.Mod));
                if (existing != null) existing.Update(edge.Node, edge.Origin, ancestors);
                desired.Add(existing ?? new ModPackageTreeItem(edge.Node, edge.Origin, ancestors));
            }
            Synchronize(Children, desired);
        }
        public static void UpdateDependencies(ObservableCollection<ModPackageTreeItem> items, ModPackagePlanNode root)
        {
            var ancestors = new HashSet<string> { ModPackageCatalog.Key(root.Mod) };
            var desired = new List<ModPackageTreeItem>();
            foreach (var edge in root.Dependencies)
            {
                var existing = items.FirstOrDefault(c => c.Key == "mod:" + ModPackageCatalog.Key(edge.Node.Mod));
                if (existing != null) existing.Update(edge.Node, edge.Origin, ancestors);
                desired.Add(existing ?? new ModPackageTreeItem(edge.Node, edge.Origin, ancestors));
            }
            Synchronize(items, desired);
        }
        private static void Synchronize(ObservableCollection<ModPackageTreeItem> items, List<ModPackageTreeItem> desired)
        {
            for (var i = items.Count - 1; i >= 0; i--) if (!desired.Contains(items[i])) items.RemoveAt(i);
            for (var i = 0; i < desired.Count; i++)
            {
                var previous = items.IndexOf(desired[i]);
                if (previous < 0) items.Insert(i, desired[i]);
                else if (previous != i) items.Move(previous, i);
            }
        }
    }

}
