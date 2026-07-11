namespace YandexBooksDesktop.Models;

public sealed class ReaderDocument
{
    public string BookId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public List<ReaderChapter> Chapters { get; set; } = [];

    public string ToPlainText()
    {
        return string.Join(
            "\n\n",
            Chapters.Select(chapter =>
                string.Join(
                    "\n\n",
                    chapter.Blocks
                        .Where(block => !string.IsNullOrWhiteSpace(block.Text))
                        .Select(block => block.Text.Trim()))));
    }
}

public sealed class ReaderChapter
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = string.Empty;
    public string SourcePath { get; set; } = string.Empty;
    public List<ReaderBlock> Blocks { get; set; } = [];
}

public sealed class ReaderBlock
{
    public ReaderBlockKind Kind { get; set; } = ReaderBlockKind.Paragraph;
    public string Text { get; set; } = string.Empty;
    public bool Centered { get; set; }
}

public enum ReaderBlockKind
{
    Title,
    Subtitle,
    Paragraph,
    Quote,
    ListItem,
    Separator
}

public sealed class ReaderTocItem
{
    public int ChapterIndex { get; set; }
    public int PageIndex { get; set; }
    public string Title { get; set; } = string.Empty;
    public string ProgressText { get; set; } = string.Empty;
    public bool IsCurrent { get; set; }
    public string CurrentMarker => IsCurrent ? "●" : string.Empty;

    public override string ToString()
    {
        return string.IsNullOrWhiteSpace(ProgressText) ? Title : $"{Title} · {ProgressText}";
    }
}
