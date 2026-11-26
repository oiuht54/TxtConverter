using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TxtConverter.Core.Logic.Processing.Compressors;

public static class GodotProjectCompressor {
    private static readonly Regex PhysicalKeycodeRegex = new(@"""physical_keycode""\s*:\s*(-?\d+)", RegexOptions.Compiled);
    private static readonly Regex KeycodeRegex = new(@"""keycode""\s*:\s*(-?\d+)", RegexOptions.Compiled);
    private static readonly Regex ButtonIndexRegex = new(@"""button_index""\s*:\s*(-?\d+)", RegexOptions.Compiled);
    private static readonly Regex CtrlPressedRegex = new(@"""ctrl_pressed""\s*:\s*true", RegexOptions.Compiled);
    private static readonly Regex AltPressedRegex = new(@"""alt_pressed""\s*:\s*true", RegexOptions.Compiled);
    private static readonly Regex ShiftPressedRegex = new(@"""shift_pressed""\s*:\s*true", RegexOptions.Compiled);
    private static readonly Regex MetaPressedRegex = new(@"""meta_pressed""\s*:\s*true", RegexOptions.Compiled);

    public static string Compact(string content, bool compactWhitespace, bool stripComments) {
        if (string.IsNullOrEmpty(content)) return content;

        string normalized = content.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        var outLines = new List<string>(lines.Length);

        for (int i = 0; i < lines.Length; i++) {
            string trimmed = lines[i].Trim();
            if (trimmed.Length == 0) {
                if (!compactWhitespace) outLines.Add(string.Empty);
                continue;
            }

            if (trimmed.StartsWith(';') || trimmed.StartsWith('#')) {
                if (!stripComments) outLines.Add(lines[i].TrimEnd(' ', '\t'));
                continue;
            }

            if (trimmed.StartsWith('[') && trimmed.EndsWith(']')) {
                outLines.Add(trimmed);
                continue;
            }

            int eqIdx = trimmed.IndexOf('=');
            if (eqIdx > 0) {
                string key = trimmed[..eqIdx].Trim();
                var valSb = new StringBuilder(trimmed[(eqIdx + 1)..].TrimStart());
                ScanDelimiters(valSb.ToString(), out bool inString, out int parenDepth, out int bracketDepth, out int braceDepth);

                while ((inString || parenDepth > 0 || bracketDepth > 0 || braceDepth > 0) && i + 1 < lines.Length) {
                    i++;
                    valSb.Append('\n').Append(lines[i]);
                    ScanDelimiters(valSb.ToString(), out inString, out parenDepth, out bracketDepth, out braceDepth);
                }

                string rawVal = valSb.ToString().Trim();
                string compactedVal = CompactValue(rawVal, compactWhitespace);
                outLines.Add($"{key}={compactedVal}");
                continue;
            }

            outLines.Add(compactWhitespace ? trimmed : lines[i].TrimEnd(' ', '\t'));
        }

        return string.Join("\n", outLines).Trim();
    }

    private static string CompactValue(string value, bool compactWhitespace) {
        string replaced = ReplaceInputObjects(value);
        if (!compactWhitespace && replaced == value) {
            return value;
        }

        // Collapse multiline dictionary/array values like { "deadzone": 0.2, "events": [ ... ] }
        if (replaced.Contains("Object(") ||
            replaced.Contains("Key(") ||
            replaced.Contains("MouseBtn(") ||
            replaced.Contains("JoyBtn(") ||
            replaced.Contains('\n')) {
            return CollapseConfigDictionary(replaced);
        }

        return replaced;
    }

    private static string ReplaceInputObjects(string value) {
        if (!value.Contains("Object(", StringComparison.Ordinal)) return value;

        var sb = new StringBuilder(value.Length);
        int i = 0;
        int len = value.Length;
        bool inString = false;

        while (i < len) {
            char c = value[i];
            if (inString) {
                sb.Append(c);
                if (c == '\\' && i + 1 < len) {
                    i++;
                    sb.Append(value[i]);
                }
                else if (c == '"') {
                    inString = false;
                }
                i++;
                continue;
            }

            if (c == '"') {
                inString = true;
                sb.Append(c);
                i++;
                continue;
            }

            if (c == 'O' && value.AsSpan(i).StartsWith("Object(", StringComparison.Ordinal)) {
                int openParen = i + "Object".Length;
                int closeParen = FindMatchingParen(value, openParen);
                if (closeParen > openParen) {
                    string inside = value.Substring(openParen + 1, closeParen - openParen - 1);
                    if (TryCompactInputEvent(inside, out string compactEvent)) {
                        sb.Append(compactEvent);
                        i = closeParen + 1;
                        continue;
                    }
                }
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    private static bool TryCompactInputEvent(string inside, out string compactEvent) {
        int commaIdx = inside.IndexOf(',');
        string typeName = (commaIdx >= 0 ? inside[..commaIdx] : inside).Trim();
        string body = commaIdx >= 0 ? inside[(commaIdx + 1)..] : string.Empty;
        string modPrefix = BuildModifierPrefix(body);

        if (typeName == "InputEventKey") {
            long phys = ExtractLong(PhysicalKeycodeRegex, body);
            long key = ExtractLong(KeycodeRegex, body);
            long effective = phys != 0 ? phys : key;
            string label = FormatKeyLabel(effective);
            compactEvent = $"Key({modPrefix}{label})";
            return true;
        }

        if (typeName == "InputEventMouseButton") {
            long btn = ExtractLong(ButtonIndexRegex, body);
            compactEvent = $"MouseBtn({modPrefix}{btn.ToString(CultureInfo.InvariantCulture)})";
            return true;
        }

        if (typeName == "InputEventJoypadButton") {
            long btn = ExtractLong(ButtonIndexRegex, body);
            compactEvent = $"JoyBtn({modPrefix}{btn.ToString(CultureInfo.InvariantCulture)})";
            return true;
        }

        compactEvent = string.Empty;
        return false;
    }

    private static string BuildModifierPrefix(string body) {
        var mods = new List<string>(4);
        if (CtrlPressedRegex.IsMatch(body)) mods.Add("Ctrl");
        if (AltPressedRegex.IsMatch(body)) mods.Add("Alt");
        if (ShiftPressedRegex.IsMatch(body)) mods.Add("Shift");
        if (MetaPressedRegex.IsMatch(body)) mods.Add("Meta");
        return mods.Count == 0 ? string.Empty : string.Join("+", mods) + "+";
    }

    private static long ExtractLong(Regex regex, string body) {
        Match m = regex.Match(body);
        if (m.Success && long.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long val)) {
            return val;
        }
        return 0;
    }

    private static string FormatKeyLabel(long code) {
        if (code is >= 65 and <= 90) return $"{code}/{(char)code}";
        if (code is >= 48 and <= 57) return $"{code}/{(char)code}";
        return code switch {
            32 => "32/Space",
            4194305 => "Esc",
            4194306 => "Tab",
            4194308 => "Backspace",
            4194309 => "Enter",
            4194311 => "Insert",
            4194312 => "Delete",
            4194317 => "Home",
            4194318 => "End",
            4194319 => "Left",
            4194320 => "Up",
            4194321 => "Right",
            4194322 => "Down",
            4194323 => "PageUp",
            4194324 => "PageDown",
            4194325 => "Shift",
            4194326 => "Ctrl",
            4194327 => "Meta",
            4194328 => "Alt",
            >= 4194332 and <= 4194343 => $"F{code - 4194332 + 1}",
            _ => code.ToString(CultureInfo.InvariantCulture)
        };
    }

    private static string CollapseConfigDictionary(string text) {
        // Normalize quoted JSON-like dict keys such as "deadzone": 0.2 -> deadzone:0.2
        // and collapse whitespace across lines outside strings.
        var sb = new StringBuilder(text.Length);
        int i = 0;
        int len = text.Length;
        bool pendingSpace = false;

        while (i < len) {
            char c = text[i];
            if (c == ' ' || c == '\t' || c == '\n' || c == '\r') {
                if (sb.Length > 0) {
                    char prev = sb[^1];
                    if (prev != '{' && prev != '[' && prev != '(' && prev != ':') {
                        pendingSpace = true;
                    }
                }
                i++;
                continue;
            }

            if (c == '"') {
                int end = FindQuotedEnd(text, i + 1);
                int after = end;
                while (after < len && (text[after] == ' ' || text[after] == '\t' || text[after] == '\n')) after++;
                bool isDictKey = after < len && text[after] == ':';

                if (pendingSpace) {
                    if (sb.Length > 0 && sb[^1] == ',') sb.Append(' ');
                    pendingSpace = false;
                }

                if (isDictKey && end - i >= 2) {
                    // Unquote simple alphanumeric/underscore keys: "deadzone": -> deadzone:
                    string keyText = text.Substring(i + 1, end - i - 2);
                    if (IsSimpleIdentifier(keyText)) {
                        sb.Append(keyText);
                        i = end;
                        continue;
                    }
                }

                sb.Append(text, i, end - i);
                i = end;
                continue;
            }

            if (c == ':' || c == ',' || c == '}' || c == ']' || c == ')') {
                pendingSpace = false;
                sb.Append(c);
                i++;
                continue;
            }

            if (pendingSpace) {
                if (sb.Length > 0 && sb[^1] == ',') sb.Append(' ');
                else if (sb.Length > 0 && (char.IsLetterOrDigit(sb[^1]) || sb[^1] == '_') && (char.IsLetterOrDigit(c) || c == '_')) sb.Append(' ');
                pendingSpace = false;
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    private static bool IsSimpleIdentifier(string s) {
        if (string.IsNullOrEmpty(s)) return false;
        foreach (char c in s) {
            if (!char.IsLetterOrDigit(c) && c != '_') return false;
        }
        return true;
    }

    private static int FindQuotedEnd(string text, int start) {
        int i = start;
        int len = text.Length;
        while (i < len) {
            if (text[i] == '\\' && i + 1 < len) {
                i += 2;
                continue;
            }
            if (text[i] == '"') return i + 1;
            i++;
        }
        return len;
    }

    private static int FindMatchingParen(string text, int openParenIndex) {
        int depth = 0;
        bool inString = false;
        for (int i = openParenIndex; i < text.Length; i++) {
            char c = text[i];
            if (inString) {
                if (c == '\\' && i + 1 < text.Length) {
                    i++;
                    continue;
                }
                if (c == '"') inString = false;
                continue;
            }
            if (c == '"') {
                inString = true;
            }
            else if (c == '(') {
                depth++;
            }
            else if (c == ')') {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private static void ScanDelimiters(string text, out bool inString, out int parenDepth, out int bracketDepth, out int braceDepth) {
        inString = false;
        parenDepth = 0;
        bracketDepth = 0;
        braceDepth = 0;
        for (int i = 0; i < text.Length; i++) {
            char c = text[i];
            if (inString) {
                if (c == '\\' && i + 1 < text.Length) {
                    i++;
                    continue;
                }
                if (c == '"') inString = false;
                continue;
            }
            if (c == '"') inString = true;
            else if (c == '(') parenDepth++;
            else if (c == ')' && parenDepth > 0) parenDepth--;
            else if (c == '[') bracketDepth++;
            else if (c == ']' && bracketDepth > 0) bracketDepth--;
            else if (c == '{') braceDepth++;
            else if (c == '}' && braceDepth > 0) braceDepth--;
        }
    }
}