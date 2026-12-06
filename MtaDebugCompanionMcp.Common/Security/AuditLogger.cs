using System.Text.Json;
using Microsoft.Extensions.Logging;
using MtaDebugCompanionMcp.Common.Configuration;

namespace MtaDebugCompanionMcp.Common.Security;

/// <summary>One security-relevant tool invocation.</summary>
public sealed record AuditRecord(
    string Tool,
    string Scope,
    string Outcome,
    string Arguments,
    long DurationMs,
    string? Caller,
    string? SessionId,
    string? RemoteAddress,
    string? UserAgent,
    string? Detail);

/// <summary>
/// Minimal append-only JSONL audit trail. Writes are serialized inside the process
/// and opened with FileShare.Read so another process can tail the file. Failures
/// are logged but never break a tool call.
/// </summary>
public sealed class AuditLogger
{
    private const int MaxTailLines = 2000;
    private const long MaxTailBytes = 2 * 1024 * 1024;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SecretRedactor _redactor;
    private readonly ILogger<AuditLogger> _logger;
    private readonly int _maxArgumentLength;

    public AuditLogger(
        MtaDebugCompanionOptions options,
        SecretRedactor redactor,
        ILogger<AuditLogger> logger)
    {
        _redactor = redactor;
        _logger = logger;
        _maxArgumentLength = Math.Clamp(options.AuditMaxArgumentLength, 64, 10_000);

        if (options.AuditLogDisabled)
        {
            Path = null;
            return;
        }

        var configured = options.AuditLogPath?.Trim();
        Path = string.IsNullOrEmpty(configured)
            ? System.IO.Path.Combine(AppContext.BaseDirectory, "logs", "mcp-audit.jsonl")
            : System.IO.Path.GetFullPath(configured, AppContext.BaseDirectory);
    }

    /// <summary>Absolute audit log path, or null when disabled.</summary>
    public string? Path { get; }

    public bool Enabled => Path is not null;

    public async Task WriteAsync(AuditRecord record)
    {
        if (Path is null)
        {
            return;
        }

        try
        {
            var line = JsonSerializer.Serialize(new
            {
                timestamp = DateTimeOffset.UtcNow.ToString("O"),
                tool = _redactor.Redact(record.Tool),
                scope = record.Scope,
                outcome = record.Outcome,
                durationMs = record.DurationMs,
                arguments = Truncate(_redactor.Redact(record.Arguments)),
                caller = record.Caller is null ? null : _redactor.Redact(record.Caller),
                sessionId = record.SessionId is null ? null : _redactor.Redact(record.SessionId),
                remoteAddress = record.RemoteAddress is null ? null : _redactor.Redact(record.RemoteAddress),
                userAgent = record.UserAgent is null ? null : _redactor.Redact(record.UserAgent),
                detail = record.Detail is null ? null : Truncate(_redactor.Redact(record.Detail)),
            });

            var directory = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                await using var stream = new FileStream(
                    Path,
                    FileMode.Append,
                    FileAccess.Write,
                    FileShare.Read,
                    bufferSize: 4096,
                    useAsync: true);
                await using var writer = new StreamWriter(stream);
                await writer.WriteLineAsync(line).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not write MCP audit log entry for {Tool}.", record.Tool);
        }
    }

    /// <summary>Returns the last <paramref name="lines"/> audit records, newest last.</summary>
    public string ReadTail(int lines)
    {
        var count = Math.Clamp(lines, 1, MaxTailLines);
        if (Path is null)
        {
            return "Audit logging is disabled (auditLogDisabled=true).";
        }

        try
        {
            if (!File.Exists(Path))
            {
                return $"(audit log is empty at {Path})";
            }

            using var stream = new FileStream(
                Path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            var start = Math.Max(0, stream.Length - MaxTailBytes);
            stream.Seek(start, SeekOrigin.Begin);
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd();
            if (start > 0)
            {
                var firstNewline = text.IndexOf('\n');
                text = firstNewline >= 0 ? text[(firstNewline + 1)..] : string.Empty;
            }

            var records = text
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .TakeLast(count)
                .Select(_redactor.Redact)
                .ToArray();

            return records.Length == 0
                ? $"(audit log is empty at {Path})"
                : string.Join('\n', records);
        }
        catch (Exception exception)
        {
            return $"Error: could not read the audit log at {Path}: {_redactor.Redact(exception.Message)}";
        }
    }

    private string Truncate(string value)
    {
        if (value.Length <= _maxArgumentLength)
        {
            return value;
        }

        return value[.._maxArgumentLength] + "…";
    }
}
