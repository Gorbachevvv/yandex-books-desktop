using YandexBooksDesktop.Models;
using YandexBooksDesktop.Services;

namespace YandexBooksDesktop.Tests;

public sealed class ReaderPaginatorTests
{
    // 40 characters per line, 10 px per line, 5 px after every block.
    private sealed class FakeMeasurer : IReaderBlockMeasurer
    {
        public double MeasureHeight(ReaderBlock block)
        {
            if (block.Kind == ReaderBlockKind.Image)
            {
                return 300;
            }

            var lines = block.Kind == ReaderBlockKind.Code
                ? block.Text.Split('\n').Length
                : Math.Max(1, (int)Math.Ceiling(block.Text.Length / 40.0));
            return lines * 10 + 5;
        }
    }

    private static readonly FakeMeasurer Measurer = new();

    private static ReaderDocument Book(params string[][] chapters) => new()
    {
        Chapters = chapters.Select((blocks, i) => new ReaderChapter
        {
            Title = $"Глава {i + 1}",
            Blocks = blocks.Select(text => new ReaderBlock { Kind = ReaderBlockKind.Paragraph, Text = text }).ToList()
        }).ToList()
    };

    private static string Words(int count, string word = "слово") => string.Join(' ', Enumerable.Repeat(word, count));

    private static string Numbered(int count) => string.Join(' ', Enumerable.Range(1, count).Select(i => $"w{i}"));

    [Fact]
    public void No_page_is_taller_than_the_page_height()
    {
        var paginator = new ReaderPaginator(Book([Words(30), Words(200), Words(5), Words(80), Words(400)]));

        var pages = paginator.PaginateChapter(0, Measurer, 100);

        Assert.True(pages.Count > 5);
        Assert.All(pages, page => Assert.True(page.Blocks.Sum(Measurer.MeasureHeight) <= 100));
    }

    [Fact]
    public void Split_paragraphs_lose_no_text_and_mark_continuations()
    {
        var text = Numbered(300);
        var paginator = new ReaderPaginator(Book([text]));

        var pieces = paginator.PaginateChapter(0, Measurer, 60).SelectMany(p => p.Blocks).ToList();

        Assert.True(pieces.Count > 1);
        Assert.Equal(text, string.Join(' ', pieces.Select(b => b.Text)));
        Assert.False(pieces[0].ContinuesPrevious);
        Assert.All(pieces.Skip(1), piece => Assert.True(piece.ContinuesPrevious));
    }

    [Fact]
    public void Page_starts_point_at_their_first_character()
    {
        var text = Numbered(300);
        var paginator = new ReaderPaginator(Book([text]));

        foreach (var page in paginator.PaginateChapter(0, Measurer, 60))
        {
            Assert.StartsWith(page.Blocks[0].Text, text[page.Start.Offset..]);
        }
    }

    [Fact]
    public void Position_survives_relayout_at_another_page_size()
    {
        var paginator = new ReaderPaginator(Book([Words(50), Numbered(300), Words(120)], [Words(100)]));
        var anchor = paginator.PaginateChapter(0, Measurer, 80)[5].Start;

        var large = paginator.PaginateChapter(0, Measurer, 200);
        var index = ReaderPaginator.FindPageContaining(large, anchor);

        Assert.True(large[index].Start <= anchor);
        Assert.True(index == large.Count - 1 || anchor < large[index + 1].Start);
    }

    [Fact]
    public void Progress_round_trips_through_positions()
    {
        var paginator = new ReaderPaginator(Book([Words(100), Words(100)], [Words(200)]));

        Assert.Equal(0, paginator.ProgressOf(ReaderPosition.Start));
        Assert.Equal(50, paginator.ProgressOf(new ReaderPosition(1, 0, 0)), 1);
        var position = paginator.PositionFromProgress(75);
        Assert.Equal(1, position.Chapter);
        Assert.Equal(75, paginator.ProgressOf(position), 1);
    }

    [Fact]
    public void Clamp_fixes_stale_positions()
    {
        var paginator = new ReaderPaginator(Book([Words(10), Words(10)], [Words(10)]));

        Assert.Equal(new ReaderPosition(1, 0, 0), paginator.Clamp(new ReaderPosition(7, 3, 99)));
        Assert.Equal(new ReaderPosition(0, 1, 0), paginator.Clamp(new ReaderPosition(0, 9, 5)));
        Assert.Equal(ReaderPosition.Start, paginator.Clamp(new ReaderPosition(-1, -1, -1)));
    }

    [Fact]
    public void Image_stays_with_its_caption()
    {
        var doc = new ReaderDocument
        {
            Chapters =
            [
                new ReaderChapter
                {
                    Blocks =
                    [
                        new ReaderBlock { Kind = ReaderBlockKind.Paragraph, Text = Words(40) },
                        new ReaderBlock { Kind = ReaderBlockKind.Image, ImagePath = "x.png" },
                        new ReaderBlock { Kind = ReaderBlockKind.ImageCaption, Text = "Рисунок 1" }
                    ]
                }
            ]
        };

        var pages = new ReaderPaginator(doc).PaginateChapter(0, Measurer, 400);

        var imagePage = pages.Single(p => p.Blocks.Any(b => b.Kind == ReaderBlockKind.Image));
        Assert.Contains(imagePage.Blocks, b => b.Kind == ReaderBlockKind.ImageCaption);
    }
}
