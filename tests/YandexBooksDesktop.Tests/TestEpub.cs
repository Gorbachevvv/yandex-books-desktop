using System.IO.Compression;
using System.Text;

namespace YandexBooksDesktop.Tests;

// Builds a minimal EPUB 2 in memory: container, OPF with a spine, NCX and chapters.
internal static class TestEpub
{
    public static byte[] Build(params (string Title, string Body)[] chapters)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "mimetype", "application/epub+zip");
            Add(zip, "META-INF/container.xml", """
                <?xml version="1.0"?>
                <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                  <rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles>
                </container>
                """);

            var manifest = new StringBuilder();
            var spine = new StringBuilder();
            var navPoints = new StringBuilder();
            for (var i = 0; i < chapters.Length; i++)
            {
                var file = $"Text/ch{i + 1}.xhtml";
                manifest.Append($"""<item id="ch{i + 1}" href="{file}" media-type="application/xhtml+xml"/>""");
                spine.Append($"""<itemref idref="ch{i + 1}"/>""");
                navPoints.Append($"""<navPoint id="n{i + 1}" playOrder="{i + 1}"><navLabel><text>{chapters[i].Title}</text></navLabel><content src="{file}"/></navPoint>""");
                Add(zip, "OEBPS/" + file, $"""
                    <?xml version="1.0" encoding="utf-8"?>
                    <html xmlns="http://www.w3.org/1999/xhtml"><head><title>{chapters[i].Title}</title></head>
                    <body>{chapters[i].Body}</body></html>
                    """);
            }

            Add(zip, "OEBPS/content.opf", $"""
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://www.idpf.org/2007/opf" version="2.0">
                  <manifest>{manifest}<item id="ncx" href="toc.ncx" media-type="application/x-dtbncx+xml"/></manifest>
                  <spine toc="ncx">{spine}</spine>
                </package>
                """);
            Add(zip, "OEBPS/toc.ncx", $"""
                <?xml version="1.0" encoding="utf-8"?>
                <ncx xmlns="http://www.daisy.org/z3986/2005/ncx/" version="2005-1"><navMap>{navPoints}</navMap></ncx>
                """);
        }

        return stream.ToArray();
    }

    private static void Add(ZipArchive zip, string path, string content)
    {
        using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
        writer.Write(content);
    }
}
