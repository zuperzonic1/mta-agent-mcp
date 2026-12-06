using MtaDebugCompanionMcp.Common.Contracts;
using Xunit;

namespace MtaDebugCompanionMcp.Tests;

public class PageInfoTests
{
    [Fact]
    public void Head_returns_first_page_with_next_cursor()
    {
        var page = PageInfo.Head(total: 10, limit: 4);

        Assert.Equal(0, page.Offset);
        Assert.Equal(4, page.Returned);
        Assert.Equal(10, page.Total);
        Assert.True(page.HasMore);
        Assert.NotNull(page.NextCursor);
        Assert.Null(page.PrevCursor);
        Assert.True(PageCursor.TryDecode(page.NextCursor, out var next));
        Assert.Equal(4, next);
    }

    [Fact]
    public void Tail_returns_newest_page_with_previous_cursor()
    {
        var page = PageInfo.Tail(total: 10, limit: 4);

        Assert.Equal(6, page.Offset);
        Assert.Equal(4, page.Returned);
        Assert.False(page.HasMore);
        Assert.Null(page.NextCursor);
        Assert.NotNull(page.PrevCursor);
        Assert.True(PageCursor.TryDecode(page.PrevCursor, out var previous));
        Assert.Equal(2, previous);
    }

    [Theory]
    [InlineData(0, 5, 10, 5)]
    [InlineData(3, 5, 10, 5)]
    [InlineData(10, 4, 10, 0)]
    [InlineData(0, 20, 10, 10)]
    public void Create_clamps_offset_and_returned(int offset, int limit, int total, int expectedReturned)
    {
        var page = PageInfo.Create(total, offset, limit);

        Assert.InRange(page.Offset, 0, total);
        Assert.Equal(expectedReturned, page.Returned);
        Assert.Equal(total, page.Total);
    }

    [Fact]
    public void Empty_collection_has_no_cursors()
    {
        var page = PageInfo.Create(0, 0, 20);

        Assert.Equal(0, page.Returned);
        Assert.False(page.HasMore);
        Assert.Null(page.NextCursor);
        Assert.Null(page.PrevCursor);
    }

    [Fact]
    public void Cursor_round_trips()
    {
        var cursor = PageCursor.Encode(42);

        Assert.True(PageCursor.TryDecode(cursor, out var offset));
        Assert.Equal(42, offset);
        // Opaque base64url, not the raw offset.
        Assert.DoesNotContain("42", cursor);
    }

    [Theory]
    [InlineData("not-a-cursor")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("djE6LTE")] // "v1:-1"
    public void Cursor_rejects_invalid_values(string? cursor)
    {
        Assert.False(PageCursor.TryDecode(cursor, out _));
    }

    [Fact]
    public void Encode_rejects_negative_offsets()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PageCursor.Encode(-1));
    }

    [Fact]
    public void Resolve_offset_uses_tail_when_cursor_is_absent()
    {
        Assert.True(PageInfo.TryResolveOffset(null, total: 9, limit: 4, tail: true, out var tailOffset, out var error));
        Assert.Null(error);
        Assert.Equal(5, tailOffset);

        Assert.True(PageInfo.TryResolveOffset(null, total: 9, limit: 4, tail: false, out var headOffset, out error));
        Assert.Null(error);
        Assert.Equal(0, headOffset);
    }

    [Fact]
    public void Resolve_offset_clamps_cursor_beyond_total()
    {
        var cursor = PageCursor.Encode(500);

        Assert.True(PageInfo.TryResolveOffset(cursor, total: 9, limit: 4, tail: false, out var offset, out _));
        Assert.Equal(9, offset);
    }

    [Fact]
    public void Resolve_offset_returns_actionable_error_for_garbage_cursor()
    {
        Assert.False(PageInfo.TryResolveOffset("garbage", total: 9, limit: 4, tail: false, out var offset, out var error));
        Assert.Equal(0, offset);
        Assert.Contains("Invalid pagination cursor", error);
    }
}
