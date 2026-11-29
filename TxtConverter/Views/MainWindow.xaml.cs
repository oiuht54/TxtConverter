using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TxtConverter.Core;
using TxtConverter.Core.Logic;
using TxtConverter.Core.Logic.Processing;
using TxtConverter.Core.Logic.Tokens;
using TxtConverter.Core.Models;
using TxtConverter.Services;

namespace TxtConverter.Views;

public partial class MainWindow : Window {
    private static readonly Brush EmptySummaryBrush = CreateFrozenBrush(0x88, 0x88, 0x88);
    private static readonly Brush ActiveSummaryBrush = CreateFrozenBrush(0x4E, 0xC9, 0xB0);

    private List<string> _allFoundFiles = new();
    private HashSet<string> _filesSelectedForMerge = new(StringComparer.OrdinalIgnoreCase);
    private bool _isProcessing;
    private ProjectTokenAnalysisResult? _tokenAnalysis;
    private CancellationTokenSource? _analysisCts;
    private ReportOverheadPlan? _overheadPlan;
    private ReportOverheadPlan? _rawOverheadPlan;
    private List<string> _lastIgnoredFolders = new();
    private long? _lastExactMergedTokens;

    public MainWindow() {
        InitializeComponent();
        SetupPresets();
        LoadPreferences();
        UpdateTokenSummaryIndicator();
        Log(Loc("log_app_ready"));
        Log(Loc("log_credits"));
    }

    private static Brush CreateFrozenBrush(byte r, byte g, byte b) {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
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
        _analysisCts?.Cancel();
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

    private List<string> GetEffectiveIgnoredFolders() {
        var ignored = IgnoredBox.Text
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();
        string globalIgnoredRaw = PreferenceManager.Instance.GetGlobalIgnoredFolders();
        if (!string.IsNullOrWhiteSpace(globalIgnoredRaw)) {
            var globalIgnored = globalIgnoredRaw
                .Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim())
                .Where(p => p.Length > 0);
            ignored = ignored.Union(globalIgnored, StringComparer.OrdinalIgnoreCase).ToList();
        }
        return ignored;
    }

    private void RebuildOverheadPlans(CompressionOptions compOpts) {
        if (_allFoundFiles.Count == 0) {
            _overheadPlan = null;
            _rawOverheadPlan = null;
            return;
        }
        var prefs = PreferenceManager.Instance;
        TokenizerProfile profile = prefs.GetTokenizerProfile();
        bool genStructure = prefs.GetGenerateStructure();
        bool compactMode = prefs.GetCompactMode();
        bool genMerged = prefs.GetGenerateMerged();

        _overheadPlan = ReportTokenEstimator.BuildPlan(
            SourceDirBox.Text,
            _allFoundFiles,
            _filesSelectedForMerge,
            _lastIgnoredFolders,
            compOpts,
            genStructure,
            compactMode,
            genMerged,
            profile);

        _rawOverheadPlan = (compOpts.Enabled && genMerged)
            ? ReportTokenEstimator.BuildPlan(
                SourceDirBox.Text,
                _allFoundFiles,
                _filesSelectedForMerge,
                _lastIgnoredFolders,
                CompressionOptions.Disabled,
                genStructure,
                compactMode,
                generateMerged: true,
                profile)
            : null;
    }

    private string GetProfileShortLabel(TokenizerProfile profile) {
        string key = profile switch {
            TokenizerProfile.GoogleGemini => "ui_tokenizer_short_gemini",
            TokenizerProfile.AnthropicClaude => "ui_tokenizer_short_claude",
            _ => "ui_tokenizer_short_openai"
        };
        string localized = Loc(key);
        return localized.StartsWith("!") && localized.EndsWith("!")
            ? TokenCounter.GetShortLabel(profile)
            : localized;
    }

