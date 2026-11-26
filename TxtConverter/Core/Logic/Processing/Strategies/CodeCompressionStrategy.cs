using TxtConverter.Core.Logic.Processing.Compressors;
using TxtConverter.Core.Models;

namespace TxtConverter.Core.Logic.Processing.Strategies;

/// <summary>
/// Deterministic compression strategy for source code, markup, and config files.
/// Applies comment stripping and/or indentation-safe whitespace compaction based on CompressionOptions.
/// </summary>
public class CodeCompressionStrategy : ICompressionStrategy {
    private readonly CompressionOptions _options;

    public CodeCompressionStrategy(CompressionOptions options) {
        _options = options;
    }

    public string Process(string content, string filePath) {
        if (!_options.Enabled) return content;

        string result = content;
        if (_options.StripComments) {
            result = CodeCommentStripper.Strip(result, filePath);
        }
        if (_options.CompactWhitespace) {
            result = WhitespaceCompactor.Compact(result, filePath);
        }
        return result;
    }
}