using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using AtomFlyout = AtomUI.Desktop.Controls.Flyout;
using AvaloniaTableView = Avalonia.Controls.TableView;
using AvaloniaTableViewColumn = Avalonia.Controls.TableViewColumn;
using AvaloniaTableViewRow = Avalonia.Controls.TableViewRow;

namespace PatChes.Controls.TableView;

public sealed class TableView : AvaloniaTableView
{
    public static readonly DirectProperty<TableView, int> SourceItemCountProperty =
        AvaloniaProperty.RegisterDirect<TableView, int>(nameof(SourceItemCount), view => view.SourceItemCount);

    public static readonly DirectProperty<TableView, int> FilteredItemCountProperty =
        AvaloniaProperty.RegisterDirect<TableView, int>(nameof(FilteredItemCount), view => view.FilteredItemCount);

    public static readonly DirectProperty<TableView, int> ActiveFilterCountProperty =
        AvaloniaProperty.RegisterDirect<TableView, int>(nameof(ActiveFilterCount), view => view.ActiveFilterCount);

    private readonly Dictionary<TableViewColumn, object?> _originalHeaders = new();
    private readonly Dictionary<TableViewColumn, (ExcelFilterFlyout Content, AtomFlyout Flyout)> _filterFlyouts = new();
    private IEnumerable? _sourceItems;
    private INotifyCollectionChanged? _sourceCollection;
    private IDisposable? _columnsSubscription;
    private AtomFlyout? _filterFlyout;
    private TextBlock? _statusBar;
    private int _sourceItemCount;
    private int _filteredItemCount;
    private int _activeFilterCount;
    private bool _applyingFilter;
    private bool _starWidthsFrozen;

    private static readonly IBrush GridLineBrush = new SolidColorBrush(Color.Parse("#E8E8E8"));
    private static readonly IBrush RowHoverBrush = new SolidColorBrush(Color.Parse("#F5FAFF"));
    private static readonly IBrush RowSelectedBrush = new SolidColorBrush(Color.Parse("#B7DBFF"));
    private static readonly ControlTheme ColumnHeaderTheme = CreateColumnHeaderTheme();
    private static readonly ControlTheme CellTheme = CreateCellTheme();

