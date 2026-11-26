using System;
using System.IO;
using TxtConverter.Core.Logic.Processing.Strategies;
using TxtConverter.Core.Models;

namespace TxtConverter.Core.Logic.Processing;

/// <summary>
/// Factory responsible for selecting the correct ICompressionStrategy
/// based on CompressionOptions and the target file path.
/// </summary>
public static class CompressionFactory {
    public static ICompressionStrategy GetStrategy(CompressionOptions options, string filePath) {
        if (!options.Enabled) {
            return new NoCompressionStrategy();
        }

        string fileName = Path.GetFileName(filePath);
        string ext = Path.GetExtension(filePath).ToLowerInvariant();

        if (fileName.Equals("project.godot", StringComparison.OrdinalIgnoreCase)) {
            return options.OptimizeEngineScenes
                ? new GodotProjectStrategy(options)
                : new CodeCompressionStrategy(options);
        }

        if (ext == ".tscn" || ext == ".tres") {
            if (options.OptimizeEngineScenes || options.StripGeometryBlobs) {
                return new GodotStrategy(options);
            }
            if (options.CompactWhitespace) {
                return new CodeCompressionStrategy(options);
            }
            return new NoCompressionStrategy();
        }

        if (ext == ".unity" || ext == ".prefab") {
            if (options.OptimizeEngineScenes) {
                return new UnityStrategy();
            }
            if (options.CompactWhitespace) {
                return new CodeCompressionStrategy(options);
            }
            return new NoCompressionStrategy();
        }

        if (ext == ".json") {
            if (options.CompactJson) {
                return new JsonCompressionStrategy();
            }
            if (options.CompactWhitespace || options.StripComments) {
                return new CodeCompressionStrategy(options);
            }
            return new NoCompressionStrategy();
        }

        if (ext == ".md" || ext == ".txt") {
            return new MarkdownTextStrategy(options);
        }

        return new CodeCompressionStrategy(options);
    }
}