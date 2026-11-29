using System.IO;
using System.Text;
using TxtConverter.Core.Models;

namespace TxtConverter.Core.Logic.Processing;

/// <summary>
/// A unified service to read and process file content.
/// Encapsulates File IO, line ending normalization, and strategy execution.
/// </summary>
public class FileContentProcessor {
    private readonly CompressionOptions _options;

    public FileContentProcessor(CompressionOptions options) {
        _options = options;
    }

    /// <summary>
    /// Reads the file at the given path and applies the configured compression options.
    /// </summary>
    public string ReadAndProcess(string sourceFilePath) {
        return ReadAndProcessWithRaw(sourceFilePath).Processed;
    }

    /// <summary>
    /// Reads the file at the given path, normalizes line endings, and returns both raw normalized and compressed text.
    /// </summary>
    public (string RawNormalized, string Processed) ReadAndProcessWithRaw(string sourceFilePath) {
        if (!File.Exists(sourceFilePath)) {
            throw new FileNotFoundException($"File not found: {sourceFilePath}");
        }
        string content = File.ReadAllText(sourceFilePath, Encoding.UTF8);
        string normalized = content.Replace("\r\n", "\n").Replace('\r', '\n');
        var strategy = CompressionFactory.GetStrategy(_options, sourceFilePath);
        string processed = strategy.Process(normalized, sourceFilePath);
        return (normalized, processed);
    }

    /// <summary>
    /// Processes an in-memory file payload using the configured compression options.
    /// </summary>
    public string ProcessContent(string content, string virtualFilePath) {
        string normalized = content.Replace("\r\n", "\n").Replace('\r', '\n');
        var strategy = CompressionFactory.GetStrategy(_options, virtualFilePath);
        return strategy.Process(normalized, virtualFilePath);
    }
}