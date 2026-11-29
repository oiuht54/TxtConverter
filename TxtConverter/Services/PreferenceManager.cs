using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using TxtConverter.Core;
using TxtConverter.Core.Models;

namespace TxtConverter.Services;

public class PresetModel {
    public string Name { get; set; } = string.Empty;
    public string Extensions { get; set; } = string.Empty;
    public string IgnoredFolders { get; set; } = string.Empty;
    public string Exclusions { get; set; } = string.Empty;
}

public class AppSettings {
    public string Language { get; set; } = ProjectConstants.LangEn;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TokenizerProfile TokenizerProfile { get; set; } = TokenizerProfile.OpenAiO200k;

    public string LastSourceDir { get; set; } = string.Empty;
    public string LastPreset { get; set; } = "Unity Engine";
    public bool GenerateStructure { get; set; } = false;
    public bool CompactMode { get; set; } = true;
    public bool GenerateMerged { get; set; } = true;
    public bool CompressionEnabled { get; set; } = true;
    public bool CompactWhitespace { get; set; } = true;
    public bool OptimizeEngineScenes { get; set; } = true;
    public bool StripGeometryBlobs { get; set; } = true;
    public bool CompactJson { get; set; } = true;
    public bool StripComments { get; set; } = false;

    // Telemetry & Installation
    public string InstallationId { get; set; } = string.Empty;
    public bool IsTelemetryEnabled { get; set; } = true;

    // Global Settings
    public string GlobalIgnoredFolders { get; set; } = string.Empty;
    public string GlobalExcludedPaths { get; set; } = string.Empty;
    public List<PresetModel> CustomPresets { get; set; } = new();

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public class PreferenceManager {
    private static PreferenceManager? _instance;
    public static PreferenceManager Instance => _instance ??= new PreferenceManager();

    private AppSettings _settings;
    private readonly string _settingsPath;
    private readonly object _fileLock = new object();

    private PreferenceManager() {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string folder = Path.Combine(appData, ProjectConstants.AppDataFolderName);
        Directory.CreateDirectory(folder);
        _settingsPath = Path.Combine(folder, ProjectConstants.SettingsFileName);
        _settings = new AppSettings();
    }

    /// <summary>Absolute path of the settings.json file (shared by the GUI and the CLI).</summary>
    public string SettingsPath => _settingsPath;

    public static AppSettings DeserializeSettings(string json) {
        if (string.IsNullOrWhiteSpace(json)) {
            return new AppSettings();
        }

        var options = new JsonSerializerOptions {
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip
        };

        var loaded = JsonSerializer.Deserialize<AppSettings>(json, options) ?? new AppSettings();
        loaded.CustomPresets ??= new List<PresetModel>();

        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
        });

