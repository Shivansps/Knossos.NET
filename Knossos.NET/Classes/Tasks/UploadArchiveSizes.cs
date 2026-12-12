using Knossos.NET.Classes.Mods;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.Classes.Tasks
{
    internal static class UploadArchiveSizes
    {
        internal sealed record LocalArchive(Mod Mod, string? Folder, ModFile File, ModFilelist[] Entries);

        internal static ILookup<string, LocalArchive> FindLocalArchives(Mod upload)
        {
            var versions = Knossos.GetInstalledModList(null)
                .Concat(Knossos.GetInstalledBuildsList().Select(build => build.modData).OfType<Mod>())
                .Concat(Knossos.GetInstalledDlcs()).Append(upload).Distinct();
            return versions.SelectMany(mod => Packages(mod).SelectMany(package =>
                    (package.files ?? Array.Empty<ModFile>()).OfType<ModFile>().Select(file =>
                        new LocalArchive(mod, package.folder, file, package.filelist ?? Array.Empty<ModFilelist>()))))
                .Where(archive => archive.File.Sha256 != null)
                .ToLookup(archive => archive.File.Sha256!, StringComparer.OrdinalIgnoreCase);
        }

        internal static async Task FillMissingAsync(Mod upload, CancellationToken cancellationToken,
            ILookup<string, LocalArchive>? localArchives = null)
        {
            var missing = Packages(upload).SelectMany(package => package.files ?? Array.Empty<ModFile>())
                .OfType<ModFile>()
                .Where(file => file.extractedsize == null && file.Sha256 != null)
                .GroupBy(file => file.Sha256!, StringComparer.OrdinalIgnoreCase).ToArray();
            if (missing.Length == 0) return;

            localArchives ??= FindLocalArchives(upload);
            foreach (var files in missing)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var candidates = localArchives[files.Key];
                var size = candidates.Select(archive => archive.File.extractedsize).FirstOrDefault(value => value >= 0);
                if (size == null)
                {
                    foreach (var archive in candidates)
                    {
                        size = await ReadInstalledSizeAsync(archive, cancellationToken);
                        if (size != null) break;
                    }
                }
                foreach (var file in files)
                    file.extractedsize = size;
            }
        }

        private static async Task<long?> ReadInstalledSizeAsync(LocalArchive archive, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(archive.File.filename) || !Directory.Exists(archive.Mod.fullPath))
                return null;

            var entries = archive.Entries.OfType<ModFilelist>().Where(entry =>
                string.Equals(entry.archive, archive.File.filename, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (entries.Length == 0) return null;

            var destination = archive.File.dest ?? string.Empty;
            var size = await ReadInstalledSizeAsync(archive.Mod.fullPath, destination, entries, cancellationToken);
            if (size == null && archive.Mod.devMode && !string.IsNullOrEmpty(archive.Folder))
                size = await ReadInstalledSizeAsync(archive.Mod.fullPath, Path.Combine(archive.Folder, destination),
                    entries, cancellationToken);
            return size;
        }

        private static IEnumerable<ModPackage> Packages(Mod mod) =>
            mod.packages?.OfType<ModPackage>() ?? Enumerable.Empty<ModPackage>();

        private static async Task<long?> ReadInstalledSizeAsync(string root, string destination,
            IEnumerable<ModFilelist> entries, CancellationToken cancellationToken)
        {
            if (!KnUtils.IsSubPath(root, destination)) return null;
            var folder = Path.Combine(root, destination);
            long size = 0;
            try
            {
                foreach (var entry in entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var name = (entry.origName ?? entry.filename)?.Replace('\\', Path.DirectorySeparatorChar)
                        .Replace('/', Path.DirectorySeparatorChar);
                    if (string.IsNullOrEmpty(name) || !KnUtils.IsSubPath(folder, name)
                        || entry.checksum is not { Length: >= 2 }
                        || !string.Equals(entry.checksum[0], "sha256", StringComparison.OrdinalIgnoreCase))
                        return null;

                    var file = new FileInfo(Path.Combine(folder, name));
                    if (!file.Exists || file.LinkTarget != null || file.Length > long.MaxValue - size)
                        return null;
                    for (var parent = file.Directory; parent != null
                        && KnUtils.IsSubPath(root, Path.GetRelativePath(root, parent.FullName)); parent = parent.Parent)
                    {
                        if (parent.LinkTarget != null) return null;
                    }
                    var hash = await KnUtils.GetFileHash(file.FullName);
                    if (hash == null || !string.Equals(hash, entry.checksum[1], StringComparison.OrdinalIgnoreCase))
                        return null;
                    size += file.Length;
                }
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
            return size;
        }
    }
}
