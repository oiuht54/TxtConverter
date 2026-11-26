using TxtConverter.Core.Logic.Processing.Compressors;
using TxtConverter.Core.Models;

namespace TxtConverter.Core.Logic.Processing.Strategies;

/// <summary>
/// Compression strategy for Markdown and plain text files.
/// </summary>
public class MarkdownTextStrategy : ICompressionStrategy {
    private readonly CompressionOptions _options;

    public MarkdownTextStrategy(CompressionOptions options) {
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