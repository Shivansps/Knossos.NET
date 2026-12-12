
using System;
using Knossos.NET.Classes.Helpers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace Knossos.NET.Classes.Mods
{
    /// <summary>
    /// Model for the mod_settings.json file saved at the root of the mod folder to store custom user settings for the mod.
    /// This works as a "extension" of the mod.json
    /// All default values must be null for non-change.
    /// </summary>
    public class ModSettings
    {
        [JsonPropertyName("custom_dependencies")]
        public List<ModDependency>? customDependencies { get; set; } = null;

        [JsonPropertyName("custom_mod_flags")]
        public List<string>? customModFlags { get; set; } = null;

        [JsonPropertyName("custom_build_id")]
        public string? customBuildId { get; set; } = null;

        [JsonPropertyName("custom_build_version")]
        public string? customBuildVersion { get; set; } = null;

        [JsonPropertyName("custom_build_exec")]
        public string? customBuildExec { get; set; } = null;

        [JsonPropertyName("dlc_test_target")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? DlcTestTarget { get; set; }

        [JsonPropertyName("dlc_test_target_version")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? DlcTestTargetVersion { get; set; }

        [JsonPropertyName("enabled_dlcs")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyDictionary<string, string>? EnabledDlcs { get; set; }

        [JsonPropertyName("custom_cmdline")]
        public string? customCmdLine { get; set; } = null;

        [JsonPropertyName("is_compressed")]
        public bool isCompressed { get; set; } = false;

        [JsonPropertyName("ignore_global_cmd")]
        public bool ignoreGlobalCmd { get; set; } = false;

        [JsonIgnore]
        private string? filePath = null;

        [JsonPropertyName("no_ingame_options")]
        public bool noIngameOptions { get; set; } = false;

        public ModSettings()
        {
        }

        /// <summary>
        /// Check for non default values in ModSettings
        /// </summary>
        /// <returns>Returns false if user made changes or true if is default config</returns>
        public bool IsDefaultConfig()
        {
            if (customDependencies != null && customDependencies.Any() ||
                customModFlags != null && customModFlags.Any() ||
                customBuildId != null ||
                customBuildVersion != null ||
                customBuildExec != null ||
                DlcTestTarget != null ||
                EnabledDlcs?.Count > 0 ||
                customCmdLine != null ||
                ignoreGlobalCmd != false
                )
            {
                return false;
            }
            return true;
        }

        /// <summary>
        /// Sets the filepath to the mod folder for the mod settings system, if it is not already set.
        /// </summary>
        /// <param name="modFullPath"></param>
        public void SetInitialFilePath(string modFullPath)
        {
            if (filePath == null)
                filePath = modFullPath + Path.DirectorySeparatorChar + "mod_settings.json";
        }

        /// <summary>
        /// Load mod_settings.json data 
        /// Any new variables must be added here or it will not be loaded
        /// </summary>
        /// <param name="modFolderPath"></param>
        public void Load(string modFolderPath)
        {
            try
            {
                this.filePath = modFolderPath + Path.DirectorySeparatorChar + "mod_settings.json";
                if(File.Exists(filePath))
                {
                    using FileStream jsonFile = new(filePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    var tempSettings = JsonSerializer.Deserialize<ModSettings>(jsonFile)!;
                    jsonFile.Close();
                    if (tempSettings != null)
                    {
                        customDependencies = tempSettings.customDependencies;
                        customModFlags = tempSettings.customModFlags;
                        customBuildId = tempSettings.customBuildId;
                        customBuildVersion= tempSettings.customBuildVersion;
                        customCmdLine = tempSettings.customCmdLine;
                        customBuildExec = tempSettings.customBuildExec;
                        DlcTestTarget = tempSettings.DlcTestTarget;
                        DlcTestTargetVersion = tempSettings.DlcTestTargetVersion;
                        EnabledDlcs = tempSettings.EnabledDlcs;
                        isCompressed = tempSettings.isCompressed;
                        ignoreGlobalCmd = tempSettings.ignoreGlobalCmd;
                        noIngameOptions = tempSettings.noIngameOptions;
                        Log.Add(Log.LogSeverity.Information, "ModSettings.Load()", "Mod settings have been loaded from " + filePath);
                    }
                    
                }
                else
                {
                    //Log.Add(Log.LogSeverity.Information, "ModSettings.Load()", "File mod_settings.json " + filePath + " does not exist.");
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "ModSettings.Load()", ex);
            }
        }

        /// <summary>
        /// Save data to mod_settings.json
        /// </summary>
        private readonly object writeLock = new();

        internal bool TrySetEnabledDlc(string id, string? version)
        {
            lock (writeLock)
            {
                var previous = EnabledDlcs;
                var updated = previous?.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal)
                    ?? new Dictionary<string, string>(StringComparer.Ordinal);
                if (version == null)
                    updated.Remove(id);
                else
                    updated[id] = version;
                EnabledDlcs = updated.Count > 0 ? updated : null;
                if (TrySave()) return true;
                EnabledDlcs = previous;
                return false;
            }
        }

        public void Save() => TrySave();

        internal bool TrySave()
        {
            try
            {
                if(filePath!= null)
                {
                    var encoderSettings = new TextEncoderSettings();
                    encoderSettings.AllowRange(UnicodeRanges.All);

                    var options = new JsonSerializerOptions
                    {
                        Encoder = JavaScriptEncoder.Create(encoderSettings),
                        WriteIndented = true
                    };

                    lock (writeLock)
                        AtomicTextFile.Write(filePath, JsonSerializer.Serialize(this, options));
                    Log.Add(Log.LogSeverity.Information, "ModSettings.Save()", "Mod settings have been saved to "+filePath);
                    return true;
                }
                else
                {
                    Log.Add(Log.LogSeverity.Error, "ModSettings.Save()", "A mod tried to save mod_settings.json to a null filePath, this happens if you try to Save() without calling Load() first.");
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "ModSettings.Save()", ex);
            }
            return false;
        }
    }
}
