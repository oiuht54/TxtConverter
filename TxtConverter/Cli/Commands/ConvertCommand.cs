using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TxtConverter.Core;
using TxtConverter.Core.Logic;
using TxtConverter.Core.Logic.Tokens;
using TxtConverter.Core.Models;
using TxtConverter.Services;

namespace TxtConverter.Cli.Commands;

/// <summary>Full conversion pipeline: scan -> file selection -> txt / merged reports.</summary>
internal sealed class ConvertCommand : CliCommand {
    public override string Name => "convert";
    public override string Summary => "Convert a project folder into AI ready text reports";
    public override string Usage => "convert [path] [options]";
    public override string Description =>
        "Scans the project, compresses every matching file and writes the results into the output folder.\n" +
        "Files that are not selected are still listed in the report, but only as stubs.\n\n" +
        "The output folder is <path>/" + ProjectConstants.OutputDirName + " unless --output is given.";

    public override IReadOnlyList<OptionDef> Options => ProjectOptions.BuildWithSelection(
        new OptionDef { Name = "compress", Short = 'c', TakesValue = false, Negatable = true, Description = "Enable or disable token compression (default: from settings)" },
        new OptionDef { Name = "compact-whitespace", TakesValue = false, Negatable = true, Description = "Compact whitespace and indentation (default: from settings)" },
        new OptionDef { Name = "optimize-scenes", TakesValue = false, Negatable = true, Description = "Optimize Godot/Unity scenes and project configs (default: from settings)" },
        new OptionDef { Name = "strip-geometry-blobs", TakesValue = false, Negatable = true, Description = "Replace raw Godot mesh/collision packed arrays with size markers (default: from settings)" },
        new OptionDef { Name = "compact-json", TakesValue = false, Negatable = true, Description = "Compact JSON data files (default: from settings)" },
        new OptionDef { Name = "strip-comments", TakesValue = false, Negatable = true, Description = "Strip comments and Python docstrings (default: from settings)" },
        new OptionDef { Name = "structure", TakesValue = false, Negatable = true, Description = "Embed the file structure map in the report" },
        new OptionDef { Name = "compact-structure", TakesValue = false, Negatable = true, Description = "Collapse stub entries in the structure map" },
        new OptionDef { Name = "merged", TakesValue = false, Negatable = true, Description = "Generate the single merged source file" },
        new OptionDef { Name = "output", Short = 'o', TakesValue = true, ValueName = "dir", Description = "Output directory (default: " + ProjectConstants.OutputDirName + ")" },
        new OptionDef { Name = "dry-run", TakesValue = false, Description = "Show what would be converted and where, write nothing" }
    );

