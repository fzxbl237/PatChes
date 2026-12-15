using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Core;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Markup.Xaml.MarkupExtensions.CompiledBindings;
using Avalonia.Media;
using Avalonia.Styling;
using PatChes.Controls.DataGrid;
using AtomFlyout = AtomUI.Desktop.Controls.Flyout;
using AvaloniaTableView = Avalonia.Controls.TableView;
using AvaloniaTableViewColumn = Avalonia.Controls.TableViewColumn;
using AvaloniaTableViewRow = Avalonia.Controls.TableViewRow;

namespace PatChes.Controls.TableView;

internal interface IVirtualTableRows : IList
{
    int SourceCount { get; }
    int GetSourceIndex(int index);
    int IndexOfSource(int sourceIndex);
    Task<IVirtualTableRows> FilterAsync(IReadOnlyDictionary<int, IReadOnlySet<string>> filters, CancellationToken token);
    Task<IReadOnlyList<string>> GetFilterValuesAsync(int columnIndex, IReadOnlyDictionary<int, IReadOnlySet<string>> filters, CancellationToken token);
    void ReleasePages();
    void ReportError(Exception error);
}

public sealed class TableView : AvaloniaTableView
{
    public static readonly StyledProperty<IEnumerable?> SourceItemsProperty =
        AvaloniaProperty.Register<TableView, IEnumerable?>(nameof(SourceItems));

    public static readonly DirectProperty<TableView, int> SourceItemCountProperty =
        AvaloniaProperty.RegisterDirect<TableView, int>(nameof(SourceItemCount), view => view.SourceItemCount);

    public static readonly DirectProperty<TableView, int> FilteredItemCountProperty =
        AvaloniaProperty.RegisterDirect<TableView, int>(nameof(FilteredItemCount), view => view.FilteredItemCount);

    public static readonly DirectProperty<TableView, int> ActiveFilterCountProperty =
        AvaloniaProperty.RegisterDirect<TableView, int>(nameof(ActiveFilterCount), view => view.ActiveFilterCount);

    private INotifyCollectionChanged? _sourceCollection;
    private IDisposable? _columnsSubscription;
    private (TableViewColumn Column, ExcelFilterFlyout Content, AtomFlyout Flyout)? _filterFlyout;
    private TextBlock? _statusBar;
    private int _sourceItemCount;
    private int _filteredItemCount;
    private int _activeFilterCount;
    private bool _starWidthsFrozen;
    private ScrollViewer? _frozenColumnScrollViewer;
    private DataGridFrozenEdgeOverlay? _frozenEdgeOverlay;
    private (double Left, double Width) _frozenColumnViewport;
    private Border? _statusBarBorder;
    private Border? _outerBorder;
    private TopLevel? _attachedTopLevel;
    private IVirtualTableRows? _virtualSourceItems;
    private IVirtualTableRows? _virtualDisplayedRows;
    private CancellationTokenSource? _virtualFilterCancellation;
    private CancellationTokenSource? _filterValuesCancellation;
    private int? _detachedVirtualSelection;
    private bool _resumeVirtualFilter;

    private const string CellGridLineThicknessResourceKey = "TableViewHairlineGridThickness";

    // Set before applying the template; the XPT browser and record preview keep normal scrolling.
    internal bool FreezeLastColumn { get; set; }
    internal bool ResetFiltersOnSourceChange { get; set; }

    private static readonly IBrush GridLineBrush = ThemeBrushes.Divider;
    private static readonly IBrush RowHoverBrush = ThemeBrushes.Hover;
    private static readonly IBrush RowSelectedBrush = ThemeBrushes.Selected;
    private static readonly ControlTheme ColumnHeaderTheme = CreateColumnHeaderTheme();
    private static readonly IDataTemplate PlainHeaderTemplate =
        new FuncDataTemplate<object>((title, _) => new TableViewHeader(title));
    internal static ControlTheme DefaultCellTheme { get; } = CreateCellTheme();

    static TableView()
    {
        BorderThicknessProperty.OverrideDefaultValue<TableView>(new Thickness(1));
    }

    public TableView()
    {
        Background = ThemeBrushes.Surface;
        BorderBrush = ThemeBrushes.Border;
        CornerRadius = new CornerRadius(4);
        CanUserResizeColumns = true;
        SelectionMode = SelectionMode.Single;
        ClipToBounds = true;
        Resources[CellGridLineThicknessResourceKey] = new Thickness(0, 0, 1, 1);
        Template = CreateTableTemplate();
    }

