using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using YandexBooksDesktop.Models;

namespace YandexBooksDesktop.Services;

public sealed partial class YandexBooksApiClient : IDisposable
{
    private const string RestBase = "https://api.bookmate.yandex.net/api/v5";
    private const string GraphQlUrl = "https://api-gateway.bookmate.yandex.net/graphql";

    private readonly HttpClient _httpClient;
    private string? _token;

    public YandexBooksApiClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
        };

        _httpClient = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(20)
        };

        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("App-Language", "ru");
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("App-Locale", "ru");
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("App-Platform", "android");
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("Bookmate-Version", "20200305");
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("Device-Os", "Android");
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("okhttp/4.12.0");
    }

    public bool HasToken => !string.IsNullOrWhiteSpace(_token);

    public void SetToken(string? token)
    {
        _token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
    }

    public async Task<UserProfile?> GetProfileAsync(CancellationToken cancellationToken = default)
    {
        using var document = await GetJsonAsync($"{RestBase}/profile", cancellationToken);
        var root = document.RootElement;
        if (!TryGetProperty(root, "user", out var user))
        {
            return null;
        }

        return new UserProfile(
            GetString(user, "name") ?? GetString(user, "login") ?? "Профиль",
            GetString(user, "login") ?? string.Empty,
            GetString(user, "uuid") ?? GetString(user, "id") ?? string.Empty);
    }

    public async Task<IReadOnlyList<BookItem>> GetMyLibraryAsync(CancellationToken cancellationToken = default)
    {
        var result = new List<BookItem>();
        var offset = 0;
        const int limit = 100;

        while (true)
        {
            using var document = await GetJsonAsync($"{RestBase}/profile/library_cards?limit={limit}&offset={offset}", cancellationToken);
            if (!TryGetProperty(document.RootElement, "library_cards", out var cards) || cards.ValueKind != JsonValueKind.Array)
            {
                break;
            }

            var pageCount = 0;
            foreach (var card in cards.EnumerateArray())
            {
                pageCount++;
                var bookElement = default(JsonElement);
                var hasBook = TryGetProperty(card, "book", out bookElement)
                    || TryGetProperty(card, "text_book", out bookElement);
                if (!hasBook || bookElement.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var book = ParseBook(bookElement);
                if (book is null)
                {
                    continue;
                }

                book.LibraryCardId = GetString(card, "uuid");
                book.IsInLibrary = true;
                book.State = GetString(card, "state") ?? "pending";
                book.ProgressPercent = GetDouble(card, "reading_progress")
                    ?? GetDouble(card, "progress")
                    ?? 0;
                book.RemoteProgressPercent = book.ProgressPercent;
                book.RemoteUpdatedAt = FromUnix(GetLong(card, "updated_at")) ?? DateTimeOffset.UtcNow;
                result.Add(book);
            }

            if (pageCount < limit)
            {
                break;
            }

            offset += limit;
        }

        return result;
    }

    public async Task<IReadOnlyList<BookItem>> SearchTextBooksAsync(string query, CancellationToken cancellationToken = default)
    {
        var payload = new
        {
            operationName = "Search",
            variables = new
            {
                query = new
                {
                    cursor = string.Empty,
                    noMisspell = false,
                    query,
                    // The gateway only accepts the whitelisted query with an empty
                    // types filter; explicit enum values fail validation. Results are
                    // narrowed to text books client-side below.
                    types = Array.Empty<string>()
                }
            },
            query = SearchGraphQl
        };

        using var document = await PostJsonAsync(GraphQlUrl, payload, cancellationToken, isGraphQl: true);
        var root = document.RootElement;
        if (!TryGetProperty(root, "data", out var data)
            || !TryGetProperty(data, "search", out var search)
            || !TryGetProperty(search, "page", out var page)
            || page.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var results = new List<BookItem>();
        foreach (var item in page.EnumerateArray())
        {
            // The whitelisted query returns every entity kind (audiobooks, comics,
            // people, publishers, …). Keep only readable text books and serials.
            var typename = GetString(item, "__typename");
            if (typename is not ("TextBook" or "TextSerial"))
            {
                continue;
            }

            if (!TryGetProperty(item, "book", out var bookElement))
            {
                continue;
            }

            var book = ParseBook(bookElement);
            if (book is null)
            {
                continue;
            }

            book.Source = typename == "TextSerial" ? "Yandex Books · сериал" : "Yandex Books";
            book.ReadersCount = (int)(GetLong(item, "readers_count") ?? book.ReadersCount);
            if (TryGetProperty(item, "progress", out var progress))
            {
                book.ProgressPercent = GetDouble(progress, "progress") ?? 0;
                book.IsInLibrary = GetBool(progress, "in_library") ?? false;
                book.State = GetBool(progress, "finished") == true ? "finished" : book.ProgressPercent > 0 ? "reading" : "pending";
            }

            results.Add(book);
        }

        return results;
    }

    public async Task<BookItem?> GetBookAsync(string bookId, CancellationToken cancellationToken = default)
    {
        using var document = await GetJsonAsync($"{RestBase}/books/{Uri.EscapeDataString(bookId)}", cancellationToken);
        return TryGetProperty(document.RootElement, "book", out var book)
            ? ParseBook(book)
            : null;
    }

    public async Task<string?> TryGetBookTextAsync(string bookId, CancellationToken cancellationToken = default)
    {
        using var document = await GetJsonAsync($"{RestBase}/books/{Uri.EscapeDataString(bookId)}", cancellationToken);
        if (!TryGetProperty(document.RootElement, "book", out var book))
        {
            return null;
        }

        return ExtractReadableText(book);
    }

    public async Task<byte[]> DownloadBookContentAsync(string bookId, CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Get, $"{RestBase}/books/{Uri.EscapeDataString(bookId)}/content/v4", includeJsonHeaders: false);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (bytes.Length < 4 || bytes[0] != 'P' || bytes[1] != 'K')
        {
            var text = Encoding.UTF8.GetString(bytes);
            throw new InvalidDataException($"API не вернул EPUB для этой книги: {TryExtractApiError(text)}");
        }

        return bytes;
    }

    public async Task<BookItem?> AddBookAsync(string bookId, CancellationToken cancellationToken = default)
    {
        var payload = new { book_uuid = bookId };
        using var document = await PostJsonAsync($"{RestBase}/profile/library_cards", payload, cancellationToken);
        if (!TryGetProperty(document.RootElement, "library_card", out var card))
        {
            return null;
        }

        if (!TryGetProperty(card, "book", out var bookElement))
        {
            return null;
        }

        var book = ParseBook(bookElement);
        if (book is null)
        {
            return null;
        }

        book.LibraryCardId = GetString(card, "uuid");
        book.IsInLibrary = true;
        book.State = GetString(card, "state") ?? "pending";
        return book;
    }

    public async Task RemoveBookAsync(string libraryCardId, CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Delete, $"{RestBase}/profile/library_cards/{Uri.EscapeDataString(libraryCardId)}");
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<string> GetSyncStateSummaryAsync(CancellationToken cancellationToken = default)
    {
        using var document = await GetJsonAsync($"{RestBase}/profile/sync_state", cancellationToken);
        return document.RootElement.GetRawText();
    }

    public async Task DownloadFileAsync(string url, string destinationPath, CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Get, url, includeJsonHeaders: false);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var output = File.Create(destinationPath);
        await input.CopyToAsync(output, cancellationToken);
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, url);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    private async Task<JsonDocument> PostJsonAsync(string url, object payload, CancellationToken cancellationToken, bool isGraphQl = false)
    {
        using var request = CreateRequest(HttpMethod.Post, url, includeJsonHeaders: true, isGraphQl: isGraphQl);
        request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string url, bool includeJsonHeaders = true, bool isGraphQl = false)
    {
        var request = new HttpRequestMessage(method, url);
        if (!string.IsNullOrWhiteSpace(_token) && IsTrustedApiHost(request.RequestUri))
        {
            request.Headers.TryAddWithoutValidation("Auth-Token", _token);
        }

        if (includeJsonHeaders)
        {
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        }

        if (isGraphQl)
        {
            request.Headers.TryAddWithoutValidation("Accept", "multipart/mixed; deferSpec=20220824, application/json");
        }

        return request;
    }

    // Cover URLs come from API responses and may point to any CDN; the auth token
    // must only ever be sent to Bookmate's own API hosts over HTTPS.
    internal static bool IsTrustedApiHost(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        var host = uri.IdnHost;
        return host.Equals("bookmate.yandex.net", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".bookmate.yandex.net", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        var message = TryExtractApiError(text);
        throw new HttpRequestException($"Yandex Books API returned {(int)response.StatusCode}: {message}", null, response.StatusCode);
    }

    private static string TryExtractApiError(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "empty response";
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            return GetString(root, "message")
                ?? GetString(root, "error")
                ?? (TryGetProperty(root, "errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0
                    ? GetString(errors[0], "message")
                    : null)
                ?? text;
        }
        catch
        {
            return text;
        }
    }

    private static BookItem? ParseBook(JsonElement book)
    {
        var id = GetString(book, "uuid") ?? GetString(book, "id");
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var title = GetString(book, "title") ?? GetString(book, "name") ?? "Без названия";
        var coverUrl = default(string);
        var background = default(string);
        if (TryGetProperty(book, "cover", out var cover))
        {
            coverUrl = GetString(cover, "large")
                ?? GetString(cover, "url")
                ?? GetString(cover, "small")
                ?? GetString(cover, "placeholder");
            background = GetString(cover, "background_color_hex");
        }

        return new BookItem
        {
            Id = id,
            Title = title,
            Authors = ReadAuthors(book),
            Annotation = CleanupHtml(GetString(book, "annotation") ?? GetString(book, "editor_annotation") ?? string.Empty),
            CoverUrl = coverUrl,
            BackgroundColorHex = background ?? GetString(book, "background_color_hex"),
            Source = "Yandex Books",
            ReadersCount = (int)(GetLong(book, "readers_count") ?? 0),
            SubscriptionLevel = GetString(book, "subscription_level")
        };
    }

    private static string ReadAuthors(JsonElement book)
    {
        var authorArrays = new[] { "authors", "authors_objects" };
        foreach (var property in authorArrays)
        {
            if (!TryGetProperty(book, property, out var authors) || authors.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var names = authors.EnumerateArray()
                .Select(author => GetString(author, "name"))
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct()
                .ToArray();
            if (names.Length > 0)
            {
                return string.Join(", ", names);
            }
        }

        return "Автор не указан";
    }

    private static string? ExtractReadableText(JsonElement element)
    {
        var directProperties = new[] { "text", "content", "body", "plain_text", "html" };
        foreach (var propertyName in directProperties)
        {
            if (TryGetProperty(element, propertyName, out var property)
                && property.ValueKind == JsonValueKind.String)
            {
                var text = CleanupHtml(property.GetString() ?? string.Empty);
                if (text.Length > 500)
                {
                    return text;
                }
            }
        }

        var arrayProperties = new[] { "chapters", "sections", "items" };
        foreach (var propertyName in arrayProperties)
        {
            if (!TryGetProperty(element, propertyName, out var array) || array.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var builder = new StringBuilder();
            foreach (var item in array.EnumerateArray())
            {
                var text = ExtractReadableText(item);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    builder.AppendLine(text);
                    builder.AppendLine();
                }
            }

            if (builder.Length > 500)
            {
                return builder.ToString().Trim();
            }
        }

        return null;
    }

    private static string CleanupHtml(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var decoded = WebUtility.HtmlDecode(text);
        decoded = HtmlTagRegex().Replace(decoded, " ");
        decoded = WhitespaceRegex().Replace(decoded, " ");
        decoded = decoded.Replace(" .", ".").Replace(" ,", ",");
        return decoded.Trim();
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value))
        {
            return true;
        }

        var camel = SnakeToCamel(name);
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(camel, out value))
        {
            return true;
        }

        value = default;
        return false;
    }

    private static string? GetString(JsonElement element, string name)
    {
        if (!TryGetProperty(element, name, out var property))
        {
            return null;
        }

        return property.ValueKind switch
        {
            JsonValueKind.String => property.GetString(),
            JsonValueKind.Number => property.GetRawText(),
            _ => null
        };
    }

    private static long? GetLong(JsonElement element, string name)
    {
        if (!TryGetProperty(element, name, out var property))
        {
            return null;
        }

        if (property.ValueKind == JsonValueKind.Number && property.TryGetInt64(out var number))
        {
            return number;
        }

        if (property.ValueKind == JsonValueKind.String && long.TryParse(property.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
        {
            return number;
        }

        return null;
    }

    private static double? GetDouble(JsonElement element, string name)
    {
        if (!TryGetProperty(element, name, out var property))
        {
            return null;
        }

        if (property.ValueKind == JsonValueKind.Number && property.TryGetDouble(out var number))
        {
            return NormalizePercent(number);
        }

        if (property.ValueKind == JsonValueKind.String && double.TryParse(property.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number))
        {
            return NormalizePercent(number);
        }

        return null;
    }

    // Progress comes either as a percentage (0..100) or as a fraction (0..1).
    // Whole numbers are always percentages: the old "<= 1" check turned 1% into 100%.
    internal static double NormalizePercent(double value)
    {
        if (value > 0 && value < 1)
        {
            value *= 100;
        }

        return Math.Clamp(value, 0, 100);
    }

    private static bool? GetBool(JsonElement element, string name)
    {
        if (!TryGetProperty(element, name, out var property))
        {
            return null;
        }

        return property.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
    }

    private static DateTimeOffset? FromUnix(long? unix)
    {
        if (unix is null or <= 0)
        {
            return null;
        }

        return DateTimeOffset.FromUnixTimeSeconds(unix.Value);
    }

    private static string SnakeToCamel(string value)
    {
        var parts = value.Split('_');
        if (parts.Length == 1)
        {
            return value;
        }

        return parts[0] + string.Concat(parts.Skip(1).Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
    }

    [GeneratedRegex("<[^>]+>", RegexOptions.Compiled)]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex("\\s+", RegexOptions.Compiled)]
    private static partial Regex WhitespaceRegex();

    private const string SearchGraphQl = """
query Search($query: SearchParamsInput!) {
    search(query: $query) {
        page {
            __typename
            ...searchSnippetAudioBookFragment
            ...searchSnippetTextBookFragment
            ...searchSnippetComicBookFragment
            ...searchSnippetTextSerialFragment
            ...bookshelfFragment
            ...personFragment
            ...publisherFragment
            ...seriesFragment
            ...topicFragment
            ...userFragment
        }
        cursor
        rankedFilter { filterType }
        misspell { correctedText correctionType }
    }
}
fragment coverFragment on Cover { url ratio backgroundColorHex }
fragment personFragment on Person { avatar { __typename ...coverFragment } name uuid worksCount roles }
fragment bookFragment on Book { annotation name cover { __typename ...coverFragment } uuid authors { __typename ...personFragment } ageRestriction editorAnnotation }
fragment publisherFragment on Publisher { avatar { __typename ...coverFragment } name uuid worksCount }
fragment publisherBookFragment on Book { publisher { __typename ...publisherFragment } }
fragment translatorsBookFragment on Book { translators { __typename ...personFragment } }
fragment topicsBookFragment on Book { topics { name totalBook uuid } }
fragment subscriptionLevelsFragment on Book { subscriptionLevels }
fragment snippetBookFragment on Book { __typename ...bookFragment ...publisherBookFragment ...translatorsBookFragment ...topicsBookFragment ...subscriptionLevelsFragment }
fragment bookTagFragment on Tag { name value }
fragment narratorsAudioBookFragment on AudioBook { narrators { __typename ...personFragment } }
fragment progressFragment on Progress { finished inLibrary progress isPublic }
fragment progressAudioBookFragment on AudioBook { progress { __typename ...progressFragment } }
fragment listenersCountAudioBookFragment on AudioBook { listenersCount }
fragment searchSnippetAudioBookFragment on AudioBook { __typename book { __typename ...snippetBookFragment tags { __typename ...bookTagFragment } } ...narratorsAudioBookFragment ...progressAudioBookFragment ...listenersCountAudioBookFragment }
fragment progressTextBookFragment on TextBook { progress { __typename ...progressFragment } }
fragment readersCountTextBookFragment on TextBook { readersCount }
fragment searchSnippetTextBookFragment on TextBook { __typename book { __typename ...snippetBookFragment tags { __typename ...bookTagFragment } } ...progressTextBookFragment ...readersCountTextBookFragment }
fragment progressComicBookFragment on ComicBook { progress { __typename ...progressFragment } }
fragment readersCountComicBookFragment on ComicBook { readersCount }
fragment searchSnippetComicBookFragment on ComicBook { __typename book { __typename ...snippetBookFragment tags { __typename ...bookTagFragment } } ...progressComicBookFragment ...readersCountComicBookFragment }
fragment textSerialFragment on TextSerial { book { __typename ...bookFragment } }
fragment episodesTextSerialFragment on TextSerial { episodes { total } }
fragment readersCountTextSerialFragment on TextSerial { readersCount }
fragment searchSnippetTextSerialFragment on TextSerial { __typename book { __typename ...snippetBookFragment tags { __typename ...bookTagFragment } } ...textSerialFragment ...episodesTextSerialFragment ...readersCountTextSerialFragment }
fragment userFragment on User { avatar { __typename ...coverFragment } name uuid followersCount login }
fragment bookshelfFragment on Bookshelf { cover { __typename ...coverFragment } name uuid user { __typename ...userFragment } posts { total } followersCount description }
fragment seriesFragment on Series { authors { __typename ...personFragment } cover { __typename ...coverFragment } name uuid items { followersCount total } }
fragment topicFragment on Topic { name slug totalBook uuid parent { name slug totalBook uuid } }
""";
}

public sealed record UserProfile(string DisplayName, string Login, string Id);
