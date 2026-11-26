using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using TxtConverter.Core.Logic.Processing.Compressors;
using TxtConverter.Core.Models;

namespace TxtConverter.Core.Logic.Godot;

public class GodotCompactConverter
{
    private static readonly Regex ExtResourceRefRegex = new(@"ExtResource\(\s*""?([^""\)\s]+)""?\s*\)", RegexOptions.Compiled);
    private static readonly Regex SubResourceRefRegex = new(@"SubResource\(\s*""?([^""\)\s]+)""?\s*\)", RegexOptions.Compiled);
    private static readonly Regex Transform3DRegex = new(@"^Transform3D\((.*)\)$", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex VectorOrColorRegex = new(@"^(Vector[234]i?|Color|Quaternion)\((.*)\)$", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex NodePathRegex = new(@"^NodePath\((.*)\)$", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex StringNameRegex = new(@"^&\s*(""[^""]*"")$", RegexOptions.Compiled);
    private static readonly Regex PackedArrayPrefixRegex = new(@"Packed(Byte|Vector2|Vector3|Float32|Float64|Int32|Int64|Color)Array\(", RegexOptions.Compiled);
    private static readonly Regex AnimationTrackKeyRegex = new(@"^tracks/(\d+)/", RegexOptions.Compiled);
    private static readonly Regex SkeletonBoneEnabledRegex = new(@"^bones/\d+/enabled$", RegexOptions.Compiled);
    private static readonly Regex SkeletonBoneRotationRegex = new(@"^bones/\d+/rotation$", RegexOptions.Compiled);
    private static readonly Regex SkeletonBoneScaleRegex = new(@"^bones/\d+/scale$", RegexOptions.Compiled);

    private static readonly Dictionary<string, string> TypeAbbreviations = new()
    {
        { "MeshInstance3D", "Mesh" },
        { "CollisionShape3D", "ColShape" },
        { "NavigationAgent3D", "NavAgent" },
        { "CharacterBody3D", "CharBody" },
        { "RigidBody3D", "RigidBody" },
        { "StaticBody3D", "StaticBody" },
        { "StandardMaterial3D", "StdMat" },
        { "BoxShape3D", "Box" },
        { "SphereShape3D", "Sphere" },
        { "CapsuleShape3D", "Capsule" },
        { "CylinderShape3D", "Cylinder" },
        { "BoxMesh", "BoxMesh" },
        { "SphereMesh", "SphereMesh" },
        { "QuadMesh", "Quad" },
        { "GPUParticles3D", "GPU_Part" },
        { "CPUParticles3D", "CPU_Part" },
        { "Script", "Scr" },
        { "PackedScene", "Scene" },
        { "FastNoiseLite", "Noise" },
        { "NoiseTexture2D", "NoiseTex" },
        { "ShaderMaterial", "ShaderMat" }
    };

    private static readonly HashSet<string> IgnoredProps = new(StringComparer.Ordinal)
    {
        "uid", "load_steps", "format", "q_index", "unique_id", "index", "node_paths", "skeleton"
    };

    private static readonly HashSet<string> TransformPropertyKeys = new(StringComparer.Ordinal)
    {
        "transform", "position", "rotation", "rotation_degrees", "scale"
    };

    private readonly CompressionOptions _options;
    private readonly List<ExtResourceEntry> _extList = new();
    private readonly Dictionary<string, ExtResourceEntry> _extById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GdSubResource> _subById = new(StringComparer.Ordinal);
    private readonly List<GdSubResource> _subList = new();
    private readonly List<GdNode> _parsedNodes = new();
    private readonly List<GdConnection> _connections = new();
    private readonly List<GdNode> _rootNodes = new();
    private GdNode? _primaryRootNode;
    private string? _rootResourceType;

    // Deduplication state
    private readonly Dictionary<string, string> _subIdToCanonicalKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _canonicalToDefAlias = new(StringComparer.Ordinal);
    private readonly List<(string Alias, string FormattedBody)> _defsOutput = new();
    private readonly HashSet<string> _usedExtAliases = new(StringComparer.Ordinal);

    private GodotCompactConverter(CompressionOptions options)
    {
        _options = options;
    }

    public static string Convert(string content, string fileName, CompressionOptions options)
    {
        if (string.IsNullOrWhiteSpace(content)) return content;
        return new GodotCompactConverter(options).Process(content, fileName);
    }

    /// <summary>
    /// Strips Packed*Array geometry blobs directly inside raw .tscn / .tres text
    /// when OptimizeEngineScenes is disabled but StripGeometryBlobs is enabled.
    /// </summary>
    public static string StripBlobsInRawText(string content)
    {
        if (string.IsNullOrEmpty(content)) return content;
        return ReplacePackedArrays(content, stripBlobs: true);
    }

    private string Process(string content, string fileName)
    {
        ParseDocument(content);

        if (_rootNodes.Count == 0 && _parsedNodes.Count == 0 && _extList.Count == 0 && _subList.Count == 0)
        {
            return _options.CompactWhitespace
                ? WhitespaceCompactor.Compact(content, fileName)
                : content;
        }

        BuildNodeTree();
        AttachConnections();
        BuildSubResourceDefinitions();
        OptimizeTree(_rootNodes);

        var treeSb = new StringBuilder();
        for (int i = 0; i < _rootNodes.Count; i++)
        {
            PrintNode(_rootNodes[i], "", treeSb);
            if (i < _rootNodes.Count - 1) treeSb.Append('\n');
        }

        var finalSb = new StringBuilder();
        var emittedExt = _extList.Where(e => _usedExtAliases.Contains(e.Alias)).ToList();
        if (emittedExt.Count > 0)
        {
            finalSb.Append("[ext]\n");
            foreach (var ext in emittedExt)
            {
                string typeDisplay = AbbreviateType(ext.Type);
                if (!string.IsNullOrEmpty(ext.Path))
                {
                    finalSb.Append($"{ext.Alias} = {typeDisplay} \"{ext.Path}\"\n");
                }
                else
                {
                    finalSb.Append($"{ext.Alias} = {typeDisplay} id:{ext.Id}\n");
                }
            }
            finalSb.Append('\n');
        }

        if (_defsOutput.Count > 0)
        {
            finalSb.Append("[defs]\n");
            foreach (var def in _defsOutput)
            {
                finalSb.Append($"{def.Alias} = {def.FormattedBody}\n");
            }
            finalSb.Append('\n');
        }

        finalSb.Append(treeSb);
        return finalSb.ToString().Trim();
    }

    private void ParseDocument(string content)
    {
        string normalized = content.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        OrderedDictionary<string, string>? currentProps = null;

        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith(';') || trimmed.StartsWith('#')) continue;

            if (trimmed.StartsWith('['))
            {
                var headerSb = new StringBuilder(trimmed);
                while (!HasBalancedOuterBracket(headerSb.ToString()) && i + 1 < lines.Length)
                {
                    i++;
                    headerSb.Append(' ').Append(lines[i].Trim());
                }

                string headerFull = headerSb.ToString().Trim();
                string inner = ExtractOuterBracketContent(headerFull);
                ParseHeader(inner, out string sectionType, out var attrs);

                switch (sectionType)
                {
                    case "gd_scene":
                        currentProps = null;
                        break;

                    case "gd_resource":
                        _rootResourceType = CleanStr(attrs.GetValueOrDefault("type")) ?? "Resource";
                        currentProps = null;
                        break;

                    case "ext_resource":
                    {
                        string? id = CleanStr(attrs.GetValueOrDefault("id"));
                        string? type = CleanStr(attrs.GetValueOrDefault("type"));
                        string? path = CleanStr(attrs.GetValueOrDefault("path"));
                        if (!string.IsNullOrEmpty(id))
                        {
                            string alias = "$E" + _extList.Count.ToString(CultureInfo.InvariantCulture);
                            var entry = new ExtResourceEntry(id, alias, type ?? "Resource", path ?? string.Empty);
                            _extList.Add(entry);
                            _extById[id] = entry;
                        }
                        currentProps = null;
                        break;
                    }

                    case "sub_resource":
                    {
                        string? id = CleanStr(attrs.GetValueOrDefault("id"));
                        string? type = CleanStr(attrs.GetValueOrDefault("type"));
                        var sub = new GdSubResource
                        {
                            Id = id ?? ("sub_" + _subList.Count.ToString(CultureInfo.InvariantCulture)),
                            Type = type ?? "Resource"
                        };
                        _subList.Add(sub);
                        if (id != null) _subById[id] = sub;
                        currentProps = sub.Properties;
                        break;
                    }

                    case "node":
                    {
                        var node = new GdNode
                        {
                            Name = CleanStr(attrs.GetValueOrDefault("name")) ?? "Node",
                            Type = CleanStr(attrs.GetValueOrDefault("type")),
                            ParentPath = CleanStr(attrs.GetValueOrDefault("parent")),
                            InstanceExpr = attrs.GetValueOrDefault("instance"),
                            GroupsExpr = attrs.GetValueOrDefault("groups"),
                            UniqueInOwner = string.Equals(attrs.GetValueOrDefault("unique_name_in_owner"), "true", StringComparison.OrdinalIgnoreCase)
                        };
                        _parsedNodes.Add(node);
                        currentProps = node.Properties;
                        break;
                    }

                    case "resource":
                    {
                        var resNode = new GdNode
                        {
                            Name = "ROOT",
                            Type = _rootResourceType ?? "Resource"
                        };
                        _rootNodes.Add(resNode);
                        _primaryRootNode ??= resNode;
                        currentProps = resNode.Properties;
                        break;
                    }

                    case "connection":
                    {
                        _connections.Add(new GdConnection(
                            CleanStr(attrs.GetValueOrDefault("signal")) ?? "",
                            CleanStr(attrs.GetValueOrDefault("from")) ?? ".",
                            CleanStr(attrs.GetValueOrDefault("to")) ?? ".",
                            CleanStr(attrs.GetValueOrDefault("method")) ?? ""
                        ));
                        currentProps = null;
                        break;
                    }

                    default:
                        currentProps = null;
                        break;
                }
                continue;
            }

            if (currentProps != null)
            {
                int eqIndex = lines[i].IndexOf('=');
                if (eqIndex <= 0) continue;

                string key = lines[i][..eqIndex].Trim();
                string firstValPart = lines[i][(eqIndex + 1)..].TrimStart();
                var valSb = new StringBuilder(firstValPart);
                ScanPropertyDelimiters(valSb.ToString(), out bool inString, out int parenDepth, out int bracketDepth, out int braceDepth);

                while ((inString || parenDepth > 0 || bracketDepth > 0 || braceDepth > 0) && i + 1 < lines.Length)
                {
                    i++;
                    valSb.Append('\n').Append(lines[i]);
                    ScanPropertyDelimiters(valSb.ToString(), out inString, out parenDepth, out bracketDepth, out braceDepth);
                }

                string val = valSb.ToString().Trim();
                if (!key.StartsWith("metadata/", StringComparison.Ordinal) && !IgnoredProps.Contains(key))
                {
                    currentProps[key] = val;
                }
            }
        }
    }

    private void BuildNodeTree()
    {
        foreach (var node in _parsedNodes)
        {
            if (node.ParentPath == null)
            {
                _rootNodes.Add(node);
                _primaryRootNode ??= node;
                continue;
            }

            if (_primaryRootNode == null)
            {
                _rootNodes.Add(node);
                _primaryRootNode = node;
                continue;
            }

            if (node.ParentPath == ".")
            {
                AttachOrMergeChild(_primaryRootNode, node);
                continue;
            }

            string[] segments = node.ParentPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            GdNode current = _primaryRootNode;
            foreach (string seg in segments)
            {
                GdNode? existing = current.Children.FirstOrDefault(c => c.Name == seg);
                if (existing == null)
                {
                    existing = new GdNode
                    {
                        Name = seg,
                        IsImportedPlaceholder = true
                    };
                    current.Children.Add(existing);
                }
                current = existing;
            }
            AttachOrMergeChild(current, node);
        }
    }

    private static void AttachOrMergeChild(GdNode parent, GdNode node)
    {
        GdNode? existingPlaceholder = parent.Children.FirstOrDefault(c => c.IsImportedPlaceholder && c.Name == node.Name);
        if (existingPlaceholder != null)
        {
            existingPlaceholder.IsImportedPlaceholder = false;
            existingPlaceholder.Type = node.Type;
            existingPlaceholder.InstanceExpr = node.InstanceExpr;
            existingPlaceholder.GroupsExpr = node.GroupsExpr;
            existingPlaceholder.UniqueInOwner = node.UniqueInOwner;
            foreach (var kvp in node.Properties)
            {
                existingPlaceholder.Properties[kvp.Key] = kvp.Value;
            }
        }
        else
        {
            parent.Children.Add(node);
        }
    }

    private void AttachConnections()
    {
        foreach (var conn in _connections)
        {
            GdNode? target = ResolveNodeByPath(conn.From);
            if (target != null)
            {
                target.Signals.Add($"{conn.Signal}->{conn.To}.{conn.Method}");
            }
        }
    }

    private GdNode? ResolveNodeByPath(string path)
    {
        if (_primaryRootNode == null) return null;
        if (path == "." || string.IsNullOrEmpty(path)) return _primaryRootNode;
        string[] segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        GdNode? current = _primaryRootNode;
        foreach (string seg in segments)
        {
            current = current?.Children.FirstOrDefault(c => c.Name == seg);
            if (current == null) break;
        }
        return current ?? _primaryRootNode;
    }

    private void BuildSubResourceDefinitions()
    {
        // 1. Collect all reachable sub-resource IDs starting from nodes
        var reachableSubIds = new List<string>();
        var reachableSet = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();

        void EnqueueFromText(string? expr)
        {
            if (string.IsNullOrEmpty(expr)) return;
            foreach (Match m in SubResourceRefRegex.Matches(expr))
            {
                string id = m.Groups[1].Value;
                if (_subById.ContainsKey(id) && reachableSet.Add(id))
                {
                    queue.Enqueue(id);
                }
            }
        }

        void WalkNodes(IEnumerable<GdNode> nodes)
        {
            foreach (var n in nodes)
            {
                foreach (var kvp in n.Properties)
                {
                    EnqueueFromText(kvp.Value);
                }
                WalkNodes(n.Children);
            }
        }

        WalkNodes(_rootNodes);
        while (queue.Count > 0)
        {
            string id = queue.Dequeue();
            reachableSubIds.Add(id);
            if (_subById.TryGetValue(id, out var sub))
            {
                foreach (var kvp in GetEffectiveSubResourceProperties(sub))
                {
                    EnqueueFromText(kvp.Value);
                }
            }
        }

        // 2. Compute canonical fully-expanded string per reachable sub-resource (for identical deduplication)
        foreach (string id in reachableSubIds)
        {
            _subIdToCanonicalKey[id] = ComputeCanonicalSubResource(id, new HashSet<string>(StringComparer.Ordinal));
        }

        // 3. Count references to each canonical key across nodes + unique canonical sub-resources
        var refCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var canonicalRepId = new Dictionary<string, string>(StringComparer.Ordinal);
        var canonicalOrder = new List<string>();

        foreach (string id in reachableSubIds)
        {
            string key = _subIdToCanonicalKey[id];
            if (!canonicalRepId.ContainsKey(key))
            {
                canonicalRepId[key] = id;
                canonicalOrder.Add(key);
            }
        }

        void CountInExpression(string? expr)
        {
            if (string.IsNullOrEmpty(expr)) return;
            foreach (Match m in SubResourceRefRegex.Matches(expr))
            {
                string id = m.Groups[1].Value;
                if (_subIdToCanonicalKey.TryGetValue(id, out string? key))
                {
                    refCounts[key] = refCounts.GetValueOrDefault(key) + 1;
                }
            }
        }

        void CountInNodes(IEnumerable<GdNode> nodes)
        {
            foreach (var n in nodes)
            {
                foreach (var kvp in n.Properties)
                {
                    CountInExpression(kvp.Value);
                }
                CountInNodes(n.Children);
            }
        }

        CountInNodes(_rootNodes);
        // Count references from each unique canonical sub-resource definition (not multiplied by duplicates)
        foreach (string key in canonicalOrder)
        {
            var sub = _subById[canonicalRepId[key]];
            foreach (var kvp in GetEffectiveSubResourceProperties(sub))
            {
                CountInExpression(kvp.Value);
            }
        }

        // 4. Promote canonical sub-resources referenced >= 2 times, or large non-ArrayMesh / unstripped definitions
        int defIndex = 0;
        var promotedKeys = new List<string>();
        foreach (string key in canonicalOrder)
        {
            int count = refCounts.GetValueOrDefault(key);
            var repSub = _subById[canonicalRepId[key]];
            bool isArrayMesh = string.Equals(repSub.Type, "ArrayMesh", StringComparison.Ordinal);
            if (count >= 2 || (!isArrayMesh && key.Length > 160) || (!_options.StripGeometryBlobs && key.Length > 240))
            {
                string alias = "$D" + defIndex.ToString(CultureInfo.InvariantCulture);
                defIndex++;
                _canonicalToDefAlias[key] = alias;
                promotedKeys.Add(key);
            }
        }

        // 5. Render promoted definitions (referencing other promoted defs via $D alias)
        foreach (string key in promotedKeys)
        {
            string alias = _canonicalToDefAlias[key];
            var sub = _subById[canonicalRepId[key]];
            string body = FormatSubResourceBody(sub, new HashSet<string>(StringComparer.Ordinal) { sub.Id }, allowDefAliases: true, trackExtUsage: true);
            _defsOutput.Add((alias, body));
        }
    }

    private string ComputeCanonicalSubResource(string id, HashSet<string> visiting)
    {
        if (!_subById.TryGetValue(id, out var sub)) return $"SubResource(\"{id}\")";
        if (!visiting.Add(id)) return $"$Cycle({AbbreviateType(sub.Type)})";
        try
        {
            return FormatSubResourceBody(sub, visiting, allowDefAliases: false, trackExtUsage: false);
        }
        finally
        {
            visiting.Remove(id);
        }
    }

    private IEnumerable<KeyValuePair<string, string>> GetEffectiveSubResourceProperties(GdSubResource sub)
    {
        bool isArrayMesh = string.Equals(sub.Type, "ArrayMesh", StringComparison.Ordinal);
        bool isAnimation = string.Equals(sub.Type, "Animation", StringComparison.Ordinal);

        foreach (var kvp in sub.Properties)
        {
            if (isArrayMesh && _options.StripGeometryBlobs && kvp.Key == "shadow_mesh")
            {
                continue;
            }
            if (isAnimation && _options.StripGeometryBlobs && kvp.Key.StartsWith("tracks/", StringComparison.Ordinal))
            {
                continue;
            }
            yield return kvp;
        }
    }

    private string FormatSubResourceBody(GdSubResource sub, HashSet<string> visiting, bool allowDefAliases, bool trackExtUsage)
    {
        string typeAbbr = AbbreviateType(sub.Type);

        if (string.Equals(sub.Type, "AnimationLibrary", StringComparison.Ordinal))
        {
            if (sub.Properties.TryGetValue("_data", out string? dataVal) && IsEmptyDict(dataVal) && sub.Properties.Count == 1)
            {
                return "AnimationLibrary{empty}";
            }
        }

        if (string.Equals(sub.Type, "Animation", StringComparison.Ordinal) && _options.StripGeometryBlobs)
        {
            var trackIndices = new HashSet<string>(StringComparer.Ordinal);
            foreach (string key in sub.Properties.Keys)
            {
                Match trackMatch = AnimationTrackKeyRegex.Match(key);
                if (trackMatch.Success)
                {
                    trackIndices.Add(trackMatch.Groups[1].Value);
                }
            }

            var parts = new List<string>(4);
            if (sub.Properties.TryGetValue("resource_name", out string? rName))
            {
                parts.Add("name:" + FormatValue(rName, visiting, allowDefAliases, trackExtUsage));
            }
            if (sub.Properties.TryGetValue("length", out string? lenVal))
            {
                parts.Add("len:" + CleanFloat(lenVal));
            }
            if (sub.Properties.TryGetValue("loop_mode", out string? loopVal) && CleanFloat(loopVal) != "0")
            {
                parts.Add("loop:" + CleanFloat(loopVal));
            }
            parts.Add("tracks:" + trackIndices.Count.ToString(CultureInfo.InvariantCulture));
            return $"Animation{{{string.Join(", ", parts)}}}";
        }

        var formattedProps = new List<string>();
        bool isArrayMesh = string.Equals(sub.Type, "ArrayMesh", StringComparison.Ordinal);

        foreach (var kvp in sub.Properties)
        {
            if (isArrayMesh && _options.StripGeometryBlobs && kvp.Key == "shadow_mesh")
            {
                continue;
            }
            if (isArrayMesh && kvp.Key == "blend_shape_mode" && kvp.Value.Trim() == "0")
            {
                continue;
            }
            if (isArrayMesh && _options.StripGeometryBlobs && kvp.Key == "_surfaces")
            {
                AppendArrayMeshSurfaces(kvp.Value, formattedProps, visiting, allowDefAliases, trackExtUsage);
                continue;
            }

            AppendFormattedProperty(kvp.Key, kvp.Value, formattedProps, visiting, allowDefAliases, trackExtUsage);
        }

        return $"{typeAbbr}{{{string.Join(", ", formattedProps)}}}";
    }

    private void AppendArrayMeshSurfaces(string rawValue, List<string> targetProps, HashSet<string> visiting, bool allowDefAliases, bool trackExtUsage)
    {
        var surfaceBlocks = ExtractTopLevelDictBlocks(rawValue);
        int surfaceCount = surfaceBlocks.Count > 0 ? surfaceBlocks.Count : (rawValue.Trim().Length > 2 ? 1 : 0);
        targetProps.Add($"surfaces:{surfaceCount}");

        var materials = new List<string>();
        foreach (string block in surfaceBlocks)
        {
            if (TryExtractDictField(block, "material", out string rawMat) && !string.Equals(rawMat.Trim(), "null", StringComparison.Ordinal))
            {
                string formattedMat = FormatValue(rawMat, visiting, allowDefAliases, trackExtUsage);
                if (!materials.Contains(formattedMat, StringComparer.Ordinal))
                {
                    materials.Add(formattedMat);
                }
            }
        }

        if (materials.Count == 1)
        {
            targetProps.Add($"mat:{materials[0]}");
        }
        else if (materials.Count > 1)
        {
            targetProps.Add($"mats:[{string.Join(",", materials)}]");
        }
    }

    private static List<string> ExtractTopLevelDictBlocks(string arrayText)
    {
        var blocks = new List<string>();
        int startBracket = arrayText.IndexOf('[');
        if (startBracket < 0) return blocks;

        bool inString = false;
        int braceDepth = 0;
        int bracketDepth = 0;
        int parenDepth = 0;
        int currentStart = -1;

        for (int i = startBracket; i < arrayText.Length; i++)
        {
            char c = arrayText[i];
            if (inString)
            {
                if (c == '\\' && i + 1 < arrayText.Length)
                {
                    i++;
                    continue;
                }
                if (c == '"') inString = false;
                continue;
            }

            if (c == '"')
            {
                inString = true;
                continue;
            }

            if (c == '[') bracketDepth++;
            else if (c == ']' && bracketDepth > 0) bracketDepth--;
            else if (c == '(') parenDepth++;
            else if (c == ')' && parenDepth > 0) parenDepth--;
            else if (c == '{')
            {
                if (bracketDepth == 1 && parenDepth == 0 && braceDepth == 0)
                {
                    currentStart = i;
                }
                braceDepth++;
            }
            else if (c == '}')
            {
                if (braceDepth > 0) braceDepth--;
                if (bracketDepth == 1 && parenDepth == 0 && braceDepth == 0 && currentStart >= 0)
                {
                    blocks.Add(arrayText.Substring(currentStart, i - currentStart + 1));
                    currentStart = -1;
                }
            }
        }

        return blocks;
    }

    private static bool TryExtractDictField(string dictBlock, string fieldName, out string value)
    {
        value = string.Empty;
        string needle = $"\"{fieldName}\"";
        int i = 0;
        int len = dictBlock.Length;
        bool inString = false;
        int braceDepth = 0;
        int bracketDepth = 0;
        int parenDepth = 0;

        while (i < len)
        {
            char c = dictBlock[i];
            if (inString)
            {
                if (c == '\\' && i + 1 < len)
                {
                    i += 2;
                    continue;
                }
                if (c == '"') inString = false;
                i++;
                continue;
            }

            if (c == '"')
            {
                if (braceDepth == 1 && bracketDepth == 0 && parenDepth == 0 &&
                    dictBlock.AsSpan(i).StartsWith(needle, StringComparison.Ordinal))
                {
                    int afterKey = i + needle.Length;
                    while (afterKey < len && char.IsWhiteSpace(dictBlock[afterKey])) afterKey++;
                    if (afterKey < len && dictBlock[afterKey] == ':')
                    {
                        int valStart = afterKey + 1;
                        while (valStart < len && char.IsWhiteSpace(dictBlock[valStart])) valStart++;
                        int valEnd = FindDictValueEnd(dictBlock, valStart);
                        value = dictBlock.Substring(valStart, valEnd - valStart).Trim();
                        return true;
                    }
                }
                inString = true;
                i++;
                continue;
            }

            if (c == '{') braceDepth++;
            else if (c == '}' && braceDepth > 0) braceDepth--;
            else if (c == '[') bracketDepth++;
            else if (c == ']' && bracketDepth > 0) bracketDepth--;
            else if (c == '(') parenDepth++;
            else if (c == ')' && parenDepth > 0) parenDepth--;
            i++;
        }

        return false;
    }

    private static int FindDictValueEnd(string dictBlock, int start)
    {
        bool inString = false;
        int braceDepth = 0;
        int bracketDepth = 0;
        int parenDepth = 0;

        for (int i = start; i < dictBlock.Length; i++)
        {
            char c = dictBlock[i];
            if (inString)
            {
                if (c == '\\' && i + 1 < dictBlock.Length)
                {
                    i++;
                    continue;
                }
                if (c == '"') inString = false;
                continue;
            }

            if (c == '"')
            {
                inString = true;
            }
            else if (c == '{') braceDepth++;
            else if (c == '[') bracketDepth++;
            else if (c == '(') parenDepth++;
            else if (c == '}')
            {
                if (braceDepth == 0 && bracketDepth == 0 && parenDepth == 0) return i;
                if (braceDepth > 0) braceDepth--;
            }
            else if (c == ']' && bracketDepth > 0) bracketDepth--;
            else if (c == ')' && parenDepth > 0) parenDepth--;
            else if (c == ',' && braceDepth == 0 && bracketDepth == 0 && parenDepth == 0)
            {
                return i;
            }
        }

        return dictBlock.Length;
    }

    private void OptimizeTree(List<GdNode> nodes)
    {
        if (nodes.Count == 0) return;

        foreach (var node in nodes)
        {
            OptimizeTree(node.Children);
        }

        var optimizedList = new List<GdNode>();
        int i = 0;
        while (i < nodes.Count)
        {
            GdNode current = nodes[i];
            int j = i + 1;
            while (j < nodes.Count && AreNodesStructurallyEqual(current, nodes[j], ignoreRootNameAndTransform: true))
            {
                j++;
            }

            int count = j - i;
            if (count >= 3 || (count >= 2 && current.Children.Count >= 2))
            {
                var groupNode = new GdNode
                {
                    Name = current.Type ?? current.Name,
                    Type = current.Type,
                    InstanceExpr = current.InstanceExpr,
                    GroupsExpr = current.GroupsExpr,
                    UniqueInOwner = current.UniqueInOwner,
                    IsGroupPlaceholder = true
                };

                foreach (var kvp in current.Properties)
                {
                    if (!TransformPropertyKeys.Contains(kvp.Key))
                    {
                        groupNode.Properties[kvp.Key] = kvp.Value;
                    }
                }
                groupNode.Signals.AddRange(current.Signals);
                groupNode.Children.AddRange(current.Children);

                for (int k = i; k < j; k++)
                {
                    groupNode.GroupedMembers.Add(nodes[k]);
                }

                optimizedList.Add(groupNode);
                i = j;
            }
            else
            {
                optimizedList.Add(current);
                i++;
            }
        }

        nodes.Clear();
        nodes.AddRange(optimizedList);
    }

    private bool AreNodesStructurallyEqual(GdNode a, GdNode b, bool ignoreRootNameAndTransform)
    {
        if (ignoreRootNameAndTransform && (a.IsImportedPlaceholder || b.IsImportedPlaceholder)) return false;
        if (a.IsGroupPlaceholder || b.IsGroupPlaceholder) return false;
        if (!ignoreRootNameAndTransform && !string.Equals(a.Name, b.Name, StringComparison.Ordinal)) return false;
        if (a.Type != b.Type) return false;
        if (a.UniqueInOwner != b.UniqueInOwner) return false;

        string instA = FormatExprWithoutTracking(a.InstanceExpr);
        string instB = FormatExprWithoutTracking(b.InstanceExpr);
        if (!string.Equals(instA, instB, StringComparison.Ordinal)) return false;

        string grpA = FormatGroupsExpr(a.GroupsExpr);
        string grpB = FormatGroupsExpr(b.GroupsExpr);
        if (!string.Equals(grpA, grpB, StringComparison.Ordinal)) return false;

        if (!a.Signals.SequenceEqual(b.Signals, StringComparer.Ordinal)) return false;

        var keys = new HashSet<string>(
            ignoreRootNameAndTransform
                ? a.Properties.Keys.Where(k => !TransformPropertyKeys.Contains(k))
                : a.Properties.Keys,
            StringComparer.Ordinal);
        keys.UnionWith(
            ignoreRootNameAndTransform
                ? b.Properties.Keys.Where(k => !TransformPropertyKeys.Contains(k))
                : b.Properties.Keys);

        foreach (string key in keys)
        {
            bool hasA = a.Properties.TryGetValue(key, out string? v1);
            bool hasB = b.Properties.TryGetValue(key, out string? v2);
            bool skipA = !hasA || ShouldSkipNodeProperty(a, key, v1!);
            bool skipB = !hasB || ShouldSkipNodeProperty(b, key, v2!);

            if (skipA && skipB) continue;
            if (skipA != skipB) return false;

            if (!string.Equals(FormatExprWithoutTracking(v1), FormatExprWithoutTracking(v2), StringComparison.Ordinal))
            {
                return false;
            }
        }

        if (a.Children.Count != b.Children.Count) return false;
        for (int k = 0; k < a.Children.Count; k++)
        {
            if (!AreNodesStructurallyEqual(a.Children[k], b.Children[k], ignoreRootNameAndTransform: false))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ShouldSkipNodeProperty(GdNode node, string key, string rawVal)
    {
        if (string.Equals(node.Type, "Skeleton3D", StringComparison.Ordinal) ||
            string.Equals(node.Name, "Skeleton3D", StringComparison.Ordinal))
        {
            if (SkeletonBoneEnabledRegex.IsMatch(key) &&
                rawVal.Trim().Equals("true", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (SkeletonBoneRotationRegex.IsMatch(key))
            {
                return TryFormatVectorOrColor(rawVal, out string formattedRot) &&
                       string.Equals(formattedRot, "[0,0,0,1]", StringComparison.Ordinal);
            }

            if (SkeletonBoneScaleRegex.IsMatch(key))
            {
                return TryFormatVectorOrColor(rawVal, out string formattedScale) &&
                       string.Equals(formattedScale, "[1,1,1]", StringComparison.Ordinal);
            }
        }

        return false;
    }

    private string FormatExprWithoutTracking(string? expr)
    {
        if (string.IsNullOrEmpty(expr)) return string.Empty;
        return FormatValue(expr, new HashSet<string>(StringComparer.Ordinal), allowDefAliases: true, trackExtUsage: false);
    }

    private void PrintNode(GdNode node, string indent, StringBuilder sb)
    {
        if (node.IsGroupPlaceholder)
        {
            PrintGroupNode(node, indent, sb);
            return;
        }

        if (TryFormatCompactCollisionWrapper(node, out string compactWrapper))
        {
            sb.Append(indent).Append(compactWrapper);
            return;
        }

        sb.Append(indent);
        if (node.UniqueInOwner) sb.Append('%');

        if (node.Name == "ROOT")
        {
            sb.Append("ROOT");
        }
        else
        {
            sb.Append(node.Name);
        }

        if (!string.IsNullOrEmpty(node.Type) && node.Name != node.Type)
        {
            sb.Append(" (").Append(AbbreviateType(node.Type)).Append(')');
        }

        sb.Append(" {");

        var props = new List<string>();
        if (!string.IsNullOrEmpty(node.InstanceExpr))
        {
            props.Add("inst:" + FormatValue(node.InstanceExpr, new HashSet<string>(StringComparer.Ordinal), allowDefAliases: true, trackExtUsage: true));
        }
        if (!string.IsNullOrEmpty(node.GroupsExpr))
        {
            props.Add("groups:" + FormatGroupsExpr(node.GroupsExpr));
        }
        foreach (var entry in node.Properties)
        {
            if (ShouldSkipNodeProperty(node, entry.Key, entry.Value)) continue;
            AppendFormattedProperty(entry.Key, entry.Value, props, new HashSet<string>(StringComparer.Ordinal), allowDefAliases: true, trackExtUsage: true);
        }
        foreach (string sig in node.Signals)
        {
            props.Add("$Sig:" + sig);
        }

        if (props.Count > 0)
        {
            sb.Append(' ').Append(string.Join(", ", props));
        }

        if (node.Children.Count > 0)
        {
            if (props.Count > 0) sb.Append(',');
            sb.Append('\n').Append(indent).Append("  children: [\n");
            for (int k = 0; k < node.Children.Count; k++)
            {
                PrintNode(node.Children[k], indent + "    ", sb);
                if (k < node.Children.Count - 1) sb.Append(',');
                sb.Append('\n');
            }
            sb.Append(indent).Append("  ]");
        }
        else if (props.Count > 0)
        {
            sb.Append(' ');
        }

        sb.Append('}');
    }

    private bool TryFormatCompactCollisionWrapper(GdNode node, out string singleLine)
    {
        singleLine = string.Empty;
        if (node.IsGroupPlaceholder) return false;
        if (!string.Equals(node.Type, "StaticBody3D", StringComparison.Ordinal) &&
            !string.Equals(node.Name, "StaticBody3D", StringComparison.Ordinal))
        {
            return false;
        }
        if (node.Properties.Count != 0 ||
            node.Signals.Count != 0 ||
            !string.IsNullOrEmpty(node.InstanceExpr) ||
            !string.IsNullOrEmpty(node.GroupsExpr) ||
            node.UniqueInOwner ||
            node.Children.Count != 1)
        {
            return false;
        }

        GdNode child = node.Children[0];
        if (child.IsImportedPlaceholder || child.IsGroupPlaceholder) return false;
        if (!string.Equals(child.Type, "CollisionShape3D", StringComparison.Ordinal) &&
            !string.Equals(child.Name, "CollisionShape3D", StringComparison.Ordinal))
        {
            return false;
        }
        if (child.Children.Count != 0) return false;

        var childSb = new StringBuilder();
        PrintNode(child, "", childSb);
        string formattedChild = childSb.ToString();
        if (formattedChild.Contains('\n') || formattedChild.Length > 88)
        {
            return false;
        }

        singleLine = $"{node.Name} {{ {formattedChild} }}";
        return true;
    }

    private void PrintGroupNode(GdNode group, string indent, StringBuilder sb)
    {
        sb.Append(indent).Append("@Group(").Append(group.GroupedMembers.Count).Append(')');
        if (!string.IsNullOrEmpty(group.Type))
        {
            sb.Append(' ').Append(AbbreviateType(group.Type));
        }

        var sharedMeta = new List<string>();
        if (!string.IsNullOrEmpty(group.InstanceExpr))
        {
            sharedMeta.Add("inst:" + FormatValue(group.InstanceExpr, new HashSet<string>(StringComparer.Ordinal), allowDefAliases: true, trackExtUsage: true));
        }
        if (!string.IsNullOrEmpty(group.GroupsExpr))
        {
            sharedMeta.Add("groups:" + FormatGroupsExpr(group.GroupsExpr));
        }
        foreach (var entry in group.Properties)
        {
            if (ShouldSkipNodeProperty(group, entry.Key, entry.Value)) continue;
            AppendFormattedProperty(entry.Key, entry.Value, sharedMeta, new HashSet<string>(StringComparer.Ordinal), allowDefAliases: true, trackExtUsage: true);
        }
        foreach (string sig in group.Signals)
        {
            sharedMeta.Add("$Sig:" + sig);
        }

        if (sharedMeta.Count > 0)
        {
            sb.Append(" (").Append(string.Join(", ", sharedMeta)).Append(')');
        }

        sb.Append(" {\n");

        foreach (var member in group.GroupedMembers)
        {
            sb.Append(indent).Append("  ");
            if (member.UniqueInOwner) sb.Append('%');
            sb.Append(member.Name);

            var transformParts = new List<string>();
            foreach (var entry in member.Properties)
            {
                if (TransformPropertyKeys.Contains(entry.Key))
                {
                    AppendFormattedProperty(entry.Key, entry.Value, transformParts, new HashSet<string>(StringComparer.Ordinal), allowDefAliases: true, trackExtUsage: true);
                }
            }

            if (transformParts.Count > 0)
            {
                sb.Append(" @ ").Append(string.Join(" ", transformParts));
            }
            sb.Append('\n');
        }

        if (group.Children.Count > 0)
        {
            sb.Append(indent).Append("  children: [\n");
            for (int k = 0; k < group.Children.Count; k++)
            {
                PrintNode(group.Children[k], indent + "    ", sb);
                if (k < group.Children.Count - 1) sb.Append(',');
                sb.Append('\n');
            }
            sb.Append(indent).Append("  ]\n");
        }

        sb.Append(indent).Append('}');
    }

    private void AppendFormattedProperty(
        string key,
        string rawValue,
        List<string> targetProps,
        HashSet<string> visiting,
        bool allowDefAliases,
        bool trackExtUsage)
    {
        if (key == "transform" && TryFormatTransform3D(rawValue, out string? posPart, out string? rotPart, out string? scalePart))
        {
            if (posPart != null) targetProps.Add(posPart);
            if (rotPart != null) targetProps.Add(rotPart);
            if (scalePart != null) targetProps.Add(scalePart);
            return;
        }

        string shortKey = ShortenKey(key);
        string formattedVal = FormatValue(rawValue, visiting, allowDefAliases, trackExtUsage);
        targetProps.Add(shortKey + ":" + formattedVal);
    }

    private string FormatValue(string rawVal, HashSet<string> visiting, bool allowDefAliases, bool trackExtUsage)
    {
        if (rawVal == null) return "null";
        string val = rawVal.Trim();

        // Single standalone Vector / Color / Quaternion
        if (TryFormatVectorOrColor(val, out string vectorFormatted))
        {
            return vectorFormatted;
        }

        // Single Transform3D if evaluated directly
        if (TryFormatTransform3D(val, out string? posPart, out string? rotPart, out string? scalePart))
        {
            var tParts = new List<string>(3);
            if (posPart != null) tParts.Add(posPart);
            if (rotPart != null) tParts.Add(rotPart);
            if (scalePart != null) tParts.Add(scalePart);
            return string.Join(" ", tParts);
        }

        // NodePath("...") -> @"..."
        Match npMatch = NodePathRegex.Match(val);
        if (npMatch.Success)
        {
            return "@" + EscapeNewlinesInQuotedStrings(npMatch.Groups[1].Value.Trim());
        }

        // StringName &"foo"
        Match snMatch = StringNameRegex.Match(val);
        if (snMatch.Success)
        {
            return "&" + EscapeNewlinesInQuotedStrings(snMatch.Groups[1].Value);
        }

        // Replace Packed*Array blobs (if enabled)
        if (_options.StripGeometryBlobs)
        {
            val = ReplacePackedArrays(val, stripBlobs: true);
        }

        // Replace ExtResource("id") anywhere in the value
        val = ExtResourceRefRegex.Replace(val, m =>
        {
            string id = m.Groups[1].Value;
            if (_extById.TryGetValue(id, out var entry))
            {
                if (trackExtUsage) _usedExtAliases.Add(entry.Alias);
                return entry.Alias;
            }
            return m.Value;
        });

        // Replace SubResource("id") anywhere in the value
        val = SubResourceRefRegex.Replace(val, m =>
        {
            string id = m.Groups[1].Value;
            if (allowDefAliases &&
                _subIdToCanonicalKey.TryGetValue(id, out string? canonicalKey) &&
                _canonicalToDefAlias.TryGetValue(canonicalKey, out string? defAlias))
            {
                return defAlias;
            }
            if (_subById.TryGetValue(id, out var sub))
            {
                if (!visiting.Add(id)) return $"$Cycle({AbbreviateType(sub.Type)})";
                try
                {
                    return FormatSubResourceBody(sub, visiting, allowDefAliases, trackExtUsage);
                }
                finally
                {
                    visiting.Remove(id);
                }
            }
            return m.Value;
        });

        // Quoted string literal (preserve escaped newlines inside single line)
        if (val.StartsWith('"'))
        {
            return EscapeNewlinesInQuotedStrings(val);
        }

        // Plain numeric scalar
        if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            return CleanFloat(val);
        }

        // Collapse multi-line whitespace outside strings in dictionaries/arrays
        if (val.Contains('\n'))
        {
            return CollapseMultilineOutsideStrings(val);
        }

        return val;
    }

    private static bool TryFormatVectorOrColor(string rawVal, out string formatted)
    {
        Match vecMatch = VectorOrColorRegex.Match(rawVal.Trim());
        if (vecMatch.Success)
        {
            var parts = vecMatch.Groups[2].Value.Split(',');
            formatted = "[" + string.Join(",", parts.Select(CleanFloat)) + "]";
            return true;
        }
        formatted = string.Empty;
        return false;
    }

    private static string ReplacePackedArrays(string text, bool stripBlobs)
    {
        if (!stripBlobs || !text.Contains("Packed", StringComparison.Ordinal)) return text;

        var sb = new StringBuilder(text.Length);
        int i = 0;
        int len = text.Length;
        bool inString = false;

        while (i < len)
        {
            char c = text[i];
            if (inString)
            {
                sb.Append(c);
                if (c == '\\' && i + 1 < len)
                {
                    i++;
                    sb.Append(text[i]);
                }
                else if (c == '"')
                {
                    inString = false;
                }
                i++;
                continue;
            }

            if (c == '"')
            {
                inString = true;
                sb.Append(c);
                i++;
                continue;
            }

            if (c == 'P')
            {
                Match m = PackedArrayPrefixRegex.Match(text, i);
                if (m.Success && m.Index == i)
                {
                    string kind = m.Groups[1].Value;
                    int openParen = i + m.Length - 1;
                    int closeParen = FindMatchingParen(text, openParen);
                    if (closeParen > openParen)
                    {
                        string inside = text.Substring(openParen + 1, closeParen - openParen - 1).Trim();
                        if (TryFormatPackedArrayBlob(kind, inside, out string replacement))
                        {
                            sb.Append(replacement);
                            i = closeParen + 1;
                            continue;
                        }
                    }
                }
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    private static bool TryFormatPackedArrayBlob(string kind, string inside, out string replacement)
    {
        if (kind == "Byte")
        {
            if (inside.Length == 0)
            {
                replacement = "<Bytes[0]>";
                return true;
            }
            if (inside.StartsWith('"') && inside.EndsWith('"') && inside.Length >= 2)
            {
                string b64 = inside[1..^1].Replace("\n", "").Replace("\r", "").Replace(" ", "").Replace("\t", "");
                if (b64.Length == 0)
                {
                    replacement = "<Bytes[0]>";
                    return true;
                }
                long bytes = (b64.Length * 3L) / 4L;
                if (b64.EndsWith("==", StringComparison.Ordinal)) bytes -= 2;
                else if (b64.EndsWith("=", StringComparison.Ordinal)) bytes -= 1;
                if (bytes < 0) bytes = 0;
                replacement = $"<Bytes:{bytes}B>";
                return true;
            }
            int byteCount = CountCommaElements(inside);
            replacement = $"<Bytes[{byteCount}]>";
            return true;
        }

        if (kind == "Vector3")
        {
            int count = inside.Contains("Vector3(", StringComparison.Ordinal)
                ? CountSubstringOccurrences(inside, "Vector3(")
                : CountCommaElements(inside) / 3;
            replacement = $"<Vec3[{count}]>";
            return true;
        }

        if (kind == "Vector2")
        {
            int count = inside.Contains("Vector2(", StringComparison.Ordinal)
                ? CountSubstringOccurrences(inside, "Vector2(")
                : CountCommaElements(inside) / 2;
            replacement = $"<Vec2[{count}]>";
            return true;
        }

        var items = SplitTopLevelCsv(inside);
        int countGeneric = kind == "Color" && !inside.Contains("Color(", StringComparison.Ordinal)
            ? items.Count / 4
            : items.Count;

        if (items.Count > 12)
        {
            replacement = $"<{kind}[{countGeneric}]>";
            return true;
        }

        replacement = "[" + string.Join(",", items.Select(CleanFloat)) + "]";
        return true;
    }

    private static int CountCommaElements(string inside)
    {
        if (string.IsNullOrWhiteSpace(inside)) return 0;
        int count = 1;
        for (int i = 0; i < inside.Length; i++)
        {
            if (inside[i] == ',') count++;
        }
        return count;
    }

    private static int CountSubstringOccurrences(string text, string needle)
    {
        int count = 0;
        int idx = 0;
        while ((idx = text.IndexOf(needle, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += needle.Length;
        }
        return count;
    }

    private static List<string> SplitTopLevelCsv(string inside)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(inside)) return result;

        int start = 0;
        int depth = 0;
        for (int i = 0; i < inside.Length; i++)
        {
            char c = inside[i];
            if (c == '(' || c == '[') depth++;
            else if (c == ')' || c == ']')
            {
                if (depth > 0) depth--;
            }
            else if (c == ',' && depth == 0)
            {
                string part = inside[start..i].Trim();
                if (part.Length > 0) result.Add(part);
                start = i + 1;
            }
        }

        string tail = inside[start..].Trim();
        if (tail.Length > 0) result.Add(tail);
        return result;
    }

    private static bool TryFormatTransform3D(string val, out string? posPart, out string? rotPart, out string? scalePart)
    {
        posPart = null;
        rotPart = null;
        scalePart = null;

        Match m = Transform3DRegex.Match(val.Trim());
        if (!m.Success) return false;

        string[] parts = m.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 12) return false;

        double[] nums = new double[12];
        for (int i = 0; i < 12; i++)
        {
            if (!double.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out nums[i]))
            {
                return false;
            }
        }

        double m00 = nums[0], m01 = nums[1], m02 = nums[2];
        double m10 = nums[3], m11 = nums[4], m12 = nums[5];
        double m20 = nums[6], m21 = nums[7], m22 = nums[8];
        double tx = nums[9], ty = nums[10], tz = nums[11];

        double sx = Math.Sqrt(m00 * m00 + m10 * m10 + m20 * m20);
        double sy = Math.Sqrt(m01 * m01 + m11 * m11 + m21 * m21);
        double sz = Math.Sqrt(m02 * m02 + m12 * m12 + m22 * m22);

        double r00 = sx > 1e-6 ? m00 / sx : 1.0;
        double r10 = sx > 1e-6 ? m10 / sx : 0.0;
        double r20 = sx > 1e-6 ? m20 / sx : 0.0;
        double r01 = sy > 1e-6 ? m01 / sy : 0.0;
        double r11 = sy > 1e-6 ? m11 / sy : 1.0;
        double r21 = sy > 1e-6 ? m21 / sy : 0.0;
        double r02 = sz > 1e-6 ? m02 / sz : 0.0;
        double r12 = sz > 1e-6 ? m12 / sz : 0.0;
        double r22 = sz > 1e-6 ? m22 / sz : 1.0;

        // Avoid unused warnings on normalized Y column (kept for matrix completeness)
        _ = r01;
        _ = r21;

        double rxRad = Math.Asin(Math.Clamp(-r12, -1.0, 1.0));
        double ryRad;
        double rzRad;
        if (Math.Abs(r12) < 0.9999)
        {
            ryRad = Math.Atan2(r02, r22);
            rzRad = Math.Atan2(r10, r11);
        }
        else
        {
            ryRad = Math.Atan2(-r20, r00);
            rzRad = 0.0;
        }

        const double RadToDeg = 180.0 / Math.PI;
        double dx = rxRad * RadToDeg;
        double dy = ryRad * RadToDeg;
        double dz = rzRad * RadToDeg;

        if (Math.Abs(dx + 180.0) < 0.05) dx = 180.0;
        if (Math.Abs(dy + 180.0) < 0.05) dy = 180.0;
        if (Math.Abs(dz + 180.0) < 0.05) dz = 180.0;

        bool hasRot = Math.Max(Math.Abs(dx), Math.Max(Math.Abs(dy), Math.Abs(dz))) > 0.05;
        bool hasScale = Math.Max(Math.Abs(sx - 1.0), Math.Max(Math.Abs(sy - 1.0), Math.Abs(sz - 1.0))) > 1e-3;
        bool isZeroPos = Math.Abs(tx) <= 1e-3 && Math.Abs(ty) <= 1e-3 && Math.Abs(tz) <= 1e-3;

        if (!isZeroPos || (!hasRot && !hasScale))
        {
            posPart = $"pos:[{CleanFloat(tx)},{CleanFloat(ty)},{CleanFloat(tz)}]";
        }
        if (hasRot)
        {
            rotPart = $"rot:[{CleanFloat(dx)},{CleanFloat(dy)},{CleanFloat(dz)}]";
        }
        if (hasScale)
        {
            scalePart = $"scale:[{CleanFloat(sx)},{CleanFloat(sy)},{CleanFloat(sz)}]";
        }

        return true;
    }

    private string FormatGroupsExpr(string? groupsExpr)
    {
        if (string.IsNullOrWhiteSpace(groupsExpr)) return string.Empty;
        return CollapseMultilineOutsideStrings(groupsExpr.Trim()).Replace(", ", ",");
    }

    private static string EscapeNewlinesInQuotedStrings(string text)
    {
        var sb = new StringBuilder(text.Length);
        bool inString = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inString)
            {
                if (c == '\\' && i + 1 < text.Length)
                {
                    sb.Append(c).Append(text[i + 1]);
                    i++;
                    continue;
                }
                if (c == '\n')
                {
                    sb.Append("\\n");
                    continue;
                }
                if (c == '\r')
                {
                    continue;
                }
                if (c == '"')
                {
                    inString = false;
                }
                sb.Append(c);
                continue;
            }
            if (c == '"')
            {
                inString = true;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static string CollapseMultilineOutsideStrings(string text)
    {
        var sb = new StringBuilder(text.Length);
        bool inString = false;
        bool pendingSpace = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inString)
            {
                if (c == '\\' && i + 1 < text.Length)
                {
                    sb.Append(c).Append(text[i + 1]);
                    i++;
                    continue;
                }
                if (c == '\n')
                {
                    sb.Append("\\n");
                    continue;
                }
                if (c == '\r') continue;
                if (c == '"') inString = false;
                sb.Append(c);
                continue;
            }

            if (c == ' ' || c == '\t' || c == '\n' || c == '\r')
            {
                pendingSpace = sb.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                if (sb.Length > 0 && sb[^1] != '{' && sb[^1] != '[' && sb[^1] != '(' && c != '}' && c != ']' && c != ')')
                {
                    sb.Append(' ');
                }
                pendingSpace = false;
            }

            if (c == '"') inString = true;
            sb.Append(c);
        }

        return sb.ToString().Trim();
    }

    private static bool IsEmptyDict(string val)
    {
        string stripped = val.Replace(" ", "").Replace("\t", "").Replace("\n", "");
        return stripped == "{}";
    }

    private string AbbreviateType(string? type)
    {
        if (string.IsNullOrEmpty(type)) return "Node";
        return TypeAbbreviations.TryGetValue(type, out string? val) ? val : type;
    }

    private static string ShortenKey(string key)
    {
        return key switch
        {
            "transform" => "xt",
            "position" => "pos",
            "rotation_degrees" => "rot",
            "material_override" => "mat",
            "collision_layer" => "layer",
            "collision_mask" => "mask",
            _ => key
        };
    }

    private static string CleanFloat(string numStr)
    {
        if (double.TryParse(numStr.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
        {
            return CleanFloat(d);
        }
        return numStr.Trim();
    }

    private static string CleanFloat(double d)
    {
        if (double.IsNaN(d) || double.IsInfinity(d)) return d.ToString(CultureInfo.InvariantCulture);
        if (Math.Abs(d) < 1e-4) return "0";
        double rounded = Math.Round(d, 3);
        if (Math.Abs(rounded) < 1e-4) return "0";
        if (Math.Abs(rounded - Math.Round(rounded)) < 1e-4)
        {
            return ((long)Math.Round(rounded)).ToString(CultureInfo.InvariantCulture);
        }
        return rounded.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static bool HasBalancedOuterBracket(string header)
    {
        bool inString = false;
        int bracketDepth = 0;

        for (int i = 0; i < header.Length; i++)
        {
            char c = header[i];
            if (inString)
            {
                if (c == '\\' && i + 1 < header.Length)
                {
                    i++;
                    continue;
                }
                if (c == '"') inString = false;
                continue;
            }

            if (c == '"') inString = true;
            else if (c == '[') bracketDepth++;
            else if (c == ']')
            {
                bracketDepth--;
                if (bracketDepth == 0) return true;
            }
        }

        return false;
    }

    private static string ExtractOuterBracketContent(string header)
    {
        int start = header.IndexOf('[');
        int end = header.LastIndexOf(']');
        if (start >= 0 && end > start)
        {
            return header.Substring(start + 1, end - start - 1);
        }
        return header;
    }

    private static void ParseHeader(string inner, out string sectionType, out Dictionary<string, string> attrs)
    {
        attrs = new Dictionary<string, string>(StringComparer.Ordinal);
        int i = 0;
        int len = inner.Length;

        while (i < len && char.IsWhiteSpace(inner[i])) i++;
        int typeStart = i;
        while (i < len && !char.IsWhiteSpace(inner[i])) i++;
        sectionType = inner[typeStart..i];

        while (i < len)
        {
            while (i < len && char.IsWhiteSpace(inner[i])) i++;
            if (i >= len) break;

            int keyStart = i;
            while (i < len && inner[i] != '=' && !char.IsWhiteSpace(inner[i])) i++;
            string key = inner[keyStart..i];

            while (i < len && char.IsWhiteSpace(inner[i])) i++;
            if (i >= len || inner[i] != '=')
            {
                continue;
            }
            i++; // skip '='
            while (i < len && char.IsWhiteSpace(inner[i])) i++;

            int valStart = i;
            bool inString = false;
            int parenDepth = 0;
            int bracketDepth = 0;
            int braceDepth = 0;

            while (i < len)
            {
                char c = inner[i];
                if (inString)
                {
                    if (c == '\\' && i + 1 < len)
                    {
                        i += 2;
                        continue;
                    }
                    if (c == '"') inString = false;
                    i++;
                    continue;
                }

                if (c == '"')
                {
                    inString = true;
                }
                else if (c == '(') parenDepth++;
                else if (c == ')' && parenDepth > 0) parenDepth--;
                else if (c == '[') bracketDepth++;
                else if (c == ']' && bracketDepth > 0) bracketDepth--;
                else if (c == '{') braceDepth++;
                else if (c == '}' && braceDepth > 0) braceDepth--;
                else if (char.IsWhiteSpace(c) && parenDepth == 0 && bracketDepth == 0 && braceDepth == 0)
                {
                    break;
                }
                i++;
            }

            string val = inner[valStart..i].Trim();
            if (!string.IsNullOrEmpty(key))
            {
                attrs[key] = val;
            }
        }
    }

    private static int FindMatchingParen(string text, int openParenIndex)
    {
        int depth = 0;
        bool inString = false;
        for (int i = openParenIndex; i < text.Length; i++)
        {
            char c = text[i];
            if (inString)
            {
                if (c == '\\' && i + 1 < text.Length)
                {
                    i++;
                    continue;
                }
                if (c == '"') inString = false;
                continue;
            }
            if (c == '"') inString = true;
            else if (c == '(') depth++;
            else if (c == ')')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private static void ScanPropertyDelimiters(string text, out bool inString, out int parenDepth, out int bracketDepth, out int braceDepth)
    {
        inString = false;
        parenDepth = 0;
        bracketDepth = 0;
        braceDepth = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inString)
            {
                if (c == '\\' && i + 1 < text.Length)
                {
                    i++;
                    continue;
                }
                if (c == '"') inString = false;
                continue;
            }
            if (c == '"') inString = true;
            else if (c == '(') parenDepth++;
            else if (c == ')' && parenDepth > 0) parenDepth--;
            else if (c == '[') bracketDepth++;
            else if (c == ']' && bracketDepth > 0) bracketDepth--;
            else if (c == '{') braceDepth++;
            else if (c == '}' && braceDepth > 0) braceDepth--;
        }
    }

    private static string? CleanStr(string? s)
    {
        if (s == null) return null;
        string trimmed = s.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            return trimmed[1..^1];
        }
        return trimmed.Replace("\"", "");
    }

    private sealed record ExtResourceEntry(string Id, string Alias, string Type, string Path);
    private sealed record GdConnection(string Signal, string From, string To, string Method);

    private sealed class GdSubResource
    {
        public string Id { get; set; } = "";
        public string Type { get; set; } = "";
        public OrderedDictionary<string, string> Properties { get; } = new();
    }

    private sealed class GdNode
    {
        public string Name { get; set; } = "";
        public string? Type { get; set; }
        public string? ParentPath { get; set; }
        public string? InstanceExpr { get; set; }
        public string? GroupsExpr { get; set; }
        public bool UniqueInOwner { get; set; }
        public bool IsImportedPlaceholder { get; set; }
        public bool IsGroupPlaceholder { get; set; }
        public OrderedDictionary<string, string> Properties { get; } = new();
        public List<GdNode> Children { get; } = new();
        public List<string> Signals { get; } = new();
        public List<GdNode> GroupedMembers { get; } = new();
    }
}