using Microsoft.Win32;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.ComponentModel;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TxtConverter.Core;
using TxtConverter.Core.Logic;
using TxtConverter.Core.Logic.Processing;
using TxtConverter.Core.Models;
using TxtConverter.Services;

namespace TxtConverter.Views;

public partial class MainWindow : Window {
    private List<string> _allFoundFiles = new();
    private HashSet<string> _filesSelectedForMerge = new();
    private bool _isProcessing;
    private CancellationTokenSource? _prewarmCts;

    public MainWindow() {
        InitializeComponent();
        SetupPresets();
        LoadPreferences();
        Log(Loc("log_app_ready"));
        Log(Loc("log_credits"));
    }

    private void Window_Loaded(object sender, RoutedEventArgs e) {
        if (!string.IsNullOrWhiteSpace(SourceDirBox.Text) && Directory.Exists(SourceDirBox.Text)) {
            string? detected = PresetManager.Instance.AutoDetectPreset(SourceDirBox.Text);
            if (detected != null && (string?)PresetCombo.SelectedItem != detected) {
                Log($" Auto-detected project type: {detected}");
                PresetCombo.SelectedItem = detected;
            }
            Log(" Auto-scan on startup initiated...");
            Rescan_Click(this, new RoutedEventArgs());
        }

        _ = CheckForUpdatesAsync();
    }

    private async Task CheckForUpdatesAsync() {
        try {
            var result = await UpdateCheckerService.Instance.CheckForUpdatesDetailedAsync();
            if (result.Success && result.IsUpdateAvailable && result.Release != null) {
                Log(string.Format(Loc("log_update_found"), result.Release.TagName));
                Dispatcher.Invoke(() => {
                    var updateWin = new UpdateNotificationWindow(result.Release);
                    updateWin.Owner = this;
                    updateWin.ShowDialog();
                });
            }
            else if (!result.Success && !string.IsNullOrEmpty(result.ErrorMessage)) {
                System.Diagnostics.Debug.WriteLine($"Update check: {result.ErrorMessage}");
            }
        }
        catch (Exception ex) {
            System.Diagnostics.Debug.WriteLine($"Update check failure: {ex.Message}");
        }
    }

    protected override void OnClosing(CancelEventArgs e) {
        if (_isProcessing) {
            e.Cancel = true;
            return;
        }
        _prewarmCts?.Cancel();
        SavePreferences();
        base.OnClosing(e);
    }

    private void SavePreferences() {
        var prefs = PreferenceManager.Instance;
        prefs.SetLastSourceDir(SourceDirBox.Text);
        if (PresetCombo.SelectedItem is string preset) {
            prefs.SetLastPreset(preset);
        }
        prefs.Save();
    }

    private void LoadPreferences() {
        var prefs = PreferenceManager.Instance;
        string lastDir = prefs.GetLastSourceDir();
        if (!string.IsNullOrWhiteSpace(lastDir) && Directory.Exists(lastDir)) {
            SourceDirBox.Text = lastDir;
            RescanBtn.IsEnabled = true;
        }

        string lastPreset = prefs.GetLastPreset();
        if (PresetManager.Instance.HasPreset(lastPreset))
            PresetCombo.SelectedItem = lastPreset;
        else
            PresetCombo.SelectedIndex = 0;
    }

    private void SetupPresets() {
        PresetCombo.Items.Clear();
        foreach (var preset in PresetManager.Instance.GetPresetNames()) {
            PresetCombo.Items.Add(preset);
        }
    }

    private void SelectSource_Click(object sender, RoutedEventArgs e) {
        var dialog = new OpenFolderDialog {
            Title = Loc("ui_source_dir"),
            Multiselect = false
        };

        if (Directory.Exists(SourceDirBox.Text)) {
            dialog.InitialDirectory = SourceDirBox.Text;
        }

        if (dialog.ShowDialog() == true) {
            SetSourceDirectory(dialog.FolderName);
        }
    }

