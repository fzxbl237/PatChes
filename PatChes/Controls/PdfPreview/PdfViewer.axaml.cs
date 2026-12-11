using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace PatChes.Controls.PdfPreview;

// Read-only port of the aCRF annotation tool viewer. Only nearby pages own bitmaps.
public partial class PdfViewer : UserControl, IDisposable
{
    private const int ViewportPageBuffer = 2;
    private readonly PdfDocumentLoader _loader = new();
    private readonly List<PdfPageSlot> _pageSlots = [];
    private readonly List<double> _pageHostTops = [];
    private readonly List<PdfPageSlot> _bitmapSlots = [];
    private readonly DispatcherTimer _scrollTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private bool _virtualizeRunning, _virtualizePending;
    private int _currentPageIndex, _renderGeneration, _suspendScrollPageTracking;
    private bool _isUpdatingPageNumberText, _suppressSliderZoomSchedule, _documentReady, _disposed;
    private double _zoom = 1;

    public PdfViewer()
    {
        InitializeComponent();
        InitializePdfTextFeatures();
        InitializeViewerMotion();
        UpdateZoomLabel();
        UpdatePageInfo();
        MainScrollViewer.AddHandler(PointerWheelChangedEvent, MainScrollViewer_OnPointerWheelChanged, RoutingStrategies.Tunnel);
        _scrollTimer.Tick += (_, _) =>
        {
            _scrollTimer.Stop();
            RequestVirtualizationImmediate();
        };
    }

    internal int PageCount => _loader.PageCount;
    internal int CurrentPageNumber => _documentReady ? _currentPageIndex + 1 : 0;

    internal void ShowLoading() => LoadingOverlay.IsVisible = true;

    internal void ShowError(string message)
    {
        StatusText.Text = message;
        LoadingOverlay.IsVisible = false;
    }

    internal async Task LoadDocumentAsync(byte[] pdfBytes, int pageNumber, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        LoadingOverlay.IsVisible = true;
        var dpiScale = DisplayDpiHelper.GetDpiScale(this);
        await Task.Run(() => _loader.LoadFromBytes(pdfBytes, dpiScale: dpiScale, token: token), token);
        token.ThrowIfCancellationRequested();
        if (pageNumber < 1 || pageNumber > PageCount)
        {
            ShowError(string.Format(UiText.Get(UiTextKey.AcrfPreviewPageOutOfRange), pageNumber, PageCount));
            return;
        }

        _currentPageIndex = pageNumber - 1;
        for (var i = 0; i < PageCount; i++)
        {
            token.ThrowIfCancellationRequested();
            if (_disposed) return;
            AddPageSlot(i);
            if ((i + 1) % 32 == 0) await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, token);
        }

        PageNumberBar.IsVisible = true;
        MainScrollViewer.UpdateLayout();
        _suspendScrollPageTracking++;
        try
        {
            _navigationOffset = ClampViewerOffset(PageOffset(_currentPageIndex));
            SetViewerOffset(_navigationOffset.Value);
            MainScrollViewer.UpdateLayout();
        }
        finally { _suspendScrollPageTracking--; }

