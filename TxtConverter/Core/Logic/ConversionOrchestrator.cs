using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TxtConverter.Core.Logic.Processing;
using TxtConverter.Core.Logic.Reporting;
using TxtConverter.Core.Logic.Tokens;
using TxtConverter.Core.Models;
using TxtConverter.Services;

namespace TxtConverter.Core.Logic;

/// <summary>
/// Orchestrates the conversion process.
/// Coordinates Scanner -> Processor -> Generators.
/// Embeds structure report inline to avoid separate messy files.
/// </summary>
public class ConversionOrchestrator {
    private readonly string _sourceDirPath;
    private readonly List<string> _filesToProcess;
    private readonly HashSet<string> _filesSelectedForMerge;
    private readonly List<string> _ignoredFolders;

    // Config
    private readonly bool _genStructure;
    private readonly bool _compactMode;
    private readonly CompressionOptions _compressionOptions;
    private readonly bool _genMerged;
    private readonly string? _outputDirectory;
    private readonly TokenizerProfile _tokenizerProfile;

    // Services
    private readonly FileContentProcessor _processor;

    public ConversionOrchestrator(
        string sourceDirPath,
        List<string> filesToProcess,
        HashSet<string> filesSelectedForMerge,
        List<string> ignoredFolders,
        bool genStructure,
        bool compactMode,
        CompressionOptions compressionOptions,
        bool genMerged,
        string? outputDirectory = null,
        TokenizerProfile tokenizerProfile = TokenizerProfile.OpenAiO200k) {
        _sourceDirPath = sourceDirPath;
        _filesToProcess = filesToProcess;
        _filesSelectedForMerge = filesSelectedForMerge;
        _ignoredFolders = ignoredFolders;
        _genStructure = genStructure;
        _compactMode = compactMode;
        _compressionOptions = compressionOptions;
        _genMerged = genMerged;
        _outputDirectory = outputDirectory;
        _tokenizerProfile = tokenizerProfile;
        _processor = new FileContentProcessor(_compressionOptions);
    }

    private string ResolveOutputDirectory() {
        if (string.IsNullOrWhiteSpace(_outputDirectory))
            return Path.Combine(_sourceDirPath, ProjectConstants.OutputDirName);
        return Path.IsPathRooted(_outputDirectory)
            ? _outputDirectory
            : Path.Combine(_sourceDirPath, _outputDirectory);
    }

    public async Task<ConversionSummary> RunAsync(IProgress<double> progress, IProgress<string> status) {
        return await Task.Run(() => {
            status.Report(Loc("task_preparing"));

            // 1. Prepare Output Folder
            string outputDir = ResolveOutputDirectory();
            PrepareOutputDirectory(outputDir);

            var processedFilesMap = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var inMemoryContents = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var tokenMetricsMap = new ConcurrentDictionary<string, FileTokenMetrics>(StringComparer.OrdinalIgnoreCase);
            var uniqueNamesMap = GenerateUniqueFileNames(_filesToProcess);

            int total = _filesToProcess.Count;
            int count = 0;
            var lastReportTime = DateTime.MinValue;
            var reportLock = new object();

            if (total > 0) {
                TokenCounter.WarmUp();
            }

            // 2. Parallel Processing Files Loop
            Parallel.ForEach(_filesToProcess, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount) }, sourceFile => {
                string uniqueName = uniqueNamesMap[sourceFile];
                string destFileName = uniqueName.ToLower().EndsWith(".md") ? uniqueName : uniqueName + ".txt";
                string destFile = Path.Combine(outputDir, destFileName);

                string compressedContent;
                try {
                    (string rawNormalized, string processed) = _processor.ReadAndProcessWithRaw(sourceFile);
                    compressedContent = processed;
                    File.WriteAllText(destFile, compressedContent, Encoding.UTF8);

                    long rawTokens = TokenCounter.CountTokens(rawNormalized, _tokenizerProfile);
                    long processedTokens = (!_compressionOptions.Enabled ||
                        ReferenceEquals(compressedContent, rawNormalized) ||
                        string.Equals(compressedContent, rawNormalized, StringComparison.Ordinal))
                        ? rawTokens
                        : TokenCounter.CountTokens(compressedContent, _tokenizerProfile);
                    tokenMetricsMap[sourceFile] = new FileTokenMetrics(sourceFile, rawTokens, processedTokens);
                }
                catch (Exception ex) {
                    try {
                        File.Copy(sourceFile, destFile, true);
                        compressedContent = File.ReadAllText(destFile, Encoding.UTF8);
                    }
                    catch {
                        compressedContent = string.Empty;
                    }
                    long fallbackTokens = TokenCounter.CountTokens(compressedContent, _tokenizerProfile);
                    tokenMetricsMap[sourceFile] = new FileTokenMetrics(sourceFile, fallbackTokens, fallbackTokens);
                    System.Diagnostics.Debug.WriteLine($"Processing error for {Path.GetFileName(sourceFile)}: {ex.Message}");
                }

                processedFilesMap[sourceFile] = destFile;
                inMemoryContents[sourceFile] = compressedContent;

                int current = Interlocked.Increment(ref count);
                lock (reportLock) {
                    var now = DateTime.UtcNow;
                    if ((now - lastReportTime).TotalMilliseconds >= 50 || current == total) {
                        lastReportTime = now;
                        progress.Report((double)current / total);
                        status.Report(string.Format(Loc("task_processing"), Path.GetFileName(sourceFile)));
                    }
                }
            });

            var finalFilesMap = new Dictionary<string, string>(processedFilesMap, StringComparer.OrdinalIgnoreCase);
            var finalContentsMap = new Dictionary<string, string>(inMemoryContents, StringComparer.OrdinalIgnoreCase);

            // 3. Generate Structure Report
            string structureContent = "";
            if (_genStructure) {
                status.Report(Loc("task_generating_structure"));
                var structureGen = new StructureReportGenerator(
                    _sourceDirPath,
                    finalFilesMap.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase),
                    _filesSelectedForMerge,
                    _ignoredFolders,
                    _compressionOptions,
                    _compactMode
                );
                structureContent = structureGen.Generate();
            }

