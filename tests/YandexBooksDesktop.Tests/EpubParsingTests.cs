using YandexBooksDesktop.Models;
using YandexBooksDesktop.Services;

namespace YandexBooksDesktop.Tests;

public sealed class EpubParsingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ybd-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Chapters_follow_spine_order_with_toc_titles()
    {
        var epub = TestEpub.Build(
            ("Первая", "<p>Раз абзац.</p><p>Два абзац.</p>"),
            ("Вторая", "<p>Текст второй главы.</p>"));

        var document = new LocalLibraryStore(_root).ExtractReaderDocumentFromEpub(epub, new BookItem { Id = "b1", Title = "Книга" });

        Assert.Equal(["Первая", "Вторая"], document.Chapters.Select(c => c.Title));
        var paragraphs = document.Chapters[0].Blocks.Where(b => b.Kind == ReaderBlockKind.Paragraph).Select(b => b.Text);
        Assert.Equal(["Раз абзац.", "Два абзац."], paragraphs);
    }

    [Fact]
    public void Headings_quotes_and_lists_get_their_own_block_kinds()
    {
        var epub = TestEpub.Build(("Глава", "<h1>Заголовок</h1><blockquote><p>Цитата</p></blockquote><ul><li>Пункт</li></ul>"));

        var blocks = new LocalLibraryStore(_root).ExtractReaderDocumentFromEpub(epub, new BookItem { Id = "b2", Title = "Книга" })
            .Chapters.Single().Blocks;

        Assert.Contains(blocks, b => b.Kind == ReaderBlockKind.Title && b.Text == "Заголовок");
        Assert.Contains(blocks, b => b.Text == "Цитата");
        Assert.Contains(blocks, b => b.Kind == ReaderBlockKind.ListItem && b.Text.Contains("Пункт"));
    }

    [Fact]
    public void Html_entities_are_decoded_and_markup_stripped()
    {
        var epub = TestEpub.Build(("Глава", "<p>Он сказал: &laquo;<em>привет</em>&raquo;&nbsp;&mdash; и ушёл.</p>"));

        var text = new LocalLibraryStore(_root).ExtractReaderDocumentFromEpub(epub, new BookItem { Id = "b3", Title = "Книга" })
            .Chapters.Single().Blocks.Single(b => b.Kind == ReaderBlockKind.Paragraph).Text;

        Assert.DoesNotContain("<", text);
        Assert.Contains("«привет»", text);
        Assert.Contains("—", text);
    }

    [Fact]
    public void Inline_tags_inside_a_word_do_not_split_it()
    {
        var epub = TestEpub.Build(("Глава", "<p>сло<em>во</em> и <span class=\"x\">ещё</span>,<b>жирное</b></p>"));

        var text = new LocalLibraryStore(_root).ExtractReaderDocumentFromEpub(epub, new BookItem { Id = "b4", Title = "Книга" })
            .Chapters.Single().Blocks.Single(b => b.Kind == ReaderBlockKind.Paragraph).Text;

        Assert.Equal("слово и ещё,жирное", text);
    }
}
