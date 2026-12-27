using App.UI.Chat;

namespace App.UI.Tests;

public class ChatWindowTests
{
    private const int Total = 10_000;

    [Fact]
    public void Tail_ShowsNewestMessages()
    {
        var window = new ChatWindow();
        window.ShowTail(Total);
        Assert.Equal((Total - ChatWindow.Max, Total), (window.Start, window.End));
        window.ShowTail(10);
        Assert.Equal((0, 10), (window.Start, window.End));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5_000)]
    [InlineData(Total - 1)]
    public void ShowAround_ContainsIndexAndFillsWindow(int index)
    {
        var window = new ChatWindow();
        window.ShowAround(index, Total);
        Assert.InRange(index, window.Start, window.End - 1);
        Assert.Equal(ChatWindow.Max, window.Size);
    }

    [Fact]
    public void Extending_ReachesBothEndsWithoutGrowing()
    {
        var window = new ChatWindow();
        window.ShowTail(Total);
        while (window.ExtendOlder(pinned: false)) Assert.InRange(window.Size, 1, ChatWindow.Max);
        Assert.Equal(0, window.Start);
        while (window.ExtendNewer(Total, pinned: false)) Assert.InRange(window.Size, 1, ChatWindow.Max);
        Assert.Equal(Total, window.End);
    }

    [Fact]
    public void Pinned_KeepsSelectedRowsUntilTrimmed()
    {
        var window = new ChatWindow();
        window.ShowTail(Total);
        while (window.ExtendOlder(pinned: true)) { }
        Assert.Equal(Total, window.End);
        Assert.InRange(window.Size, ChatWindow.PinnedMax, ChatWindow.PinnedMax + ChatWindow.Chunk);

        var visible = window.Start + 1_000;
        Assert.True(window.Trim(visible));
        Assert.Equal(ChatWindow.Max, window.Size);
        Assert.InRange(visible, window.Start, window.End - 1);
    }
}
