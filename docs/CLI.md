# TxtConverter CLI

`TxtConverter.exe` is a **dual-mode executable**: it starts the graphical interface when it is launched
without arguments, and switches to a full command line interface as soon as you pass any argument.

```
TxtConverter.exe                 -> graphical interface (unchanged behaviour)
TxtConverter.exe help            -> command line interface
TxtConverter.exe convert MyGame  -> command line interface
TxtConverter.exe gui             -> graphical interface (explicit)
```

The CLI is built from the same project and shipped in the same file as the GUI, so there is nothing extra
to download, install or keep in sync. The whole conversion pipeline (presets, compression, structure maps,
merged files, custom presets, settings, update checks, and offline `o200k_base` / calibrated Gemini & Claude
token counting) is available from the command line, and both front ends share the same `settings.json`. A few
interactions are intentionally GUI-only; see [Intentional CLI differences](#intentional-cli-differences).

---

## Table of contents

- [Quick start](#quick-start)
- [Command overview](#command-overview)
- [Global options](#global-options)
- [Output, JSON and exit codes](#output-json-and-exit-codes)
- [`convert`](#convert)
- [`scan`](#scan)
- [`detect`](#detect)
- [`presets`](#presets)
- [`config`](#config)
- [`update`](#update)
- [`test`](#test)
- [Recipes](#recipes)
- [Intentional CLI differences](#intentional-cli-differences)
- [Notes and troubleshooting](#notes-and-troubleshooting)

---

## Quick start

```bat
REM 1. See what would be converted (writes nothing)
TxtConverter.exe scan "C:\Projects\MyGame" --stats

REM 2. Convert the whole project using the auto-detected preset
TxtConverter.exe convert "C:\Projects\MyGame"

REM 3. Only the scripts that matter, nothing else, preview first
TxtConverter.exe convert "C:\Projects\MyGame" --include "scripts/**" --dry-run
TxtConverter.exe convert "C:\Projects\MyGame" --include "scripts/**"
```

The result is always written to `<project>/_ConvertedToTxt` unless `--output` says otherwise.

---

## Command overview

| Command | Description |
|---|---|
| `convert [path]` | Full pipeline: scan → file selection → txt / merged reports |
| `scan [path]` | List (and count) the files and tokens a conversion would pick up |
| `detect [path]` | Show the preset the auto detection selects |
| `presets <list\|show\|save\|delete>` | Manage built-in and custom presets |
| `config <list\|get\|set\|path>` | Read/write the settings shared with the GUI |
| `update check [--open]` | Check GitHub for a newer release, optionally opening the release page |
| `test` | Self test: verifies the CLI and the whole conversion pipeline |
| `gui` | Start the graphical interface explicitly |
| `help [command]` | Show help (also `--help` on every command) |
| `version` | Show version information (also `--version`) |

If the path is omitted, the CLI uses the last folder converted from the GUI, otherwise the current
directory.

---

## Global options

Accepted by every command:

| Option | Description |
|---|---|
| `-l, --language <en\|ru>` | Language of the **generated report** for this run. The saved GUI language is never overwritten. |
| `--telemetry <on\|off>` | Enable/disable anonymous usage statistics for this run. `on` also overrides a saved `off` for this run. |
| `-y, --yes` | Answer yes to confirmation prompts (required for non-interactive use) |
| `--json` | Print one JSON document on stdout instead of text |
| `-q, --quiet` | Print results and errors only (no progress output) |
| `-v, --verbose` | Print detailed progress and diagnostics on stderr |
| `--no-color` | Disable colored output (also honoured: `NO_COLOR` environment variable) |
| `--pause` / `--no-pause` | Hold the console open with a `Press any key to return to the command prompt...` prompt after the command finished. Default: on. Automatically skipped when the output is redirected/piped or with `--json` / `--quiet`. |
| `-h, --help` | Help for the command |

### After the command finished

Every command leaves the console ready for the next one: once the result (for example the `Done in 3.4s`
summary of `convert`) is printed, the CLI waits for a keypress and then returns to the command prompt,
so nothing is lost when the executable is started from a shortcut or its own console window.

The wait is skipped automatically whenever blocking would break automation - when stdout/stdin is
redirected or piped, with `--json`, and with `--quiet`. To turn it off explicitly (for example in a
batch file that is started from an interactive console) pass `--no-pause`:

```bat
TxtConverter.exe convert "C:\Projects\MyGame" --no-pause
```

`help`, `--help` and `version` never wait - they print and return immediately.

---

## Output, JSON and exit codes

* **stdout** carries results (paths, selections, JSON documents) – pipe it freely.
* **stderr** carries progress, warnings and errors.
* `--json` emits exactly one JSON object on stdout and mutes all human readable text.
* Colors are used only when stdout is a real console; the `NO_COLOR` environment variable is respected.

| Exit code | Meaning |
|---|---|
| `0` | Success |
| `1` | Unexpected runtime failure |
| `2` | Invalid command line (unknown option, bad value, aborted confirmation) |
| `3` | Nothing to convert (the scan matched no files) |
| `4` | Preset, settings key, list file or directory not found |

```bat
TxtConverter.exe convert MyGame --quiet
if errorlevel 1 echo "conversion failed"
```

---

## `convert`

```
TxtConverter.exe convert [path] [options]
```

Scans the project, compresses every matching file and writes the results into the output folder.
Files that are not selected are still listed in the report, but only as stubs, exactly like in the GUI.
Token counts are never written into `_Full_Source_code.txt` or `_FileStructure.md`; instead,
`convert` reports exact (`openai`) or calibrated (`gemini`, `claude`, prefixed with `~`) token summaries,
report overhead estimates in `--dry-run`, compression savings, merged/per-file totals, and the top 5 largest
files in console output and additive `--json` fields.

### Project options

| Option | Description |
|---|---|
| `-p, --preset <name>` | Preset to use. Default: auto-detected, otherwise the last used one. |
| `--ext <list>` | File extensions, comma separated (replaces the preset list). Repeatable. |
| `--ignore <list>` | Extra ignored folders, comma separated (added to the preset list). Repeatable. |
| `--exclude <list>` | Files/folders kept as stubs only (added to the preset list). Repeatable. |

> Exclusions use the same syntax as the GUI "Exclusions / Stubs" box: an entry without a slash matches a
> **file name** (`legacy_file.cs`), an entry with a slash matches a **path or folder**
> (`vendor/`, `src/old_api/`). Add the trailing slash for folders.
>
> `--exclude` is **additive**: the values are added to the preset exclusions and the global excluded
> paths, they never replace them.

### File selection (replaces the "Select Files..." window)

| Option | Description |
|---|---|
| `--select <all\|none>` | Start from every scanned file, or from none |
| `-i, --include <glob>` | Merge every matching file in full. Repeatable, comma separated values allowed. |
| `--include-file <list>` | Text file with paths/globs to merge in full |
| `--exclude-file <list>` | Text file with paths/globs to keep as stubs |

**Selection order** (deterministic, so scripts behave exactly the same every time):

1. start from *all scanned files minus the exclusions* (`--exclude` + preset exclusions + global exclusions),
2. reset to empty or full with `--select none` / `--select all`,
3. remove the files listed in `--exclude-file`,
4. add the files matched by `--include` globs,
5. add the files listed in `--include-file`.

Glob syntax: `*` = any character except `/`, `**` = anything including `/`, `?` = single character.
A pattern without `/` (`*.cs`) matches the file name at any depth, a pattern with `/` (`src/**`) is
anchored at the project root. A trailing `/` means "everything inside".

List files contain one entry per line, `#` starts a comment, and entries may be paths or globs.

### Output & compression options

| Option | Description |
|---|---|
| `--tokenizer <openai\|gemini\|claude>` | Token counter profile for this run (default: from settings) |
| `-c, --compress` / `--no-compress` | Enable or disable token compression for this run (default: from settings) |
| `--compact-whitespace` / `--no-compact-whitespace` | Compact whitespace and indentation (default: from settings, on) |
| `--optimize-scenes` / `--no-optimize-scenes` | Optimize Godot/Unity scenes and project configs (default: from settings, on) |
| `--strip-geometry-blobs` / `--no-strip-geometry-blobs` | Replace raw Godot mesh/collision packed arrays with size markers (default: from settings, on) |
| `--compact-json` / `--no-compact-json` | Compact JSON data files (default: from settings, on) |
| `--strip-comments` / `--no-strip-comments` | Strip comments and Python docstrings (default: from settings, off) |
| `--structure` / `--no-structure` | Embed the file structure map in the report |
| `--compact-structure` / `--no-compact-structure` | Collapse stub entries in the structure map |
| `--merged` / `--no-merged` | Generate the single merged source file |
| `-o, --output <dir>` | Output directory (default: `<project>/_ConvertedToTxt`), relative paths are resolved against the project |
| `--dry-run` | Print what would be converted, per-file/report token estimates, and top largest files; write nothing |

### Token count reporting (`convert`)

In text mode, `convert` (and `convert --dry-run`) prints:

* Selected token count (plus raw token count and percentage saved when compression reduces size),
* In `--dry-run`: estimated report tokens (`Estimated report tokens (<profile>): ...`) including report preamble, structure map, file headers, and stub lines,
* After conversion: total merged report tokens (`Merged report tokens (<profile>): ...`) when `--merged` is enabled, or total per-file output tokens (`Per-file output tokens (<profile>): ...`) when `--no-merged` is used,
* Top 5 largest files by token count with `[F]`/`[E]` status tags.

Calibrated profiles (`gemini`, `claude`) prefix displayed token values with `~` in text output while `--json` continues to emit integer counts.

In `--json` mode, `convert` includes these additive token properties alongside all existing fields:

| Field | Scope | Description |
|---|---|---|
| `tokenizer` | `convert`, `--dry-run` | Active tokenizer profile config key (`openai`, `gemini`, `claude`) |
| `tokensTotalRaw` | `convert`, `--dry-run` | Total raw tokens across all scanned files |
| `tokensTotal` | `convert`, `--dry-run` | Total processed tokens across all scanned files |
| `tokensSelectedRaw` | `convert`, `--dry-run` | Raw tokens for `[F]` selected files |
| `tokensSelected` | `convert`, `--dry-run` | Processed tokens for `[F]` selected files |
| `tokensReportOverhead` | `--dry-run` | Framing, structure map, file header, and stub token overhead |
| `tokensEstimatedReport` | `--dry-run` | Estimated total merged report tokens (`tokensSelected` + `tokensReportOverhead`) |
| `tokensEstimatedRawReport` | `--dry-run` | Estimated uncompressed merged report tokens |
| `tokensSavedPercent` | `convert`, `--dry-run` | Token reduction percentage across selected files |
| `tokensPerFileTotal` | `convert` | Total processed tokens across all per-file `.txt` outputs |
| `tokensMergedReport` | `convert` | Exact/profile-calibrated tokens of the generated merged report (`null` when `--no-merged`) |
| `largestFiles` | `convert`, `--dry-run` | Top 5 largest files (`path`, `tokens`, `rawTokens`, `selected`) |

### Token compression flags

Token compression is controlled by a master switch (`--compress` / `--no-compress`) and five
orthogonal flags that default to the saved **Conversion Settings**:

| Flag | Default | Effect |
|---|---|---|
| `--compress` | `on` | Master toggle; `--no-compress` keeps original content and verbose report headers (`FILE: path`) |
| `--compact-whitespace` | `on` | Collapses empty lines, folds lone `{` braces, and normalizes Python/GDScript/YAML indents to 1 space per level |
| `--optimize-scenes` | `on` | Applies Godot AST compaction (`[ext]`, `[defs]` deduplication, `Transform3D` decomposition, `@Group(n)`), `project.godot` input compaction, and Unity YAML tree folding |
| `--strip-geometry-blobs` | `on` | Replaces `PackedByteArray`, `PackedVector3Array`, `ArrayMesh._surfaces`, and `shadow_mesh` blobs with compact markers like `<Vec3[N]>` and `<Bytes:NB>` |
| `--compact-json` | `on` | Lossless hybrid JSON formatter keeping small primitives/arrays inline and formatting large trees compactly |
| `--strip-comments` | `off` | Strips comments and Python top-level docstrings safely using string-aware lexers (preserves `#define`, `#FF00FF`, URLs) |

**Two ways to configure compression**, from the most specific to the most general:

```bat
REM 1. per run (highest priority)
TxtConverter.exe convert MyGame --compress --strip-comments
TxtConverter.exe convert MyGame --no-compress

REM 2. stored defaults - shared with the GUI Conversion Settings dialog
TxtConverter.exe config set strip-comments on
TxtConverter.exe config get compress
```

Stored values are only used when the matching CLI flag is not passed, so one-off runs never overwrite
the global defaults.

### Examples

```bat
REM Everything, default settings (identical to pressing START CONVERSION in the GUI)
TxtConverter.exe convert "C:\Projects\MyGame"

REM Only the player scripts, strip comments as well, everything else as stubs
TxtConverter.exe convert "C:\Projects\MyGame" --include "scripts/player/**" --compress --strip-comments

REM Estimate tokens for Gemini before converting
TxtConverter.exe convert "C:\Projects\MyGame" --tokenizer gemini --dry-run

REM Preview first, then really convert into a custom folder
TxtConverter.exe convert "C:\Projects\MyGame" --include "*.cs" --dry-run
TxtConverter.exe convert "C:\Projects\MyGame" --include "*.cs" -o reports/latest

REM Check the plan and get machine readable output
TxtConverter.exe convert "C:\Projects\MyGame" --dry-run --json
```

---

## `scan`

```
TxtConverter.exe scan [path] [options]
```

Applies the preset, extension, ignore and exclusion rules and prints the resulting file list.
`[F]` marks files that would be merged in full, `[E]` marks files kept as stubs.
All project and selection options of `convert` are supported, plus:

| Option | Description |
|---|---|
| `--tokenizer <openai\|gemini\|claude>` | Token counter profile for this run (default: from settings) |
| `--stats` | Print a summary grouped by extension (with file counts, token counts, report estimate, and top 5 largest files) |
| `--limit <n>` | Print at most `n` paths |

In default (non-`--stats`) text mode, **stdout** emits only the `[F]` / `[E]` file paths so downstream
piping stays clean, while the token summary, estimated report tokens, and top 5 largest files are printed to **stderr** (and muted
under `--quiet`). With `--stats`, the extension table (file counts + tokens), selected/total token summary,
estimated report tokens (with files + framing overhead breakdown), and top 5 largest files are printed on stdout.

In `--json` mode, `scan` preserves all existing fields (`byExtension`, `files`, etc.) and adds:
`tokenizer`, `tokensTotalRaw`, `tokensTotal`, `tokensSelectedRaw`, `tokensSelected`,
`tokensReportOverhead`, `tokensEstimatedReport`, `tokensEstimatedRawReport`, `tokensSavedPercent`,
`tokensByExtension`, and `largestFiles` (up to 5 entries).

```bat
TxtConverter.exe scan . --stats
TxtConverter.exe scan . --tokenizer claude --stats
TxtConverter.exe scan . --select none --include "**/*.gd" --quiet
TxtConverter.exe scan . --json --quiet
```

---

## `detect`

```
TxtConverter.exe detect [path]
```

Runs the same heuristic as the GUI (`project.godot`, `Assets` + `ProjectSettings`, `*.sln`, `package.json`,
extension statistics, ...) and prints the preset name that would be selected.

```bat
TxtConverter.exe detect "C:\Projects\MyGame"
```

---

## `presets`

```
TxtConverter.exe presets <list|show|save|delete> [name] [options]
```

| Action | Description |
|---|---|
| `list` | Print every built-in and custom preset |
| `show <name>` | Print extensions, ignored folders and exclusions |
| `save <name>` | Create or update a custom preset |
| `delete <name>` | Delete a custom preset (asks for confirmation, use `--yes` in scripts) |

Options for `save`: `--ext`, `--ignore`, `--exclude`, `--from <preset>` (copy an existing preset first).
Built-in presets are protected exactly like in the GUI.

```bat
TxtConverter.exe presets list
TxtConverter.exe presets save "My Godot" --from "Godot Engine" --ignore "addons"
TxtConverter.exe presets delete "My Godot" --yes
```

---

## `config`

```
TxtConverter.exe config <list|get|set|path> [key] [value]
```

The CLI and the GUI share `%LOCALAPPDATA%\oiuht54\TxtConverter\settings.json`, so a change made here is
visible in the interface immediately.

| Action | Description |
|---|---|
| `list` | Print every setting |
| `get <key>` | Print one setting |
| `set <key> <value>` | Change one setting and save it |
| `path` | Print the settings file location |

Keys are grouped in `config list`:

| Group | Keys |
|---|---|
| General | `language`, `tokenizer`, `telemetry`, `global-ignored-folders`, `global-excluded-paths`, `last-source-dir`, `last-preset` |
| Conversion settings | `compress`, `compact-whitespace`, `optimize-scenes`, `strip-geometry-blobs`, `compact-json`, `strip-comments`, `generate-structure`, `compact-mode`, `generate-merged` |

The **Conversion settings** group is the CLI equivalent of the GUI "Conversion Settings" dialog: change a
value once and both front ends use it.

```bat
TxtConverter.exe config set tokenizer gemini
TxtConverter.exe config set global-ignored-folders "bin, obj, .git, venv"
TxtConverter.exe config set strip-comments on
TxtConverter.exe config set language ru
```

---

## `update`

```
TxtConverter.exe update check [--open]
```

Queries the GitHub releases API (with the same fallbacks as the GUI) and prints the newest release.
Nothing is downloaded automatically. With `--open` the release page is opened in the default browser
when an update is available; when the installed version is already the latest, nothing is opened.

```bat
TxtConverter.exe update check
TxtConverter.exe update check --open
TxtConverter.exe update check --open --json
```

In JSON mode the document is still emitted; `--open` additionally reports `opened` (and `openError` when
the browser could not be started).

---

## `test`

```
TxtConverter.exe test [--keep] [--online]
```

Verifies the installation. The command builds a temporary sample Godot project in the temp folder and
runs the **production code** against it, then checks the results:

| Check | What it verifies |
|---|---|
| `runtime` | .NET runtime and version information |
| `settings` | `settings.json` is readable and the saved language is valid |
| `localization` | English **and** Russian resource dictionaries load, including tokenizer profile and report estimate UI/log strings |
| `presets` | Built-in and custom presets are loaded (including `md`) |
| `token-counter` | Offline `o200k_base` counting, `FormatCompact` rules, and calibrated Gemini/Claude profile estimators (`split_digits`, code/non-ASCII calibration, profile parsing) |
| `tree-node-tokens` | `FileTreeNode` recursive token totals, partial/checked/unchecked rollups, and `SelectedTokenCount` updates |
| `auto-detect` | `project.godot` is detected as the `Godot Engine` preset |
| `scan` | Extension filter, ignored folders (`_ConvertedToTxt`, `.godot`) and the black list |
| `markdown-filter` | `.md` files strictly follow the active extension list (no hardcoded bypass) |
| `compression` | Compression master switch, whitespace compaction, `--strip-comments`, and `@Group(3)` scene grouping |
| `token-analysis` | `ProjectTokenAnalyzer` raw vs. compressed savings, descending top-5 ordering, and unreadable-file resilience |
| `godot-ast` | Godot `[ext]`/`[defs]` deduplication, geometry blob elision, multiline strings, `Transform3D` decomposition, and nested hierarchy |
| `code-compressors` | Python docstring/indent compaction and C-style `#define`/URL string safety |
| `json-godot-cfg` | Lossless hybrid JSON compaction and `project.godot` `Key(87/W)` compaction |
| `compression-mode` | Disabled vs enabled compression changes report header format, scene optimization, and output size |
| `glob-matching` | `--include` patterns (`*.gd`, `scripts/**`, `**/*.tscn`, `vendor/`) |
| `exclusions` | Preset exclusions, `--exclude` and global exclusions are merged (never replaced) |
| `presets-show` | `presets show <unknown>` returns exit code 4 |
| `update-options` | `update check --open` is accepted |
| `no-ai-feature` | Verifies `ai` command, `--ai-*` flags, `config reset`, and `ai.*` keys are rejected |
| `legacy-settings` | Verifies legacy `settings.json` payloads (`Compression: 0/2` and AI fields) migrate cleanly |
| `no-compression-enum` | Verifies removed `--compression` / `-c <mode>` and `config compression` are rejected |
| `convert-merged` | Structure map, full file contents and stub markers in the merged report |
| `text-only-output` | Verifies no PDF files are generated and removed `--pdf` / `--pdf-mode` flags are rejected |
| `token-merged-report` | Verifies `ConversionSummary.MergedReportTokens` matches exact merged report tokens without injecting token headers into `_Full_Source_code.txt` |
| `cli-tokens-json` | Verifies `scan --json` and `convert --dry-run --json` preserve existing fields and emit additive token metrics |
| `token-report-overhead` | Verifies `ReportTokenEstimator` matches actual `MergedReportTokens` within tolerance, counts framing/stubs at 0 selected files, and zeros overhead when `--no-merged` |
| `tokenizer-profiles` | Verifies `TokenizerProfile` settings deserialization, `scan --tokenizer gemini --json` additive fields, and rejection of invalid `--tokenizer` values |
| `update-check` | GitHub release query (only with `--online`) |

* The temporary project is deleted afterwards, use `--keep` to inspect it.
* No telemetry is sent and no network request is made unless `--online` is used.
* `--quiet` prints only failures (useful in CI), `--json` returns the full report as one document.
* Exit code `0` means every check passed.

```bat
REM quick check
TxtConverter.exe test

REM what CI runs
TxtConverter.exe test --quiet

REM full report, including the GitHub release check
TxtConverter.exe test --online --json
```

---

## Recipes

### CI (GitHub Actions)

```yaml
- name: Prepare code for the AI reviewer
  shell: cmd
  run: TxtConverter.exe convert "${{ github.workspace }}" --preset "C# (.NET / Visual Studio)" --quiet
```

### PowerShell

```powershell
$files = TxtConverter.exe scan . --json --quiet | ConvertFrom-Json
"TxtConverter will merge $($files.filesMerged) of $($files.filesFound) files ($($files.tokensSelected) file tokens, $($files.tokensEstimatedReport) report tokens)"
```

### Prepare only the part of a monorepo you care about

```bat
echo scripts/gameplay/** > keep.txt
echo assets/art/**     >> keep.txt
TxtConverter.exe convert . --select none --include-file keep.txt --compress --strip-comments
```

### Watch a folder and re-convert on every change

```bat
:loop
TxtConverter.exe convert "C:\Projects\MyGame" --quiet --no-pause
timeout /t 30
goto loop
```

---

## Intentional CLI differences

These GUI interactions are deliberately not ported to the command line:

* **Folder picker, drag & drop, window chrome, themes** — the CLI takes a path argument.
* **Interactive file-selection tree** — use `--select`, `--include`, `--include-file` and
  `--exclude-file`; they are scriptable and deterministic.
* **Automatic update check on startup / update notification dialog** — automation calls
  `update check` (optionally with `--open`) explicitly.
* **Prewarming files on app start** — a GUI startup optimization, not a conversion feature.
* **GUI UI language switching** — `--language` and `config set language` control the generated
  report; CLI console messages stay English by design.
* **Window position, log panel, progress bar** — GUI presentation only.
* **`help` and `version`** — always print human readable text, independent of `--json`.

---

## Notes and troubleshooting

* **Nothing is printed?** Results go to stdout, progress to stderr. Use `--quiet` to drop the progress
  noise or `--json` for machine consumption.
* **The folder and preset of the last successful conversion are remembered** (like in the GUI), so a later
  `convert` or `scan` without a path reuses them. Inspect or change them with `config get last-source-dir`
  / `config set last-preset "<name>"`.
* **No files found (exit code 3)?** The preset extension list did not match anything. Check with
  `TxtConverter.exe scan . --stats`, then override with `--ext "gd,tscn,tres"`.
* **Wrong project type?** The CLI picks the same preset as the GUI. Force it with `--preset`,
  or persist it with `TxtConverter.exe config set last-preset "Godot Engine"`.
* **Report language** follows the GUI setting; override for one run with `--language ru`.
  CLI messages themselves are always English.
* **Telemetry** follows the same anonymous statistics setting as the GUI; use `--telemetry off`
  to mute a single run, or `--telemetry on` to record a single run even when the saved setting is off.
* **The console waits after a command?** That is the default: the CLI holds the window open with
  `Press any key to return to the command prompt...` so the result stays readable. Pass `--no-pause`,
  or redirect the output, to get an immediate return to the prompt.
* **The GUI is unaffected**: `TxtConverter.exe` without arguments still opens the window, including the
  drag & drop and all settings dialogs.