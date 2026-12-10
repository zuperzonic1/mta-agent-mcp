using System.ComponentModel;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Common.Tools;

/// <summary>
/// Compares two PNG captures without needing a native imaging dependency.
/// General-purpose: any MTA project can use it for visual regression checks.
/// </summary>
[McpServerToolType]
[Description("Compare two MTA screenshots pixel-by-pixel and report visible changes.")]
public sealed class ScreenshotComparisonTools(ScreenshotComparisonService comparison)
{
    [McpServerTool(
        Name = nameof(CompareScreenshots),
        ReadOnly = true,
        Destructive = false,
        Idempotent = true)]
    [Description("""
        Compare two PNG screenshots (for example before/after a GUI or ability
        change) and return differing pixel counts, percentage, mean difference
        and the changed bounding box. Both images must be non-interlaced 8-bit
        RGB/RGBA PNGs; the capture from Screenshot is compatible.
        threshold=0 counts any pixel change; use 2-8 to ignore compression noise.
        """)]
    public string CompareScreenshots(
        [Description("Path to the baseline PNG.")] string beforePath,
        [Description("Path to the new PNG.")] string afterPath,
        [Description("Per-channel difference treated as a change (0..255).")] int threshold = 0)
    {
        try
        {
            return comparison.Compare(beforePath, afterPath, threshold);
        }
        catch (Exception ex)
        {
            return JsonToolOutput.Serialize(new { ok = false, error = ex.Message });
        }
    }
}
