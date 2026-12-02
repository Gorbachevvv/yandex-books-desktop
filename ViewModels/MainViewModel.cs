using System.Collections.ObjectModel;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using YandexBooksDesktop.Infrastructure;
using YandexBooksDesktop.Models;
using YandexBooksDesktop.Services;

namespace YandexBooksDesktop.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private readonly LocalLibraryStore _store = new();
    private readonly SecureTokenStore _tokenStore = new();
    private readonly YandexBooksApiClient _api = new();
    private readonly LibrarySyncService _syncService;
    private LibrarySnapshot _snapshot = new();
    private bool _isBusy;
    private string _statusText = "Готово";
    private string _syncStatus = "Синхронизация ещё не запускалась";
    private string _profileName = "Гость";
    private string _librarySearchQuery = string.Empty;
    private string _searchQuery = string.Empty;
    private string _appTheme = "System";
    private string _readerText = string.Empty;
    private string _readerTitle = "Выберите книгу";
    private string _readerSubtitle = "Оффлайн-читалка готова";
    private ReaderDocument? _readerDocument;
    private IReadOnlyList<ReaderBlock> _readerPageBlocks = [];
    private IReadOnlyList<ReaderBlock> _readerNextPageBlocks = [];
    private ReaderPaginator? _paginator;
    private IReaderBlockMeasurer? _readerMeasurer;
    private readonly Dictionary<int, List<ReaderPage>> _chapterPages = [];
    private ReaderPosition _readerPosition;
    private int _readerChapterIndex;
    private int _readerChapterPageCount = 1;
    private int _readerPageIndex;
    private string _readerCurrentChapterTitle = string.Empty;
    private double _readerViewportWidth;
    private double _readerViewportHeight;
    private BookItem? _selectedBook;
    private double _readerFontSize = 21;
    private double _readerProgress;
    private string _readerTheme = "Warm";
    private string _readerFontFamily = "Georgia";
    private double _readerLineSpacing = 1.62;
    private string _readerMargins = "Normal";
    private string _readerSearchSummary = string.Empty;
    private bool _hasToken;

    public MainViewModel()
    {
        _syncService = new LibrarySyncService(_api, _store);
    }

    public ObservableCollection<BookItem> LibraryBooks { get; } = [];
    public ObservableCollection<BookItem> SearchResults { get; } = [];
    public ObservableCollection<BookItem> OfflineBooks { get; } = [];
    public ObservableCollection<PendingSyncOperation> PendingOperations { get; } = [];
    public ObservableCollection<ReaderTocItem> ReaderTocItems { get; } = [];

    public string OAuthAuthorizeUrl => "https://oauth.yandex.ru/authorize?response_type=token&client_id=4483e97bab6e486a9822973109a14d05";

    public string LocalFolderPath => _store.RootPath;

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string SyncStatus
    {
        get => _syncStatus;
        private set => SetProperty(ref _syncStatus, value);
    }

    public string ProfileName
    {
        get => _profileName;
        private set => SetProperty(ref _profileName, value);
    }

    public string LibrarySearchQuery
    {
        get => _librarySearchQuery;
        set
        {
            if (SetProperty(ref _librarySearchQuery, value))
            {
                RefreshLibraryCollection();
            }
        }
    }

    public string SearchQuery
    {
        get => _searchQuery;
        set => SetProperty(ref _searchQuery, value);
    }

    public string AppTheme
    {
        get => _appTheme;
        set
        {
            var normalized = NormalizeAppTheme(value);
            if (SetProperty(ref _appTheme, normalized))
            {
                _snapshot.Settings.AppTheme = normalized;
                _ = SaveSnapshotAsync();
            }
        }
    }

    public string ReaderText
    {
        get => _readerText;
        private set => SetProperty(ref _readerText, value);
    }

    public IReadOnlyList<ReaderBlock> ReaderPageBlocks
    {
        get => _readerPageBlocks;
        private set => SetProperty(ref _readerPageBlocks, value);
    }

    public IReadOnlyList<ReaderBlock> ReaderNextPageBlocks
    {
        get => _readerNextPageBlocks;
        private set => SetProperty(ref _readerNextPageBlocks, value);
    }

    public int ReaderPageIndex
    {
        get => _readerPageIndex;
        private set
        {
            if (SetProperty(ref _readerPageIndex, value))
            {
                OnPropertyChanged(nameof(ReaderPageLabel));
                OnPropertyChanged(nameof(ReaderProgressDetails));
                OnPropertyChanged(nameof(CanGoToPreviousReaderPage));
                OnPropertyChanged(nameof(CanGoToNextReaderPage));
            }
        }
    }

    // Pages are counted within the current chapter: only it is laid out.
    public int ReaderPageCount => Math.Max(1, _readerChapterPageCount);

    public string ReaderPageLabel => $"Страница {Math.Min(ReaderPageIndex + 1, ReaderPageCount)} из {ReaderPageCount}";

    public string ReaderCurrentChapterTitle
    {
        get => _readerCurrentChapterTitle;
        private set
        {
            if (SetProperty(ref _readerCurrentChapterTitle, value))
            {
                OnPropertyChanged(nameof(ReaderProgressDetails));
            }
        }
    }

    public string ReaderProgressDetails => string.IsNullOrWhiteSpace(ReaderCurrentChapterTitle)
        ? $"{ReaderProgress:0}% · {ReaderPageLabel}"
        : $"{ReaderCurrentChapterTitle} · {ReaderProgress:0}%";

    public string ReaderProgressPercentLabel => $"{ReaderProgress:0}%";

    public bool CanGoToPreviousReaderPage => _readerChapterIndex > 0 || ReaderPageIndex > 0;

    public bool CanGoToNextReaderPage => _paginator is not null
        && (_readerChapterIndex < _paginator.ChapterCount - 1 || ReaderPageIndex < ReaderPageCount - 1);

    public double ReaderLineHeight => ReaderFontSize * ReaderLineSpacing;

    public string ReaderTitle
    {
        get => _readerTitle;
        private set => SetProperty(ref _readerTitle, value);
    }

    public string ReaderSubtitle
    {
        get => _readerSubtitle;
        private set => SetProperty(ref _readerSubtitle, value);
    }

    public BookItem? SelectedBook
    {
        get => _selectedBook;
        private set
        {
            if (SetProperty(ref _selectedBook, value))
            {
                OnPropertyChanged(nameof(HasSelectedBook));
            }
        }
    }

    public bool HasSelectedBook => SelectedBook is not null;

    public double ReaderFontSize
    {
        get => _readerFontSize;
        set
        {
            if (SetProperty(ref _readerFontSize, Math.Clamp(value, 16, 34)))
            {
                _snapshot.Settings.ReaderFontSize = _readerFontSize;
                OnPropertyChanged(nameof(ReaderLineHeight));
                InvalidateReaderLayout();
                _ = SaveSnapshotAsync();
            }
        }
    }

    public double ReaderProgress
    {
        get => _readerProgress;
        private set
        {
            if (SetProperty(ref _readerProgress, Math.Clamp(value, 0, 100)))
            {
                OnPropertyChanged(nameof(ReaderProgressDetails));
                OnPropertyChanged(nameof(ReaderProgressPercentLabel));
            }
        }
    }

    public string ReaderTheme
    {
        get => _readerTheme;
        set
        {
            if (SetProperty(ref _readerTheme, value))
            {
                _snapshot.Settings.ReaderTheme = value;
                _ = SaveSnapshotAsync();
                OnPropertyChanged(nameof(ReaderForeground));
                OnPropertyChanged(nameof(ReaderBackground));
            }
        }
    }

    public string ReaderBackground => ReaderTheme switch
    {
        "Night" => "#121212",
        "Paper" => "#F5F1E8",
        _ => "#FFF8E6"
    };

    public string ReaderForeground => ReaderTheme switch
    {
        "Night" => "#F0EDE5",
        _ => "#241F1C"
    };

    public bool HasToken
    {
        get => _hasToken;
        private set
        {
            if (SetProperty(ref _hasToken, value))
            {
                OnPropertyChanged(nameof(TokenStateLabel));
            }
        }
    }

    public string TokenStateLabel => HasToken ? "OAuth-токен сохранён в Windows Credential Locker" : "Токен не добавлен";
    public string BookCountLabel => string.IsNullOrWhiteSpace(LibrarySearchQuery)
        ? $"{_snapshot.Books.Count} книг"
        : $"{LibraryBooks.Count} из {_snapshot.Books.Count} книг";
    public string OfflineCountLabel => $"{OfflineBooks.Count} оффлайн";
    public string QueueCountLabel => $"{PendingOperations.Count} в очереди";
    public string LastSyncLabel => _snapshot.Settings.LastSyncAt is null
        ? "Синхронизации ещё не было"
        : $"Последняя синхронизация: {_snapshot.Settings.LastSyncAt.Value.LocalDateTime:g}";

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await RunBusyAsync(async () =>
        {
            _snapshot = await _store.LoadAsync(cancellationToken);
            AppTheme = _snapshot.Settings.AppTheme;
            ReaderFontSize = _snapshot.Settings.ReaderFontSize;
            ReaderTheme = _snapshot.Settings.ReaderTheme;
            ReaderFontFamily = _snapshot.Settings.ReaderFontFamily;
            ReaderLineSpacing = _snapshot.Settings.ReaderLineSpacing;
            ReaderMargins = _snapshot.Settings.ReaderMargins;

            var token = _tokenStore.LoadToken();
            _api.SetToken(token);
            HasToken = !string.IsNullOrWhiteSpace(token);

            RefreshCollections();

            if (HasToken)
            {
                await LoadProfileAsync(cancellationToken);
                await SyncAsync(silent: true, cancellationToken);
            }
            else
            {
                StatusText = "Можно искать книги без токена, но библиотека и синхронизация требуют OAuth.";
            }
        }, "Загружаю локальную библиотеку...");
    }

    public async Task SaveTokenAsync(string token, CancellationToken cancellationToken = default)
    {
        await RunBusyAsync(async () =>
        {
            var normalizedToken = ExtractOAuthToken(token);
            if (string.IsNullOrWhiteSpace(normalizedToken))
            {
                ClearToken();
                return;
            }

            _api.SetToken(normalizedToken);
            var profile = await _api.GetProfileAsync(cancellationToken);
            _tokenStore.SaveToken(normalizedToken);
            HasToken = true;
            ProfileName = profile?.DisplayName ?? "Профиль";
            StatusText = "Токен проверен и сохранён.";
            await SyncAsync(silent: true, cancellationToken);
        }, "Проверяю токен...");
    }

    public void ClearToken()
    {
        _tokenStore.ClearToken();
        _api.SetToken(null);
        HasToken = false;
        ProfileName = "Гость";
        StatusText = "Токен удалён. Оффлайн-книги остались на устройстве.";
    }

    public async Task RefreshLibraryAsync(CancellationToken cancellationToken = default)
    {
        await RunBusyAsync(async () =>
        {
            if (!HasToken)
            {
                StatusText = "Для загрузки личной библиотеки нужен OAuth-токен.";
                return;
            }

            var remote = await _api.GetMyLibraryAsync(cancellationToken);
            foreach (var remoteBook in remote)
            {
                var local = _snapshot.Books.FirstOrDefault(book => book.Id == remoteBook.Id);
                if (local is null)
                {
                    _snapshot.Books.Add(remoteBook);
                }
                else
                {
                    local.MergeRemote(remoteBook);
                }
            }

            await SaveSnapshotAsync(cancellationToken);
            RefreshCollections();
            StatusText = $"Библиотека обновлена: {remote.Count} книг с сервера.";
        }, "Обновляю библиотеку...");
    }

    public async Task SearchAsync(CancellationToken cancellationToken = default)
    {
        var query = SearchQuery.Trim();
        if (query.Length < 2)
        {
            StatusText = "Введите хотя бы два символа для поиска.";
            return;
        }

        await RunBusyAsync(async () =>
        {
            SearchResults.Clear();
            var results = await _api.SearchTextBooksAsync(query, cancellationToken);
            var localIds = _snapshot.Books.Select(book => book.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var item in results)
            {
                // The book counts as "in library" if it is already stored locally or
                // the server marked it as such in the search result.
                item.IsInLibrary = item.IsInLibrary || localIds.Contains(item.Id);
                SearchResults.Add(item);
            }

            StatusText = results.Count == 0
                ? "Поиск ничего не нашёл."
                : $"Найдено {results.Count} текстовых книг.";
        }, "Ищу книги...");
    }

    public async Task AddToLibraryAsync(BookItem source, CancellationToken cancellationToken = default)
    {
        await RunBusyAsync(async () =>
        {
            // Reflect the change on the source card too (e.g. the search result),
            // so its button flips to the "in library" state immediately.
            source.IsInLibrary = true;

            var local = _snapshot.Books.FirstOrDefault(book => book.Id == source.Id);
            if (local is null)
            {
                local = source.Clone();
                local.IsInLibrary = true;
                local.State = "pending";
                _snapshot.Books.Insert(0, local);
            }
            else
            {
                local.IsInLibrary = true;
            }

            _syncService.QueueAdd(_snapshot, local);
            await SaveSnapshotAsync(cancellationToken);
            RefreshCollections();
            StatusText = $"«{local.Title}» добавлена в локальную библиотеку.";

            if (HasToken && NetworkInterface.GetIsNetworkAvailable())
            {
                await SyncAsync(silent: true, cancellationToken);
            }
        }, "Добавляю книгу...");
    }

    public async Task RemoveFromLibraryAsync(BookItem book, CancellationToken cancellationToken = default)
    {
        await RunBusyAsync(async () =>
        {
            _syncService.QueueRemove(_snapshot, book);
            _snapshot.Books.RemoveAll(item => item.Id == book.Id);
            await SaveSnapshotAsync(cancellationToken);
            RefreshCollections();
            StatusText = $"«{book.Title}» удалена локально. Удаление с сервера будет синхронизировано.";
        }, "Удаляю книгу...");
    }

    public async Task DownloadBookAsync(BookItem book, CancellationToken cancellationToken = default)
    {
        await RunBusyAsync(async () =>
        {
            var local = EnsureLocalBook(book);

            try
            {
                await _store.CacheCoverAsync(local, _api, cancellationToken);
            }
            catch (Exception ex)
            {
                StatusText = $"Обложку не удалось скачать: {ex.Message}";
            }

            try
            {
                if (!HasToken)
                {
                    StatusText = "Для скачивания полного текста нужен OAuth-токен. Метаданные сохранены локально.";
                    local.IsDownloaded = true;
                    await SaveSnapshotAsync(cancellationToken);
                    RefreshCollections();
                    return;
                }

                var epubBytes = await _api.DownloadBookContentAsync(local.Id, cancellationToken);
                await _store.SaveBookEpubAsync(local, epubBytes, cancellationToken);
                StatusText = $"«{local.Title}» скачана как EPUB и доступна в читалке.";
            }
            catch (Exception ex)
            {
                local.IsDownloaded = true;
                await TryFallbackTextPayloadAsync(local, ex, cancellationToken);
            }

            await SaveSnapshotAsync(cancellationToken);
            RefreshCollections();
        }, "Скачиваю книгу...");
    }

    public async Task ImportTextAsync(BookItem book, string filePath, CancellationToken cancellationToken = default)
    {
        await RunBusyAsync(async () =>
        {
            var local = EnsureLocalBook(book);
            await _store.ImportTextAsync(local, filePath, cancellationToken);
            await SaveSnapshotAsync(cancellationToken);
            RefreshCollections();
            await OpenReaderAsync(local, cancellationToken);
            StatusText = $"Текст для «{local.Title}» импортирован и доступен оффлайн.";
        }, "Импортирую текст...");
    }

    public async Task OpenReaderAsync(BookItem book, CancellationToken cancellationToken = default)
    {
        var local = EnsureLocalBook(book);
        SelectedBook = local;
        _snapshot.Settings.LastSelectedBookId = local.Id;
        ReaderTitle = local.Title;
        ReaderSubtitle = $"{local.AuthorLine} · {local.OfflineLabel}";
        ReaderProgress = local.ProgressPercent;

        _readerDocument = await _store.LoadReaderDocumentAsync(local, cancellationToken);
        if (_readerDocument is null || _readerDocument.Chapters.Count == 0)
        {
            _readerDocument = BuildSingleChapterDocument(
                local,
                "Текст не загружен",
                BuildMissingTextMessage(local));
        }

        _paginator = new ReaderPaginator(_readerDocument, IsRenderableReaderBlock);
        _chapterPages.Clear();
        _readerPosition = RestoreReaderPosition(local);
        ShowReaderPosition(persist: false);
        ReaderSearchResults.Clear();
        ReaderSearchSummary = string.Empty;
        RebuildReaderBookmarks();

        await SaveSnapshotAsync(cancellationToken);
    }

    private static readonly string[] FontFamilies = ["Georgia", "Cambria", "Times New Roman", "Segoe UI", "Verdana"];

    public IReadOnlyList<string> ReaderFontFamilies => FontFamilies;

    public IReadOnlyList<string> ReaderMarginOptions { get; } = ["Узкие", "Обычные", "Широкие"];

    public string ReaderFontFamily
    {
        get => _readerFontFamily;
        set
        {
            var normalized = FontFamilies.Contains(value) ? value : "Georgia";
            if (SetProperty(ref _readerFontFamily, normalized))
            {
                _snapshot.Settings.ReaderFontFamily = normalized;
                InvalidateReaderLayout();
                _ = SaveSnapshotAsync();
            }
        }
    }

    public double ReaderLineSpacing
    {
        get => _readerLineSpacing;
        set
        {
            if (SetProperty(ref _readerLineSpacing, Math.Round(Math.Clamp(value, 1.2, 2.2), 2)))
            {
                _snapshot.Settings.ReaderLineSpacing = _readerLineSpacing;
                OnPropertyChanged(nameof(ReaderLineHeight));
                InvalidateReaderLayout();
                _ = SaveSnapshotAsync();
            }
        }
    }

    // Stored as Narrow/Normal/Wide, shown in Russian.
    public string ReaderMargins
    {
        get => _readerMargins;
        set
        {
            var normalized = value switch
            {
                "Узкие" or "Narrow" => "Narrow",
                "Широкие" or "Wide" => "Wide",
                _ => "Normal"
            };
            if (SetProperty(ref _readerMargins, normalized))
            {
                _snapshot.Settings.ReaderMargins = normalized;
                OnPropertyChanged(nameof(ReaderMarginsLabel));
                OnPropertyChanged(nameof(ReaderHorizontalPadding));
                _ = SaveSnapshotAsync();
            }
        }
    }

    public string ReaderMarginsLabel
    {
        get => ReaderMargins switch
        {
            "Narrow" => "Узкие",
            "Wide" => "Широкие",
            _ => "Обычные"
        };
        set => ReaderMargins = value;
    }

    public double ReaderHorizontalPadding => ReaderMargins switch
    {
        "Narrow" => 24,
        "Wide" => 110,
        _ => 56
    };

    public ObservableCollection<ReaderJumpItem> ReaderBookmarks { get; } = [];

    public ObservableCollection<ReaderJumpItem> ReaderSearchResults { get; } = [];

    public bool IsCurrentPageBookmarked => FindCurrentPageBookmark() is not null;

    public string ReaderSearchSummary
    {
        get => _readerSearchSummary;
        private set => SetProperty(ref _readerSearchSummary, value);
    }

    // Plain text of the page on the left, for reading aloud.
    public string ReaderCurrentPageText => ReaderText;

    public void ShowStatus(string text)
    {
        StatusText = text;
    }

    public async Task ToggleBookmarkAsync(CancellationToken cancellationToken = default)
    {
        if (SelectedBook is null || _paginator is null || !CanLayoutReader)
        {
            return;
        }

        var existing = FindCurrentPageBookmark();
        if (existing is not null)
        {
            SelectedBook.Bookmarks.Remove(existing);
        }
        else
        {
            var start = GetChapterPages(_readerChapterIndex)[ReaderPageIndex].Start;
            var snippet = string.Join(' ', ReaderPageBlocks.Select(b => b.Text).Where(t => !string.IsNullOrWhiteSpace(t)));
            SelectedBook.Bookmarks.Add(new ReaderBookmark
            {
                ChapterIndex = start.Chapter,
                BlockIndex = start.Block,
                CharOffset = start.Offset,
                ChapterTitle = ReaderCurrentChapterTitle,
                Snippet = Shorten(snippet, 140),
                Progress = _paginator.ProgressOf(start)
            });
        }

        RebuildReaderBookmarks();
        await SaveSnapshotAsync(cancellationToken);
    }

    public async Task RemoveBookmarkAsync(ReaderJumpItem item, CancellationToken cancellationToken = default)
    {
        if (SelectedBook is null || item.Bookmark is null)
        {
            return;
        }

        SelectedBook.Bookmarks.Remove(item.Bookmark);
        RebuildReaderBookmarks();
        await SaveSnapshotAsync(cancellationToken);
    }

    public void SearchInBook(string query)
    {
        ReaderSearchResults.Clear();
        query = query.Trim();
        if (_paginator is null || query.Length < 2)
        {
            ReaderSearchSummary = query.Length == 0 ? string.Empty : "Введите хотя бы два символа";
            return;
        }

        const int limit = 300;
        var total = 0;
        for (var chapter = 0; chapter < _paginator.ChapterCount; chapter++)
        {
            var blocks = _paginator.GetChapterBlocks(chapter);
            var chapterTitle = GetChapterTitle(_paginator.Document.Chapters[chapter], chapter);
            for (var block = 0; block < blocks.Count; block++)
            {
                var text = blocks[block].Text;
                var index = text.IndexOf(query, StringComparison.CurrentCultureIgnoreCase);
                while (index >= 0)
                {
                    total++;
                    if (ReaderSearchResults.Count < limit)
                    {
                        var position = new ReaderPosition(chapter, block, index);
                        ReaderSearchResults.Add(new ReaderJumpItem
                        {
                            ChapterIndex = chapter,
                            BlockIndex = block,
                            CharOffset = index,
                            Title = Snippet(text, index, query.Length),
                            Details = chapterTitle,
                            Trailing = $"{_paginator.ProgressOf(position):0}%"
                        });
                    }

                    index = text.IndexOf(query, index + query.Length, StringComparison.CurrentCultureIgnoreCase);
                }
            }
        }

        ReaderSearchSummary = total switch
        {
            0 => "Ничего не найдено",
            > limit => $"Найдено {total}, показаны первые {limit}",
            _ => $"Найдено: {total}"
        };
    }

    public async Task GoToReaderPositionAsync(int chapter, int block, int offset, CancellationToken cancellationToken = default)
    {
        if (SelectedBook is null || _paginator is null)
        {
            return;
        }

        _readerPosition = new ReaderPosition(chapter, block, offset);
        ShowReaderPosition(persist: true);
        await SaveSnapshotAsync(cancellationToken);
    }

    private ReaderBookmark? FindCurrentPageBookmark()
    {
        if (SelectedBook is null || _paginator is null || !CanLayoutReader || _chapterPages.Count == 0)
        {
            return null;
        }

        var pages = GetChapterPages(_readerChapterIndex);
        if (ReaderPageIndex >= pages.Count)
        {
            return null;
        }

        var start = pages[ReaderPageIndex].Start;
        var end = ReaderPageIndex + 1 < pages.Count
            ? pages[ReaderPageIndex + 1].Start
            : new ReaderPosition(_readerChapterIndex + 1, 0, 0);
        return SelectedBook.Bookmarks.FirstOrDefault(bookmark =>
        {
            var position = new ReaderPosition(bookmark.ChapterIndex, bookmark.BlockIndex, bookmark.CharOffset);
            return position >= start && position < end;
        });
    }

    private void RebuildReaderBookmarks()
    {
        ReaderBookmarks.Clear();
        if (SelectedBook is not null)
        {
            foreach (var bookmark in SelectedBook.Bookmarks
                .OrderBy(b => new ReaderPosition(b.ChapterIndex, b.BlockIndex, b.CharOffset)))
            {
                ReaderBookmarks.Add(new ReaderJumpItem
                {
                    ChapterIndex = bookmark.ChapterIndex,
                    BlockIndex = bookmark.BlockIndex,
                    CharOffset = bookmark.CharOffset,
                    Title = bookmark.Snippet,
                    Details = $"{bookmark.ChapterTitle} · {bookmark.CreatedAt.LocalDateTime:d MMM, HH:mm}",
                    Trailing = $"{bookmark.Progress:0}%",
                    Bookmark = bookmark
                });
            }
        }

        OnPropertyChanged(nameof(IsCurrentPageBookmarked));
    }

    private static string Snippet(string text, int index, int length)
    {
        var start = Math.Max(0, index - 50);
        var end = Math.Min(text.Length, index + length + 70);
        var snippet = text[start..end].Trim();
        return (start > 0 ? "…" : string.Empty) + snippet + (end < text.Length ? "…" : string.Empty);
    }

    private static string Shorten(string text, int max)
    {
        text = text.Trim();
        return text.Length <= max ? text : text[..max].TrimEnd() + "…";
    }

    public async Task SetReaderProgressAsync(double progress, CancellationToken cancellationToken = default)
    {
        if (SelectedBook is null || _paginator is null)
        {
            return;
        }

        _readerPosition = _paginator.PositionFromProgress(progress);
        ShowReaderPosition(persist: true);
        await SaveSnapshotAsync(cancellationToken);
    }

    public Task GoToNextReaderPageAsync(int step = 1, CancellationToken cancellationToken = default)
    {
        return MoveReaderPagesAsync(Math.Max(1, step), cancellationToken);
    }

    public Task GoToPreviousReaderPageAsync(int step = 1, CancellationToken cancellationToken = default)
    {
        return MoveReaderPagesAsync(-Math.Max(1, step), cancellationToken);
    }

    private async Task MoveReaderPagesAsync(int delta, CancellationToken cancellationToken)
    {
        if (SelectedBook is null || _paginator is null || !CanLayoutReader)
        {
            return;
        }

        var chapter = _readerChapterIndex;
        var index = ReaderPageIndex;
        for (var step = 0; step < Math.Abs(delta); step++)
        {
            if (delta > 0)
            {
                if (index + 1 < GetChapterPages(chapter).Count)
                {
                    index++;
                }
                else if (chapter + 1 < _paginator.ChapterCount)
                {
                    chapter++;
                    index = 0;
                }
                else
                {
                    break;
                }
            }
            else if (index > 0)
            {
                index--;
            }
            else if (chapter > 0)
            {
                chapter--;
                index = GetChapterPages(chapter).Count - 1;
            }
            else
            {
                break;
            }
        }

        if (chapter == _readerChapterIndex && index == ReaderPageIndex)
        {
            return;
        }

        _readerPosition = GetChapterPages(chapter)[index].Start;
        ShowReaderPage(chapter, index, persist: true);
        // Reading progress stays on this device only — it is deliberately not queued
        // for upload (the server has no writable progress endpoint).
        await SaveSnapshotAsync(cancellationToken);
    }

    public void SetReaderMeasurer(IReaderBlockMeasurer measurer)
    {
        _readerMeasurer = measurer;
    }

    public void UpdateReaderViewport(double width, double height)
    {
        if (width < 200 || height < 200)
        {
            return;
        }

        if (Math.Abs(width - _readerViewportWidth) < 1 && Math.Abs(height - _readerViewportHeight) < 1)
        {
            return;
        }

        _readerViewportWidth = width;
        _readerViewportHeight = height;
        InvalidateReaderLayout();
    }

    // Page breaks depend on font and viewport; the anchor position doesn't.
    public void InvalidateReaderLayout()
    {
        _chapterPages.Clear();
        ShowReaderPosition(persist: false);
    }

    public async Task SyncAsync(bool silent = false, CancellationToken cancellationToken = default)
    {
        if (!silent)
        {
            IsBusy = true;
            StatusText = "Синхронизирую...";
        }

        try
        {
            var result = await _syncService.SynchronizeAsync(_snapshot, cancellationToken);
            SyncStatus = result.Message;
            StatusText = result.Message;
            RefreshCollections();
        }
        catch (Exception ex)
        {
            SyncStatus = $"Синхронизация не удалась: {ex.Message}";
            StatusText = SyncStatus;
        }
        finally
        {
            if (!silent)
            {
                IsBusy = false;
            }
        }
    }

    public void SetReaderThemeFromToggle(bool nightMode)
    {
        ReaderTheme = nightMode ? "Night" : "Warm";
    }

    private async Task LoadProfileAsync(CancellationToken cancellationToken)
    {
        try
        {
            var profile = await _api.GetProfileAsync(cancellationToken);
            ProfileName = profile?.DisplayName ?? "Профиль";
        }
        catch (Exception ex)
        {
            ProfileName = "Профиль недоступен";
            StatusText = $"Профиль не загрузился: {ex.Message}";
        }
    }

    private BookItem EnsureLocalBook(BookItem source)
    {
        var local = _snapshot.Books.FirstOrDefault(book => book.Id == source.Id);
        if (local is not null)
        {
            return local;
        }

        local = source.Clone();
        local.IsInLibrary = true;
        _snapshot.Books.Insert(0, local);
        RefreshCollections();
        return local;
    }

    private async Task TryFallbackTextPayloadAsync(BookItem local, Exception epubException, CancellationToken cancellationToken)
    {
        try
        {
            var text = await _api.TryGetBookTextAsync(local.Id, cancellationToken);
            if (!string.IsNullOrWhiteSpace(text))
            {
                await _store.SaveBookTextAsync(local, text, cancellationToken);
                StatusText = $"«{local.Title}» сохранена текстовым payload. EPUB endpoint не сработал: {epubException.Message}";
                return;
            }
        }
        catch
        {
        }

        StatusText = $"Метаданные сохранены. EPUB/text не скачались: {epubException.Message}";
    }

    private bool CanLayoutReader => _readerMeasurer is not null && _readerViewportHeight >= 200;

    private List<ReaderPage> GetChapterPages(int chapter)
    {
        if (!_chapterPages.TryGetValue(chapter, out var pages))
        {
            pages = _paginator!.PaginateChapter(chapter, _readerMeasurer!, _readerViewportHeight);
            _chapterPages[chapter] = pages;
        }

        return pages;
    }

    private ReaderPosition RestoreReaderPosition(BookItem book)
    {
        if (_paginator is null)
        {
            return ReaderPosition.Start;
        }

        // The saved position is trusted only while the book's progress hasn't moved
        // elsewhere (the server may be further along after a sync).
        if (book.ReaderPositionProgress >= 0 && Math.Abs(book.ProgressPercent - book.ReaderPositionProgress) < 0.5)
        {
            return _paginator.Clamp(new ReaderPosition(book.ReaderChapterIndex, book.ReaderBlockIndex, book.ReaderCharOffset));
        }

        return _paginator.PositionFromProgress(book.ProgressPercent);
    }

    private void ShowReaderPosition(bool persist)
    {
        if (_paginator is null || _paginator.ChapterCount == 0)
        {
            ShowReaderMessage("Выберите книгу или скачайте текст для чтения.");
            return;
        }

        if (!CanLayoutReader)
        {
            return;
        }

        _readerPosition = _paginator.Clamp(_readerPosition);
        var pages = GetChapterPages(_readerPosition.Chapter);
        ShowReaderPage(_readerPosition.Chapter, ReaderPaginator.FindPageContaining(pages, _readerPosition), persist);
    }

    private void ShowReaderMessage(string message)
    {
        _readerChapterIndex = 0;
        _readerChapterPageCount = 1;
        ReaderPageIndex = 0;
        ReaderPageBlocks = [new ReaderBlock { Kind = ReaderBlockKind.Paragraph, Text = message }];
        ReaderNextPageBlocks = Array.Empty<ReaderBlock>();
        ReaderText = message;
        ReaderCurrentChapterTitle = string.Empty;
        ReaderProgress = 0;
        ReaderTocItems.Clear();
        RaiseReaderNavigationChanged();
    }

    private void ShowReaderPage(int chapter, int pageIndex, bool persist)
    {
        var pages = GetChapterPages(chapter);
        pageIndex = Math.Clamp(pageIndex, 0, pages.Count - 1);
        var page = pages[pageIndex];

        _readerChapterIndex = chapter;
        _readerChapterPageCount = pages.Count;
        ReaderPageIndex = pageIndex;
        ReaderPageBlocks = page.Blocks;
        ReaderNextPageBlocks = GetFollowingPage(chapter, pageIndex)?.Blocks ?? Array.Empty<ReaderBlock>();
        ReaderText = string.Join(
            "\n\n",
            page.Blocks
                .Where(block => !string.IsNullOrWhiteSpace(block.Text))
                .Select(block => block.Text.Trim()));
        ReaderCurrentChapterTitle = GetChapterTitle(_paginator!.Document.Chapters[chapter], chapter);
        ReaderProgress = IsLastReaderPage(chapter, pageIndex) ? 100 : _paginator.ProgressOf(page.Start);

        if (SelectedBook is not null)
        {
            if (persist)
            {
                SelectedBook.ReaderChapterIndex = _readerPosition.Chapter;
                SelectedBook.ReaderBlockIndex = _readerPosition.Block;
                SelectedBook.ReaderCharOffset = _readerPosition.Offset;
                SelectedBook.ProgressPercent = ReaderProgress;
                SelectedBook.ReaderPositionProgress = ReaderProgress;
                SelectedBook.State = ReaderProgress >= 99.5 ? "finished" : ReaderProgress > 0 ? "reading" : "pending";
            }

            ReaderSubtitle = $"{SelectedBook.AuthorLine} · {ReaderProgressDetails}";
        }

        RebuildReaderTocItems();
        RaiseReaderNavigationChanged();
        OnPropertyChanged(nameof(IsCurrentPageBookmarked));
    }

    private ReaderPage? GetFollowingPage(int chapter, int pageIndex)
    {
        var pages = GetChapterPages(chapter);
        if (pageIndex + 1 < pages.Count)
        {
            return pages[pageIndex + 1];
        }

        return chapter + 1 < _paginator!.ChapterCount ? GetChapterPages(chapter + 1)[0] : null;
    }

    private bool IsLastReaderPage(int chapter, int pageIndex)
    {
        return _paginator is not null
            && chapter == _paginator.ChapterCount - 1
            && pageIndex == GetChapterPages(chapter).Count - 1;
    }

    private void RaiseReaderNavigationChanged()
    {
        OnPropertyChanged(nameof(ReaderPageCount));
        OnPropertyChanged(nameof(ReaderPageLabel));
        OnPropertyChanged(nameof(ReaderProgressDetails));
        OnPropertyChanged(nameof(CanGoToPreviousReaderPage));
        OnPropertyChanged(nameof(CanGoToNextReaderPage));
    }

    private static bool IsRenderableReaderBlock(ReaderBlock block)
    {
        return block.Kind == ReaderBlockKind.Image
            ? !string.IsNullOrWhiteSpace(block.ImagePath) && File.Exists(block.ImagePath)
            : !string.IsNullOrWhiteSpace(block.Text);
    }

    private void RebuildReaderTocItems()
    {
        ReaderTocItems.Clear();
        if (_paginator is null)
        {
            return;
        }

        for (var chapterIndex = 0; chapterIndex < _paginator.ChapterCount; chapterIndex++)
        {
            if (_paginator.GetChapterBlocks(chapterIndex).Count == 0)
            {
                continue;
            }

            ReaderTocItems.Add(new ReaderTocItem
            {
                ChapterIndex = chapterIndex,
                Title = GetChapterTitle(_paginator.Document.Chapters[chapterIndex], chapterIndex),
                ProgressText = $"{_paginator.ProgressOf(new ReaderPosition(chapterIndex, 0, 0)):0}%",
                IsCurrent = chapterIndex == _readerChapterIndex
            });
        }
    }

    public async Task GoToChapterAsync(ReaderTocItem item, CancellationToken cancellationToken = default)
    {
        if (SelectedBook is null || _paginator is null)
        {
            return;
        }

        _readerPosition = new ReaderPosition(item.ChapterIndex, 0, 0);
        ShowReaderPosition(persist: true);
        await SaveSnapshotAsync(cancellationToken);
    }

    private static string GetChapterTitle(ReaderChapter chapter, int index)
    {
        if (!string.IsNullOrWhiteSpace(chapter.Title))
        {
            return chapter.Title.Trim();
        }

        var heading = chapter.Blocks.FirstOrDefault(block =>
            (block.Kind is ReaderBlockKind.Title or ReaderBlockKind.Subtitle)
            && !string.IsNullOrWhiteSpace(block.Text))?.Text;

        return string.IsNullOrWhiteSpace(heading) ? $"Глава {index + 1}" : heading.Trim();
    }

    private static ReaderDocument BuildSingleChapterDocument(BookItem book, string chapterTitle, string text)
    {
        var blocks = Regex.Split(text.Replace("\r\n", "\n").Replace('\r', '\n').Trim(), @"\n{2,}")
            .Where(block => !string.IsNullOrWhiteSpace(block))
            .Select(block => new ReaderBlock
            {
                Kind = ReaderBlockKind.Paragraph,
                Text = Regex.Replace(block.Trim(), @"\s+", " ")
            })
            .ToList();

        if (!string.IsNullOrWhiteSpace(chapterTitle))
        {
            blocks.Insert(0, new ReaderBlock
            {
                Kind = ReaderBlockKind.Title,
                Text = chapterTitle,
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
                    Title = chapterTitle,
                    Blocks = blocks
                }
            ]
        };
    }

    private async Task RunBusyAsync(Func<Task> action, string busyText)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        StatusText = busyText;
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task SaveSnapshotAsync(CancellationToken cancellationToken = default)
    {
        await _store.SaveAsync(_snapshot, cancellationToken);
        OnPropertyChanged(nameof(LastSyncLabel));
    }

    private void RefreshCollections()
    {
        RefreshLibraryCollection();

        OfflineBooks.Clear();
        foreach (var book in _snapshot.Books.Where(book => book.IsDownloaded || book.HasTextPackage).OrderBy(book => book.Title))
        {
            OfflineBooks.Add(book);
        }

        RefreshQueueCollection();
        OnPropertyChanged(nameof(OfflineCountLabel));
        OnPropertyChanged(nameof(LastSyncLabel));
    }

    private void RefreshLibraryCollection()
    {
        var query = LibrarySearchQuery.Trim();
        var books = _snapshot.Books
            .OrderByDescending(book => book.LocalUpdatedAt)
            .AsEnumerable();

        if (!string.IsNullOrWhiteSpace(query))
        {
            books = books.Where(book => MatchesLibrarySearch(book, query));
        }

        LibraryBooks.Clear();
        foreach (var book in books)
        {
            LibraryBooks.Add(book);
        }

        OnPropertyChanged(nameof(BookCountLabel));
    }

    private static bool MatchesLibrarySearch(BookItem book, string query)
    {
        var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            return true;
        }

        return tokens.All(token =>
            ContainsSearchToken(book.Title, token)
            || ContainsSearchToken(book.AuthorLine, token)
            || ContainsSearchToken(book.Annotation, token)
            || ContainsSearchToken(book.StateLabel, token)
            || ContainsSearchToken(book.OfflineLabel, token));
    }

    private static bool ContainsSearchToken(string? value, string token)
        => !string.IsNullOrWhiteSpace(value)
            && value.Contains(token, StringComparison.CurrentCultureIgnoreCase);

    private static string ExtractOAuthToken(string value)
    {
        var trimmed = value.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return string.Empty;
        }

        var match = Regex.Match(trimmed, @"(?:^|[#?&])access_token=([^&\s]+)");
        return match.Success ? Uri.UnescapeDataString(match.Groups[1].Value) : trimmed;
    }

    private static string NormalizeAppTheme(string? value)
        => value switch
        {
            "Light" or "Dark" or "System" => value,
            _ => "System"
        };

    private void RefreshQueueCollection()
    {
        PendingOperations.Clear();
        foreach (var operation in _snapshot.PendingOperations.OrderBy(operation => operation.CreatedAt))
        {
            PendingOperations.Add(operation);
        }

        OnPropertyChanged(nameof(QueueCountLabel));
    }

    private static string BuildMissingTextMessage(BookItem book)
    {
        var annotation = string.IsNullOrWhiteSpace(book.Annotation)
            ? "Описание книги не загружено."
            : book.Annotation;

        return $"""
Текст книги пока не сохранён на устройстве.

Что уже доступно:
{annotation}

Чтобы читать оффлайн, нажмите «Скачать». Если API не отдаёт полный текст, импортируйте свой текстовый файл для этой карточки. После этого читалка будет работать без интернета, а прогресс останется в локальной очереди синхронизации.
""";
    }
}
