using System.IO;
using TxtConverter.Core.Logic.Godot;
using TxtConverter.Core.Logic.Processing.Compressors;
using TxtConverter.Core.Models;

namespace TxtConverter.Core.Logic.Processing.Strategies;

/// <summary>
/// Compression strategy for Godot Engine scene and resource files (.tscn, .tres).
/// </summary>
public class GodotStrategy : ICompressionStrategy {
    private readonly CompressionOptions _options;

    public GodotStrategy(CompressionOptions options) {
        _options = options;
    }

    public string Process(string content, string filePath) {
        if (!_options.Enabled) return content;

        try {
            if (_options.OptimizeEngineScenes) {
                return GodotCompactConverter.Convert(content, Path.GetFileName(filePath), _options);
            }

            string result = content;
            if (_options.StripGeometryBlobs) {
                result = GodotCompactConverter.StripBlobsInRawText(result);
            }
            if (_options.CompactWhitespace) {
                result = WhitespaceCompactor.Compact(result, filePath);
            }
            return result;
        }
        catch {
            return _options.CompactWhitespace
                ? WhitespaceCompactor.Compact(content, filePath)
                : content;
        }
    }
}