        // Render the requested page first; never wait for the start of the document.
        await RenderPageAsync(_pageSlots[_currentPageIndex], _renderGeneration, token);
        token.ThrowIfCancellationRequested();
        if (_disposed) return;
        _documentReady = true;
        AttachPdfTextDocument();
        UpdatePageInfo();
        LoadingOverlay.IsVisible = false;
        RequestVirtualizationImmediate();
    }

    private void AddPageSlot(int pageIndex)
    {
        var size = _loader.PageSizes[pageIndex];
        var host = new Border
        {
            Width = size.Width + 2, Height = size.Height + 2,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 16),
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.Parse("#DEDEDE")),
            BorderThickness = new Thickness(1)
        };
        var top = _pageSlots.Count == 0 ? PagesPanel.Margin.Top : _pageHostTops[^1] + HostHeight(_pageSlots[^1]);
        _pageHostTops.Add(top);
        _pageSlots.Add(new PdfPageSlot(pageIndex, host));
        PagesPanel.Children.Add(host);
    }

    private static double HostHeight(PdfPageSlot slot) => slot.Host.Height + slot.Host.Margin.Bottom;

    private void ApplyZoomLayoutInPlace()
    {
        var top = PagesPanel.Margin.Top;
        foreach (var slot in _pageSlots)
        {
            var size = _loader.PageSizes[slot.PageIndex];
            _pageHostTops[slot.PageIndex] = top;
            slot.Host.Width = size.Width + 2;
            slot.Host.Height = size.Height + 2;
            top += HostHeight(slot);
            slot.TextOverlay?.InvalidateVisual();
        }
    }

    private void MountPageContent(PdfPageSlot slot)
    {
        if (slot.Host.Child != null) return;
        var image = new Image { Stretch = Stretch.Fill };
        var text = new PdfTextOverlay(this, slot.PageIndex) { IsHitTestVisible = false };
        var status = new TextBlock
        {
            Text = UiText.Get(UiTextKey.LoadingAcrfPreview),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brushes.DimGray, IsHitTestVisible = false
        };
        slot.Host.Child = new Panel { Children = { image, text, status } };
        slot.PageImage = image;
        slot.TextOverlay = text;
        slot.LoadingOverlay = status;
        _textOverlays.Add(text);
    }

    private void UnmountPageContent(PdfPageSlot slot)
    {
        ReleasePageBitmap(slot);
        if (slot.TextOverlay is { } text) _textOverlays.Remove(text);
        slot.Host.Child = null;
        slot.PageImage = null;
        slot.TextOverlay = null;
        slot.LoadingOverlay = null;
    }

    private void ReleasePageBitmap(PdfPageSlot slot)
    {
        _bitmapSlots.Remove(slot);
        slot.IsBitmapLoaded = false;
        if (slot.PageImage is not { } image) return;
        var old = image.Source as IDisposable;
        image.Source = null;
        old?.Dispose();
    }

    private void RequestVirtualizationImmediate()
    {
        if (_disposed || !_documentReady) return;
        if (_virtualizeRunning) { _virtualizePending = true; return; }
        _ = RunVirtualizeLoopAsync();
    }

    private async Task RunVirtualizeLoopAsync()
    {
        _virtualizeRunning = true;
        try
        {
            do
            {
                _virtualizePending = false;
                if (_disposed || _zoomMotion.IsAnimating) break;
                var generation = _renderGeneration;
                var (first, last) = GetVisiblePageBounds(ViewportPageBuffer);
                UnloadOffscreenPages();
                foreach (var index in Enumerable.Range(first, last - first + 1).OrderBy(i => Math.Abs(i - _currentPageIndex)))
                {
                    var (visibleFirst, visibleLast) = GetVisiblePageBounds(ViewportPageBuffer);
                    if (_disposed || generation != _renderGeneration) break;
                    if (index >= visibleFirst && index <= visibleLast)
                        await RenderPageAsync(_pageSlots[index], generation, CancellationToken.None);
                }
            } while (_virtualizePending);
        }
        finally { _virtualizeRunning = false; }
    }

    private async Task RenderPageAsync(PdfPageSlot slot, int generation, CancellationToken token)
    {
        if (slot.IsBitmapLoaded) return;
        MountPageContent(slot);
        var image = slot.PageImage!;
        WriteableBitmap? bitmap = null;
        try
        {
            bitmap = await Task.Run(() => _loader.TryRenderPage(slot.PageIndex), token);
            token.ThrowIfCancellationRequested();
            if (_disposed || generation != _renderGeneration || !ReferenceEquals(slot.PageImage, image)) return;
            if (bitmap is null)
            {
                ShowPageRenderFailure(slot);
                return;
            }
            var previous = image.Source as IDisposable;
            image.Source = bitmap;
            bitmap = null;
            previous?.Dispose();
            slot.IsBitmapLoaded = true;
            slot.LoadingOverlay!.IsVisible = false;
            if (!_bitmapSlots.Contains(slot)) _bitmapSlots.Add(slot);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            if (!_disposed && generation == _renderGeneration && ReferenceEquals(slot.PageImage, image))
            {
                Console.Error.WriteLine($"aCRF page rendering failed: {ex.Message}");
                ShowPageRenderFailure(slot);
            }
        }
        finally { bitmap?.Dispose(); }
    }

    private static void ShowPageRenderFailure(PdfPageSlot slot)
    {
        slot.IsBitmapLoaded = true; // Avoid retrying an unreadable page on every scroll event.
        slot.LoadingOverlay!.Text = string.Format(UiText.Get(UiTextKey.AcrfPreviewPageFailed), slot.PageIndex + 1);
        slot.LoadingOverlay.IsVisible = true;
    }

    private void UnloadOffscreenPages()
    {
        var (first, last) = GetVisiblePageBounds(ViewportPageBuffer);
        foreach (var slot in _pageSlots)
        {
            if (slot.Host.Child != null && (slot.PageIndex < first || slot.PageIndex > last)) UnmountPageContent(slot);
        }
    }

    private (int First, int Last) GetVisiblePageBounds(int buffer)
    {
        if (_pageSlots.Count == 0) return (0, -1);
        var top = MainScrollViewer.Offset.Y;
        var bottom = top + MainScrollViewer.Viewport.Height;
        var first = LowerBoundPage(index => _pageHostTops[index] + HostHeight(_pageSlots[index]) > top);
        var last = LowerBoundPage(index => _pageHostTops[index] >= bottom) - 1;
        if (first >= _pageSlots.Count || last < first) first = last = _currentPageIndex;
        return (Math.Max(0, first - buffer), Math.Min(_pageSlots.Count - 1, last + buffer));
    }

    private int UpperBoundPageHostTop(double y) => LowerBoundPage(index => _pageHostTops[index] > y);

    private int LowerBoundPage(Func<int, bool> predicate)
    {
        var low = 0;
        var high = _pageSlots.Count;
        while (low < high)
        {
            var mid = low + (high - low) / 2;
            if (predicate(mid)) high = mid;
            else low = mid + 1;
        }
        return low;
    }

    private void MainScrollViewer_OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_disposed || !_documentReady) return;
        if (_suspendScrollPageTracking == 0) UpdateCurrentPageIndexFromViewport();
        ReleaseFramesOutsideVisible();
        _scrollTimer.Stop();
        _scrollTimer.Start();
    }

    private void UpdateCurrentPageIndexFromViewport()
    {
        if (_pageSlots.Count == 0) return;
        // Retain a requested short/last page even when it cannot align with the viewport centre.
        if (_navigationOffset is { } target)
        {
            var distance = MainScrollViewer.Offset - target;
            if (IsViewerScrollAnimating || (Math.Abs(distance.X) <= 0.5 && Math.Abs(distance.Y) <= 0.5)) return;
            _navigationOffset = null;
        }
        var center = MainScrollViewer.Offset.Y + MainScrollViewer.Viewport.Height / 2;
        _currentPageIndex = Math.Clamp(UpperBoundPageHostTop(center) - 1, 0, _pageSlots.Count - 1);
        UpdatePageInfo();
    }

    private Vector PageOffset(int pageIndex) => new(MainScrollViewer.Offset.X, Math.Max(0, GetPageHostTop(pageIndex) - 8));

    private void NavigateToPage(int pageNumber)
    {
        if (!_documentReady || pageNumber < 1 || pageNumber > PageCount) { UpdatePageInfo(); return; }
        if (_currentPageIndex != pageNumber - 1)
        {
            _currentPageIndex = pageNumber - 1;
            AnimateViewerScrollTo(PageOffset(_currentPageIndex));
        }
        UpdatePageInfo();
    }

    private void UpdateZoomLabel()
    {
        if (ZoomComboBox != null && ZoomSlider != null) ZoomComboBox.Text = $"{(int)ZoomSlider.Value}%";
    }

    private void UpdatePageInfo()
    {
        var pageNumber = CurrentPageNumber;
        _isUpdatingPageNumberText = true;
        CurrentPageNumberText.Text = pageNumber.ToString();
        _isUpdatingPageNumberText = false;
        PageCountText.Text = (_documentReady ? PageCount : 0).ToString();
        PrevPageButton.IsEnabled = pageNumber > 1;
        NextPageButton.IsEnabled = _documentReady && pageNumber < PageCount;
    }

    private void CurrentPageNumberText_OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_isUpdatingPageNumberText) return;
        var text = CurrentPageNumberText.Text ?? string.Empty;
        var digits = new string(text.Where(c => c is >= '0' and <= '9').ToArray());
        if (digits == text) return;
        CurrentPageNumberText.Text = digits;
        CurrentPageNumberText.CaretIndex = digits.Length;
    }

    private void CurrentPageNumberText_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitPageNumber();
        e.Handled = true;
    }

    private void CurrentPageNumberText_OnLostFocus(object? sender, RoutedEventArgs e) => CommitPageNumber();
    private void CommitPageNumber() => NavigateToPage(int.TryParse(CurrentPageNumberText.Text, out var page) ? page : CurrentPageNumber);
    private void PrevPage_OnClick(object? sender, RoutedEventArgs e) => NavigateToPage(CurrentPageNumber - 1);
    private void NextPage_OnClick(object? sender, RoutedEventArgs e) => NavigateToPage(CurrentPageNumber + 1);
    private void SetStatus(string message) => StatusText.Text = message;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ++_renderGeneration;
        _scrollTimer.Stop();
        ResetViewerMotion();
        ResetPdfTextDocument();
        foreach (var slot in _pageSlots) UnmountPageContent(slot);
        PagesPanel.Children.Clear();
        _pageSlots.Clear();
        _pageHostTops.Clear();
        // An in-flight native read may own the loader lock. Do not block closing the window.
        _ = Task.Run(_loader.Dispose);
        GC.SuppressFinalize(this);
    }

    private sealed class PdfPageSlot(int pageIndex, Border host)
    {
        public int PageIndex { get; } = pageIndex;
        public Border Host { get; } = host;
        public Image? PageImage { get; set; }
        public TextBlock? LoadingOverlay { get; set; }
        public PdfTextOverlay? TextOverlay { get; set; }
        public bool IsBitmapLoaded { get; set; }
    }
}
