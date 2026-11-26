using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TxtConverter.Core.Logic.Processing.Compressors;

public static class CodeCommentStripper {
    private enum CommentFamily {
        None,
        Hash,
        CStyle,
        Markup,
        Sql
    }

    private static readonly HashSet<string> HashExtensions = new(StringComparer.OrdinalIgnoreCase) {
        ".py", ".gd", ".yaml", ".yml", ".toml", ".sh", ".bash",
        ".godot", ".cfg", ".ini", ".gdextension"
    };

    private static readonly HashSet<string> IniSemicolonExtensions = new(StringComparer.OrdinalIgnoreCase) {
        ".godot", ".ini", ".cfg", ".gdextension"
    };

    private static readonly HashSet<string> CStyleExtensions = new(StringComparer.OrdinalIgnoreCase) {
        ".cs", ".js", ".mjs", ".ts", ".tsx", ".jsx", ".java", ".go", ".rs",
        ".cpp", ".c", ".h", ".hpp", ".cc", ".gdshader", ".shader", ".cginc",
        ".css", ".scss", ".less", ".kt", ".swift", ".fs"
    };

    private static readonly HashSet<string> MarkupExtensions = new(StringComparer.OrdinalIgnoreCase) {
        ".xml", ".xaml", ".html", ".htm", ".csproj", ".props", ".targets",
        ".svg", ".vue", ".svelte", ".md"
    };

    private static readonly HashSet<string> RegexSupportingJsExtensions = new(StringComparer.OrdinalIgnoreCase) {
        ".js", ".mjs", ".ts", ".tsx", ".jsx"
    };

    private static readonly HashSet<string> JsRegexPrevKeywords = new(StringComparer.Ordinal) {
        "return", "throw", "case", "typeof", "void", "delete",
        "in", "instanceof", "new", "yield", "await", "export", "default"
    };

    public static string Strip(string content, string filePath) {
        if (string.IsNullOrEmpty(content)) return content;

        string normalized = content.Replace("\r\n", "\n").Replace('\r', '\n');
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        string fileName = Path.GetFileName(filePath).ToLowerInvariant();

        CommentFamily family = Classify(ext, fileName);
        if (family == CommentFamily.None) {
            return content;
        }

        return family switch {
            CommentFamily.Hash => StripHashFamily(normalized, ext),
            CommentFamily.CStyle => StripCStyleFamily(normalized, ext),
            CommentFamily.Markup => StripMarkupFamily(normalized, ext),
            CommentFamily.Sql => StripSqlFamily(normalized),
            _ => content
        };
    }

    private static CommentFamily Classify(string ext, string fileName) {
        if (HashExtensions.Contains(ext) || fileName == "requirements.txt") return CommentFamily.Hash;
        if (CStyleExtensions.Contains(ext)) return CommentFamily.CStyle;
        if (MarkupExtensions.Contains(ext)) return CommentFamily.Markup;
        if (ext == ".sql") return CommentFamily.Sql;
        return CommentFamily.None;
    }

