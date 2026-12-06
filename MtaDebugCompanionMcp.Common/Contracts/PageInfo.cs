using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace MtaDebugCompanionMcp.Common.Contracts;

/// <summary>
/// Offset pagination metadata. Cursors are opaque to clients and encode the
/// next/previous offset as base64url <c>v1:&lt;offset&gt;</c>. They are
/// best-effort: the underlying collection can change between calls.
/// </summary>
public sealed record PageInfo
{
    [JsonPropertyName("offset")]
    public int Offset { get; init; }

    [JsonPropertyName("limit")]
    public int Limit { get; init; }

    [JsonPropertyName("returned")]
    public int Returned { get; init; }

    [JsonPropertyName("total")]
    public int Total { get; init; }

    [JsonPropertyName("hasMore")]
    public bool HasMore { get; init; }

    [JsonPropertyName("nextCursor")]
    public string? NextCursor { get; init; }

    [JsonPropertyName("prevCursor")]
    public string? PrevCursor { get; init; }

    public static PageInfo Create(int total, int offset, int limit)
    {
        total = Math.Max(0, total);
        limit = Math.Max(1, limit);
        offset = Math.Clamp(offset, 0, total);

        var returned = Math.Min(limit, total - offset);
        var hasMore = offset + returned < total;

        return new PageInfo
        {
            Offset = offset,
            Limit = limit,
            Returned = returned,
            Total = total,
            HasMore = hasMore,
            NextCursor = hasMore ? PageCursor.Encode(offset + returned) : null,
            PrevCursor = offset > 0 ? PageCursor.Encode(Math.Max(0, offset - limit)) : null
        };
    }

    public static PageInfo Tail(int total, int limit)
    {
        total = Math.Max(0, total);
        limit = Math.Max(1, limit);
        return Create(total, Math.Max(0, total - limit), limit);
    }

    public static PageInfo Head(int total, int limit) => Create(total, 0, limit);

    /// <summary>
    /// Resolves an optional cursor into an offset. Without a cursor the caller
    /// chooses head (oldest first) or tail (newest last) semantics.
    /// </summary>
    public static bool TryResolveOffset(
        string? cursor,
        int total,
        int limit,
        bool tail,
        out int offset,
        out string? error)
    {
        error = null;
        total = Math.Max(0, total);
        limit = Math.Max(1, limit);

        if (string.IsNullOrWhiteSpace(cursor))
        {
            offset = tail ? Math.Max(0, total - limit) : 0;
            return true;
        }

        if (!PageCursor.TryDecode(cursor, out offset))
        {
            error = $"Invalid pagination cursor '{cursor}'.";
            return false;
        }

        offset = Math.Clamp(offset, 0, total);
        return true;
    }
}

public static class PageCursor
{
    private const string Prefix = "v1:";

    public static string Encode(int offset)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        return Base64Url.EncodeToString(Encoding.UTF8.GetBytes($"{Prefix}{offset}"));
    }

    public static bool TryDecode(string? cursor, out int offset)
    {
        offset = 0;
        if (string.IsNullOrWhiteSpace(cursor))
        {
            return false;
        }

        try
        {
            var decoded = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(cursor.Trim()));
            if (!decoded.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return false;
            }

            return int.TryParse(
                decoded.AsSpan(Prefix.Length),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out offset) && offset >= 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