    private void UpdateTokenSummaryIndicator() {
        TokenizerProfileBadge.Text = GetProfileShortLabel(PreferenceManager.Instance.GetTokenizerProfile());
        if (_allFoundFiles.Count == 0 || _tokenAnalysis == null) {
            TokenSummaryText.Text = Loc("ui_tokens_summary_empty");
            TokenSummaryText.Foreground = EmptySummaryBrush;
            return;
        }

        TokenizerProfile profile = _tokenAnalysis.Profile;
        CompressionOptions compOpts = PreferenceManager.Instance.GetCompressionOptions();
        (long rawContent, long procContent) = _tokenAnalysis.SumFor(_filesSelectedForMerge);

        long displayProcessed = _lastExactMergedTokens
            ?? (_overheadPlan != null ? _overheadPlan.EstimateMergedTokens(_filesSelectedForMerge, _tokenAnalysis) : procContent);
        long displayRaw = _rawOverheadPlan != null
            ? _rawOverheadPlan.EstimateMergedTokens(_filesSelectedForMerge.Count, rawContent)
            : rawContent;

        TokenSummaryText.Foreground = ActiveSummaryBrush;
        if (compOpts.Enabled && displayRaw > displayProcessed) {
            double saved = TokenCounter.CalculateSavingsPercent(displayRaw, displayProcessed);
            TokenSummaryText.Text = string.Format(
                Loc("ui_tokens_summary_selected_saved"),
                _filesSelectedForMerge.Count,
                _allFoundFiles.Count,
                TokenCounter.FormatCount(displayProcessed, profile),
                TokenCounter.FormatCount(displayRaw, profile),
                saved.ToString("0.0", CultureInfo.InvariantCulture));
        }
        else {
            TokenSummaryText.Text = string.Format(
                Loc("ui_tokens_summary_selected"),
                _filesSelectedForMerge.Count,
                _allFoundFiles.Count,
                TokenCounter.FormatCount(displayProcessed, profile));
        }
    }

    private void LogReportTokenSummaryLines(CompressionOptions compOpts) {
        if (_tokenAnalysis == null || _allFoundFiles.Count == 0) return;

        TokenizerProfile profile = _tokenAnalysis.Profile;
        string profileLabel = GetProfileShortLabel(profile);
        (long rawSel, long procSel) = _tokenAnalysis.SumFor(_filesSelectedForMerge);
        long estTotal = _overheadPlan != null
            ? _overheadPlan.EstimateMergedTokens(_filesSelectedForMerge, _tokenAnalysis)
            : procSel;
        long estRaw = _rawOverheadPlan != null
            ? _rawOverheadPlan.EstimateMergedTokens(_filesSelectedForMerge.Count, rawSel)
            : rawSel;
        long overhead = Math.Max(0, estTotal - procSel);

        if (PreferenceManager.Instance.GetGenerateMerged()) {
            if (compOpts.Enabled && estRaw > estTotal) {
                double saved = TokenCounter.CalculateSavingsPercent(estRaw, estTotal);
                Log(string.Format(
                    Loc("log_tokens_estimated_report_saved"),
                    profileLabel,
                    TokenCounter.FormatCount(estTotal, profile),
                    TokenCounter.FormatCount(estRaw, profile),
                    saved.ToString("0.0", CultureInfo.InvariantCulture)));
            }
            else {
                Log(string.Format(
                    Loc("log_tokens_estimated_report"),
                    profileLabel,
                    TokenCounter.FormatCount(estTotal, profile)));
            }
            Log(string.Format(
                Loc("log_tokens_report_breakdown"),
                TokenCounter.FormatCount(procSel, profile),
                TokenCounter.FormatCount(overhead, profile)));
        }
        else {
            if (compOpts.Enabled && rawSel > procSel) {
                double saved = TokenCounter.CalculateSavingsPercent(rawSel, procSel);
                Log(string.Format(
                    Loc("log_tokens_scan_summary_saved"),
                    TokenCounter.FormatCount(procSel, profile),
                    TokenCounter.FormatCount(rawSel, profile),
                    saved.ToString("0.0", CultureInfo.InvariantCulture)));
            }
            else {
                Log(string.Format(Loc("log_tokens_scan_summary"), TokenCounter.FormatCount(procSel, profile)));
            }
        }
    }

