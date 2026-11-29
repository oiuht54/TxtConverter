using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using TxtConverter.Core.Logic.Tokens;
using TxtConverter.Core.Models;
using TxtConverter.Services;

namespace TxtConverter.Cli.Commands;

/// <summary>Reads and writes the settings file that is shared with the GUI.</summary>
internal sealed class ConfigCommand : CliCommand {
    public override string Name => "config";
    public override string Summary => "list | get | set | path of the shared settings";
    public override string Usage => "config <list|get|set|path> [key] [value]";
    public override string Description =>
        "Actions:\n" +
        "  list               Print every setting\n" +
        "  get <key>          Print one setting\n" +
        "  set <key> <value>  Change one setting and save it to settings.json\n" +
        "  path               Print the settings file location\n\n" +
        "The CLI and the GUI share the same file, so a change here is visible in the interface too.";

    public override IReadOnlyList<OptionDef> Options => Array.Empty<OptionDef>();

    private const string GroupGeneral = "General";
    private const string GroupConversion = "Conversion settings";

    /// <summary>Display order of the sections in 'config list'.</summary>
    private static readonly string[] GroupOrder = { GroupGeneral, GroupConversion };

    private sealed record ConfigKeyDef(
        string Key,
        string Group,
        string Description,
        Func<PreferenceManager, string> Get,
        Action<PreferenceManager, string> Set);

    private static readonly List<ConfigKeyDef> Keys = new() {
        new("language", GroupGeneral, "Report/UI language (en, ru)",
            p => p.GetLanguage(),
            (p, v) => p.SetLanguage(RequireEnum(v, "en", "ru"))),
        new("tokenizer", GroupGeneral, "Token counter profile (openai, gemini, claude)",
            p => TokenCounter.ToConfigKey(p.GetTokenizerProfile()),
            (p, v) => p.SetTokenizerProfile(ParseTokenizer(v))),
        new("telemetry", GroupGeneral, "Anonymous usage statistics",
            p => Bool(p.GetTelemetryEnabled()),
            (p, v) => p.SetTelemetryEnabled(ParseBool(v))),
        new("global-ignored-folders", GroupGeneral, "Always ignored folders, comma separated",
            p => p.GetGlobalIgnoredFolders(),
            (p, v) => p.SetGlobalIgnoredFolders(v)),
        new("global-excluded-paths", GroupGeneral, "Always excluded files/folders (stubs), comma separated",
            p => p.GetGlobalExcludedPaths(),
            (p, v) => p.SetGlobalExcludedPaths(v)),
        new("last-source-dir", GroupGeneral, "Last converted folder",
            p => p.GetLastSourceDir(),
            (p, v) => p.SetLastSourceDir(v)),
        new("last-preset", GroupGeneral, "Last used preset",
            p => p.GetLastPreset(),
            (p, v) => {
                if (!PresetManager.Instance.HasPreset(v)) throw CliException.NotFound($"Unknown preset '{v}'.");
                p.SetLastPreset(v);
            }),

        // --- Conversion settings (the CLI twin of the "Conversion Settings" dialog) ---
        new("compress", GroupConversion, "Enable or disable token compression",
            p => Bool(p.GetCompressionEnabled()),
            (p, v) => p.SetCompressionEnabled(ParseBool(v))),
        new("compact-whitespace", GroupConversion, "Compact whitespace and indentation",
            p => Bool(p.GetCompactWhitespace()),
            (p, v) => p.SetCompactWhitespace(ParseBool(v))),
        new("optimize-scenes", GroupConversion, "Optimize Godot/Unity scenes and project configs",
            p => Bool(p.GetOptimizeEngineScenes()),
            (p, v) => p.SetOptimizeEngineScenes(ParseBool(v))),
        new("strip-geometry-blobs", GroupConversion, "Replace raw Godot mesh/collision arrays with size markers",
            p => Bool(p.GetStripGeometryBlobs()),
            (p, v) => p.SetStripGeometryBlobs(ParseBool(v))),
        new("compact-json", GroupConversion, "Compact JSON data files",
            p => Bool(p.GetCompactJson()),
            (p, v) => p.SetCompactJson(ParseBool(v))),
        new("strip-comments", GroupConversion, "Strip comments and Python docstrings",
            p => Bool(p.GetStripComments()),
            (p, v) => p.SetStripComments(ParseBool(v))),
        new("generate-structure", GroupConversion, "Embed the file structure map in the report",
            p => Bool(p.GetGenerateStructure()),
            (p, v) => p.SetGenerateStructure(ParseBool(v))),
        new("compact-mode", GroupConversion, "Collapse stub entries in the structure map",
            p => Bool(p.GetCompactMode()),
            (p, v) => p.SetCompactMode(ParseBool(v))),
        new("generate-merged", GroupConversion, "Generate the single merged source file",
            p => Bool(p.GetGenerateMerged()),
            (p, v) => p.SetGenerateMerged(ParseBool(v)))
    };

