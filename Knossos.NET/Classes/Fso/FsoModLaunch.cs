using Knossos.NET.Classes.FS2Installer;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.ModEditor;
using Knossos.NET.Classes.Mods;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Knossos.NET.Classes.Fso
{
    internal sealed record FsoModRoot(string Path, Mod Mod);

    internal sealed record FsoModLaunch(string WorkingFolder, List<FsoModRoot> Roots, bool UsesMultipleLibraries)
    {
        internal FsoModLaunch WithDeveloperDlc(Mod target, Mod dlc)
            => WithDlcs(target, new[] { dlc });

        internal FsoModLaunch WithDlcs(Mod target, IReadOnlyList<Mod> dlcs)
        {
            var library = Knossos.GetLibraryForPath(target.fullPath);
            var multipleLibraries = UsesMultipleLibraries || dlcs.Any(dlc => !Knossos.LibraryPathComparer.Equals(
                library, Knossos.GetLibraryForPath(dlc.fullPath)));
            var dlcRoots = dlcs.Select(dlc => new FsoModRoot(DeveloperDlc.GetContentPath(dlc), dlc));
            return new FsoModLaunch(WorkingFolder, dlcRoots.Concat(Roots).ToList(), multipleLibraries);
        }

        internal string GetDlcLegacyFlag(Mod target)
        {
            var basePaths = Roots.Where(root => root.Mod.id == target.id)
                .Select(root => GetLegacyRootPath(root, target)).ToArray();
            // Retail normally loads from the working directory without a -mod entry.
            if (basePaths.Length == 0 && target.id == "FS2") basePaths = new[] { "." };
            var remaining = Roots.Where(root => root.Mod.id != target.id)
                .Select(root => GetLegacyRootPath(root, null));
            return string.Join(",", basePaths.Concat(remaining));
        }

        public string GetLegacyModFlag(Mod mod)
        {
            return string.Join(",", Roots.Select(root => GetLegacyRootPath(root, mod)));
        }

        private string GetLegacyRootPath(FsoModRoot root, Mod? selected) =>
            selected != null && !selected.devMode && root.Path == selected.fullPath
                ? selected.folderName
                : Path.GetRelativePath(WorkingFolder, root.Path).TrimEnd('/', '\\');

        internal string? GetRootUserPath(FsoModRoot root, string modId)
        {
            var legacy = GetLegacyRootPath(root, root.Mod.id == modId ? root.Mod : null).Replace('\\', '/');
            if (IsProfileRelativePath(legacy))
                return legacy;

            // A different library can produce an absolute path or a path with ".."
            // against the launch working folder. Preserve the owner's package layout instead.
            var modPath = Path.TrimEndingDirectorySeparator(root.Mod.fullPath);
            var folder = Path.GetFileName(modPath);
            var package = Path.GetRelativePath(modPath, root.Path);
            var relative = (package == "." ? folder : Path.Combine(folder, package)).Replace('\\', '/');
            return IsProfileRelativePath(relative) ? relative : null;
        }

        private static bool IsProfileRelativePath(string path) =>
            path.Length != 0 && !Path.IsPathRooted(path) && !path.Contains(':') &&
            !path.Split('/').Any(part => part is "." or "..");

        public static FsoModLaunch? Create(Mod mod, List<Mod> dependencies, bool standaloneServer)
        {
            if (string.IsNullOrEmpty(mod.fullPath))
                return null;

            var library = Knossos.GetLibraryForPath(mod.fullPath);
            var parent = FindParent(mod, library, dependencies);
            var workingFolder = GetWorkingFolder(mod, parent);
            if (workingFolder == null)
                return null;

            var loadedMods = new List<Mod>(dependencies) { mod };
            if (parent != null)
                loadedMods.Add(parent);

            var roots = new List<FsoModRoot>();
            foreach (var id in mod.GetModFlagList())
            {
                if (id == mod.id)
                {
                    if (mod.devMode)
                    {
                        foreach (var pkg in mod.packages.Where(pkg => pkg.isEnabled).OrderBy(pkg => pkg.name))
                            roots.Add(new(Path.Combine(mod.fullPath, pkg.folder ?? ""), mod));

                        // The dedicated server reads multi.cfg from the mod root's data directory.
                        if (standaloneServer)
                            roots.Add(new(mod.fullPath, mod));
                    }
                    else if (id != "FS2")
                    {
                        roots.Add(new(mod.fullPath, mod));
                    }
                    continue;
                }

                var dependency = dependencies.FirstOrDefault(candidate => candidate.id == id) ?? FindOptionalMod(id);
                if (dependency == null)
                    continue;

                loadedMods.Add(dependency);
                if (dependency.devMode)
                {
                    foreach (var pkg in dependency.packages)
                        roots.Add(new(Path.Combine(dependency.fullPath, pkg.folder ?? ""), dependency));
                }
                else
                {
                    roots.Add(new(dependency.fullPath, dependency));
                }
            }

            var multipleLibraries = loadedMods.Any(candidate =>
                !Knossos.LibraryPathComparer.Equals(library, Knossos.GetLibraryForPath(candidate.fullPath)));
            if (multipleLibraries && mod.id != "FS2" && mod.parent != "FS2" &&
                !Knossos.LibraryPathComparer.Equals(library, Knossos.GetLibraryForPath(workingFolder)))
            {
                workingFolder = GetContainingFolder(mod.fullPath) ?? workingFolder;
            }

            return new FsoModLaunch(workingFolder, roots, multipleLibraries);
        }

        private static Mod? FindParent(Mod mod, string? library, List<Mod> dependencies)
        {
            if (mod.type != ModType.mod || mod.parent == null || mod.parent == mod.id)
                return null;

            var parents = Knossos.GetInstalledModList(mod.parent).Where(candidate => candidate.type == ModType.tc).ToList();
            if (mod.parent == "FS2")
            {
                var retail = parents.FirstOrDefault(candidate => Fs2RetailFiles.HasRootPack(candidate.fullPath));
                if (retail != null)
                    return retail;
            }
            return dependencies.FirstOrDefault(candidate => candidate.id == mod.parent && candidate.type == ModType.tc)
                ?? parents.LastOrDefault(candidate => Knossos.LibraryPathComparer.Equals(library, Knossos.GetLibraryForPath(candidate.fullPath)))
                ?? parents.FirstOrDefault();
        }

        private static string? GetWorkingFolder(Mod mod, Mod? parent)
        {
            if (mod.type == ModType.tc || mod.parent == mod.id)
                return mod.parent == null ? GetContainingFolder(mod.fullPath) : mod.fullPath;

            if (parent == null)
                return null;

            return parent.parent == null ? GetContainingFolder(mod.fullPath) : parent.fullPath;
        }

        private static string? GetContainingFolder(string path) => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));

        private static Mod? FindOptionalMod(string id)
        {
            // A mod flag can request an installed mod without declaring it as a dependency.
            try
            {
                var mod = Knossos.GetInstalledModList(id).MaxBy(candidate => new SemanticVersion(candidate.version));
                Log.Add(Log.LogSeverity.Information, "Knossos.PlayMod()", mod == null
                    ? "Optional dependency is not installed: " + id
                    : "Loading optional dependency: " + mod);
                return mod;
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "Knossos.PlayMod(optional dependency)", ex);
                return null;
            }
        }
    }
}
