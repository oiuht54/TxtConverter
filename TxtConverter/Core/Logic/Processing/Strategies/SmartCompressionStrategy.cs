using TxtConverter.Core.Logic.Processing.Compressors;

namespace TxtConverter.Core.Logic.Processing.Strategies;

/// <summary>
/// Compatibility wrapper delegating whitespace compaction to WhitespaceCompactor.
/// </summary>
public class SmartCompressionStrategy : ICompressionStrategy {
    public virtual string Process(string content, string filePath) {
        return WhitespaceCompactor.Compact(content, filePath);
    }
}