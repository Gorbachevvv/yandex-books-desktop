using YandexBooksDesktop.Models;

namespace YandexBooksDesktop.Tests;

public sealed class MergeRemoteTests
{
    [Fact]
    public void Server_progress_ahead_of_local_is_adopted()
    {
        var local = new BookItem { Id = "b", Title = "Книга", ProgressPercent = 10, State = "reading" };
        var remote = new BookItem { Id = "b", Title = "Книга", ProgressPercent = 60, State = "reading", LibraryCardId = "card" };

        local.MergeRemote(remote);

        Assert.Equal(60, local.ProgressPercent);
        Assert.Equal(60, local.RemoteProgressPercent);
        Assert.Equal("card", local.LibraryCardId);
        Assert.True(local.IsInLibrary);
    }

    [Fact]
    public void Local_progress_ahead_of_server_is_kept()
    {
        var local = new BookItem { Id = "b", Title = "Книга", ProgressPercent = 70, State = "reading" };
        var remote = new BookItem { Id = "b", Title = "Книга", ProgressPercent = 20, State = "reading" };

        local.MergeRemote(remote);

        Assert.Equal(70, local.ProgressPercent);
        Assert.Equal(20, local.RemoteProgressPercent);
    }

    [Fact]
    public void Empty_remote_fields_do_not_wipe_local_metadata()
    {
        var local = new BookItem { Id = "b", Title = "Книга", Authors = "Автор", Annotation = "Описание" };
        var remote = new BookItem { Id = "b", Title = "", Authors = "", Annotation = "" };

        local.MergeRemote(remote);

        Assert.Equal("Книга", local.Title);
        Assert.Equal("Автор", local.Authors);
        Assert.Equal("Описание", local.Annotation);
    }
}
