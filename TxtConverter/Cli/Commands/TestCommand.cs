using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using TxtConverter.Core;
using TxtConverter.Core.Logic;
using TxtConverter.Core.Logic.Processing;
using TxtConverter.Core.Logic.Processing.Compressors;
using TxtConverter.Core.Logic.Tokens;
using TxtConverter.Core.Models;
using TxtConverter.Services;

namespace TxtConverter.Cli.Commands;

/// <summary>
/// Self test of the CLI and the conversion pipeline. Creates a throw away sample project in the
/// temp folder and runs the real production code against it: scanning, preset auto detection,
/// compression, AST optimization, comment/whitespace safety, JSON/config compaction, structure map,
/// merged file, token analysis and glob selection.
/// No network access and no telemetry unless --online is passed.
/// </summary>
internal sealed class TestCommand : CliCommand {
    public override string Name => "test";
    public override string Summary => "Verify the CLI and the conversion pipeline (self test)";
    public override string Usage => "test [options]";
    public override string Description =>
        "Builds a temporary sample project, runs the whole conversion chain on it and checks the results.\n" +
        "Nothing outside the temp folder is touched, no telemetry is sent and (unless --online is used)\n" +
        "no network request is made.\n\n" +
        "Exit code 0 means every check passed.";

    public override IReadOnlyList<OptionDef> Options => new List<OptionDef> {
        new OptionDef { Name = "keep", TakesValue = false, Description = "Keep the temporary sample project for inspection" },
        new OptionDef { Name = "online", TakesValue = false, Description = "Also run checks that need internet access (GitHub release check)" }
    };

    private sealed record CheckResult(string Name, string Status, string Detail);
    private const string StatusPass = "PASS";
    private const string StatusFail = "FAIL";
    private const string StatusSkip = "SKIP";

    public override async Task<int> ExecuteAsync(ParsedArgs args, CliContext ctx) {
        EnsureNoExtraArgs(args, 0);
        bool online = args.Flag("online") == true;
        bool keep = args.Flag("keep") == true;
        TelemetryService.Instance.Suppress = true;
        string fixtureRoot = Path.Combine(Path.GetTempPath(), "TxtConverterCliTest_" + Guid.NewGuid().ToString("N")[..8]);
        var results = new List<CheckResult>();
        var stopwatch = Stopwatch.StartNew();

        ctx.Log.Line($"TxtConverter self test v{ProjectConstants.CurrentVersion}");
        ctx.Log.Detail($"Sample project: {fixtureRoot}");
        ctx.Log.Detail("Telemetry is disabled for this command.");
        ctx.Log.Line("");

        try {
            results.Add(CheckRuntime());
            results.Add(CheckSettings());
            results.Add(CheckLocalization());
            results.Add(CheckPresets());
            results.Add(CheckTokenCounter());
            results.Add(CheckTreeNodeTokens());

            CreateFixture(fixtureRoot);
            results.Add(CheckAutoDetect(fixtureRoot));
            results.Add(CheckScan(fixtureRoot));
            results.Add(CheckMarkdownFiltering(fixtureRoot));
            results.Add(CheckCompression(fixtureRoot));
            results.Add(CheckTokenAnalysis(fixtureRoot));
            results.Add(CheckGodotSceneAstFixes());
            results.Add(CheckCommentAndWhitespaceSafety());
            results.Add(CheckJsonAndProjectCompaction());
            results.Add(CheckGlobs());
            results.Add(CheckExclusions());
            results.Add(CheckPresetsShow(ctx));
            results.Add(CheckUpdateOptions());
            results.Add(CheckNoAiFeature());
            results.Add(CheckLegacySettings());
            results.Add(CheckRemovedCompressionOption(fixtureRoot, ctx));

            var project = ResolveFixture(fixtureRoot, ctx);
            var convert = RunConversion(project, ctx, CompressionOptions.DefaultMax);
            results.Add(CheckMerged(convert));
            results.Add(CheckTextOnlyOutput(convert));
            results.Add(CheckCompressionSelection(project, ctx));
            results.Add(CheckMergedTokenCount(project, ctx));
            results.Add(CheckCliTokensJson(fixtureRoot));
            results.Add(CheckReportOverheadEstimator(project, ctx));
            results.Add(CheckTokenizerSettingsAndCli(fixtureRoot));

            results.Add(online
                ? await CheckOnlineAsync(ctx)
                : new CheckResult("update-check", StatusSkip, "network checks disabled (use --online)"));
        }
        catch (Exception ex) {
            results.Add(new CheckResult("test-runner", StatusFail, ex.Message));
        }
        finally {
            stopwatch.Stop();
            if (keep) {
                ctx.Log.Detail($"Sample project kept at: {fixtureRoot}");
            }
            else {
                TryDeleteDirectory(fixtureRoot);
            }
        }

        PrintResults(results, ctx);
        return results.Any(r => r.Status == StatusFail) ? ExitCodes.Failure : ExitCodes.Success;
    }

    // ---------------------------------------------------------------- checks
    private static CheckResult CheckRuntime() {
        string detail = $"{RuntimeInformation.FrameworkDescription} ({RuntimeInformation.RuntimeIdentifier ?? "portable"})";
        return new CheckResult("runtime", StatusPass, detail);
    }

    private static CheckResult CheckSettings() {
        var prefs = PreferenceManager.Instance;
        string language = prefs.GetLanguage();
        if (language is not (ProjectConstants.LangEn or ProjectConstants.LangRu))
            return new CheckResult("settings", StatusFail, $"unexpected saved language '{language}'");
        return new CheckResult("settings", StatusPass, prefs.SettingsPath);
    }

    private static CheckResult CheckLocalization() {
        var manager = LanguageManager.Instance;
        string original = PreferenceManager.Instance.GetLanguage();
        string[] keysToVerify = {
            "report_structure_header",
            "ui_status_counting_tokens",
            "ui_tokens_footer_format",
            "log_tokens_top_files",
            "ui_settings_tokenizer",
            "ui_tokenizer_gemini",
            "ui_tokenizer_short_gemini",
            "log_tokens_estimated_report"
        };
        try {
            var enValues = new Dictionary<string, string>(StringComparer.Ordinal);
            manager.SetLanguage(ProjectConstants.LangEn, persist: false);
            foreach (string key in keysToVerify) {
                string val = manager.GetString(key);
                if (val.StartsWith("!") || string.IsNullOrWhiteSpace(val))
                    return new CheckResult("localization", StatusFail, $"English key '{key}' did not load");
                enValues[key] = val;
            }
            manager.SetLanguage(ProjectConstants.LangRu, persist: false);
            foreach (string key in keysToVerify) {
                string ruVal = manager.GetString(key);
                if (ruVal.StartsWith("!") || string.IsNullOrWhiteSpace(ruVal))
                    return new CheckResult("localization", StatusFail, $"Russian key '{key}' did not load");
                if (enValues[key] == ruVal)
                    return new CheckResult("localization", StatusFail, $"en and ru values for '{key}' are identical");
            }
            return new CheckResult("localization", StatusPass, "en + ru resource dictionaries loaded");
        }
        finally {
            manager.SetLanguage(original, persist: false);
        }
    }

    private static CheckResult CheckPresets() {
        var presets = PresetManager.Instance;
        int count = presets.GetPresetNames().Count();
        if (count == 0) return new CheckResult("presets", StatusFail, "no presets loaded");
        if (!presets.IsPresetBuiltIn("Godot Engine"))
            return new CheckResult("presets", StatusFail, "built-in preset 'Godot Engine' is missing");
        string gdExts = presets.GetExtensionsFor("Godot Engine");
        if (!gdExts.Contains("gd") || !gdExts.Contains("md"))
            return new CheckResult("presets", StatusFail, "Godot Engine preset extensions missing expected entries");
        int custom = presets.GetPresetNames().Count(name => !presets.IsPresetBuiltIn(name));
        return new CheckResult("presets", StatusPass, $"{count} presets ({custom} custom)");
    }

