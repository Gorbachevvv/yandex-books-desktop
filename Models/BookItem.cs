using System.Text.Json.Serialization;
using YandexBooksDesktop.Infrastructure;

namespace YandexBooksDesktop.Models;

public sealed class BookItem : ObservableObject
{
    private double _progressPercent;
    private double _remoteProgressPercent;
    private bool _isInLibrary;
    private bool _isDownloaded;
    private bool _hasTextPackage;
    private string? _localCoverPath;
    private string? _localEpubPath;
    private string? _localReaderDocumentPath;
    private string? _localTextPath;
    private int _readerPageIndex;
    private int _readerPageCount;
    private string _state = "pending";
    private DateTimeOffset _localUpdatedAt = DateTimeOffset.UtcNow;
    private DateTimeOffset? _remoteUpdatedAt;

    public string Id { get; set; } = string.Empty;
    public string? LibraryCardId { get; set; }
    public string Title { get; set; } = "Без названия";
    public string Authors { get; set; } = "Автор не указан";
    public string Annotation { get; set; } = string.Empty;
    public string? CoverUrl { get; set; }
    public string? BackgroundColorHex { get; set; }
    public string Source { get; set; } = "Yandex Books";
    public int ReadersCount { get; set; }
    public string? SubscriptionLevel { get; set; }

    public bool IsInLibrary
    {
        get => _isInLibrary;
        set
        {
            if (SetProperty(ref _isInLibrary, value))
            {
                OnPropertyChanged(nameof(CanAddToLibrary));
            }
        }
    }

    /// <summary>Local reading position, driven by the in-app reader.</summary>
    public double ProgressPercent
    {
        get => _progressPercent;
        set
        {
            var clamped = Math.Clamp(value, 0, 100);
            if (SetProperty(ref _progressPercent, clamped))
            {
                RaiseProgressVisualChanged();
                TouchLocal();
            }
        }
    }

    /// <summary>
    /// Reading progress reported by the server (library card). Kept separate from
    /// <see cref="ProgressPercent"/> so the card can show both the local and the
    /// cloud position at once.
    /// </summary>
    public double RemoteProgressPercent
    {
        get => _remoteProgressPercent;
        set
        {
            var clamped = Math.Clamp(value, 0, 100);
            if (SetProperty(ref _remoteProgressPercent, clamped))
            {
                RaiseProgressVisualChanged();
            }
        }
    }

    public bool IsDownloaded
    {
        get => _isDownloaded;
        set
        {
            if (SetProperty(ref _isDownloaded, value))
            {
                OnPropertyChanged(nameof(OfflineLabel));
                OnPropertyChanged(nameof(DownloadGlyph));
            }
        }
    }

    public bool HasTextPackage
    {
        get => _hasTextPackage;
        set
        {
            if (SetProperty(ref _hasTextPackage, value))
            {
                OnPropertyChanged(nameof(OfflineLabel));
                OnPropertyChanged(nameof(DownloadGlyph));
                OnPropertyChanged(nameof(CanReadOffline));
            }
        }
    }

    public string? LocalCoverPath
    {
        get => _localCoverPath;
        set
        {
            if (SetProperty(ref _localCoverPath, value))
            {
                OnPropertyChanged(nameof(CoverImageUri));
            }
        }
    }

    public string? LocalTextPath
    {
        get => _localTextPath;
        set
        {
            if (SetProperty(ref _localTextPath, value))
            {
                OnPropertyChanged(nameof(CanReadOffline));
            }
        }
    }

    public string? LocalEpubPath
    {
        get => _localEpubPath;
        set => SetProperty(ref _localEpubPath, value);
    }

    public string? LocalReaderDocumentPath
    {
        get => _localReaderDocumentPath;
        set => SetProperty(ref _localReaderDocumentPath, value);
    }

    public int ReaderPageIndex
    {
        get => _readerPageIndex;
        set
        {
            if (SetProperty(ref _readerPageIndex, Math.Max(0, value)))
            {
                TouchLocal();
            }
        }
    }

