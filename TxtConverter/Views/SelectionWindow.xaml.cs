using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using TxtConverter.Core.Logic.Tokens;
using TxtConverter.Core.Models;
using TxtConverter.Services;

namespace TxtConverter.Views;

public partial class SelectionWindow : Window {
    private readonly List<string> _allFiles;
    private readonly HashSet<string> _initialSelection;
    private readonly string _rootPath;
    private readonly IReadOnlyDictionary<string, FileTokenMetrics> _tokenMetrics;
    private readonly ReportOverheadPlan? _overheadPlan;
    private readonly List<FileTreeNode> _rootNodes = new();
    private bool _suppressStatsUpdate;

    public HashSet<string>? Result { get; private set; }

    public SelectionWindow(
        List<string> allFiles,
        HashSet<string> currentSelection,
        string rootPath,
        IReadOnlyDictionary<string, FileTokenMetrics>? tokenMetrics = null,
        ReportOverheadPlan? overheadPlan = null) {
        InitializeComponent();
        _allFiles = allFiles;
        _initialSelection = new HashSet<string>(currentSelection, StringComparer.OrdinalIgnoreCase);
        _rootPath = rootPath;
        _tokenMetrics = tokenMetrics ?? new Dictionary<string, FileTokenMetrics>(StringComparer.OrdinalIgnoreCase);
        _overheadPlan = overheadPlan;

        ViewModeCombo.SelectedIndex = 0; // Default triggers SelectionChanged logic

        // Ensure tree is built if event didn't fire due to init order
        if (FileTree.ItemsSource == null) {
            BuildTree(true);
            UpdateStats();
        }
    }

    private void ViewMode_Changed(object sender, SelectionChangedEventArgs e) {
        if (!IsLoaded && _rootNodes.Count == 0) return;
        bool byType = ViewModeCombo.SelectedIndex == 0;
        // Save state before switch
        if (_rootNodes.Count > 0) {
            SnapshotSelection();
        }
        BuildTree(byType);
        UpdateStats();
    }

    private void BuildTree(bool byType) {
        _rootNodes.Clear();
        if (byType) {
            BuildByType();
        }
        else {
            BuildByFolder();
        }
        FileTree.ItemsSource = null;
        FileTree.ItemsSource = _rootNodes;
    }

    private void BuildByType() {
        var grouped = _allFiles.GroupBy(f => Path.GetExtension(f).TrimStart('.').ToLower())
            .OrderBy(g => g.Key);

        foreach (var group in grouped) {
            string ext = string.IsNullOrEmpty(group.Key) ? "No Extension" : group.Key.ToUpper();
            var groupNode = new FileTreeNode { Name = $"{ext} ({group.Count()})", IsFile = false };
            foreach (var file in group) {
                long fileTokens = _tokenMetrics.TryGetValue(file, out var m) ? m.ProcessedTokens : 0;
                var fileNode = new FileTreeNode {
                    Name = Path.GetRelativePath(_rootPath, file),
                    FullPath = file,
                    IsFile = true,
                    Parent = groupNode,
                    TokenCount = fileTokens,
                    IsChecked = _initialSelection.Contains(file)
                };
                fileNode.PropertyChanged += FileNode_PropertyChanged;
                groupNode.Children.Add(fileNode);
            }
            groupNode.RecalculateState();
            _rootNodes.Add(groupNode);
        }
    }

    private void BuildByFolder() {
        var folderCache = new Dictionary<string, FileTreeNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in _allFiles) {
            string relPath = Path.GetRelativePath(_rootPath, file);
            string[] parts = relPath.Split(Path.DirectorySeparatorChar);
            FileTreeNode? currentParent = null;

            for (int i = 0; i < parts.Length - 1; i++) {
                string part = parts[i];
                string pathKey = string.Join(Path.DirectorySeparatorChar, parts.Take(i + 1));
                if (!folderCache.TryGetValue(pathKey, out var folderNode)) {
                    folderNode = new FileTreeNode {
                        Name = part,
                        IsFile = false,
                        Parent = currentParent
                    };
                    folderCache[pathKey] = folderNode;
                    if (currentParent == null) _rootNodes.Add(folderNode);
                    else currentParent.Children.Add(folderNode);
                }
                currentParent = folderNode;
            }

            long fileTokens = _tokenMetrics.TryGetValue(file, out var m) ? m.ProcessedTokens : 0;
            var fileNode = new FileTreeNode {
                Name = parts.Last(),
                FullPath = file,
                IsFile = true,
                Parent = currentParent,
                TokenCount = fileTokens,
                IsChecked = _initialSelection.Contains(file)
            };
            fileNode.PropertyChanged += FileNode_PropertyChanged;
            if (currentParent == null) _rootNodes.Add(fileNode);
            else currentParent.Children.Add(fileNode);
        }