    private static CheckResult CheckTokenCounter() {
        if (TokenCounter.CountTokens("") != 0)
            return new CheckResult("token-counter", StatusFail, "empty string did not return 0 tokens");
        if (TokenCounter.CountTokens((string?)null) != 0)
            return new CheckResult("token-counter", StatusFail, "null string did not return 0 tokens");
        int enTokens = TokenCounter.CountTokens("Hello, world!");
        if (enTokens <= 0)
            return new CheckResult("token-counter", StatusFail, "expected >0 tokens for English sample");
        int ruTokens = TokenCounter.CountTokens("Привет мир");
        if (ruTokens <= 0)
            return new CheckResult("token-counter", StatusFail, "expected >0 tokens for Cyrillic sample");
        int specialTokens = TokenCounter.CountTokens("<|endoftext|>");
        if (specialTokens <= 0)
            return new CheckResult("token-counter", StatusFail, "expected >0 tokens for '<|endoftext|>'");
        if (TokenCounter.FormatCompact(420) != "420")
            return new CheckResult("token-counter", StatusFail, $"FormatCompact(420) returned '{TokenCounter.FormatCompact(420)}'");
        if (TokenCounter.FormatCompact(1500) != "1.5K")
            return new CheckResult("token-counter", StatusFail, $"FormatCompact(1500) returned '{TokenCounter.FormatCompact(1500)}'");
        if (TokenCounter.FormatCompact(999_990) != "1M")
            return new CheckResult("token-counter", StatusFail, $"FormatCompact(999_990) returned '{TokenCounter.FormatCompact(999_990)}'");

        int gemDigits5 = TokenCounter.CountTokens("12345", TokenizerProfile.GoogleGemini);
        if (gemDigits5 != 5)
            return new CheckResult("token-counter", StatusFail, $"expected Gemini split_digits for '12345' == 5, got {gemDigits5}");
        int gemDigits2 = TokenCounter.CountTokens("42", TokenizerProfile.GoogleGemini);
        if (gemDigits2 != 2)
            return new CheckResult("token-counter", StatusFail, $"expected Gemini split_digits for '42' == 2, got {gemDigits2}");

        const string sample = "const x = [100, 200]; // Привет";
        int sampleO200k = TokenCounter.CountTokens(sample, TokenizerProfile.OpenAiO200k);
        int sampleGemini = TokenCounter.CountTokens(sample, TokenizerProfile.GoogleGemini);
        int sampleClaude = TokenCounter.CountTokens(sample, TokenizerProfile.AnthropicClaude);
        if (sampleGemini <= sampleO200k)
            return new CheckResult("token-counter", StatusFail, $"expected Gemini ({sampleGemini}) > o200k ({sampleO200k}) for mixed code/Cyrillic sample");
        if (sampleClaude <= sampleO200k)
            return new CheckResult("token-counter", StatusFail, $"expected Claude ({sampleClaude}) > o200k ({sampleO200k}) for mixed code/Cyrillic sample");

        if (TokenCounter.ParseProfile("gemini") != TokenizerProfile.GoogleGemini)
            return new CheckResult("token-counter", StatusFail, "ParseProfile('gemini') did not return GoogleGemini");
        if (TokenCounter.ToConfigKey(TokenizerProfile.AnthropicClaude) != "claude")
            return new CheckResult("token-counter", StatusFail, "ToConfigKey(AnthropicClaude) did not return 'claude'");

        return new CheckResult("token-counter", StatusPass, $"o200k_base + Gemini/Claude estimators active (en={enTokens}, ru={ruTokens}, sample={sampleO200k}/{sampleGemini}/{sampleClaude})");
    }

    private static CheckResult CheckTreeNodeTokens() {
        var folder = new FileTreeNode { Name = "scripts", IsFile = false };
        var file1 = new FileTreeNode {
            Name = "a.gd",
            FullPath = "a.gd",
            IsFile = true,
            Parent = folder,
            TokenCount = 300,
            IsChecked = true
        };
        var file2 = new FileTreeNode {
            Name = "b.gd",
            FullPath = "b.gd",
            IsFile = true,
            Parent = folder,
            TokenCount = 700,
            IsChecked = false
        };
        folder.Children.Add(file1);
        folder.Children.Add(file2);
        folder.RecalculateState();
        if (folder.TokenCount != 1000)
            return new CheckResult("tree-node-tokens", StatusFail, $"expected folder TokenCount=1000, got {folder.TokenCount}");
        if (folder.SelectedTokenCount != 300)
            return new CheckResult("tree-node-tokens", StatusFail, $"expected folder SelectedTokenCount=300, got {folder.SelectedTokenCount}");
        if (folder.IsChecked != null)
            return new CheckResult("tree-node-tokens", StatusFail, $"expected folder IsChecked=null, got {folder.IsChecked}");
        folder.IsChecked = true;
        if (folder.SelectedTokenCount != 1000)
            return new CheckResult("tree-node-tokens", StatusFail, $"expected SelectedTokenCount=1000 after checking folder, got {folder.SelectedTokenCount}");
        folder.IsChecked = false;
        if (folder.SelectedTokenCount != 0)
            return new CheckResult("tree-node-tokens", StatusFail, $"expected SelectedTokenCount=0 after unchecking folder, got {folder.SelectedTokenCount}");
        return new CheckResult("tree-node-tokens", StatusPass, "folder/file token rollup and selection updates verified");
    }

    private static CheckResult CheckTokenAnalysis(string root) {
        var scanner = new FileScanner(
            SplitPresetList(PresetManager.Instance.GetExtensionsFor("Godot Engine")),
            SplitPresetList(PresetManager.Instance.GetIgnoredFoldersFor("Godot Engine")));
        List<string> files = scanner.ScanAsync(root).GetAwaiter().GetResult();

        ProjectTokenAnalysisResult disabledResult = ProjectTokenAnalyzer
            .AnalyzeAsync(files, CompressionOptions.Disabled)
            .GetAwaiter().GetResult();
        ProjectTokenAnalysisResult defaultResult = ProjectTokenAnalyzer
            .AnalyzeAsync(files, CompressionOptions.DefaultMax)
            .GetAwaiter().GetResult();

        if (defaultResult.TotalProcessedTokens >= disabledResult.TotalRawTokens)
            return new CheckResult("token-analysis", StatusFail,
                $"compressed tokens ({defaultResult.TotalProcessedTokens}) were not less than raw tokens ({disabledResult.TotalRawTokens})");

        IReadOnlyList<FileTokenMetrics> top = defaultResult.GetTopLargest(count: 5);
        if (top.Count == 0 || top.Count > 5)
            return new CheckResult("token-analysis", StatusFail, $"unexpected GetTopLargest count: {top.Count}");
        for (int i = 1; i < top.Count; i++) {
            if (top[i].ProcessedTokens > top[i - 1].ProcessedTokens)
                return new CheckResult("token-analysis", StatusFail, "GetTopLargest results were not sorted descending by ProcessedTokens");
        }

        string missingPath = Path.Combine(root, "__missing_file__.gd");
        ProjectTokenAnalysisResult missingResult = ProjectTokenAnalyzer
            .AnalyzeAsync(new[] { missingPath }, CompressionOptions.DefaultMax)
            .GetAwaiter().GetResult();
        if (missingResult.TotalProcessedTokens != 0 || missingResult.GetMetrics(missingPath).ProcessedTokens != 0)
            return new CheckResult("token-analysis", StatusFail, "missing file analysis did not yield 0 tokens");

        return new CheckResult("token-analysis", StatusPass,
            $"raw={disabledResult.TotalRawTokens} -> compressed={defaultResult.TotalProcessedTokens} tokens, top={top.Count}");
    }

    private static CheckResult CheckAutoDetect(string root) {
        string? detected = PresetManager.Instance.AutoDetectPreset(root);
        return detected == "Godot Engine"
            ? new CheckResult("auto-detect", StatusPass, "project.godot detected as 'Godot Engine'")
            : new CheckResult("auto-detect", StatusFail, $"expected 'Godot Engine', got '{detected ?? "nothing"}'");
    }

