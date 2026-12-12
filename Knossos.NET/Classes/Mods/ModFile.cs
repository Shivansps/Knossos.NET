using System;
using System.Text.Json.Serialization;

namespace Knossos.NET.Classes.Mods
{
    public class ModFile
    {
        public string? filename { get; set; }
        public string? dest { get; set; } // "<destination path>"
        public string[]? checksum { get; set; } // sha256, value
        public Int64 filesize { get; set; } // Size in bytes
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? extractedsize { get; set; }
        internal string? Sha256 => checksum is { Length: >= 2 }
            && string.Equals(checksum[0], "sha256", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrEmpty(checksum[1]) ? checksum[1] : null;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public string[]? urls { get; set; } // The URLs are full URLs (they contain the filename).
    }
}