    private static string StripHashFamily(string text, string ext) {
        bool isPython = ext == ".py";
        bool isYaml = ext == ".yaml" || ext == ".yml";
        bool allowSemicolon = IniSemicolonExtensions.Contains(ext);

        int len = text.Length;
        var outLines = new List<StringBuilder> { new() };
        var touchedByComment = new List<bool> { false };

        int i = 0;
        // Preserve shebang on line 1
        if (text.StartsWith("#!", StringComparison.Ordinal)) {
            while (i < len && text[i] != '\n') {
                outLines[^1].Append(text[i++]);
            }
            if (i < len && text[i] == '\n') {
                outLines.Add(new StringBuilder());
                touchedByComment.Add(false);
                i++;
            }
        }

        int bracketDepth = 0;
        bool atLineStart = true;

        while (i < len) {
            char c = text[i];

            if (c == '\n') {
                outLines.Add(new StringBuilder());
                touchedByComment.Add(false);
                atLineStart = true;
                i++;
                continue;
            }

            if (c == ' ' || c == '\t') {
                outLines[^1].Append(c);
                i++;
                continue;
            }

            // Check optional Python/GDScript string prefix (r, f, b, u, rf, fr, rb, br) before quote
            if (TryGetStringStart(text, i, out int quoteStart, out int quoteLen, out char quoteChar)) {
                // Python docstring check: atLineStart && bracketDepth == 0 && triple quote
                if (isPython && atLineStart && bracketDepth == 0 && quoteLen == 3) {
                    int contentPos = quoteStart + 3;
                    if (TryFindTripleQuoteEnd(text, contentPos, quoteChar, out int closeEnd)) {
                        int afterClose = SkipHorizontalSpace(text, closeEnd);
                        bool isTrailingComment = afterClose < len && text[afterClose] == '#';
                        int lineEnd = afterClose;
                        if (isTrailingComment) {
                            while (lineEnd < len && text[lineEnd] != '\n') lineEnd++;
                        }
                        else {
                            // Verify nothing else except horizontal whitespace until \n or EOF
                            int probe = afterClose;
                            while (probe < len && (text[probe] == ' ' || text[probe] == '\t')) probe++;
                            lineEnd = probe;
                        }

                        if (lineEnd >= len || text[lineEnd] == '\n') {
                            // Remove leading whitespace on the opening line and consume the entire docstring
                            outLines[^1].Clear();
                            touchedByComment[^1] = true;

                            // Advance across the docstring without appending to output; create empty placeholder lines
                            // marked as touchedByComment so multi-line docstrings leave zero empty-line scars.
                            for (int k = i; k < lineEnd; k++) {
                                if (text[k] == '\n') {
                                    outLines.Add(new StringBuilder());
                                    touchedByComment.Add(true);
                                }
                            }

                            i = lineEnd;
                            atLineStart = false;
                            continue;
                        }
                    }
                }

                // Normal string literal (single-quoted or triple-quoted)
                int stringEnd = quoteLen == 3
                    ? FindTripleQuoteEndOrEof(text, quoteStart + 3, quoteChar)
                    : FindSingleQuoteEnd(text, quoteStart + 1, quoteChar, allowEscapedNewline: true);

                for (int k = i; k < stringEnd; k++) {
                    if (text[k] == '\n') {
                        outLines.Add(new StringBuilder());
                        touchedByComment.Add(false);
                    }
                    else {
                        outLines[^1].Append(text[k]);
                    }
                }

                i = stringEnd;
                atLineStart = false;
                continue;
            }

            // Comment check
            bool startsHashComment = c == '#' && (!isYaml || i == 0 || text[i - 1] == '\n' || text[i - 1] == ' ' || text[i - 1] == '\t');
            bool startsSemiComment = allowSemicolon && c == ';';
            if (startsHashComment || startsSemiComment) {
                touchedByComment[^1] = true;
                while (i < len && text[i] != '\n') i++;
                continue;
            }

            if (c == '(' || c == '[' || c == '{') bracketDepth++;
            else if (c == ')' || c == ']' || c == '}') {
                if (bracketDepth > 0) bracketDepth--;
            }

            outLines[^1].Append(c);
            atLineStart = false;
            i++;
        }

        return FinalizeLines(outLines, touchedByComment);
    }

