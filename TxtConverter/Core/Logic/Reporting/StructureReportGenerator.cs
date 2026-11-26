using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TxtConverter.Core.Models;
using TxtConverter.Services;

namespace TxtConverter.Core.Logic.Reporting;

public class StructureReportGenerator {
    private readonly string _rootPath;
    private readonly HashSet<string> _processedFiles;
    private readonly HashSet<string> _filesSelectedForMerge;
    private readonly CompressionOptions _compressionOptions;
    private readonly bool _compactMode;

    public StructureReportGenerator(
        string rootPath,
        HashSet<string> processedFiles,
        HashSet<string> filesSelectedForMerge,
        List<string> ignoredFolders,
        CompressionOptions compressionOptions,
        bool compactMode) {
        _rootPath = rootPath;
        _processedFiles = processedFiles;
        _filesSelectedForMerge = filesSelectedForMerge;
        _compressionOptions = compressionOptions;
        _compactMode = compactMode;
    }

    /// <summary>
    /// Generates the project structure header using non-breaking spaces per item.
    /// </summary>
    public string Generate() {
        var sb = new StringBuilder();

        sb.AppendLine(Loc("report_structure_header"));
        sb.AppendLine(string.Format(Loc("report_generated_date"), DateTime.Now));
        sb.AppendLine();

        sb.AppendLine(Loc("report_legend_title"));
        sb.AppendLine(" " + Loc("report_legend_full"));
        sb.AppendLine(" " + Loc("report_legend_excluded"));
        sb.AppendLine();

        var sortedRelativePaths = _processedFiles
            .Select(f => Path.GetRelativePath(_rootPath, f).Replace("\\", "/"))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (sortedRelativePaths.Count == 0) {
            sb.AppendLine("[No files match active preset / Нет файлов по выбранному пресету]");
            return sb.ToString();
        }

        var items = new List<string>();
        for (int i = 0; i < sortedRelativePaths.Count; i++) {
            string absolutePath = Path.GetFullPath(Path.Combine(_rootPath, sortedRelativePaths[i]));
            bool isFull = _filesSelectedForMerge.Contains(absolutePath);
            string statusTag = isFull ? "[F]" : "[E]";

            string indexString = (i + 1).ToString();
            string item = $"{indexString}.\u00A0{sortedRelativePaths[i]}\u00A0{statusTag}";
            items.Add(item);
        }

        sb.AppendLine(string.Join("    ", items));
        sb.AppendLine();

        return sb.ToString();
    }

    private string Loc(string key) => LanguageManager.Instance.GetString(key);
}