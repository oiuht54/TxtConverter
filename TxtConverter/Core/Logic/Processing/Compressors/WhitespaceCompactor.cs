using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace TxtConverter.Core.Logic.Processing.Compressors;

public static class WhitespaceCompactor {
    private enum FileCategory {
        IndentSensitive,
        BraceCode,
        Markup,
        MarkdownOrText
    }

    private static readonly HashSet<string> IndentSensitiveExtensions = new(StringComparer.OrdinalIgnoreCase) {
        ".py", ".gd", ".yaml", ".yml"
    };

    private static readonly HashSet<string> BraceCodeExtensions = new(StringComparer.OrdinalIgnoreCase) {
        ".cs", ".js", ".mjs", ".ts", ".tsx", ".jsx", ".java", ".go", ".rs",
        ".cpp", ".c", ".h", ".hpp", ".cc", ".gdshader", ".shader", ".cginc",
        ".css", ".scss", ".less", ".sql", ".fs", ".vb"
    };

    private static readonly HashSet<string> MarkupExtensions = new(StringComparer.OrdinalIgnoreCase) {
        ".xaml", ".xml", ".html", ".htm", ".csproj", ".props", ".targets",
        ".svg", ".vue", ".svelte"
    };

    private static readonly Regex ExcessiveNewlinesRegex = new(@"\n{3,}", RegexOptions.Compiled);
    private static readonly Regex MarkdownDividerRegex = new(@"^([-=*_])\1{4,}$", RegexOptions.Compiled);

    public static string Compact(string content, string filePath) {
        if (string.IsNullOrEmpty(content)) return content;

        string normalized = content.Replace("\r\n", "\n").Replace('\r', '\n');
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        FileCategory category = Classify(ext);

        return category switch {
            FileCategory.IndentSensitive => CompactIndentSensitive(normalized, ext),
            FileCategory.BraceCode => CompactBraceCode(normalized, ext),
            FileCategory.Markup => CompactMarkup(normalized),
            _ => CompactMarkdownOrText(normalized)
        };
    }

    private static FileCategory Classify(string ext) {
        if (IndentSensitiveExtensions.Contains(ext)) return FileCategory.IndentSensitive;
        if (BraceCodeExtensions.Contains(ext)) return FileCategory.BraceCode;
        if (MarkupExtensions.Contains(ext)) return FileCategory.Markup;
        return FileCategory.MarkdownOrText;
    }

    private static string CompactIndentSensitive(string normalized, string ext) {
        bool isScript = ext is ".py" or ".gd";
        string[] lines = normalized.Split('\n');
        var indentStack = new Stack<int>();
        indentStack.Push(0);
        var output = new List<string>(lines.Length);
        bool inTripleQuote = false;
        char tripleQuoteChar = '\0';

        foreach (string rawLine in lines) {
            if (isScript && inTripleQuote) {
                string preserved = rawLine.TrimEnd(' ', '\t');
                output.Add(preserved);
                UpdateTripleQuoteState(preserved, ref inTripleQuote, ref tripleQuoteChar);
                continue;
            }

            string trimmed = rawLine.Trim();
            if (trimmed.Length == 0) continue;

            int col = 0;
            for (int i = 0; i < rawLine.Length; i++) {
                char ch = rawLine[i];
                if (ch == ' ') col += 1;
                else if (ch == '\t') col += 4;
                else break;
            }

            if (col > indentStack.Peek()) {
                indentStack.Push(col);
            }
            else {
                while (indentStack.Count > 1 && col < indentStack.Peek()) {
                    indentStack.Pop();
                }
                if (col > indentStack.Peek()) {
                    indentStack.Push(col);
                }
            }

            int level = indentStack.Count - 1;
            string body = isScript
                ? CollapsePythonGdHorizontalSpace(trimmed, ref inTripleQuote, ref tripleQuoteChar)
                : trimmed;
            output.Add(level == 0 ? body : new string(' ', level) + body);
        }

        return string.Join("\n", output).Trim();
    }

