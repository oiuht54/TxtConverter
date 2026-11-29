using System.Collections.Generic;

namespace TxtConverter.Core.Models;

public sealed record ConversionSummary(
    int FilesProcessed,
    int FilesMerged,
    long TotalRawTokens,
    long TotalProcessedTokens,
    long SelectedRawTokens,
    long SelectedProcessedTokens,
    long PerFileTotalTokens,
    long? MergedReportTokens,
    IReadOnlyList<FileTokenMetrics> TopLargestFiles,
    TokenizerProfile TokenizerProfile = TokenizerProfile.OpenAiO200k);