    private static string StripCStyleFamily(string text, string ext) {
        bool isCSharp = ext == ".cs";
        bool isRust = ext == ".rs";
        bool isGo = ext == ".go";
        bool isKotlin = ext == ".kt";
        bool supportsBacktick = ext is ".js" or ".mjs" or ".ts" or ".tsx" or ".jsx" or ".go";
        bool supportsRegexLiteral = RegexSupportingJsExtensions.Contains(ext);

        int len = text.Length;
        var outLines = new List<StringBuilder> { new() };
        var touchedByComment = new List<bool> { false };

        int i = 0;
        while (i < len) {
            char c = text[i];

            if (c == '\n') {
                outLines.Add(new StringBuilder());
                touchedByComment.Add(false);
                i++;
                continue;
            }

            // C# verbatim string @"..." or $@"..." or @$"..."
            if (isCSharp && TryMatchCSharpVerbatimPrefix(text, i, out int verbQuoteIdx)) {
                for (int k = i; k <= verbQuoteIdx; k++) outLines[^1].Append(text[k]);
                i = verbQuoteIdx + 1;
                while (i < len) {
                    char sc = text[i];
                    if (sc == '\n') {
                        outLines.Add(new StringBuilder());
                        touchedByComment.Add(false);
                        i++;
                        continue;
                    }
                    outLines[^1].Append(sc);
                    if (sc == '"') {
                        if (i + 1 < len && text[i + 1] == '"') {
                            outLines[^1].Append('"');
                            i += 2;
                            continue;
                        }
                        i++;
                        break;
                    }
                    i++;
                }
                continue;
            }

            // C# raw string literal """...""" (or more quotes, optionally preceded by $+) or Kotlin """..."""
            if ((isCSharp || isKotlin) && TryMatchRawTripleQuote(text, i, isCSharp, out int rawQuoteStart, out int rawQuoteCount)) {
                int headerEnd = rawQuoteStart + rawQuoteCount;
                for (int k = i; k < headerEnd; k++) outLines[^1].Append(text[k]);
                i = headerEnd;
                while (i < len) {
                    char sc = text[i];
                    if (sc == '\n') {
                        outLines.Add(new StringBuilder());
                        touchedByComment.Add(false);
                        i++;
                        continue;
                    }
                    if (sc == '"' && CountConsecutive(text, i, '"') >= rawQuoteCount) {
                        for (int q = 0; q < rawQuoteCount; q++) outLines[^1].Append('"');
                        i += rawQuoteCount;
                        break;
                    }
                    outLines[^1].Append(sc);
                    i++;
                }
                continue;
            }

            // Line comment //
            if (c == '/' && i + 1 < len && text[i + 1] == '/') {
                touchedByComment[^1] = true;
                while (i < len && text[i] != '\n') i++;
                continue;
            }

            // Block comment /* ... */
            if (c == '/' && i + 1 < len && text[i + 1] == '*') {
                touchedByComment[^1] = true;
                bool spannedNewline = false;
                i += 2;
                while (i < len) {
                    if (text[i] == '*' && i + 1 < len && text[i + 1] == '/') {
                        i += 2;
                        break;
                    }
                    if (text[i] == '\n') {
                        spannedNewline = true;
                        outLines.Add(new StringBuilder());
                        touchedByComment.Add(true);
                    }
                    i++;
                }
                if (!spannedNewline && outLines[^1].Length > 0 && i < len && text[i] != '\n' && text[i] != ' ' && text[i] != '\t') {
                    // Preserve token separation when an inline /* ... */ sat between two tokens without spaces
                    char prevOut = outLines[^1][^1];
                    if (char.IsLetterOrDigit(prevOut) || prevOut == '_') {
                        outLines[^1].Append(' ');
                    }
                }
                continue;
            }

            // Standard double-quoted string "..."
            if (c == '"') {
                int end = FindSingleQuoteEnd(text, i + 1, '"', allowEscapedNewline: true);
                for (int k = i; k < end; k++) {
                    if (text[k] == '\n') {
                        outLines.Add(new StringBuilder());
                        touchedByComment.Add(false);
                    }
                    else {
                        outLines[^1].Append(text[k]);
                    }
                }
                i = end;
                continue;
            }

            // Backtick literal (JS/TS template literal or Go raw string)
            if (supportsBacktick && c == '`') {
                outLines[^1].Append('`');
                i++;
                while (i < len) {
                    char sc = text[i];
                    if (sc == '\n') {
                        outLines.Add(new StringBuilder());
                        touchedByComment.Add(false);
                        i++;
                        continue;
                    }
                    outLines[^1].Append(sc);
                    if (!isGo && sc == '\\' && i + 1 < len) {
                        i++;
                        if (text[i] == '\n') {
                            outLines.Add(new StringBuilder());
                            touchedByComment.Add(false);
                        }
                        else {
                            outLines[^1].Append(text[i]);
                        }
                        i++;
                        continue;
                    }
                    if (sc == '`') {
                        i++;
                        break;
                    }
                    i++;
                }
                continue;
            }

            // Single-quoted literal / char literal (with Rust lifetime guard)
            if (c == '\'') {
                if (!isRust || IsValidRustCharLiteral(text, i, out _)) {
                    int end = FindSingleQuoteEnd(text, i + 1, '\'', allowEscapedNewline: true);
                    for (int k = i; k < end; k++) {
                        if (text[k] == '\n') {
                            outLines.Add(new StringBuilder());
                            touchedByComment.Add(false);
                        }
                        else {
                            outLines[^1].Append(text[k]);
                        }
                    }
                    i = end;
                    continue;
                }
            }

            // JS/TS regex literal guard so /https?:\/\// is not corrupted
            if (supportsRegexLiteral && c == '/' && IsJsRegexStart(text, i)) {
                int end = FindJsRegexEnd(text, i + 1);
                for (int k = i; k < end; k++) outLines[^1].Append(text[k]);
                i = end;
                continue;
            }

            outLines[^1].Append(c);
            i++;
        }

        return FinalizeLines(outLines, touchedByComment);
    }