        if (doc.RootElement.ValueKind == JsonValueKind.Object) {
            bool hasCompressionEnabled = false;
            foreach (var prop in doc.RootElement.EnumerateObject()) {
                if (prop.Name.Equals("CompressionEnabled", StringComparison.OrdinalIgnoreCase)) {
                    hasCompressionEnabled = true;
                    break;
                }
            }

            if (!hasCompressionEnabled && loaded.ExtensionData != null) {
                foreach (var kvp in loaded.ExtensionData) {
                    if (!kvp.Key.Equals("Compression", StringComparison.OrdinalIgnoreCase)) continue;
                    JsonElement el = kvp.Value;
                    if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int num)) {
                        loaded.CompressionEnabled = num != 0;
                    }
                    else if (el.ValueKind == JsonValueKind.String) {
                        string s = (el.GetString() ?? string.Empty).Trim();
                        loaded.CompressionEnabled =
                            !s.Equals("none", StringComparison.OrdinalIgnoreCase) &&
                            !s.Equals("off", StringComparison.OrdinalIgnoreCase) &&
                            !s.Equals("false", StringComparison.OrdinalIgnoreCase);
                    }
                    else if (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False) {
                        loaded.CompressionEnabled = el.GetBoolean();
                    }
                    break;
                }
            }
        }

        loaded.ExtensionData = null;
        return loaded;
    }

    public void Load() {
        lock (_fileLock) {
            if (File.Exists(_settingsPath)) {
                try {
                    string json = File.ReadAllText(_settingsPath);
                    _settings = DeserializeSettings(json);
                }
                catch {
                    _settings = new AppSettings();
                }
            }

            if (string.IsNullOrEmpty(_settings.InstallationId)) {
                _settings.InstallationId = Guid.NewGuid().ToString();
                SaveInternal();
            }
        }
    }

    public void Save() {
        lock (_fileLock) {
            SaveInternal();
        }
    }

    private void SaveInternal() {
        try {
            var settingsClone = new AppSettings {
                Language = _settings.Language,
                TokenizerProfile = _settings.TokenizerProfile,
                LastSourceDir = _settings.LastSourceDir,
                LastPreset = _settings.LastPreset,
                GenerateStructure = _settings.GenerateStructure,
                CompactMode = _settings.CompactMode,
                GenerateMerged = _settings.GenerateMerged,
                CompressionEnabled = _settings.CompressionEnabled,
                CompactWhitespace = _settings.CompactWhitespace,
                OptimizeEngineScenes = _settings.OptimizeEngineScenes,
                StripGeometryBlobs = _settings.StripGeometryBlobs,
                CompactJson = _settings.CompactJson,
                StripComments = _settings.StripComments,
                InstallationId = _settings.InstallationId,
                IsTelemetryEnabled = _settings.IsTelemetryEnabled,
                GlobalIgnoredFolders = _settings.GlobalIgnoredFolders,
                GlobalExcludedPaths = _settings.GlobalExcludedPaths,
                CustomPresets = _settings.CustomPresets != null ? new List<PresetModel>(_settings.CustomPresets) : new List<PresetModel>(),
                ExtensionData = null
            };
            var options = new JsonSerializerOptions { WriteIndented = true };
            string json = JsonSerializer.Serialize(settingsClone, options);
            File.WriteAllText(_settingsPath, json);
        }
        catch { }
    }

    // --- Getters / Setters ---
    public string GetLanguage() => _settings.Language;
    public void SetLanguage(string lang) { _settings.Language = lang; Save(); }

    public TokenizerProfile GetTokenizerProfile() => _settings.TokenizerProfile;
    public void SetTokenizerProfile(TokenizerProfile profile) { _settings.TokenizerProfile = profile; Save(); }

    public string GetLastSourceDir() => _settings.LastSourceDir;
    public void SetLastSourceDir(string path) { _settings.LastSourceDir = path; Save(); }

    public string GetLastPreset() => _settings.LastPreset;
    public void SetLastPreset(string preset) { _settings.LastPreset = preset; Save(); }

    public bool GetGenerateStructure() => _settings.GenerateStructure;
    public void SetGenerateStructure(bool val) { _settings.GenerateStructure = val; Save(); }

    public bool GetCompactMode() => _settings.CompactMode;
    public void SetCompactMode(bool val) { _settings.CompactMode = val; Save(); }

    public bool GetGenerateMerged() => _settings.GenerateMerged;
    public void SetGenerateMerged(bool val) { _settings.GenerateMerged = val; Save(); }

    public bool GetCompressionEnabled() => _settings.CompressionEnabled;
    public void SetCompressionEnabled(bool val) { _settings.CompressionEnabled = val; Save(); }

    public bool GetCompactWhitespace() => _settings.CompactWhitespace;
    public void SetCompactWhitespace(bool val) { _settings.CompactWhitespace = val; Save(); }

    public bool GetOptimizeEngineScenes() => _settings.OptimizeEngineScenes;
    public void SetOptimizeEngineScenes(bool val) { _settings.OptimizeEngineScenes = val; Save(); }

    public bool GetStripGeometryBlobs() => _settings.StripGeometryBlobs;
    public void SetStripGeometryBlobs(bool val) { _settings.StripGeometryBlobs = val; Save(); }

    public bool GetCompactJson() => _settings.CompactJson;
    public void SetCompactJson(bool val) { _settings.CompactJson = val; Save(); }

    public bool GetStripComments() => _settings.StripComments;
    public void SetStripComments(bool val) { _settings.StripComments = val; Save(); }

    public CompressionOptions GetCompressionOptions() => new(
        Enabled: _settings.CompressionEnabled,
        CompactWhitespace: _settings.CompactWhitespace,
        OptimizeEngineScenes: _settings.OptimizeEngineScenes,
        StripGeometryBlobs: _settings.StripGeometryBlobs,
        CompactJson: _settings.CompactJson,
        StripComments: _settings.StripComments
    );

    public void SetCompressionOptions(CompressionOptions opts) {
        _settings.CompressionEnabled = opts.Enabled;
        _settings.CompactWhitespace = opts.CompactWhitespace;
        _settings.OptimizeEngineScenes = opts.OptimizeEngineScenes;
        _settings.StripGeometryBlobs = opts.StripGeometryBlobs;
        _settings.CompactJson = opts.CompactJson;
        _settings.StripComments = opts.StripComments;
        Save();
    }

    public string GetInstallationId() => _settings.InstallationId;
    public bool GetTelemetryEnabled() => _settings.IsTelemetryEnabled;
    public void SetTelemetryEnabled(bool enabled) { _settings.IsTelemetryEnabled = enabled; Save(); }

    // Custom Preset, Global Ignores & Exclusions
    public string GetGlobalIgnoredFolders() => _settings.GlobalIgnoredFolders;
    public void SetGlobalIgnoredFolders(string val) { _settings.GlobalIgnoredFolders = val; Save(); }

    public string GetGlobalExcludedPaths() => _settings.GlobalExcludedPaths;
    public void SetGlobalExcludedPaths(string val) { _settings.GlobalExcludedPaths = val; Save(); }

    public List<PresetModel> GetCustomPresets() => _settings.CustomPresets;
    public void SetCustomPresets(List<PresetModel> list) { _settings.CustomPresets = list; Save(); }
}