    private void SetSourceDirectory(string path) {
        SourceDirBox.Text = path;
        Log(string.Format(Loc("log_dir_selected"), path));

        string? detected = PresetManager.Instance.AutoDetectPreset(path);
        if (detected != null) {
            Log($" Auto-detected project type: {detected}");
            if ((string?)PresetCombo.SelectedItem == detected) {
                ApplyPreset(detected, log: false);
            }
            else {
                PresetCombo.SelectedItem = detected;
            }
        }
        else {
            Log(" Project type could not be auto-detected. Keeping current preset.");
        }

        Rescan_Click(this, new RoutedEventArgs());
    }

    private void Window_Drop(object sender, DragEventArgs e) {
        if (e.Data.GetDataPresent(DataFormats.FileDrop)) {
            string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (files != null && files.Length == 1 && Directory.Exists(files[0])) {
                SetSourceDirectory(files[0]);
            }
        }
    }

    private void Preset_SelectionChanged(object sender, SelectionChangedEventArgs e) {
        if (PresetCombo.SelectedItem is string presetName) {
            ApplyPreset(presetName, log: true);
        }
    }

    private void ApplyPreset(string presetName, bool log = true) {
        if (presetName != "Manual") {
            ExtensionsBox.Text = PresetManager.Instance.GetExtensionsFor(presetName);
            IgnoredBox.Text = PresetManager.Instance.GetIgnoredFoldersFor(presetName);
            ExclusionsBox.Text = PresetManager.Instance.GetExclusionsFor(presetName);
        }
        if (log) {
            Log(string.Format(Loc("log_preset_selected"), presetName));
        }
        UpdatePresetButtonsState(presetName);
    }

    private void UpdatePresetButtonsState(string presetName) {
        bool isBuiltIn = PresetManager.Instance.IsPresetBuiltIn(presetName);
        DeletePresetBtn.IsEnabled = !isBuiltIn;
        SavePresetBtn.IsEnabled = !isBuiltIn;
    }

