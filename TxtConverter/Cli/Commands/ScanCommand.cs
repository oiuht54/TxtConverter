using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TxtConverter.Core.Logic.Tokens;
using TxtConverter.Core.Models;

namespace TxtConverter.Cli.Commands;

/// <summary>Lists the files a conversion would pick up.</summary>
internal sealed class ScanCommand : CliCommand {
    public override string Name => "scan";
    public override string Summary => "List the files that would be converted";
    public override string Usage => "scan [path] [options]";
    public override string Description =>
        "Applies the preset, extension, ignore and exclusion rules and prints the resulting file list.\n" +
        "[F] marks files merged in full, [E] marks files kept as stubs.";

    public override IReadOnlyList<OptionDef> Options => ProjectOptions.BuildWithSelection(
        new OptionDef { Name = "stats", TakesValue = false, Description = "Print a summary grouped by extension" },
        new OptionDef { Name = "limit", TakesValue = true, ValueName = "n", Description = "Print at most n paths" }
    );

    public override async Task<int> ExecuteAsync(ParsedArgs args, CliContext ctx) {
        EnsureNoExtraArgs(args, 1);
        TokenizerProfile profile = ResolveTokenizerProfile(args, ctx);

        var project = await ProjectResolver.ResolveAsync(args, ctx);
        ProjectResolver.ApplySelectionFlags(args, project, ctx);

        CompressionOptions compOpts = ctx.Prefs.GetCompressionOptions();
        bool genStructure = ctx.Prefs.GetGenerateStructure();
        bool compactMode = ctx.Prefs.GetCompactMode();
        bool genMerged = ctx.Prefs.GetGenerateMerged();

        ProjectTokenAnalysisResult? tokenAnalysis = project.FoundFiles.Count > 0
            ? await ProjectTokenAnalyzer.AnalyzeAsync(project.FoundFiles, compOpts, tokenizerProfile: profile)
            : null;
        ReportOverheadPlan? overheadPlan = project.FoundFiles.Count > 0
            ? ReportTokenEstimator.BuildPlan(
                project.RootPath,
                project.FoundFiles,
                project.SelectedForMerge,
                project.IgnoredFolders,
                compOpts,
                genStructure,
                compactMode,
                genMerged,
                profile)
            : null;
        ReportOverheadPlan? rawOverheadPlan = (project.FoundFiles.Count > 0 && compOpts.Enabled && genMerged)
            ? ReportTokenEstimator.BuildPlan(
                project.RootPath,
                project.FoundFiles,
                project.SelectedForMerge,
                project.IgnoredFolders,
                CompressionOptions.Disabled,
                genStructure,
                compactMode,
                generateMerged: true,
                profile)
            : null;

        long totalRaw = tokenAnalysis?.TotalRawTokens ?? 0;
        long totalTokens = tokenAnalysis?.TotalProcessedTokens ?? 0;
        (long selectedRaw, long selectedTokens) = tokenAnalysis?.SumFor(project.SelectedForMerge) ?? (0L, 0L);
        double savedPercent = TokenCounter.CalculateSavingsPercent(selectedRaw, selectedTokens);
        long reportOverhead = overheadPlan?.CalculateFramingOverhead(project.SelectedForMerge.Count) ?? 0;
        long estimatedReportTokens = overheadPlan != null
            ? overheadPlan.EstimateMergedTokens(project.SelectedForMerge, tokenAnalysis!)
            : selectedTokens;
        long estimatedRawReportTokens = rawOverheadPlan != null
            ? rawOverheadPlan.EstimateMergedTokens(project.SelectedForMerge.Count, selectedRaw)
            : (overheadPlan != null ? overheadPlan.EstimateMergedTokens(project.SelectedForMerge.Count, selectedRaw) : selectedRaw);

        IReadOnlyList<FileTokenMetrics> topLargest = tokenAnalysis?.GetTopLargest(project.FoundFiles, 5) ?? Array.Empty<FileTokenMetrics>();
        var byExtension = CountByExtension(project);
        var tokensByExtension = ComputeTokensByExtension(project, byExtension, tokenAnalysis);

        int limit = args.IntValue("limit") ?? int.MaxValue;
        bool stats = args.Flag("stats") == true;
        if (!stats) {
            foreach (string file in project.FoundFiles.OrderBy(project.Relative, StringComparer.OrdinalIgnoreCase).Take(limit))
                ctx.Log.Line((project.SelectedForMerge.Contains(file) ? "[F] " : "[E] ") + project.Relative(file));
        }

        if (ctx.Json) {
            var largestFilesJson = topLargest.Select(m => new Dictionary<string, object?> {
                { "path", project.Relative(m.FilePath) },
                { "tokens", m.ProcessedTokens },
                { "rawTokens", m.RawTokens },
                { "selected", project.SelectedForMerge.Contains(m.FilePath) }
            }).ToList();

            ctx.Log.EmitJson(new Dictionary<string, object?> {
                { "ok", true },
                { "command", "scan" },
                { "root", project.RootPath },
                { "preset", project.PresetName },
                { "autoDetected", project.PresetAutoDetected },
                { "extensions", project.Extensions },
                { "ignoredFolders", project.IgnoredFolders },
                { "exclusions", project.ExclusionsCsv },
                { "filesFound", project.FoundFiles.Count },
                { "filesMerged", project.SelectedForMerge.Count },
                { "filesStubbed", project.FoundFiles.Count - project.SelectedForMerge.Count },
                { "byExtension", byExtension },
                { "files", project.FoundFiles.OrderBy(project.Relative, StringComparer.OrdinalIgnoreCase).Take(limit).Select(project.Relative).ToList() },
                { "tokenizer", TokenCounter.ToConfigKey(profile) },
                { "tokensTotalRaw", totalRaw },
                { "tokensTotal", totalTokens },
                { "tokensSelectedRaw", selectedRaw },
                { "tokensSelected", selectedTokens },
                { "tokensReportOverhead", reportOverhead },
                { "tokensEstimatedReport", estimatedReportTokens },
                { "tokensEstimatedRawReport", estimatedRawReportTokens },
                { "tokensSavedPercent", savedPercent },
                { "tokensByExtension", tokensByExtension },
                { "largestFiles", largestFilesJson }
            });
        }
        else if (stats) {
            ctx.Log.Section($"Found {project.FoundFiles.Count} files ({project.SelectedForMerge.Count} full, {project.FoundFiles.Count - project.SelectedForMerge.Count} stubs)");
            foreach (var pair in byExtension)
                ctx.Log.Line($"  {pair.Key,-12} {pair.Value,6}  {TokenCounter.FormatCount(tokensByExtension.GetValueOrDefault(pair.Key), profile)} tokens");
            if (compOpts.Enabled && selectedRaw > selectedTokens) {
                ctx.Log.Line($"Tokens (selected): {TokenCounter.FormatCount(selectedTokens, profile)} (raw: {TokenCounter.FormatCount(selectedRaw, profile)}, saved {savedPercent.ToString("0.0", CultureInfo.InvariantCulture)}%)");
            }
            else {
                ctx.Log.Line($"Tokens (selected): {TokenCounter.FormatCount(selectedTokens, profile)}");
            }
            string estDetail = reportOverhead > 0
                ? $" (files: {TokenCounter.FormatCount(selectedTokens, profile)}, overhead: +{TokenCounter.FormatCount(reportOverhead, profile)})"
                : string.Empty;
            ctx.Log.Line($"Estimated report tokens ({TokenCounter.GetShortLabel(profile)}): {TokenCounter.FormatCount(estimatedReportTokens, profile)}{estDetail}");
            if (project.SelectedForMerge.Count < project.FoundFiles.Count) {
                ctx.Log.Line($"Tokens (all scanned): {TokenCounter.FormatCount(totalTokens, profile)}");
            }
            if (topLargest.Count > 0) {
                ctx.Log.Line($"Top {topLargest.Count} largest files (by tokens):");
                for (int i = 0; i < topLargest.Count; i++) {
                    string tag = project.SelectedForMerge.Contains(topLargest[i].FilePath) ? "[F]" : "[E]";
                    ctx.Log.Line($"  {i + 1}. {project.Relative(topLargest[i].FilePath)} {tag} - {TokenCounter.FormatCount(topLargest[i].ProcessedTokens, profile)} tokens");
                }
            }
        }
        else {
            ctx.Log.Detail($"Found {project.FoundFiles.Count} files ({project.SelectedForMerge.Count} full, {project.FoundFiles.Count - project.SelectedForMerge.Count} stubs)");
            if (compOpts.Enabled && selectedRaw > selectedTokens) {
                ctx.Log.Detail($"Tokens (selected): {TokenCounter.FormatCount(selectedTokens, profile)} (raw: {TokenCounter.FormatCount(selectedRaw, profile)}, saved {savedPercent.ToString("0.0", CultureInfo.InvariantCulture)}%)");
            }
            else {
                ctx.Log.Detail($"Tokens (selected): {TokenCounter.FormatCount(selectedTokens, profile)}");
            }
            string estDetail = reportOverhead > 0
                ? $" (files: {TokenCounter.FormatCount(selectedTokens, profile)}, overhead: +{TokenCounter.FormatCount(reportOverhead, profile)})"
                : string.Empty;
            ctx.Log.Detail($"Estimated report tokens ({TokenCounter.GetShortLabel(profile)}): {TokenCounter.FormatCount(estimatedReportTokens, profile)}{estDetail}");
            if (project.SelectedForMerge.Count < project.FoundFiles.Count) {
                ctx.Log.Detail($"Tokens (all scanned): {TokenCounter.FormatCount(totalTokens, profile)}");
            }
            if (topLargest.Count > 0) {
                ctx.Log.Detail($"Top {topLargest.Count} largest files (by tokens):");
                for (int i = 0; i < topLargest.Count; i++) {
                    string tag = project.SelectedForMerge.Contains(topLargest[i].FilePath) ? "[F]" : "[E]";
                    ctx.Log.Detail($"  {i + 1}. {project.Relative(topLargest[i].FilePath)} {tag} - {TokenCounter.FormatCount(topLargest[i].ProcessedTokens, profile)} tokens");
                }
            }
        }

        if (project.FoundFiles.Count == 0) {
            ctx.Log.Error($"No files matched preset '{project.PresetName}'.");
            return ExitCodes.NothingToConvert;
        }
        return ExitCodes.Success;
    }

