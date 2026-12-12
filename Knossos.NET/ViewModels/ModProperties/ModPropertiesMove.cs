using CommunityToolkit.Mvvm.Input;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Views;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Knossos.NET.ViewModels
{
    public partial class ModPropertiesViewModel
    {
        private bool CanMove() =>
            !disposed && !Versions.IsApplying && !IsSubmitting &&
            Knossos.GetInstalledMod(ActiveVersion.id, ActiveVersion.version) is { } installed &&
            Knossos.GetLibraryForPath(installed.fullPath) is { } source &&
            Knossos.GetLibraryPaths().Any(path => !Knossos.LibraryPathComparer.Equals(source, path) && Directory.Exists(path));

        [RelayCommand(CanExecute = nameof(CanMove))]
        private async Task MoveAsync()
        {
            if (IsModalOpen || !CanMove()) return;

            const string title = "Move to Different Library";
            var version = ActiveVersion;
            var moveAll = false;
            if (Knossos.GetInstalledModList(version.id).Count > 1)
            {
                var scope = await MessageBox.Show(GetDialogOwner(), "Which installed versions do you want to move?",
                    title, MessageBox.MessageBoxButtons.MoveVersionScope);
                if (scope is not (MessageBox.MessageBoxResult.MoveCurrentVersion or MessageBox.MessageBoxResult.MoveAllVersions) ||
                    !CanContinueMove(version)) return;

                moveAll = scope == MessageBox.MessageBoxResult.MoveAllVersions;
            }

            var sources = GetMoveTargets(version, moveAll).Select(mod => Knossos.GetLibraryForPath(mod.fullPath)).ToArray();
            var destinations = Knossos.GetLibraryPaths().Where(path => Directory.Exists(path) &&
                sources.Any(source => source != null && !Knossos.LibraryPathComparer.Equals(source, path))).ToArray();
            if (destinations.Length == 0) return;

            var description = moveAll ? "all installed versions" : "this version";
            var prompt = destinations.Length == 1 ? $"Move {description} to:\n{destinations[0]}"
                : $"Choose a destination for {description}.";
            if (moveAll) prompt += "\nVersions already in the destination stay in place.";

            var (result, destination) = await MessageBox.ShowWithLibrary(GetDialogOwner(), prompt, title,
                MessageBox.MessageBoxButtons.MoveCancel, destinations);
            if (result != MessageBox.MessageBoxResult.Continue || destination == null || !CanContinueMove(version) ||
                !Directory.Exists(destination) || !Knossos.GetLibraryPaths().Contains(destination, Knossos.LibraryPathComparer)) return;

            var targets = GetMoveTargets(version, moveAll).Where(mod => Knossos.GetLibraryForPath(mod.fullPath) is { } source &&
                !Knossos.LibraryPathComparer.Equals(source, destination)).ToArray();
            if (targets.Length == 0) return;

            SaveOptions();
            await Versions.RunLibraryMoveAsync(targets, destination);
        }

        private bool CanContinueMove(Mod version) => ReferenceEquals(ActiveVersion, version) && !IsModalOpen && CanMove();

        private static IEnumerable<Mod> GetMoveTargets(Mod version, bool moveAll) =>
            Knossos.GetInstalledModList(version.id).Where(mod => moveAll || mod.version == version.version);

        private void OnMoveLibraryPathsChanged() => MoveCommand.NotifyCanExecuteChanged();

        internal void RefreshVersionPathsAfterMove(string previousActivePath)
        {
            foreach (var version in versions)
            {
                if (Knossos.GetInstalledMod(version.id, version.version) is { } installed && !ReferenceEquals(version, installed))
                {
                    version.fullPath = installed.fullPath;
                    version.folderName = installed.folderName;
                    version.modSettings = installed.modSettings;
                }
            }
            options?.Dispose();
            options = null;
            if (!Knossos.LibraryPathComparer.Equals(previousActivePath, ActiveVersion.fullPath))
                _ = Information.LoadAsync(ActiveVersion);
            else
                Information.RefreshLibraryLocation();
        }
    }

    public partial class ModVersionsViewModel
    {
        internal async Task RunLibraryMoveAsync(IReadOnlyList<Mod> targets, string destination)
        {
            if (disposed || IsApplying || owner.IsSubmitting || TaskViewModel.Instance is not { } tasks) return;
            BeginOperation(targets);
            var previousActivePath = owner.ActiveVersion.fullPath;
            Status = "Moving installed versions…";
            try
            {
                var moved = await tasks.MoveModsAsync(targets, destination, operation!,
                    error => owner.ShowMessage("Move failed", error));
                owner.RefreshVersionPathsAfterMove(previousActivePath);
                if (initialized) await ReloadAsync();
                Status = moved ? $"Moved to {destination}" : ActiveTask?.Info ?? "Move stopped";
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, nameof(RunLibraryMoveAsync), ex);
                owner.ShowMessage("Move failed", ex.Message);
            }
            finally { EndOperation(); }
        }
    }
}