    internal static CompiledBinding CreateTextBinding<TRow>(Func<TRow, string?> getValue)
    {
        // The binding uses a delegate rather than a reflection path so it also works in NativeAOT.
        var property = new ClrPropertyInfo("CellValue", row => row is TRow item ? getValue(item) : null, null, typeof(string));
        var path = new CompiledBindingPathBuilder()
            .Property(property, PropertyInfoAccessorFactory.CreateInpcPropertyAccessor)
            .Build();
        return new CompiledBinding(path) { Mode = BindingMode.OneWay };
    }

    public IEnumerable? SourceItems
    {
        get => GetValue(SourceItemsProperty);
        set => SetValue(SourceItemsProperty, value);
    }

    public int SourceItemCount
    {
        get => _sourceItemCount;
        private set => SetAndRaise(SourceItemCountProperty, ref _sourceItemCount, value);
    }

    public int FilteredItemCount
    {
        get => _filteredItemCount;
        private set => SetAndRaise(FilteredItemCountProperty, ref _filteredItemCount, value);
    }

    public int ActiveFilterCount
    {
        get => _activeFilterCount;
        private set => SetAndRaise(ActiveFilterCountProperty, ref _activeFilterCount, value);
    }

    protected override void OnInitialized()
    {
        base.OnInitialized();
        SubscribeToColumns();
        ApplyFilteredItems();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        DataGridHairline.AttachScalingListener(this, ref _attachedTopLevel, OnTopLevelScalingChanged);
        RefreshGridLineThickness();
        if (_detachedVirtualSelection is { } selection && _virtualDisplayedRows is { } rows)
        {
            _detachedVirtualSelection = null;
            ItemsSource = rows;
            SelectedIndex = selection;
            if (_resumeVirtualFilter)
                ApplyFilteredItems(preserveSelection: true);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CloseFilterFlyout();
        if (_virtualDisplayedRows is not null)
        {
            _resumeVirtualFilter = _virtualFilterCancellation is not null;
            CancelVirtualFilterTask();
            // Unbind cancelled placeholders so the next layout requests fresh rows.
            _detachedVirtualSelection = SelectedIndex;
            ItemsSource = null;
            ReleaseVirtualPages();
        }
        DataGridHairline.DetachScalingListener(ref _attachedTopLevel, OnTopLevelScalingChanged);
        base.OnDetachedFromVisualTree(e);
    }

    private void OnTopLevelScalingChanged(object? sender, EventArgs e) => RefreshGridLineThickness();

    private Thickness EffectiveOuterBorderThickness =>
        IsSet(BorderThicknessProperty) ? BorderThickness : new Thickness(DataGridHairline.GetThickness(this));

    private void RefreshGridLineThickness()
    {
        var hairline = DataGridHairline.GetThickness(this);
        Resources[CellGridLineThicknessResourceKey] = new Thickness(0, 0, hairline, hairline);
        if (_statusBarBorder is not null)
            _statusBarBorder.BorderThickness = new Thickness(0, hairline, 0, 0);
        if (_outerBorder is not null)
        {
            _outerBorder.BorderThickness = EffectiveOuterBorderThickness;
            _outerBorder.Padding = new Thickness(hairline);
        }
        _frozenEdgeOverlay?.InvalidateVisual();
    }

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey)
        => new TableViewRow(this);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ItemCountProperty)
            _frozenEdgeOverlay?.InvalidateVisual();
        if (change.Property == SourceItemsProperty)
        {
            CloseFilterFlyout();
            CancelVirtualFilterTask();
            if (ResetFiltersOnSourceChange)
                ClearColumnFilters();
            if (_sourceCollection is not null)
                _sourceCollection.CollectionChanged -= OnSourceCollectionChanged;

            var nextVirtualSource = SourceItems as IVirtualTableRows;
            if (!ReferenceEquals(_virtualSourceItems, nextVirtualSource))
            {
                ReleaseVirtualPages();
                _detachedVirtualSelection = null;
                _virtualSourceItems = nextVirtualSource;
                _virtualDisplayedRows = nextVirtualSource;
                if (nextVirtualSource is not null)
                {
                    ItemsSource = nextVirtualSource;
                    SourceItemCount = nextVirtualSource.SourceCount;
                    FilteredItemCount = nextVirtualSource.Count;
                }
            }

            _sourceCollection = SourceItems as INotifyCollectionChanged;
            if (_sourceCollection is not null)
                _sourceCollection.CollectionChanged += OnSourceCollectionChanged;

            ApplyFilteredItems();
        }
    }

    private void TryFreezeStarColumnWidths()
    {
        if (_starWidthsFrozen)
            return;

        var frozen = new List<(AvaloniaTableViewColumn Column, double Width)>(Columns.Count);
        foreach (var column in Columns)
        {
            if (!column.Width.IsStar)
                continue;

            var width = column.ActualWidth;
            if (!double.IsFinite(width) || width <= 0)
                return;

            frozen.Add((column, width));
        }

        foreach (var (column, width) in frozen)
            column.Width = new GridLength(width, GridUnitType.Pixel);

        _starWidthsFrozen = true;
    }

    private double GetColumnsWidth()
    {
        var width = 0.0;
        foreach (var column in Columns)
        {
            if (!double.IsNaN(column.ActualWidth) && column.ActualWidth > 0)
                width += column.ActualWidth;
            else if (column.Width.IsAbsolute)
                width += column.Width.Value;
        }

        return width;
    }

    private void SubscribeToColumns()
    {
        _columnsSubscription?.Dispose();
        _columnsSubscription = Columns.ForEachItem(
            column =>
            {
                column.HeaderTheme ??= ColumnHeaderTheme;
                column.CellTheme ??= DefaultCellTheme;
                // Each presenter needs its own header visual when Avalonia rebuilds the table template.
                if (column is TableViewColumn filterColumn)
                {
                    filterColumn.Owner = this;
                    column.HeaderTemplate ??= new FuncDataTemplate<object>((title, _) => new TableViewHeader(title, filterColumn));
                }
                else
                {
                    column.HeaderTemplate ??= PlainHeaderTemplate;
                }
            },
            column =>
            {
                if (column is TableViewColumn filterColumn)
                {
                    filterColumn.Owner = null;
                    if (_filterFlyout?.Column == filterColumn)
                        CloseFilterFlyout();
                }
            },
            () => { });
    }

    private void OnSourceCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => ApplyFilteredItems();

    private IEnumerable<object> GetSourceItems() => SourceItems?.Cast<object>() ?? Enumerable.Empty<object>();

    internal IEnumerable<object> GetFilterContextItems(TableViewColumn currentColumn)
    {
        IEnumerable<object> items = GetSourceItems();
        foreach (var column in Columns.OfType<TableViewColumn>().Where(column => column != currentColumn && column.IsFiltered))
            items = items.Where(column.PassesFilter);
        return items;
    }

    internal void OnColumnFilterChanged() => ApplyFilteredItems(preserveSelection: true);

    internal void RefreshFilterValues(TableViewColumn column)
    {
        if (_filterFlyout?.Column == column)
            CloseFilterFlyout();
        if (column.IsFiltered)
            OnColumnFilterChanged();
    }

    internal void ShowFilterFlyout(TableViewColumn column, Control target)
    {
        CloseFilterFlyout();
        var virtualSource = _virtualSourceItems;
        // Never enumerate a virtual list to populate the flyout.
        var content = virtualSource is null
            ? new ExcelFilterFlyout(this, column, GetFilterContextItems(column))
            : new ExcelFilterFlyout(this, column);

        var flyout = new AtomFlyout
        {
            Content = content,
            RequestedPlacement = PlacementMode.BottomEdgeAlignedRight,
            IsArrowVisible = false,
            IsLightDismissEnabled = true,
            ShouldUseOverlayPopup = true,
        };
        flyout.Closed += (_, _) =>
        {
            if (_filterFlyout?.Flyout != flyout)
                return;
            _filterFlyout = null;
            CancelFilterValuesRequest();
        };
        _filterFlyout = (column, content, flyout);
        flyout.ShowAt(target);
        if (virtualSource is not null && _filterFlyout?.Content == content)
        {
            var cancellation = new CancellationTokenSource();
            _filterValuesCancellation = cancellation;
            var filters = GetVirtualFilterSnapshot(column);
            _ = LoadVirtualFilterValuesAsync(virtualSource, Columns.IndexOf(column), filters, content, cancellation);
        }
    }

    internal void CloseFilterFlyout()
    {
        var flyout = _filterFlyout?.Flyout;
        _filterFlyout = null;
        CancelFilterValuesRequest();
        flyout?.Hide();
    }

    public void ClearAllFilters()
    {
        if (ClearColumnFilters())
            OnColumnFilterChanged();
    }

    private bool ClearColumnFilters()
    {
        var changed = false;
        foreach (var column in Columns.OfType<TableViewColumn>())
        {
            if (!column.IsFiltered)
                continue;
            column.ClearFilterWithoutReapplying();
            changed = true;
        }

        return changed;
    }

    private void ApplyFilteredItems(bool preserveSelection = false)
    {
        if (_virtualSourceItems is { } virtualSource)
        {
            ApplyVirtualFilteredItems(virtualSource, preserveSelection);
            return;
        }

        var selected = preserveSelection ? SelectedItem : null;
        var filterColumns = Columns.OfType<TableViewColumn>().Where(column => column.IsFiltered).ToArray();
        int sourceCount;
        IList visibleItems;
        if (filterColumns.Length == 0)
        {
            visibleItems = SourceItems as IList ?? GetSourceItems().ToList();
            sourceCount = visibleItems.Count;
        }
        else
        {
            sourceCount = 0;
            var filteredItems = new List<object>();
            foreach (var item in GetSourceItems())
            {
                sourceCount++;
                var index = 0;
                while (index < filterColumns.Length && filterColumns[index].PassesFilter(item))
                    index++;

                if (index == filterColumns.Length)
                    filteredItems.Add(item);
            }
            visibleItems = filteredItems;
        }

        SourceItemCount = sourceCount;
        FilteredItemCount = visibleItems.Count;
        ActiveFilterCount = filterColumns.Length;
        ItemsSource = visibleItems;
        if (selected is not null && !ReferenceEquals(SelectedItem, selected))
        {
            for (var index = 0; index < visibleItems.Count; index++)
            {
                if (!ReferenceEquals(visibleItems[index], selected))
                    continue;
                SelectedIndex = index;
                break;
            }
        }

        if (_filterFlyout is { } entry)
            entry.Content.RefreshItems(GetFilterContextItems(entry.Column));

        UpdateStatusBar();
    }

    private void ApplyVirtualFilteredItems(IVirtualTableRows source, bool preserveSelection)
    {
        CloseFilterFlyout();
        CancelVirtualFilterTask();
        if (_detachedVirtualSelection.HasValue)
        {
            _resumeVirtualFilter = true;
            return;
        }

        var filters = GetVirtualFilterSnapshot();
        SourceItemCount = source.SourceCount;
        ActiveFilterCount = filters.Count;

        if (filters.Count == 0)
        {
            PublishVirtualRows(source, preserveSelection);
            return;
        }

        var cancellation = new CancellationTokenSource();
        _virtualFilterCancellation = cancellation;
        UpdateStatusBar();
        _ = FilterVirtualRowsAsync(source, filters, preserveSelection, cancellation);
    }

    private async Task FilterVirtualRowsAsync(
        IVirtualTableRows source,
        IReadOnlyDictionary<int, IReadOnlySet<string>> filters,
        bool preserveSelection,
        CancellationTokenSource cancellation)
    {
        try
        {
            var result = await source.FilterAsync(filters, cancellation.Token);
            if (ReferenceEquals(_virtualFilterCancellation, cancellation))
                PublishVirtualRows(result, preserveSelection);
            else if (!ReferenceEquals(result, source) && !ReferenceEquals(result, _virtualDisplayedRows))
                result.ReleasePages();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (ReferenceEquals(_virtualFilterCancellation, cancellation))
            {
                ClearAllFilters();
                source.ReportError(error);
            }
        }
        finally
        {
            if (ReferenceEquals(_virtualFilterCancellation, cancellation))
            {
                _virtualFilterCancellation = null;
                UpdateStatusBar();
            }
            cancellation.Dispose();
        }
    }

    private async Task LoadVirtualFilterValuesAsync(
        IVirtualTableRows source,
        int columnIndex,
        IReadOnlyDictionary<int, IReadOnlySet<string>> filters,
        ExcelFilterFlyout content,
        CancellationTokenSource cancellation)
    {
        try
        {
            var values = await source.GetFilterValuesAsync(columnIndex, filters, cancellation.Token);
            if (!cancellation.IsCancellationRequested && ReferenceEquals(_virtualSourceItems, source) &&
                ReferenceEquals(_filterFlyout?.Content, content))
                content.RefreshValues(values);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (!cancellation.IsCancellationRequested && ReferenceEquals(_virtualSourceItems, source) &&
                ReferenceEquals(_filterFlyout?.Content, content))
            {
                CloseFilterFlyout();
                source.ReportError(error);
            }
        }
        finally
        {
            if (ReferenceEquals(_filterValuesCancellation, cancellation))
                _filterValuesCancellation = null;
            cancellation.Dispose();
        }
    }

    private Dictionary<int, IReadOnlySet<string>> GetVirtualFilterSnapshot(TableViewColumn? excludedColumn = null)
    {
        var filters = new Dictionary<int, IReadOnlySet<string>>();
        for (var index = 0; index < Columns.Count; index++)
        {
            if (Columns[index] is not TableViewColumn column || column == excludedColumn ||
                column.ActiveFilterValues is not { } activeValues)
                continue;

            filters[index] = new HashSet<string>(activeValues, StringComparer.OrdinalIgnoreCase);
        }

        return filters;
    }

    private void PublishVirtualRows(IVirtualTableRows rows, bool preserveSelection)
    {
        // Selection can change while the background scan runs.
        var previousRows = _virtualDisplayedRows;
        var selected = preserveSelection && previousRows is not null && SelectedIndex >= 0
            ? previousRows.GetSourceIndex(SelectedIndex) : -1;
        _virtualDisplayedRows = rows;
        FilteredItemCount = rows.Count;
        ItemsSource = rows;
        if (preserveSelection)
            SelectedIndex = selected >= 0 ? rows.IndexOfSource(selected) : -1;
        if (!ReferenceEquals(previousRows, rows))
            previousRows?.ReleasePages();
        UpdateStatusBar();
    }

    private void CancelVirtualFilterTask()
    {
        var cancellation = _virtualFilterCancellation;
        _virtualFilterCancellation = null;
        cancellation?.Cancel();
    }

    private void CancelFilterValuesRequest()
    {
        var cancellation = _filterValuesCancellation;
        _filterValuesCancellation = null;
        cancellation?.Cancel();
    }

    private void ReleaseVirtualPages()
    {
        _virtualDisplayedRows?.ReleasePages();
        if (!ReferenceEquals(_virtualSourceItems, _virtualDisplayedRows))
            _virtualSourceItems?.ReleasePages();
    }

    private void UpdateStatusBar()
    {
        if (_statusBar is null)
            return;

        if (_virtualFilterCancellation is not null)
        {
            _statusBar.Text = "正在筛选…";
            return;
        }

        _statusBar.Text = SourceItemCount == FilteredItemCount
            ? $"{SourceItemCount:N0} rows"
            : $"{FilteredItemCount:N0} rows (filtered from {SourceItemCount:N0} rows)";
    }

    private void SyncFrozenColumn(ScrollViewer scrollViewer, TableViewColumnHeadersPresenter headers)
    {
        if (_frozenColumnScrollViewer != scrollViewer)
            return;

        var viewport = (scrollViewer.Offset.X, scrollViewer.Viewport.Width);
        if (_frozenColumnViewport == viewport)
            return;

        _frozenColumnViewport = viewport;
        headers.InvalidateArrange();
        foreach (var container in GetRealizedContainers())
            if (container is TableViewRow row)
                row.InvalidateCellsArrange();
    }

    private void ArrangeFrozenLastColumn(Avalonia.Controls.Controls children)
    {
        if (children.Count == 0 || _frozenColumnViewport.Width <= 0)
            return;

        var frozen = children[^1];
        var bounds = frozen.Bounds;
        var (left, width) = _frozenColumnViewport;
        // In scroll-content coordinates, the visible right edge moves with the horizontal offset.
        var columnLeft = Math.Min(bounds.X, left + Math.Max(0, width - bounds.Width));
        if (columnLeft != bounds.X)
            frozen.Arrange(new Rect(columnLeft, bounds.Y, bounds.Width, bounds.Height));

        // Clip the scrolling cells behind the frozen column so normal row colors still show through.
        for (var i = 0; i < children.Count - 1; ++i)
        {
            var cell = children[i];
            var cellBounds = cell.Bounds;
            if (cellBounds.Right <= frozen.Bounds.X)
                cell.Clip = null;
            else
            {
                var clip = new Rect(0, 0, Math.Max(0, frozen.Bounds.X - cellBounds.X), cellBounds.Height);
                if (cell.Clip is not RectangleGeometry current || current.Rect != clip)
                    cell.Clip = new RectangleGeometry(clip);
            }
        }
        frozen.Clip = null;
    }

    private static FuncControlTemplate<TableView> CreateTableTemplate()
    {
        return new FuncControlTemplate<TableView>((view, scope) =>
        {
            var headersPresenter = view.FreezeLastColumn
                ? new FrozenColumnHeadersPresenter(view)
                : new TableViewColumnHeadersPresenter();
            var headerBorder = new Border
            {
                Background = ThemeBrushes.Header,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Height = 30,
                Child = headersPresenter,
            };

            var itemsPresenter = new ItemsPresenter
            {
                Name = "PART_ItemsPresenter",
                ItemsPanel = view.ItemsPanel,
                Margin = view.Padding,
            };
            scope.Register("PART_ItemsPresenter", itemsPresenter);

            var rowsScrollViewer = new ScrollViewer
            {
                Name = "PART_ScrollViewer",
                Content = itemsPresenter,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            };
            scope.Register("PART_ScrollViewer", rowsScrollViewer);

            var tableContentGrid = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,*"),
            };
            Grid.SetRow(headerBorder, 0);
            Grid.SetRow(rowsScrollViewer, 1);
            tableContentGrid.Children.Add(headerBorder);
            tableContentGrid.Children.Add(rowsScrollViewer);

            var horizontalScrollViewer = new ScrollViewer
            {
                Content = tableContentGrid,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };

            DataGridFrozenEdgeOverlay? frozenEdge = null;
            if (headersPresenter is FrozenColumnHeadersPresenter frozenHeaders)
            {
                view._frozenColumnScrollViewer = horizontalScrollViewer;
                view._frozenColumnViewport = default;
                frozenEdge = new DataGridFrozenEdgeOverlay((overlay, scale) =>
                    frozenHeaders.GetEdgeMetrics(overlay, scale, horizontalScrollViewer, rowsScrollViewer));
                frozenHeaders.EdgeOverlay = frozenEdge;
                Grid.SetRowSpan(frozenEdge, 2);
                tableContentGrid.Children.Add(frozenEdge);
            }
            view._frozenEdgeOverlay = frozenEdge;

            var verticalScrollBar = new ScrollBar
            {
                Orientation = Orientation.Vertical,
                Width = 16,
                MinWidth = 16,
                MaxWidth = 16,
                Focusable = false,
                Background = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Right,
                IsVisible = true,
                IsEnabled = false,
            };

            void SyncVerticalScrollBar()
            {
                var extent = rowsScrollViewer.Extent;
                var viewport = rowsScrollViewer.Viewport;
                var max = Math.Max(0, extent.Height - viewport.Height);
                verticalScrollBar.Maximum = max;
                verticalScrollBar.ViewportSize = Math.Max(0, viewport.Height);
                verticalScrollBar.LargeChange = Math.Max(1, viewport.Height);
                verticalScrollBar.IsEnabled = max > 0.5;
                if (Math.Abs(verticalScrollBar.Value - rowsScrollViewer.Offset.Y) > 0.5)
                    verticalScrollBar.Value = rowsScrollViewer.Offset.Y;
            }

            void SyncLayout()
            {
                var viewport = horizontalScrollViewer.Viewport;
                if (viewport.Width > 0.5)
                    view.TryFreezeStarColumnWidths();

                if (view._starWidthsFrozen)
                {
                    var columnsWidth = view.GetColumnsWidth();
                    if (columnsWidth > 0.5)
                    {
                        if (Math.Abs(headerBorder.MinWidth - columnsWidth) > 0.5)
                            headerBorder.MinWidth = columnsWidth;
                        if (Math.Abs(tableContentGrid.MinWidth - columnsWidth) > 0.5)
                            tableContentGrid.MinWidth = columnsWidth;
                    }
                }

                view.SyncFrozenColumn(horizontalScrollViewer, headersPresenter);
                frozenEdge?.InvalidateVisual();
                SyncVerticalScrollBar();
            }

            horizontalScrollViewer.ScrollChanged += (_, _) => SyncLayout();
            horizontalScrollViewer.SizeChanged += (_, _) => SyncLayout();
            rowsScrollViewer.ScrollChanged += (_, _) => SyncLayout();
            rowsScrollViewer.SizeChanged += (_, _) => SyncLayout();

            var syncingOffset = false;
            verticalScrollBar.PropertyChanged += (_, e) =>
            {
                if (e.Property != RangeBase.ValueProperty || syncingOffset)
                    return;

                var value = verticalScrollBar.Value;
                var currentOffset = rowsScrollViewer.Offset;
                if (Math.Abs(currentOffset.Y - value) <= 0.5)
                    return;

                syncingOffset = true;
                try
                {
                    rowsScrollViewer.Offset = new Vector(currentOffset.X, value);
                }
                finally
                {
                    syncingOffset = false;
                }
            };

            var statusBar = new TextBlock
            {
                FontSize = 12,
                Foreground = ThemeBrushes.MutedText,
                Margin = new Thickness(8, 2),
                VerticalAlignment = VerticalAlignment.Center,
            };
            view._statusBar = statusBar;
            view.UpdateStatusBar();
            var hairline = DataGridHairline.GetThickness(view);
            var statusBarBorder = new Border
            {
                Background = ThemeBrushes.Workspace,
                BorderBrush = ThemeBrushes.Divider,
                BorderThickness = new Thickness(0, hairline, 0, 0),
                MinHeight = 24,
                Child = statusBar,
            };
            view._statusBarBorder = statusBarBorder;

            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions(view.FreezeLastColumn ? "*,Auto" : "*"),
                RowDefinitions = new RowDefinitions("*,Auto"),
            };
            Grid.SetRow(horizontalScrollViewer, 0);
            Grid.SetColumn(horizontalScrollViewer, 0);
            Grid.SetRow(statusBarBorder, 1);
            Grid.SetColumn(statusBarBorder, 0);
            Grid.SetRow(verticalScrollBar, 0);
            Grid.SetRowSpan(verticalScrollBar, 1);
            // Reserve the scrollbar gutter rather than overlaying the frozen action column.
            Grid.SetColumn(verticalScrollBar, view.FreezeLastColumn ? 1 : 0);
            Grid.SetColumnSpan(statusBarBorder, grid.ColumnDefinitions.Count);
            grid.Children.Add(horizontalScrollViewer);
            grid.Children.Add(statusBarBorder);
            grid.Children.Add(verticalScrollBar);

            var outerBorder = new Border
            {
                Background = view.Background,
                BorderBrush = view.BorderBrush,
                BorderThickness = view.EffectiveOuterBorderThickness,
                CornerRadius = view.CornerRadius,
                Padding = new Thickness(hairline),
                ClipToBounds = true,
                Child = grid,
            };
            view._outerBorder = outerBorder;
            return outerBorder;
        });
    }

    private static ControlTheme CreateColumnHeaderTheme()
    {
        var theme = new ControlTheme
        {
            TargetType = typeof(TableViewColumnHeader),
        };
        theme.Setters.Add(new Setter(TemplatedControl.TemplateProperty,
            new FuncControlTemplate<TableViewColumnHeader>((header, scope) =>
            {
                var content = new ContentPresenter
                {
                    Name = "PART_ContentPresenter",
                    Content = header.Content,
                    ContentTemplate = header.ContentTemplate,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalContentAlignment = VerticalAlignment.Stretch,
                };
                scope.Register("PART_ContentPresenter", content);

                var resizer = new Thumb
                {
                    Name = "PART_Resizer",
                    Width = 6,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    Cursor = new Cursor(StandardCursorType.SizeWestEast),
                    IsEnabled = header.Column?.CanUserEffectivelyResize ?? false,
                    Template = new FuncControlTemplate<Thumb>((_, _) => new Border
                    {
                        Background = Brushes.Transparent,
                    }),
                };
                scope.Register("PART_Resizer", resizer);

                var panel = new Grid();
                panel.Children.Add(content);
                panel.Children.Add(resizer);
                return panel;
            })));
        return theme;
    }

    private static ControlTheme CreateCellTheme()
    {
        var theme = new ControlTheme
        {
            TargetType = typeof(TableViewCell),
        };
        theme.Setters.Add(new Setter(TemplatedControl.PaddingProperty, new Thickness(4, 0)));
        theme.Setters.Add(new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent));
        theme.Setters.Add(new Setter(TemplatedControl.BorderBrushProperty, GridLineBrush));
        theme.Setters.Add(new Setter(TemplatedControl.BorderThicknessProperty, new DynamicResourceExtension(CellGridLineThicknessResourceKey)));
        theme.Setters.Add(new Setter(Layoutable.MinHeightProperty, 28d));
        return theme;
    }

    private sealed class FrozenColumnHeadersPresenter(TableView view) : TableViewColumnHeadersPresenter
    {
        public DataGridFrozenEdgeOverlay? EdgeOverlay { get; set; }

        public FrozenEdgeMetrics GetEdgeMetrics(Control overlay, double scale, ScrollViewer horizontal, ScrollViewer rows)
        {
            if (Children.Count < 2 || horizontal.Viewport.Width <= 0 ||
                Children[^1].TranslatePoint(default, overlay) is not { } edge ||
                rows.TranslatePoint(default, overlay) is not { } rowOrigin)
                return default;

            // The overlay scrolls with the content, so both edge and offset use content coordinates.
            var edgeX = LayoutHelper.RoundLayoutValue(edge.X, scale);
            var visibleLeft = horizontal.Offset.X;
            if (edgeX <= visibleLeft || edgeX >= overlay.Bounds.Width)
                return default;

            var remaining = horizontal.Extent.Width - horizontal.Viewport.Width - visibleLeft;
            var shadowWidth = remaining > 0.5 ? Math.Min(DataGridFrozenEdgeOverlay.ShadowWidth, edgeX - visibleLeft) : 0;
            var rowsBottom = rowOrigin.Y + rows.Viewport.Height;
            var contentBottom = Math.Min(overlay.Bounds.Height, rowsBottom);
            // A virtualizing panel's scroll extent can include unused viewport space.
            if (view.ItemCount == 0)
                contentBottom = rowOrigin.Y;
            else if (view.ContainerFromIndex(view.ItemCount - 1) is { } lastRow &&
                     lastRow.TranslatePoint(new Point(0, lastRow.Bounds.Height), overlay) is { } rowEnd)
                contentBottom = Math.Clamp(rowEnd.Y, rowOrigin.Y, contentBottom);
            return new FrozenEdgeMetrics(false, false, 0, 0, true, shadowWidth > 0, edgeX, shadowWidth, contentBottom);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var size = base.ArrangeOverride(finalSize);
            view.ArrangeFrozenLastColumn(Children);
            EdgeOverlay?.InvalidateVisual();
            return size;
        }
    }

    private sealed class FrozenColumnCellsPresenter(TableView view) : TableViewCellsPresenter
    {
        protected override Size ArrangeOverride(Size finalSize)
        {
            var size = base.ArrangeOverride(finalSize);
            view.ArrangeFrozenLastColumn(Children);
            return size;
        }
    }

    private sealed class TableViewRow : AvaloniaTableViewRow
    {
        private Border? _border;
        private bool _isPointerOver;

        public TableViewRow(TableView view)
        {
            Template = new FuncControlTemplate<TableViewRow>((_, scope) =>
            {
                var cells = view.FreezeLastColumn
                    ? new FrozenColumnCellsPresenter(view)
                    : new TableViewCellsPresenter();
                cells.Name = "PART_CellsPresenter";
                scope.Register("PART_CellsPresenter", cells);

                _border = new Border
                {
                    Background = ThemeBrushes.Surface,
                    BorderThickness = new Thickness(0),
                    MinHeight = 28,
                    Child = cells,
                };
                RefreshBackground();
                return _border;
            });
        }

        public void InvalidateCellsArrange() => _border?.Child?.InvalidateArrange();

        protected override void OnPointerEntered(PointerEventArgs e)
        {
            base.OnPointerEntered(e);
            _isPointerOver = true;
            RefreshBackground();
        }

        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            _isPointerOver = false;
            RefreshBackground();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == ListBoxItem.IsSelectedProperty)
                RefreshBackground();
        }

        private void RefreshBackground()
        {
            if (_border is null)
                return;

            _border.Background = IsSelected
                ? RowSelectedBrush
                : _isPointerOver ? RowHoverBrush : ThemeBrushes.Surface;
        }
    }
}
