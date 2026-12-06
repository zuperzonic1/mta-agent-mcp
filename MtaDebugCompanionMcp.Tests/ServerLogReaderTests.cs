using MtaDebugCompanionMcp.Common.Configuration;
using MtaDebugCompanionMcp.Common.Services;
using Xunit;

namespace MtaDebugCompanionMcp.Tests;

public class ServerLogReaderTests : IDisposable
{
    private readonly string _path = Path.Combine(
        Path.GetTempPath(),
        $"mta-mcp-server-log-{Guid.NewGuid():N}.log");

    public ServerLogReaderTests()
    {
        File.WriteAllText(_path, "one\ntwo\nthree\nfour\nfive\n");
    }

    public void Dispose()
    {
        try
        {
            File.Delete(_path);
        }
        catch (IOException)
        {
            // Best effort cleanup.
        }
    }

    private ServerLogReader Reader(string? path = null, string apiKey = "test-api-key") =>
        new(new MtaDebugCompanionOptions
        {
            ServerLogPath = path ?? _path,
            ApiKey = apiKey
        });

    [Fact]
    public void Read_page_defaults_to_the_newest_lines()
    {
        var result = Reader().ReadPage(lines: 2);

        Assert.True(result.Ok, result.Message ?? result.ErrorCode);
        Assert.Equal(2, result.Count);
        Assert.Equal(5, result.TotalLines);
        Assert.Equal(["four", "five"], result.Lines);
        Assert.Equal(3, result.Page!.Offset);
        Assert.False(result.Page.HasMore);
        Assert.False(result.WindowTruncated);
    }

    [Fact]
    public void Read_page_walks_backwards_and_forwards()
    {
        var reader = Reader();

        var newest = reader.ReadPage(lines: 2);
        var older = reader.ReadPage(lines: 2, cursor: newest.Page!.PrevCursor);
        Assert.Equal(["two", "three"], older.Lines);
        Assert.Equal(1, older.Page!.Offset);
        Assert.NotNull(older.Page.PrevCursor);
        Assert.NotNull(older.Page.NextCursor);

        var backToNewest = reader.ReadPage(lines: 2, cursor: older.Page.NextCursor);
        Assert.Equal(["four", "five"], backToNewest.Lines);

        var oldest = reader.ReadPage(lines: 2, cursor: PageCursorEncode(0));
        Assert.Equal(["one", "two"], oldest.Lines);
        Assert.Equal(0, oldest.Page!.Offset);
        Assert.Null(oldest.Page.PrevCursor);
    }

    [Fact]
    public void Read_page_rejects_an_invalid_cursor()
    {
        var result = Reader().ReadPage(lines: 2, cursor: "not-a-cursor");

        Assert.False(result.Ok);
        Assert.Equal("invalid_cursor", result.ErrorCode);
        Assert.Equal("not-a-cursor", result.Details!["cursor"]);
    }

    [Fact]
    public void Read_tail_keeps_legacy_text_shape()
    {
        var text = Reader().ReadTail(2);

        Assert.Equal("four\nfive", text);
    }

    [Fact]
    public void Empty_file_has_a_clear_text_fallback()
    {
        File.WriteAllText(_path, string.Empty);
        var reader = Reader();

        var result = reader.ReadPage(100);
        Assert.True(result.Ok);
        Assert.Empty(result.Lines!);
        Assert.Equal("(server.log is empty)", reader.ReadTail(100));
    }

    [Fact]
    public void Missing_configuration_is_a_stable_failure()
    {
        var options = new MtaDebugCompanionOptions();
        var result = new ServerLogReader(options).ReadPage(100);

        Assert.False(result.Ok);
        Assert.Equal("config_missing", result.ErrorCode);
        Assert.Contains("serverLogPath", result.Message);
    }

    [Fact]
    public void Missing_file_is_a_stable_failure()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.log");
        var result = Reader(missing).ReadPage(100);

        Assert.False(result.Ok);
        Assert.Equal("log_not_found", result.ErrorCode);
        Assert.Contains(missing, result.Message);
    }

    [Fact]
    public void Api_keys_are_redacted_from_log_lines()
    {
        const string apiKey = "super-secret-api-key";
        File.WriteAllText(_path, $"before {apiKey} after\nsecond\n");

        var result = Reader(apiKey: apiKey).ReadPage(10);

        Assert.DoesNotContain(apiKey, result.Lines!);
        Assert.Contains("<redacted-api-key>", result.Lines![0]);
    }

    [Fact]
    public void Cancellation_is_honoured_before_reading()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();

        Assert.Throws<OperationCanceledException>(
            () => Reader().ReadPage(10, cancellationToken: source.Token));
    }

    [Fact]
    public void Zero_length_windows_are_reported()
    {
        var result = Reader().ReadPage(10);

        Assert.Equal(new FileInfo(_path).Length, result.WindowBytes);
    }

    private static string PageCursorEncode(int offset) =>
        MtaDebugCompanionMcp.Common.Contracts.PageCursor.Encode(offset);
}
