using System.Collections.Generic;
using System.ComponentModel;
using TxtConverter.Core.Logic.Tokens;

namespace TxtConverter.Core.Models;

public class FileTreeNode : INotifyPropertyChanged {
    public string Name { get; set; } = "";
    public string FullPath { get; set; } = "";
    public bool IsFile { get; set; }
    public FileTreeNode? Parent { get; set; }
    public List<FileTreeNode> Children { get; } = new();

    private bool? _isChecked = false;
    private bool _isExpanded = true;
    private long _tokenCount;

    public long TokenCount {
        get => _tokenCount;
        set {
            if (_tokenCount != value) {
                _tokenCount = value;
                if (IsFile) {
                    SelectedTokenCount = _isChecked == true ? _tokenCount : 0;
                }
                OnPropertyChanged(nameof(TokenCount));
                OnPropertyChanged(nameof(SelectedTokenCount));
                OnPropertyChanged(nameof(TokenDisplay));
            }
        }
    }

    public long SelectedTokenCount { get; private set; }

    public string TokenDisplay {
        get {
            if (IsFile) {
                return TokenCounter.FormatCompact(_tokenCount) + " tok";
            }
            if (_isChecked == true) {
                return TokenCounter.FormatCompact(_tokenCount) + " tok";
            }
            return $"{TokenCounter.FormatCompact(SelectedTokenCount)} / {TokenCounter.FormatCompact(_tokenCount)} tok";
        }
    }

    public bool? IsChecked {
        get => _isChecked;
        set {
            if (_isChecked != value) {
                _isChecked = value;
                OnPropertyChanged(nameof(IsChecked));
                if (IsFile) {
                    SelectedTokenCount = _isChecked == true ? _tokenCount : 0;
                    OnPropertyChanged(nameof(SelectedTokenCount));
                    OnPropertyChanged(nameof(TokenDisplay));
                }
                else if (_isChecked.HasValue) {
                    UpdateChildren(_isChecked.Value);
                }
                Parent?.RecalculateState();
            }
        }
    }

    public bool IsExpanded {
        get => _isExpanded;
        set {
            _isExpanded = value;
            OnPropertyChanged(nameof(IsExpanded));
        }
    }

    private void UpdateChildren(bool state) {
        long sum = 0;
        foreach (var child in Children) {
            bool childStateChanged = child._isChecked != state;
            if (childStateChanged) {
                child._isChecked = state;
                child.OnPropertyChanged(nameof(IsChecked));
            }

            if (child.IsFile) {
                long newSelected = state ? child._tokenCount : 0;
                if (child.SelectedTokenCount != newSelected || childStateChanged) {
                    child.SelectedTokenCount = newSelected;
                    child.OnPropertyChanged(nameof(SelectedTokenCount));
                    child.OnPropertyChanged(nameof(TokenDisplay));
                }
            }
            else {
                child.UpdateChildren(state);
                if (childStateChanged) {
                    child.OnPropertyChanged(nameof(TokenDisplay));
                }
            }

            sum += child.SelectedTokenCount;
        }

        if (SelectedTokenCount != sum) {
            SelectedTokenCount = sum;
            OnPropertyChanged(nameof(SelectedTokenCount));
        }
        OnPropertyChanged(nameof(TokenDisplay));
    }

    public void RecalculateState() {
        bool allChecked = true;
        bool allUnchecked = true;
        long totalTokens = 0;
        long selectedTokens = 0;

        foreach (var child in Children) {
            totalTokens += child._tokenCount;
            selectedTokens += child.SelectedTokenCount;

            if (child.IsChecked == true) {
                allUnchecked = false;
            }
            else if (child.IsChecked == false) {
                allChecked = false;
            }
            else {
                allChecked = false;
                allUnchecked = false;
            }
        }

        bool? newState;
        if (allChecked) newState = true;
        else if (allUnchecked) newState = false;
        else newState = null;

        bool stateChanged = _isChecked != newState;
        bool totalChanged = _tokenCount != totalTokens;
        bool selectedChanged = SelectedTokenCount != selectedTokens;

        if (stateChanged || totalChanged || selectedChanged) {
            if (totalChanged) {
                _tokenCount = totalTokens;
                OnPropertyChanged(nameof(TokenCount));
            }
            if (selectedChanged) {
                SelectedTokenCount = selectedTokens;
                OnPropertyChanged(nameof(SelectedTokenCount));
            }
            if (stateChanged) {
                _isChecked = newState;
                OnPropertyChanged(nameof(IsChecked));
            }
            OnPropertyChanged(nameof(TokenDisplay));
            Parent?.RecalculateState();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}