using System.Diagnostics;
using System.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;
using YandexBooksDesktop.Models;
using YandexBooksDesktop.ViewModels;

namespace YandexBooksDesktop;

public sealed partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new();
    private DispatcherTimer? _syncTimer;
    private CancellationTokenSource? _progressSaveDelay;
    private bool _loaded;
    private bool _readerChromeHidden;
    private bool _updatingReaderProgressSlider;

    public MainWindow()
    {
        InitializeComponent();
        WindowRoot.DataContext = _viewModel;
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        Closed += MainWindow_Closed;
        ConfigureWindow();
        RootNav.SelectedItem = RootNav.MenuItems[0];
    }

    private async void WindowRoot_Loaded(object sender, RoutedEventArgs e)
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        await _viewModel.InitializeAsync();
        SyncReaderProgressSlider();
        StartSyncTimer();
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        _syncTimer?.Stop();
        _progressSaveDelay?.Cancel();
        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.ReaderPageBlocks):
            case nameof(MainViewModel.ReaderNextPageBlocks):
            case nameof(MainViewModel.ReaderFontSize):
            case nameof(MainViewModel.ReaderLineHeight):
            case nameof(MainViewModel.ReaderTheme):
            case nameof(MainViewModel.ReaderForeground):
            case nameof(MainViewModel.ReaderBackground):
                RenderReaderPages();
                ReaderThemeToggle.IsOn = _viewModel.ReaderTheme == "Night";
                break;

            case nameof(MainViewModel.ReaderProgress):
                SyncReaderProgressSlider();
                break;
        }
    }

    private void ConfigureWindow()
    {
        try
        {
            var hwnd = WindowNative.GetWindowHandle(this);
            var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
            var appWindow = AppWindow.GetFromWindowId(windowId);
            appWindow.Title = "Яндекс Книги Desktop";
            appWindow.Resize(new SizeInt32(1320, 860));

            // Unpackaged WinUI apps don't get a window/taskbar icon automatically —
            // set it explicitly from the bundled .ico.
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            if (File.Exists(iconPath))
            {
                appWindow.SetIcon(iconPath);
            }

            if (AppWindowTitleBar.IsCustomizationSupported())
            {
                var titleBar = appWindow.TitleBar;
                titleBar.BackgroundColor = Windows.UI.Color.FromArgb(255, 25, 24, 22);
                titleBar.ForegroundColor = Windows.UI.Color.FromArgb(255, 244, 239, 231);
                titleBar.InactiveBackgroundColor = Windows.UI.Color.FromArgb(255, 25, 24, 22);
                titleBar.InactiveForegroundColor = Windows.UI.Color.FromArgb(255, 189, 180, 170);
                titleBar.ButtonBackgroundColor = Windows.UI.Color.FromArgb(255, 25, 24, 22);
                titleBar.ButtonForegroundColor = Windows.UI.Color.FromArgb(255, 244, 239, 231);
                titleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(255, 74, 67, 58);
                titleBar.ButtonHoverForegroundColor = Windows.UI.Color.FromArgb(255, 244, 239, 231);
                titleBar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(255, 58, 53, 46);
                titleBar.ButtonPressedForegroundColor = Windows.UI.Color.FromArgb(255, 244, 239, 231);
                titleBar.ButtonInactiveBackgroundColor = Windows.UI.Color.FromArgb(255, 25, 24, 22);
                titleBar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(255, 189, 180, 170);
            }
        }
        catch
        {
            // Window sizing is cosmetic; the app still works if the platform API is unavailable.
        }
    }

    private void StartSyncTimer()
    {
        _syncTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(45)
        };
        _syncTimer.Tick += async (_, _) => await _viewModel.SyncAsync(silent: true);
        _syncTimer.Start();
    }

    private void RootNav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is string tag)
        {
            ShowPage(tag);
        }
    }

    private void ShowPage(string tag)
    {
        LibraryPage.Visibility = tag == "library" ? Visibility.Visible : Visibility.Collapsed;
        SearchPage.Visibility = tag == "search" ? Visibility.Visible : Visibility.Collapsed;
        ReaderPage.Visibility = tag == "reader" ? Visibility.Visible : Visibility.Collapsed;
        OfflinePage.Visibility = tag == "offline" ? Visibility.Visible : Visibility.Collapsed;
        SyncPage.Visibility = tag == "sync" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = tag == "settings" ? Visibility.Visible : Visibility.Collapsed;

        if (tag == "search")
        {
            SearchTextBox.Focus(FocusState.Programmatic);
        }

        if (tag != "reader" && _readerChromeHidden)
        {
            SetReaderChromeHidden(false);
        }
    }

    private void SelectPage(string tag)
    {
        foreach (var item in RootNav.MenuItems.OfType<NavigationViewItem>())
        {
            if ((string?)item.Tag == tag)
            {
                RootNav.SelectedItem = item;
                ShowPage(tag);
                return;
            }
        }
    }

    private async void Sync_Click(object sender, RoutedEventArgs e)
    {
        await _viewModel.SyncAsync();
    }

    private async void RefreshLibrary_Click(object sender, RoutedEventArgs e)
    {
        await _viewModel.RefreshLibraryAsync();
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        SelectPage("settings");
    }

    private async void Search_Click(object sender, RoutedEventArgs e)
    {
        await _viewModel.SearchAsync();
    }

    private async void SearchTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            await _viewModel.SearchAsync();
        }
    }

    private async void AddSearchBook_Click(object sender, RoutedEventArgs e)
    {
        if (GetBookFromSender(sender) is { } book)
        {
            await _viewModel.AddToLibraryAsync(book);
            SelectPage("library");
        }
    }

    private async void ReadBook_Click(object sender, RoutedEventArgs e)
    {
        if (GetBookFromSender(sender) is { } book)
        {
            await _viewModel.OpenReaderAsync(book);
            SelectPage("reader");
            UpdateReaderViewport();
            SyncReaderProgressSlider();
            WindowRoot.Focus(FocusState.Programmatic);
        }
    }

    private async void DownloadBook_Click(object sender, RoutedEventArgs e)
    {
        if (GetBookFromSender(sender) is { } book)
        {
            await _viewModel.DownloadBookAsync(book);
        }
    }

    private async void RemoveBook_Click(object sender, RoutedEventArgs e)
    {
        if (GetBookFromSender(sender) is { } book)
        {
            await _viewModel.RemoveFromLibraryAsync(book);
        }
    }

    private async void ImportText_Click(object sender, RoutedEventArgs e)
    {
        if (GetBookFromSender(sender) is { } book)
        {
            await PickAndImportTextAsync(book);
        }
    }

    private async void ImportForSelected_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedBook is { } book)
        {
            await PickAndImportTextAsync(book);
        }
    }

    private async void DownloadSelected_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedBook is { } book)
        {
            await _viewModel.DownloadBookAsync(book);
            await _viewModel.OpenReaderAsync(book);
            UpdateReaderViewport();
            SyncReaderProgressSlider();
        }
    }

    private async Task PickAndImportTextAsync(BookItem book)
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary
        };
        picker.FileTypeFilter.Add(".txt");
        picker.FileTypeFilter.Add(".md");
        picker.FileTypeFilter.Add(".fb2");
        picker.FileTypeFilter.Add(".html");
        picker.FileTypeFilter.Add(".htm");

        var hwnd = WindowNative.GetWindowHandle(this);
        InitializeWithWindow.Initialize(picker, hwnd);
        var file = await picker.PickSingleFileAsync();
        if (file is null)
        {
            return;
        }

        await _viewModel.ImportTextAsync(book, file.Path);
        SelectPage("reader");
        UpdateReaderViewport();
        SyncReaderProgressSlider();
        WindowRoot.Focus(FocusState.Programmatic);
    }

    private async void ReaderProgressSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_updatingReaderProgressSlider
            || !_loaded
            || _viewModel.SelectedBook is null
            || Math.Abs(e.NewValue - _viewModel.ReaderProgress) < 0.2)
        {
            return;
        }

        _progressSaveDelay?.Cancel();
        _progressSaveDelay = new CancellationTokenSource();
        var token = _progressSaveDelay.Token;

        try
        {
            await Task.Delay(350, token);
            if (!token.IsCancellationRequested)
            {
                await _viewModel.SetReaderProgressAsync(e.NewValue, token);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void FontDown_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.ReaderFontSize -= 1;
        UpdateReaderViewport();
    }

    private void FontUp_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.ReaderFontSize += 1;
        UpdateReaderViewport();
    }

    private async void PreviousPage_Click(object sender, RoutedEventArgs e)
    {
        await _viewModel.GoToReaderPageAsync(_viewModel.ReaderPageIndex - ReaderPageStep);
        WindowRoot.Focus(FocusState.Programmatic);
    }

    private async void NextPage_Click(object sender, RoutedEventArgs e)
    {
        await _viewModel.GoToReaderPageAsync(_viewModel.ReaderPageIndex + ReaderPageStep);
        WindowRoot.Focus(FocusState.Programmatic);
    }

    private void ReaderSurface_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateReaderViewport();
        RenderReaderPages();
    }

    private void ToggleReaderChrome_Click(object sender, RoutedEventArgs e)
    {
        SetReaderChromeHidden(!_readerChromeHidden);
        UpdateReaderViewport();
        WindowRoot.Focus(FocusState.Programmatic);
    }

    private async void WindowRoot_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (ReaderPage.Visibility != Visibility.Visible || _viewModel.SelectedBook is null)
        {
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Right:
            case VirtualKey.PageDown:
            case VirtualKey.Space:
                e.Handled = true;
                await _viewModel.GoToReaderPageAsync(_viewModel.ReaderPageIndex + ReaderPageStep);
                break;

            case VirtualKey.Left:
            case VirtualKey.PageUp:
                e.Handled = true;
                await _viewModel.GoToReaderPageAsync(_viewModel.ReaderPageIndex - ReaderPageStep);
                break;

            case VirtualKey.F11:
                e.Handled = true;
                SetReaderChromeHidden(!_readerChromeHidden);
                UpdateReaderViewport();
                break;

            case VirtualKey.Escape:
                if (_readerChromeHidden)
                {
                    e.Handled = true;
                    SetReaderChromeHidden(false);
                    UpdateReaderViewport();
                }

                break;
        }
    }

    private void SetReaderChromeHidden(bool hidden)
    {
        _readerChromeHidden = hidden;
        AppStatusCard.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        ReaderToolbar.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        ReaderPreviousRail.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        ReaderNextRail.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        ReaderWorkspace.ColumnDefinitions[0].Width = hidden ? new GridLength(0) : new GridLength(48);
        ReaderWorkspace.ColumnDefinitions[2].Width = hidden ? new GridLength(0) : new GridLength(48);
        AppContentRoot.Padding = hidden ? new Thickness(6, 6, 12, 12) : new Thickness(24);
        AppContentRoot.RowSpacing = hidden ? 8 : 20;
        RootNav.PaneDisplayMode = hidden ? NavigationViewPaneDisplayMode.LeftMinimal : NavigationViewPaneDisplayMode.Left;
        RootNav.IsPaneOpen = false;
        ReaderChromeIcon.Glyph = hidden ? "\uE73F" : "\uE740";
    }

    private void UpdateReaderViewport()
    {
        if (ReaderSurface.ActualWidth > 0 && ReaderSurface.ActualHeight > 0)
        {
            var spreadPadding = ReaderSpreadGrid.Padding;
            var horizontalPadding = spreadPadding.Left + spreadPadding.Right;
            var verticalPadding = spreadPadding.Top + spreadPadding.Bottom;
            var spreadWidth = ReaderPagesGrid.ActualWidth > 0
                ? ReaderPagesGrid.ActualWidth
                : Math.Max(360, ReaderSurface.ActualWidth - horizontalPadding);
            var availableHeight = ReaderPagesGrid.ActualHeight > 0
                ? ReaderPagesGrid.ActualHeight
                : Math.Max(320, ReaderSurface.ActualHeight - verticalPadding - 48);
            var pageWidth = IsReaderSpread()
                ? Math.Max(360, (spreadWidth - 72) / 2)
                : Math.Max(360, spreadWidth);

            _viewModel.UpdateReaderViewport(pageWidth, availableHeight);
            RenderReaderPages();
        }
    }

    private void SyncReaderProgressSlider()
    {
        _updatingReaderProgressSlider = true;
        try
        {
            ReaderProgressSlider.Value = _viewModel.ReaderProgress;
        }
        finally
        {
            _updatingReaderProgressSlider = false;
        }
    }

    private int ReaderPageStep => IsReaderSpread() ? 2 : 1;

    private bool IsReaderSpread()
    {
        return ReaderSurface.ActualWidth >= 980;
    }

    private void RenderReaderPages()
    {
        var spread = IsReaderSpread();
        ReaderGutterColumn.Width = spread ? new GridLength(72) : new GridLength(0);
        ReaderRightColumn.Width = spread ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        ReaderRightText.Visibility = spread ? Visibility.Visible : Visibility.Collapsed;

        RenderBlocks(ReaderLeftText, _viewModel.ReaderPageBlocks);
        RenderBlocks(
            ReaderRightText,
            spread ? _viewModel.ReaderNextPageBlocks : Array.Empty<ReaderBlock>());
    }

    private void RenderBlocks(RichTextBlock target, IReadOnlyList<ReaderBlock> blocks)
    {
        target.Blocks.Clear();
        if (blocks.Count == 0)
        {
            var emptyParagraph = new Paragraph
            {
                LineHeight = _viewModel.ReaderLineHeight,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 80, 0, 0)
            };
            emptyParagraph.Inlines.Add(new Run { Text = " " });
            target.Blocks.Add(emptyParagraph);
            return;
        }

        foreach (var block in blocks)
        {
            var paragraph = new Paragraph
            {
                LineHeight = GetBlockLineHeight(block.Kind),
                Margin = GetBlockMargin(block.Kind),
                TextAlignment = block.Centered || block.Kind is ReaderBlockKind.Title or ReaderBlockKind.Subtitle
                    ? TextAlignment.Center
                    : TextAlignment.Left,
                TextIndent = block.Kind == ReaderBlockKind.Paragraph && !block.Centered ? 28 : 0
            };

            paragraph.Inlines.Add(new Run
            {
                Text = GetBlockText(block),
                FontSize = GetBlockFontSize(block.Kind),
                FontWeight = GetBlockWeight(block.Kind)
            });

            target.Blocks.Add(paragraph);
        }
    }

    private double GetBlockFontSize(ReaderBlockKind kind)
    {
        return kind switch
        {
            ReaderBlockKind.Title => _viewModel.ReaderFontSize + 9,
            ReaderBlockKind.Subtitle => _viewModel.ReaderFontSize + 4,
            ReaderBlockKind.Quote => _viewModel.ReaderFontSize - 1,
            ReaderBlockKind.ListItem => _viewModel.ReaderFontSize - 0.5,
            _ => _viewModel.ReaderFontSize
        };
    }

    private double GetBlockLineHeight(ReaderBlockKind kind)
    {
        return kind switch
        {
            ReaderBlockKind.Title => _viewModel.ReaderLineHeight * 1.12,
            ReaderBlockKind.Subtitle => _viewModel.ReaderLineHeight * 1.08,
            _ => _viewModel.ReaderLineHeight
        };
    }

    private static Thickness GetBlockMargin(ReaderBlockKind kind)
    {
        return kind switch
        {
            ReaderBlockKind.Title => new Thickness(0, 0, 0, 30),
            ReaderBlockKind.Subtitle => new Thickness(0, 0, 0, 24),
            ReaderBlockKind.Quote => new Thickness(34, 10, 24, 14),
            ReaderBlockKind.ListItem => new Thickness(20, 4, 0, 8),
            ReaderBlockKind.Separator => new Thickness(0, 18, 0, 18),
            _ => new Thickness(0, 0, 0, 16)
        };
    }

    private static Windows.UI.Text.FontWeight GetBlockWeight(ReaderBlockKind kind)
    {
        return new Windows.UI.Text.FontWeight
        {
            Weight = kind is ReaderBlockKind.Title or ReaderBlockKind.Subtitle ? (ushort)600 : (ushort)400
        };
    }

    private static string GetBlockText(ReaderBlock block)
    {
        if (block.Kind == ReaderBlockKind.ListItem)
        {
            return $"• {block.Text}";
        }

        if (block.Kind == ReaderBlockKind.Separator)
        {
            return string.IsNullOrWhiteSpace(block.Text) ? "• • •" : block.Text;
        }

        return block.Text;
    }

    private void OpenToc_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedBook is null)
        {
            return;
        }

        ReaderTocOverlay.Visibility = Visibility.Visible;
        ReaderTocList.Focus(FocusState.Programmatic);
    }

    private void CloseToc_Click(object sender, RoutedEventArgs e)
    {
        ReaderTocOverlay.Visibility = Visibility.Collapsed;
        WindowRoot.Focus(FocusState.Programmatic);
    }

    private void ReaderTocOverlay_Tapped(object sender, TappedRoutedEventArgs e)
    {
        ReaderTocOverlay.Visibility = Visibility.Collapsed;
        WindowRoot.Focus(FocusState.Programmatic);
    }

    private void ReaderTocDialog_Tapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
    }

    private async void ReaderTocList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ReaderTocItem item)
        {
            await _viewModel.GoToChapterAsync(item);
            ReaderTocOverlay.Visibility = Visibility.Collapsed;
            UpdateReaderViewport();
            WindowRoot.Focus(FocusState.Programmatic);
        }
    }

    private void ReaderThemeToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle)
        {
            _viewModel.SetReaderThemeFromToggle(toggle.IsOn);
        }
    }

    private async void OpenOAuth_Click(object sender, RoutedEventArgs e)
    {
        await Launcher.LaunchUriAsync(new Uri(_viewModel.OAuthAuthorizeUrl));
    }

    private async void SaveToken_Click(object sender, RoutedEventArgs e)
    {
        await _viewModel.SaveTokenAsync(TokenBox.Password);
        TokenBox.Password = string.Empty;
    }

    private void ClearToken_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.ClearToken();
        TokenBox.Password = string.Empty;
    }

    private void OpenLocalFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_viewModel.LocalFolderPath);
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{_viewModel.LocalFolderPath}\"",
            UseShellExecute = true
        });
    }

    private static BookItem? GetBookFromSender(object sender)
    {
        return (sender as FrameworkElement)?.Tag as BookItem;
    }
}
