namespace YandexBooksDesktop.Models;

public sealed class LibrarySnapshot
{
    public List<BookItem> Books { get; set; } = [];
    public List<PendingSyncOperation> PendingOperations { get; set; } = [];
    public AppSettings Settings { get; set; } = new();
}

public sealed class AppSettings
{
    public string AppTheme { get; set; } = "System";
    public double ReaderFontSize { get; set; } = 21;
    public string ReaderTheme { get; set; } = "Warm";
    public string ReaderFontFamily { get; set; } = "Georgia";
    public double ReaderLineSpacing { get; set; } = 1.62;
    public string ReaderMargins { get; set; } = "Normal";
    public DateTimeOffset? LastSyncAt { get; set; }
    public string LastSelectedBookId { get; set; } = string.Empty;
}

public sealed class PendingSyncOperation
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public SyncOperationKind Kind { get; set; }
    public string BookId { get; set; } = string.Empty;
    public string? LibraryCardId { get; set; }
    public string? Title { get; set; }
    public double? ProgressPercent { get; set; }
    public string? State { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastAttemptAt { get; set; }
    public int AttemptCount { get; set; }
    public string? LastError { get; set; }
}

public enum SyncOperationKind
{
    AddToLibrary,
    RemoveFromLibrary,
    SaveProgress,
    DownloadMetadata
}

public sealed class SyncResult
{
    public int PulledBooks { get; set; }
    public int CompletedOperations { get; set; }
    public int DeferredOperations { get; set; }
    public string Message { get; set; } = string.Empty;
    public bool IsOnline { get; set; }
}