    public int ReaderPageCount
    {
        get => _readerPageCount;
        set => SetProperty(ref _readerPageCount, Math.Max(0, value));
    }

    // Where the reader stopped: chapter, block and character offset. Unlike a page
    // number this doesn't depend on font or window size.
    public int ReaderChapterIndex { get; set; }

    public int ReaderBlockIndex { get; set; }

    public int ReaderCharOffset { get; set; }

    // Progress value the saved position was taken at; if ProgressPercent moved since
    // (e.g. the server was further along), the position is recomputed from progress.
    public double ReaderPositionProgress { get; set; } = -1;

    public List<ReaderBookmark> Bookmarks { get; set; } = [];

    public string State
    {
        get => _state;
        set
        {
            if (SetProperty(ref _state, string.IsNullOrWhiteSpace(value) ? "pending" : value))
            {
                OnPropertyChanged(nameof(StateLabel));
                TouchLocal();
            }
        }
    }

    public DateTimeOffset LocalUpdatedAt
    {
        get => _localUpdatedAt;
        set => SetProperty(ref _localUpdatedAt, value);
    }

    public DateTimeOffset? RemoteUpdatedAt
    {
        get => _remoteUpdatedAt;
        set => SetProperty(ref _remoteUpdatedAt, value);
    }

    [JsonIgnore]
    public string AuthorLine => string.IsNullOrWhiteSpace(Authors) ? "Автор не указан" : Authors;

    [JsonIgnore]
    public bool CanAddToLibrary => !IsInLibrary;

    // Segments for the two-tone progress bar. The three always sum to 100 so they
    // can be used directly as star column widths.
    //  · ServerSegment      — confirmed on the server (green).
    //  · LocalExtraSegment  — read locally beyond the server position (accent).
    //  · RemainingSegment   — not read yet (track).
    // When the server is further along than the device, LocalExtraSegment is 0 and
    // only the server fill shows, exactly as requested.
    [JsonIgnore]
    public double ServerSegment => Math.Clamp(RemoteProgressPercent, 0, 100);

    [JsonIgnore]
    public double LocalExtraSegment => Math.Clamp(ProgressPercent - RemoteProgressPercent, 0, 100);

    [JsonIgnore]
    public double RemainingSegment => Math.Clamp(100 - Math.Max(ProgressPercent, RemoteProgressPercent), 0, 100);

    [JsonIgnore]
    public string ProgressLabel
    {
        get
        {
            var local = ProgressPercent;
            var server = RemoteProgressPercent;

            if (local <= 0.5 && server <= 0.5)
            {
                return "Не начата";
            }

            // Local reading is ahead of the cloud (progress isn't pushed upstream).
            if (local > server + 0.5)
            {
                return server > 0.5
                    ? $"Локально {local:0}% · на сервере {server:0}%"
                    : $"Локально {local:0}% · не на сервере";
            }

            // Cloud is level with or ahead of the device — show a single value.
            return $"{Math.Max(local, server):0}%";
        }
    }

    private void RaiseProgressVisualChanged()
    {
        OnPropertyChanged(nameof(ProgressLabel));
        OnPropertyChanged(nameof(ServerSegment));
        OnPropertyChanged(nameof(LocalExtraSegment));
        OnPropertyChanged(nameof(RemainingSegment));
    }

    [JsonIgnore]
    public string StateLabel => State switch
    {
        "reading" => "Читаю",
        "finished" => "Прочитано",
        "want_to_read" => "Хочу прочитать",
        "pending" => "В планах",
        _ => State
    };

    [JsonIgnore]
    public string OfflineLabel => HasTextPackage
        ? "Текст оффлайн"
        : IsDownloaded
            ? "Метаданные оффлайн"
            : "Не скачано";

    [JsonIgnore]
    public string DownloadGlyph => HasTextPackage ? "\uE73E" : "\uE896";