            // 4. Generate Merged File using In-Memory Content
            long? mergedReportTokens = null;
            string projectName = Path.GetFileName(_sourceDirPath);
            if (_genMerged && finalFilesMap.Count > 0) {
                status.Report(Loc("task_merging"));
                string outputFileName = "_" + projectName + ProjectConstants.MergedFileSuffix;
                string destPath = Path.Combine(outputDir, outputFileName);
                var mergedGen = new MergedFileGenerator(
                    _sourceDirPath,
                    finalFilesMap,
                    _filesSelectedForMerge,
                    _compressionOptions,
                    structureContent,
                    finalContentsMap
                );
                string mergedContent = mergedGen.Generate(destPath);
                status.Report(Loc("task_counting_tokens"));
                mergedReportTokens = TokenCounter.CountTokens(mergedContent, _tokenizerProfile);
            }

            long totalRawTokens = 0;
            long totalProcessedTokens = 0;
            long selectedRawTokens = 0;
            long selectedProcessedTokens = 0;

            foreach (FileTokenMetrics metrics in tokenMetricsMap.Values) {
                totalRawTokens += metrics.RawTokens;
                totalProcessedTokens += metrics.ProcessedTokens;
                if (_filesSelectedForMerge.Contains(metrics.FilePath)) {
                    selectedRawTokens += metrics.RawTokens;
                    selectedProcessedTokens += metrics.ProcessedTokens;
                }
            }

            IEnumerable<FileTokenMetrics> topSource = (_genMerged && _filesSelectedForMerge.Count > 0)
                ? tokenMetricsMap.Values.Where(m => _filesSelectedForMerge.Contains(m.FilePath))
                : tokenMetricsMap.Values;

            List<FileTokenMetrics> topLargestFiles = topSource
                .OrderByDescending(m => m.ProcessedTokens)
                .ThenByDescending(m => m.RawTokens)
                .ThenBy(m => GetRelativePathSafe(m.FilePath), StringComparer.OrdinalIgnoreCase)
                .Take(5)
                .ToList();

            int filesMerged = _filesSelectedForMerge.Count(f => finalFilesMap.ContainsKey(f));

            status.Report(Loc("task_done"));
            progress.Report(1.0);

            return new ConversionSummary(
                FilesProcessed: finalFilesMap.Count,
                FilesMerged: filesMerged,
                TotalRawTokens: totalRawTokens,
                TotalProcessedTokens: totalProcessedTokens,
                SelectedRawTokens: selectedRawTokens,
                SelectedProcessedTokens: selectedProcessedTokens,
                PerFileTotalTokens: totalProcessedTokens,
                MergedReportTokens: mergedReportTokens,
                TopLargestFiles: topLargestFiles,
                TokenizerProfile: _tokenizerProfile);
        });
    }

    private string GetRelativePathSafe(string filePath) {
        try {
            return Path.GetRelativePath(_sourceDirPath, filePath).Replace('\\', '/');
        }
        catch {
            return filePath;
        }
    }

    private Dictionary<string, string> GenerateUniqueFileNames(List<string> sourceFiles) {
        var result = new Dictionary<string, string>();
        var fileNameGroups = sourceFiles.GroupBy(f => Path.GetFileName(f)).ToList();
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var group in fileNameGroups) {
            if (group.Count() == 1) {
                string destName = group.Key;
                int counter = 1;
                while (usedNames.Contains(destName)) {
                    destName = $"{Path.GetFileNameWithoutExtension(group.Key)}_{counter}{Path.GetExtension(group.Key)}";
                    counter++;
                }
                result[group.First()] = destName;
                usedNames.Add(destName);
            }
            else {
                foreach (var file in group) {
                    string baseName = group.Key;
                    string dir = Path.GetDirectoryName(file) ?? string.Empty;
                    string parentFolder = Path.GetFileName(dir);
                    string destName = string.IsNullOrEmpty(parentFolder) ? baseName : $"{parentFolder}_{baseName}";
                    int counter = 1;
                    string finalName = destName;
                    while (usedNames.Contains(finalName)) {
                        finalName = $"{Path.GetFileNameWithoutExtension(destName)}_{counter}{Path.GetExtension(destName)}";
                        counter++;
                    }
                    result[file] = finalName;
                    usedNames.Add(finalName);
                }
            }
        }
        return result;
    }

    private void PrepareOutputDirectory(string path) {
        if (Directory.Exists(path)) {
            var dir = new DirectoryInfo(path);
            foreach (var file in dir.GetFiles()) file.Delete();
            foreach (var sub in dir.GetDirectories()) sub.Delete(true);
        }
        else {
            Directory.CreateDirectory(path);
        }
    }

    private string Loc(string key) => LanguageManager.Instance.GetString(key);
}