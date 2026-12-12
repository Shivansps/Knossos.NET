using CommunityToolkit.Mvvm.ComponentModel;
using Knossos.NET.Classes.ModEditor;
using Knossos.NET.Classes.Mods;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;

namespace Knossos.NET.ViewModels.Templates.ModEditor
{
    public partial class DevDlcPackagesViewModel : ViewModelBase
    {
        public sealed record TargetChoice(Mod Mod, string Label)
        {
            public override string ToString() => Label;
        }

        public sealed class TargetRule : ObservableObject
        {
            private const string Any = "Any";
            private readonly DevDlcPackagesViewModel owner;
            private string[] installedVersions = Array.Empty<string>();

            public string Id { get; }
            internal ObservableCollection<VersionComparison> Comparisons { get; } = new();
            internal string? Requirement { get; private set; }
            internal bool InvalidRequirement => !DlcVersionConstraint.TryNormalize(Requirement, out _);
            internal bool CanAddComparison => Comparisons[0].HasKnownVersion;

            internal TargetRule(DevDlcPackagesViewModel owner, string id, string? version)
            {
                this.owner = owner;
                Id = id;
                Requirement = version;
                var comparisons = DlcVersionConstraint.GetComparisons(version);
                if (comparisons is { Length: > 0 })
                {
                    foreach (var (op, bound) in comparisons)
                        Comparisons.Add(new VersionComparison(this, op, bound, Comparisons.Count == 0));
                }
                else
                {
                    Comparisons.Add(new VersionComparison(this, "==", comparisons == null ? version : Any,
                        isFirst: true, hasInvalidVersion: comparisons == null));
                }
            }

            internal void RefreshVersions(IEnumerable<string> versions)
            {
                var available = versions.Distinct().ToArray();
                if (installedVersions.SequenceEqual(available)) return;
                installedVersions = available;
                foreach (var comparison in Comparisons)
                    comparison.RefreshVersions(installedVersions);
            }

            internal void AddComparison()
            {
                if (!CanAddComparison) return;
                Comparisons.Add(new VersionComparison(this, "<=", null, isFirst: false));
            }

            internal void UpdateRequirement()
            {
                if (Comparisons[0].SelectedVersion == Any)
                {
                    while (Comparisons.Count > 1)
                        Comparisons.RemoveAt(Comparisons.Count - 1);
                }

                OnPropertyChanged(nameof(CanAddComparison));
                var updated = Comparisons[0].SelectedVersion == Any ? null : string.Join(DlcVersionConstraint.Separator, Comparisons
                    .Select(comparison => comparison.Condition).OfType<string>());
                if (Requirement == updated) return;
                Requirement = updated;
                OnPropertyChanged(nameof(InvalidRequirement));
                owner.UpdateTargets();
            }

            internal void Remove() => owner.RemoveTarget(this);

            public sealed class VersionComparison : ObservableObject
            {
                private readonly TargetRule rule;
                private readonly string? initialVersion;
                private readonly bool hasInvalidInitialVersion;
                private string? selectedVersion;
                private string selectedOperator;

                internal VersionComparison(TargetRule rule, string op, string? version, bool isFirst, bool hasInvalidVersion = false)
                {
                    this.rule = rule;
                    hasInvalidInitialVersion = hasInvalidVersion;
                    initialVersion = version;
                    selectedVersion = version;
                    selectedOperator = op;
                    CanRemove = !isFirst;
                    RefreshVersions(rule.installedVersions);
                }

                internal IReadOnlyList<string> Versions { get; private set; } = Array.Empty<string>();
                internal bool CanRemove { get; }
                private bool HasInvalidVersion => hasInvalidInitialVersion && SelectedVersion == initialVersion;
                internal bool HasKnownVersion => !HasInvalidVersion && SelectedVersion is not (null or Any);
                internal string? Condition => HasKnownVersion ? SelectedOperator + SelectedVersion
                    : HasInvalidVersion ? SelectedVersion : null;

                internal string SelectedOperator
                {
                    get => selectedOperator;
                    set
                    {
                        if (value != null && SetProperty(ref selectedOperator, value))
                            rule.UpdateRequirement();
                    }
                }

                internal string? SelectedVersion
                {
                    get => selectedVersion;
                    set
                    {
                        if (value == null || !SetProperty(ref selectedVersion, value)) return;
                        rule.UpdateRequirement();
                    }
                }

                internal void RefreshVersions(IEnumerable<string> versions)
                {
                    var choices = CanRemove ? versions : versions.Prepend(Any);
                    if (initialVersion != null)
                        choices = choices.Append(initialVersion);
                    if (SelectedVersion != null)
                        choices = choices.Append(SelectedVersion);
                    Versions = choices.Distinct().ToArray();
                    OnPropertyChanged(nameof(Versions));
                    OnPropertyChanged(nameof(SelectedVersion));
                }

                internal void RemoveComparison()
                {
                    if (CanRemove && rule.Comparisons.Remove(this)) rule.UpdateRequirement();
                }
            }
        }

