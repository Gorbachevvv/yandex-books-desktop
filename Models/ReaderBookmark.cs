namespace YandexBooksDesktop.Models;

public sealed class ReaderBookmark
{
    public int ChapterIndex { get; set; }
    public int BlockIndex { get; set; }
    public int CharOffset { get; set; }
    public string ChapterTitle { get; set; } = string.Empty;
    public string Snippet { get; set; } = string.Empty;
    public double Progress { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

// A row in the bookmarks or search list of the reader's side dialog.
public sealed class ReaderJumpItem
{
    public int ChapterIndex { get; init; }
    public int BlockIndex { get; init; }
    public int CharOffset { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Details { get; init; } = string.Empty;
    public string Trailing { get; init; } = string.Empty;
    public ReaderBookmark? Bookmark { get; init; }
}