    public TableView()
    {
        Background = Brushes.White;
        BorderBrush = GridLineBrush;
        BorderThickness = new Thickness(0);
        ClipToBounds = true;
        Template = CreateTableTemplate();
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
        Dispatcher.UIThread.Post(PrewarmFilterFlyouts, DispatcherPriority.Background);
    }

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey)
        => new TableViewRow();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ItemsControl.ItemsSourceProperty && !_applyingFilter)
        {
            SetSourceItems(change.NewValue as IEnumerable);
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
                if (column is TableViewColumn filterColumn)
                {
                    filterColumn.Owner = this;
                    filterColumn.HeaderTheme = ColumnHeaderTheme;
                    filterColumn.CellTheme = CellTheme;
                    if (!_originalHeaders.ContainsKey(filterColumn))
                    {
                        _originalHeaders[filterColumn] = filterColumn.Header;
                        filterColumn.Header = new TableViewHeader(filterColumn);
                    }
                }
            },
            column =>
            {
                if (column is TableViewColumn filterColumn)
                {
                    filterColumn.Owner = null;
                    if (_filterFlyouts.Remove(filterColumn, out var entry))
                        entry.Flyout.Hide();
                    if (_originalHeaders.Remove(filterColumn, out var header))
                        filterColumn.Header = header;
                }
            },
            () => { });
    }

    private void SetSourceItems(IEnumerable? source)
    {
        if (ReferenceEquals(_sourceItems, source))
            return;

        if (_sourceCollection is not null)
            _sourceCollection.CollectionChanged -= OnSourceCollectionChanged;

        _sourceItems = source;
        _sourceCollection = source as INotifyCollectionChanged;
        if (_sourceCollection is not null)
            _sourceCollection.CollectionChanged += OnSourceCollectionChanged;
    }

    private void OnSourceCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => ApplyFilteredItems();

    private IEnumerable<object> GetSourceItems()
    {
        return _sourceItems?.Cast<object>() ?? Enumerable.Empty<object>();
    }

    internal IEnumerable<object> GetFilterContextItems(TableViewColumn currentColumn)
    {
        IEnumerable<object> items = GetSourceItems();
        foreach (var column in Columns.OfType<TableViewColumn>().Where(column => column != currentColumn && column.IsFiltered))
            items = items.Where(column.PassesFilter);
        return items;
    }

    internal void OnColumnFilterChanged(TableViewColumn column)
    {
        ApplyFilteredItems();
        foreach (var filterColumn in Columns.OfType<TableViewColumn>())
            filterColumn.Owner?.RefreshHeader(filterColumn);
    }

    private (ExcelFilterFlyout Content, AtomFlyout Flyout) CreateFilterFlyout(TableViewColumn column)
    {
        var content = new ExcelFilterFlyout(this, column, GetFilterContextItems(column));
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
            if (ReferenceEquals(_filterFlyout, flyout))
                _filterFlyout = null;
        };
        return (content, flyout);
    }

    private void PrewarmFilterFlyouts()
    {
        var columns = Columns.OfType<TableViewColumn>().ToList();
        WarmNextFlyout(columns, 0);
    }

    private void WarmNextFlyout(IReadOnlyList<TableViewColumn> columns, int index)
    {
        if (index >= columns.Count)
            return;

        var column = columns[index];
        if (!_filterFlyouts.ContainsKey(column))
            _filterFlyouts.Add(column, CreateFilterFlyout(column));

        Dispatcher.UIThread.Post(
            () => WarmNextFlyout(columns, index + 1),
            DispatcherPriority.Background);
    }

    internal void ShowFilterFlyout(TableViewColumn column, Control target)
    {
        CloseFilterFlyout();
        if (!_filterFlyouts.TryGetValue(column, out var entry))
        {
            entry = CreateFilterFlyout(column);
            _filterFlyouts.Add(column, entry);
        }

        entry.Content.Opacity = 1;
        _filterFlyout = entry.Flyout;
        _filterFlyout.ShowAt(target);
    }

    internal void CloseFilterFlyout()
    {
        _filterFlyout?.Hide();
        _filterFlyout = null;
    }

    public void ClearAllFilters()
    {
        var changed = false;
        foreach (var column in Columns.OfType<TableViewColumn>())
        {
            if (!column.IsFiltered)
                continue;
            column.ClearFilterSilently();
            changed = true;
        }

        if (changed)
        {
            ApplyFilteredItems();
            foreach (var filterColumn in Columns.OfType<TableViewColumn>())
                filterColumn.Owner?.RefreshHeader(filterColumn);
        }
    }

    private void ApplyFilteredItems()
    {
        var source = GetSourceItems().ToList();
        var filtered = source.AsEnumerable();
        var filterColumns = Columns.OfType<TableViewColumn>().Where(column => column.IsFiltered).ToList();
        foreach (var column in filterColumns)
            filtered = filtered.Where(column.PassesFilter);

        var filteredList = filtered.ToList();
        SourceItemCount = source.Count;
        FilteredItemCount = filteredList.Count;
        ActiveFilterCount = filterColumns.Count;

        _applyingFilter = true;
        try
        {
            base.ItemsSource = filteredList;
        }
        finally
        {
            _applyingFilter = false;
        }

        foreach (var (column, entry) in _filterFlyouts)
            entry.Content.RefreshItems(GetFilterContextItems(column));

        UpdateStatusBar();
    }

    private void UpdateStatusBar()
    {
        if (_statusBar is null)
            return;

        _statusBar.Text = SourceItemCount == FilteredItemCount
            ? $"{SourceItemCount:N0} rows"
            : $"{FilteredItemCount:N0} rows (filtered from {SourceItemCount:N0} rows)";
    }

    private static FuncControlTemplate<TableView> CreateTableTemplate()
    {
        return new FuncControlTemplate<TableView>((view, scope) =>
        {
            var headersPresenter = new TableViewColumnHeadersPresenter();
            var headerBorder = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#F0F0F0")),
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

            var headerScrollViewer = new ScrollViewer
            {
                Content = headerBorder,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
            };

            var rowsScrollViewer = new ScrollViewer
            {
                Name = "PART_ScrollViewer",
                Content = itemsPresenter,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            };
            scope.Register("PART_ScrollViewer", rowsScrollViewer);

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

            var syncingOffset = false;
            void SyncFromRows()
            {
                if (syncingOffset)
                    return;

                syncingOffset = true;
                try
                {
                    var offset = rowsScrollViewer.Offset;
                    var extent = rowsScrollViewer.Extent;
                    var viewport = rowsScrollViewer.Viewport;
                    var max = Math.Max(0, extent.Height - viewport.Height);
                    if (viewport.Width > 0.5)
                        view.TryFreezeStarColumnWidths();

                    if (view._starWidthsFrozen)
                    {
                        if (headerScrollViewer.HorizontalScrollBarVisibility != ScrollBarVisibility.Hidden)
                            headerScrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;

                        var columnsWidth = view.GetColumnsWidth();
                        if (columnsWidth > 0.5 && Math.Abs(headerBorder.MinWidth - columnsWidth) > 0.5)
                            headerBorder.MinWidth = columnsWidth;
                    }

                    if (Math.Abs(headerScrollViewer.Offset.X - offset.X) > 0.5)
                        headerScrollViewer.Offset = new Vector(offset.X, headerScrollViewer.Offset.Y);

                    verticalScrollBar.Maximum = max;
                    verticalScrollBar.ViewportSize = Math.Max(0, viewport.Height);
                    verticalScrollBar.LargeChange = Math.Max(1, viewport.Height);
                    verticalScrollBar.IsEnabled = max > 0.5;
                    if (Math.Abs(verticalScrollBar.Value - offset.Y) > 0.5)
                        verticalScrollBar.Value = offset.Y;
                }
                finally
                {
                    syncingOffset = false;
                }
            }

            rowsScrollViewer.ScrollChanged += (_, _) => SyncFromRows();
            rowsScrollViewer.SizeChanged += (_, _) => SyncFromRows();
            headerScrollViewer.ScrollChanged += (_, _) =>
            {
                if (syncingOffset)
                    return;

                var x = headerScrollViewer.Offset.X;
                if (Math.Abs(rowsScrollViewer.Offset.X - x) <= 0.5)
                    return;

                syncingOffset = true;
                try
                {
                    rowsScrollViewer.Offset = new Vector(x, rowsScrollViewer.Offset.Y);
                }
                finally
                {
                    syncingOffset = false;
                }
            };
            verticalScrollBar.PropertyChanged += (_, e) =>
            {
                if (e.Property != RangeBase.ValueProperty || syncingOffset)
                    return;

                var value = verticalScrollBar.Value;
                if (Math.Abs(rowsScrollViewer.Offset.Y - value) <= 0.5)
                    return;

                syncingOffset = true;
                try
                {
                    rowsScrollViewer.Offset = new Vector(rowsScrollViewer.Offset.X, value);
                }
                finally
                {
                    syncingOffset = false;
                }
            };

            var statusBar = new TextBlock
            {
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.Parse("#666666")),
                Margin = new Thickness(8, 2),
                VerticalAlignment = VerticalAlignment.Center,
            };
            view._statusBar = statusBar;
            view.UpdateStatusBar();
            var statusBarBorder = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#F5F5F5")),
                BorderBrush = new SolidColorBrush(Color.Parse("#E0E0E0")),
                BorderThickness = new Thickness(0, 1, 0, 0),
                MinHeight = 24,
                Child = statusBar,
            };

            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*"),
                RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            };
            Grid.SetRow(headerScrollViewer, 0);
            Grid.SetColumn(headerScrollViewer, 0);
            Grid.SetRow(rowsScrollViewer, 1);
            Grid.SetColumn(rowsScrollViewer, 0);
            Grid.SetRow(statusBarBorder, 2);
            Grid.SetColumn(statusBarBorder, 0);
            Grid.SetRow(verticalScrollBar, 0);
            Grid.SetRowSpan(verticalScrollBar, 2);
            Grid.SetColumn(verticalScrollBar, 0);
            grid.Children.Add(headerScrollViewer);
            grid.Children.Add(rowsScrollViewer);
            grid.Children.Add(statusBarBorder);
            grid.Children.Add(verticalScrollBar);

            return new Border
            {
                Background = view.Background,
                BorderBrush = view.BorderBrush,
                BorderThickness = view.BorderThickness,
                CornerRadius = view.CornerRadius,
                ClipToBounds = true,
                Child = grid,
            };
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
                    Width = 8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Cursor = new Cursor(StandardCursorType.SizeWestEast),
                    IsEnabled = header.Column?.CanUserEffectivelyResize ?? false,
                    Template = new FuncControlTemplate<Thumb>((_, _) => new Border
                    {
                        Width = 2,
                        Height = 14,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Background = new SolidColorBrush(Color.Parse("#999999")),
                        CornerRadius = new CornerRadius(1),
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
        theme.Setters.Add(new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0, 0, 0.5, 0.5)));
        theme.Setters.Add(new Setter(Layoutable.MinHeightProperty, 28d));
        return theme;
    }

    internal void RefreshHeader(TableViewColumn column)
    {
        if (column.Header is TableViewHeader header)
            header.RefreshState();
    }

    private sealed class TableViewRow : AvaloniaTableViewRow
    {
        private Border? _border;
        private bool _isPointerOver;

        public TableViewRow()
        {
            Template = new FuncControlTemplate<TableViewRow>((_, scope) =>
            {
                var cells = new TableViewCellsPresenter
                {
                    Name = "PART_CellsPresenter",
                };
                scope.Register("PART_CellsPresenter", cells);

                _border = new Border
                {
                    Background = Brushes.White,
                    BorderBrush = GridLineBrush,
                    BorderThickness = new Thickness(0, 0, 0, 0.5),
                    MinHeight = 28,
                    Child = cells,
                };
                RefreshBackground();
                return _border;
            });
        }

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
                : _isPointerOver ? RowHoverBrush : Brushes.White;
        }
    }
}