    private static CheckResult CheckScan(string root) {
        var scanner = new FileScanner(
            SplitPresetList(PresetManager.Instance.GetExtensionsFor("Godot Engine")),
            SplitPresetList(PresetManager.Instance.GetIgnoredFoldersFor("Godot Engine")));
        List<string> files = scanner.ScanAsync(root).GetAwaiter().GetResult();
        var names = files.Select(f => Path.GetFileName(f)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string[] expected = { "project.godot", "player.gd", "enemy.gd", "main.tscn", "README.md" };
        var missing = expected.Where(e => !names.Contains(e)).ToList();
        if (missing.Count > 0)
            return new CheckResult("scan", StatusFail, "missing: " + string.Join(", ", missing));
        if (names.Contains("ThirdParty.cs"))
            return new CheckResult("scan", StatusFail, "extension filter leaked a .cs file into a Godot preset");
        return new CheckResult("scan", StatusPass, $"{files.Count} files matched the preset");
    }

    private static CheckResult CheckMarkdownFiltering(string root) {
        var scanner = new FileScanner(
            new List<string> { "gd" },
            new List<string> { ProjectConstants.OutputDirName, ".godot" });
        List<string> files = scanner.ScanAsync(root).GetAwaiter().GetResult();
        var names = files.Select(f => Path.GetFileName(f)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (names.Contains("README.md"))
            return new CheckResult("markdown-filter", StatusFail, "README.md was leaked even though 'md' was excluded from extensions");
        if (!names.Contains("player.gd"))
            return new CheckResult("markdown-filter", StatusFail, "player.gd was missing when filtering for 'gd'");
        return new CheckResult("markdown-filter", StatusPass, ".md files strictly obey extension filter");
    }

    private static CheckResult CheckCompression(string root) {
        string sample = Path.Combine(root, "scripts", "sample.gd");
        string processedDisabled = new FileContentProcessor(CompressionOptions.Disabled).ReadAndProcess(sample);
        string processedDefault = new FileContentProcessor(CompressionOptions.DefaultMax).ReadAndProcess(sample);
        string processedNoComments = new FileContentProcessor(CompressionOptions.DefaultMax with { StripComments = true }).ReadAndProcess(sample);
        if (processedDisabled.Length == 0 || processedDefault.Length == 0 || processedNoComments.Length == 0)
            return new CheckResult("compression", StatusFail, "a compression pass produced empty output");
        if (!processedDisabled.Contains("SELF_TEST_COMMENT", StringComparison.Ordinal))
            return new CheckResult("compression", StatusFail, "disabled compression unexpectedly dropped comment");
        if (!processedDisabled.Contains("\n\n\n", StringComparison.Ordinal))
            return new CheckResult("compression", StatusFail, "fixture no longer contains repeated empty lines");
        if (!processedDefault.Contains("SELF_TEST_COMMENT", StringComparison.Ordinal))
            return new CheckResult("compression", StatusFail, "DefaultMax unexpectedly stripped comments when StripComments=false");
        if (processedDefault.Contains("\n\n\n", StringComparison.Ordinal))
            return new CheckResult("compression", StatusFail, "DefaultMax kept repeated empty lines");
        if (processedNoComments.Contains("SELF_TEST_COMMENT", StringComparison.Ordinal))
            return new CheckResult("compression", StatusFail, "StripComments=true did not strip comment");

        string scene = Path.Combine(root, "scenes", "repeated.tscn");
        string sceneNone = new FileContentProcessor(CompressionOptions.Disabled).ReadAndProcess(scene);
        string sceneMax = new FileContentProcessor(CompressionOptions.DefaultMax).ReadAndProcess(scene);
        if (!sceneMax.Contains("@Group(3)", StringComparison.Ordinal))
            return new CheckResult("compression", StatusFail, "DefaultMax did not group repeated sibling nodes with @Group(3)");
        if (sceneMax.Contains("@Repeated(", StringComparison.Ordinal) || sceneMax.Contains("\"null\"", StringComparison.Ordinal))
            return new CheckResult("compression", StatusFail, "scene optimizer emitted legacy @Repeated or \"null\" artifact");
        foreach (string expectedToken in new[] { "Tile1", "Tile2", "Tile3", "[0,0]", "[16,0]", "[32,0]" }) {
            if (!sceneMax.Contains(expectedToken, StringComparison.Ordinal))
                return new CheckResult("compression", StatusFail, $"grouped scene omitted '{expectedToken}'");
        }
        if (sceneMax.Length >= sceneNone.Length)
            return new CheckResult("compression", StatusFail, "compressed scene was not smaller than raw scene");

        return new CheckResult("compression", StatusPass,
            $"gd off {processedDisabled.Length}B / ws {processedDefault.Length}B / -comments {processedNoComments.Length}B, tscn {sceneNone.Length}B -> {sceneMax.Length}B");
    }

    private static CheckResult CheckGodotSceneAstFixes() {
        const string richTscn =
            "[gd_scene load_steps=6 format=3]\n\n" +
            "[ext_resource type=\"PackedScene\" path=\"res://assets/brute.glb\" id=\"ext1\"]\n" +
            "[ext_resource type=\"Script\" path=\"res://src/enemies/brute.gd\" id=\"ext2\"]\n\n" +
            "[sub_resource type=\"StandardMaterial3D\" id=\"mat1\"]\n" +
            "albedo_color = Color(1, 0, 0, 1)\n\n" +
            "[sub_resource type=\"StandardMaterial3D\" id=\"mat2\"]\n" +
            "albedo_color = Color(1, 0, 0, 1)\n\n" +
            "[sub_resource type=\"ConcavePolygonShape3D\" id=\"shape1\"]\n" +
            "data = PackedVector3Array(0, 0, 0, 1, 0, 0, 0, 1, 0)\n\n" +
            "[sub_resource type=\"ArrayMesh\" id=\"mesh1\"]\n" +
            "resource_name = \"SingleUseDetailedMesh_WithLongCanonicalMatExpansion_0123456789_0123456789_0123456789_0123456789\"\n" +
            "shadow_mesh = SubResource(\"mat1\")\n" +
            "_surfaces = [{\n" +
            "\"material\": SubResource(\"mat1\"),\n" +
            "\"vertex_data\": PackedByteArray(\"AAAAAP//\")\n" +
            "}]\n\n" +
            "[sub_resource type=\"Animation\" id=\"anim1\"]\n" +
            "resource_name = \"attack\"\n" +
            "length = 0.6\n" +
            "tracks/0/type = \"value\"\n" +
            "tracks/0/path = NodePath(\"Enemy:position\")\n" +
            "tracks/1/type = \"method\"\n\n" +
            "[sub_resource type=\"AnimationLibrary\" id=\"anim_lib1\"]\n" +
            "_data = {\n" +
            "&\"attack\": SubResource(\"anim1\")\n" +
            "}\n\n" +
            "[node name=\"Main\" type=\"Node3D\"]\n\n" +
            "[node name=\"Enemy\" parent=\".\" instance=ExtResource(\"ext1\")]\n" +
            "transform = Transform3D(-1, 0, 0, 0, 1, 0, 0, 0, -1, 1, 2, 3)\n" +
            "script = ExtResource(\"ext2\")\n\n" +
            "[node name=\"VisualA\" type=\"MeshInstance3D\" parent=\".\"]\n" +
            "material_override = SubResource(\"mat1\")\n" +
            "mesh = SubResource(\"mesh1\")\n\n" +
            "[node name=\"VisualB\" type=\"MeshInstance3D\" parent=\".\"]\n" +
            "material_override = SubResource(\"mat2\")\n\n" +
            "[node name=\"ImportedRoot\" parent=\".\" instance=ExtResource(\"ext1\")]\n\n" +
            "[node name=\"ImplicitCol\" type=\"CollisionShape3D\" parent=\"ImportedRoot/ImplicitMesh\"]\n" +
            "shape = SubResource(\"shape1\")\n" +
            "raw_blob = PackedByteArray(\"AAAAAP//\")\n\n" +
            "[node name=\"Skeleton3D\" parent=\"ImportedRoot\"]\n" +
            "bones/0/enabled = true\n" +
            "bones/0/position = Vector3(0, 1, 0)\n" +
            "bones/0/rotation = Quaternion(0, 0, 0, 1)\n" +
            "bones/0/scale = Vector3(1, 1, 1)\n\n" +
            "[node name=\"Sign\" type=\"Label3D\" parent=\".\"]\n" +
            "text = \"BIO\n" +
            "HEART\"\n\n" +
            "[node name=\"AnimPlayer\" type=\"AnimationPlayer\" parent=\".\"]\n" +
            "libraries = {\n" +
            "&\"\": SubResource(\"anim_lib1\")\n" +
            "}\n\n" +
            "[node name=\"VatA\" parent=\".\" instance=ExtResource(\"ext1\")]\n" +
            "transform = Transform3D(1, 0, 0, 0, 1, 0, 0, 0, 1, 10, 0, 0)\n\n" +
            "[node name=\"Mesh\" type=\"MeshInstance3D\" parent=\"VatA\"]\n" +
            "material_override = SubResource(\"mat1\")\n\n" +
            "[node name=\"CollisionShape3D\" parent=\"VatA/Body/StaticBody3D\"]\n" +
            "shape = SubResource(\"shape1\")\n\n" +
            "[node name=\"VatB\" parent=\".\" instance=ExtResource(\"ext1\")]\n" +
            "transform = Transform3D(1, 0, 0, 0, 1, 0, 0, 0, 1, 14, 0, 0)\n\n" +
            "[node name=\"Mesh\" type=\"MeshInstance3D\" parent=\"VatB\"]\n" +
            "material_override = SubResource(\"mat1\")\n\n" +
            "[node name=\"CollisionShape3D\" parent=\"VatB/Body/StaticBody3D\"]\n" +
            "shape = SubResource(\"shape1\")\n";

        string withBlobs = new FileContentProcessor(CompressionOptions.DefaultMax).ProcessContent(richTscn, "rich.tscn");
        string keepBlobs = new FileContentProcessor(CompressionOptions.DefaultMax with { StripGeometryBlobs = false }).ProcessContent(richTscn, "rich.tscn");

        if (!withBlobs.Contains("[ext]", StringComparison.Ordinal) ||
            !withBlobs.Contains("res://assets/brute.glb", StringComparison.Ordinal) ||
            !withBlobs.Contains("res://src/enemies/brute.gd", StringComparison.Ordinal))
            return new CheckResult("godot-ast", StatusFail, "missing [ext] resource mapping");
        if (!withBlobs.Contains("[defs]", StringComparison.Ordinal) ||
            !withBlobs.Contains("$D0 = StdMat{albedo_color:[1,0,0,1]}", StringComparison.Ordinal))
            return new CheckResult("godot-ast", StatusFail, "identical StandardMaterial3D SubResources were not deduplicated into $D0");
        if (withBlobs.Contains("$D1 = StdMat", StringComparison.Ordinal))
            return new CheckResult("godot-ast", StatusFail, "duplicate StandardMaterial3D emitted second definition $D1");
        if (!withBlobs.Contains("mesh:ArrayMesh{", StringComparison.Ordinal) ||
            withBlobs.Contains(" = ArrayMesh{", StringComparison.Ordinal))
            return new CheckResult("godot-ast", StatusFail, "single-use stripped ArrayMesh should be inlined on VisualA and not hoisted into [defs]");
        if (!withBlobs.Contains("<Vec3[3]>", StringComparison.Ordinal) ||
            !withBlobs.Contains("<Bytes:", StringComparison.Ordinal))
            return new CheckResult("godot-ast", StatusFail, "geometry blobs were not elided when StripGeometryBlobs=true");
        if (!keepBlobs.Contains("PackedVector3Array", StringComparison.Ordinal) ||
            !keepBlobs.Contains("PackedByteArray", StringComparison.Ordinal))
            return new CheckResult("godot-ast", StatusFail, "raw Packed*Array blobs were lost when StripGeometryBlobs=false");
        if (!withBlobs.Contains("surfaces:1", StringComparison.Ordinal) ||
            withBlobs.Contains("shadow_mesh:", StringComparison.Ordinal))
            return new CheckResult("godot-ast", StatusFail, "ArrayMesh shadow_mesh/_surfaces compaction failed");
        if (!withBlobs.Contains("text:\"BIO\\nHEART\"", StringComparison.Ordinal))
            return new CheckResult("godot-ast", StatusFail, "multiline quoted property was truncated");
        if (withBlobs.Contains("\"null\"", StringComparison.Ordinal))
            return new CheckResult("godot-ast", StatusFail, "instanced node rendered as \"null\"");
        if (!withBlobs.Contains("pos:[1,2,3]", StringComparison.Ordinal) ||
            !withBlobs.Contains("rot:[0,180,0]", StringComparison.Ordinal))
            return new CheckResult("godot-ast", StatusFail, "Transform3D failed to extract pos:[1,2,3] and rot:[0,180,0]");

        string[] lines = withBlobs.Split('\n');
        int impRootIdx = Array.FindIndex(lines, l => l.TrimStart().StartsWith("ImportedRoot", StringComparison.Ordinal));
        int impMeshIdx = Array.FindIndex(lines, l => l.TrimStart().StartsWith("ImplicitMesh", StringComparison.Ordinal));
        int impColIdx = Array.FindIndex(lines, l => l.TrimStart().StartsWith("ImplicitCol", StringComparison.Ordinal));
        if (impRootIdx < 0 || impMeshIdx <= impRootIdx || impColIdx <= impMeshIdx)
            return new CheckResult("godot-ast", StatusFail, "ImplicitCol was orphaned instead of staying nested inside ImportedRoot/ImplicitMesh");
        int indentRoot = lines[impRootIdx].Length - lines[impRootIdx].TrimStart().Length;
        int indentMesh = lines[impMeshIdx].Length - lines[impMeshIdx].TrimStart().Length;
        int indentCol = lines[impColIdx].Length - lines[impColIdx].TrimStart().Length;
        if (!(indentMesh > indentRoot && indentCol > indentMesh))
            return new CheckResult("godot-ast", StatusFail, "ImplicitMesh/ImplicitCol indentation hierarchy is incorrect");

        if (!withBlobs.Contains("bones/0/position:[0,1,0]", StringComparison.Ordinal) ||
            withBlobs.Contains("bones/0/enabled", StringComparison.Ordinal) ||
            withBlobs.Contains("bones/0/rotation", StringComparison.Ordinal) ||
            withBlobs.Contains("bones/0/scale", StringComparison.Ordinal))
            return new CheckResult("godot-ast", StatusFail, "Skeleton3D default bone properties were not elided properly when type is omitted");
        if (!withBlobs.Contains("Animation{name:\"attack\", len:0.6, tracks:2}", StringComparison.Ordinal) ||
            withBlobs.Contains("tracks/0/type", StringComparison.Ordinal))
            return new CheckResult("godot-ast", StatusFail, "Animation resource was not summarized properly");

        int groupIdx = withBlobs.IndexOf("@Group(2)", StringComparison.Ordinal);
        if (groupIdx < 0)
            return new CheckResult("godot-ast", StatusFail, "2-member subtree grouping @Group(2) was not emitted");
        string groupTail = withBlobs[groupIdx..];
        if (!groupTail.Contains("VatA @ pos:[10,0,0]", StringComparison.Ordinal) ||
            !groupTail.Contains("VatB @ pos:[14,0,0]", StringComparison.Ordinal))
            return new CheckResult("godot-ast", StatusFail, "@Group(2) omitted VatA or VatB names/positions");
        int childrenBlockCount = 0;
        int searchIdx = 0;
        while ((searchIdx = groupTail.IndexOf("children: [", searchIdx, StringComparison.Ordinal)) >= 0) {
            childrenBlockCount++;
            searchIdx += "children: [".Length;
        }
        if (childrenBlockCount != 2)
            return new CheckResult("godot-ast", StatusFail, $"expected 2 'children: [' blocks inside @Group(2) (group + Body), got {childrenBlockCount}");
        if (!lines.Any(l => l.Contains("StaticBody3D { CollisionShape3D { shape:", StringComparison.Ordinal)))
            return new CheckResult("godot-ast", StatusFail, "StaticBody3D { CollisionShape3D { shape: was not compacted onto a single line");

        return new CheckResult("godot-ast", StatusPass, "[ext], [defs] dedup, inline ArrayMesh, Skeleton3D override, implicit StaticBody3D, @Group(2) & hierarchy verified");
    }

    private static CheckResult CheckCommentAndWhitespaceSafety() {
        const string pySource =
            "\"\"\"Module docstring\n" +
            "line 2\"\"\"\n" +
            "def greet(name):\n" +
            "    \"\"\"Function docstring\"\"\"\n" +
            "    color = \"#FF00FF\" # inline comment\n" +
            "    s = \"\"\"kept\"\"\"\n" +
            "    if name:\n" +
            "        return color + s\n";
        var opts = CompressionOptions.DefaultMax with { StripComments = true };
        string pyOut = new FileContentProcessor(opts).ProcessContent(pySource, "app.py");
        if (pyOut.Contains("Module docstring", StringComparison.Ordinal) ||
            pyOut.Contains("Function docstring", StringComparison.Ordinal) ||
            pyOut.Contains("inline comment", StringComparison.Ordinal))
            return new CheckResult("code-compressors", StatusFail, "Python docstrings or comments were not stripped");
        if (!pyOut.Contains("color = \"#FF00FF\"", StringComparison.Ordinal) ||
            !pyOut.Contains("s = \"\"\"kept\"\"\"", StringComparison.Ordinal))
            return new CheckResult("code-compressors", StatusFail, "Python string literals (#FF00FF or s=\"\"\"kept\"\"\") were corrupted");
        if (!pyOut.Contains("\n color = \"#FF00FF\"", StringComparison.Ordinal) ||
            !pyOut.Contains("\n  return color + s", StringComparison.Ordinal))
            return new CheckResult("code-compressors", StatusFail, "Python 4-space indentation was not compacted to 1-space per level");

        const string pyMultilineSource =
            "sql = \"\"\"\n" +
            "    SELECT  a\n" +
            "\"\"\"\n" +
            "val = 1        # inline note\n";
        var wsOnlyOpts = CompressionOptions.DefaultMax with { StripComments = false, CompactWhitespace = true };
        string pyMultilineOut = new FileContentProcessor(wsOnlyOpts).ProcessContent(pyMultilineSource, "query.py");
        if (!pyMultilineOut.Contains("    SELECT  a", StringComparison.Ordinal))
            return new CheckResult("code-compressors", StatusFail, "Python multi-line triple-quoted string indentation/spacing was altered");
        if (!pyMultilineOut.Contains("val = 1 # inline note", StringComparison.Ordinal))
            return new CheckResult("code-compressors", StatusFail, "Python horizontal alignment whitespace before comment was not collapsed");

        const string shaderSource =
            "shader_type spatial;\n" +
            "#define FOO 1 // macro comment\n" +
            "/* block\n" +
            "   comment */\n" +
            "void fragment() {\n" +
            "    vec3 c = vec3(1.0); // strip me\n" +
            "    string url = \"https://example.com\";\n" +
            "}\n";
        string shaderOut = new FileContentProcessor(opts).ProcessContent(shaderSource, "fx.gdshader");
        if (!shaderOut.Contains("#define FOO 1", StringComparison.Ordinal) ||
            !shaderOut.Contains("\"https://example.com\"", StringComparison.Ordinal))
            return new CheckResult("code-compressors", StatusFail, "C-style preprocessor #define or URL string literal was corrupted");
        if (shaderOut.Contains("macro comment", StringComparison.Ordinal) ||
            shaderOut.Contains("strip me", StringComparison.Ordinal) ||
            shaderOut.Contains("block", StringComparison.Ordinal))
            return new CheckResult("code-compressors", StatusFail, "C-style // or /* */ comments were not stripped");

        return new CheckResult("code-compressors", StatusPass, "Python docstrings/triple-quotes/indents and C-style #define/URL safety verified");
    }

    private static CheckResult CheckJsonAndProjectCompaction() {
        string stringListItems = string.Join(",\n", Enumerable.Range(1, 20).Select(i => $"    \"item_{i:000}\""));
        string jsonInput =
            "{\n" +
            "  \"name\": \"TxtConverter\",\n" +
            "  \"version\": \"2.1.0\",\n" +
            "  \"tags\": [\n" +
            "    \"godot\",\n" +
            "    \"unity\",\n" +
            "    \"cli\"\n" +
            "  ],\n" +
            "  \"string_list\": [\n" +
            stringListItems + "\n" +
            "  ],\n" +
            "  \"nested\": {\n" +
            "    \"items\": [\n" +
            "      { \"id\": 1, \"enabled\": true },\n" +
            "      { \"id\": 2, \"enabled\": false }\n" +
            "    ],\n" +
            "    \"deep\": {\n" +
            "      \"a\": 10,\n" +
            "      \"b\": 20,\n" +
            "      \"c\": 30\n" +
            "    }\n" +
            "  }\n" +
            "}\n";
        string jsonOut = JsonCompressor.Compact(jsonInput);
        if (jsonOut.Length >= jsonInput.Length)
            return new CheckResult("json-godot-cfg", StatusFail, "JsonCompressor did not shrink JSON input");
        if (jsonOut.Split('\n').Length >= 24)
            return new CheckResult("json-godot-cfg", StatusFail, $"JsonCompressor did not pack primitive string_list rows (lines={jsonOut.Split('\n').Length})");

        try {
            using var parsed = JsonDocument.Parse(jsonOut);
            if (parsed.RootElement.GetProperty("name").GetString() != "TxtConverter" ||
                parsed.RootElement.GetProperty("nested").GetProperty("deep").GetProperty("c").GetInt32() != 30)
                return new CheckResult("json-godot-cfg", StatusFail, "JsonCompressor altered parsed JSON values");
            JsonElement stringListProp = parsed.RootElement.GetProperty("string_list");
            if (stringListProp.GetArrayLength() != 20)
                return new CheckResult("json-godot-cfg", StatusFail, $"expected 20 items in string_list, got {stringListProp.GetArrayLength()}");
            int idx = 1;
            foreach (JsonElement item in stringListProp.EnumerateArray()) {
                if (item.GetString() != $"item_{idx:000}")
                    return new CheckResult("json-godot-cfg", StatusFail, $"string_list item mismatch at index {idx}");
                idx++;
            }
        }
        catch (Exception ex) {
            return new CheckResult("json-godot-cfg", StatusFail, "JsonCompressor produced invalid JSON: " + ex.Message);
        }

        const string projectGodotInput =
            "; Engine config\n" +
            "config_version=5\n\n" +
            "[input]\n\n" +
            "move_forward={\n" +
            "\"deadzone\": 0.2,\n" +
            "\"events\": [Object(InputEventKey,\"resource_local_to_scene\":false,\"physical_keycode\":87,\"keycode\":0,\"ctrl_pressed\":false)]\n" +
            "}\n" +
            "restart={\n" +
            "\"deadzone\":0.2,\n" +
            "\"events\":[Object(InputEventKey,\"physical_keycode\":4194336)]\n" +
            "}\n";
        string godotCfgOut = GodotProjectCompressor.Compact(projectGodotInput, compactWhitespace: true, stripComments: true);
        if (!godotCfgOut.Contains("Key(87/W)", StringComparison.Ordinal))
            return new CheckResult("json-godot-cfg", StatusFail, "GodotProjectCompressor did not compact InputEventKey to Key(87/W)");
        if (!godotCfgOut.Contains("Key(F5)", StringComparison.Ordinal))
            return new CheckResult("json-godot-cfg", StatusFail, "GodotProjectCompressor did not compact InputEventKey 4194336 to Key(F5)");
        if (!godotCfgOut.Contains("{deadzone:0.2, events:[Key(87/W)]}", StringComparison.Ordinal))
            return new CheckResult("json-godot-cfg", StatusFail, $"unexpected [input] layout: {godotCfgOut}");
        if (godotCfgOut.Contains("Engine config", StringComparison.Ordinal))
            return new CheckResult("json-godot-cfg", StatusFail, "GodotProjectCompressor did not strip ; comment when stripComments=true");

        return new CheckResult("json-godot-cfg", StatusPass, $"JSON {jsonInput.Length}B -> {jsonOut.Length}B lossless, project.godot Key(87/W) & Key(F5)");
    }

    private static CheckResult CheckGlobs() {
        var cases = new (string Pattern, string Path, bool Expected)[] {
            ("*.gd", "scripts/player.gd", true),
            ("*.gd", "scenes/main.tscn", false),
            ("scripts/**", "scripts/enemy.gd", true),
            ("scripts/**", "vendor/lib.gd", false),
            ("**/*.tscn", "scenes/main.tscn", true),
            ("vendor/", "vendor/ThirdParty.cs", true),
            ("*.gd", "README.md", false)
        };
        var wrong = cases
            .Where(c => GlobMatcher.IsMatch(c.Path, c.Pattern) != c.Expected)
            .Select(c => c.Pattern + " vs " + c.Path)
            .ToList();
        return wrong.Count == 0
            ? new CheckResult("glob-matching", StatusPass, $"{cases.Length} patterns verified")
            : new CheckResult("glob-matching", StatusFail, "mismatch: " + string.Join("; ", wrong));
    }

    private static CheckResult CheckExclusions() {
        string merged = ProjectResolver.MergeExclusions(
            "preset_file.cs,vendor/",
            new[] { "src/old_api/", "vendor/" },
            "global_stub.cs");
        var values = merged.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(v => v.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        string[] expected = { "preset_file.cs", "vendor/", "src/old_api/", "global_stub.cs" };
        var missing = expected.Where(e => !values.Contains(e)).ToList();
        if (missing.Count > 0)
            return new CheckResult("exclusions", StatusFail, "missing: " + string.Join(", ", missing));
        if (values.Count != expected.Length)
            return new CheckResult("exclusions", StatusFail, $"unexpected duplicate entries ({merged})");
        return new CheckResult("exclusions", StatusPass, "preset + --exclude + global rules merged");
    }

    private static CheckResult CheckPresetsShow(CliContext ctx) {
        var command = new PresetsCommand();
        ParsedArgs args = CommandLineParser.Parse(
            new[] { "show", "__self_test_missing_preset__" },
            command.BuildOptionSet());
        bool previousQuiet = ctx.Log.Quiet;
        ctx.Log.Quiet = true;
        try {
            command.ExecuteAsync(args, ctx).GetAwaiter().GetResult();
            return new CheckResult("presets-show", StatusFail, "unknown preset was accepted");
        }
        catch (CliException ex) when (ex.ExitCode == ExitCodes.NotFound) {
            return new CheckResult("presets-show", StatusPass, "unknown preset returns exit code 4");
        }
        catch (Exception ex) {
            return new CheckResult("presets-show", StatusFail, ex.Message);
        }
        finally {
            ctx.Log.Quiet = previousQuiet;
        }
    }

    private static CheckResult CheckUpdateOptions() {
        var command = new UpdateCommand();
        ParsedArgs args = CommandLineParser.Parse(new[] { "check", "--open" }, command.BuildOptionSet());
        if (args.Flag("open") != true)
            return new CheckResult("update-options", StatusFail, "--open was not parsed");
        return new CheckResult("update-options", StatusPass, "update check --open is accepted");
    }

    private static CheckResult CheckNoAiFeature() {
        if (CliLauncher.Commands.Any(c => c.Name.Equals("ai", StringComparison.OrdinalIgnoreCase)))
            return new CheckResult("no-ai-feature", StatusFail, "'ai' command is still registered");

        var convertOptions = new ConvertCommand().BuildOptionSet();
        string[] removedConvertFlags = { "ai-task", "ai-model", "ai-budget", "ai-system-prompt", "debug" };
        foreach (string name in removedConvertFlags) {
            if (convertOptions.TryGet(name, out _))
                return new CheckResult("no-ai-feature", StatusFail, $"convert command still declares --{name}");
        }
        string[][] rejectedConvertArgs = {
            new[] { "--ai-task", "test" },
            new[] { "--ai-model", "m" },
            new[] { "--ai-budget", "100" },
            new[] { "--ai-system-prompt", "p.txt" },
            new[] { "--debug" }
        };
        foreach (string[] argv in rejectedConvertArgs) {
            try {
                CommandLineParser.Parse(argv, convertOptions);
                return new CheckResult("no-ai-feature", StatusFail, $"convert accepted removed option '{string.Join(' ', argv)}'");
            }
            catch (CliException ex) when (ex.ExitCode == ExitCodes.UsageError) { }
        }

        var scanOptions = new ScanCommand().BuildOptionSet();
        string[] removedScanFlags = { "ai-task", "ai-model", "ai-budget", "ai-system-prompt" };
        foreach (string name in removedScanFlags) {
            if (scanOptions.TryGet(name, out _))
                return new CheckResult("no-ai-feature", StatusFail, $"scan command still declares --{name}");
        }
        try {
            CommandLineParser.Parse(new[] { "--ai-task", "test" }, scanOptions);
            return new CheckResult("no-ai-feature", StatusFail, "scan accepted removed option '--ai-task test'");
        }
        catch (CliException ex) when (ex.ExitCode == ExitCodes.UsageError) { }

        var configCommand = new ConfigCommand();
        var configOptions = configCommand.BuildOptionSet();
        var quietCtx = new CliContext { Log = new ConsoleLog { Quiet = true } };
        try {
            ParsedArgs resetArgs = CommandLineParser.Parse(new[] { "reset", "ai.system-prompt" }, configOptions);
            configCommand.ExecuteAsync(resetArgs, quietCtx).GetAwaiter().GetResult();
            return new CheckResult("no-ai-feature", StatusFail, "'config reset ai.system-prompt' was accepted");
        }
        catch (CliException ex) when (ex.ExitCode == ExitCodes.UsageError) { }

        string[] removedConfigKeys = { "ai.enabled", "nvidia.model", "custom.endpoint" };
        foreach (string key in removedConfigKeys) {
            try {
                ParsedArgs getArgs = CommandLineParser.Parse(new[] { "get", key }, configOptions);
                configCommand.ExecuteAsync(getArgs, quietCtx).GetAwaiter().GetResult();
                return new CheckResult("no-ai-feature", StatusFail, $"'config get {key}' was accepted");
            }
            catch (CliException ex) when (ex.ExitCode == ExitCodes.NotFound) { }
        }

        return new CheckResult("no-ai-feature", StatusPass, "ai command, flags, config keys and reset rejected");
    }

    private static CheckResult CheckLegacySettings() {
        if (typeof(AppSettings).GetProperty("Compression") != null)
            return new CheckResult("legacy-settings", StatusFail, "removed property 'Compression' still exists on AppSettings");
        _ = typeof(CompressionOptions);

        const string legacyDisabledJson = "{\"Compression\": 0}";
        AppSettings disabledLoaded = PreferenceManager.DeserializeSettings(legacyDisabledJson);
        if (disabledLoaded.CompressionEnabled)
            return new CheckResult("legacy-settings", StatusFail, "legacy 'Compression: 0' did not migrate to CompressionEnabled=false");

        const string legacyJson =
            "{\"Language\":\"ru\",\"LastPreset\":\"Godot Engine\",\"Compression\":2," +
            "\"AiEnabled\":true,\"AiProvider\":\"GoogleGemini\",\"AiApiKey\":\"c2VjcmV0\"," +
            "\"NvidiaApiKey\":\"bmlt\",\"CustomOpenAiEndpoint\":\"http://localhost:11434/v1\"}";
        AppSettings loaded = PreferenceManager.DeserializeSettings(legacyJson);
        if (loaded.Language != "ru" || loaded.LastPreset != "Godot Engine")
            return new CheckResult("legacy-settings", StatusFail, "retained settings properties did not deserialize accurately");
        if (!loaded.CompressionEnabled || !loaded.CompactWhitespace || !loaded.OptimizeEngineScenes ||
            !loaded.StripGeometryBlobs || !loaded.CompactJson || loaded.StripComments)
            return new CheckResult("legacy-settings", StatusFail, "legacy 'Compression: 2' did not migrate to expected CompressionOptions defaults");

        string[] removedProps = {
            "Compression", "AiEnabled", "AiProvider", "AiApiKey", "AiModel", "AiSystemPrompt",
            "NvidiaApiKey", "CustomOpenAiEndpoint"
        };
        var present = removedProps.Where(p => typeof(AppSettings).GetProperty(p) != null).ToList();
        if (present.Count > 0)
            return new CheckResult("legacy-settings", StatusFail, "removed properties still exist on AppSettings: " + string.Join(", ", present));

        return new CheckResult("legacy-settings", StatusPass, "legacy settings.json migration & AI cleanup verified");
    }

    private static CheckResult CheckRemovedCompressionOption(string root, CliContext ctx) {
        var convertCmd = new ConvertCommand();
        var convertOptions = convertCmd.BuildOptionSet();
        if (convertOptions.TryGet("compression", out _))
            return new CheckResult("no-compression-enum", StatusFail, "convert command still declares --compression");

        string[][] rejectedParseArgs = {
            new[] { "--compression", "maximum" },
            new[] { "--compression", "none" },
            new[] { "-c=maximum" }
        };
        foreach (string[] argv in rejectedParseArgs) {
            try {
                CommandLineParser.Parse(argv, convertOptions);
                return new CheckResult("no-compression-enum", StatusFail, $"convert accepted removed option '{string.Join(' ', argv)}'");
            }
            catch (CliException ex) when (ex.ExitCode == ExitCodes.UsageError) { }
        }

        var quietCtx = new CliContext { Log = new ConsoleLog { Quiet = true } };
        foreach (string[] argv in new[] { new[] { root, "-c", "maximum" }, new[] { "-c", "maximum" } }) {
            try {
                ParsedArgs parsed = CommandLineParser.Parse(argv, convertOptions);
                convertCmd.ExecuteAsync(parsed, quietCtx).GetAwaiter().GetResult();
                return new CheckResult("no-compression-enum", StatusFail, $"convert accepted '{string.Join(' ', argv)}'");
            }
            catch (CliException ex) when (ex.ExitCode == ExitCodes.UsageError) { }
        }

        var configCmd = new ConfigCommand();
        var configOptions = configCmd.BuildOptionSet();
        try {
            ParsedArgs parsed = CommandLineParser.Parse(new[] { "get", "compression" }, configOptions);
            configCmd.ExecuteAsync(parsed, quietCtx).GetAwaiter().GetResult();
            return new CheckResult("no-compression-enum", StatusFail, "'config get compression' was accepted");
        }
        catch (CliException ex) when (ex.ExitCode == ExitCodes.NotFound) { }

        return new CheckResult("no-compression-enum", StatusPass, "removed --compression and 'config compression' rejected");
    }

    private static ResolvedProject ResolveFixture(string root, CliContext ctx) {
        var args = new ParsedArgs();
        args.Positional.Add(root);
        args.AddValue("preset", "Godot Engine");
        args.AddValue("exclude", "vendor/");
        bool previousQuiet = ctx.Log.Quiet;
        ctx.Log.Quiet = true;
        try {
            return ProjectResolver.ResolveAsync(args, ctx).GetAwaiter().GetResult();
        }
        finally {
            ctx.Log.Quiet = previousQuiet;
        }
    }

    private static ConversionResult RunConversion(ResolvedProject project, CliContext ctx, CompressionOptions compression) {
        var orchestrator = new ConversionOrchestrator(
            project.RootPath,
            project.FoundFiles,
            project.SelectedForMerge,
            project.IgnoredFolders,
            genStructure: true,
            compactMode: true,
            compression,
            genMerged: true);

        bool previousQuiet = ctx.Log.Quiet;
        ctx.Log.Quiet = true;
        ConversionSummary summary;
        try {
            summary = orchestrator.RunAsync(new Progress<double>(), new Progress<string>()).GetAwaiter().GetResult();
        }
        finally {
            ctx.Log.Quiet = previousQuiet;
        }

        string outputDir = Path.Combine(project.RootPath, ProjectConstants.OutputDirName);
        string projectName = Path.GetFileName(project.RootPath);
        return new ConversionResult(
            outputDir,
            Path.Combine(outputDir, "_" + projectName + ProjectConstants.MergedFileSuffix),
            project,
            summary);
    }

    private static CheckResult CheckCompressionSelection(ResolvedProject project, CliContext ctx) {
        var disabled = RunConversion(project, ctx, CompressionOptions.Disabled);
        long disabledSize = new FileInfo(disabled.MergedFile).Length;
        string disabledContent = File.ReadAllText(disabled.MergedFile);

        var max = RunConversion(project, ctx, CompressionOptions.DefaultMax);
        long maxSize = new FileInfo(max.MergedFile).Length;
        string maxContent = File.ReadAllText(max.MergedFile);

        string verboseHeader = string.Format(
            LanguageManager.Instance.GetString("report_merged_header"),
            Path.GetFileName(project.RootPath));
        if (!disabledContent.Contains(verboseHeader, StringComparison.Ordinal))
            return new CheckResult("compression-mode", StatusFail, "disabled compression did not produce the verbose report format");
        if (!maxContent.Contains("# Project:", StringComparison.Ordinal))
            return new CheckResult("compression-mode", StatusFail, "enabled compression did not produce the compact report format");
        if (!maxContent.Contains("@Group(3)", StringComparison.Ordinal))
            return new CheckResult("compression-mode", StatusFail, "enabled compression did not apply the Godot scene optimizer");
        if (disabledContent.Contains("@Group(3)", StringComparison.Ordinal))
            return new CheckResult("compression-mode", StatusFail, "disabled compression unexpectedly compacted the scene");
        if (maxSize >= disabledSize)
            return new CheckResult("compression-mode", StatusFail, $"compressed ({maxSize} B) is not smaller than disabled ({disabledSize} B)");

        return new CheckResult("compression-mode", StatusPass,
            $"disabled {disabledSize / 1024} KB vs compressed {maxSize / 1024} KB (Godot AST optimizer applied)");
    }

    private static CheckResult CheckMerged(ConversionResult conversion) {
        if (!File.Exists(conversion.MergedFile))
            return new CheckResult("convert-merged", StatusFail, "merged file was not created");
        string content = File.ReadAllText(conversion.MergedFile);
        string structureHeader = LanguageManager.Instance.GetString("report_structure_header");
        string stubLabel = LanguageManager.Instance.GetString("report_stub_label");
        if (!content.Contains(structureHeader))
            return new CheckResult("convert-merged", StatusFail, "structure map is missing from the merged file");
        if (!content.Contains("SELF_TEST_MARKER"))
            return new CheckResult("convert-merged", StatusFail, "file contents are missing from the merged file");
        if (content.Contains("ThirdParty.cs", StringComparison.Ordinal))
            return new CheckResult("convert-merged", StatusFail, "extension filter leaked vendor/ThirdParty.cs into the report");
        if (!content.Contains("vendor_lib.gd", StringComparison.Ordinal))
            return new CheckResult("convert-merged", StatusFail, "excluded file is not listed at all");
        string omitted = LanguageManager.Instance.GetString("report_omitted");
        if (!content.Contains(omitted, StringComparison.Ordinal))
            return new CheckResult("convert-merged", StatusFail, "excluded file is not written as a stub");
        if (stubLabel.Length > 0 && !content.Contains("[E]"))
            return new CheckResult("convert-merged", StatusFail, "structure map does not mark excluded files with [E]");
        int perFile = Directory.GetFiles(conversion.OutputDir, "*.txt").Length;
        if (perFile < conversion.Project.FoundFiles.Count)
            return new CheckResult("convert-merged", StatusFail, $"only {perFile} per-file outputs were written");
        return new CheckResult("convert-merged", StatusPass,
            $"{Path.GetFileName(conversion.MergedFile)} ({new FileInfo(conversion.MergedFile).Length} B) + {perFile} txt files");
    }

    private static CheckResult CheckTextOnlyOutput(ConversionResult conversion) {
        string[] pdfFiles = Directory.GetFiles(conversion.OutputDir, "*.pdf", SearchOption.AllDirectories);
        if (pdfFiles.Length > 0)
            return new CheckResult("text-only-output", StatusFail, "unexpected PDF generated: " + Path.GetFileName(pdfFiles[0]));

        var optionSet = new ConvertCommand().BuildOptionSet();
        if (optionSet.TryGet("pdf", out _) || optionSet.TryGet("pdf-mode", out _))
            return new CheckResult("text-only-output", StatusFail, "convert command still declares --pdf or --pdf-mode");

        string[][] rejectedOptions = {
            new[] { "--pdf" },
            new[] { "--no-pdf" },
            new[] { "--pdf-mode", "standard" }
        };
        foreach (string[] argv in rejectedOptions) {
            try {
                CommandLineParser.Parse(argv, optionSet);
                return new CheckResult("text-only-output", StatusFail, $"removed option '{string.Join(' ', argv)}' was accepted");
            }
            catch (CliException ex) when (ex.ExitCode == ExitCodes.UsageError) { }
            catch (Exception ex) {
                return new CheckResult("text-only-output", StatusFail, $"unexpected error for '{string.Join(' ', argv)}': {ex.Message}");
            }
        }

        return new CheckResult("text-only-output", StatusPass, "no PDF output created and --pdf/--pdf-mode options rejected");
    }

    private static CheckResult CheckMergedTokenCount(ResolvedProject project, CliContext ctx) {
        ConversionResult conversion = RunConversion(project, ctx, CompressionOptions.DefaultMax);
        ConversionSummary summary = conversion.Summary;
        if (!File.Exists(conversion.MergedFile))
            return new CheckResult("token-merged-report", StatusFail, "merged file was not created");

        string mergedText = File.ReadAllText(conversion.MergedFile);
        if (!summary.MergedReportTokens.HasValue)
            return new CheckResult("token-merged-report", StatusFail, "MergedReportTokens was null");

        long actualMergedTokens = TokenCounter.CountTokens(mergedText);
        if (summary.MergedReportTokens.Value != actualMergedTokens)
            return new CheckResult("token-merged-report", StatusFail,
                $"MergedReportTokens={summary.MergedReportTokens.Value} did not match actual CountTokens={actualMergedTokens}");

        string head = mergedText.Length > 500 ? mergedText[..500] : mergedText;
        if (head.Contains("tokens", StringComparison.OrdinalIgnoreCase))
            return new CheckResult("token-merged-report", StatusFail, "merged report header unexpectedly contains token count text");

        if (summary.SelectedProcessedTokens >= summary.SelectedRawTokens)
            return new CheckResult("token-merged-report", StatusFail,
                $"SelectedProcessedTokens ({summary.SelectedProcessedTokens}) was not smaller than SelectedRawTokens ({summary.SelectedRawTokens})");

        if (summary.TopLargestFiles.Count is <= 0 or > 5)
            return new CheckResult("token-merged-report", StatusFail, $"unexpected TopLargestFiles count: {summary.TopLargestFiles.Count}");

        return new CheckResult("token-merged-report", StatusPass,
            $"merged={summary.MergedReportTokens.Value} tokens, selected={summary.SelectedProcessedTokens}/{summary.SelectedRawTokens}, top={summary.TopLargestFiles.Count}");
    }

    private static CheckResult CheckCliTokensJson(string root) {
        TextWriter originalOut = Console.Out;
        string scanJsonText;
        string dryConvertJsonText;
        var jsonCtx = new CliContext {
            Log = new ConsoleLog { JsonMode = true, Quiet = true },
            Json = true,
            Quiet = true
        };
        try {
            using (var sw = new StringWriter()) {
                Console.SetOut(sw);
                var scanCmd = new ScanCommand();
                ParsedArgs scanArgs = CommandLineParser.Parse(new[] { root, "--json" }, scanCmd.BuildOptionSet());
                int scanCode = scanCmd.ExecuteAsync(scanArgs, jsonCtx).GetAwaiter().GetResult();
                if (scanCode != ExitCodes.Success)
                    return new CheckResult("cli-tokens-json", StatusFail, $"scan --json returned exit code {scanCode}");
                scanJsonText = sw.ToString();
            }

            using (var sw = new StringWriter()) {
                Console.SetOut(sw);
                var convertCmd = new ConvertCommand();
                ParsedArgs convertArgs = CommandLineParser.Parse(new[] { root, "--dry-run", "--json" }, convertCmd.BuildOptionSet());
                int convertCode = convertCmd.ExecuteAsync(convertArgs, jsonCtx).GetAwaiter().GetResult();
                if (convertCode != ExitCodes.Success)
                    return new CheckResult("cli-tokens-json", StatusFail, $"convert --dry-run --json returned exit code {convertCode}");
                dryConvertJsonText = sw.ToString();
            }
        }
        finally {
            Console.SetOut(originalOut);
        }

        try {
            using var scanDoc = JsonDocument.Parse(scanJsonText);
            JsonElement sRoot = scanDoc.RootElement;
            if (!sRoot.TryGetProperty("filesFound", out JsonElement filesFoundEl) || filesFoundEl.ValueKind != JsonValueKind.Number ||
                !sRoot.TryGetProperty("filesMerged", out JsonElement filesMergedEl) || filesMergedEl.ValueKind != JsonValueKind.Number ||
                !sRoot.TryGetProperty("files", out JsonElement filesEl) || filesEl.ValueKind != JsonValueKind.Array ||
                filesEl.GetArrayLength() == 0 || filesEl.EnumerateArray().Any(e => e.ValueKind != JsonValueKind.String)) {
                return new CheckResult("cli-tokens-json", StatusFail, "scan JSON broke existing filesFound/filesMerged/files schema");
            }
            if (!sRoot.TryGetProperty("tokensSelected", out JsonElement sTokSel) || sTokSel.ValueKind != JsonValueKind.Number || sTokSel.GetInt64() <= 0 ||
                !sRoot.TryGetProperty("tokensTotal", out JsonElement sTokTot) || sTokTot.ValueKind != JsonValueKind.Number || sTokTot.GetInt64() < sTokSel.GetInt64() ||
                !sRoot.TryGetProperty("tokensByExtension", out JsonElement sByExt) || sByExt.ValueKind != JsonValueKind.Object ||
                !sRoot.TryGetProperty("largestFiles", out JsonElement sLargest) || sLargest.ValueKind != JsonValueKind.Array ||
                sLargest.GetArrayLength() == 0 || sLargest.GetArrayLength() > 5) {
                return new CheckResult("cli-tokens-json", StatusFail, "scan JSON missing or invalid additive token fields");
            }

            using var convertDoc = JsonDocument.Parse(dryConvertJsonText);
            JsonElement cRoot = convertDoc.RootElement;
            if (!cRoot.TryGetProperty("tokensSelected", out JsonElement cTokSel) || cTokSel.ValueKind != JsonValueKind.Number || cTokSel.GetInt64() <= 0 ||
                !cRoot.TryGetProperty("tokensTotalRaw", out JsonElement cTokRaw) || cTokRaw.ValueKind != JsonValueKind.Number || cTokRaw.GetInt64() < cTokSel.GetInt64() ||
                !cRoot.TryGetProperty("largestFiles", out JsonElement cLargest) || cLargest.ValueKind != JsonValueKind.Array ||
                cLargest.GetArrayLength() == 0 || cLargest.GetArrayLength() > 5) {
                return new CheckResult("cli-tokens-json", StatusFail, "convert --dry-run JSON missing or invalid additive token fields");
            }

            return new CheckResult("cli-tokens-json", StatusPass,
                $"scan(tokensSelected={sTokSel.GetInt64()}, largest={sLargest.GetArrayLength()}) & convert --dry-run JSON verified");
        }
        catch (Exception ex) {
            return new CheckResult("cli-tokens-json", StatusFail, "failed to parse CLI JSON output: " + ex.Message);
        }
    }

    private static CheckResult CheckReportOverheadEstimator(ResolvedProject project, CliContext ctx) {
        ProjectTokenAnalysisResult analysis = ProjectTokenAnalyzer
            .AnalyzeAsync(project.FoundFiles, CompressionOptions.DefaultMax, tokenizerProfile: TokenizerProfile.OpenAiO200k)
            .GetAwaiter().GetResult();

        ReportOverheadPlan plan = ReportTokenEstimator.BuildPlan(
            project.RootPath,
            project.FoundFiles,
            project.SelectedForMerge,
            project.IgnoredFolders,
            CompressionOptions.DefaultMax,
            generateStructure: true,
            compactMode: true,
            generateMerged: true,
            TokenizerProfile.OpenAiO200k);

        ConversionResult conversion = RunConversion(project, ctx, CompressionOptions.DefaultMax);
        if (!conversion.Summary.MergedReportTokens.HasValue)
            return new CheckResult("token-report-overhead", StatusFail, "MergedReportTokens was null");

        long est = plan.EstimateMergedTokens(project.SelectedForMerge, analysis);
        long actual = conversion.Summary.MergedReportTokens.Value;
        double tolerance = Math.Max(20.0, actual * 0.02);
        if (Math.Abs(est - actual) > tolerance)
            return new CheckResult("token-report-overhead", StatusFail,
                $"estimated merged tokens ({est}) deviated from actual ({actual}) by more than {tolerance:0.0}");

        long zeroSelectedEst = plan.EstimateMergedTokens(0, 0);
        if (zeroSelectedEst <= 0)
            return new CheckResult("token-report-overhead", StatusFail, $"expected EstimateMergedTokens(0, 0) > 0, got {zeroSelectedEst}");

        ReportOverheadPlan noMergedPlan = ReportTokenEstimator.BuildPlan(
            project.RootPath,
            project.FoundFiles,
            project.SelectedForMerge,
            project.IgnoredFolders,
            CompressionOptions.DefaultMax,
            generateStructure: true,
            compactMode: true,
            generateMerged: false,
            TokenizerProfile.OpenAiO200k);
        long noMergedOverhead = noMergedPlan.CalculateFramingOverhead(project.SelectedForMerge.Count);
        if (noMergedOverhead != 0)
            return new CheckResult("token-report-overhead", StatusFail,
                $"expected CalculateFramingOverhead == 0 when generateMerged=false, got {noMergedOverhead}");

        return new CheckResult("token-report-overhead", StatusPass,
            $"est={est}, actual={actual}, zeroSelected={zeroSelectedEst}");
    }

    private static CheckResult CheckTokenizerSettingsAndCli(string root) {
        AppSettings geminiLoaded = PreferenceManager.DeserializeSettings("{\"TokenizerProfile\":\"GoogleGemini\"}");
        if (geminiLoaded.TokenizerProfile != TokenizerProfile.GoogleGemini)
            return new CheckResult("tokenizer-profiles", StatusFail,
                $"expected GoogleGemini from settings JSON, got {geminiLoaded.TokenizerProfile}");

        AppSettings defaultLoaded = PreferenceManager.DeserializeSettings("{}");
        if (defaultLoaded.TokenizerProfile != TokenizerProfile.OpenAiO200k)
            return new CheckResult("tokenizer-profiles", StatusFail,
                $"expected default OpenAiO200k from empty settings JSON, got {defaultLoaded.TokenizerProfile}");

        var scanCmd = new ScanCommand();
        var jsonCtx = new CliContext {
            Log = new ConsoleLog { JsonMode = true, Quiet = true },
            Json = true,
            Quiet = true
        };

        TextWriter originalOut = Console.Out;
        string geminiJsonText;
        try {
            using var sw = new StringWriter();
            Console.SetOut(sw);
            ParsedArgs geminiArgs = CommandLineParser.Parse(new[] { root, "--tokenizer", "gemini", "--json" }, scanCmd.BuildOptionSet());
            int code = scanCmd.ExecuteAsync(geminiArgs, jsonCtx).GetAwaiter().GetResult();
            if (code != ExitCodes.Success)
                return new CheckResult("tokenizer-profiles", StatusFail, $"scan --tokenizer gemini --json returned exit code {code}");
            geminiJsonText = sw.ToString();
        }
        finally {
            Console.SetOut(originalOut);
        }

        using (var doc = JsonDocument.Parse(geminiJsonText)) {
            JsonElement rootEl = doc.RootElement;
            if (!rootEl.TryGetProperty("tokenizer", out JsonElement tokEl) || tokEl.GetString() != "gemini")
                return new CheckResult("tokenizer-profiles", StatusFail, "scan --tokenizer gemini JSON did not emit \"tokenizer\": \"gemini\"");
            if (!rootEl.TryGetProperty("tokensSelected", out JsonElement selEl) || selEl.ValueKind != JsonValueKind.Number)
                return new CheckResult("tokenizer-profiles", StatusFail, "scan JSON missing tokensSelected");
            if (!rootEl.TryGetProperty("tokensEstimatedReport", out JsonElement estEl) ||
                estEl.ValueKind != JsonValueKind.Number ||
                estEl.GetInt64() < selEl.GetInt64())
                return new CheckResult("tokenizer-profiles", StatusFail, "scan JSON tokensEstimatedReport missing or < tokensSelected");
            if (!rootEl.TryGetProperty("tokensReportOverhead", out JsonElement ovEl) ||
                ovEl.ValueKind != JsonValueKind.Number ||
                ovEl.GetInt64() < 0)
                return new CheckResult("tokenizer-profiles", StatusFail, "scan JSON tokensReportOverhead missing or < 0");
        }

        try {
            ParsedArgs invalidArgs = CommandLineParser.Parse(new[] { root, "--tokenizer", "invalid" }, scanCmd.BuildOptionSet());
            scanCmd.ExecuteAsync(invalidArgs, new CliContext { Log = new ConsoleLog { Quiet = true }, Quiet = true }).GetAwaiter().GetResult();
            return new CheckResult("tokenizer-profiles", StatusFail, "scan accepted invalid '--tokenizer invalid'");
        }
        catch (CliException ex) when (ex.ExitCode == ExitCodes.UsageError) { }

        return new CheckResult("tokenizer-profiles", StatusPass, "settings deserialization + --tokenizer gemini/invalid verified");
    }

    private static async Task<CheckResult> CheckOnlineAsync(CliContext ctx) {
        try {
            UpdateCheckResult result = await UpdateCheckerService.Instance.CheckForUpdatesDetailedAsync();
            if (!result.Success)
                return new CheckResult("update-check", StatusFail, result.ErrorMessage);
            string latest = result.Release?.TagName ?? ProjectConstants.CurrentVersion;
            return new CheckResult("update-check", StatusPass, $"current {ProjectConstants.CurrentVersion}, latest {latest}");
        }
        catch (Exception ex) {
            return new CheckResult("update-check", StatusFail, ex.Message);
        }
    }

    // ---------------------------------------------------------------- fixture
    private sealed record ConversionResult(
        string OutputDir,
        string MergedFile,
        ResolvedProject Project,
        ConversionSummary Summary);

    private static void CreateFixture(string root) {
        Directory.CreateDirectory(Path.Combine(root, "scripts"));
        Directory.CreateDirectory(Path.Combine(root, "scenes"));
        Directory.CreateDirectory(Path.Combine(root, "vendor"));
        Directory.CreateDirectory(Path.Combine(root, ".godot", "cache"));

        File.WriteAllText(Path.Combine(root, "project.godot"),
            "; Engine configuration file.\nconfig_version=5\n\n[application]\nconfig/name=\"Self Test\"\n");
        File.WriteAllText(Path.Combine(root, "scripts", "player.gd"),
            "extends CharacterBody2D\n\n# SELF_TEST_COMMENT: this comment stays unless --strip-comments is set\nconst SPEED = 300.0 # SELF_TEST_MARKER\n\n\n\nfunc _physics_process(delta: float) -> void:\n\tvelocity = SPEED\n");
        File.WriteAllText(Path.Combine(root, "scripts", "enemy.gd"),
            "extends Node2D\n\n@export var health: int = 10\n");
        File.WriteAllText(Path.Combine(root, "scenes", "main.tscn"),
            "[gd_scene load_steps=2 format=3]\n\n[node name=\"Main\" type=\"Node2D\"]\n");
        File.WriteAllText(Path.Combine(root, "README.md"), "# Self test fixture\n");
        File.WriteAllText(Path.Combine(root, "scripts", "sample.gd"),
            "# SELF_TEST_COMMENT\nvar a = 1\n\n\n\nvar b = 2\n");
        File.WriteAllText(Path.Combine(root, "scenes", "repeated.tscn"),
            "[gd_scene format=3]\n\n" +
            "[node name=\"Tile1\" type=\"Sprite2D\"]\nposition = Vector2(0, 0)\n\n" +
            "[node name=\"Tile2\" type=\"Sprite2D\"]\nposition = Vector2(16, 0)\n\n" +
            "[node name=\"Tile3\" type=\"Sprite2D\"]\nposition = Vector2(32, 0)\n");
        File.WriteAllText(Path.Combine(root, "vendor", "vendor_lib.gd"), "var vendor = true\n");
        File.WriteAllText(Path.Combine(root, "vendor", "ThirdParty.cs"), "// vendor code\npublic class ThirdParty {}\n");
        File.WriteAllText(Path.Combine(root, ".godot", "cache", "ignored.gd"), "var ignored = true\n");
    }

    private static void TryDeleteDirectory(string path) {
        try {
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }
        catch { }
    }

    private static List<string> SplitPresetList(string? csv) =>
        string.IsNullOrWhiteSpace(csv)
            ? new List<string>()
            : csv.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).Where(p => p.Length > 0).ToList();

    // ---------------------------------------------------------------- output
    private void PrintResults(List<CheckResult> results, CliContext ctx) {
        int passed = results.Count(r => r.Status == StatusPass);
        int failed = results.Count(r => r.Status == StatusFail);
        int skipped = results.Count(r => r.Status == StatusSkip);

        if (ctx.Json) {
            ctx.Log.EmitJson(new Dictionary<string, object?> {
                { "ok", failed == 0 },
                { "command", "test" },
                { "version", ProjectConstants.CurrentVersion },
                { "passed", passed },
                { "failed", failed },
                { "skipped", skipped },
                { "checks", results.Select(r => (object)new Dictionary<string, object?> {
                    { "name", r.Name }, { "status", r.Status }, { "detail", r.Detail }
                }).ToList() }
            });
            return;
        }

        int width = results.Count == 0 ? 8 : results.Max(r => r.Name.Length);
        foreach (CheckResult result in results) {
            string tag = "[" + result.Status + "]";
            if (result.Status == StatusPass) ctx.Log.Success($"  {tag,-6} {result.Name.PadRight(width)}  {result.Detail}");
            else if (result.Status == StatusSkip) ctx.Log.Detail($"  {tag,-6} {result.Name.PadRight(width)}  {result.Detail}");
            else ctx.Log.Error($"  {tag,-6} {result.Name.PadRight(width)}  {result.Detail}");
        }

        ctx.Log.Line("");
        if (failed == 0)
            ctx.Log.Section($"All {passed} checks passed{(skipped > 0 ? $" ({skipped} skipped)" : "")}.");
        else
            ctx.Log.Section($"{failed} of {results.Count} checks FAILED.");
    }
}