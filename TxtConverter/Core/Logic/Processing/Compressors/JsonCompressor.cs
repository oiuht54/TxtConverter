using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace TxtConverter.Core.Logic.Processing.Compressors;

public static class JsonCompressor {
    private const int InlineLengthLimit = 96;

    private static readonly JsonSerializerOptions StringSerializerOptions = new() {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string Compact(string content) {
        if (string.IsNullOrWhiteSpace(content)) return content;

        try {
            using var doc = JsonDocument.Parse(content, new JsonDocumentOptions {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });

            var sb = new StringBuilder(content.Length);
            WriteElement(doc.RootElement, sb, depth: 0);
            return sb.ToString();
        }
        catch (JsonException) {
            return WhitespaceCompactor.Compact(content, "fallback.js");
        }
    }

    private static void WriteElement(JsonElement element, StringBuilder sb, int depth) {
        if (TryFormatInline(element, out string inline)) {
            sb.Append(inline);
            return;
        }

        if (element.ValueKind == JsonValueKind.Array) {
            if (TryWritePackedPrimitiveArray(element, sb, depth)) {
                return;
            }

            sb.Append("[\n");
            int count = element.GetArrayLength();
            int index = 0;
            string childIndent = new string(' ', depth + 1);

            foreach (JsonElement item in element.EnumerateArray()) {
                sb.Append(childIndent);
                WriteElement(item, sb, depth + 1);
                if (index < count - 1) sb.Append(',');
                sb.Append('\n');
                index++;
            }

            sb.Append(new string(' ', depth)).Append(']');
            return;
        }

        if (element.ValueKind == JsonValueKind.Object) {
            sb.Append("{\n");
            string childIndent = new string(' ', depth + 1);
            bool first = true;

            foreach (JsonProperty prop in element.EnumerateObject()) {
                if (!first) sb.Append(",\n");
                first = false;

                sb.Append(childIndent)
                    .Append(JsonSerializer.Serialize(prop.Name, StringSerializerOptions))
                    .Append(':');
                WriteElement(prop.Value, sb, depth + 1);
            }

            sb.Append('\n').Append(new string(' ', depth)).Append('}');
            return;
        }

        sb.Append(FormatPrimitive(element));
    }

    private static bool TryWritePackedPrimitiveArray(JsonElement arrayElement, StringBuilder sb, int depth) {
        if (arrayElement.ValueKind != JsonValueKind.Array || arrayElement.GetArrayLength() == 0) {
            return false;
        }

        var tokens = new List<string>(arrayElement.GetArrayLength());
        foreach (JsonElement item in arrayElement.EnumerateArray()) {
            if (!IsPrimitive(item)) {
                return false;
            }
            tokens.Add(FormatPrimitive(item));
        }

        const int PackedLineLimit = 120;
        string childIndent = new string(' ', depth + 1);
        sb.Append("[\n").Append(childIndent);
        int currentLineLen = childIndent.Length;
        int itemsOnLine = 0;

        for (int i = 0; i < tokens.Count; i++) {
            string piece = i < tokens.Count - 1 ? tokens[i] + "," : tokens[i];
            if (itemsOnLine > 0 && currentLineLen + piece.Length > PackedLineLimit) {
                sb.Append('\n').Append(childIndent);
                currentLineLen = childIndent.Length;
                itemsOnLine = 0;
            }
            sb.Append(piece);
            currentLineLen += piece.Length;
            itemsOnLine++;
        }

        sb.Append('\n').Append(new string(' ', depth)).Append(']');
        return true;
    }

    private static bool TryFormatInline(JsonElement element, out string inlineText) {
        switch (element.ValueKind) {
            case JsonValueKind.String:
            case JsonValueKind.Number:
            case JsonValueKind.True:
            case JsonValueKind.False:
            case JsonValueKind.Null:
                inlineText = FormatPrimitive(element);
                return true;

            case JsonValueKind.Array: {
                var sb = new StringBuilder("[");
                bool first = true;
                foreach (JsonElement item in element.EnumerateArray()) {
                    if (!first) sb.Append(',');
                    first = false;

                    if (IsPrimitive(item)) {
                        sb.Append(FormatPrimitive(item));
                    }
                    else if (item.ValueKind == JsonValueKind.Object && TryFormatFlatObject(item, allowTinyNumberArray: false, out string itemText)) {
                        sb.Append(itemText);
                    }
                    else {
                        inlineText = string.Empty;
                        return false;
                    }

                    if (sb.Length + 1 > InlineLengthLimit) {
                        inlineText = string.Empty;
                        return false;
                    }
                }
                sb.Append(']');
                inlineText = sb.ToString();
                return inlineText.Length <= InlineLengthLimit;
            }

            case JsonValueKind.Object:
                return TryFormatFlatObject(element, allowTinyNumberArray: true, out inlineText);

            default:
                inlineText = element.GetRawText();
                return true;
        }
    }

    private static bool TryFormatFlatObject(JsonElement obj, bool allowTinyNumberArray, out string inlineText) {
        var sb = new StringBuilder("{");
        bool first = true;
        foreach (JsonProperty prop in obj.EnumerateObject()) {
            if (!first) sb.Append(',');
            first = false;

            sb.Append(JsonSerializer.Serialize(prop.Name, StringSerializerOptions)).Append(':');

            if (IsPrimitive(prop.Value)) {
                sb.Append(FormatPrimitive(prop.Value));
            }
            else if (allowTinyNumberArray && TryFormatTinyNumberArray(prop.Value, out string numArr)) {
                sb.Append(numArr);
            }
            else {
                inlineText = string.Empty;
                return false;
            }

            if (sb.Length + 1 > InlineLengthLimit) {
                inlineText = string.Empty;
                return false;
            }
        }
        sb.Append('}');
        inlineText = sb.ToString();
        return inlineText.Length <= InlineLengthLimit;
    }

    private static bool TryFormatTinyNumberArray(JsonElement element, out string inlineText) {
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() > 4) {
            inlineText = string.Empty;
            return false;
        }

        var sb = new StringBuilder("[");
        bool first = true;
        foreach (JsonElement item in element.EnumerateArray()) {
            if (item.ValueKind != JsonValueKind.Number) {
                inlineText = string.Empty;
                return false;
            }
            if (!first) sb.Append(',');
            first = false;
            sb.Append(item.GetRawText());
        }
        sb.Append(']');
        inlineText = sb.ToString();
        return true;
    }

    private static bool IsPrimitive(JsonElement element) =>
        element.ValueKind is JsonValueKind.String
        or JsonValueKind.Number
        or JsonValueKind.True
        or JsonValueKind.False
        or JsonValueKind.Null;

    private static string FormatPrimitive(JsonElement element) {
        if (element.ValueKind == JsonValueKind.String) {
            return JsonSerializer.Serialize(element.GetString() ?? string.Empty, StringSerializerOptions);
        }
        return element.GetRawText();
    }
}