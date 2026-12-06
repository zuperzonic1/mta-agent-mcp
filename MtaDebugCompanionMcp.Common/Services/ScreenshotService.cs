using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace MtaDebugCompanionMcp.Common.Services;

/// <summary>Options for capturing the MTA:SA game window.</summary>
public sealed record ScreenshotRequest
{
    /// <summary>Restore and foreground the window before capturing. Defaults to <c>true</c>.</summary>
    public bool Focus { get; init; } = true;

    /// <summary>Window title to match when the process lookup fails.</summary>
    public string WindowTitle { get; init; } = ScreenshotService.DefaultWindowTitle;

    /// <summary>Process name (without <c>.exe</c>) that owns the game window.</summary>
    public string ProcessName { get; init; } = ScreenshotService.DefaultProcessName;

    /// <summary>Milliseconds to wait after focusing before capture. Clamped to 0-2000.</summary>
    public int DelayMs { get; init; } = ScreenshotService.DefaultDelayMs;
}

/// <summary>Outcome of a screenshot capture attempt.</summary>
public sealed record ScreenshotResult(
    bool Success,
    string Message,
    string? Path = null,
    int Width = 0,
    int Height = 0,
    long ByteCount = 0,
    string? CapturedWindow = null,
    string? CaptureMode = null,
    byte[]? PngBytes = null);

/// <summary>
/// Captures the MTA:SA game window with an embedded PowerShell + PrintWindow
/// script and validates that the result is a real PNG.
/// </summary>
public sealed class ScreenshotService(ILogger<ScreenshotService> logger)
{
    public const string DefaultWindowTitle = "MTA: San Andreas";
    public const string DefaultProcessName = "gta_sa";
    public const int DefaultDelayMs = 150;
    public const int MinDelayMs = 0;
    public const int MaxDelayMs = 2000;

    private static readonly TimeSpan CaptureTimeout = TimeSpan.FromSeconds(30);
    private static readonly string OutputDirectory = Path.Combine(Path.GetTempPath(), "opencode");

    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<ScreenshotResult> CaptureAsync(
        ScreenshotRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Failure("Screenshot failed: window capture is only supported on Windows.");
        }

        request ??= new ScreenshotRequest();
        var focus = request.Focus;
        var processName = Normalize(request.ProcessName, DefaultProcessName);
        var windowTitle = Normalize(request.WindowTitle, DefaultWindowTitle);
        var delayMs = Math.Clamp(request.DelayMs, MinDelayMs, MaxDelayMs);

        if (!await _gate.WaitAsync(TimeSpan.FromSeconds(35), cancellationToken))
        {
            return Failure("Screenshot failed: another capture is already in progress.");
        }

        try
        {
            Directory.CreateDirectory(OutputDirectory);
            var outputPath = Path.Combine(OutputDirectory, "mta-mcp-shot.png");

            // Remove a previous capture so a failed run cannot return stale output.
            try
            {
                File.Delete(outputPath);
            }
            catch (IOException)
            {
                // The validation below will report a stale/invalid file.
            }

            var scriptPath = EnsureCaptureScript();

            var startInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-ExecutionPolicy");
            startInfo.ArgumentList.Add("Bypass");
            startInfo.ArgumentList.Add("-File");
            startInfo.ArgumentList.Add(scriptPath);
            startInfo.ArgumentList.Add("-Out");
            startInfo.ArgumentList.Add(outputPath);
            startInfo.ArgumentList.Add("-ProcessName");
            startInfo.ArgumentList.Add(processName);
            startInfo.ArgumentList.Add("-WindowTitle");
            startInfo.ArgumentList.Add(windowTitle);
            startInfo.ArgumentList.Add("-Focus");
            startInfo.ArgumentList.Add(focus ? "true" : "false");
            startInfo.ArgumentList.Add("-DelayMs");
            startInfo.ArgumentList.Add(delayMs.ToString(System.Globalization.CultureInfo.InvariantCulture));

            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Could not start powershell.exe.");

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(CaptureTimeout);

            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                TryKill(process);
                return Failure(cancellationToken.IsCancellationRequested
                    ? "Screenshot cancelled."
                    : $"Screenshot failed: capture timed out after {CaptureTimeout.TotalSeconds:0} seconds. "
                      + "MTA may be busy; retry, or lower delayMs.");
            }