    private void SavePreset_Click(object sender, RoutedEventArgs e) {
        if (PresetCombo.SelectedItem is string presetName) {
            if (PresetManager.Instance.IsPresetBuiltIn(presetName)) {
                MessageBox.Show(Loc("msg_preset_builtin_error"), Loc("ui_status_error"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            PresetManager.Instance.AddOrUpdatePreset(presetName, ExtensionsBox.Text, IgnoredBox.Text, ExclusionsBox.Text);
            Log($"Preset '{presetName}' saved successfully.");
        }
    }

    private void AddPreset_Click(object sender, RoutedEventArgs e) {
        var dialog = new PresetNameWindow();
        dialog.Owner = this;
        if (dialog.ShowDialog() == true) {
            string newName = dialog.PresetName;
            if (string.IsNullOrWhiteSpace(newName)) return;

            if (PresetManager.Instance.HasPreset(newName)) {
                MessageBox.Show(Loc("msg_preset_exists"), Loc("ui_status_error"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            PresetManager.Instance.AddOrUpdatePreset(newName, ExtensionsBox.Text, IgnoredBox.Text, ExclusionsBox.Text);
            Log($"New custom preset '{newName}' created successfully.");
            RefreshPresetsCombo(newName);
        }
    }

    private void DeletePreset_Click(object sender, RoutedEventArgs e) {
        if (PresetCombo.SelectedItem is string presetName) {
            if (PresetManager.Instance.IsPresetBuiltIn(presetName)) return;

            var confirmResult = MessageBox.Show(
                string.Format(Loc("msg_preset_confirm_delete"), presetName),
                Loc("ui_settings_close"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question
            );

            if (confirmResult == MessageBoxResult.Yes) {
                PresetManager.Instance.DeletePreset(presetName);
                Log($"Custom preset '{presetName}' deleted successfully.");
                RefreshPresetsCombo("Manual");
            }
        }
    }

    private void RefreshPresetsCombo(string selectPresetName) {
        PresetCombo.SelectionChanged -= Preset_SelectionChanged;
        PresetCombo.Items.Clear();
        foreach (var preset in PresetManager.Instance.GetPresetNames()) {
            PresetCombo.Items.Add(preset);
        }
        PresetCombo.SelectedItem = selectPresetName;
        PresetCombo.SelectionChanged += Preset_SelectionChanged;
        UpdatePresetButtonsState(selectPresetName);
    }

    private async void Rescan_Click(object sender, RoutedEventArgs e) {
        if (string.IsNullOrWhiteSpace(SourceDirBox.Text)) {
            Log(Loc("log_error_no_dir"));
            return;
        }

        SetUiBlocked(true);
        StatusLabel.Text = Loc("ui_status_scanning");
        Log(Loc("log_scanning_start"));
        StatusProgressBar.IsIndeterminate = true;

        try {
            var exts = ExtensionsBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).ToList();
            var ignored = IgnoredBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).ToList();

            string globalIgnoredRaw = PreferenceManager.Instance.GetGlobalIgnoredFolders();
            if (!string.IsNullOrWhiteSpace(globalIgnoredRaw)) {
                var globalIgnored = globalIgnoredRaw.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim());
                ignored = ignored.Union(globalIgnored, StringComparer.OrdinalIgnoreCase).ToList();
            }

            var scanner = new FileScanner(exts, ignored);
            _allFoundFiles = await scanner.ScanAsync(SourceDirBox.Text);

            var localExclusions = ExclusionsBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim());
            string globalExclusionsRaw = PreferenceManager.Instance.GetGlobalExcludedPaths();
            var globalExclusions = globalExclusionsRaw.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim());
            var allExclusions = localExclusions.Union(globalExclusions, StringComparer.OrdinalIgnoreCase).ToList();

            var matcher = new ExclusionMatcher(string.Join(",", allExclusions));
            _filesSelectedForMerge = new HashSet<string>(
                _allFoundFiles.Where(file => !matcher.IsExcluded(file, SourceDirBox.Text))
            );

            Log(string.Format(Loc("log_scan_complete"), _allFoundFiles.Count));
            Log(string.Format(Loc("log_files_selected"), _filesSelectedForMerge.Count, _allFoundFiles.Count));

            UpdateButtonsState();
            PrewarmFiles(_allFoundFiles);
        }
        catch (Exception ex) {
            Log(string.Format(Loc("log_scan_error"), ex.Message));
        }
        finally {
            SetUiBlocked(false);
            StatusProgressBar.IsIndeterminate = false;
            StatusLabel.Text = Loc("ui_status_waiting");
        }
    }

    private void PrewarmFiles(List<string> files) {
        _prewarmCts?.Cancel();
        _prewarmCts = new CancellationTokenSource();
        var ct = _prewarmCts.Token;
        var filesList = files.ToList();

        Task.Run(() => {
            try {
                Parallel.ForEach(filesList, new ParallelOptions {
                    MaxDegreeOfParallelism = Environment.ProcessorCount,
                    CancellationToken = ct
                }, file => {
                    if (ct.IsCancellationRequested) return;
                    try {
                        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 8192, FileOptions.SequentialScan);
                        var buffer = new byte[Math.Min(fs.Length, 65536)];
                        _ = fs.Read(buffer, 0, buffer.Length);
                    }
                    catch { }
                });
            }
            catch (OperationCanceledException) { }
            catch { }
        }, ct);
    }

    private void SelectFiles_Click(object sender, RoutedEventArgs e) {
        if (_allFoundFiles.Count == 0) return;

        var dialog = new SelectionWindow(_allFoundFiles, _filesSelectedForMerge, SourceDirBox.Text);
        dialog.Owner = this;
        if (dialog.ShowDialog() == true && dialog.Result != null) {
            _filesSelectedForMerge = dialog.Result;
            Log(string.Format(Loc("log_files_selected"), _filesSelectedForMerge.Count, _allFoundFiles.Count));
        }
    }

    private async void Convert_Click(object sender, RoutedEventArgs e) {
        if (_allFoundFiles.Count == 0) {
            Log(Loc("log_no_files"));
            return;
        }

        SetUiBlocked(true);
        LogBox.Clear();
        Log(Loc("log_conversion_start"));
        StatusLabel.Text = Loc("ui_status_converting");
        StatusProgressBar.IsIndeterminate = false;
        StatusProgressBar.Value = 0;

        DateTime startTime = DateTime.Now;

        try {
            var ignored = IgnoredBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).ToList();
            string globalIgnoredRaw = PreferenceManager.Instance.GetGlobalIgnoredFolders();
            if (!string.IsNullOrWhiteSpace(globalIgnoredRaw)) {
                var globalIgnored = globalIgnoredRaw.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim());
                ignored = ignored.Union(globalIgnored, StringComparer.OrdinalIgnoreCase).ToList();
            }

            var prefs = PreferenceManager.Instance;
            CompressionOptions compOpts = prefs.GetCompressionOptions();

            var orchestrator = new ConversionOrchestrator(
                SourceDirBox.Text,
                _allFoundFiles,
                _filesSelectedForMerge,
                ignored,
                prefs.GetGenerateStructure(),
                prefs.GetCompactMode(),
                compOpts,
                prefs.GetGenerateMerged()
            );

            var progress = new Progress<double>(p => StatusProgressBar.Value = p);
            var status = new Progress<string>(s => StatusLabel.Text = s);

            await orchestrator.RunAsync(progress, status);

            Log("====================");
            Log(Loc("log_conversion_success"));
            Log("====================");
            Log(string.Format(Loc("log_result_path"), Path.Combine(SourceDirBox.Text, ProjectConstants.OutputDirName)));
            StatusLabel.Text = Loc("ui_status_done");

            TimeSpan duration = DateTime.Now - startTime;
            TelemetryService.Instance.TrackEvent("conversion_completed", new Dictionary<string, object> {
                { "files_processed", _allFoundFiles.Count },
                { "files_merged", _filesSelectedForMerge.Count },
                { "duration_ms", (long)duration.TotalMilliseconds },
                { "preset", PresetCombo.SelectedItem?.ToString() ?? "Unknown" },
                { "compression", compOpts.ToTelemetryString() }
            });
        }
        catch (Exception ex) {
            Log(string.Format(Loc("log_conversion_error"), ex.Message));
            StatusLabel.Text = Loc("ui_status_error");

            TelemetryService.Instance.TrackEvent("conversion_failed", new Dictionary<string, object> {
                { "error_message", ex.Message }
            });
        }
        finally {
            SetUiBlocked(false);
            StatusProgressBar.Value = 1;
        }
    }

    private void SetUiBlocked(bool isBlocked) {
        _isProcessing = isBlocked;
        SelectSourceBtn.IsEnabled = !isBlocked;
        PresetCombo.IsEnabled = !isBlocked;
        RescanBtn.IsEnabled = !isBlocked && !string.IsNullOrEmpty(SourceDirBox.Text);
        ConvertBtn.IsEnabled = !isBlocked && _allFoundFiles.Count > 0;
        SelectFilesBtn.IsEnabled = !isBlocked && _allFoundFiles.Count > 0;
        ConversionSettingsBtn.IsEnabled = !isBlocked && _allFoundFiles.Count > 0;

        if (isBlocked) Mouse.OverrideCursor = Cursors.Wait;
        else Mouse.OverrideCursor = null;
    }

    private void UpdateButtonsState() {
        bool hasFiles = _allFoundFiles.Count > 0;
        bool hasDir = !string.IsNullOrEmpty(SourceDirBox.Text);
        RescanBtn.IsEnabled = hasDir;
        SelectFilesBtn.IsEnabled = hasFiles;
        ConversionSettingsBtn.IsEnabled = hasFiles;
        ConvertBtn.IsEnabled = hasFiles;
    }

    private void Log(string message) {
        LogBox.AppendText(message + Environment.NewLine);
        LogBox.ScrollToEnd();
    }

    private string Loc(string key) => LanguageManager.Instance.GetString(key);

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e) {
        if (e.ChangedButton == MouseButton.Left) DragMove();
    }

    private void Settings_Click(object? sender, RoutedEventArgs? e) {
        var settingsWin = new SettingsWindow();
        settingsWin.Owner = this;
        settingsWin.ShowDialog();
        if (!string.IsNullOrWhiteSpace(SourceDirBox.Text)) {
            Rescan_Click(this, new RoutedEventArgs());
        }
    }

    private void ConversionSettings_Click(object sender, RoutedEventArgs e) {
        var dialog = new ConversionSettingsWindow();
        dialog.Owner = this;
        if (dialog.ShowDialog() == true) {
            Log("⚙ Conversion Settings Updated.");
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}