    [JsonIgnore]
    public bool CanReadOffline => HasTextPackage
        && !string.IsNullOrWhiteSpace(LocalTextPath)
        && File.Exists(LocalTextPath);

    [JsonIgnore]
    public string CoverImageUri
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(LocalCoverPath) && File.Exists(LocalCoverPath))
            {
                return new Uri(LocalCoverPath).AbsoluteUri;
            }

            return CoverUrl ?? string.Empty;
        }
    }

    public BookItem Clone()
    {
        return new BookItem
        {
            Id = Id,
            LibraryCardId = LibraryCardId,
            Title = Title,
            Authors = Authors,
            Annotation = Annotation,
            CoverUrl = CoverUrl,
            BackgroundColorHex = BackgroundColorHex,
            Source = Source,
            ReadersCount = ReadersCount,
            IsInLibrary = IsInLibrary,
            SubscriptionLevel = SubscriptionLevel,
            ProgressPercent = ProgressPercent,
            RemoteProgressPercent = RemoteProgressPercent,
            IsDownloaded = IsDownloaded,
            HasTextPackage = HasTextPackage,
            LocalCoverPath = LocalCoverPath,
            LocalEpubPath = LocalEpubPath,
            LocalReaderDocumentPath = LocalReaderDocumentPath,
            LocalTextPath = LocalTextPath,
            ReaderPageIndex = ReaderPageIndex,
            ReaderPageCount = ReaderPageCount,
            ReaderChapterIndex = ReaderChapterIndex,
            ReaderBlockIndex = ReaderBlockIndex,
            ReaderCharOffset = ReaderCharOffset,
            ReaderPositionProgress = ReaderPositionProgress,
            Bookmarks = Bookmarks.ToList(),
            State = State,
            LocalUpdatedAt = LocalUpdatedAt,
            RemoteUpdatedAt = RemoteUpdatedAt,
        };
    }

    public void MergeRemote(BookItem remote)
    {
        if (!string.IsNullOrWhiteSpace(remote.LibraryCardId))
        {
            LibraryCardId = remote.LibraryCardId;
        }

        if (!string.IsNullOrWhiteSpace(remote.Title))
        {
            Title = remote.Title;
        }

        if (!string.IsNullOrWhiteSpace(remote.Authors))
        {
            Authors = remote.Authors;
        }

        if (!string.IsNullOrWhiteSpace(remote.Annotation))
        {
            Annotation = remote.Annotation;
        }

        CoverUrl = remote.CoverUrl ?? CoverUrl;
        BackgroundColorHex = remote.BackgroundColorHex ?? BackgroundColorHex;
        ReadersCount = Math.Max(ReadersCount, remote.ReadersCount);
        SubscriptionLevel = remote.SubscriptionLevel ?? SubscriptionLevel;
        IsInLibrary = true;
        RemoteUpdatedAt = remote.RemoteUpdatedAt ?? DateTimeOffset.UtcNow;

        // Always record the server position so the card can render it.
        RemoteProgressPercent = remote.ProgressPercent;

        // If the account is further along than this device (e.g. the book was read
        // in the mobile app), adopt the server position locally: the reader then
        // opens in the right place and the bar collapses to a single server fill.
        // Otherwise the local position is kept — it legitimately ran ahead because
        // local progress is never pushed to the server.
        if (remote.ProgressPercent > ProgressPercent + 0.5)
        {
            ProgressPercent = remote.ProgressPercent;
            State = remote.State;
        }
        else if (State is "pending" or "" && !string.IsNullOrWhiteSpace(remote.State))
        {
            State = remote.State;
        }

        OnPropertyChanged(nameof(AuthorLine));
        OnPropertyChanged(nameof(CoverImageUri));
    }

    private void TouchLocal()
    {
        _localUpdatedAt = DateTimeOffset.UtcNow;
        OnPropertyChanged(nameof(LocalUpdatedAt));
    }
}