            var stdout = (await stdoutTask).Trim();
            var stderr = (await stderrTask).Trim();

            if (process.ExitCode != 0)
            {
                var detail = stderr.Length > 0 ? stderr : stdout;
                logger.LogWarning("Screenshot capture failed with exit code {ExitCode}: {Detail}", process.ExitCode, detail);
                return Failure($"Screenshot failed: {detail}");
            }

            if (!File.Exists(outputPath))
            {
                return Failure($"Screenshot failed: capture script did not create '{outputPath}'. {stderr} {stdout}".Trim());
            }

            var info = ReadPngInfo(outputPath);
            if (info is null)
            {
                return Failure($"Screenshot failed: '{outputPath}' is not a valid PNG. "
                    + "The capture may have been interrupted; retry the tool.");
            }

            var fileSize = new FileInfo(outputPath).Length;
            if (fileSize < 100)
            {
                return Failure($"Screenshot failed: '{outputPath}' is too small to be a screenshot ({fileSize} bytes).");
            }

            var metadata = ParseMetadata(stdout);
            var bytes = await File.ReadAllBytesAsync(outputPath, cancellationToken);

            var capturedWindow = metadata?.WindowTitle is { Length: > 0 } title ? title : windowTitle;
            var captureMode = metadata?.Mode ?? "printwindow";
            var sizeKb = Math.Max(1, (long)Math.Round(fileSize / 1024.0));
            var message =
                $"Captured MTA window \"{capturedWindow}\" to {outputPath} "
                + $"({info.Value.Width}x{info.Value.Height}, {sizeKb} KB, {DescribeMode(captureMode)}).";

            if (!string.IsNullOrWhiteSpace(metadata?.Warning))
            {
                message += $" Warning: {metadata.Warning}";
            }

            return new ScreenshotResult(
                Success: true,
                Message: message,
                Path: outputPath,
                Width: info.Value.Width,
                Height: info.Value.Height,
                ByteCount: fileSize,
                CapturedWindow: capturedWindow,
                CaptureMode: captureMode,
                PngBytes: bytes);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Screenshot capture failed");
            return Failure($"Screenshot failed: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string Normalize(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private static string DescribeMode(string mode) => mode switch
    {
        "screen" => "PrintWindow was blank, used a foreground screen copy",
        _ => "PrintWindow"
    };

    private static ScreenshotResult Failure(string message) => new(false, message);

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Best effort only.
        }
    }

    private static string EnsureCaptureScript()
    {
        var assembly = typeof(ScreenshotService).Assembly;
        var resourceName = assembly.GetManifestResourceNames()
            .FirstOrDefault(name => name.EndsWith("capture-mta.ps1", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Embedded capture script 'capture-mta.ps1' was not found.");

        var scriptPath = Path.Combine(OutputDirectory, "mta-mcp-capture.ps1");

        using var resource = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Could not open embedded resource '{resourceName}'.");
        using var file = File.Create(scriptPath);
        resource.CopyTo(file);

        return scriptPath;
    }

    private static CaptureMetadata? ParseMetadata(string stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout))
        {
            return null;
        }

        var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            var line = lines[i];
            if (!line.StartsWith('{'))
            {
                continue;
            }

            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                return new CaptureMetadata(
                    GetString(root, "windowTitle"),
                    GetString(root, "mode"),
                    GetString(root, "warning"));
            }
            catch (JsonException)
            {
                // Not our metadata line; keep scanning upward.
            }
        }

        return null;
    }

    private static string? GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private sealed record CaptureMetadata(string? WindowTitle, string? Mode, string? Warning);

    private static (int Width, int Height)? ReadPngInfo(string path)
    {
        var header = new byte[24];
        using var stream = File.OpenRead(path);
        if (stream.Read(header, 0, header.Length) != header.Length)
        {
            return null;
        }

        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        if (!header.AsSpan(0, 8).SequenceEqual(signature) ||
            Encoding.ASCII.GetString(header, 12, 4) != "IHDR")
        {
            return null;
        }

        var width = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(16, 4));
        var height = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(20, 4));
        return width > 0 && height > 0 ? (width, height) : null;
    }
}
