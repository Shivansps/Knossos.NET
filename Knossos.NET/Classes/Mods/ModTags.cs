using System;
using System.Collections.Generic;
using System.Linq;

namespace Knossos.NET.Classes.Mods
{
    public static class ModTags
    {
        public enum Filters
        {
            Hidden,
            Total_Conversion,
            Retail_FS2,
            FS2_MOD,
            FS1_MOD,
            TC_MOD,
            Utility,
            Dependency,
            VR_MOD,
            Asset_Pack,
            Demo,
            Multiplayer,
            Test
        }

        private static volatile IReadOnlyDictionary<string, string[]> catalogTags =
            new Dictionary<string, string[]>(StringComparer.Ordinal);

        internal static IReadOnlyList<string> PresetFilters { get; } = Enum.GetNames<Filters>();
        internal static IReadOnlyList<string> DlcPresetFilters { get; } =
            new[] { "missions", "voices", "music", "textures", "models", "weapons" };

        internal static IEnumerable<string> ParseTags(string? value) =>
            (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase);

        internal static void ReplaceCatalogTags(IEnumerable<(string Id, string? Tags)> entries)
        {
            var tags = new Dictionary<string, string[]>(StringComparer.Ordinal);
            foreach (var entry in entries)
                tags.TryAdd(entry.Id, ParseTags(entry.Tags).ToArray());
            catalogTags = tags;
        }

        internal static bool IsPresetFilter(string tag) =>
            PresetFilters.Contains(tag, StringComparer.OrdinalIgnoreCase);

        internal static bool MatchesFilter(string id, string tag) =>
            IsPresetFilter(tag) && catalogTags.TryGetValue(id, out var tags)
                && tags.Contains(tag, StringComparer.OrdinalIgnoreCase);

        internal static bool MatchesSearch(string id, string search) =>
            catalogTags.TryGetValue(id, out var tags) && MatchesTagSearch(tags, search);

        internal static bool MatchesTagSearch(IEnumerable<string> tags, string search) =>
            tags.Any(tag => tag.Replace('_', ' ').Contains(search.Replace('_', ' '), StringComparison.OrdinalIgnoreCase));

        internal static bool IsHiddenInLibrary(string id) =>
            Knossos.globalSettings.hiddenModIds.Contains(id) || MatchesFilter(id, nameof(Filters.Hidden));
    }
}