    public override async Task<int> ExecuteAsync(ParsedArgs args, CliContext ctx) {
        var prefs = ctx.Prefs;
        if (args.Positional.Count > 0 && args.Flag("compress") == true &&
            (args.Positional[0].Equals("none", StringComparison.OrdinalIgnoreCase) ||
             args.Positional[0].Equals("smart", StringComparison.OrdinalIgnoreCase) ||
             args.Positional[0].Equals("maximum", StringComparison.OrdinalIgnoreCase)) &&
            !Directory.Exists(args.Positional[0])) {
            throw CliException.Usage($"-c / --compress is a boolean flag and no longer accepts '{args.Positional[0]}'. Use --compress or --no-compress.");
        }
        EnsureNoExtraArgs(args, 1);
        TokenizerProfile profile = ResolveTokenizerProfile(args, ctx);

        CompressionOptions baseOpts = prefs.GetCompressionOptions();
        CompressionOptions compression = new(
            Enabled: args.Flag("compress") ?? baseOpts.Enabled,
            CompactWhitespace: args.Flag("compact-whitespace") ?? baseOpts.CompactWhitespace,
            OptimizeEngineScenes: args.Flag("optimize-scenes") ?? baseOpts.OptimizeEngineScenes,
            StripGeometryBlobs: args.Flag("strip-geometry-blobs") ?? baseOpts.StripGeometryBlobs,
            CompactJson: args.Flag("compact-json") ?? baseOpts.CompactJson,
            StripComments: args.Flag("strip-comments") ?? baseOpts.StripComments
        );

        var project = await ProjectResolver.ResolveAsync(args, ctx);
        ProjectResolver.ApplySelectionFlags(args, project, ctx);

        if (project.FoundFiles.Count == 0)
            throw new CliException(
                $"No files matched preset '{project.PresetName}' (extensions: {string.Join(",", project.Extensions)}). " +
                "Use --ext to override the extension list.", ExitCodes.NothingToConvert);

        bool genStructure = args.Flag("structure") ?? prefs.GetGenerateStructure();
        bool compactStructure = args.Flag("compact-structure") ?? prefs.GetCompactMode();
        bool genMerged = args.Flag("merged") ?? prefs.GetGenerateMerged();
        if (compactStructure && !genStructure)
            ctx.Log.Warn("--compact-structure has no effect without --structure.");

        string? outputOverride = args.Value("output");
        string outputDir = string.IsNullOrWhiteSpace(outputOverride)
            ? Path.Combine(project.RootPath, ProjectConstants.OutputDirName)
            : (Path.IsPathRooted(outputOverride) ? outputOverride : Path.Combine(project.RootPath, outputOverride));

        ctx.Log.Detail($"Preset: {project.PresetName}{(project.PresetAutoDetected ? " (auto-detected)" : "")}");
        ctx.Log.Detail($"Files found: {project.FoundFiles.Count}, merged in full: {project.SelectedForMerge.Count}, stubs: {project.FoundFiles.Count - project.SelectedForMerge.Count}");
        ctx.Log.Detail($"Compression: {compression.ToTelemetryString()}, merged file: {(genMerged ? "on" : "off")}, tokenizer: {TokenCounter.GetShortLabel(profile)}");

        var compressionJson = CompressionToJson(compression);

        if (args.Flag("dry-run") == true) {
            ProjectTokenAnalysisResult dryAnalysis = await ProjectTokenAnalyzer.AnalyzeAsync(project.FoundFiles, compression, tokenizerProfile: profile);
            ReportOverheadPlan dryOverheadPlan = ReportTokenEstimator.BuildPlan(
                project.RootPath,
                project.FoundFiles,
                project.SelectedForMerge,
                project.IgnoredFolders,
                compression,
                genStructure,
                compactStructure,
                genMerged,
                profile);
            ReportOverheadPlan? dryRawOverheadPlan = (compression.Enabled && genMerged)
                ? ReportTokenEstimator.BuildPlan(
                    project.RootPath,
                    project.FoundFiles,
                    project.SelectedForMerge,
                    project.IgnoredFolders,
                    CompressionOptions.Disabled,
                    genStructure,
                    compactStructure,
                    generateMerged: true,
                    profile)
                : null;

            long dryTotalRaw = dryAnalysis.TotalRawTokens;
            long dryTotalTokens = dryAnalysis.TotalProcessedTokens;
            (long drySelectedRaw, long drySelectedTokens) = dryAnalysis.SumFor(project.SelectedForMerge);
            double drySavedPercent = TokenCounter.CalculateSavingsPercent(drySelectedRaw, drySelectedTokens);
            long dryReportOverhead = dryOverheadPlan.CalculateFramingOverhead(project.SelectedForMerge.Count);
            long dryEstimatedReport = dryOverheadPlan.EstimateMergedTokens(project.SelectedForMerge, dryAnalysis);
            long dryEstimatedRawReport = dryRawOverheadPlan != null
                ? dryRawOverheadPlan.EstimateMergedTokens(project.SelectedForMerge.Count, drySelectedRaw)
                : dryOverheadPlan.EstimateMergedTokens(project.SelectedForMerge.Count, drySelectedRaw);
            IReadOnlyList<FileTokenMetrics> dryTopLargest = dryAnalysis.GetTopLargest(
                project.SelectedForMerge.Count > 0 ? project.SelectedForMerge : project.FoundFiles, 5);

            if (ctx.Json) {
                ctx.Log.EmitJson(new Dictionary<string, object?> {
                    { "ok", true },
                    { "command", "convert" },
                    { "dryRun", true },
                    { "root", project.RootPath },
                    { "preset", project.PresetName },
                    { "outputDirectory", outputDir },
                    { "filesFound", project.FoundFiles.Count },
                    { "filesMerged", project.SelectedForMerge.Count },
                    { "filesStubbed", project.FoundFiles.Count - project.SelectedForMerge.Count },
                    { "compression", compressionJson },
                    { "generateStructure", genStructure },
                    { "generateMerged", genMerged },
                    { "files", project.FoundFiles.Select(project.Relative).ToList() },
                    { "tokenizer", TokenCounter.ToConfigKey(profile) },
                    { "tokensTotalRaw", dryTotalRaw },
                    { "tokensTotal", dryTotalTokens },
                    { "tokensSelectedRaw", drySelectedRaw },
                    { "tokensSelected", drySelectedTokens },
                    { "tokensReportOverhead", dryReportOverhead },
                    { "tokensEstimatedReport", dryEstimatedReport },
                    { "tokensEstimatedRawReport", dryEstimatedRawReport },
                    { "tokensSavedPercent", drySavedPercent },
                    { "largestFiles", BuildLargestFilesJson(dryTopLargest, project) }
                });
            }
            else {
                ctx.Log.Section("Dry run - nothing was written");
                ctx.Log.Line($"Output directory: {outputDir}");
                ctx.Log.Line($"Merged in full ({project.SelectedForMerge.Count}):");
                foreach (string file in project.SelectedForMerge.OrderBy(project.Relative, StringComparer.OrdinalIgnoreCase).Take(200))
                    ctx.Log.Line($"  [F] {project.Relative(file)} ({TokenCounter.FormatCount(dryAnalysis.GetMetrics(file).ProcessedTokens, profile)} tokens)");
                if (project.SelectedForMerge.Count > 200)
                    ctx.Log.Line($"  ... and {project.SelectedForMerge.Count - 200} more");
                if (compression.Enabled && drySelectedRaw > drySelectedTokens) {
                    ctx.Log.Line($"Tokens (selected): {TokenCounter.FormatCount(drySelectedTokens, profile)} (raw: {TokenCounter.FormatCount(drySelectedRaw, profile)}, saved {drySavedPercent.ToString("0.0", CultureInfo.InvariantCulture)}%)");
                }
                else {
                    ctx.Log.Line($"Tokens (selected): {TokenCounter.FormatCount(drySelectedTokens, profile)}");
                }
                string estDetail = dryReportOverhead > 0
                    ? $" (files: {TokenCounter.FormatCount(drySelectedTokens, profile)}, overhead: +{TokenCounter.FormatCount(dryReportOverhead, profile)})"
                    : string.Empty;
                ctx.Log.Line($"Estimated report tokens ({TokenCounter.GetShortLabel(profile)}): {TokenCounter.FormatCount(dryEstimatedReport, profile)}{estDetail}");
                if (project.SelectedForMerge.Count < project.FoundFiles.Count) {
                    ctx.Log.Line($"Tokens (all scanned): {TokenCounter.FormatCount(dryTotalTokens, profile)}");
                }
                PrintTopLargest(dryTopLargest, project, ctx, profile);
            }
            return ExitCodes.Success;
        }

        var orchestrator = new ConversionOrchestrator(
            project.RootPath,
            project.FoundFiles,
            project.SelectedForMerge,
            project.IgnoredFolders,
            genStructure,
            compactStructure,
            compression,
            genMerged,
            outputOverride,
            profile);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var lastPercent = -1;
        var progress = new DirectProgress<double>(value => {
            int percent = (int)(value * 100);
            if (percent % 5 == 0 && percent != lastPercent) {
                lastPercent = percent;
                ctx.Log.Detail($"Processing files: {percent}%");
            }
        });
        var status = new DirectProgress<string>(message => ctx.Log.Detail(message));

        ConversionSummary summary = await orchestrator.RunAsync(progress, status);
        stopwatch.Stop();

        TelemetryService.Instance.TrackEvent("conversion_completed", new Dictionary<string, object> {
            { "surface", "cli" },
            { "files_processed", project.FoundFiles.Count },
            { "files_merged", project.SelectedForMerge.Count },
            { "duration_ms", (long)stopwatch.Elapsed.TotalMilliseconds },
            { "preset", project.PresetName },
            { "compression", compression.ToTelemetryString() },
            { "tokenizer", TokenCounter.ToConfigKey(summary.TokenizerProfile) },
            { "tokens_selected", summary.SelectedProcessedTokens },
            { "tokens_merged_report", summary.MergedReportTokens ?? 0 }
        });

        var artifacts = DescribeOutput(outputDir, project, summary);
        double savedPercent = TokenCounter.CalculateSavingsPercent(summary.SelectedRawTokens, summary.SelectedProcessedTokens);

        prefs.SetLastSourceDir(project.RootPath);
        prefs.SetLastPreset(project.PresetName);

        if (ctx.Json) {
            ctx.Log.EmitJson(new Dictionary<string, object?> {
                { "ok", true },
                { "command", "convert" },
                { "root", project.RootPath },
                { "preset", project.PresetName },
                { "outputDirectory", outputDir },
                { "filesFound", project.FoundFiles.Count },
                { "filesMerged", project.SelectedForMerge.Count },
                { "filesStubbed", project.FoundFiles.Count - project.SelectedForMerge.Count },
                { "compression", compressionJson },
                { "durationMs", (long)stopwatch.Elapsed.TotalMilliseconds },
                { "artifacts", artifacts },
                { "tokenizer", TokenCounter.ToConfigKey(summary.TokenizerProfile) },
                { "tokensTotalRaw", summary.TotalRawTokens },
                { "tokensTotal", summary.TotalProcessedTokens },
                { "tokensSelectedRaw", summary.SelectedRawTokens },
                { "tokensSelected", summary.SelectedProcessedTokens },
                { "tokensPerFileTotal", summary.PerFileTotalTokens },
                { "tokensMergedReport", summary.MergedReportTokens },
                { "tokensSavedPercent", savedPercent },
                { "largestFiles", BuildLargestFilesJson(summary.TopLargestFiles, project) }
            });
        }
        else {
            ctx.Log.Section($"Done in {stopwatch.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)}s");
            ctx.Log.Line("Results: " + outputDir);
            foreach (string artifact in artifacts)
                ctx.Log.Line("  " + artifact);
            if (compression.Enabled && summary.SelectedRawTokens > summary.SelectedProcessedTokens) {
                ctx.Log.Line($"Tokens (selected): {TokenCounter.FormatCount(summary.SelectedProcessedTokens, summary.TokenizerProfile)} (raw: {TokenCounter.FormatCount(summary.SelectedRawTokens, summary.TokenizerProfile)}, saved {savedPercent.ToString("0.0", CultureInfo.InvariantCulture)}%)");
            }
            else {
                ctx.Log.Line($"Tokens (selected): {TokenCounter.FormatCount(summary.SelectedProcessedTokens, summary.TokenizerProfile)}");
            }
            if (summary.MergedReportTokens.HasValue) {
                ctx.Log.Line($"Merged report tokens ({TokenCounter.GetShortLabel(summary.TokenizerProfile)}): {TokenCounter.FormatCount(summary.MergedReportTokens.Value, summary.TokenizerProfile)}");
            }
            else {
                ctx.Log.Line($"Per-file output tokens ({TokenCounter.GetShortLabel(summary.TokenizerProfile)}): {TokenCounter.FormatCount(summary.PerFileTotalTokens, summary.TokenizerProfile)}");
            }
            PrintTopLargest(summary.TopLargestFiles, project, ctx, summary.TokenizerProfile);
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

    private static List<Dictionary<string, object?>> BuildLargestFilesJson(
        IReadOnlyList<FileTokenMetrics> topLargest,
        ResolvedProject project) {
        return topLargest.Select(m => new Dictionary<string, object?> {
            { "path", project.Relative(m.FilePath) },
            { "tokens", m.ProcessedTokens },
            { "rawTokens", m.RawTokens },
            { "selected", project.SelectedForMerge.Contains(m.FilePath) }
        }).ToList();
    }

    private static void PrintTopLargest(
        IReadOnlyList<FileTokenMetrics> topLargest,
        ResolvedProject project,
        CliContext ctx,
        TokenizerProfile profile) {
        if (topLargest.Count == 0) return;
        ctx.Log.Line($"Top {topLargest.Count} largest files (by tokens):");
        for (int i = 0; i < topLargest.Count; i++) {
            string tag = project.SelectedForMerge.Contains(topLargest[i].FilePath) ? "[F]" : "[E]";
            ctx.Log.Line($"  {i + 1}. {project.Relative(topLargest[i].FilePath)} {tag} - {TokenCounter.FormatCount(topLargest[i].ProcessedTokens, profile)} tokens");
        }
    }

    private static Dictionary<string, object?> CompressionToJson(CompressionOptions compression) => new() {
        { "enabled", compression.Enabled },
        { "compactWhitespace", compression.CompactWhitespace },
        { "optimizeEngineScenes", compression.OptimizeEngineScenes },
        { "stripGeometryBlobs", compression.StripGeometryBlobs },
        { "compactJson", compression.CompactJson },
        { "stripComments", compression.StripComments }
    };

    private static List<string> DescribeOutput(string outputDir, ResolvedProject project, ConversionSummary summary) {
        var artifacts = new List<string>();
        if (!Directory.Exists(outputDir)) return artifacts;
        string projectName = Path.GetFileName(project.RootPath.TrimEnd(Path.DirectorySeparatorChar));
        string merged = Path.Combine(outputDir, "_" + projectName + ProjectConstants.MergedFileSuffix);
        if (File.Exists(merged)) {
            string tokenPart = summary.MergedReportTokens.HasValue
                ? $", {TokenCounter.FormatCount(summary.MergedReportTokens.Value, summary.TokenizerProfile)} tokens"
                : string.Empty;
            artifacts.Add($"{Path.GetFileName(merged)} ({new FileInfo(merged).Length / 1024} KB{tokenPart}, full source)");
        }
        int perFile = Directory.GetFiles(outputDir, "*.txt").Length - (File.Exists(merged) ? 1 : 0);
        if (perFile > 0)
            artifacts.Add($"{perFile} compressed .txt files");
        return artifacts;
    }

    private sealed class DirectProgress<T> : IProgress<T> {
        private readonly Action<T> _handler;
        public DirectProgress(Action<T> handler) => _handler = handler;
        public void Report(T value) => _handler(value);
    }
}