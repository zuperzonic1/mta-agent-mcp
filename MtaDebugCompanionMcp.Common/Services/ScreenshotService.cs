using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;

namespace MtaDebugCompanionMcp.Common.Services;

/// <summary>
/// Captures the MTA:SA game window with an embedded PowerShell + PrintWindow
/// script and validates that the result is a real PNG.
/// </summary>
public sealed class ScreenshotService(ILogger<ScreenshotService> logger)
{
    private static readonly TimeSpan CaptureTimeout = TimeSpan.FromSeconds(30);
    private static readonly string OutputDirectory = Path.Combine(Path.GetTempPath(), "opencode");

    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<string> CaptureAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return "Screenshot failed: window capture is only supported on Windows.";
        }

        if (!await _gate.WaitAsync(TimeSpan.FromSeconds(35), cancellationToken))
        {
            return "Screenshot failed: another capture is already in progress.";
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
                return cancellationToken.IsCancellationRequested
                    ? "Screenshot cancelled."
                    : $"Screenshot failed: capture timed out after {CaptureTimeout.TotalSeconds:0} seconds.";
            }

            var stdout = (await stdoutTask).Trim();
            var stderr = (await stderrTask).Trim();

            if (process.ExitCode != 0)
            {
                var detail = stderr.Length > 0 ? stderr : stdout;
                logger.LogWarning("Screenshot capture failed with exit code {ExitCode}: {Detail}", process.ExitCode, detail);
                return $"Screenshot failed (exit code {process.ExitCode}): {detail}";
            }

            if (!File.Exists(outputPath))
            {
                return $"Screenshot failed: capture script did not create '{outputPath}'. {stderr} {stdout}".Trim();
            }

            var info = ReadPngInfo(outputPath);
            if (info is null)
            {
                return $"Screenshot failed: '{outputPath}' is not a valid PNG.";
            }

            var fileSize = new FileInfo(outputPath).Length;
            if (fileSize < 100)
            {
                return $"Screenshot failed: '{outputPath}' is too small to be a screenshot ({fileSize} bytes).";
            }

            return $"Captured MTA window to {outputPath} ({info.Value.Width}x{info.Value.Height}, {fileSize / 1024} KB).";
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Screenshot capture failed");
            return $"Screenshot failed: {ex.Message}";
        }
        finally
        {
            _gate.Release();
        }
    }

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
