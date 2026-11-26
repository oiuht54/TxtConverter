using System.Collections.Generic;

namespace TxtConverter.Core.Models;

public sealed record CompressionOptions(
    bool Enabled = true,
    bool CompactWhitespace = true,
    bool OptimizeEngineScenes = true,
    bool StripGeometryBlobs = true,
    bool CompactJson = true,
    bool StripComments = false
) {
    public static CompressionOptions Disabled => new(Enabled: false);
    public static CompressionOptions DefaultMax => new();

    public string ToTelemetryString() {
        if (!Enabled) return "off";

        var active = new List<string>(5);
        if (CompactWhitespace) active.Add("ws");
        if (OptimizeEngineScenes) active.Add("scenes");
        if (StripGeometryBlobs) active.Add("blobs");
        if (CompactJson) active.Add("json");
        if (StripComments) active.Add("comments");

        return active.Count == 0
            ? "on:none"
            : "on:" + string.Join(",", active);
    }
}