        private readonly DevModEditorViewModel editor;
        private readonly Mod dlc;
        private readonly ModPackage? core;
        private bool refreshing;
        internal bool HasCore => core != null;
        internal ObservableCollection<TargetRule> Targets { get; } = new();
        [ObservableProperty]
        private IReadOnlyList<TargetChoice> addableTargets = Array.Empty<TargetChoice>();
        [ObservableProperty]
        private IReadOnlyList<TargetChoice> testTargets = Array.Empty<TargetChoice>();
        [ObservableProperty]
        private TargetChoice? targetToAdd;
        [ObservableProperty]
        private TargetChoice? selectedTestTarget;
        internal Mod? TestTarget => SelectedTestTarget?.Mod;
        [ObservableProperty]
        private bool packAsVp;
        [ObservableProperty]
        private bool targetSaveFailed;

        public DevDlcPackagesViewModel(DevModEditorViewModel editor)
        {
            this.editor = editor;
            dlc = editor.ActiveVersion;
            core = DeveloperDlc.GetCore(dlc);
            packAsVp = core?.isVp == true;
            foreach (var dep in core?.dependencies ?? Array.Empty<ModDependency>())
                Targets.Add(new TargetRule(this, dep.id, dep.version));
            RefreshTargets();
        }

        internal void RefreshTargets()
        {
            var candidates = Knossos.GetInstalledModList(null)
                .Where(mod => DeveloperDlc.IsInTargetRoot(dlc, mod) && Directory.Exists(mod.fullPath))
                .OrderBy(mod => mod.title, StringComparer.CurrentCultureIgnoreCase)
                .ThenByDescending(mod => mod, Comparer<Mod>.Create(Mod.CompareVersion))
                .ToArray();
            refreshing = true;
            try
            {
                foreach (var rule in Targets)
                    rule.RefreshVersions(candidates.Where(mod => mod.id == rule.Id).Select(mod => mod.version));
                AddableTargets = candidates.Where(mod => !Targets.Any(rule => rule.Id == mod.id)).DistinctBy(mod => mod.id)
                    .Select(mod => new TargetChoice(mod, $"{mod.title} [{mod.id}]")).ToArray();
                TestTargets = HasCore ? candidates.Where(mod => Targets.Count == 0 || Targets.Any(rule =>
                        rule.Id == mod.id && DlcVersionConstraint.Matches(rule.Requirement, mod.version)))
                    .Select(mod => new TargetChoice(mod, $"{mod.title} {mod.version} [{mod.id}]")).ToArray()
                    : Array.Empty<TargetChoice>();
                SelectedTestTarget = TestTargets.FirstOrDefault(option => option.Mod.id == dlc.modSettings.DlcTestTarget &&
                    option.Mod.version == dlc.modSettings.DlcTestTargetVersion)
                    ?? (TestTargets.Count == 1 ? TestTargets[0] : null);
                OnPropertyChanged(nameof(SelectedTestTarget));
            }
            finally
            {
                refreshing = false;
            }
        }

        partial void OnSelectedTestTargetChanged(TargetChoice? value)
        {
            if (refreshing || editor.IsDisposed || !ReferenceEquals(editor.ActiveVersion, dlc)) return;
            dlc.modSettings.DlcTestTarget = value?.Mod.id;
            dlc.modSettings.DlcTestTargetVersion = value?.Mod.version;
            dlc.modSettings.SetInitialFilePath(dlc.fullPath);
            TargetSaveFailed = !dlc.modSettings.TrySave();
            editor.RefreshLaunchActions();
        }

        internal void ChooseTestTarget(TargetChoice target)
        {
            if (!refreshing && TestTargets.Contains(target))
                SelectedTestTarget = target;
        }

        partial void OnPackAsVpChanged(bool value) => QueueSave();

        internal void AddTarget()
        {
            if (TargetToAdd is not { Mod: { } target } || Targets.Any(rule => rule.Id == target.id)) return;
            Targets.Add(new TargetRule(this, target.id, null));
            TargetToAdd = null;
            UpdateTargets();
        }

        private void RemoveTarget(TargetRule rule)
        {
            if (Targets.Remove(rule)) UpdateTargets();
        }

        private void UpdateTargets()
        {
            RefreshTargets();
            editor.RefreshLaunchActions();
            QueueSave();
        }

        private void QueueSave()
        {
            if (core != null) editor.QueueMetadataSave(dlc, ApplyPackage);
        }

        private void ApplyPackage()
        {
            if (core == null) return;
            core.isVp = PackAsVp;
            core.dependencies = Targets.Select(rule => new ModDependency
            {
                id = rule.Id,
                version = DlcVersionConstraint.TryNormalize(rule.Requirement, out var version) ? version : rule.Requirement,
                packages = new()
            }).ToArray();
        }

        internal void OpenCoreFolder() => KnUtils.OpenFolder(Path.Combine(dlc.fullPath, DeveloperDlc.Core));
    }
}
