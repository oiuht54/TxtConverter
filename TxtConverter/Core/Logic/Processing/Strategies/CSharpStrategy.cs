using TxtConverter.Core.Models;

namespace TxtConverter.Core.Logic.Processing.Strategies;

/// <summary>
/// Compatibility wrapper delegating C# compression to CodeCompressionStrategy.
/// </summary>
public class CSharpStrategy : ICompressionStrategy {
    private readonly CompressionOptions _options;

    public CSharpStrategy() : this(CompressionOptions.DefaultMax) { }

    public CSharpStrategy(CompressionOptions options) {
        _options = options;
    }

    public string Process(string content, string filePath) {
        return new CodeCompressionStrategy(_options).Process(content, filePath);
    }
}