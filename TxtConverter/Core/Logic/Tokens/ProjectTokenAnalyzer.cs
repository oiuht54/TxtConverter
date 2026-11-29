using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TxtConverter.Core.Logic.Processing;
using TxtConverter.Core.Models;

namespace TxtConverter.Core.Logic.Tokens;

/// <summary>
/// Immutable per-file and aggregate token metrics computed for a scanned project.
/// </summary>
public sealed class ProjectTokenAnalysisResult {
    public IReadOnlyDictionary<string, FileTokenMetrics> ByFile { get; }
    public long TotalRawTokens { get; }
    public long TotalProcessedTokens { get; }
    public TokenizerProfile Profile { get; }

    public ProjectTokenAnalysisResult(
        IReadOnlyDictionary<string, FileTokenMetrics> byFile,
        TokenizerProfile profile = TokenizerProfile.OpenAiO200k) {
        var normalized = new Dictionary<string, FileTokenMetrics>(byFile, StringComparer.OrdinalIgnoreCase);
        ByFile = new ReadOnlyDictionary<string, FileTokenMetrics>(normalized);
        Profile = profile;
        long totalRaw = 0;
        long totalProcessed = 0;
        foreach (FileTokenMetrics metrics in normalized.Values) {
            totalRaw += metrics.RawTokens;
            totalProcessed += metrics.ProcessedTokens;
        }
        TotalRawTokens = totalRaw;
        TotalProcessedTokens = totalProcessed;
    }

    public FileTokenMetrics GetMetrics(string filePath) {
        if (string.IsNullOrEmpty(filePath)) {
            return new FileTokenMetrics(filePath ?? string.Empty, 0, 0);
        }
        return ByFile.TryGetValue(filePath, out FileTokenMetrics? metrics)
            ? metrics
            : new FileTokenMetrics(filePath, 0, 0);
    }

    public (long RawTokens, long ProcessedTokens) SumFor(IEnumerable<string> files) {
        if (files == null) {
            return (0L, 0L);
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long rawSum = 0;
        long processedSum = 0;
        foreach (string file in files) {
            if (!seen.Add(file)) {
                continue;
            }
            if (ByFile.TryGetValue(file, out FileTokenMetrics? metrics)) {
                rawSum += metrics.RawTokens;
                processedSum += metrics.ProcessedTokens;
            }
        }
        return (rawSum, processedSum);
    }

    public IReadOnlyList<FileTokenMetrics> GetTopLargest(IEnumerable<string>? filterFiles = null, int count = 5) {
        if (count <= 0) {
            return Array.Empty<FileTokenMetrics>();
        }
        IEnumerable<FileTokenMetrics> source = ByFile.Values;
        if (filterFiles != null) {
            var filterSet = new HashSet<string>(filterFiles, StringComparer.OrdinalIgnoreCase);
            source = source.Where(m => filterSet.Contains(m.FilePath));
        }
        return source
            .OrderByDescending(m => m.ProcessedTokens)
            .ThenByDescending(m => m.RawTokens)
            .ThenBy(m => m.FilePath, StringComparer.OrdinalIgnoreCase)
            .Take(count)
            .ToList();
    }
}

/// <summary>
/// Computes raw and compressed token counts across project files in parallel.
/// </summary>
public static class ProjectTokenAnalyzer {
    public static Task<ProjectTokenAnalysisResult> AnalyzeAsync(
        IReadOnlyList<string> filePaths,
        CompressionOptions options,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default,
        TokenizerProfile tokenizerProfile = TokenizerProfile.OpenAiO200k) {
        if (filePaths.Count == 0) {
            return Task.FromResult(new ProjectTokenAnalysisResult(
                new Dictionary<string, FileTokenMetrics>(StringComparer.OrdinalIgnoreCase),
                tokenizerProfile));
        }

        return Task.Run(() => {
            cancellationToken.ThrowIfCancellationRequested();
            TokenCounter.WarmUp();
            var results = new ConcurrentDictionary<string, FileTokenMetrics>(StringComparer.OrdinalIgnoreCase);
            var processor = new FileContentProcessor(options);
            int total = filePaths.Count;
            int count = 0;
            DateTime lastReportTime = DateTime.MinValue;
            object reportLock = new();

            Parallel.ForEach(
                filePaths,
                new ParallelOptions {
                    MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount),
                    CancellationToken = cancellationToken
                },
                sourceFile => {
                    try {
                        (string rawNormalized, string processed) = processor.ReadAndProcessWithRaw(sourceFile);
                        long rawTokens = TokenCounter.CountTokens(rawNormalized, tokenizerProfile);
                        long processedTokens = (!options.Enabled ||
                            ReferenceEquals(processed, rawNormalized) ||
                            string.Equals(processed, rawNormalized, StringComparison.Ordinal))
                            ? rawTokens
                            : TokenCounter.CountTokens(processed, tokenizerProfile);
                        results[sourceFile] = new FileTokenMetrics(sourceFile, rawTokens, processedTokens);
                    }
                    catch (OperationCanceledException) {
                        throw;
                    }
                    catch (Exception) {
                        results[sourceFile] = new FileTokenMetrics(sourceFile, 0, 0);
                    }

                    int current = Interlocked.Increment(ref count);
                    if (progress != null) {
                        lock (reportLock) {
                            DateTime now = DateTime.UtcNow;
                            if ((now - lastReportTime).TotalMilliseconds >= 50 || current == total) {
                                lastReportTime = now;
                                progress.Report((double)current / total);
                            }
                        }
                    }
                });

            return new ProjectTokenAnalysisResult(results, tokenizerProfile);
        }, cancellationToken);
    }
}