    private void LogScanTokenSummary(CompressionOptions compOpts) {
        if (_tokenAnalysis == null || _allFoundFiles.Count == 0) return;

        TokenizerProfile profile = _tokenAnalysis.Profile;
        LogReportTokenSummaryLines(compOpts);

        if (_filesSelectedForMerge.Count < _allFoundFiles.Count) {
            Log(string.Format(Loc("log_tokens_scan_total"), TokenCounter.FormatCount(_tokenAnalysis.TotalProcessedTokens, profile)));
        }

        var topFiles = _tokenAnalysis.GetTopLargest(count: 5);
        if (topFiles.Count > 0) {
            Log(string.Format(Loc("log_tokens_top_files"), topFiles.Count));
            for (int i = 0; i < topFiles.Count; i++) {
                string rel = Path.GetRelativePath(SourceDirBox.Text, topFiles[i].FilePath).Replace('\\', '/');
                string tag = _filesSelectedForMerge.Contains(topFiles[i].FilePath) ? "[F]" : "[E]";
                string rawNote = compOpts.Enabled && topFiles[i].RawTokens > topFiles[i].ProcessedTokens
                    ? $" (raw: {TokenCounter.FormatCount(topFiles[i].RawTokens, profile)})"
                    : string.Empty;
                Log($"  {i + 1}. {rel} {tag} — {TokenCounter.FormatCount(topFiles[i].ProcessedTokens, profile)} tokens{rawNote}");
            }
        }
    }

    private async Task RunTokenAnalysisAsync(CompressionOptions compOpts) {
        _lastExactMergedTokens = null;
        _analysisCts?.Cancel();
        _analysisCts?.Dispose();
        _analysisCts = new CancellationTokenSource();
        StatusLabel.Text = Loc("ui_status_counting_tokens");
        StatusProgressBar.IsIndeterminate = false;
        StatusProgressBar.Value = 0;
        var tokenProgress = new Progress<double>(p => StatusProgressBar.Value = p);
        TokenizerProfile profile = PreferenceManager.Instance.GetTokenizerProfile();
        _tokenAnalysis = await ProjectTokenAnalyzer.AnalyzeAsync(
            _allFoundFiles,
            compOpts,
            tokenProgress,
            _analysisCts.Token,
            tokenizerProfile: profile);
        RebuildOverheadPlans(compOpts);
    }

    private async Task RecalculateTokensPreservingSelectionAsync() {
        SetUiBlocked(true);
        _lastExactMergedTokens = null;
        _tokenAnalysis = null;
        _overheadPlan = null;
        _rawOverheadPlan = null;
        UpdateTokenSummaryIndicator();
        try {
            CompressionOptions compOpts = PreferenceManager.Instance.GetCompressionOptions();
            await RunTokenAnalysisAsync(compOpts);
            UpdateTokenSummaryIndicator();
            LogScanTokenSummary(compOpts);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) {
            Log(string.Format(Loc("log_scan_error"), ex.Message));
        }
        finally {
            SetUiBlocked(false);
            StatusProgressBar.IsIndeterminate = false;
            StatusProgressBar.Value = 0;
            StatusLabel.Text = Loc("ui_status_waiting");
        }
    }

