using YandexBooksDesktop.Models;

namespace YandexBooksDesktop.Services;

/// <summary>Position inside a book: block of a chapter plus a character offset in that block.</summary>
public readonly record struct ReaderPosition(int Chapter, int Block, int Offset) : IComparable<ReaderPosition>
{
    public static ReaderPosition Start => new(0, 0, 0);

    public int CompareTo(ReaderPosition other)
    {
        var result = Chapter.CompareTo(other.Chapter);
        if (result == 0)
        {
            result = Block.CompareTo(other.Block);
        }

        return result == 0 ? Offset.CompareTo(other.Offset) : result;
    }

    public static bool operator <(ReaderPosition left, ReaderPosition right) => left.CompareTo(right) < 0;
    public static bool operator >(ReaderPosition left, ReaderPosition right) => left.CompareTo(right) > 0;
    public static bool operator <=(ReaderPosition left, ReaderPosition right) => left.CompareTo(right) <= 0;
    public static bool operator >=(ReaderPosition left, ReaderPosition right) => left.CompareTo(right) >= 0;
}

public sealed record ReaderPage(ReaderPosition Start, IReadOnlyList<ReaderBlock> Blocks);

/// <summary>Measures how tall a block renders at the current page width, font and theme.</summary>
public interface IReaderBlockMeasurer
{
    double MeasureHeight(ReaderBlock block);
}

/// <summary>
/// Splits chapters into pages using real measured heights instead of a character budget,
/// and maps positions to reading progress by character count, so the position survives
/// any change of font size or window size.
/// </summary>
public sealed class ReaderPaginator
{
    // An image counts as this many characters when computing progress.
    private const int ImageWeight = 400;

    private readonly List<List<ReaderBlock>> _chapters;
    private readonly long[] _chapterStarts;
    private readonly long _totalWeight;

    public ReaderPaginator(ReaderDocument document, Func<ReaderBlock, bool>? isRenderable = null)
    {
        Document = document;
        isRenderable ??= block => block.Kind == ReaderBlockKind.Image || !string.IsNullOrWhiteSpace(block.Text);
        _chapters = document.Chapters
            .Select(chapter => chapter.Blocks.Where(isRenderable).ToList())
            .ToList();

        _chapterStarts = new long[_chapters.Count];
        long total = 0;
        for (var i = 0; i < _chapters.Count; i++)
        {
            _chapterStarts[i] = total;
            total += _chapters[i].Sum(Weight);
        }

        _totalWeight = Math.Max(1, total);
    }

    public ReaderDocument Document { get; }

    public int ChapterCount => _chapters.Count;

    public IReadOnlyList<ReaderBlock> GetChapterBlocks(int chapter) => _chapters[chapter];

    public ReaderPosition End
    {
        get
        {
            var chapter = _chapters.Count - 1;
            return chapter < 0 ? ReaderPosition.Start : new ReaderPosition(chapter, _chapters[chapter].Count, 0);
        }
    }

    public ReaderPosition Clamp(ReaderPosition position)
    {
        if (_chapters.Count == 0)
        {
            return ReaderPosition.Start;
        }

        var chapter = Math.Clamp(position.Chapter, 0, _chapters.Count - 1);
        var blocks = _chapters[chapter];
        if (blocks.Count == 0 || position.Chapter < chapter || position.Block < 0)
        {
            return new ReaderPosition(chapter, 0, 0);
        }

        if (position.Chapter > chapter || position.Block >= blocks.Count)
        {
            return new ReaderPosition(chapter, blocks.Count - 1, 0);
        }

        var length = Weight(blocks[position.Block]);
        return position with { Offset = Math.Clamp(position.Offset, 0, Math.Max(0, length - 1)) };
    }

    public double ProgressOf(ReaderPosition position)
    {
        if (_chapters.Count == 0)
        {
            return 0;
        }

        position = Clamp(position);
        var blocks = _chapters[position.Chapter];
        long weight = _chapterStarts[position.Chapter];
        for (var i = 0; i < position.Block && i < blocks.Count; i++)
        {
            weight += Weight(blocks[i]);
        }

        weight += position.Offset;
        return Math.Clamp(weight * 100d / _totalWeight, 0, 100);
    }

    public ReaderPosition PositionFromProgress(double progress)
    {
        if (_chapters.Count == 0)
        {
            return ReaderPosition.Start;
        }

        var target = (long)Math.Round(Math.Clamp(progress, 0, 100) / 100d * _totalWeight);
        var chapter = Array.FindLastIndex(_chapterStarts, start => start <= target);
        chapter = Math.Max(0, chapter);
        while (chapter > 0 && _chapters[chapter].Count == 0)
        {
            chapter--;
        }

        var remaining = target - _chapterStarts[chapter];
        var blocks = _chapters[chapter];
        for (var i = 0; i < blocks.Count; i++)
        {
            var weight = Weight(blocks[i]);
            if (remaining < weight)
            {
                // Images and titles are atomic; text lands on the exact character.
                var offset = IsSplittable(blocks[i]) ? (int)remaining : 0;
                return new ReaderPosition(chapter, i, offset);
            }

            remaining -= weight;
        }

        return new ReaderPosition(chapter, Math.Max(0, blocks.Count - 1), 0);
    }

