namespace TxtConverter.Core.Models;

public sealed record FileTokenMetrics(string FilePath, long RawTokens, long ProcessedTokens);