    private static TokenizerProfile ResolveTokenizerProfile(ParsedArgs args, CliContext ctx) {
        string? tokArg = args.Value("tokenizer");
        if (string.IsNullOrWhiteSpace(tokArg)) {
            return ctx.Prefs.GetTokenizerProfile();
        }
        try {
            return TokenCounter.ParseProfile(tokArg);
        }
        catch (ArgumentException ex) {
            throw CliException.Usage(ex.Message);
        }
    }

    private static Dictionary<string, int> CountByExtension(ResolvedProject project) {
        return project.FoundFiles
            .GroupBy(f => Path.GetExtension(f).TrimStart('.').ToLowerInvariant())
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => (g.Key.Length == 0 ? "(no extension)" : g.Key), g => g.Count(), StringComparer.OrdinalIgnoreCase);
    }

    private static Dictionary<string, long> ComputeTokensByExtension(
        ResolvedProject project,
        Dictionary<string, int> byExtension,
        ProjectTokenAnalysisResult? tokenAnalysis) {
        var rawSums = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in project.FoundFiles) {
            string ext = Path.GetExtension(file).TrimStart('.').ToLowerInvariant();
            string key = ext.Length == 0 ? "(no extension)" : ext;
            long tokens = tokenAnalysis?.GetMetrics(file).ProcessedTokens ?? 0;
            rawSums[key] = rawSums.GetValueOrDefault(key) + tokens;
        }

        var ordered = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (string key in byExtension.Keys) {
            ordered[key] = rawSums.GetValueOrDefault(key);
        }
        return ordered;
    }
}