    private async void Rescan_Click(object sender, RoutedEventArgs e) {
        if (string.IsNullOrWhiteSpace(SourceDirBox.Text)) {
            Log(Loc("log_error_no_dir"));
            return;
        }
        SetUiBlocked(true);
        _lastExactMergedTokens = null;
        _tokenAnalysis = null;
        _overheadPlan = null;
        _rawOverheadPlan = null;
        UpdateTokenSummaryIndicator();
        StatusLabel.Text = Loc("ui_status_scanning");
        Log(Loc("log_scanning_start"));
        StatusProgressBar.IsIndeterminate = true;

        try {
            var exts = ExtensionsBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).ToList();
            var ignored = GetEffectiveIgnoredFolders();
            _lastIgnoredFolders = ignored;

            var scanner = new FileScanner(exts, ignored);
            _allFoundFiles = await scanner.ScanAsync(SourceDirBox.Text);

            var localExclusions = ExclusionsBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim());
            string globalExclusionsRaw = PreferenceManager.Instance.GetGlobalExcludedPaths();
            var globalExclusions = globalExclusionsRaw.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim());
            var allExclusions = localExclusions.Union(globalExclusions, StringComparer.OrdinalIgnoreCase).ToList();

            var matcher = new ExclusionMatcher(string.Join(",", allExclusions));
            _filesSelectedForMerge = new HashSet<string>(
                _allFoundFiles.Where(file => !matcher.IsExcluded(file, SourceDirBox.Text)),
                StringComparer.OrdinalIgnoreCase
            );

            Log(string.Format(Loc("log_scan_complete"), _allFoundFiles.Count));
            Log(string.Format(Loc("log_files_selected"), _filesSelectedForMerge.Count, _allFoundFiles.Count));
            UpdateButtonsState();

            if (_allFoundFiles.Count > 0) {
                var compOpts = PreferenceManager.Instance.GetCompressionOptions();
                await RunTokenAnalysisAsync(compOpts);
                UpdateTokenSummaryIndicator();
                LogScanTokenSummary(compOpts);
            }
            else {
                UpdateTokenSummaryIndicator();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) {
            Log(string.Format(Loc("log_scan_error"), ex.Message));
        }
        finally {
            SetUiBlocked(false);
            StatusProgressBar.IsIndeterminate = false;
            StatusProgressBar.Value = 0;
            StatusLabel.Text = Loc("ui_status_waiting");
        }
    }

    private void SelectFiles_Click(object sender, RoutedEventArgs e) {
        if (_allFoundFiles.Count == 0) return;
        var dialog = new SelectionWindow(_allFoundFiles, _filesSelectedForMerge, SourceDirBox.Text, _tokenAnalysis?.ByFile, _overheadPlan);
        dialog.Owner = this;
        if (dialog.ShowDialog() == true && dialog.Result != null) {
            _filesSelectedForMerge = dialog.Result;
            _lastExactMergedTokens = null;
            Log(string.Format(Loc("log_files_selected"), _filesSelectedForMerge.Count, _allFoundFiles.Count));
            if (_tokenAnalysis != null) {
                CompressionOptions compOpts = PreferenceManager.Instance.GetCompressionOptions();
                RebuildOverheadPlans(compOpts);
                LogReportTokenSummaryLines(compOpts);
            }
            UpdateTokenSummaryIndicator();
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
            var ignored = GetEffectiveIgnoredFolders();
            _lastIgnoredFolders = ignored;

            var prefs = PreferenceManager.Instance;
            CompressionOptions compOpts = prefs.GetCompressionOptions();
            TokenizerProfile profile = prefs.GetTokenizerProfile();

            var orchestrator = new ConversionOrchestrator(
                SourceDirBox.Text,
                _allFoundFiles,
                _filesSelectedForMerge,
                ignored,
                prefs.GetGenerateStructure(),
                prefs.GetCompactMode(),
                compOpts,
                prefs.GetGenerateMerged(),
                outputDirectory: null,
                tokenizerProfile: profile
            );

            var progress = new Progress<double>(p => StatusProgressBar.Value = p);
            var status = new Progress<string>(s => StatusLabel.Text = s);
            ConversionSummary summary = await orchestrator.RunAsync(progress, status);

            _lastExactMergedTokens = summary.MergedReportTokens;
            UpdateTokenSummaryIndicator();

            Log("====================");
            Log(Loc("log_conversion_success"));
            Log("====================");
            Log(string.Format(Loc("log_result_path"), Path.Combine(SourceDirBox.Text, ProjectConstants.OutputDirName)));

            if (compOpts.Enabled && summary.SelectedRawTokens > summary.SelectedProcessedTokens) {
                double saved = TokenCounter.CalculateSavingsPercent(summary.SelectedRawTokens, summary.SelectedProcessedTokens);
                Log(string.Format(
                    Loc("log_tokens_scan_summary_saved"),
                    TokenCounter.FormatCount(summary.SelectedProcessedTokens, summary.TokenizerProfile),
                    TokenCounter.FormatCount(summary.SelectedRawTokens, summary.TokenizerProfile),
                    saved.ToString("0.0", CultureInfo.InvariantCulture)));
            }
            else {
                Log(string.Format(
                    Loc("log_tokens_scan_summary"),
                    TokenCounter.FormatCount(summary.SelectedProcessedTokens, summary.TokenizerProfile)));
            }

            string profileLabel = GetProfileShortLabel(summary.TokenizerProfile);
            if (summary.MergedReportTokens.HasValue) {
                Log($"{string.Format(Loc("log_tokens_merged_report"), TokenCounter.FormatCount(summary.MergedReportTokens.Value, summary.TokenizerProfile))} ({profileLabel})");
            }
            else {
                Log($"{string.Format(Loc("log_tokens_per_file_total"), TokenCounter.FormatCount(summary.PerFileTotalTokens, summary.TokenizerProfile))} ({profileLabel})");
            }

            if (summary.TopLargestFiles.Count > 0) {
                Log(string.Format(Loc("log_tokens_top_files"), summary.TopLargestFiles.Count));
                for (int i = 0; i < summary.TopLargestFiles.Count; i++) {
                    FileTokenMetrics item = summary.TopLargestFiles[i];
                    string rel = Path.GetRelativePath(SourceDirBox.Text, item.FilePath).Replace('\\', '/');
                    string tag = _filesSelectedForMerge.Contains(item.FilePath) ? "[F]" : "[E]";
                    string rawNote = compOpts.Enabled && item.RawTokens > item.ProcessedTokens
                        ? $" (raw: {TokenCounter.FormatCount(item.RawTokens, summary.TokenizerProfile)})"
                        : string.Empty;
                    Log($"  {i + 1}. {rel} {tag} — {TokenCounter.FormatCount(item.ProcessedTokens, summary.TokenizerProfile)} tokens{rawNote}");
                }
            }

            StatusLabel.Text = Loc("ui_status_done");

            TimeSpan duration = DateTime.Now - startTime;
            TelemetryService.Instance.TrackEvent("conversion_completed", new Dictionary<string, object> {
                { "files_processed", _allFoundFiles.Count },
                { "files_merged", _filesSelectedForMerge.Count },
                { "duration_ms", (long)duration.TotalMilliseconds },
                { "preset", PresetCombo.SelectedItem?.ToString() ?? "Unknown" },
                { "compression", compOpts.ToTelemetryString() },
                { "tokenizer", TokenCounter.ToConfigKey(summary.TokenizerProfile) },
                { "tokens_selected", summary.SelectedProcessedTokens },
                { "tokens_merged_report", summary.MergedReportTokens ?? 0 }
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

    private async void Settings_Click(object? sender, RoutedEventArgs? e) {
        var settingsWin = new SettingsWindow();
        settingsWin.Owner = this;
        settingsWin.ShowDialog();
        if (!string.IsNullOrWhiteSpace(SourceDirBox.Text)) {
            if (settingsWin.RequiresFullRescan) {
                Rescan_Click(this, new RoutedEventArgs());
            }
            else if (settingsWin.RequiresTokenRecalc && _allFoundFiles.Count > 0) {
                await RecalculateTokensPreservingSelectionAsync();
            }
            else {
                UpdateTokenSummaryIndicator();
            }
        }
        else {
            UpdateTokenSummaryIndicator();
        }
    }

    private async void ConversionSettings_Click(object sender, RoutedEventArgs e) {
        var prefs = PreferenceManager.Instance;
        CompressionOptions before = prefs.GetCompressionOptions();
        bool prevStruct = prefs.GetGenerateStructure();
        bool prevCompact = prefs.GetCompactMode();
        bool prevMerged = prefs.GetGenerateMerged();

        var dialog = new ConversionSettingsWindow();
        dialog.Owner = this;
        if (dialog.ShowDialog() == true) {
            Log("⚙ Conversion Settings Updated.");
            CompressionOptions after = prefs.GetCompressionOptions();
            bool compChanged = before != after;
            bool reportLayoutChanged =
                prevStruct != prefs.GetGenerateStructure() ||
                prevCompact != prefs.GetCompactMode() ||
                prevMerged != prefs.GetGenerateMerged();

            if (_allFoundFiles.Count > 0 && compChanged) {
                SetUiBlocked(true);
                try {
                    await RunTokenAnalysisAsync(after);
                    UpdateTokenSummaryIndicator();
                    LogScanTokenSummary(after);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) {
                    Log(string.Format(Loc("log_scan_error"), ex.Message));
                }
                finally {
                    SetUiBlocked(false);
                    StatusProgressBar.IsIndeterminate = false;
                    StatusProgressBar.Value = 0;
                    StatusLabel.Text = Loc("ui_status_waiting");
                }
            }
            else if (_allFoundFiles.Count > 0 && reportLayoutChanged && _tokenAnalysis != null) {
                _lastExactMergedTokens = null;
                RebuildOverheadPlans(after);
                UpdateTokenSummaryIndicator();
                LogScanTokenSummary(after);
            }
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}