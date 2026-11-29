using System;
using System.Globalization;
using System.Threading;
using Microsoft.ML.Tokenizers;
using TxtConverter.Core.Models;

namespace TxtConverter.Core.Logic.Tokens;

/// <summary>
/// Thread-safe offline token counter backed by the Tiktoken o200k_base BPE vocabulary,
/// with calibrated estimators for Google Gemini and Anthropic Claude tokenizers.
/// </summary>
public static class TokenCounter {
    private static readonly Lazy<TiktokenTokenizer> Tokenizer = new(
        () => TiktokenTokenizer.CreateForEncoding("o200k_base"),
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// Initializes the underlying tokenizer singleton off the caller's critical UI path.
    /// </summary>
    public static void WarmUp() {
        _ = Tokenizer.Value;
    }

    /// <summary>
    /// Counts o200k_base tokens in the given string without allocating token lists.
    /// </summary>
    public static int CountTokens(string? text) {
        return CountTokens(text, TokenizerProfile.OpenAiO200k);
    }

    /// <summary>
    /// Counts o200k_base tokens in the given character span.
    /// </summary>
    public static int CountTokens(ReadOnlySpan<char> text) {
        return CountTokens(text, TokenizerProfile.OpenAiO200k);
    }

    /// <summary>
    /// Counts tokens in the given string according to the specified tokenizer profile.
    /// </summary>
    public static int CountTokens(string? text, TokenizerProfile profile) {
        if (string.IsNullOrEmpty(text)) {
            return 0;
        }
        return CountTokens(text.AsSpan(), profile);
    }

    /// <summary>
    /// Counts tokens in the given character span according to the specified tokenizer profile.
    /// </summary>
    public static int CountTokens(ReadOnlySpan<char> text, TokenizerProfile profile) {
        if (text.IsEmpty) {
            return 0;
        }

        int o200k = Tokenizer.Value.CountTokens(text);
        if (profile == TokenizerProfile.OpenAiO200k || o200k <= 0) {
            return o200k;
        }

        long digitRunsOverflow = 0;
        long codeSymbolCount = 0;
        long nonAsciiCount = 0;

        for (int i = 0; i < text.Length; i++) {
            char c = text[i];
            if (c is >= '0' and <= '9') {
                int runLength = 1;
                while (i + 1 < text.Length && text[i + 1] is >= '0' and <= '9') {
                    i++;
                    runLength++;
                }
                digitRunsOverflow += runLength - ((runLength + 2) / 3);
            }
            else if (c > '\x007F') {
                nonAsciiCount++;
            }
            else if (IsCodeSymbol(c)) {
                codeSymbolCount++;
            }
        }

        double syntaxDensity = (double)codeSymbolCount / text.Length;
        double adjSyntax = Math.Max(0.0, syntaxDensity - 0.04);
        double nonAsciiRatio = (double)nonAsciiCount / text.Length;

        if (profile == TokenizerProfile.GoogleGemini) {
            double mult = 1.03 + Math.Min(0.22, adjSyntax * 0.90) + Math.Min(0.16, nonAsciiRatio * 0.45);
            double raw = o200k * mult + digitRunsOverflow * 0.85;
            long rounded = (long)Math.Round(raw, MidpointRounding.AwayFromZero);
            return (int)Math.Min(int.MaxValue, Math.Max(o200k, rounded));
        }

        if (profile == TokenizerProfile.AnthropicClaude) {
            double mult = 1.07 + Math.Min(0.22, adjSyntax * 1.00) + Math.Min(0.45, nonAsciiRatio * 0.65);
            double raw = o200k * mult;
            long rounded = (long)Math.Round(raw, MidpointRounding.AwayFromZero);
            return (int)Math.Min(int.MaxValue, Math.Max(o200k, rounded));
        }

        return o200k;
    }

    private static bool IsCodeSymbol(char c) => c is
        '{' or '}' or '[' or ']' or '(' or ')' or '<' or '>' or
        '=' or ':' or ';' or ',' or '.' or '/' or '\\' or '|' or
        '&' or '!' or '?' or '+' or '-' or '*' or '%' or '^' or
        '~' or '@' or '#' or '$' or '"' or '\'' or '`';

    /// <summary>
    /// Returns true when the given profile produces a calibrated estimate rather than an exact BPE count.
    /// </summary>
    public static bool IsApproximate(TokenizerProfile profile) => profile != TokenizerProfile.OpenAiO200k;

    /// <summary>
    /// Formats a token count using invariant thousands separators (e.g. 12,450).
    /// </summary>
    public static string FormatExact(long tokens) {
        if (tokens < 0) {
            tokens = 0;
        }
        return tokens.ToString("N0", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Formats a token count with an approximate tilde prefix (~) for calibrated estimator profiles.
    /// </summary>
    public static string FormatCount(long tokens, TokenizerProfile profile) {
        return IsApproximate(profile) ? "~" + FormatExact(tokens) : FormatExact(tokens);
    }

    /// <summary>
    /// Formats a token count compactly for tree badges (e.g. 420, 1.5K, 1M).
    /// </summary>
    public static string FormatCompact(long tokens) {
        if (tokens < 0) {
            tokens = 0;
        }
        if (tokens < 1_000) {
            return tokens.ToString(CultureInfo.InvariantCulture);
        }
        if (tokens < 999_950) {
            return (tokens / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + "K";
        }
        return (tokens / 1_000_000.0).ToString("0.##", CultureInfo.InvariantCulture) + "M";
    }

    /// <summary>
    /// Calculates percentage token reduction rounded to one decimal place.
    /// </summary>
    public static double CalculateSavingsPercent(long rawTokens, long processedTokens) {
        if (rawTokens <= 0) {
            return 0.0;
        }
        double pct = (double)(rawTokens - processedTokens) * 100.0 / rawTokens;
        return Math.Round(pct, 1);
    }

    /// <summary>
    /// Maps a tokenizer profile to its canonical CLI/config key.
    /// </summary>
    public static string ToConfigKey(TokenizerProfile profile) => profile switch {
        TokenizerProfile.OpenAiO200k => "openai",
        TokenizerProfile.GoogleGemini => "gemini",
        TokenizerProfile.AnthropicClaude => "claude",
        _ => "openai"
    };

    /// <summary>
    /// Parses a user-supplied tokenizer profile identifier.
    /// </summary>
    public static TokenizerProfile ParseProfile(string? raw) {
        string normalized = raw?.Trim().ToLowerInvariant() ?? string.Empty;
        return normalized switch {
            "openai" or "o200k" or "o200k_base" or "gpt" => TokenizerProfile.OpenAiO200k,
            "gemini" or "google" or "google-gemini" or "googlegemini" => TokenizerProfile.GoogleGemini,
            "claude" or "anthropic" or "anthropic-claude" or "anthropicclaude" => TokenizerProfile.AnthropicClaude,
            _ => throw new ArgumentException($"Unknown tokenizer profile '{raw}'. Allowed: openai, gemini, claude.", nameof(raw))
        };
    }

    /// <summary>
    /// Returns a concise human-readable English label for the tokenizer profile.
    /// </summary>
    public static string GetShortLabel(TokenizerProfile profile) => profile switch {
        TokenizerProfile.OpenAiO200k => "OpenAI o200k_base",
        TokenizerProfile.GoogleGemini => "Google Gemini est.",
        TokenizerProfile.AnthropicClaude => "Anthropic Claude est.",
        _ => "OpenAI o200k_base"
    };
}