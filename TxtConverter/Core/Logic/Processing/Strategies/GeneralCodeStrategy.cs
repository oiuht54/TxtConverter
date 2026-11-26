using TxtConverter.Core.Models;

namespace TxtConverter.Core.Logic.Processing.Strategies;

/// <summary>
/// Compatibility wrapper delegating general code compression to CodeCompressionStrategy.
/// </summary>
public class GeneralCodeStrategy : SmartCompressionStrategy {
    private readonly CompressionOptions _options;

    public GeneralCodeStrategy() : this(CompressionOptions.DefaultMax) { }

    public GeneralCodeStrategy(CompressionOptions options) {
        _options = options;
    }

    public override string Process(string content, string filePath) {
        return new CodeCompressionStrategy(_options).Process(content, filePath);
    }
}