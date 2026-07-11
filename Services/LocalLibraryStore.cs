using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using System.IO.Compression;
using System.Net;
using YandexBooksDesktop.Models;

namespace YandexBooksDesktop.Services;

public sealed class LocalLibraryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _statePath;

    public LocalLibraryStore()
    {
        RootPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "YandexBooksDesktop");
        BooksPath = Path.Combine(RootPath, "books");
        CoversPath = Path.Combine(RootPath, "covers");
        _statePath = Path.Combine(RootPath, "library-state.json");
    }

    public string RootPath { get; }
    public string BooksPath { get; }
    public string CoversPath { get; }

    public async Task<LibrarySnapshot> LoadAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(RootPath);
        Directory.CreateDirectory(BooksPath);
        Directory.CreateDirectory(CoversPath);

        if (!File.Exists(_statePath))
        {
            return new LibrarySnapshot();
        }

        await using var stream = File.OpenRead(_statePath);
        var snapshot = await JsonSerializer.DeserializeAsync<LibrarySnapshot>(stream, JsonOptions, cancellationToken);
        return snapshot ?? new LibrarySnapshot();
    }

    public async Task SaveAsync(LibrarySnapshot snapshot, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(RootPath);
        await using var stream = File.Create(_statePath);
        await JsonSerializer.SerializeAsync(stream, snapshot, JsonOptions, cancellationToken);
    }

    public async Task<string?> CacheCoverAsync(BookItem book, YandexBooksApiClient api, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(book.CoverUrl))
        {
            return null;
        }

        Directory.CreateDirectory(CoversPath);
        var extension = Path.GetExtension(new Uri(book.CoverUrl).AbsolutePath);
        if (string.IsNullOrWhiteSpace(extension) || extension.Length > 6)
        {
            extension = ".jpg";
        }

        var path = Path.Combine(CoversPath, $"{SafeFileName(book.Id)}{extension}");
        await api.DownloadFileAsync(book.CoverUrl, path, cancellationToken);
        book.LocalCoverPath = path;
        return path;
    }

    public async Task<string> SaveBookTextAsync(BookItem book, string text, CancellationToken cancellationToken = default)
    {
        var bookFolder = GetBookFolder(book.Id);
        Directory.CreateDirectory(bookFolder);
        var path = Path.Combine(bookFolder, "content.txt");
        await File.WriteAllTextAsync(path, NormalizeText(text), Encoding.UTF8, cancellationToken);
        book.LocalTextPath = path;
        book.HasTextPackage = true;
        book.IsDownloaded = true;
        return path;
    }

    public async Task<string> SaveBookEpubAsync(BookItem book, byte[] epubBytes, CancellationToken cancellationToken = default)
    {
        var bookFolder = GetBookFolder(book.Id);
        Directory.CreateDirectory(bookFolder);

        var epubPath = Path.Combine(bookFolder, "content.epub");
        await File.WriteAllBytesAsync(epubPath, epubBytes, cancellationToken);
        book.LocalEpubPath = epubPath;

        var document = ExtractReaderDocumentFromEpub(epubBytes, book);
        if (document.Chapters.Count == 0)
        {
            throw new InvalidDataException("EPUB скачан, но главы внутри него не найдены.");
        }

        await SaveReaderDocumentAsync(book, document, cancellationToken);
        await SaveBookTextAsync(book, document.ToPlainText(), cancellationToken);
        return epubPath;
    }

    public async Task<string> ImportTextAsync(BookItem book, string sourcePath, CancellationToken cancellationToken = default)
    {
        var text = await File.ReadAllTextAsync(sourcePath, Encoding.UTF8, cancellationToken);
        var document = CreateFallbackReaderDocument(book, text);
        await SaveReaderDocumentAsync(book, document, cancellationToken);
        return await SaveBookTextAsync(book, text, cancellationToken);
    }

    public async Task<ReaderDocument?> LoadReaderDocumentAsync(BookItem book, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(book.LocalReaderDocumentPath) && File.Exists(book.LocalReaderDocumentPath))
        {
            await using var stream = File.OpenRead(book.LocalReaderDocumentPath);
            return await JsonSerializer.DeserializeAsync<ReaderDocument>(stream, JsonOptions, cancellationToken);
        }

        if (!string.IsNullOrWhiteSpace(book.LocalEpubPath) && File.Exists(book.LocalEpubPath))
        {
            var epubBytes = await File.ReadAllBytesAsync(book.LocalEpubPath, cancellationToken);
            var document = ExtractReaderDocumentFromEpub(epubBytes, book);
            if (document.Chapters.Count > 0)
            {
                await SaveReaderDocumentAsync(book, document, cancellationToken);
                await SaveBookTextAsync(book, document.ToPlainText(), cancellationToken);
                return document;
            }
        }

        var text = await LoadBookTextAsync(book, cancellationToken);
        return string.IsNullOrWhiteSpace(text) ? null : CreateFallbackReaderDocument(book, text);
    }

    public async Task<string?> LoadBookTextAsync(BookItem book, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(book.LocalTextPath) || !File.Exists(book.LocalTextPath))
        {
            return null;
        }

        return await File.ReadAllTextAsync(book.LocalTextPath, Encoding.UTF8, cancellationToken);
    }

    public string GetBookFolder(string bookId)
    {
        return Path.Combine(BooksPath, SafeFileName(bookId));
    }

    public static string SafeFileName(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Guid.NewGuid().ToString("N");
        }

        var invalid = Path.GetInvalidFileNameChars();
        var chars = value.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray();
        var result = new string(chars).Trim('.', ' ');
        return string.IsNullOrWhiteSpace(result) ? Guid.NewGuid().ToString("N") : result;
    }

    private static string NormalizeText(string text)
    {
        return text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
    }

    private async Task<string> SaveReaderDocumentAsync(BookItem book, ReaderDocument document, CancellationToken cancellationToken)
    {
        var bookFolder = GetBookFolder(book.Id);
        Directory.CreateDirectory(bookFolder);
        var path = Path.Combine(bookFolder, "reader.json");
        await using var stream = File.Create(path);
        await JsonSerializer.SerializeAsync(stream, document, JsonOptions, cancellationToken);
        book.LocalReaderDocumentPath = path;
        return path;
    }

    private static ReaderDocument ExtractReaderDocumentFromEpub(byte[] epubBytes, BookItem book)
    {
        using var stream = new MemoryStream(epubBytes);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);

        var spineItems = GetSpineItems(archive).ToList();
        if (spineItems.Count == 0)
        {
            spineItems = archive.Entries
                .Where(entry => IsReadableHtmlEntry(entry.FullName))
                .OrderBy(entry => entry.FullName, StringComparer.OrdinalIgnoreCase)
                .Select((entry, index) => new EpubSpineItem(entry, $"Глава {index + 1}", entry.FullName))
                .ToList();
        }

        var document = new ReaderDocument
        {
            BookId = book.Id,
            Title = book.Title
        };

        for (var index = 0; index < spineItems.Count; index++)
        {
            var item = spineItems[index];
            var entry = item.Entry;
            using var entryStream = entry.Open();
            using var reader = new StreamReader(entryStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var html = reader.ReadToEnd();
            var blocks = HtmlToReaderBlocks(html).ToList();
            if (blocks.Count == 0)
            {
                continue;
            }

            var heading = blocks.FirstOrDefault(block => block.Kind is ReaderBlockKind.Title or ReaderBlockKind.Subtitle)?.Text;
            var title = !string.IsNullOrWhiteSpace(heading) ? heading : item.Title;
            title = string.IsNullOrWhiteSpace(title) ? $"Глава {index + 1}" : title.Trim();

            if (blocks.All(block => block.Kind != ReaderBlockKind.Title)
                && !string.IsNullOrWhiteSpace(title)
                && !string.Equals(title, book.Title, StringComparison.OrdinalIgnoreCase))
            {
                blocks.Insert(0, new ReaderBlock
                {
                    Kind = ReaderBlockKind.Title,
                    Text = title,
                    Centered = true
                });
            }

            document.Chapters.Add(new ReaderChapter
            {
                Title = title,
                SourcePath = item.SourcePath,
                Blocks = blocks
            });
        }

        return document;
    }

    private static IEnumerable<EpubSpineItem> GetSpineItems(ZipArchive archive)
    {
        var opfEntry = archive.Entries.FirstOrDefault(entry =>
            entry.FullName.EndsWith(".opf", StringComparison.OrdinalIgnoreCase));
        if (opfEntry is null)
        {
            yield break;
        }

        XDocument document;
        using (var stream = opfEntry.Open())
        {
            document = XDocument.Load(stream);
        }

        XNamespace ns = document.Root?.Name.Namespace ?? XNamespace.None;
        var opfDirectory = Path.GetDirectoryName(opfEntry.FullName)?.Replace('\\', '/') ?? string.Empty;
        var tocTitles = ReadTocTitles(archive, opfDirectory);

        var manifest = document.Descendants(ns + "manifest")
            .Elements(ns + "item")
            .Select(item => new
            {
                Id = (string?)item.Attribute("id"),
                Href = (string?)item.Attribute("href"),
                MediaType = (string?)item.Attribute("media-type")
            })
            .Where(item => !string.IsNullOrWhiteSpace(item.Id) && !string.IsNullOrWhiteSpace(item.Href))
            .ToDictionary(item => item.Id!, item => item, StringComparer.OrdinalIgnoreCase);

        var idRefs = document.Descendants(ns + "spine")
            .Elements(ns + "itemref")
            .Select(item => (string?)item.Attribute("idref"))
            .Where(id => !string.IsNullOrWhiteSpace(id));

        var index = 0;
        foreach (var idRef in idRefs)
        {
            if (!manifest.TryGetValue(idRef!, out var item) || item.Href is null)
            {
                continue;
            }

            if (!IsReadableHtmlHref(item.Href, item.MediaType))
            {
                continue;
            }

            var entryPath = NormalizeZipPath(string.IsNullOrWhiteSpace(opfDirectory)
                ? item.Href
                : $"{opfDirectory}/{item.Href}");
            var entry = archive.GetEntry(entryPath);
            if (entry is not null)
            {
                var title = tocTitles.TryGetValue(RemoveFragment(entryPath), out var tocTitle)
                    ? tocTitle
                    : $"Глава {++index}";
                yield return new EpubSpineItem(entry, title, entryPath);
            }
        }
    }

    private static Dictionary<string, string> ReadTocTitles(ZipArchive archive, string opfDirectory)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.EndsWith(".ncx", StringComparison.OrdinalIgnoreCase))
            {
                ReadNcxTitles(entry, opfDirectory, result);
            }
            else if (entry.FullName.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase)
                || entry.FullName.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
            {
                ReadNavTitles(entry, result);
            }
        }

        return result;
    }

    private static void ReadNcxTitles(ZipArchiveEntry entry, string opfDirectory, Dictionary<string, string> result)
    {
        try
        {
            XDocument document;
            using (var stream = entry.Open())
            {
                document = XDocument.Load(stream);
            }

            foreach (var navPoint in document.Descendants().Where(element => element.Name.LocalName == "navPoint"))
            {
                var text = navPoint.Descendants().FirstOrDefault(element => element.Name.LocalName == "text")?.Value.Trim();
                var src = navPoint.Descendants().FirstOrDefault(element => element.Name.LocalName == "content")?.Attribute("src")?.Value;
                if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(src))
                {
                    continue;
                }

                var path = NormalizeZipPath(string.IsNullOrWhiteSpace(opfDirectory) ? src : $"{opfDirectory}/{src}");
                result[RemoveFragment(path)] = WebUtility.HtmlDecode(text);
            }
        }
        catch
        {
        }
    }

    private static void ReadNavTitles(ZipArchiveEntry entry, Dictionary<string, string> result)
    {
        try
        {
            using var stream = entry.Open();
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var html = reader.ReadToEnd();
            if (!html.Contains("toc", StringComparison.OrdinalIgnoreCase)
                && !entry.FullName.Contains("nav", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            foreach (Match match in Regex.Matches(html, @"<a\b[^>]*href\s*=\s*[""'](?<href>[^""']+)[""'][^>]*>(?<text>.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline))
            {
                var href = match.Groups["href"].Value;
                var title = HtmlToPlainText(match.Groups["text"].Value);
                if (string.IsNullOrWhiteSpace(href) || string.IsNullOrWhiteSpace(title))
                {
                    continue;
                }

                var baseDirectory = Path.GetDirectoryName(entry.FullName)?.Replace('\\', '/') ?? string.Empty;
                var path = NormalizeZipPath(string.IsNullOrWhiteSpace(baseDirectory) ? href : $"{baseDirectory}/{href}");
                result[RemoveFragment(path)] = title;
            }
        }
        catch
        {
        }
    }

    private static bool IsReadableHtmlEntry(string path)
    {
        var fileName = Path.GetFileName(path);
        if (fileName.Contains("toc", StringComparison.OrdinalIgnoreCase)
            || fileName.Contains("nav", StringComparison.OrdinalIgnoreCase)
            || fileName.Contains("cover", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return path.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".htm", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsReadableHtmlHref(string href, string? mediaType)
    {
        return string.Equals(mediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase)
            || href.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase)
            || href.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
            || href.EndsWith(".htm", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeZipPath(string path)
    {
        var parts = new Stack<string>();
        foreach (var rawPart in path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (rawPart == ".")
            {
                continue;
            }

            if (rawPart == "..")
            {
                if (parts.Count > 0)
                {
                    parts.Pop();
                }

                continue;
            }

            parts.Push(Uri.UnescapeDataString(rawPart));
        }

        return string.Join('/', parts.Reverse());
    }

    private static string RemoveFragment(string path)
    {
        var index = path.IndexOf('#');
        return index >= 0 ? path[..index] : path;
    }

    private static IEnumerable<ReaderBlock> HtmlToReaderBlocks(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            yield break;
        }

        var cleaned = Regex.Replace(html, @"<\s*(script|style)[^>]*>.*?<\s*/\s*\1\s*>", string.Empty, RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var blockRegex = new Regex(@"<(?<tag>h[1-6]|p|blockquote|li)[^>]*>(?<html>.*?)</\k<tag>>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var matches = blockRegex.Matches(cleaned);

        if (matches.Count == 0)
        {
            var fallback = HtmlToPlainText(cleaned);
            if (!string.IsNullOrWhiteSpace(fallback))
            {
                yield return new ReaderBlock { Kind = ReaderBlockKind.Paragraph, Text = fallback };
            }

            yield break;
        }

        foreach (Match match in matches)
        {
            var tag = match.Groups["tag"].Value.ToLowerInvariant();
            var rawHtml = match.Groups["html"].Value;
            var text = HtmlToPlainText(rawHtml);
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            yield return new ReaderBlock
            {
                Text = text,
                Kind = tag switch
                {
                    "h1" => ReaderBlockKind.Title,
                    "h2" or "h3" => ReaderBlockKind.Subtitle,
                    "blockquote" => ReaderBlockKind.Quote,
                    "li" => ReaderBlockKind.ListItem,
                    _ => ReaderBlockKind.Paragraph
                },
                Centered = tag.StartsWith('h')
                    || match.Value.Contains("text-align:center", StringComparison.OrdinalIgnoreCase)
                    || match.Value.Contains("text-align: center", StringComparison.OrdinalIgnoreCase)
            };
        }
    }

    private static string HtmlToPlainText(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return string.Empty;
        }

        var text = Regex.Replace(html, @"<\s*(script|style)[^>]*>.*?<\s*/\s*\1\s*>", string.Empty, RegexOptions.IgnoreCase | RegexOptions.Singleline);
        text = Regex.Replace(text, @"</(p|div|section|article|chapter|h[1-6]|li|blockquote|tr|table)>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"<(br|hr)\s*/?>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"<[^>]+>", " ");
        text = WebUtility.HtmlDecode(text);
        text = Regex.Replace(text, @"[ \t\f\v]+", " ");
        text = Regex.Replace(text, @" *\n *", "\n");
        text = Regex.Replace(text, @"\n{3,}", "\n\n");
        return text.Trim();
    }

    private static ReaderDocument CreateFallbackReaderDocument(BookItem book, string text)
    {
        var blocks = Regex.Split(text.Replace("\r\n", "\n").Replace('\r', '\n').Trim(), @"\n{2,}")
            .Where(block => !string.IsNullOrWhiteSpace(block))
            .Select(block => new ReaderBlock
            {
                Kind = ReaderBlockKind.Paragraph,
                Text = Regex.Replace(block.Trim(), @"\s+", " ")
            })
            .ToList();

        if (!string.IsNullOrWhiteSpace(book.Title))
        {
            blocks.Insert(0, new ReaderBlock
            {
                Kind = ReaderBlockKind.Title,
                Text = book.Title,
                Centered = true
            });
        }

        return new ReaderDocument
        {
            BookId = book.Id,
            Title = book.Title,
            Chapters =
            [
                new ReaderChapter
                {
                    Title = string.IsNullOrWhiteSpace(book.Title) ? "Текст" : book.Title,
                    Blocks = blocks
                }
            ]
        };
    }

    private sealed record EpubSpineItem(ZipArchiveEntry Entry, string Title, string SourcePath);
}
