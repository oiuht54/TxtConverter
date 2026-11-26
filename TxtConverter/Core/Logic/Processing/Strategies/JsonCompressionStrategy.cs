using TxtConverter.Core.Logic.Processing.Compressors;

namespace TxtConverter.Core.Logic.Processing.Strategies;

/// <summary>
/// Lossless hybrid JSON compaction strategy.
/// </summary>
public class JsonCompressionStrategy : ICompressionStrategy {
    public string Process(string content, string filePath) {
        return JsonCompressor.Compact(content);
    }
}