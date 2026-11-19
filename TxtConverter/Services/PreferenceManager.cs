using System;
using System.IO;
using System.Text.Json;
using System.Collections.Generic;
using TxtConverter.Core;
using TxtConverter.Core.Enums;

namespace TxtConverter.Services;

public class PresetModel {
    public string Name { get; set; } = string.Empty;
    public string Extensions { get; set; } = string.Empty;
    public string IgnoredFolders { get; set; } = string.Empty;
    public string Exclusions { get; set; } = string.Empty;
}

public class AppSettings {
    public string Language { get; set; } = ProjectConstants.LangEn;
    public string LastSourceDir { get; set; } = string.Empty;
    public string LastPreset { get; set; } = "Unity Engine";
    public bool GenerateStructure { get; set; } = false;
    public bool CompactMode { get; set; } = true;
    public bool GenerateMerged { get; set; } = true;
    public CompressionLevel Compression { get; set; } = CompressionLevel.Smart;

    // Telemetry & Installation
    public string InstallationId { get; set; } = string.Empty;
    public bool IsTelemetryEnabled { get; set; } = true;

    // Global Settings
    public string GlobalIgnoredFolders { get; set; } = string.Empty;
    public string GlobalExcludedPaths { get; set; } = string.Empty;
    public List<PresetModel> CustomPresets { get; set; } = new();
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

    public void Load() {
        lock (_fileLock) {
            if (File.Exists(_settingsPath)) {
                try {
                    string json = File.ReadAllText(_settingsPath);
                    var options = new JsonSerializerOptions {
                        PropertyNameCaseInsensitive = true,
                        AllowTrailingCommas = true,
                        ReadCommentHandling = JsonCommentHandling.Skip
                    };
                    var loaded = JsonSerializer.Deserialize<AppSettings>(json, options);
                    if (loaded != null) {
                        _settings = loaded;
                    }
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
                LastSourceDir = _settings.LastSourceDir,
                LastPreset = _settings.LastPreset,
                GenerateStructure = _settings.GenerateStructure,
                CompactMode = _settings.CompactMode,
                GenerateMerged = _settings.GenerateMerged,
                Compression = _settings.Compression,
                InstallationId = _settings.InstallationId,
                IsTelemetryEnabled = _settings.IsTelemetryEnabled,
                GlobalIgnoredFolders = _settings.GlobalIgnoredFolders,
                GlobalExcludedPaths = _settings.GlobalExcludedPaths,
                CustomPresets = _settings.CustomPresets != null ? new List<PresetModel>(_settings.CustomPresets) : new List<PresetModel>()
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
    public CompressionLevel GetCompressionLevel() => _settings.Compression;
    public void SetCompressionLevel(CompressionLevel level) { _settings.Compression = level; Save(); }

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