    private static string StripMarkupFamily(string text, string ext) {
        bool isMarkdown = ext == ".md";
        int len = text.Length;
        var outLines = new List<StringBuilder> { new() };
        var touchedByComment = new List<bool> { false };

        if (isMarkdown) {
            bool inFence = false;
            char fenceChar = '\0';
            int fenceLen = 0;

            string[] lines = text.Split('\n');
            outLines.Clear();
            touchedByComment.Clear();

            bool inHtmlComment = false;
            for (int lineIdx = 0; lineIdx < lines.Length; lineIdx++) {
                string line = lines[lineIdx];
                var sb = new StringBuilder(line.Length);
                bool touched = false;

                if (!inHtmlComment && TryMatchMarkdownFence(line, out char fChar, out int fLen)) {
                    if (!inFence) {
                        inFence = true;
                        fenceChar = fChar;
                        fenceLen = fLen;
                    }
                    else if (fChar == fenceChar && fLen >= fenceLen) {
                        inFence = false;
                    }
                    sb.Append(line);
                    outLines.Add(sb);
                    touchedByComment.Add(false);
                    continue;
                }

                if (inFence) {
                    sb.Append(line);
                    outLines.Add(sb);
                    touchedByComment.Add(false);
                    continue;
                }

                int p = 0;
                int lineLen = line.Length;
                while (p < lineLen) {
                    if (inHtmlComment) {
                        touched = true;
                        int closeIdx = line.IndexOf("-->", p, StringComparison.Ordinal);
                        if (closeIdx >= 0) {
                            inHtmlComment = false;
                            p = closeIdx + 3;
                        }
                        else {
                            p = lineLen;
                        }
                        continue;
                    }

                    // Inline code span `...`
                    if (line[p] == '`') {
                        int tickLen = CountConsecutive(line, p, '`');
                        int closeTick = FindClosingBackticks(line, p + tickLen, tickLen);
                        if (closeTick >= 0) {
                            sb.Append(line, p, closeTick - p);
                            p = closeTick;
                            continue;
                        }
                    }

                    if (p + 3 < lineLen && line[p] == '<' && line[p + 1] == '!' && line[p + 2] == '-' && line[p + 3] == '-') {
                        touched = true;
                        int closeIdx = line.IndexOf("-->", p + 4, StringComparison.Ordinal);
                        if (closeIdx >= 0) {
                            p = closeIdx + 3;
                        }
                        else {
                            inHtmlComment = true;
                            p = lineLen;
                        }
                        continue;
                    }

                    sb.Append(line[p++]);
                }

                outLines.Add(sb);
                touchedByComment.Add(touched);
            }

            return FinalizeLines(outLines, touchedByComment);
        }

        // XML / XAML / HTML / Vue / Svelte
        int i = 0;
        bool inTag = false;
        while (i < len) {
            char c = text[i];

            if (c == '\n') {
                outLines.Add(new StringBuilder());
                touchedByComment.Add(false);
                i++;
                continue;
            }

            if (!inTag) {
                // HTML/XML comment <!-- ... -->
                if (i + 3 < len && c == '<' && text[i + 1] == '!' && text[i + 2] == '-' && text[i + 3] == '-') {
                    touchedByComment[^1] = true;
                    i += 4;
                    while (i < len) {
                        if (i + 2 < len && text[i] == '-' && text[i + 1] == '-' && text[i + 2] == '>') {
                            i += 3;
                            break;
                        }
                        if (text[i] == '\n') {
                            outLines.Add(new StringBuilder());
                            touchedByComment.Add(true);
                        }
                        i++;
                    }
                    continue;
                }

                // CDATA section <![CDATA[ ... ]]>
                if (i + 8 < len && text.AsSpan(i, 9).SequenceEqual("<![CDATA[")) {
                    int endCdata = text.IndexOf("]]>", i + 9, StringComparison.Ordinal);
                    int stop = endCdata >= 0 ? endCdata + 3 : len;
                    for (int k = i; k < stop; k++) {
                        if (text[k] == '\n') {
                            outLines.Add(new StringBuilder());
                            touchedByComment.Add(false);
                        }
                        else {
                            outLines[^1].Append(text[k]);
                        }
                    }
                    i = stop;
                    continue;
                }

                if (c == '<') {
                    inTag = true;
                }

                outLines[^1].Append(c);
                i++;
            }
            else {
                // Inside <tag ...>, protect "..." and '...' attribute values
                if (c == '"' || c == '\'') {
                    char q = c;
                    outLines[^1].Append(q);
                    i++;
                    while (i < len) {
                        char sc = text[i];
                        if (sc == '\n') {
                            outLines.Add(new StringBuilder());
                            touchedByComment.Add(false);
                            i++;
                            continue;
                        }
                        outLines[^1].Append(sc);
                        i++;
                        if (sc == q) break;
                    }
                    continue;
                }

                if (c == '>') {
                    inTag = false;
                }

                outLines[^1].Append(c);
                i++;
            }
        }

        return FinalizeLines(outLines, touchedByComment);
    }

