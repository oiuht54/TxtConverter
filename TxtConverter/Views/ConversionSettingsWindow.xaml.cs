using System.Windows;
using System.Windows.Input;
using TxtConverter.Core.Models;
using TxtConverter.Services;

namespace TxtConverter.Views;

public partial class ConversionSettingsWindow : Window {
    public ConversionSettingsWindow() {
        InitializeComponent();
        LoadSettings();
        LocalizeUi();
    }

    private void LoadSettings() {
        var prefs = PreferenceManager.Instance;
        StructCb.IsChecked = prefs.GetGenerateStructure();
        CompactCb.IsChecked = prefs.GetCompactMode();
        MergedCb.IsChecked = prefs.GetGenerateMerged();

        CompressionOptions comp = prefs.GetCompressionOptions();
        CompressEnabledCb.IsChecked = comp.Enabled;
        CompactWhitespaceCb.IsChecked = comp.CompactWhitespace;
        OptimizeScenesCb.IsChecked = comp.OptimizeEngineScenes;
        StripBlobsCb.IsChecked = comp.StripGeometryBlobs;
        CompactJsonCb.IsChecked = comp.CompactJson;
        StripCommentsCb.IsChecked = comp.StripComments;

        CompactCb.IsEnabled = StructCb.IsChecked == true;
        UpdateCompressionPanelState();
    }

    private void LocalizeUi() {
        TitleTxt.Text = Loc("ui_conversion_settings_title") ?? "Conversion Settings";
        StructureHeader.Text = Loc("ui_structure_section_header") ?? "Structure Configuration";
        StructCb.Content = Loc("ui_structure_cb") ?? "Generate Structure File";
        CompactCb.Content = Loc("ui_compact_structure_cb") ?? "Compact Mode (Collapse ignored files)";

        CompressionHeader.Text = Loc("ui_compression_label") ?? "Token Compression:";
        CompressEnabledCb.Content = Loc("ui_compress_enable_cb") ?? "Enable Token Compression";
        CompactWhitespaceCb.Content = Loc("ui_compress_whitespace_cb") ?? "Compact whitespace & indentation";
        OptimizeScenesCb.Content = Loc("ui_compress_scenes_cb") ?? "Optimize engine scenes & configs (Godot / Unity)";
        StripBlobsCb.Content = Loc("ui_compress_blobs_cb") ?? "Strip raw mesh/collision geometry arrays";
        CompactJsonCb.Content = Loc("ui_compress_json_cb") ?? "Compact JSON & manifest files";
        StripCommentsCb.Content = Loc("ui_compress_comments_cb") ?? "Strip comments & docstrings";

        OutputHeader.Text = Loc("ui_output_section_header") ?? "Output Targets";
        MergedCb.Content = Loc("ui_merged_cb_generic") ?? "Generate Merged File";
        CancelBtn.Content = Loc("ui_preset_cancel") ?? "Cancel";
        SaveBtn.Content = Loc("ui_preset_confirm") ?? "Save";
    }

    private void StructCb_Changed(object sender, RoutedEventArgs e) {
        if (CompactCb != null) {
            CompactCb.IsEnabled = StructCb.IsChecked == true;
        }
    }

    private void CompressEnabledCb_Changed(object sender, RoutedEventArgs e) {
        UpdateCompressionPanelState();
    }

    private void UpdateCompressionPanelState() {
        if (CompressionOptionsPanel == null || CompressEnabledCb == null) return;
        bool enabled = CompressEnabledCb.IsChecked == true;
        CompressionOptionsPanel.IsEnabled = enabled;
        CompressionOptionsPanel.Opacity = enabled ? 1.0 : 0.45;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) {
        var prefs = PreferenceManager.Instance;
        prefs.SetGenerateStructure(StructCb.IsChecked == true);
        prefs.SetCompactMode(CompactCb.IsChecked == true);
        prefs.SetGenerateMerged(MergedCb.IsChecked == true);

        var opts = new CompressionOptions(
            Enabled: CompressEnabledCb.IsChecked == true,
            CompactWhitespace: CompactWhitespaceCb.IsChecked == true,
            OptimizeEngineScenes: OptimizeScenesCb.IsChecked == true,
            StripGeometryBlobs: StripBlobsCb.IsChecked == true,
            CompactJson: CompactJsonCb.IsChecked == true,
            StripComments: StripCommentsCb.IsChecked == true
        );
        prefs.SetCompressionOptions(opts);

        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) {
        DialogResult = false;
        Close();
    }

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e) {
        if (e.ChangedButton == MouseButton.Left) DragMove();
    }

    private string? Loc(string key) {
        string text = LanguageManager.Instance.GetString(key);
        return text.StartsWith("!") && text.EndsWith("!") ? null : text;
    }
}