    public List<ReaderPage> PaginateChapter(int chapter, IReaderBlockMeasurer measurer, double pageHeight)
    {
        var pages = new List<ReaderPage>();
        var blocks = _chapters[chapter];
        var current = new List<ReaderBlock>();
        var currentStart = new ReaderPosition(chapter, 0, 0);
        var used = 0d;

        void Flush(ReaderPosition nextStart)
        {
            if (current.Count > 0)
            {
                pages.Add(new ReaderPage(currentStart, current));
            }

            current = [];
            currentStart = nextStart;
            used = 0;
        }

        for (var index = 0; index < blocks.Count; index++)
        {
            var block = blocks[index];

            // Keep an image with its caption and a code caption with its code.
            var hasAttached = index + 1 < blocks.Count
                && ((block.Kind == ReaderBlockKind.Image && blocks[index + 1].Kind == ReaderBlockKind.ImageCaption)
                    || (block.Kind == ReaderBlockKind.CodeCaption && blocks[index + 1].Kind == ReaderBlockKind.Code));
            if (hasAttached)
            {
                var pairHeight = measurer.MeasureHeight(block) + measurer.MeasureHeight(blocks[index + 1]);
                if (used + pairHeight > pageHeight && current.Count > 0 && pairHeight <= pageHeight)
                {
                    Flush(new ReaderPosition(chapter, index, 0));
                }
            }

            var offset = 0;
            while (true)
            {
                var piece = offset == 0 ? block : Slice(block, offset, int.MaxValue);
                var height = measurer.MeasureHeight(piece);
                if (used + height <= pageHeight)
                {
                    current.Add(piece);
                    used += height;
                    break;
                }

                if (IsSplittable(block))
                {
                    var fit = FitPrefix(block, offset, pageHeight - used, measurer);
                    if (fit > offset)
                    {
                        current.Add(Slice(block, offset, fit));
                        offset = block.Kind == ReaderBlockKind.Code
                            ? Math.Min(block.Text.Length, fit + 1) // keep the next line's indent
                            : SkipWhitespace(block.Text, fit);
                        Flush(new ReaderPosition(chapter, index, offset));
                        if (offset >= block.Text.Length)
                        {
                            break;
                        }

                        continue;
                    }
                }

                if (current.Count > 0)
                {
                    Flush(new ReaderPosition(chapter, index, offset));
                    continue;
                }

                // Taller than a whole page and can't be split (big image, long title): give it a page.
                current.Add(piece);
                Flush(new ReaderPosition(chapter, index + 1, 0));
                break;
            }
        }

        Flush(new ReaderPosition(chapter, blocks.Count, 0));
        if (pages.Count == 0)
        {
            pages.Add(new ReaderPage(new ReaderPosition(chapter, 0, 0), []));
        }

        return pages;
    }

    public static int FindPageContaining(IReadOnlyList<ReaderPage> pages, ReaderPosition position)
    {
        var index = 0;
        for (var i = 0; i < pages.Count; i++)
        {
            if (pages[i].Start <= position)
            {
                index = i;
            }
            else
            {
                break;
            }
        }

        return index;
    }

    private static int Weight(ReaderBlock block)
    {
        return block.Kind == ReaderBlockKind.Image ? ImageWeight : Math.Max(1, block.Text.Length);
    }

    private static bool IsSplittable(ReaderBlock block)
    {
        return block.Kind is ReaderBlockKind.Paragraph or ReaderBlockKind.Quote or ReaderBlockKind.ListItem or ReaderBlockKind.Code;
    }

    // Largest break point (exclusive end index) such that text[offset..end] fits the height.
    private static int FitPrefix(ReaderBlock block, int offset, double availableHeight, IReaderBlockMeasurer measurer)
    {
        var breaks = BreakPoints(block, offset);
        int low = 0, high = breaks.Count - 1, best = -1;
        while (low <= high)
        {
            var mid = (low + high) / 2;
            if (measurer.MeasureHeight(Slice(block, offset, breaks[mid])) <= availableHeight)
            {
                best = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return best < 0 ? offset : breaks[best];
    }

    private static List<int> BreakPoints(ReaderBlock block, int offset)
    {
        var text = block.Text;
        var separator = block.Kind == ReaderBlockKind.Code ? '\n' : ' ';
        var result = new List<int>();
        for (var i = offset + 1; i < text.Length; i++)
        {
            if (text[i] == separator && text[i - 1] != separator)
            {
                result.Add(i);
            }
        }

        return result;
    }

    private static int SkipWhitespace(string text, int index)
    {
        while (index < text.Length && char.IsWhiteSpace(text[index]))
        {
            index++;
        }

        return index;
    }

    private static ReaderBlock Slice(ReaderBlock source, int start, int end)
    {
        end = Math.Min(end, source.Text.Length);
        return new ReaderBlock
        {
            Kind = source.Kind,
            Text = source.Text[start..end].TrimEnd(),
            Centered = source.Centered,
            ImagePath = source.ImagePath,
            ImageWidth = source.ImageWidth,
            ImageHeight = source.ImageHeight,
            ImageAltText = source.ImageAltText,
            ContinuesPrevious = start > 0
        };
    }
}