    private static string CollapsePythonGdHorizontalSpace(string line, ref bool inTripleQuote, ref char tripleQuoteChar) {
        var sb = new StringBuilder(line.Length);
        int i = 0;
        int len = line.Length;
        bool pendingSpace = false;

        while (i < len) {
            char c = line[i];
            if (c == ' ' || c == '\t') {
                pendingSpace = sb.Length > 0;
                i++;
                continue;
            }

            if (pendingSpace) {
                sb.Append(' ');
                pendingSpace = false;
            }

            if (c == '#') {
                sb.Append('#');
                i++;
                bool commentPendingSpace = false;
                while (i < len) {
                    char cc = line[i];
                    if (cc == ' ' || cc == '\t') {
                        commentPendingSpace = true;
                        i++;
                        continue;
                    }
                    if (commentPendingSpace) {
                        sb.Append(' ');
                        commentPendingSpace = false;
                    }
                    sb.Append(cc);
                    i++;
                }
                break;
            }

            if (c == '"' || c == '\'') {
                if (i + 2 < len && line[i + 1] == c && line[i + 2] == c) {
                    sb.Append(c, 3);
                    i += 3;
                    inTripleQuote = true;
                    tripleQuoteChar = c;
                    i = CopyTripleQuoteUntilEndOrEol(line, i, sb, ref inTripleQuote, ref tripleQuoteChar);
                    continue;
                }

                i = CopyQuotedToken(line, i, c, sb, allowEscapes: true);
                continue;
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    private static void UpdateTripleQuoteState(string line, ref bool inTripleQuote, ref char tripleQuoteChar) {
        int i = 0;
        int len = line.Length;
        while (i < len) {
            if (inTripleQuote) {
                i = CopyTripleQuoteUntilEndOrEol(line, i, sb: null, ref inTripleQuote, ref tripleQuoteChar);
                continue;
            }

            char c = line[i];
            if (c == '#') {
                break;
            }

            if (c == '"' || c == '\'') {
                if (i + 2 < len && line[i + 1] == c && line[i + 2] == c) {
                    i += 3;
                    inTripleQuote = true;
                    tripleQuoteChar = c;
                    i = CopyTripleQuoteUntilEndOrEol(line, i, sb: null, ref inTripleQuote, ref tripleQuoteChar);
                    continue;
                }
                i = SkipQuotedToken(line, i, c, allowEscapes: true);
                continue;
            }

            i++;
        }
    }

    private static int CopyTripleQuoteUntilEndOrEol(
        string line,
        int start,
        StringBuilder? sb,
        ref bool inTripleQuote,
        ref char tripleQuoteChar) {
        int i = start;
        int len = line.Length;
        char q = tripleQuoteChar;

        while (i < len) {
            char c = line[i];
            if (c == '\\' && i + 1 < len) {
                sb?.Append(c).Append(line[i + 1]);
                i += 2;
                continue;
            }
            if (c == q && i + 2 < len && line[i + 1] == q && line[i + 2] == q) {
                sb?.Append(q, 3);
                i += 3;
                inTripleQuote = false;
                tripleQuoteChar = '\0';
                return i;
            }
            sb?.Append(c);
            i++;
        }

        return i;
    }

    private static string CompactBraceCode(string normalized, string ext) {
        bool isRust = ext == ".rs";
        bool supportsBacktick = ext is ".js" or ".mjs" or ".ts" or ".tsx" or ".jsx" or ".go";
        bool isGo = ext == ".go";

        string[] lines = normalized.Split('\n');
        var sb = new StringBuilder(normalized.Length);
        string? previousLine = null;

        foreach (string rawLine in lines) {
            string trimmed = rawLine.Trim();
            if (trimmed.Length == 0) continue;

            string compacted = CollapseHorizontalSpaceOutsideStrings(trimmed, isRust, supportsBacktick, isGo);
            if (compacted.Length == 0) continue;

            if (compacted == "{") {
                if (previousLine != null && !ContainsActiveLineComment(previousLine, isRust, supportsBacktick, isGo)) {
                    sb.Append(" {");
                    previousLine += " {";
                }
                else {
                    if (sb.Length > 0) sb.Append('\n');
                    sb.Append('{');
                    previousLine = "{";
                }
            }
            else {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(compacted);
                previousLine = compacted;
            }
        }

        return sb.ToString().Trim();
    }

    private static string CompactMarkup(string normalized) {
        string[] lines = normalized.Split('\n');
        var output = new List<string>(lines.Length);

        foreach (string rawLine in lines) {
            string trimmed = rawLine.Trim();
            if (trimmed.Length == 0) continue;
            output.Add(CollapseHorizontalSpaceOutsideQuotes(trimmed));
        }

        return string.Join("\n", output).Trim();
    }

    private static string CompactMarkdownOrText(string normalized) {
        string[] lines = normalized.Split('\n');
        for (int i = 0; i < lines.Length; i++) {
            string line = lines[i].TrimEnd(' ', '\t');
            Match m = MarkdownDividerRegex.Match(line);
            if (m.Success) {
                line = new string(m.Groups[1].Value[0], 3);
            }
            lines[i] = line;
        }

        string joined = string.Join("\n", lines);
        string collapsed = ExcessiveNewlinesRegex.Replace(joined, "\n\n");
        return collapsed.Trim();
    }

    private static string CollapseHorizontalSpaceOutsideStrings(string line, bool isRust, bool supportsBacktick, bool isGo) {
        var sb = new StringBuilder(line.Length);
        int i = 0;
        int len = line.Length;
        bool pendingSpace = false;

        while (i < len) {
            char c = line[i];
            if (c == ' ' || c == '\t') {
                pendingSpace = sb.Length > 0;
                i++;
                continue;
            }

            if (pendingSpace) {
                sb.Append(' ');
                pendingSpace = false;
            }

            if (c == '"') {
                int end = CopyQuotedToken(line, i, '"', sb, allowEscapes: true);
                i = end;
                continue;
            }

            if (c == '\'' && (!isRust || IsRustCharLiteralOnLine(line, i))) {
                int end = CopyQuotedToken(line, i, '\'', sb, allowEscapes: true);
                i = end;
                continue;
            }

            if (supportsBacktick && c == '`') {
                int end = CopyQuotedToken(line, i, '`', sb, allowEscapes: !isGo);
                i = end;
                continue;
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    private static string CollapseHorizontalSpaceOutsideQuotes(string line) {
        var sb = new StringBuilder(line.Length);
        int i = 0;
        int len = line.Length;
        bool pendingSpace = false;

        while (i < len) {
            char c = line[i];
            if (c == ' ' || c == '\t') {
                pendingSpace = sb.Length > 0;
                i++;
                continue;
            }

            if (pendingSpace) {
                sb.Append(' ');
                pendingSpace = false;
            }

            if (c == '"' || c == '\'') {
                char q = c;
                sb.Append(q);
                i++;
                while (i < len) {
                    char sc = line[i];
                    sb.Append(sc);
                    i++;
                    if (sc == q) break;
                }
                continue;
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    private static int CopyQuotedToken(string line, int start, char quote, StringBuilder sb, bool allowEscapes) {
        int len = line.Length;
        sb.Append(quote);
        int i = start + 1;
        while (i < len) {
            char c = line[i];
            sb.Append(c);
            if (allowEscapes && c == '\\' && i + 1 < len) {
                i++;
                sb.Append(line[i]);
                i++;
                continue;
            }
            i++;
            if (c == quote) break;
        }
        return i;
    }

    private static bool ContainsActiveLineComment(string line, bool isRust, bool supportsBacktick, bool isGo) {
        int len = line.Length;
        int i = 0;
        while (i < len) {
            char c = line[i];
            if (c == '"') {
                i = SkipQuotedToken(line, i, '"', allowEscapes: true);
                continue;
            }
            if (c == '\'' && (!isRust || IsRustCharLiteralOnLine(line, i))) {
                i = SkipQuotedToken(line, i, '\'', allowEscapes: true);
                continue;
            }
            if (supportsBacktick && c == '`') {
                i = SkipQuotedToken(line, i, '`', allowEscapes: !isGo);
                continue;
            }
            if (c == '/' && i + 1 < len && line[i + 1] == '/') {
                return true;
            }
            i++;
        }
        return false;
    }

    private static int SkipQuotedToken(string line, int start, char quote, bool allowEscapes) {
        int len = line.Length;
        int i = start + 1;
        while (i < len) {
            char c = line[i];
            if (allowEscapes && c == '\\' && i + 1 < len) {
                i += 2;
                continue;
            }
            i++;
            if (c == quote) break;
        }
        return i;
    }

    private static bool IsRustCharLiteralOnLine(string line, int quoteIndex) {
        int limit = Math.Min(line.Length, quoteIndex + 14);
        int i = quoteIndex + 1;
        while (i < limit) {
            char c = line[i];
            if (c == '\\' && i + 1 < limit) {
                i += 2;
                continue;
            }
            if (c == '\'' && i > quoteIndex + 1) return true;
            i++;
        }
        return false;
    }
}