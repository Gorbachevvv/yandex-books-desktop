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
    private List<ReaderPageContent> _readerPages = [];
    private int _readerPageIndex;
    private string _readerCurrentChapterTitle = string.Empty;
    private double _readerViewportWidth = 820;
    private double _readerViewportHeight = 620;
    private BookItem? _selectedBook;
    private double _readerFontSize = 21;
    private double _readerProgress;
    private string _readerTheme = "Warm";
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

    public int ReaderPageCount => Math.Max(1, _readerPages.Count);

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

    public bool CanGoToPreviousReaderPage => ReaderPageIndex > 0;

    public bool CanGoToNextReaderPage => ReaderPageIndex < ReaderPageCount - 1;

    public double ReaderLineHeight => ReaderFontSize * 1.62;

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
                RebuildReaderPages(preservePosition: true);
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

        RebuildReaderPages(preservePosition: true);

        await SaveSnapshotAsync(cancellationToken);
    }

    public async Task SetReaderProgressAsync(double progress, CancellationToken cancellationToken = default)
    {
        if (SelectedBook is null || _readerPages.Count == 0)
        {
            return;
        }

        await GoToReaderPageAsync(PageIndexFromProgress(progress), cancellationToken);
    }

    public async Task GoToNextReaderPageAsync(CancellationToken cancellationToken = default)
    {
        await GoToReaderPageAsync(ReaderPageIndex + 1, cancellationToken);
    }

    public async Task GoToPreviousReaderPageAsync(CancellationToken cancellationToken = default)
    {
        await GoToReaderPageAsync(ReaderPageIndex - 1, cancellationToken);
    }

    public async Task GoToReaderPageAsync(int pageIndex, CancellationToken cancellationToken = default)
    {
        if (SelectedBook is null || _readerPages.Count == 0)
        {
            return;
        }

        SetReaderPage(pageIndex, persist: true);
        // Reading progress stays on this device only — it is deliberately not queued
        // for upload (the server has no writable progress endpoint).
        await SaveSnapshotAsync(cancellationToken);
    }

    public void UpdateReaderViewport(double width, double height)
    {
        if (width < 320 || height < 320)
        {
            return;
        }

        if (Math.Abs(width - _readerViewportWidth) < 16 && Math.Abs(height - _readerViewportHeight) < 16)
        {
            return;
        }

        _readerViewportWidth = width;
        _readerViewportHeight = height;
        RebuildReaderPages(preservePosition: true);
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

    private void RebuildReaderPages(bool preservePosition)
    {
        if (_readerDocument is null || _readerDocument.Chapters.Count == 0)
        {
            _readerPages =
            [
                new ReaderPageContent(
                    0,
                    "Нет текста",
                    [
                        new ReaderBlock
                        {
                            Kind = ReaderBlockKind.Paragraph,
                            Text = "Выберите книгу или скачайте текст для чтения."
                        }
                    ])
            ];
            SetReaderPage(0, persist: false);
            return;
        }

        var progress = preservePosition
            ? SelectedBook?.ProgressPercent ?? ReaderProgress
            : ReaderProgress;
        var savedPageIndex = SelectedBook?.ReaderPageIndex ?? 0;
        var savedPageCount = SelectedBook?.ReaderPageCount ?? 0;

        _readerPages = PaginateDocument(_readerDocument, EstimatePageCharacterBudget());
        if (_readerPages.Count == 0)
        {
            _readerPages =
            [
                new ReaderPageContent(
                    0,
                    "Нет текста",
                    [
                        new ReaderBlock
                        {
                            Kind = ReaderBlockKind.Paragraph,
                            Text = "Текст не найден."
                        }
                    ])
            ];
        }

        OnPropertyChanged(nameof(ReaderPageCount));

        var targetIndex = savedPageCount == _readerPages.Count && savedPageIndex >= 0
            ? savedPageIndex
            : PageIndexFromProgress(progress);
        SetReaderPage(targetIndex, persist: false);
    }

    private void SetReaderPage(int pageIndex, bool persist)
    {
        if (_readerPages.Count == 0)
        {
            ReaderText = string.Empty;
            ReaderPageBlocks = Array.Empty<ReaderBlock>();
            ReaderNextPageBlocks = Array.Empty<ReaderBlock>();
            ReaderCurrentChapterTitle = string.Empty;
            ReaderPageIndex = 0;
            ReaderProgress = 0;
            ReaderTocItems.Clear();
            return;
        }

        var clamped = Math.Clamp(pageIndex, 0, _readerPages.Count - 1);
        var page = _readerPages[clamped];
        ReaderPageIndex = clamped;
        ReaderPageBlocks = page.Blocks;
        ReaderNextPageBlocks = clamped + 1 < _readerPages.Count
            ? _readerPages[clamped + 1].Blocks
            : Array.Empty<ReaderBlock>();
        ReaderText = string.Join(
            "\n\n",
            page.Blocks
                .Where(block => !string.IsNullOrWhiteSpace(block.Text))
                .Select(block => block.Text.Trim()));
        ReaderCurrentChapterTitle = page.ChapterTitle;
        ReaderProgress = ProgressFromPageIndex(clamped);

        if (SelectedBook is not null)
        {
            SelectedBook.ReaderPageIndex = clamped;
            SelectedBook.ReaderPageCount = _readerPages.Count;

            if (persist)
            {
                SelectedBook.ProgressPercent = ReaderProgress;
                SelectedBook.State = ReaderProgress >= 99.5 ? "finished" : ReaderProgress > 0 ? "reading" : "pending";
            }

            ReaderSubtitle = $"{SelectedBook.AuthorLine} · {ReaderProgressDetails}";
        }

        RebuildReaderTocItems();
        OnPropertyChanged(nameof(ReaderPageLabel));
        OnPropertyChanged(nameof(ReaderProgressDetails));
        OnPropertyChanged(nameof(CanGoToPreviousReaderPage));
        OnPropertyChanged(nameof(CanGoToNextReaderPage));
    }

    private int PageIndexFromProgress(double progress)
    {
        if (_readerPages.Count <= 1)
        {
            return 0;
        }

        if (progress >= 99)
        {
            return _readerPages.Count - 1;
        }

        var normalized = Math.Clamp(progress, 0, 100) / 100d;
        return Math.Clamp((int)Math.Round(normalized * (_readerPages.Count - 1)), 0, _readerPages.Count - 1);
    }

    private double ProgressFromPageIndex(int pageIndex)
    {
        if (_readerPages.Count <= 1)
        {
            return 0;
        }

        return Math.Clamp((pageIndex / (double)(_readerPages.Count - 1)) * 100d, 0, 100);
    }

    private int EstimatePageCharacterBudget()
    {
        var readableWidth = Math.Clamp(_readerViewportWidth, 360, 1240);
        var readableHeight = Math.Clamp(_readerViewportHeight, 320, 1800);
        var charsPerLine = Math.Max(30, (int)(readableWidth / (ReaderFontSize * 0.52)));
        var linesPerPage = Math.Max(8, (int)(readableHeight / (ReaderLineHeight * 0.88)));
        return Math.Clamp(charsPerLine * linesPerPage, 900, 9000);
    }

    private List<ReaderPageContent> PaginateDocument(ReaderDocument document, int pageBudget)
    {
        var pages = new List<ReaderPageContent>();
        for (var chapterIndex = 0; chapterIndex < document.Chapters.Count; chapterIndex++)
        {
            var chapter = document.Chapters[chapterIndex];
            var chapterTitle = GetChapterTitle(chapter, chapterIndex);
            var currentBlocks = new List<ReaderBlock>();
            var currentWeight = 0;

            var paginationBlocks = chapter.Blocks
                .Where(IsRenderableReaderBlock)
                .SelectMany(block => SplitBlockForPagination(block, pageBudget))
                .ToList();

            for (var blockIndex = 0; blockIndex < paginationBlocks.Count; blockIndex++)
            {
                var block = paginationBlocks[blockIndex];
                var blockWeight = EstimateBlockWeight(block, pageBudget);
                var hasAttachedCaption = (block.Kind == ReaderBlockKind.Image
                    && blockIndex + 1 < paginationBlocks.Count
                    && paginationBlocks[blockIndex + 1].Kind == ReaderBlockKind.ImageCaption)
                    || (block.Kind == ReaderBlockKind.CodeCaption
                        && blockIndex + 1 < paginationBlocks.Count
                        && paginationBlocks[blockIndex + 1].Kind == ReaderBlockKind.Code);
                if (hasAttachedCaption)
                {
                    blockWeight += EstimateBlockWeight(paginationBlocks[blockIndex + 1], pageBudget);
                }

                var isCodeContent = block.Kind == ReaderBlockKind.Code
                    || (block.Kind == ReaderBlockKind.CodeCaption && hasAttachedCaption);
                var isCodeContinuation = block.Kind == ReaderBlockKind.Code
                    && blockIndex > 0
                    && paginationBlocks[blockIndex - 1].Kind == ReaderBlockKind.Code;
                var effectivePageBudget = isCodeContent ? pageBudget * 0.78 : pageBudget;
                if (currentBlocks.Count > 0
                    && (isCodeContinuation || currentWeight + blockWeight > effectivePageBudget))
                {
                    pages.Add(new ReaderPageContent(chapterIndex, chapterTitle, currentBlocks));
                    currentBlocks = [];
                    currentWeight = 0;
                }

                currentBlocks.Add(block);
                if (hasAttachedCaption)
                {
                    currentBlocks.Add(paginationBlocks[++blockIndex]);
                }

                currentWeight += Math.Min(blockWeight, pageBudget);
            }

            if (currentBlocks.Count > 0)
            {
                pages.Add(new ReaderPageContent(chapterIndex, chapterTitle, currentBlocks));
            }
        }

        return pages;
    }

    private IEnumerable<ReaderBlock> SplitBlockForPagination(ReaderBlock block, int pageBudget)
    {
        if (block.Kind == ReaderBlockKind.Image)
        {
            yield return CloneBlock(block, string.Empty);
            yield break;
        }

        if (block.Kind == ReaderBlockKind.Code)
        {
            var lines = block.Text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var codeFontSize = Math.Max(13, ReaderFontSize - 3);
            var codeLineHeight = codeFontSize * 1.5;
            var maxLines = Math.Max(5, (int)((Math.Max(320, _readerViewportHeight) * 0.58 - 54) / codeLineHeight));
            for (var lineIndex = 0; lineIndex < lines.Length; lineIndex += maxLines)
            {
                yield return CloneBlock(
                    block,
                    string.Join('\n', lines.Skip(lineIndex).Take(maxLines)));
            }

            yield break;
        }

        var text = Regex.Replace(block.Text.Trim(), @"\s+", " ");
        if (string.IsNullOrWhiteSpace(text))
        {
            yield break;
        }

        var limit = Math.Clamp((int)(pageBudget * 0.82), 520, Math.Max(560, pageBudget - 120));
        if (block.Kind is ReaderBlockKind.Title or ReaderBlockKind.Subtitle || text.Length <= limit)
        {
            yield return CloneBlock(block, text);
            yield break;
        }

        while (text.Length > limit)
        {
            var cut = FindPageBreak(text, limit);
            yield return CloneBlock(block, text[..cut].Trim());
            text = text[cut..].TrimStart();
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            yield return CloneBlock(block, text);
        }
    }

    private static ReaderBlock CloneBlock(ReaderBlock source, string text)
    {
        return new ReaderBlock
        {
            Kind = source.Kind,
            Text = text,
            Centered = source.Centered,
            ImagePath = source.ImagePath,
            ImageWidth = source.ImageWidth,
            ImageHeight = source.ImageHeight,
            ImageAltText = source.ImageAltText
        };
    }

    private int EstimateBlockWeight(ReaderBlock block, int pageBudget)
    {
        if (block.Kind == ReaderBlockKind.Image)
        {
            var viewportWidth = Math.Max(360, _readerViewportWidth);
            var viewportHeight = Math.Max(320, _readerViewportHeight);
            var aspectRatio = block.ImageWidth > 0 && block.ImageHeight > 0
                ? block.ImageWidth / block.ImageHeight
                : 1.35;
            var renderedHeight = Math.Min(viewportWidth / Math.Max(0.1, aspectRatio), viewportHeight * 0.72);
            var pageFraction = Math.Clamp((renderedHeight / viewportHeight) + 0.08, 0.28, 0.8);
            return (int)Math.Round(pageBudget * pageFraction);
        }

        if (block.Kind == ReaderBlockKind.Code)
        {
            var lineCount = Math.Max(1, block.Text.Count(ch => ch == '\n') + 1);
            var codeFontSize = Math.Max(13, ReaderFontSize - 3);
            var renderedHeight = 54 + lineCount * codeFontSize * 1.5;
            var pageFraction = Math.Clamp(renderedHeight / Math.Max(320, _readerViewportHeight), 0.2, 0.78);
            return (int)Math.Round(pageBudget * pageFraction);
        }

        var textWeight = Math.Max(20, block.Text.Length);
        return block.Kind switch
        {
            ReaderBlockKind.Title => textWeight + 360,
            ReaderBlockKind.Subtitle => textWeight + 220,
            ReaderBlockKind.Quote => textWeight + 90,
            ReaderBlockKind.ListItem => textWeight + 58,
            ReaderBlockKind.Separator => 260,
            ReaderBlockKind.ImageCaption => textWeight + 68,
            ReaderBlockKind.CodeCaption => textWeight + 76,
            _ => textWeight + 42
        };
    }

    private static bool IsRenderableReaderBlock(ReaderBlock block)
    {
        return block.Kind == ReaderBlockKind.Image
            ? !string.IsNullOrWhiteSpace(block.ImagePath) && File.Exists(block.ImagePath)
            : !string.IsNullOrWhiteSpace(block.Text);
    }

    private static int FindPageBreak(string text, int limit)
    {
        limit = Math.Clamp(limit, 1, text.Length);
        var preferredStart = Math.Max(0, limit - 260);
        var paragraphBreak = text.LastIndexOf("\n", limit - 1, limit - preferredStart, StringComparison.Ordinal);
        if (paragraphBreak > preferredStart)
        {
            return paragraphBreak + 1;
        }

        var sentenceWindow = text[..limit];
        var sentenceBreak = Math.Max(
            Math.Max(sentenceWindow.LastIndexOf(". ", StringComparison.Ordinal), sentenceWindow.LastIndexOf("! ", StringComparison.Ordinal)),
            sentenceWindow.LastIndexOf("? ", StringComparison.Ordinal));
        if (sentenceBreak > preferredStart)
        {
            return sentenceBreak + 2;
        }

        var space = sentenceWindow.LastIndexOf(' ');
        return space > preferredStart ? space + 1 : limit;
    }

    private void RebuildReaderTocItems()
    {
        ReaderTocItems.Clear();
        if (_readerDocument is null || _readerPages.Count == 0)
        {
            return;
        }

        var currentChapterIndex = _readerPages[ReaderPageIndex].ChapterIndex;
        for (var chapterIndex = 0; chapterIndex < _readerDocument.Chapters.Count; chapterIndex++)
        {
            var pageIndex = _readerPages.FindIndex(page => page.ChapterIndex == chapterIndex);
            if (pageIndex < 0)
            {
                continue;
            }

            ReaderTocItems.Add(new ReaderTocItem
            {
                ChapterIndex = chapterIndex,
                PageIndex = pageIndex,
                Title = GetChapterTitle(_readerDocument.Chapters[chapterIndex], chapterIndex),
                ProgressText = $"{ProgressFromPageIndex(pageIndex):0}%",
                IsCurrent = currentChapterIndex == chapterIndex
            });
        }
    }

    public async Task GoToChapterAsync(ReaderTocItem item, CancellationToken cancellationToken = default)
    {
        if (SelectedBook is null)
        {
            return;
        }

        await GoToReaderPageAsync(item.PageIndex, cancellationToken);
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

    private sealed record ReaderPageContent(int ChapterIndex, string ChapterTitle, List<ReaderBlock> Blocks);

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
