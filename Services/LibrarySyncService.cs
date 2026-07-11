using System.Net.NetworkInformation;
using YandexBooksDesktop.Models;

namespace YandexBooksDesktop.Services;

public sealed class LibrarySyncService
{
    private readonly YandexBooksApiClient _api;
    private readonly LocalLibraryStore _store;

    public LibrarySyncService(YandexBooksApiClient api, LocalLibraryStore store)
    {
        _api = api;
        _store = store;
    }

    public async Task<SyncResult> SynchronizeAsync(LibrarySnapshot snapshot, CancellationToken cancellationToken = default)
    {
        if (!_api.HasToken)
        {
            return new SyncResult
            {
                IsOnline = NetworkInterface.GetIsNetworkAvailable(),
                DeferredOperations = snapshot.PendingOperations.Count,
                Message = "Добавьте OAuth-токен, чтобы включить облачную синхронизацию."
            };
        }

        if (!NetworkInterface.GetIsNetworkAvailable())
        {
            return new SyncResult
            {
                IsOnline = false,
                DeferredOperations = snapshot.PendingOperations.Count,
                Message = "Нет сети. Изменения сохранены локально и будут отправлены позже."
            };
        }

        var completed = await PushPendingOperationsAsync(snapshot, cancellationToken);

        var remoteBooks = await _api.GetMyLibraryAsync(cancellationToken);
        var pulled = MergeRemote(snapshot, remoteBooks);

        snapshot.Settings.LastSyncAt = DateTimeOffset.UtcNow;
        await _store.SaveAsync(snapshot, cancellationToken);

        var deferred = snapshot.PendingOperations.Count;
        var message = deferred == 0
            ? $"Синхронизация завершена: {pulled} книг обновлено, {completed} действий отправлено."
            : $"Синхронизация частичная: {pulled} книг обновлено, {completed} действий отправлено, {deferred} ждёт сети.";

        return new SyncResult
        {
            IsOnline = true,
            PulledBooks = pulled,
            CompletedOperations = completed,
            DeferredOperations = deferred,
            Message = message
        };
    }

    public void QueueAdd(LibrarySnapshot snapshot, BookItem book)
    {
        if (snapshot.PendingOperations.Any(op => op.Kind == SyncOperationKind.AddToLibrary && op.BookId == book.Id))
        {
            return;
        }

        snapshot.PendingOperations.Add(new PendingSyncOperation
        {
            Kind = SyncOperationKind.AddToLibrary,
            BookId = book.Id,
            Title = book.Title
        });
    }

    public void QueueRemove(LibrarySnapshot snapshot, BookItem book)
    {
        snapshot.PendingOperations.RemoveAll(op =>
            op.BookId == book.Id
            && (op.Kind == SyncOperationKind.AddToLibrary || op.Kind == SyncOperationKind.SaveProgress));
        snapshot.PendingOperations.Add(new PendingSyncOperation
        {
            Kind = SyncOperationKind.RemoveFromLibrary,
            BookId = book.Id,
            LibraryCardId = book.LibraryCardId,
            Title = book.Title
        });
    }

    private static int MergeRemote(LibrarySnapshot snapshot, IReadOnlyList<BookItem> remoteBooks)
    {
        var pulled = 0;
        var localById = snapshot.Books
            .Where(book => !string.IsNullOrWhiteSpace(book.Id))
            .ToDictionary(book => book.Id, StringComparer.OrdinalIgnoreCase);

        foreach (var remote in remoteBooks)
        {
            if (localById.TryGetValue(remote.Id, out var local))
            {
                // MergeRemote records the server progress and only adopts it locally
                // when the account is further along; the local position is otherwise
                // preserved.
                local.MergeRemote(remote);
            }
            else
            {
                remote.IsInLibrary = true;
                snapshot.Books.Add(remote);
            }

            pulled++;
        }

        return pulled;
    }

    private async Task<int> PushPendingOperationsAsync(LibrarySnapshot snapshot, CancellationToken cancellationToken)
    {
        var completed = 0;

        foreach (var operation in snapshot.PendingOperations.ToList())
        {
            // Reading progress is intentionally not pushed to the server: the write
            // endpoint isn't available, so we only mirror add/remove and drop any
            // legacy progress operations that may still be queued from old versions.
            if (operation.Kind is SyncOperationKind.SaveProgress or SyncOperationKind.DownloadMetadata)
            {
                snapshot.PendingOperations.Remove(operation);
                continue;
            }

            operation.AttemptCount++;
            operation.LastAttemptAt = DateTimeOffset.UtcNow;

            try
            {
                switch (operation.Kind)
                {
                    case SyncOperationKind.AddToLibrary:
                    {
                        var remote = await _api.AddBookAsync(operation.BookId, cancellationToken);
                        if (remote is not null)
                        {
                            var local = snapshot.Books.FirstOrDefault(book => book.Id == operation.BookId);
                            local?.MergeRemote(remote);
                        }

                        snapshot.PendingOperations.Remove(operation);
                        completed++;
                        break;
                    }

                    case SyncOperationKind.RemoveFromLibrary:
                    {
                        if (!string.IsNullOrWhiteSpace(operation.LibraryCardId))
                        {
                            await _api.RemoveBookAsync(operation.LibraryCardId, cancellationToken);
                        }

                        snapshot.PendingOperations.Remove(operation);
                        completed++;
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                operation.LastError = ex.Message;
            }
        }

        return completed;
    }
}