    private static string StripSqlFamily(string text) {
        int len = text.Length;
        var outLines = new List<StringBuilder> { new() };
        var touchedByComment = new List<bool> { false };

        int i = 0;
        while (i < len) {
            char c = text[i];

            if (c == '\n') {
                outLines.Add(new StringBuilder());
                touchedByComment.Add(false);
                i++;
                continue;
            }

            if (c == '\'' || c == '"') {
                char q = c;
                outLines[^1].Append(q);
                i++;
                while (i < len) {
                    char sc = text[i];
                    if (sc == '\n') {
                        outLines.Add(new StringBuilder());
                        touchedByComment.Add(false);
                        i++;
                        continue;
                    }
                    outLines[^1].Append(sc);
                    if (sc == q) {
                        if (i + 1 < len && text[i + 1] == q) {
                            outLines[^1].Append(q);
                            i += 2;
                            continue;
                        }
                        i++;
                        break;
                    }
                    if (sc == '\\' && i + 1 < len) {
                        i++;
                        outLines[^1].Append(text[i]);
                    }
                    i++;
                }
                continue;
            }

            if (c == '-' && i + 1 < len && text[i + 1] == '-') {
                touchedByComment[^1] = true;
                while (i < len && text[i] != '\n') i++;
                continue;
            }

            if (c == '/' && i + 1 < len && text[i + 1] == '*') {
                touchedByComment[^1] = true;
                i += 2;
                while (i < len) {
                    if (text[i] == '*' && i + 1 < len && text[i + 1] == '/') {
                        i += 2;
                        break;
                    }
                    if (text[i] == '\n') {
                        outLines.Add(new StringBuilder());
                        touchedByComment.Add(true);
                    }
                    i++;
                }
                continue;
            }

            outLines[^1].Append(c);
            i++;
        }

        return FinalizeLines(outLines, touchedByComment);
    }