    public override Task<int> ExecuteAsync(ParsedArgs args, CliContext ctx) {
        string action = args.Positional.Count > 0 ? args.Positional[0].ToLowerInvariant() : "list";
        if (args.Positional.Count > 0) args.Positional.RemoveAt(0);
        return Task.FromResult(action switch {
            "list" => List(ctx),
            "get" => Get(args, ctx),
            "set" => Set(args, ctx),
            "path" => Path(ctx),
            _ => throw CliException.Usage($"Unknown action '{action}'. Allowed: list, get, set, path.")
        });
    }

    private static int List(CliContext ctx) {
        if (ctx.Json) {
            ctx.Log.EmitJson(new Dictionary<string, object?> {
                { "ok", true },
                { "command", "config list" },
                { "settingsPath", PreferenceManager.Instance.SettingsPath },
                { "settings", Keys.ToDictionary(k => k.Key, k => k.Get(ctx.Prefs)) }
            });
            return ExitCodes.Success;
        }
        ctx.Log.Line("Settings file: " + PreferenceManager.Instance.SettingsPath);
        ctx.Log.Section($"Settings ({Keys.Count})");
        foreach (string group in GroupOrder) {
            var groupKeys = Keys.Where(k => k.Group == group).ToList();
            if (groupKeys.Count == 0) continue;
            ctx.Log.Line($"-- {group} --");
            foreach (ConfigKeyDef key in groupKeys)
                ctx.Log.Line($"  {key.Key.PadRight(26)} {Compact(key.Get(ctx.Prefs)).PadRight(30)} {key.Description}");
        }
        return ExitCodes.Success;
    }

    /// <summary>Single line, length limited version of a setting value for list output.</summary>
    private static string Compact(string value) {
        string single = value.Replace("\r", " ").Replace("\n", " ").Trim();
        if (single.Length <= 30) return single.Length == 0 ? "<empty>" : single;
        return single[..29] + "…";
    }

    private static int Get(ParsedArgs args, CliContext ctx) {
        ConfigKeyDef key = RequireKey(args);
        string value = key.Get(ctx.Prefs);
        if (ctx.Json)
            ctx.Log.EmitJson(new Dictionary<string, object?> { { "ok", true }, { "command", "config get" }, { "key", key.Key }, { "value", value } });
        else
            ctx.Log.Result(value);
        return ExitCodes.Success;
    }

    private static int Set(ParsedArgs args, CliContext ctx) {
        ConfigKeyDef key = RequireKey(args);
        if (args.Positional.Count < 2)
            throw CliException.Usage($"Missing value. Usage: TxtConverter.exe config set {key.Key} <value>");
        string value = args.Positional[1];
        key.Set(ctx.Prefs, value);
        ctx.Prefs.Save();
        string stored = key.Get(ctx.Prefs);
        if (ctx.Json)
            ctx.Log.EmitJson(new Dictionary<string, object?> { { "ok", true }, { "command", "config set" }, { "key", key.Key }, { "value", stored } });
        else
            ctx.Log.Success($"{key.Key} = {stored}");
        return ExitCodes.Success;
    }

    private static int Path(CliContext ctx) {
        if (ctx.Json)
            ctx.Log.EmitJson(new Dictionary<string, object?> { { "ok", true }, { "command", "config path" }, { "settingsPath", PreferenceManager.Instance.SettingsPath } });
        else
            ctx.Log.Result(PreferenceManager.Instance.SettingsPath);
        return ExitCodes.Success;
    }

    private static ConfigKeyDef RequireKey(ParsedArgs args) {
        if (args.Positional.Count == 0 || string.IsNullOrWhiteSpace(args.Positional[0]))
            throw CliException.Usage("Missing settings key. Run 'TxtConverter.exe config list' to see all keys.");
        string name = args.Positional[0];
        return Keys.FirstOrDefault(k => k.Key.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw CliException.NotFound($"Unknown settings key '{name}'. Run 'TxtConverter.exe config list' to see all keys.");
    }

    private static string Bool(bool value) => value ? "on" : "off";

    private static bool ParseBool(string value) {
        switch (value.Trim().ToLowerInvariant()) {
            case "on" or "true" or "1" or "yes" or "y": return true;
            case "off" or "false" or "0" or "no" or "n" or "": return false;
            default: throw CliException.Usage($"Invalid boolean '{value}'. Allowed: on, off, true, false.");
        }
    }

    private static string RequireEnum(string value, params string[] allowed) {
        if (!allowed.Contains(value.Trim(), StringComparer.OrdinalIgnoreCase))
            throw CliException.Usage($"Invalid value '{value}'. Allowed: {string.Join(", ", allowed)}.");
        return value.Trim().ToLowerInvariant();
    }

    private static TokenizerProfile ParseTokenizer(string value) {
        try {
            return TokenCounter.ParseProfile(value);
        }
        catch (ArgumentException ex) {
            throw CliException.Usage(ex.Message);
        }
    }
}