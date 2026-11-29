using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TxtConverter.Core.Logic.Reporting;
using TxtConverter.Core.Models;
using TxtConverter.Services;

namespace TxtConverter.Core.Logic.Tokens;

/// <summary>
/// Precomputed O(1) framing overhead model for estimating merged report token counts
/// as file selections change without regenerating or re-tokenizing the entire report.
/// </summary>
public sealed class ReportOverheadPlan {
    public bool IncludeMergedFraming { get; }
    public long PreambleTokens { get; }
    public long HeaderSumTokens { get; }
    public long StubBodyTokens { get; }
    public int TotalFileCount { get; }
    public TokenizerProfile Profile { get; }

    public long BaseOverheadWhenNoneSelected =>
        IncludeMergedFraming
            ? PreambleTokens + HeaderSumTokens + (long)TotalFileCount * StubBodyTokens
            : 0;

    public ReportOverheadPlan(
        bool includeMergedFraming,
        long preambleTokens,
        long headerSumTokens,
        long stubBodyTokens,
        int totalFileCount,
        TokenizerProfile profile) {
        IncludeMergedFraming = includeMergedFraming;
        PreambleTokens = preambleTokens;
        HeaderSumTokens = headerSumTokens;
        StubBodyTokens = stubBodyTokens;
        TotalFileCount = totalFileCount;
        Profile = profile;
    }

    public long EstimateMergedTokens(int selectedFileCount, long selectedFilesContentTokens) {
        if (!IncludeMergedFraming) {
            return selectedFilesContentTokens;
        }
        long clampedSelected = Math.Clamp(selectedFileCount, 0, TotalFileCount);
        long total = BaseOverheadWhenNoneSelected + selectedFilesContentTokens + clampedSelected - clampedSelected * StubBodyTokens;
        return Math.Max(0, total);
    }

    public long EstimateMergedTokens(IEnumerable<string> selectedFiles, ProjectTokenAnalysisResult analysis) {
        if (selectedFiles == null || analysis == null) {
            return EstimateMergedTokens(0, 0);
        }
        var uniqueSelected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int selectedCount = 0;
        foreach (string file in selectedFiles) {
            if (uniqueSelected.Add(file) && analysis.ByFile.ContainsKey(file)) {
                selectedCount++;
            }
        }
        long contentTokens = analysis.SumFor(uniqueSelected).ProcessedTokens;
        return EstimateMergedTokens(selectedCount, contentTokens);
    }

    public long CalculateFramingOverhead(int selectedFileCount) {
        if (!IncludeMergedFraming) {
            return 0;
        }
        long clampedSelected = Math.Clamp(selectedFileCount, 0, TotalFileCount);
        return Math.Max(0, BaseOverheadWhenNoneSelected + clampedSelected - clampedSelected * StubBodyTokens);
    }
}

/// <summary>
/// Builds <see cref="ReportOverheadPlan"/> models mirroring <see cref="MergedFileGenerator"/> output structure.
/// </summary>
public static class ReportTokenEstimator {
    public static ReportOverheadPlan BuildPlan(
        string rootPath,
        IReadOnlyList<string> allFiles,
        IEnumerable<string> selectedForMerge,
        List<string> ignoredFolders,
        CompressionOptions compressionOptions,
        bool generateStructure,
        bool compactMode,
        bool generateMerged,
        TokenizerProfile profile) {
        if (!generateMerged || allFiles.Count == 0) {
            return new ReportOverheadPlan(
                includeMergedFraming: false,
                preambleTokens: 0,
                headerSumTokens: 0,
                stubBodyTokens: 0,
                totalFileCount: allFiles.Count,
                profile: profile);
        }

        TokenCounter.WarmUp();

        var sb = new StringBuilder();
        sb.AppendLine(LanguageManager.Instance.GetString("report_stub_warning"));
        sb.AppendLine();

        string trimmedRoot = rootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string projectName = Path.GetFileName(trimmedRoot);
        if (string.IsNullOrEmpty(projectName)) {
            projectName = rootPath;
        }

        if (compressionOptions.Enabled) {
            sb.Append($"# Project: {projectName}\n\n");
        }
        else {
            sb.Append(string.Format(LanguageManager.Instance.GetString("report_merged_header"), projectName))
                .Append('\n')
                .Append(string.Format(LanguageManager.Instance.GetString("report_generated_date"), DateTime.Now))
                .Append("\n\n");
        }

        if (generateStructure) {
            HashSet<string> selectedSet = selectedForMerge as HashSet<string>
                ?? new HashSet<string>(selectedForMerge, StringComparer.OrdinalIgnoreCase);
            string structureContent = new StructureReportGenerator(
                rootPath,
                allFiles.ToHashSet(StringComparer.OrdinalIgnoreCase),
                selectedSet,
                ignoredFolders,
                compressionOptions,
                compactMode).Generate();
            if (!string.IsNullOrWhiteSpace(structureContent)) {
                sb.Append(structureContent);
                sb.AppendLine();
                sb.AppendLine("====================================================================");
                sb.AppendLine();
            }
        }

        long preambleTokens = TokenCounter.CountTokens(sb.ToString(), profile);

        List<string> sortedRelativePaths = allFiles
            .Select(f => GetRelativePathSafe(rootPath, f))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        long headerSumTokens = 0;
        for (int i = 0; i < sortedRelativePaths.Count; i++) {
            int index = i + 1;
            string relPath = sortedRelativePaths[i];
            string header = compressionOptions.Enabled
                ? $"\n{index}. >>> {relPath}\n"
                : $"\n{index}. --- {string.Format(LanguageManager.Instance.GetString("report_file_header"), relPath)} ---\n";
            headerSumTokens += TokenCounter.CountTokens(header, profile);
        }

        long stubBodyTokens = TokenCounter.CountTokens(LanguageManager.Instance.GetString("report_omitted") + "\n\n", profile);

        return new ReportOverheadPlan(
            includeMergedFraming: true,
            preambleTokens: preambleTokens,
            headerSumTokens: headerSumTokens,
            stubBodyTokens: stubBodyTokens,
            totalFileCount: allFiles.Count,
            profile: profile);
    }

    private static string GetRelativePathSafe(string rootPath, string filePath) {
        try {
            return Path.GetRelativePath(rootPath, filePath).Replace('\\', '/');
        }
        catch {
            return filePath.Replace('\\', '/');
        }
    }
}