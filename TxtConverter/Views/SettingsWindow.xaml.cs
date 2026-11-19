using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TxtConverter.Core;
using TxtConverter.Services;

namespace TxtConverter.Views;

public partial class SettingsWindow : Window {
    private bool _ignoreChanges;

    public SettingsWindow() {
        InitializeComponent();
        LoadSettings();
    }

    private void LoadSettings() {
        _ignoreChanges = true;
        // Language settings
        LanguageCombo.Items.Add(new ComboBoxItem { Content = "English", Tag = ProjectConstants.LangEn });
        LanguageCombo.Items.Add(new ComboBoxItem { Content = "Русский", Tag = ProjectConstants.LangRu });
        string currentLang = LanguageManager.Instance.CurrentLanguage;
        foreach (ComboBoxItem item in LanguageCombo.Items) {
            if (item.Tag.ToString() == currentLang) {
                LanguageCombo.SelectedItem = item;
                break;
            }
        }
        // Global exclusions & ignores
        GlobalIgnoredBox.Text = PreferenceManager.Instance.GetGlobalIgnoredFolders();
        GlobalExcludedBox.Text = PreferenceManager.Instance.GetGlobalExcludedPaths();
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
            string code = item.Tag.ToString() ?? ProjectConstants.LangEn;
            LanguageManager.Instance.SetLanguage(code);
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

    private void SaveSettings() {
        PreferenceManager.Instance.SetTelemetryEnabled(TelemetryCb.IsChecked == true);
        PreferenceManager.Instance.SetGlobalIgnoredFolders(GlobalIgnoredBox.Text);
        PreferenceManager.Instance.SetGlobalExcludedPaths(GlobalExcludedBox.Text);
        PreferenceManager.Instance.Save();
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