        foreach (var root in _rootNodes) RecalculateRecursive(root);
    }

    private void RecalculateRecursive(FileTreeNode node) {
        if (node.Children.Count > 0) {
            foreach (var child in node.Children) RecalculateRecursive(child);
            node.RecalculateState();
        }
    }

    private void FileNode_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) {
        if (_suppressStatsUpdate) return;
        if (e.PropertyName == nameof(FileTreeNode.IsChecked)) {
            UpdateStats();
        }
    }

    private void UpdateStats() {
        int count = GetSelectedCount(_rootNodes);
        long selectedFileTokens = _rootNodes.Sum(n => n.SelectedTokenCount);
        TokenizerProfile profile = _overheadPlan?.Profile ?? PreferenceManager.Instance.GetTokenizerProfile();
        long displayTokens = _overheadPlan != null
            ? _overheadPlan.EstimateMergedTokens(count, selectedFileTokens)
            : selectedFileTokens;

        string shortKey = profile switch {
            TokenizerProfile.GoogleGemini => "ui_tokenizer_short_gemini",
            TokenizerProfile.AnthropicClaude => "ui_tokenizer_short_claude",
            _ => "ui_tokenizer_short_openai"
        };
        string profileShort = LanguageManager.Instance.GetString(shortKey);
        if (profileShort.StartsWith("!") && profileShort.EndsWith("!")) {
            profileShort = TokenCounter.GetShortLabel(profile);
        }

        string fmt = LanguageManager.Instance.GetString("ui_tokens_footer_profile_format");
        if (fmt.StartsWith("!") && fmt.EndsWith("!")) {
            fmt = "{0} of {1} ({2} tokens — {3})";
        }
        InfoLabel.Text = string.Format(fmt, count, _allFiles.Count, TokenCounter.FormatCount(displayTokens, profile), profileShort);
    }

    private int GetSelectedCount(IEnumerable<FileTreeNode> nodes) {
        int count = 0;
        foreach (var node in nodes) {
            if (node.IsFile && node.IsChecked == true) count++;
            count += GetSelectedCount(node.Children);
        }
        return count;
    }

    private void SnapshotSelection() {
        _initialSelection.Clear();
        CollectSelected(_rootNodes);
    }

    private void CollectSelected(IEnumerable<FileTreeNode> nodes) {
        foreach (var node in nodes) {
            if (node.IsFile && node.IsChecked == true) _initialSelection.Add(node.FullPath);
            CollectSelected(node.Children);
        }
    }

    // --- Actions ---
    private void SelectAll_Click(object sender, RoutedEventArgs e) => SetCheckedState(true);
    private void SelectNone_Click(object sender, RoutedEventArgs e) => SetCheckedState(false);
    private void ExpandAll_Click(object sender, RoutedEventArgs e) => SetExpandedState(true);
    private void CollapseAll_Click(object sender, RoutedEventArgs e) => SetExpandedState(false);

    private void SetCheckedState(bool state) {
        _suppressStatsUpdate = true;
        try {
            foreach (var node in _rootNodes) node.IsChecked = state;
        }
        finally {
            _suppressStatsUpdate = false;
        }
        UpdateStats();
    }

    private void SetExpandedState(bool isExpanded) {
        foreach (var node in _rootNodes) {
            SetExpandedRecursive(node, isExpanded);
        }
    }

    private void SetExpandedRecursive(FileTreeNode node, bool isExpanded) {
        node.IsExpanded = isExpanded;
        foreach (var child in node.Children) {
            SetExpandedRecursive(child, isExpanded);
        }
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) {
        SnapshotSelection();
        Result = _initialSelection;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void TitleBar_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e) {
        if (e.ChangedButton == System.Windows.Input.MouseButton.Left) DragMove();
    }
}