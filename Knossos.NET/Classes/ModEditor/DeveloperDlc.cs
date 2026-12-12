using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Mods;
using System;
using System.IO;
using System.Linq;

namespace Knossos.NET.Classes.ModEditor
{
    internal static class DeveloperDlc
    {
        internal const string DirectoryName = "dlc";
        internal const string Core = "core";

        internal static string GetProjectPath(string library, string id, string version) =>
            Path.Combine(library, DirectoryName, id + "-" + version);

        internal static Mod Create(string library, string id, string title, string version, string parent)
        {
            var path = GetProjectPath(library, id, version);
            if (Directory.Exists(path) || File.Exists(path))
                throw new IOException("A project already exists at " + path);

            Directory.CreateDirectory(Path.Combine(path, Core, "data"));
            var dlc = new Mod
            {
                id = id, title = title, version = version, parent = parent, type = ModType.dlc,
                fullPath = path + Path.DirectorySeparatorChar, folderName = Path.GetFileName(path),
                devMode = true, isPrivate = true, installed = true
            };
            dlc.packages.Add(new ModPackage
            {
                name = Core, folder = Core, status = "required", isEnabled = true,
                dependencies = Array.Empty<ModDependency>()
            });
            if (!dlc.TrySaveJson()) throw new IOException("Could not save the new DLC at " + path);
            return dlc;
        }

        internal static ModPackage? GetCore(Mod dlc) =>
            dlc.packages is { Count: 1 } && dlc.packages[0].name == Core ? dlc.packages[0] : null;

        internal static bool IsInTargetRoot(Mod dlc, Mod target) =>
            !string.IsNullOrEmpty(dlc.parent) && (target.type switch
            {
                ModType.tc => target.id == dlc.parent,
                ModType.mod => target.parent == dlc.parent,
                _ => false
            });

        internal static bool MatchesTarget(Mod dlc, Mod target) =>
            GetCore(dlc) is { } core && IsInTargetRoot(dlc, target)
            && (core.dependencies is not { Length: > 0 }
                || core.dependencies.Any(dep => dep.id == target.id && DlcVersionConstraint.Matches(dep.version, target.version)));

        internal static string GetContentPath(Mod dlc) =>
            dlc.devMode ? Path.Combine(dlc.fullPath, Core) : dlc.fullPath;

        internal static bool IsInstalledFor(Mod dlc, Mod target) =>
            dlc.type == ModType.dlc && dlc.installed &&
            Directory.Exists(GetContentPath(dlc)) && MatchesTarget(dlc, target);

        internal static Mod[] GetEnabledForLaunch(Mod target)
        {
            if (target.modSettings.EnabledDlcs is not { Count: > 0 } enabled)
                return Array.Empty<Mod>();

            return Knossos.GetInstalledDlcs()
                .Where(dlc => enabled.TryGetValue(dlc.id, out var version) && version == dlc.version && IsInstalledFor(dlc, target))
                .GroupBy(dlc => dlc.id, StringComparer.Ordinal)
                .Select(group => group.First())
                .OrderBy(dlc => dlc.id, StringComparer.Ordinal)
                .ToArray();
        }

        internal static bool MatchesCatalogTarget(Mod dlc, Mod target)
        {
            if (!IsInTargetRoot(dlc, target) || dlc.CatalogCompatibility is not { } selectors) return false;
            if (selectors.Length == 0) return true;
            foreach (var selector in selectors)
            {
                if (selector == null) continue;
                var parts = selector.Split("&&", 2, StringSplitOptions.TrimEntries);
                if (parts[0] == target.id && (parts.Length == 1 ||
                    parts[1].Length > 0 && DlcVersionConstraint.Matches(parts[1], target.version)))
                    return true;
            }
            return false;
        }

        internal static bool IsLegacyCatalogEntry(string id, string? parent) => id == "DLC" || parent == "DLC";

        internal static string? NormalizeCatalogSelector(string? selector)
        {
            if (string.IsNullOrWhiteSpace(selector)) return null;
            var parts = selector.Split("&&", 2, StringSplitOptions.TrimEntries);
            var id = parts[0];
            if (!KnUtils.IsSafePathComponent(id) || id.Any(char.IsWhiteSpace)) return null;
            if (parts.Length == 1) return id;
            if (parts[1].Length == 0 || !DlcVersionConstraint.TryNormalize(parts[1], out var range)) return null;
            return range == null ? id : id + DlcVersionConstraint.Separator + range;
        }

        internal static FsoBuild? ResolveTestBuild(Mod dlc, Mod? target) =>
            target == null ? null : dlc.modSettings.customBuildId == null
                ? target.ResolveInstalledBuild() : dlc.ResolveInstalledBuild();

        internal static string? ValidateForUpload(Mod dlc)
        {
            if (string.IsNullOrEmpty(dlc.parent)) return "A DLC requires a parent total conversion.";
            if (GetCore(dlc) is not { status: "required" } core)
                return "A DLC must contain exactly one required package named core.";
            if (core.dependencies?.Any(dep => string.IsNullOrEmpty(dep.id)
                || dep.packages?.Count > 0) == true
                || core.dependencies?.Select(dep => dep.id).Distinct(StringComparer.Ordinal).Count() != core.dependencies?.Length)
                return "DLC target entries must contain unique mod or TC IDs without package constraints.";
            var invalidTarget = core.dependencies?.FirstOrDefault(dep => !DlcVersionConstraint.TryNormalize(dep.version, out _));
            if (invalidTarget != null)
                return $"Invalid version requirement for {invalidTarget.id}. Use a version or comparisons such as >=2.0.0 <3.0.0.";
            if (!string.IsNullOrEmpty(dlc.tile) && !HasValidTile(Path.Combine(dlc.fullPath, dlc.tile)))
                return "The DLC tile must be a 225 × 150 PNG or JPEG up to 300 KB.";
            if (dlc.tags?.Split(',').Any(tag => tag.Trim().Length > 100) == true)
                return "Each DLC tag must be 100 characters or fewer.";
            return null;
        }

        internal static bool HasValidTile(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length > 307200) return false;
                using var stream = info.OpenRead();
                Span<byte> header = stackalloc byte[8];
                if (stream.Read(header) < header.Length) return false;
                var png = header.SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
                var jpeg = header[0] == 255 && header[1] == 216 && header[2] == 255;
                if (!png && !jpeg) return false;
                stream.Position = 0;
                using var bitmap = new Avalonia.Media.Imaging.Bitmap(stream);
                return bitmap.PixelSize.Width == 225 && bitmap.PixelSize.Height == 150;
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Warning, nameof(HasValidTile), ex);
                return false;
            }
        }
    }
}