    private static string FinalizeLines(List<StringBuilder> outLines, List<bool> touchedByComment) {
        var result = new List<string>(outLines.Count);
        for (int idx = 0; idx < outLines.Count; idx++) {
            string line = outLines[idx].ToString().TrimEnd(' ', '\t');
            if (touchedByComment[idx] && line.Length == 0) {
                continue;
            }
            result.Add(line);
        }

        while (result.Count > 0 && result[^1].Length == 0) {
            result.RemoveAt(result.Count - 1);
        }

        return string.Join("\n", result);
    }

    private static bool TryGetStringStart(string text, int index, out int quoteStart, out int quoteLen, out char quoteChar) {
        quoteStart = index;
        quoteLen = 1;
        quoteChar = '\0';
        int len = text.Length;

        int pos = index;
        // Up to 2 prefix chars (r, f, b, u) if not part of an identifier
        if (pos < len && IsHashStringPrefixChar(text[pos])) {
            bool prevIsIdent = pos > 0 && (char.IsLetterOrDigit(text[pos - 1]) || text[pos - 1] == '_');
            if (!prevIsIdent) {
                if (pos + 1 < len && (text[pos + 1] == '"' || text[pos + 1] == '\'')) {
                    pos++;
                }
                else if (pos + 2 < len && IsHashStringPrefixChar(text[pos + 1]) && (text[pos + 2] == '"' || text[pos + 2] == '\'')) {
                    pos += 2;
                }
            }
        }

        if (pos >= len || (text[pos] != '"' && text[pos] != '\'')) {
            return false;
        }

        quoteStart = pos;
        quoteChar = text[pos];
        quoteLen = (pos + 2 < len && text[pos + 1] == quoteChar && text[pos + 2] == quoteChar) ? 3 : 1;
        return true;
    }

    private static bool IsHashStringPrefixChar(char c) =>
        c is 'r' or 'R' or 'f' or 'F' or 'b' or 'B' or 'u' or 'U';

    private static bool TryFindTripleQuoteEnd(string text, int start, char q, out int endIndex) {
        int len = text.Length;
        int i = start;
        while (i < len) {
            if (text[i] == '\\' && i + 1 < len) {
                i += 2;
                continue;
            }
            if (text[i] == q && i + 2 < len && text[i + 1] == q && text[i + 2] == q) {
                endIndex = i + 3;
                return true;
            }
            i++;
        }
        endIndex = len;
        return false;
    }

    private static int FindTripleQuoteEndOrEof(string text, int start, char q) {
        TryFindTripleQuoteEnd(text, start, q, out int end);
        return end;
    }

    private static int FindSingleQuoteEnd(string text, int start, char q, bool allowEscapedNewline) {
        int len = text.Length;
        int i = start;
        while (i < len) {
            char c = text[i];
            if (c == '\\' && i + 1 < len) {
                if (allowEscapedNewline || text[i + 1] != '\n') {
                    i += 2;
                    continue;
                }
            }
            if (c == '\n') {
                return i;
            }
            if (c == q) {
                return i + 1;
            }
            i++;
        }
        return len;
    }

    private static int SkipHorizontalSpace(string text, int pos) {
        while (pos < text.Length && (text[pos] == ' ' || text[pos] == '\t')) pos++;
        return pos;
    }

