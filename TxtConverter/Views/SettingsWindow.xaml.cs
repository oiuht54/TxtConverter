using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TxtConverter.Core;
using TxtConverter.Core.Models;
using TxtConverter.Services;

namespace TxtConverter.Views;

public partial class SettingsWindow : Window {
    private bool _ignoreChanges;
    private string _initialLang = string.Empty;
    private string _initialGlobalIgnored = string.Empty;
    private string _initialGlobalExcluded = string.Empty;
    private TokenizerProfile _initialTokenizer;
    private bool _saved;

    public bool RequiresFullRescan { get; private set; }
    public bool RequiresTokenRecalc { get; private set; }

    public SettingsWindow() {
        InitializeComponent();
        LoadSettings();
    }

    private void PopulateTokenizerCombo(TokenizerProfile selected) {
        TokenizerCombo.Items.Clear();

        var profiles = new (TokenizerProfile Profile, string ResourceKey, string Fallback)[] {
            (TokenizerProfile.OpenAiO200k, "ui_tokenizer_openai", "OpenAI (o200k_base — exact)"),
            (TokenizerProfile.GoogleGemini, "ui_tokenizer_gemini", "Google Gemini (calibrated estimate)"),
            (TokenizerProfile.AnthropicClaude, "ui_tokenizer_claude", "Anthropic Claude (calibrated estimate)")
        };

        ComboBoxItem? match = null;
        foreach (var entry in profiles) {
            string label = LanguageManager.Instance.GetString(entry.ResourceKey);
            if (label.StartsWith("!") && label.EndsWith("!")) {
                label = entry.Fallback;
            }
            var item = new ComboBoxItem { Content = label, Tag = entry.Profile };
            TokenizerCombo.Items.Add(item);
            if (entry.Profile == selected) {
                match = item;
            }
        }

        TokenizerCombo.SelectedItem = match ?? (TokenizerCombo.Items.Count > 0 ? TokenizerCombo.Items[0] : null);
    }

    private TokenizerProfile GetSelectedTokenizerProfile() {
        if (TokenizerCombo.SelectedItem is ComboBoxItem item && item.Tag is TokenizerProfile profile) {
            return profile;
        }
        return _initialTokenizer;
    }

    private void LoadSettings() {
        _ignoreChanges = true;

        // Language settings
        LanguageCombo.Items.Add(new ComboBoxItem { Content = "English", Tag = ProjectConstants.LangEn });
        LanguageCombo.Items.Add(new ComboBoxItem { Content = "Русский", Tag = ProjectConstants.LangRu });
        string currentLang = LanguageManager.Instance.CurrentLanguage;
        foreach (ComboBoxItem item in LanguageCombo.Items) {
            if (item.Tag?.ToString() == currentLang) {
                LanguageCombo.SelectedItem = item;
                break;
            }
        }

        _initialLang = currentLang;
        _initialGlobalIgnored = PreferenceManager.Instance.GetGlobalIgnoredFolders();
        _initialGlobalExcluded = PreferenceManager.Instance.GetGlobalExcludedPaths();
        _initialTokenizer = PreferenceManager.Instance.GetTokenizerProfile();

        PopulateTokenizerCombo(_initialTokenizer);

        // Global exclusions & ignores
        GlobalIgnoredBox.Text = _initialGlobalIgnored;
        GlobalExcludedBox.Text = _initialGlobalExcluded;

        // Telemetry
        TelemetryCb.IsChecked = PreferenceManager.Instance.GetTelemetryEnabled();

        // Version info display
        VersionText.Text = ProjectConstants.CurrentVersion;
        _ignoreChanges = false;
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e) {
        CheckUpdateBtn.IsEnabled = false;
        UpdateStatusLabel.Visibility = Visibility.Visible;
        UpdateStatusLabel.Foreground = Brushes.Orange;
        UpdateStatusLabel.Text = LanguageManager.Instance.GetString("ui_update_checking");

        try {
            var result = await UpdateCheckerService.Instance.CheckForUpdatesDetailedAsync();
            if (result.Success) {
                if (result.IsUpdateAvailable && result.Release != null) {
                    UpdateStatusLabel.Foreground = Brushes.LightGreen;
                    UpdateStatusLabel.Text = string.Format(LanguageManager.Instance.GetString("ui_update_info"), result.Release.TagName, ProjectConstants.CurrentVersion);
                    var updateWin = new UpdateNotificationWindow(result.Release);
                    updateWin.Owner = this;
                    updateWin.ShowDialog();
                }
                else {
                    UpdateStatusLabel.Foreground = Brushes.LightGreen;
                    UpdateStatusLabel.Text = string.Format(LanguageManager.Instance.GetString("ui_update_latest"), ProjectConstants.CurrentVersion);
                }
            }
            else {
                UpdateStatusLabel.Foreground = Brushes.Tomato;
                UpdateStatusLabel.Text = string.Format(LanguageManager.Instance.GetString("ui_update_failed"), result.ErrorMessage);
            }
        }
        catch (Exception ex) {
            UpdateStatusLabel.Foreground = Brushes.Tomato;
            UpdateStatusLabel.Text = string.Format(LanguageManager.Instance.GetString("ui_update_failed"), ex.Message);
        }
        finally {
            CheckUpdateBtn.IsEnabled = true;
        }
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) {
        if (_ignoreChanges) return;
        if (LanguageCombo.SelectedItem is ComboBoxItem item) {
            string code = item.Tag?.ToString() ?? ProjectConstants.LangEn;
            TokenizerProfile selectedProfile = GetSelectedTokenizerProfile();
            LanguageManager.Instance.SetLanguage(code);
            PopulateTokenizerCombo(selectedProfile);
        }
    }

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e) {
        if (e.ChangedButton == MouseButton.Left)
            this.DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) {
        SaveSettings();
        this.Close();
    }

    protected override void OnClosing(CancelEventArgs e) {
        if (!_saved) {
            SaveSettings();
        }
        base.OnClosing(e);
    }

    private void SaveSettings() {
        TokenizerProfile selectedProfile = GetSelectedTokenizerProfile();
        PreferenceManager.Instance.SetTelemetryEnabled(TelemetryCb.IsChecked == true);
        PreferenceManager.Instance.SetGlobalIgnoredFolders(GlobalIgnoredBox.Text);
        PreferenceManager.Instance.SetGlobalExcludedPaths(GlobalExcludedBox.Text);
        PreferenceManager.Instance.SetTokenizerProfile(selectedProfile);
        PreferenceManager.Instance.Save();

        RequiresFullRescan =
            !string.Equals(_initialGlobalIgnored, GlobalIgnoredBox.Text, StringComparison.Ordinal) ||
            !string.Equals(_initialGlobalExcluded, GlobalExcludedBox.Text, StringComparison.Ordinal);
        RequiresTokenRecalc =
            _initialTokenizer != selectedProfile ||
            !string.Equals(_initialLang, LanguageManager.Instance.CurrentLanguage, StringComparison.Ordinal);
        _saved = true;
    }

    private void Link_MouseDown(object sender, MouseButtonEventArgs e) {
        try {
            if (sender is TextBlock tb) {
                string url = tb.Tag?.ToString() ?? tb.Text;
                if (!string.IsNullOrWhiteSpace(url)) {
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                }
            }
        }
        catch { }
    }
}