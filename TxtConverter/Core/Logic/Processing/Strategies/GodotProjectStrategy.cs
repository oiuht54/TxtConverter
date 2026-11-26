using TxtConverter.Core.Logic.Processing.Compressors;
using TxtConverter.Core.Models;

namespace TxtConverter.Core.Logic.Processing.Strategies;

/// <summary>
/// Compression strategy for project.godot INI files.
/// </summary>
public class GodotProjectStrategy : ICompressionStrategy {
    private readonly CompressionOptions _options;

    public GodotProjectStrategy(CompressionOptions options) {
        _options = options;
    }

    public string Process(string content, string filePath) {
        if (!_options.Enabled) return content;

        try {
            return GodotProjectCompressor.Compact(content, _options.CompactWhitespace, _options.StripComments);
        }
        catch {
            return _options.CompactWhitespace
                ? WhitespaceCompactor.Compact(content, filePath)
                : content;
        }
    }
}