    private static bool TryMatchCSharpVerbatimPrefix(string text, int index, out int quoteIdx) {
        int len = text.Length;
        if (index + 1 < len && text[index] == '@' && text[index + 1] == '"') {
            quoteIdx = index + 1;
            return true;
        }
        if (index + 2 < len && ((text[index] == '$' && text[index + 1] == '@') || (text[index] == '@' && text[index + 1] == '$')) && text[index + 2] == '"') {
            quoteIdx = index + 2;
            return true;
        }
        quoteIdx = -1;
        return false;
    }

    private static bool TryMatchRawTripleQuote(string text, int index, bool allowDollarPrefix, out int quoteStart, out int quoteCount) {
        int len = text.Length;
        int pos = index;
        if (allowDollarPrefix) {
            while (pos < len && text[pos] == '$') pos++;
        }
        if (pos < len && text[pos] == '"') {
            int count = CountConsecutive(text, pos, '"');
            if (count >= 3) {
                quoteStart = pos;
                quoteCount = count;
                return true;
            }
        }
        quoteStart = -1;
        quoteCount = 0;
        return false;
    }

    private static int CountConsecutive(string text, int index, char ch) {
        int count = 0;
        while (index + count < text.Length && text[index + count] == ch) count++;
        return count;
    }

    private static bool IsValidRustCharLiteral(string text, int quoteIndex, out int endIndex) {
        int len = text.Length;
        int limit = Math.Min(len, quoteIndex + 14);
        int i = quoteIndex + 1;
        while (i < limit) {
            char c = text[i];
            if (c == '\n') break;
            if (c == '\\' && i + 1 < limit) {
                i += 2;
                continue;
            }
            if (c == '\'' && i > quoteIndex + 1) {
                endIndex = i + 1;
                return true;
            }
            i++;
        }
        endIndex = -1;
        return false;
    }

    private static bool IsJsRegexStart(string text, int slashIndex) {
        if (slashIndex + 1 < text.Length && (text[slashIndex + 1] == '/' || text[slashIndex + 1] == '*')) {
            return false;
        }

        int p = slashIndex - 1;
        while (p >= 0 && (text[p] == ' ' || text[p] == '\t')) p--;
        if (p < 0 || text[p] == '\n') return true;

        char prev = text[p];
        if (prev is '(' or '[' or '{' or ',' or ';' or ':' or '=' or '!' or '&' or '|' or '?' or '+' or '-' or '*' or '%' or '^' or '~' or '<' or '>') {
            return true;
        }

        if (char.IsLetter(prev) || prev == '_') {
            int start = p;
            while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_')) start--;
            string word = text.Substring(start, p - start + 1);
            return JsRegexPrevKeywords.Contains(word);
        }

        return false;
    }

    private static int FindJsRegexEnd(string text, int start) {
        int len = text.Length;
        bool inClass = false;
        int i = start;
        while (i < len) {
            char c = text[i];
            if (c == '\n') return i;
            if (c == '\\' && i + 1 < len) {
                i += 2;
                continue;
            }
            if (c == '[') inClass = true;
            else if (c == ']' && inClass) inClass = false;
            else if (c == '/' && !inClass) {
                return i + 1;
            }
            i++;
        }
        return len;
    }

    private static bool TryMatchMarkdownFence(string line, out char fenceChar, out int fenceLen) {
        fenceChar = '\0';
        fenceLen = 0;

        int i = 0;
        while (i < line.Length && i < 3 && line[i] == ' ') i++;
        if (i >= line.Length) return false;

        char ch = line[i];
        if (ch != '`' && ch != '~') return false;

        int count = CountConsecutive(line, i, ch);
        if (count < 3) return false;

        fenceChar = ch;
        fenceLen = count;
        return true;
    }

    private static int FindClosingBackticks(string line, int start, int tickLen) {
        int i = start;
        while (i < line.Length) {
            if (line[i] == '`') {
                int count = CountConsecutive(line, i, '`');
                if (count == tickLen) return i + count;
                i += count;
                continue;
            }
            i++;
        }
        return -1;
    }
}