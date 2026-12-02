using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;
using YandexBooksDesktop.Models;
using YandexBooksDesktop.Services;
using YandexBooksDesktop.ViewModels;

namespace YandexBooksDesktop;

public sealed partial class MainWindow : Window, IReaderBlockMeasurer
{
    private const int DefaultWindowWidth = 1320;
    private const int DefaultWindowHeight = 860;
    private const int MinWindowWidth = 1040;
    private const int MinWindowHeight = 700;
    private const double CompactLayoutWidth = 1160;
    private const int GwlWndProc = -4;
    private const uint WmGetMinMaxInfo = 0x0024;

    private readonly MainViewModel _viewModel = new();
    private DispatcherTimer? _syncTimer;
    private CancellationTokenSource? _progressSaveDelay;
    private WndProcDelegate? _subclassWndProc;
    private IntPtr _hwnd;
    private IntPtr _oldWndProc;
    private bool _loaded;
    private bool _readerChromeHidden;
    private bool _updatingReaderProgressSlider;
    private bool _syncingThemeControls;
    private double _readerPageWidth = 600;
    private double _readerPageHeight = 600;
    private ReadAloudService? _readAloud;
    private bool _readingAloud;
    private FontFamily? _readerFont;

    public MainWindow()
    {
        InitializeComponent();
        WindowRoot.DataContext = _viewModel;
        WindowRoot.ActualThemeChanged += WindowRoot_ActualThemeChanged;
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        _viewModel.SetReaderMeasurer(this);
        ReaderTypographyPanel.DataContext = _viewModel;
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
        ApplyReaderMargins();
        ApplyAppTheme(_viewModel.AppTheme);
        SyncThemeControls();
        SyncReaderProgressSlider();
        StartSyncTimer();
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        _syncTimer?.Stop();
        _progressSaveDelay?.Cancel();
        _readAloud?.Dispose();
        WindowRoot.ActualThemeChanged -= WindowRoot_ActualThemeChanged;
        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        RestoreWindowSubclass();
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

            case nameof(MainViewModel.ReaderFontFamily):
                _readerFont = null;
                RenderReaderPages();
                break;

            case nameof(MainViewModel.ReaderHorizontalPadding):
                ApplyReaderMargins();
                break;

            case nameof(MainViewModel.IsCurrentPageBookmarked):
                UpdateBookmarkIcon();
                break;

            case nameof(MainViewModel.ReaderProgress):
                SyncReaderProgressSlider();
                break;

            case nameof(MainViewModel.AppTheme):
                ApplyAppTheme(_viewModel.AppTheme);
                SyncThemeControls();
                break;
        }
    }

    private void ConfigureWindow()
    {
        try
        {
            _hwnd = WindowNative.GetWindowHandle(this);
            InstallMinSizeHook(_hwnd);

            var windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
            var appWindow = AppWindow.GetFromWindowId(windowId);
            appWindow.Title = "Яндекс Книги Desktop";
            appWindow.Resize(new SizeInt32(
                ScaleForWindowDpi(_hwnd, DefaultWindowWidth),
                ScaleForWindowDpi(_hwnd, DefaultWindowHeight)));

            // Unpackaged WinUI apps don't get a window/taskbar icon automatically —
            // set it explicitly from the bundled .ico.
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            if (File.Exists(iconPath))
            {
                appWindow.SetIcon(iconPath);
            }

            ApplyTitleBarTheme(WindowRoot.ActualTheme);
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

    private void WindowRoot_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsiveLayout(e.NewSize.Width);
        UpdateReaderViewport();
    }

    private void WindowRoot_ActualThemeChanged(FrameworkElement sender, object args)
    {
        ApplyTitleBarTheme(sender.ActualTheme);
    }

    private void ThemeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncingThemeControls)
        {
            return;
        }

        if (sender is RadioButton { Tag: string theme })
        {
            _viewModel.AppTheme = theme;
        }
    }

    private void ApplyAppTheme(string theme)
    {
        WindowRoot.RequestedTheme = theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };

        ApplyTitleBarTheme(WindowRoot.ActualTheme);
    }

    private void SyncThemeControls()
    {
        _syncingThemeControls = true;
        try
        {
            ThemeSystemRadio.IsChecked = _viewModel.AppTheme == "System";
            ThemeLightRadio.IsChecked = _viewModel.AppTheme == "Light";
            ThemeDarkRadio.IsChecked = _viewModel.AppTheme == "Dark";
        }
        finally
        {
            _syncingThemeControls = false;
        }
    }

    private void ApplyTitleBarTheme(ElementTheme actualTheme)
    {
        try
        {
            if (!AppWindowTitleBar.IsCustomizationSupported() || _hwnd == IntPtr.Zero)
            {
                return;
            }

            var windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
            var titleBar = AppWindow.GetFromWindowId(windowId).TitleBar;
            var light = actualTheme == ElementTheme.Light;

            titleBar.BackgroundColor = light
                ? Windows.UI.Color.FromArgb(255, 244, 240, 232)
                : Windows.UI.Color.FromArgb(255, 25, 24, 22);
            titleBar.ForegroundColor = light
                ? Windows.UI.Color.FromArgb(255, 32, 28, 24)
                : Windows.UI.Color.FromArgb(255, 244, 239, 231);
            titleBar.InactiveBackgroundColor = titleBar.BackgroundColor;
            titleBar.InactiveForegroundColor = light
                ? Windows.UI.Color.FromArgb(255, 118, 110, 102)
                : Windows.UI.Color.FromArgb(255, 189, 180, 170);
            titleBar.ButtonBackgroundColor = titleBar.BackgroundColor;
            titleBar.ButtonForegroundColor = titleBar.ForegroundColor;
            titleBar.ButtonHoverBackgroundColor = light
                ? Windows.UI.Color.FromArgb(255, 226, 216, 200)
                : Windows.UI.Color.FromArgb(255, 74, 67, 58);
            titleBar.ButtonHoverForegroundColor = titleBar.ForegroundColor;
            titleBar.ButtonPressedBackgroundColor = light
                ? Windows.UI.Color.FromArgb(255, 214, 207, 196)
                : Windows.UI.Color.FromArgb(255, 58, 53, 46);
            titleBar.ButtonPressedForegroundColor = titleBar.ForegroundColor;
            titleBar.ButtonInactiveBackgroundColor = titleBar.BackgroundColor;
            titleBar.ButtonInactiveForegroundColor = titleBar.InactiveForegroundColor;
        }
        catch
        {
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

    private void LibrarySearchFlyout_Opened(object sender, object e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            LibrarySearchBox.Focus(FocusState.Programmatic);
            LibrarySearchBox.SelectAll();
        });
    }

    private void LibrarySearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.Enter or VirtualKey.Escape)
        {
            e.Handled = true;
            LibrarySearchFlyout.Hide();
            WindowRoot.Focus(FocusState.Programmatic);
        }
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
        if (GetBookFromSender(sender) is { CanReadOffline: true } book)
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
        await _viewModel.GoToPreviousReaderPageAsync(ReaderPageStep);
        WindowRoot.Focus(FocusState.Programmatic);
    }

    private async void NextPage_Click(object sender, RoutedEventArgs e)
    {
        await _viewModel.GoToNextReaderPageAsync(ReaderPageStep);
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

        if (ReaderTocOverlay.Visibility == Visibility.Visible)
        {
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                ReaderTocOverlay.Visibility = Visibility.Collapsed;
                WindowRoot.Focus(FocusState.Programmatic);
            }

            return;
        }

        var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (ctrl && e.Key == VirtualKey.D)
        {
            e.Handled = true;
            await _viewModel.ToggleBookmarkAsync();
            return;
        }

        if (ctrl && e.Key == VirtualKey.F)
        {
            e.Handled = true;
            ReaderTocOverlay.Visibility = Visibility.Visible;
            ReaderSideTabs.SelectedItem = ReaderSearchTab;
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Right:
            case VirtualKey.PageDown:
            case VirtualKey.Space:
                e.Handled = true;
                await _viewModel.GoToNextReaderPageAsync(ReaderPageStep);
                break;

            case VirtualKey.Left:
            case VirtualKey.PageUp:
                e.Handled = true;
                await _viewModel.GoToPreviousReaderPageAsync(ReaderPageStep);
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
        ReaderToolbar.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        ReaderPreviousRail.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        ReaderNextRail.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        ReaderWorkspace.ColumnDefinitions[0].Width = hidden ? new GridLength(0) : new GridLength(48);
        ReaderWorkspace.ColumnDefinitions[2].Width = hidden ? new GridLength(0) : new GridLength(48);
        if (hidden)
        {
            AppContentRoot.Padding = new Thickness(6, 6, 12, 12);
            PaneFooterContent.Visibility = Visibility.Collapsed;
            RootNav.PaneDisplayMode = NavigationViewPaneDisplayMode.LeftMinimal;
            RootNav.IsPaneOpen = false;
        }
        else
        {
            UpdateResponsiveLayout(WindowRoot.ActualWidth);
        }

        ReaderChromeIcon.Glyph = hidden ? "\uE73F" : "\uE740";
    }

    private void UpdateResponsiveLayout(double width)
    {
        if (_readerChromeHidden)
        {
            return;
        }

        var compact = width > 0 && width < CompactLayoutWidth;
        RootNav.PaneDisplayMode = compact
            ? NavigationViewPaneDisplayMode.LeftCompact
            : NavigationViewPaneDisplayMode.Left;
        RootNav.IsPaneOpen = !compact;
        PaneFooterContent.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        AppContentRoot.Padding = compact ? new Thickness(18) : new Thickness(24);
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
            // Must match the real column width: pages are measured at this width.
            var pageWidth = IsReaderSpread()
                ? Math.Max(200, (spreadWidth - 72) / 2)
                : Math.Max(200, spreadWidth);

            _readerPageWidth = Math.Floor(pageWidth);
            _readerPageHeight = Math.Floor(availableHeight);
            // Per-block heights are rounded; keep some slack so the sum never clips the last line.
            _viewModel.UpdateReaderViewport(_readerPageWidth, _readerPageHeight - 8);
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

    private FontFamily ReaderFont => _readerFont ??= new FontFamily(_viewModel.ReaderFontFamily);

    private void RenderBlocks(RichTextBlock target, IReadOnlyList<ReaderBlock> blocks)
    {
        target.FontFamily = ReaderFont;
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
            AppendReaderBlock(target, block);
        }
    }

    public double MeasureHeight(ReaderBlock block)
    {
        var measure = ReaderMeasureText;
        // No explicit Width: with one set, text wraps differently from the page itself.
        measure.FontSize = _viewModel.ReaderFontSize;
        measure.FontFamily = ReaderFont;
        measure.LineHeight = _viewModel.ReaderLineHeight;
        // A lone paragraph's DesiredSize drops its trailing margin, but on a page that
        // margin is real. Measure the block followed by a stopper line and subtract it.
        var stopperHeight = MeasureStopper(measure);
        measure.Blocks.Clear();
        AppendReaderBlock(measure, block);
        measure.Blocks.Add(CreateStopperParagraph());
        measure.Measure(new Windows.Foundation.Size(_readerPageWidth, double.PositiveInfinity));
        var height = measure.DesiredSize.Height - stopperHeight;
        measure.Blocks.Clear();
        return height;
    }

    private double _stopperHeight;
    private (double Width, double Font) _stopperKey;

    private double MeasureStopper(RichTextBlock measure)
    {
        var key = (_readerPageWidth, _viewModel.ReaderFontSize * 1000 + _viewModel.ReaderLineSpacing + _viewModel.ReaderFontFamily.GetHashCode() % 997);
        if (_stopperKey != key || _stopperHeight <= 0)
        {
            measure.Blocks.Clear();
            measure.Blocks.Add(CreateStopperParagraph());
            measure.Measure(new Windows.Foundation.Size(_readerPageWidth, double.PositiveInfinity));
            _stopperHeight = measure.DesiredSize.Height;
            _stopperKey = key;
        }

        return _stopperHeight;
    }

    private static Paragraph CreateStopperParagraph()
    {
        var paragraph = new Paragraph { Margin = new Thickness(0) };
        paragraph.Inlines.Add(new Run { Text = "." });
        return paragraph;
    }

    private void AppendReaderBlock(RichTextBlock target, ReaderBlock block)
    {
        if (block.Kind == ReaderBlockKind.Image)
        {
            var imageParagraph = CreateImageParagraph(block);
            if (imageParagraph is not null)
            {
                target.Blocks.Add(imageParagraph);
            }

            return;
        }

        if (block.Kind == ReaderBlockKind.Code)
        {
            target.Blocks.Add(CreateCodeParagraph(block));
            return;
        }

        var paragraph = new Paragraph
        {
            LineHeight = GetBlockLineHeight(block.Kind),
            Margin = GetBlockMargin(block.Kind),
            TextAlignment = block.Centered || block.Kind is ReaderBlockKind.Title or ReaderBlockKind.Subtitle
                ? TextAlignment.Center
                : TextAlignment.Left,
            TextIndent = block.Kind == ReaderBlockKind.Paragraph && !block.Centered && !block.ContinuesPrevious ? 28 : 0
        };

        var run = new Run
        {
            Text = GetBlockText(block),
            FontSize = GetBlockFontSize(block.Kind),
            FontWeight = GetBlockWeight(block.Kind)
        };
        if (block.Kind == ReaderBlockKind.ImageCaption)
        {
            run.FontStyle = Windows.UI.Text.FontStyle.Italic;
        }

        paragraph.Inlines.Add(run);
        target.Blocks.Add(paragraph);
    }

    private Paragraph CreateCodeParagraph(ReaderBlock block)
    {
        var night = _viewModel.ReaderTheme == "Night";
        var background = CreateBrush(night ? 0xFF1C1E22u : 0xFFF0EADDu);
        var borderBrush = CreateBrush(night ? 0xFF3A3E46u : 0xFFD7CDBDu);
        var foreground = CreateBrush(night ? 0xFFF1F2F4u : 0xFF25282Du);
        var secondary = CreateBrush(night ? 0xFFAEB4BEu : 0xFF6E675Eu);
        var availableWidth = Math.Max(200, _readerPageWidth - 4);
        var codeFontSize = Math.Max(13, _viewModel.ReaderFontSize - 3);

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var headerGrid = new Grid { Padding = new Thickness(12, 4, 5, 4) };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.Children.Add(new TextBlock
        {
            Text = "КОД",
            FontSize = 10,
            FontWeight = new Windows.UI.Text.FontWeight { Weight = 600 },
            Foreground = secondary,
            VerticalAlignment = VerticalAlignment.Center
        });

        var copyButton = new Button
        {
            Width = 30,
            Height = 28,
            MinWidth = 30,
            Padding = new Thickness(0),
            Background = CreateBrush(0x00000000u),
            Foreground = secondary,
            Content = new FontIcon { Glyph = "\uE8C8", FontSize = 13 }
        };
        ToolTipService.SetToolTip(copyButton, "Копировать код");
        copyButton.Click += (_, _) =>
        {
            var package = new DataPackage();
            package.SetText(block.Text);
            Clipboard.SetContent(package);
        };
        Grid.SetColumn(copyButton, 1);
        headerGrid.Children.Add(copyButton);

        var header = new Border
        {
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = headerGrid
        };
        layout.Children.Add(header);

        var codeText = new TextBlock
        {
            Text = block.Text,
            FontFamily = new FontFamily("Consolas"),
            FontSize = codeFontSize,
            LineHeight = codeFontSize * 1.5,
            Foreground = foreground,
            TextWrapping = TextWrapping.NoWrap,
            IsTextSelectionEnabled = true
        };
        var scroller = new ScrollViewer
        {
            Padding = new Thickness(14, 10, 14, 12),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Disabled,
            Content = codeText
        };
        Grid.SetRow(scroller, 1);
        layout.Children.Add(scroller);

        var container = new Border
        {
            Width = availableWidth,
            Background = background,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Child = layout
        };
        var paragraph = new Paragraph
        {
            Margin = GetBlockMargin(ReaderBlockKind.Code),
            TextAlignment = TextAlignment.Left
        };
        paragraph.Inlines.Add(new InlineUIContainer { Child = container });
        return paragraph;
    }

    private static SolidColorBrush CreateBrush(uint argb)
    {
        return new SolidColorBrush(Windows.UI.Color.FromArgb(
            (byte)(argb >> 24),
            (byte)(argb >> 16),
            (byte)(argb >> 8),
            (byte)argb));
    }

    private Paragraph? CreateImageParagraph(ReaderBlock block)
    {
        if (string.IsNullOrWhiteSpace(block.ImagePath) || !File.Exists(block.ImagePath))
        {
            return null;
        }

        var availableWidth = Math.Max(200, _readerPageWidth - 8);
        var availableHeight = Math.Max(160, _readerPageHeight * 0.72);
        var width = block.ImageWidth > 0 ? block.ImageWidth : availableWidth;
        var height = block.ImageHeight > 0 ? block.ImageHeight : availableHeight;
        var scale = Math.Min(1, Math.Min(availableWidth / width, availableHeight / height));

        var image = new Image
        {
            Source = CreateReaderImageSource(block.ImagePath),
            Width = Math.Max(1, width * scale),
            Height = Math.Max(1, height * scale),
            MaxWidth = availableWidth,
            MaxHeight = availableHeight,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        if (!string.IsNullOrWhiteSpace(block.ImageAltText))
        {
            ToolTipService.SetToolTip(image, block.ImageAltText);
        }

        var paragraph = new Paragraph
        {
            TextAlignment = TextAlignment.Center,
            Margin = GetBlockMargin(ReaderBlockKind.Image)
        };
        paragraph.Inlines.Add(new InlineUIContainer { Child = image });
        return paragraph;
    }

    private static ImageSource CreateReaderImageSource(string path)
    {
        var uri = new Uri(Path.GetFullPath(path));
        return string.Equals(Path.GetExtension(path), ".svg", StringComparison.OrdinalIgnoreCase)
            ? new SvgImageSource(uri)
            : new BitmapImage(uri);
    }

    private double GetBlockFontSize(ReaderBlockKind kind)
    {
        return kind switch
        {
            ReaderBlockKind.Title => _viewModel.ReaderFontSize + 9,
            ReaderBlockKind.Subtitle => _viewModel.ReaderFontSize + 4,
            ReaderBlockKind.Quote => _viewModel.ReaderFontSize - 1,
            ReaderBlockKind.ListItem => _viewModel.ReaderFontSize - 0.5,
            ReaderBlockKind.ImageCaption => Math.Max(12, _viewModel.ReaderFontSize - 3),
            ReaderBlockKind.CodeCaption => Math.Max(12, _viewModel.ReaderFontSize - 2),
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
            ReaderBlockKind.Image => new Thickness(0, 8, 0, 8),
            ReaderBlockKind.ImageCaption => new Thickness(24, 0, 24, 18),
            ReaderBlockKind.Code => new Thickness(0, 4, 0, 18),
            ReaderBlockKind.CodeCaption => new Thickness(2, 8, 2, 6),
            _ => new Thickness(0, 0, 0, 16)
        };
    }

    private static Windows.UI.Text.FontWeight GetBlockWeight(ReaderBlockKind kind)
    {
        return new Windows.UI.Text.FontWeight
        {
            Weight = kind is ReaderBlockKind.Title or ReaderBlockKind.Subtitle or ReaderBlockKind.CodeCaption
                ? (ushort)600
                : (ushort)400
        };
    }

    private static string GetBlockText(ReaderBlock block)
    {
        if (block.Kind == ReaderBlockKind.ListItem && !block.ContinuesPrevious)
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

    private void ReaderSideTabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var selected = sender.SelectedItem;
        ReaderTocList.Visibility = selected == ReaderTocTab ? Visibility.Visible : Visibility.Collapsed;
        ReaderBookmarksPanel.Visibility = selected == ReaderBookmarksTab ? Visibility.Visible : Visibility.Collapsed;
        ReaderSearchPanel.Visibility = selected == ReaderSearchTab ? Visibility.Visible : Visibility.Collapsed;
        if (selected == ReaderSearchTab)
        {
            ReaderSearchBox.Focus(FocusState.Programmatic);
        }
    }

    private async void ReaderJumpList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ReaderJumpItem item)
        {
            await _viewModel.GoToReaderPositionAsync(item.ChapterIndex, item.BlockIndex, item.CharOffset);
            ReaderTocOverlay.Visibility = Visibility.Collapsed;
            WindowRoot.Focus(FocusState.Programmatic);
        }
    }

    private async void RemoveBookmark_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ReaderJumpItem item)
        {
            await _viewModel.RemoveBookmarkAsync(item);
        }
    }

    private void ReaderSearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            _viewModel.SearchInBook(ReaderSearchBox.Text);
        }
    }

    private CancellationTokenSource? _searchDelay;

    private async void ReaderSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchDelay?.Cancel();
        _searchDelay = new CancellationTokenSource();
        try
        {
            await Task.Delay(350, _searchDelay.Token);
            _viewModel.SearchInBook(ReaderSearchBox.Text);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async void ToggleBookmark_Click(object sender, RoutedEventArgs e)
    {
        await _viewModel.ToggleBookmarkAsync();
        WindowRoot.Focus(FocusState.Programmatic);
    }

    private void UpdateBookmarkIcon()
    {
        ReaderBookmarkIcon.Glyph = _viewModel.IsCurrentPageBookmarked ? "" : "";
    }

    private void ApplyReaderMargins()
    {
        var padding = ReaderSpreadGrid.Padding;
        var horizontal = _viewModel.ReaderHorizontalPadding;
        ReaderSpreadGrid.Padding = new Thickness(horizontal, padding.Top, horizontal, padding.Bottom);
    }

    private void ReaderPagesGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateReaderViewport();
    }

    private ReadAloudService ReadAloud
    {
        get
        {
            if (_readAloud is null)
            {
                _readAloud = new ReadAloudService();
                _readAloud.ChunkFinished += (_, _) => DispatcherQueue.TryEnqueue(async () => await ContinueReadingAloudAsync());
            }

            return _readAloud;
        }
    }

    private async void ReadAloud_Click(object sender, RoutedEventArgs e)
    {
        if (_readingAloud)
        {
            StopReadingAloud();
            return;
        }

        _readingAloud = true;
        ReadAloudIcon.Glyph = "";
        if (!ReadAloud.HasRussianVoice)
        {
            _viewModel.ShowStatus("Русский голос не установлен: Параметры Windows → Время и язык → Речь.");
        }

        await ReadAloud.SpeakAsync(_viewModel.ReaderCurrentPageText);
        WindowRoot.Focus(FocusState.Programmatic);
    }

    private async Task ContinueReadingAloudAsync()
    {
        if (!_readingAloud)
        {
            return;
        }

        if (!_viewModel.CanGoToNextReaderPage || ReaderPage.Visibility != Visibility.Visible)
        {
            StopReadingAloud();
            return;
        }

        await _viewModel.GoToNextReaderPageAsync(1);
        await ReadAloud.SpeakAsync(_viewModel.ReaderCurrentPageText);
    }

    private void StopReadingAloud()
    {
        _readingAloud = false;
        _readAloud?.Stop();
        ReadAloudIcon.Glyph = "";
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

    private void CopyOAuthUrl_Click(object sender, RoutedEventArgs e)
    {
        var package = new DataPackage();
        package.SetText(_viewModel.OAuthAuthorizeUrl);
        Clipboard.SetContent(package);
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

    private void InstallMinSizeHook(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || _oldWndProc != IntPtr.Zero)
        {
            return;
        }

        _subclassWndProc = WindowSubclassProc;
        _oldWndProc = SetWindowLongPtr(hwnd, GwlWndProc, Marshal.GetFunctionPointerForDelegate(_subclassWndProc));
    }

    private void RestoreWindowSubclass()
    {
        if (_hwnd == IntPtr.Zero || _oldWndProc == IntPtr.Zero)
        {
            return;
        }

        SetWindowLongPtr(_hwnd, GwlWndProc, _oldWndProc);
        _oldWndProc = IntPtr.Zero;
        _subclassWndProc = null;
    }

    private IntPtr WindowSubclassProc(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message == WmGetMinMaxInfo)
        {
            var minMaxInfo = Marshal.PtrToStructure<MinMaxInfo>(lParam);
            minMaxInfo.MinTrackSize.X = ScaleForWindowDpi(hWnd, MinWindowWidth);
            minMaxInfo.MinTrackSize.Y = ScaleForWindowDpi(hWnd, MinWindowHeight);
            Marshal.StructureToPtr(minMaxInfo, lParam, false);
            return IntPtr.Zero;
        }

        return CallWindowProc(_oldWndProc, hWnd, message, wParam, lParam);
    }

    private static IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr newLong)
    {
        return IntPtr.Size == 8
            ? SetWindowLongPtr64(hWnd, index, newLong)
            : new IntPtr(SetWindowLong32(hWnd, index, newLong.ToInt32()));
    }

    private static int ScaleForWindowDpi(IntPtr hWnd, int value)
    {
        var dpi = hWnd == IntPtr.Zero ? 96u : GetDpiForWindow(hWnd);
        return (int)Math.Ceiling(value * (dpi / 96d));
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public Point Reserved;
        public Point MaxSize;
        public Point MaxPosition;
        public Point MinTrackSize;
        public Point MaxTrackSize;
    }

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr CallWindowProc(IntPtr lpPrevWndFunc, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
