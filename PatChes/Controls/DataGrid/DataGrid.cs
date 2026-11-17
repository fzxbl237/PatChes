using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using AtomLineEdit = AtomUI.Desktop.Controls.LineEdit;
using AtomButton = AtomUI.Desktop.Controls.Button;
using AtomIconButton = AtomUI.Desktop.Controls.IconButton;

using AtomEmpty = AtomUI.Desktop.Controls.Empty;
using AtomUI.Icons.AntDesign;
using Avalonia.Threading;
using PatChes.Controls.DataGrid.Searching;
using PatChes.Services;

namespace PatChes.Controls.DataGrid;

public enum DataGridGridLinesVisibility
{
    None,
    Horizontal,
    Vertical,
    Both
}

public enum DataGridSelectionUnit
{
    FullRow,
    Cell
}

public enum DataGridSelectionMode
{
    Single,
    Extended
}

public class DataGrid : TemplatedControl
{
    private bool _viewportUpdateScheduled;
    private bool _columnRefreshScheduled;
    private bool _horizontalOffsetUpdateScheduled;
    private double _pendingHorizontalOffset;
    private double _lastRealizedHorizontalOffset = double.NaN;
    private double _lastViewportWidth;
    private int? _realizedColumnSignature;
    private int _realizedFirstIndex = -1;
    private int _realizedLastIndex = -1;
    private DataGridScrollPanel? _scrollPanel;
    private DataGridColumnHeadersPresenter? _headersPresenter;
    private Border? _headerClipper;
    private Border? _tableBorder;
    private Grid? _tableGrid;
    private Border? _statusBarBorder;
    private ScrollBar? _vScrollBar;
    private ScrollBar? _hScrollBar;
    private bool _updatingScrollBars;
    private readonly List<DataGridRow> _realizedRows = new();
    private readonly List<DataGridRow> _rowPool = new();
    private readonly HashSet<object> _selectedItems = new(ReferenceEqualityComparer.Instance);
    private readonly ObservableCollection<object> _selectedItemsCollection = new();
    private readonly ReadOnlyObservableCollection<object> _selectedItemsView;
    private const int MaxRowPoolSize = 128;
    private DataGridRow? _currentRow;
    private DataGridCell? _currentCell;
    private int? _pendingCurrentCellRowIndex;
    private DataGridColumn? _pendingCurrentCellColumn;
    private bool _pendingCurrentCellHadFocus;
    private int _selectionAnchorIndex = -1;
    private readonly HashSet<DataGridCellPosition> _selectedCells = new();
    private DataGridCellPosition? _cellSelectionAnchor;
    private bool _isCellSelectionDragging;
    private bool _cellSelectionDidDrag;
    private bool _cellSelectionAppend;
    private Point _cellSelectionStartPoint;
    private IPointer? _cellSelectionPointer;
    private bool _isEditing;
    private bool _templateApplied;
    private double _verticalOffset;
    private double _horizontalOffset;
    private double _lastArrangeHeight;
    private bool _itemsDirty = true;
    private List<object>? _cachedItems;
    private TextBlock? _statusBar;

    private AtomEmpty? _emptyState;
    private AtomButton? _emptyClearButton;
    private DataGridRow? _draggedRow;
    private DataGridRow? _dragPreviewRow;
    private RowDragAnimation? _dragPreviewAnimation;
    private double? _dragPreviewVisualY;
    private double _dragPreviewTargetY;
    private Control? _rowDragFeedback;
    private Point _rowDragStartPosition;
    private Point _rowDragPosition;
    private bool _isRowDragging;
    private int _rowDropIndex = -1;
    private const double RowDragHandleWidth = 36;
    private static readonly TimeSpan RowDragAnimationDuration = TimeSpan.FromMilliseconds(360);
    private static readonly TimeSpan RowDragAnimationInterval = TimeSpan.FromMilliseconds(16);
    private readonly Dictionary<DataGridRow, RowDragAnimation> _rowDragAnimations = new();
    private DispatcherTimer? _rowDragAnimationTimer;

    private sealed class RowDragAnimation
    {
        public double StartOffset { get; init; }
        public double TargetOffset { get; init; }
        public DateTime StartTime { get; init; }
    }

    // Validation tracking
    private readonly HashSet<INotifyDataErrorInfo> _validationTrackedItems = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<INotifyDataErrorInfo> _validationItemsWithError = new(ReferenceEqualityComparer.Instance);
    private bool _isValid = true;

    // Search support
    private SearchModel? _searchModel;
    private DataGridSearchAdapter? _searchAdapter;
    private AtomLineEdit? _searchTextBox;
    private DispatcherTimer? _searchDebounceTimer;
    private string? _pendingSearchQuery;
    private const int SearchDebounceMilliseconds = 200;
    private TextBlock? _searchCountText;
    private Border? _searchBarBorder;
    private AtomLineEdit? _replaceFindTextBox;
    private AtomLineEdit? _replaceTextBox;
    private TextBlock? _replaceStatusText;
    private Window? _replaceDialog;
    private bool _replaceMode;
    private readonly List<ReplaceCellTarget> _replaceScope = new();
    private int _replaceCurrentIndex;
    private bool _usesExternalSearchModel;
    private sealed record ReplaceCellTarget(object Item, int ColumnIndex);
    private sealed record ReplaceMatch(ReplaceCellTarget Target, PropertyInfo Property, string Text);

    public static readonly StyledProperty<bool> IsSearchBarVisibleProperty =
        AvaloniaProperty.Register<DataGrid, bool>(nameof(IsSearchBarVisible), true);

    public static readonly StyledProperty<SearchHighlightMode> SearchHighlightModeProperty =
        AvaloniaProperty.Register<DataGrid, SearchHighlightMode>(nameof(SearchHighlightMode), SearchHighlightMode.Cell);
    public static readonly StyledProperty<SearchModel?> SearchModelProperty =
        AvaloniaProperty.Register<DataGrid, SearchModel?>(nameof(SearchModel));
    public static readonly StyledProperty<object?> SearchBarRightContentProperty =
        AvaloniaProperty.Register<DataGrid, object?>(nameof(SearchBarRightContent));

    public bool IsSearchBarVisible { get => GetValue(IsSearchBarVisibleProperty); set => SetValue(IsSearchBarVisibleProperty, value); }
    public SearchHighlightMode SearchHighlightMode { get => GetValue(SearchHighlightModeProperty); set => SetValue(SearchHighlightModeProperty, value); }
    public SearchModel? SearchModel { get => GetValue(SearchModelProperty); set => SetValue(SearchModelProperty, value); }
    public object? SearchBarRightContent { get => GetValue(SearchBarRightContentProperty); set => SetValue(SearchBarRightContentProperty, value); }

    public static readonly StyledProperty<string?> EmptyMessageProperty =
        AvaloniaProperty.Register<DataGrid, string?>(nameof(EmptyMessage));

    /// <summary>没有数据时显示的文案，为空时使用内置的“暂无数据”。</summary>
    public string? EmptyMessage { get => GetValue(EmptyMessageProperty); set => SetValue(EmptyMessageProperty, value); }

    public static readonly StyledProperty<IEnumerable?> ItemsSourceProperty =
        AvaloniaProperty.Register<DataGrid, IEnumerable?>(nameof(ItemsSource));
    public static readonly StyledProperty<object?> SelectedItemProperty =
        AvaloniaProperty.Register<DataGrid, object?>(nameof(SelectedItem));
    public static readonly StyledProperty<object?> ScrollIntoViewItemProperty =
        AvaloniaProperty.Register<DataGrid, object?>(nameof(ScrollIntoViewItem));
    public static readonly StyledProperty<bool> SelectScrollIntoViewItemProperty =
        AvaloniaProperty.Register<DataGrid, bool>(nameof(SelectScrollIntoViewItem));
    public static readonly StyledProperty<int> SelectedIndexProperty =
        AvaloniaProperty.Register<DataGrid, int>(nameof(SelectedIndex), -1);
    public static readonly StyledProperty<double> RowHeightProperty =
        AvaloniaProperty.Register<DataGrid, double>(nameof(RowHeight), 28);
    public static readonly StyledProperty<double> ColumnHeaderHeightProperty =
        AvaloniaProperty.Register<DataGrid, double>(nameof(ColumnHeaderHeight), 30);
    public static readonly StyledProperty<IBrush?> HeaderBackgroundProperty =
        AvaloniaProperty.Register<DataGrid, IBrush?>(nameof(HeaderBackground),
            new SolidColorBrush(Color.Parse("#fafafb")));
    public static readonly StyledProperty<IBrush?> RowBackgroundProperty =
        AvaloniaProperty.Register<DataGrid, IBrush?>(nameof(RowBackground),
            new SolidColorBrush(Colors.White));
    public static readonly StyledProperty<IBrush?> AlternatingRowBackgroundProperty =
        AvaloniaProperty.Register<DataGrid, IBrush?>(nameof(AlternatingRowBackground),
            new SolidColorBrush(Color.Parse("#F8F8F8")));
    public static readonly StyledProperty<IBrush?> RowHoverBackgroundProperty =
        AvaloniaProperty.Register<DataGrid, IBrush?>(nameof(RowHoverBackground),
            new SolidColorBrush(Color.Parse("#F5FAFF")));
    public static readonly StyledProperty<IBrush?> RowSelectedBackgroundProperty =
        AvaloniaProperty.Register<DataGrid, IBrush?>(nameof(RowSelectedBackground),
            new SolidColorBrush(Color.Parse("#D6EBFF")));
    public static readonly StyledProperty<int> LeftFrozenColumnCountProperty =
        AvaloniaProperty.Register<DataGrid, int>(nameof(LeftFrozenColumnCount), 0);
    public static readonly StyledProperty<int> RightFrozenColumnCountProperty =
        AvaloniaProperty.Register<DataGrid, int>(nameof(RightFrozenColumnCount), 0);
    public static readonly StyledProperty<bool> IsReadOnlyProperty =
        AvaloniaProperty.Register<DataGrid, bool>(nameof(IsReadOnly));
    public static readonly StyledProperty<DataGridGridLinesVisibility> GridLinesVisibilityProperty =
        AvaloniaProperty.Register<DataGrid, DataGridGridLinesVisibility>(nameof(GridLinesVisibility), DataGridGridLinesVisibility.Both);
    public static readonly StyledProperty<bool> CanUserReorderRowsProperty =
        AvaloniaProperty.Register<DataGrid, bool>(nameof(CanUserReorderRows));
    public static readonly StyledProperty<DataGridSelectionUnit> SelectionUnitProperty =
        AvaloniaProperty.Register<DataGrid, DataGridSelectionUnit>(nameof(SelectionUnit), DataGridSelectionUnit.FullRow);
    public static readonly StyledProperty<DataGridSelectionMode> SelectionModeProperty =
        AvaloniaProperty.Register<DataGrid, DataGridSelectionMode>(nameof(SelectionMode), DataGridSelectionMode.Single);
    public static readonly StyledProperty<IDataTemplate?> RowDragFeedbackTemplateProperty =
        AvaloniaProperty.Register<DataGrid, IDataTemplate?>(nameof(RowDragFeedbackTemplate));

    public IEnumerable? ItemsSource { get => GetValue(ItemsSourceProperty); set => SetValue(ItemsSourceProperty, value); }
    public object? SelectedItem { get => GetValue(SelectedItemProperty); set => SetValue(SelectedItemProperty, value); }
    public object? ScrollIntoViewItem { get => GetValue(ScrollIntoViewItemProperty); set => SetValue(ScrollIntoViewItemProperty, value); }
    public bool SelectScrollIntoViewItem { get => GetValue(SelectScrollIntoViewItemProperty); set => SetValue(SelectScrollIntoViewItemProperty, value); }
    public int SelectedIndex { get => GetValue(SelectedIndexProperty); set => SetValue(SelectedIndexProperty, value); }
    public double RowHeight { get => GetValue(RowHeightProperty); set => SetValue(RowHeightProperty, value); }
    public double ColumnHeaderHeight { get => GetValue(ColumnHeaderHeightProperty); set => SetValue(ColumnHeaderHeightProperty, value); }
    public IBrush? HeaderBackground { get => GetValue(HeaderBackgroundProperty); set => SetValue(HeaderBackgroundProperty, value); }
    public IBrush? RowBackground { get => GetValue(RowBackgroundProperty); set => SetValue(RowBackgroundProperty, value); }

    /// <summary>
    /// 单元格底下的行底色（行选中 / 悬停优先），供单元格在需要"露出行底色"时使用
    /// （编辑态圆角露出的四个角、选中格的背景）。返回的是可直接赋值给 Background 的笔刷：
    /// 只在源笔刷本身就是共享实例时才复制一份，避免改到 grid 级别的笔刷。
    /// </summary>
    internal IBrush GetRowSurfaceBrush(bool isRowSelected, bool isPointerOver)
    {
        if (isRowSelected)
        {
            var selected = RowSelectedBackground as SolidColorBrush ?? new SolidColorBrush(Color.Parse("#D6EBFF"));
            return new SolidColorBrush(selected.Color);
        }

        if (isPointerOver && RowHoverBackground is SolidColorBrush hover)
            return new SolidColorBrush(hover.Color);

        if (RowBackground is SolidColorBrush background)
            return new SolidColorBrush(background.Color);

        if (RowBackground != null)
            return RowBackground;

        return new SolidColorBrush(isPointerOver ? Colors.Transparent : Colors.White);
    }

    public IBrush? AlternatingRowBackground { get => GetValue(AlternatingRowBackgroundProperty); set => SetValue(AlternatingRowBackgroundProperty, value); }
    public IBrush? RowHoverBackground { get => GetValue(RowHoverBackgroundProperty); set => SetValue(RowHoverBackgroundProperty, value); }
    public IBrush? RowSelectedBackground { get => GetValue(RowSelectedBackgroundProperty); set => SetValue(RowSelectedBackgroundProperty, value); }
    public int LeftFrozenColumnCount { get => GetValue(LeftFrozenColumnCountProperty); set => SetValue(LeftFrozenColumnCountProperty, value); }
    public int RightFrozenColumnCount { get => GetValue(RightFrozenColumnCountProperty); set => SetValue(RightFrozenColumnCountProperty, value); }
    public bool IsReadOnly { get => GetValue(IsReadOnlyProperty); set => SetValue(IsReadOnlyProperty, value); }
    public DataGridGridLinesVisibility GridLinesVisibility { get => GetValue(GridLinesVisibilityProperty); set => SetValue(GridLinesVisibilityProperty, value); }
    public bool CanUserReorderRows { get => GetValue(CanUserReorderRowsProperty); set => SetValue(CanUserReorderRowsProperty, value); }
    public DataGridSelectionUnit SelectionUnit { get => GetValue(SelectionUnitProperty); set => SetValue(SelectionUnitProperty, value); }
    public DataGridSelectionMode SelectionMode { get => GetValue(SelectionModeProperty); set => SetValue(SelectionModeProperty, value); }
    public IDataTemplate? RowDragFeedbackTemplate { get => GetValue(RowDragFeedbackTemplateProperty); set => SetValue(RowDragFeedbackTemplateProperty, value); }

    public ObservableCollection<DataGridColumn> Columns { get; } = new();
    public IReadOnlyList<object> SelectedItems => _selectedItemsView;
    public IReadOnlyCollection<DataGridCellPosition> SelectedCells => _selectedCells;
    public DataGridRow? CurrentRow => _currentRow;
    internal DataGridRow? DragPreviewRow => _dragPreviewRow;
    public DataGridCell? CurrentCell => _currentCell;
    public bool IsEditing => _isEditing;
    internal double HorizontalOffset => _horizontalOffset;
    internal double VerticalOffset => _verticalOffset;
    internal DataGridColumnHeadersPresenter? HeadersPresenter => _headersPresenter;
    internal double RowDragHandleOffset => CanUserReorderRows ? RowDragHandleWidth : 0;

    internal double GetLeftFrozenWidth()
    {
        double w = 0;
        int stop = Math.Min(LeftFrozenColumnCount, Columns.Count);
        for (int i = 0; i < stop; i++)
            w += Columns[i].GetEffectiveWidth();
        return w;
    }

    internal double GetRightFrozenWidth()
    {
        double w = 0;
        int start = Math.Max(0, Columns.Count - RightFrozenColumnCount);
        for (int i = start; i < Columns.Count; i++)
            w += Columns[i].GetEffectiveWidth();
        return w;
    }

    internal bool IsColumnFrozen(int columnIndex)
    {
        return columnIndex < LeftFrozenColumnCount
            || columnIndex >= Columns.Count - RightFrozenColumnCount;
    }

    public static readonly RoutedEvent<DataGridPreparingCellForEditEventArgs> PreparingCellForEditEvent =
        RoutedEvent.Register<DataGrid, DataGridPreparingCellForEditEventArgs>(
            nameof(PreparingCellForEdit), RoutingStrategies.Bubble);

    public event EventHandler<DataGridColumnEventArgs>? ColumnHeaderClick;
    public event EventHandler? SelectionChanged;
    public event EventHandler? SelectedCellsChanged;
    public event EventHandler<DataGridPreparingCellForEditEventArgs> PreparingCellForEdit
    {
        add => AddHandler(PreparingCellForEditEvent, value);
        remove => RemoveHandler(PreparingCellForEditEvent, value);
    }
    public event EventHandler<DataGridCellEditEndingEventArgs>? CellEditEnding;
    public event EventHandler<DataGridRowReorderedEventArgs>? RowReordered;

    public bool IsValid
    {
        get => _isValid;
        internal set
        {
            _isValid = value;
            PseudoClasses.Set(":invalid", !value);
        }
    }

    protected override Type StyleKeyOverride => typeof(DataGrid);

    internal bool ShowsVerticalGridLines =>
        GridLinesVisibility is DataGridGridLinesVisibility.Vertical or DataGridGridLinesVisibility.Both;

    static DataGrid()
    {
        BorderThicknessProperty.OverrideDefaultValue<DataGrid>(new Thickness(0.5));
        CornerRadiusProperty.OverrideDefaultValue<DataGrid>(new CornerRadius(8));
        BorderBrushProperty.OverrideDefaultValue<DataGrid>(new SolidColorBrush(Color.Parse("#D0D0D0")));
    }

    public DataGrid()
    {
        _selectedItemsView = new ReadOnlyObservableCollection<object>(_selectedItemsCollection);
        Columns.CollectionChanged += OnColumnsChanged;
        AddHandler(InputElement.PointerPressedEvent, OnPointerPressedRouted, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(InputElement.KeyDownEvent, OnKeyDownRouted, RoutingStrategies.Tunnel, handledEventsToo: true);
        PointerMoved += OnCellSelectionPointerMoved;
        PointerReleased += OnCellSelectionPointerReleased;
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        EnsureDefaultVisualTree();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        RefreshRows();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_subscribedSource != null)
        {
            _subscribedSource.CollectionChanged -= OnItemsSourceCollectionChanged;
            _subscribedSource = null;
        }
        base.OnDetachedFromVisualTree(e);
    }

    private Border BuildSearchBar()
    {
        _usesExternalSearchModel = SearchModel != null;
        AttachSearchModel(SearchModel ?? new SearchModel
        {
            HighlightMode = SearchHighlightMode,
        });

        _searchTextBox = new AtomLineEdit
        {
            PlaceholderText = "搜索...",
            Width = 240,
            Margin = new Thickness(4),
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
            FontSize = 13,
            IsAllowClear = true,
            InnerLeftContent = new SearchOutlined(),
        };

        if (_usesExternalSearchModel)
        {
            _searchTextBox.Bind(TextBox.TextProperty, new Binding("Query")
            {
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged,
            });
        }
        _searchTextBox.TextChanged += OnSearchTextChanged;
        _searchTextBox.KeyDown += OnSearchKeyDown;

        var prevBtn = new AtomIconButton
        {
            Icon = new ArrowUpOutlined(),
            Width = 26,
            Height = 26,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            FontSize = 14,
            Margin = new Thickness(2, 0),
            Padding = new Thickness(0),
            MinWidth = 0,
        };
        prevBtn.Click += (_, _) => _searchModel?.MovePrevious();

        var nextBtn = new AtomIconButton
        {
            Icon = new ArrowDownOutlined(),
            Width = 26,
            Height = 26,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            FontSize = 14,
            Margin = new Thickness(2, 0),
            Padding = new Thickness(0),
            MinWidth = 0,
        };
        nextBtn.Click += (_, _) => _searchModel?.MoveNext();

        _searchCountText = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.Parse("#666666")),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };

        var searchControls = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        searchControls.Children.Add(_searchTextBox);
        searchControls.Children.Add(prevBtn);
        searchControls.Children.Add(nextBtn);
        searchControls.Children.Add(_searchCountText);

        var content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        content.Children.Add(searchControls);

        var rightContent = new ContentControl
        {
            Content = SearchBarRightContent,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        Grid.SetColumn(rightContent, 1);
        content.Children.Add(rightContent);

        return new Border
        {
            //Background = new SolidColorBrush(Color.Parse("#F5F5F5")),
            Background = new SolidColorBrush(Color.Parse("#FFFFFF")),
            BorderBrush = new SolidColorBrush(Color.Parse("#E0E0E0")),
            BorderThickness = new Thickness(0.5),
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(0, 8, 0, 6),
            Padding = new Thickness(4, 2),
            Child = content,
        };
    }

    private void AttachSearchModel(SearchModel searchModel)
    {
        if (ReferenceEquals(_searchModel, searchModel)) return;

        if (_searchModel != null)
        {
            _searchModel.ResultsChanged -= OnSearchResultsChanged;
            _searchModel.CurrentChanged -= OnSearchCurrentChanged;
        }
        _searchAdapter?.Dispose();

        _searchModel = searchModel;
        _searchAdapter = new DataGridSearchAdapter(_searchModel, this);
        _searchModel.ResultsChanged += OnSearchResultsChanged;
        _searchModel.CurrentChanged += OnSearchCurrentChanged;
    }

    private void UpdateSearchBarVisibility()
    {
        if (_searchBarBorder == null) return;
        _searchBarBorder.IsVisible = IsSearchBarVisible;
        if (!IsSearchBarVisible)
        {
            _searchModel?.Clear();
            _replaceMode = false;
            _replaceScope.Clear();
            _replaceCurrentIndex = 0;
        }
    }

    private void OpenFindBar(bool replaceMode)
    {
        IsSearchBarVisible = true;
        _searchTextBox?.Focus();
    }

    private async void OpenReplaceDialog()
    {
        if (_replaceDialog != null)
        {
            _replaceDialog.Activate();
            return;
        }

        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner == null)
            return;

        CommitEdit();
        _replaceMode = true;
        CaptureReplaceScope();

        _replaceFindTextBox = new AtomLineEdit
        {
            PlaceholderText = "查找内容",
            MinWidth = 280,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
        };
        _replaceTextBox = new AtomLineEdit
        {
            PlaceholderText = "替换为",
            MinWidth = 280,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            IsAllowClear = true,
        };
        _replaceStatusText = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.Parse("#666666")),
            Margin = new Thickness(0, 4, 0, 0),
        };

        _replaceFindTextBox.TextChanged += (_, _) => UpdateReplaceStatus();
        _replaceFindTextBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                ReplaceCurrentMatch();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                _replaceDialog?.Close();
                e.Handled = true;
            }
        };
        _replaceTextBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                ReplaceAllMatches();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                _replaceDialog?.Close();
                e.Handled = true;
            }
        };

        var replaceButton = new AtomButton { Content = "替换", MinWidth = 84 };
        replaceButton.Click += (_, _) => ReplaceCurrentMatch();
        var replaceAllButton = new AtomButton { Content = "全部替换", MinWidth = 84 };
        replaceAllButton.Click += (_, _) => ReplaceAllMatches();
        var closeButton = new AtomButton { Content = "关闭", MinWidth = 84 };
        closeButton.Click += (_, _) => _replaceDialog?.Close();

        var form = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"),
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            RowSpacing = 8,
            ColumnSpacing = 10,
            Margin = new Thickness(18),
        };
        AddReplaceDialogRow(form, 0, "查找：", _replaceFindTextBox);
        AddReplaceDialogRow(form, 1, "替换：", _replaceTextBox);
        Grid.SetRow(_replaceStatusText, 2);
        Grid.SetColumn(_replaceStatusText, 1);
        form.Children.Add(_replaceStatusText);

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Spacing = 8,
        };
        buttons.Children.Add(replaceButton);
        buttons.Children.Add(replaceAllButton);
        buttons.Children.Add(closeButton);
        Grid.SetRow(buttons, 3);
        Grid.SetColumn(buttons, 1);
        form.Children.Add(buttons);

        var dialog = new Window
        {
            Title = "查找和替换",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new Border
            {
                Background = new SolidColorBrush(Colors.White),
                Child = form,
            },
        };
        _replaceDialog = dialog;
        dialog.Closed += (_, _) =>
        {
            _replaceDialog = null;
            _replaceFindTextBox = null;
            _replaceTextBox = null;
            _replaceStatusText = null;
            _replaceMode = false;
            _replaceScope.Clear();
            _replaceCurrentIndex = 0;
        };
        dialog.Opened += (_, _) =>
        {
            _replaceFindTextBox?.Focus();
            UpdateReplaceStatus();
        };

        try
        {
            await dialog.ShowDialog(owner);
        }
        catch (InvalidOperationException)
        {
            dialog.Close();
        }
    }

    private static void AddReplaceDialogRow(Grid form, int row, string label, Control editor)
    {
        var labelControl = new TextBlock
        {
            Text = label,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        Grid.SetRow(labelControl, row);
        Grid.SetColumn(labelControl, 0);
        form.Children.Add(labelControl);
        Grid.SetRow(editor, row);
        Grid.SetColumn(editor, 1);
        form.Children.Add(editor);
    }

    private void CloseFindBar()
    {
        IsSearchBarVisible = false;
        if (_searchTextBox != null) _searchTextBox.Text = string.Empty;
        if (_replaceTextBox != null) _replaceTextBox.Text = string.Empty;
    }

    private void CaptureReplaceScope()
    {
        _replaceScope.Clear();
        _replaceCurrentIndex = 0;
        if (SelectionUnit != DataGridSelectionUnit.Cell || _selectedCells.Count == 0)
            return;

        var items = GetItemsList();
        foreach (var position in _selectedCells.OrderBy(p => p.RowIndex).ThenBy(p => p.ColumnIndex))
        {
            if (position.RowIndex < 0 || position.RowIndex >= items.Count ||
                position.ColumnIndex < 0 || position.ColumnIndex >= Columns.Count)
                continue;
            _replaceScope.Add(new ReplaceCellTarget(items[position.RowIndex], position.ColumnIndex));
        }
    }

    private List<ReplaceMatch> GetReplaceMatches()
    {
        var query = _replaceFindTextBox?.Text;
        if (string.IsNullOrEmpty(query) || _replaceScope.Count == 0)
            return new List<ReplaceMatch>();

        var result = new List<ReplaceMatch>();
        foreach (var target in _replaceScope)
        {
            if (target.ColumnIndex < 0 || target.ColumnIndex >= Columns.Count)
                continue;
            var column = Columns[target.ColumnIndex];
            if (column.IsReadOnly || column is not DataGridBoundColumn boundColumn ||
                string.IsNullOrWhiteSpace(boundColumn.BindingPath))
                continue;

            var property = target.Item.GetType().GetProperty(boundColumn.BindingPath);
            if (property?.CanRead != true || property.PropertyType == typeof(bool))
                continue;
            var text = property.GetValue(target.Item)?.ToString();
            if (string.IsNullOrEmpty(text))
                continue;
            if (text.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0)
                result.Add(new ReplaceMatch(target, property, text));
        }
        return result;
    }

    private void UpdateReplaceStatus()
    {
        if (!_replaceMode || _replaceStatusText == null)
            return;
        var matches = GetReplaceMatches();
        _replaceCurrentIndex = matches.Count == 0 ? 0 : Math.Clamp(_replaceCurrentIndex, 0, matches.Count - 1);
        _replaceStatusText.Text = matches.Count == 0 ? "0 个匹配" : $"{matches.Count} 个匹配";
    }

    private void ReplaceCurrentMatch()
    {
        if (!_replaceMode) return;
        CommitEdit();
        var matches = GetReplaceMatches();
        if (matches.Count == 0)
        {
            UpdateReplaceStatus();
            return;
        }

        var match = matches[Math.Clamp(_replaceCurrentIndex, 0, matches.Count - 1)];
        var query = _replaceFindTextBox?.Text ?? string.Empty;
        var replacement = _replaceTextBox?.Text ?? string.Empty;
        var index = match.Text.IndexOf(query, StringComparison.CurrentCultureIgnoreCase);
        if (index >= 0 && TrySetReplacementValue(match, index, query.Length, replacement))
        {
            RefreshReplacedCell(match.Target);
            _replaceCurrentIndex = (_replaceCurrentIndex + 1) % matches.Count;
            RefreshSearchResults();
        }
        UpdateReplaceStatus();
    }

    private void ReplaceAllMatches()
    {
        if (!_replaceMode) return;
        CommitEdit();
        var matches = GetReplaceMatches();
        if (matches.Count == 0)
        {
            UpdateReplaceStatus();
            return;
        }

        var query = _replaceFindTextBox?.Text ?? string.Empty;
        var replacement = _replaceTextBox?.Text ?? string.Empty;
        var replaced = 0;
        foreach (var match in matches)
        {
            var updated = ReplaceText(match.Text, query, replacement, out var count);
            if (count == 0 || !TrySetBoundValue(match.Target.Item, match.Property, updated))
                continue;
            replaced += count;
            RefreshReplacedCell(match.Target);
        }

        _replaceCurrentIndex = 0;
        RefreshSearchResults();
        if (_replaceStatusText != null)
            _replaceStatusText.Text = $"已替换 {replaced} 处";
    }

    private bool TrySetReplacementValue(ReplaceMatch match, int index, int length, string replacement)
    {
        var updated = match.Text.Remove(index, length).Insert(index, replacement);
        return TrySetBoundValue(match.Target.Item, match.Property, updated);
    }

    private static string ReplaceText(string text, string query, string replacement, out int count)
    {
        count = 0;
        if (string.IsNullOrEmpty(query)) return text;
        var builder = new System.Text.StringBuilder();
        var start = 0;
        while (start < text.Length)
        {
            var index = text.IndexOf(query, start, StringComparison.CurrentCultureIgnoreCase);
            if (index < 0) break;
            builder.Append(text, start, index - start);
            builder.Append(replacement);
            start = index + query.Length;
            count++;
        }
        if (count == 0) return text;
        builder.Append(text, start, text.Length - start);
        return builder.ToString();
    }

    private static bool TrySetBoundValue(object item, PropertyInfo property, string text)
    {
        if (property.CanWrite != true) return false;
        if (!TryConvertClipboardValue(text, property.PropertyType, out var converted))
            return false;
        if (Equals(property.GetValue(item), converted)) return false;
        property.SetValue(item, converted);
        return true;
    }

    private void RefreshReplacedCell(ReplaceCellTarget target)
    {
        var cell = _realizedRows
            .Where(row => ReferenceEquals(row.DataContext, target.Item))
            .SelectMany(row => row.Cells)
            .FirstOrDefault(candidate => Columns.IndexOf(candidate.Column!) == target.ColumnIndex);
        cell?.ResetDisplay();
    }

    private void RefreshSearchResults()
    {
        InvalidateItemsCache();
        UpdateViewport();
        _searchAdapter?.RefreshResults();
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_searchTextBox == null || _searchModel == null) return;

        var query = _searchTextBox.Text ?? string.Empty;
        if (_searchTextBox.InnerRightContent is Control clearButton)
            clearButton.IsVisible = !string.IsNullOrWhiteSpace(query);

        if (_usesExternalSearchModel) return;

        if (string.IsNullOrWhiteSpace(query))
        {
            _searchDebounceTimer?.Stop();
            _pendingSearchQuery = null;
            _searchModel.Clear();
            return;
        }

        // Debounce: keep typing without re-running the full grid scan on every keystroke.
        if (_searchDebounceTimer == null)
        {
            _searchDebounceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(SearchDebounceMilliseconds),
            };
            _searchDebounceTimer.Tick += (_, _) =>
            {
                _searchDebounceTimer.Stop();
                var pending = _pendingSearchQuery;
                _pendingSearchQuery = null;
                if (pending != null)
                    _searchModel.Apply(new[] { new SearchDescriptor(pending) });
            };
        }

        _pendingSearchQuery = query;
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (_searchModel == null) return;
        if (e.Key == Key.Enter)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                _searchModel.MovePrevious();
            else
                _searchModel.MoveNext();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseFindBar();
            e.Handled = true;
        }
    }

    private void OnSearchResultsChanged(object? sender, SearchResultsChangedEventArgs e)
    {
        if (_searchCountText == null || _searchModel == null) return;
        var count = _searchModel.Results.Select(result => result.RowIndex).Distinct().Count();
        _searchCountText.Text = count > 0 ? $"{count} 行结果" : "无结果";

        ClearRows();
        InvalidateItemsCache();
        RefreshRows();
        _scrollPanel?.InvalidateMeasure();
        _scrollPanel?.InvalidateArrange();
    }

    private void OnSearchCurrentChanged(object? sender, SearchCurrentChangedEventArgs e)
    {
        if (_searchModel?.CurrentResult == null) return;
        var result = _searchModel.CurrentResult;
        var items = GetItemsList();
        int filteredIndex = items.IndexOf(result.Item);
        if (filteredIndex >= 0)
        {
            EnsureRowVisible(filteredIndex);
            UpdateScrollBars();
            UpdateViewport();

            var row = _realizedRows.FirstOrDefault(realizedRow => realizedRow.Index == filteredIndex);
            var cell = row?.Cells.FirstOrDefault(candidate => Columns.IndexOf(candidate.Column!) == result.ColumnIndex);
            if (row != null && cell != null)
            {
                SetRowSelection(row, clearOthers: true);
                _selectionAnchorIndex = filteredIndex;
                SelectedIndex = filteredIndex;
                SelectedItem = row.DataContext;

                if (_currentCell != null && _currentCell != cell) _currentCell.IsSelected = false;
                ClearPendingCurrentCellRestore();
                cell.IsSelected = true;
                _currentCell = cell;
            }
        }

        foreach (var row in _realizedRows)
            row.RefreshSearchHighlights();
    }

    internal SearchHighlightMode EffectiveSearchHighlightMode => _searchModel?.HighlightMode ?? SearchHighlightMode.None;

    internal SearchResult? GetCellSearchResult(DataGridCell cell)
    {
        if (_searchModel == null || _searchModel.Results.Count == 0) return null;
        if (cell.Column == null || cell.DataItem == null) return null;

        var columnIndex = Columns.IndexOf(cell.Column);
        var result = _searchModel.CurrentResult;
        if (result != null && result.Item == cell.DataItem && result.ColumnIndex == columnIndex)
            return result;

        return null;
    }

    internal IReadOnlyList<SearchMatch>? GetCellSearchMatches(DataGridCell cell)
    {
        if (_searchModel == null || _searchModel.Results.Count == 0) return null;
        if (cell.Column == null || cell.DataItem == null) return null;

        var columnIndex = Columns.IndexOf(cell.Column);
        foreach (var result in _searchModel.Results)
        {
            if (result.Item == cell.DataItem && result.ColumnIndex == columnIndex && result.Matches.Count > 0)
                return result.Matches;
        }
        return null;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        EnsureDefaultVisualTree();
        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        EnsureDefaultVisualTree();
        _lastArrangeHeight = finalSize.Height;
        var r = base.ArrangeOverride(finalSize);
        UpdateStarColumnWidths(GetViewportWidth());
        UpdateViewport();
        UpdateScrollBars();
        return r;
    }

    private void EnsureDefaultVisualTree()
    {
        if (_templateApplied) return;

        _headersPresenter = new DataGridColumnHeadersPresenter { OwningGrid = this };
        _headerClipper = new Border
        {
            ClipToBounds = true,
            BorderBrush = new SolidColorBrush(Color.Parse("#E8E8E8")),
            BorderThickness = new Thickness(0, 0, 0, 0.5),
            Background = HeaderBackground,
            ZIndex = 10,
        };
        _headerClipper.Child = _headersPresenter;

        _scrollPanel = new DataGridScrollPanel
        {
            OwningGrid = this,
            ClipToBounds = true,
        };

        _vScrollBar = new ScrollBar
        {
            Orientation = Avalonia.Layout.Orientation.Vertical,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
        };
        _vScrollBar.ValueChanged += OnVScrollBarChanged;

        _hScrollBar = new ScrollBar
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
            Margin = new Thickness(4, 2, 4, 3),
        };
        _hScrollBar.ValueChanged += OnHScrollBarChanged;

        _tableGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"),
            ClipToBounds = true,
        };
        _tableGrid.SizeChanged += (_, _) => UpdateTableClip();

        Grid.SetRow(_headerClipper, 0);
        Grid.SetColumn(_headerClipper, 0);
        _tableGrid.Children.Add(_headerClipper);

        Grid.SetRow(_scrollPanel, 1);
        Grid.SetColumn(_scrollPanel, 0);
        _tableGrid.Children.Add(_scrollPanel);

        // 空状态与行区域同格，不随行的虚拟化和滚动偏移移动
        _emptyState = BuildEmptyState();
        Grid.SetRow(_emptyState, 1);
        Grid.SetColumn(_emptyState, 0);
        _tableGrid.Children.Add(_emptyState);

        Grid.SetRow(_vScrollBar, 1);
        Grid.SetColumn(_vScrollBar, 1);
        _tableGrid.Children.Add(_vScrollBar);

        Grid.SetRow(_hScrollBar, 2);
        Grid.SetColumn(_hScrollBar, 0);
        _tableGrid.Children.Add(_hScrollBar);

        _statusBar = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.Parse("#666666")),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        _statusBarBorder = new Border
        {
            Background = HeaderBackground ?? new SolidColorBrush(Color.Parse("#F0F0F0")),
            BorderBrush = new SolidColorBrush(Color.Parse("#E8E8E8")),
            BorderThickness = new Thickness(0, 0.5, 0, 0),
            Padding = new Thickness(12, 8),
            Child = _statusBar,
        };
        Grid.SetRow(_statusBarBorder, 3);
        Grid.SetColumn(_statusBarBorder, 0);
        Grid.SetColumnSpan(_statusBarBorder, 2);
        _tableGrid.Children.Add(_statusBarBorder);

        _tableBorder = new Border
        {
            Background = Background ?? Brushes.White,
            BorderBrush = BorderBrush,
            BorderThickness = BorderThickness,
            CornerRadius = CornerRadius,
            ClipToBounds = true,
            Child = _tableGrid,
        };

        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            ClipToBounds = true,
        };

        // Search bar
        _searchBarBorder = BuildSearchBar();
        Grid.SetRow(_searchBarBorder, 0);
        root.Children.Add(_searchBarBorder);
        UpdateSearchBarVisibility();

        Grid.SetRow(_tableBorder, 1);
        root.Children.Add(_tableBorder);

        ClipToBounds = true;
        LogicalChildren.Clear();
        VisualChildren.Clear();
        LogicalChildren.Add(root);
        VisualChildren.Add(root);

        _templateApplied = true;
        BuildHeaders();
        RefreshRows();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        double vpH = GetViewportHeight();
        double vpW = Bounds.Width;
        int itemCount = GetItemCount();
        double totalH = itemCount * RowHeight;
        double totalW = Columns.Sum(c => c.GetEffectiveWidth());
        double maxV = Math.Max(0, totalH - vpH);
        double maxH = Math.Max(0, totalW - vpW);

        if (e.Delta.Y != 0)
            _verticalOffset = Math.Clamp(_verticalOffset - e.Delta.Y * RowHeight * 3, 0, maxV);
        if (e.Delta.X != 0)
        {
            _horizontalOffset = Math.Clamp(_horizontalOffset - e.Delta.X * 30, 0, maxH);
            ScheduleRealizedRowColumnRefresh();
            SyncHorizontalOffset();
        }

        UpdateScrollBars();
        UpdateViewport();
        e.Handled = true;
    }

    private AtomEmpty BuildEmptyState()
    {
        _emptyClearButton = new AtomButton
        {
            Content = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new Avalonia.Controls.Shapes.Path
                    {
                        Data = Geometry.Parse(
                            "M12.531 3H3a1 1 0 0 0-.742 1.67l7.225 7.989A2 2 0 0 1 10 14v6a1 1 0 0 0 .553.895l2 1A1 1 0 0 0 14 21v-7a2 2 0 0 1 .517-1.341l.427-.473 M16.5 3.5l5 5 M21.5 3.5l-5 5"),
                        Stroke = new SolidColorBrush(Color.Parse("#666666")),
                        StrokeThickness = 1.75,
                        Stretch = Stretch.Uniform,
                        Width = 16,
                        Height = 16,
                        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                    },
                    new TextBlock
                    {
                        Text = "清除筛选",
                        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                    },
                },
            },
            FontSize = 12,
            Padding = new Thickness(10, 4),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            IsVisible = false,
        };
        Avalonia.Automation.AutomationProperties.SetName(_emptyClearButton, "清除筛选");
        _emptyClearButton.Click += (_, _) =>
        {
            _searchDebounceTimer?.Stop();
            _pendingSearchQuery = null;
            if (_searchTextBox != null) _searchTextBox.Text = string.Empty;
            _searchModel?.Clear();
            ClearAllFilters();
            Focus();
        };

        return new AtomEmpty
        {
            IsVisible = false,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Description = "暂无数据",
            Footer = _emptyClearButton,
        };
    }

    /// <summary>行数为零时显示空状态；筛选或搜索导致无结果时给出清除入口。</summary>
    private void UpdateEmptyState()
    {
        if (_emptyState == null) return;

        var empty = GetItemCount() == 0;
        PseudoClasses.Set(":empty", empty);
        _emptyState.IsVisible = empty;
        if (!empty) return;

        var filtering = Columns.Any(column => column.IsFiltered) || HasSearchDescriptors();
        _emptyState.Description = filtering ? "没有匹配的行" : EmptyMessage ?? "暂无数据";
        if (_emptyClearButton != null)
            _emptyClearButton.IsVisible = filtering;
    }

    private void UpdateStatusBar()
    {
        UpdateEmptyState();

        if (_statusBar == null) return;
        int total = GetTotalItemCount();
        int filtered = GetItemCount();
        _statusBar.Text = total == filtered
            ? $"{total} rows"
            : $"{filtered} rows (filtered from {total} rows)";
    }

    private int GetTotalItemCount()
    {
        if (ItemsSource == null) return 0;
        if (ItemsSource is ICollection collection) return collection.Count;
        if (ItemsSource is IReadOnlyCollection<object> readOnly) return readOnly.Count;
        return ItemsSource.Cast<object>().Count();
    }

    private double GetViewportHeight()
    {
        if (_scrollPanel != null && _scrollPanel.Bounds.Height > 1)
            return _scrollPanel.Bounds.Height;

        double vpH = _lastArrangeHeight > 0 ? _lastArrangeHeight : Bounds.Height;
        vpH -= ColumnHeaderHeight;
        if (_statusBar != null) vpH -= 26;
        if (_hScrollBar != null && _hScrollBar.IsVisible) vpH -= _hScrollBar.DesiredSize.Height;
        return Math.Max(0, vpH);
    }

    private double GetViewportWidth()
    {
        double vpW;
        if (_scrollPanel != null && _scrollPanel.Bounds.Width > 1)
        {
            vpW = _scrollPanel.Bounds.Width;
        }
        else
        {
            vpW = Bounds.Width;
            if (_vScrollBar != null && _vScrollBar.IsVisible)
                vpW -= _vScrollBar.DesiredSize.Width;
            if (double.IsNaN(vpW) || double.IsInfinity(vpW) || vpW < 0)
                vpW = 0;
        }

        if (vpW > 1)
            _lastViewportWidth = vpW;
        else if (_lastViewportWidth > 1)
            return _lastViewportWidth;

        return Math.Max(0, vpW);
    }

    private void SyncHorizontalOffset()
    {
        if (_headersPresenter != null)
        {
            _headersPresenter.HorizontalOffset = _horizontalOffset;
            _headersPresenter.InvalidateArrange();
        }
        foreach (var row in _realizedRows)
            row.InvalidateArrange();
        // 冻结列阴影的可见性是在 DataGridScrollPanel.ArrangeOverride 里按 HorizontalOffset 算的，
        // 所以这里必须让面板重新 arrange。否则拖水平滚动条回到最左边时，如果已实现的列集合没有变化
        // （有 overscan），RefreshRealizedRowColumnsIfNeeded 会直接返回，阴影就一直留在屏幕上。
        _scrollPanel?.InvalidateArrange();
    }

    private void OnVScrollBarChanged(object? sender, RoutedEventArgs e)
    {
        if (_updatingScrollBars) return;
        _verticalOffset = _vScrollBar!.Value;
        ScheduleViewportUpdate();
    }

    private void ScheduleViewportUpdate()
    {
        if (_viewportUpdateScheduled)
            return;

        _viewportUpdateScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _viewportUpdateScheduled = false;
            if (_templateApplied)
            {
                UpdateViewport();
            }
        }, DispatcherPriority.Render);
    }

    private void OnHScrollBarChanged(object? sender, RoutedEventArgs e)
    {
        if (_updatingScrollBars) return;
        ScheduleHorizontalOffsetUpdate(_hScrollBar!.Value);
    }

    private void ScheduleHorizontalOffsetUpdate(double offset)
    {
        _pendingHorizontalOffset = offset;
        if (_horizontalOffsetUpdateScheduled)
            return;

        _horizontalOffsetUpdateScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _horizontalOffsetUpdateScheduled = false;
            if (!_templateApplied)
                return;

            var nextOffset = _pendingHorizontalOffset;
            if (Math.Abs(_horizontalOffset - nextOffset) < 0.5)
                return;

            _horizontalOffset = nextOffset;
            SyncHorizontalOffset();
            RefreshRealizedRowColumnsIfNeeded();
            // 上面 offset 变化小于 0.5 就直接返回了，但"滚回最左边"往往只有零点几个像素的差值，
            // 于是阴影的可见性永远不会被重算。这里每次都按当前状态无条件写一遍。
            _scrollPanel?.UpdateFrozenShadowVisibility();
            _headersPresenter?.UpdateFrozenShadowVisibility();
        }, DispatcherPriority.Render);
    }

    private void UpdateScrollBars()
    {
        if (_vScrollBar == null || _hScrollBar == null) return;
        if (_lastArrangeHeight <= 0 && Bounds.Height <= 0) return;
        _updatingScrollBars = true;

        int itemCount = GetItemCount();
        double totalH = itemCount * RowHeight;
        double totalW = Columns.Sum(c => c.GetEffectiveWidth());

        // First pass: determine which scrollbars are needed
        double vpH = GetViewportHeight();
        double vpW = GetViewportWidth();
        bool vNeeded = totalH > vpH + 1;
        bool hNeeded = totalW > vpW + 1;

        // Show/hide scrollbars
        _vScrollBar.IsVisible = vNeeded;
        _hScrollBar.IsVisible = hNeeded;

        // Second pass: recalculate with actual scrollbar visibility
        if (vNeeded)
        {
            vpH = GetViewportHeight();
            _hScrollBar.IsVisible = totalW > vpW;
            hNeeded = _hScrollBar.IsVisible;
        }
        if (hNeeded)
        {
            vpH = GetViewportHeight();
        }

        if (vNeeded)
        {
            _vScrollBar.Minimum = 0;
            _vScrollBar.Maximum = Math.Max(0, totalH - vpH);
            _vScrollBar.ViewportSize = vpH;
            _vScrollBar.LargeChange = vpH;
            _vScrollBar.SmallChange = RowHeight;
            _verticalOffset = Math.Clamp(_verticalOffset, 0, _vScrollBar.Maximum);
            _vScrollBar.Value = _verticalOffset;
        }
        else
        {
            _verticalOffset = 0;
        }

        double finalVpW = vNeeded ? GetViewportWidth() : Bounds.Width;
        if (hNeeded)
        {
            _hScrollBar.Minimum = 0;
            _hScrollBar.Maximum = Math.Max(0, totalW - finalVpW);
            _hScrollBar.ViewportSize = finalVpW;
            _hScrollBar.LargeChange = finalVpW;
            _hScrollBar.SmallChange = 50;
            _horizontalOffset = Math.Clamp(_horizontalOffset, 0, _hScrollBar.Maximum);
            _hScrollBar.Value = _horizontalOffset;
        }
        else
        {
            _horizontalOffset = 0;
        }

        _updatingScrollBars = false;
    }

    private void UpdateStarColumnWidths(double viewportWidth)
    {
        var stars = Columns.Where(column => column.IsVisible && column.Width.IsStar).ToList();
        if (stars.Count == 0) return;

        double fixedWidth = Columns
            .Where(column => column.IsVisible && !column.Width.IsStar)
            .Sum(column => column.GetEffectiveWidth());
        double remainingWidth = Math.Max(0, viewportWidth - fixedWidth);
        var unresolved = new List<DataGridColumn>(stars);

        while (unresolved.Count > 0)
        {
            double totalWeight = unresolved.Sum(column => column.Width.Value);
            bool constrained = false;
            foreach (var column in unresolved.ToList())
            {
                double targetWidth = totalWeight > 0
                    ? remainingWidth * column.Width.Value / totalWeight
                    : 0;
                double constrainedWidth = Math.Clamp(targetWidth, column.GetLayoutMinWidth(), column.MaxWidth);
                if (Math.Abs(constrainedWidth - targetWidth) < 0.01) continue;

                column.SetActualWidth(constrainedWidth);
                remainingWidth = Math.Max(0, remainingWidth - constrainedWidth);
                unresolved.Remove(column);
                constrained = true;
            }

            if (constrained) continue;
            foreach (var column in unresolved)
            {
                double width = totalWeight > 0
                    ? remainingWidth * column.Width.Value / totalWeight
                    : 0;
                column.SetActualWidth(width);
            }
            break;
        }

        _headersPresenter?.InvalidateArrange();
        foreach (var row in _realizedRows)
            row.InvalidateArrange();
    }

    private void OnColumnsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _rowPool.Clear();
        for (int i = 0; i < Columns.Count; i++) { Columns[i].Index = i; Columns[i].DataGridOwner = this; }
        if (_templateApplied) { BuildHeaders(); RefreshRows(); }
    }

    private void BuildHeaders()
    {
        if (_headersPresenter == null) return;
        _headersPresenter.Children.Clear();
        if (CanUserReorderRows)
        {
            _headersPresenter.Children.Add(new Border
            {
                Width = RowDragHandleWidth,
                Height = ColumnHeaderHeight,
                Background = HeaderBackground ?? new SolidColorBrush(Color.Parse("#fafafb")),
                IsHitTestVisible = false,
            });
        }

        int leftFrozen = Math.Min(LeftFrozenColumnCount, Columns.Count);
        int rightFrozen = Math.Min(RightFrozenColumnCount, Columns.Count);
        int totalCount = Columns.Count;

        for (int ci = 0; ci < Columns.Count; ci++)
        {
            if (!Columns[ci].IsVisible) continue;
            if (ci >= leftFrozen && ci < totalCount - rightFrozen)
            {
                var header = new DataGridColumnHeader { OwningColumn = Columns[ci], Height = ColumnHeaderHeight };
                _headersPresenter.Children.Add(header);
            }
        }
        for (int ci = 0; ci < Columns.Count; ci++)
        {
            if (!Columns[ci].IsVisible) continue;
            if (ci < leftFrozen || ci >= totalCount - rightFrozen)
            {
                var header = new DataGridColumnHeader { OwningColumn = Columns[ci], Height = ColumnHeaderHeight };
                _headersPresenter.Children.Add(header);
            }
        }
        if (_headerClipper != null)
            _headerClipper.BorderThickness = new Thickness(0, 0, 0, 0.5);

        _headersPresenter.InvalidateMeasure();
        _headersPresenter.InvalidateArrange();
    }

    internal void OnColumnHeaderClick(DataGridColumn column)
    {
        ColumnHeaderClick?.Invoke(this, new DataGridColumnEventArgs(column));
    }

    internal void OnColumnWidthChanged(DataGridColumn column)
    {
        foreach (var row in _realizedRows)
        {
            foreach (var cell in row.Cells)
            {
                if (cell.Column != null)
                    cell.Width = cell.Column.GetEffectiveWidth();
            }
            row.InvalidateMeasure();
            row.InvalidateArrange();
        }

        _headersPresenter?.InvalidateMeasure();
        _headersPresenter?.InvalidateArrange();
        _scrollPanel?.InvalidateMeasure();
        _scrollPanel?.InvalidateArrange();
        UpdateScrollBars();
        UpdateViewport();
        ScheduleRealizedRowColumnRefresh();
    }

    internal void OnColumnVisibilityChanged(DataGridColumn column)
    {
        if (!_templateApplied) return;
        _rowPool.Clear();
        UpdateStarColumnWidths(GetViewportWidth());
        BuildHeaders();
        foreach (var row in _realizedRows)
        {
            row.UpdateCells();
            row.InvalidateMeasure();
            row.InvalidateArrange();
        }
        _headersPresenter?.InvalidateMeasure();
        _headersPresenter?.InvalidateArrange();
        _scrollPanel?.InvalidateMeasure();
        _scrollPanel?.InvalidateArrange();
        UpdateScrollBars();
        UpdateViewport();
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!_templateApplied) return;
            UpdateScrollBars();
            UpdateViewport();
            _scrollPanel?.InvalidateArrange();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    internal bool ShouldRealizeColumn(int columnIndex)
    {
        if (columnIndex < 0 || columnIndex >= Columns.Count || !Columns[columnIndex].IsVisible)
            return false;

        int leftFrozen = Math.Min(LeftFrozenColumnCount, Columns.Count);
        int rightFrozen = Math.Min(RightFrozenColumnCount, Columns.Count - leftFrozen);
        if (columnIndex < leftFrozen || columnIndex >= Columns.Count - rightFrozen)
            return true;

        double leftFrozenWidth = 0;
        for (var i = 0; i < leftFrozen; i++)
            leftFrozenWidth += Columns[i].GetEffectiveWidth();

        double rightFrozenWidth = 0;
        for (var i = Columns.Count - rightFrozen; i < Columns.Count; i++)
            rightFrozenWidth += Columns[i].GetEffectiveWidth();

        var viewportWidth = GetViewportWidth();
        if (viewportWidth <= leftFrozenWidth + rightFrozenWidth)
            return true;

        var viewportLeft = Math.Max(0, HorizontalOffset);
        var scrollableViewportWidth = viewportWidth - leftFrozenWidth - rightFrozenWidth;
        var viewportRight = viewportLeft + scrollableViewportWidth;
        var columnLeft = 0d;
        for (var i = leftFrozen; i < columnIndex; i++)
            columnLeft += Columns[i].GetEffectiveWidth();
        var columnRight = columnLeft + Columns[columnIndex].GetEffectiveWidth();

        // Keep one column of overscan on either side to avoid rebuilding on every pixel of scrolling.
        var overscan = Math.Max(Columns[columnIndex].GetEffectiveWidth(), 120);
        return columnRight >= viewportLeft - overscan && columnLeft <= viewportRight + overscan;
    }

    private int ComputeRealizedColumnSignature()
    {
        unchecked
        {
            var hash = 17;
            for (var i = 0; i < Columns.Count; i++)
            {
                if (ShouldRealizeColumn(i))
                    hash = hash * 31 + (i + 1);
            }
            return hash * 31 + Columns.Count;
        }
    }

    private void RefreshRealizedRowColumnsIfNeeded()
    {
        if (!_templateApplied)
            return;

        var signature = ComputeRealizedColumnSignature();
        if (_realizedColumnSignature == signature)
            return;

        _lastRealizedHorizontalOffset = HorizontalOffset;
        _realizedColumnSignature = signature;
        foreach (var row in _realizedRows)
            row.UpdateCells();
        _scrollPanel?.InvalidateMeasure();
        _scrollPanel?.InvalidateArrange();
    }

    private void ScheduleRealizedRowColumnRefresh()
    {
        if (_columnRefreshScheduled)
            return;

        _columnRefreshScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _columnRefreshScheduled = false;
            RefreshRealizedRowColumnsIfNeeded();
        }, DispatcherPriority.Render);
    }

    private void UpdateViewport()
    {
        var sourceCount = (ItemsSource as System.Collections.ICollection)?.Count ?? -1;
        var cachedCount = _cachedItems?.Count ?? -1;
        if (sourceCount != cachedCount || (_realizedRows.Count == 0 && sourceCount > 0 && _templateApplied))
        {
        }
        if (_scrollPanel == null || ItemsSource == null)
        {
            ClearRows();
            _realizedFirstIndex = -1;
            _realizedLastIndex = -1;
            ClearPendingCurrentCellRestore();
            return;
        }
        int itemCount = GetItemCount();
        if (itemCount <= 0)
        {
            ClearRows();
            _realizedFirstIndex = -1;
            _realizedLastIndex = -1;
            ClearPendingCurrentCellRestore();
            return;
        }
        double vpH = GetViewportHeight();
        if (vpH <= 0) vpH = 600;

        int first = Math.Max(0, (int)Math.Floor(_verticalOffset / RowHeight) - 2);
        int last = Math.Min(itemCount - 1, (int)Math.Ceiling((_verticalOffset + vpH) / RowHeight) + 2);
        var items = GetItemsList();
        if (first == _realizedFirstIndex && last == _realizedLastIndex)
        {
            foreach (var row in _realizedRows)
            {
                var item = row.Index < items.Count ? items[row.Index] : null;
                if (!ReferenceEquals(row.DataContext, item))
                {
                    UnsubscribeItemValidation(row.DataContext);
                    ReuseRow(row, row.Index, item);
                    SubscribeItemValidation(item);
                    RestoreRowValidationState(row);
                }
                var selected = IsItemSelected(item);
                if (row.IsSelected != selected)
                    row.IsSelected = selected;
            }
            _scrollPanel.InvalidateArrange();
            _scrollPanel.UpdateFrozenShadowVisibility();
            _headersPresenter?.UpdateFrozenShadowVisibility();
            if (SelectionUnit == DataGridSelectionUnit.Cell)
                ApplyCellSelectionVisuals();
            RestorePendingCurrentCell();
            return;
        }

        var realizedByIndex = new Dictionary<int, DataGridRow>(_realizedRows.Count);
        foreach (var row in _realizedRows)
            realizedByIndex[row.Index] = row;
        for (var index = _realizedRows.Count - 1; index >= 0; index--)
        {
            var row = _realizedRows[index];
            if (row.Index >= first && row.Index <= last)
                continue;

            UnsubscribeItemValidation(row.DataContext);
            _realizedRows.RemoveAt(index);
            ReturnRowToPool(row);
        }

        for (int i = first; i <= last; i++)
        {
            if (realizedByIndex.TryGetValue(i, out var existing) && _realizedRows.Contains(existing))
            {
                var item = i < items.Count ? items[i] : null;
                if (!ReferenceEquals(existing.DataContext, item))
                {
                    UnsubscribeItemValidation(existing.DataContext);
                    ReuseRow(existing, i, item);
                    SubscribeItemValidation(item);
                    RestoreRowValidationState(existing);
                }
                var selected = IsItemSelected(item);
                if (existing.IsSelected != selected)
                    existing.IsSelected = selected;
                continue;
            }

            var row = ReuseOrCreateRow(i, items);
            _realizedRows.Add(row);
            realizedByIndex[i] = row;
            if (!_scrollPanel.Children.Contains(row))
                _scrollPanel.Children.Add(row);
        }

        _realizedFirstIndex = first;
        _realizedLastIndex = last;
        _scrollPanel.InvalidateArrange();
        if (SelectionUnit == DataGridSelectionUnit.Cell)
            ApplyCellSelectionVisuals();
        RestorePendingCurrentCell();
    }

    private DataGridRow ReuseOrCreateRow(int index, IList items)
    {
        object? item = index < items.Count ? items[index] : null;

        DataGridRow row;
        if (_rowPool.Count > 0)
        {
            row = _rowPool[^1];
            _rowPool.RemoveAt(_rowPool.Count - 1);
            row.IsVisible = true;
            ReuseRow(row, index, item);
            row.UpdateCells();
            if (!_scrollPanel!.Children.Contains(row))
                _scrollPanel.Children.Add(row);
        }
        else
        {
            row = new DataGridRow { Height = RowHeight, OwningGrid = this };
            row.PointerPressed += OnRowPointerPressed;
            ReuseRow(row, index, item);
            row.UpdateCells();
        }

        bool sel = IsItemSelected(item);
        row.IsSelected = sel;
        if (sel && index == SelectedIndex) _currentRow = row;
        SubscribeItemValidation(item);
        RestoreRowValidationState(row);
        return row;
    }

    private void ReuseRow(DataGridRow row, int index, object? item)
    {
        row.Index = index;
        row.DataContext = item;
        foreach (var cell in row.Cells)
        {
            cell.DataItem = item;
            if (cell.Column != null)
            {
                cell.Width = cell.Column.GetEffectiveWidth();
                if (!cell.TryReuseDisplay())
                {
                    cell.ResetDisplay();
                }
            }
        }
    }

    private void ReturnRowToPool(DataGridRow row)
    {
        var currentCellInRow = row.Cells.Any(cell => ReferenceEquals(cell, _currentCell));
        foreach (var cell in row.Cells)
        {
            if (cell.IsEditing)
                cell.CancelEdit();
        }

        if (currentCellInRow)
            _isEditing = false;

        if (currentCellInRow && _currentCell?.Column is { } column)
        {
            _pendingCurrentCellRowIndex = row.Index;
            _pendingCurrentCellColumn = column;
            _pendingCurrentCellHadFocus = _currentCell.IsFocused;
            _currentCell.IsSelected = false;
            _currentCell = null;
        }

        row.Index = -1;
        row.IsVisible = false;
        if (_rowPool.Count >= MaxRowPoolSize)
        {
            _scrollPanel?.Children.Remove(row);
            return;
        }

        _rowPool.Add(row);
    }

    private void RestorePendingCurrentCell()
    {
        if (_pendingCurrentCellRowIndex is not { } rowIndex || _pendingCurrentCellColumn is not { } column)
            return;

        var row = _realizedRows.FirstOrDefault(candidate => candidate.Index == rowIndex);
        var cell = row?.Cells.FirstOrDefault(candidate => ReferenceEquals(candidate.Column, column));
        if (cell == null)
            return;

        var restoreFocus = _pendingCurrentCellHadFocus;
        ClearPendingCurrentCellRestore();
        cell.IsSelected = true;
        _currentCell = cell;
        if (restoreFocus)
            cell.Focus();
    }

    private void ClearPendingCurrentCellRestore()
    {
        _pendingCurrentCellRowIndex = null;
        _pendingCurrentCellColumn = null;
        _pendingCurrentCellHadFocus = false;
    }

    private void ClearRows()
    {
        foreach (var row in _realizedRows)
        {
            UnsubscribeItemValidation(row.DataContext);
            ReturnRowToPool(row);
        }

        if (_scrollPanel != null)
        {
            // Remove only realized rows, keeping the frozen-column shadows intact.
            for (int i = _scrollPanel.Children.Count - 1; i >= 0; i--)
            {
                if (_scrollPanel.Children[i] is DataGridRow)
                    _scrollPanel.Children.RemoveAt(i);
            }
        }
        _realizedRows.Clear();
        _realizedFirstIndex = -1;
        _realizedLastIndex = -1;
        _realizedColumnSignature = null;
        _lastRealizedHorizontalOffset = double.NaN;
    }

    private void InvalidateItemsCache()
    {
        _itemsDirty = true;
        _cachedItems = null;
    }

    private IList GetItemsList()
    {
        if (_itemsDirty)
        {
            if (ItemsSource == null) { _cachedItems = new List<object>(); }
            else
            {
                var source = ItemsSource.Cast<object>();
                foreach (var col in Columns.Where(c => c.IsFiltered))
                    source = source.Where(item => col.PassesFilter(item));
                if (_searchModel is { Results.Count: > 0 })
                {
                    var matched = new HashSet<object>(_searchModel.Results.Select(r => r.Item));
                    source = source.Where(item => matched.Contains(item));
                }
                _cachedItems = source.ToList();
            }
            _itemsDirty = false;
        }
        return _cachedItems!;
    }

    internal IEnumerable<object> GetFilterContextItems(DataGridColumn currentColumn)
    {
        if (ItemsSource == null) return Array.Empty<object>();

        IEnumerable<object> source = ItemsSource.Cast<object>();
        foreach (var column in Columns.Where(column => column != currentColumn && column.IsFiltered))
            source = source.Where(column.PassesFilter);

        if (_searchModel is { Results.Count: > 0 })
        {
            var matched = new HashSet<object>(_searchModel.Results.Select(result => result.Item));
            source = source.Where(matched.Contains);
        }

        return source;
    }

    internal int GetItemCount() => GetItemsList().Count;

    internal void OnFilterChanged(DataGridColumn column) => RefreshAfterFilterChange();

    internal void ClearAllFilters()
    {
        var any = false;
        foreach (var column in Columns)
        {
            if (column is not { IsFiltered: true }) continue;
            column.ResetFilterSilent();
            any = true;
        }

        if (any)
            RefreshAfterFilterChange();
    }

    private void RefreshAfterFilterChange()
    {
        if (_isEditing && _currentCell != null)
        {
            var editingCell = _currentCell;
            CommitEdit();
            if (editingCell.IsEditing)
            {
                editingCell.CancelEdit();
                _isEditing = false;
            }
        }

        ResetScrollOffsets();
        SelectedIndex = -1;
        _selectionAnchorIndex = -1;
        _currentRow = null;
        ClearPendingCurrentCellRestore();
        _currentCell = null;
        ClearSelectedCells();
        ClearRows();
        InvalidateItemsCache();
        UpdateStatusBar();
        UpdateScrollBars();
        UpdateViewport();
        SyncHeaderFilterIcons();
    }

    /// <summary>
    /// 筛选结果变化时把横纵向偏移一起归零，并让已实现的行按新的列实现状态重建单元格。
    /// 不能只把 HorizontalOffset 置零：行和表头只在 offset 差值超过半个像素时才会收到对应的
    /// 重排，而带动画地拖滚动条回到 0 产生的正是这种零点几像素的差值，于是行会停在上一轮的
    /// 偏移上。列实现签名一起失效，取消筛选后的第一帧就能重建出正确的列集合。
    /// </summary>
    private void ResetScrollOffsets()
    {
        _verticalOffset = 0;
        _horizontalOffset = 0;
        _pendingHorizontalOffset = 0;
        _realizedColumnSignature = null;
        _lastRealizedHorizontalOffset = double.NaN;
        if (_hScrollBar != null)
            _hScrollBar.Value = 0;
        if (_vScrollBar != null)
            _vScrollBar.Value = 0;
        SyncHorizontalOffset();
    }

    private void SyncHeaderFilterIcons()
    {
        if (_headersPresenter == null) return;
        foreach (var child in _headersPresenter.Children)
        {
            if (child is not DataGridColumnHeader header) continue;
            header.SyncFilterIcon();
            header.InvalidateArrange();
        }
    }

    private void OnRowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not DataGridRow row)
            return;

        var cell = HitTestCell(row, e.GetPosition(row).X);
        HandlePointerSelection(row, cell, e);
    }

    private void HandlePointerSelection(DataGridRow row, DataGridCell? cell, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        var modifiers = e.KeyModifiers;
        var isShift = modifiers.HasFlag(KeyModifiers.Shift);
        var isCtrl = modifiers.HasFlag(KeyModifiers.Control);
        var isCheckBox = cell?.Column is DataGridCheckBoxColumn;

        if (_isEditing && cell != null && cell != _currentCell)
            CommitEdit();

        if (SelectionUnit == DataGridSelectionUnit.Cell && cell != null && !isCheckBox)
        {
            HandleCellSelection(cell, e);
            e.Handled = true;
            return;
        }

        if (SelectionUnit == DataGridSelectionUnit.FullRow && !isCheckBox)
            return;

        if (isShift)
        {
            if (_selectionAnchorIndex < 0)
                _selectionAnchorIndex = _currentRow?.Index ?? row.Index;
            SelectRange(_selectionAnchorIndex, row.Index);
        }
        else if (isCtrl)
        {
            SetRowSelection(row, clearOthers: false, selected: !IsItemSelected(row.DataContext));
            _selectionAnchorIndex = row.Index;
        }
        else
        {
            SetRowSelection(row, clearOthers: true, selected: true);
            _selectionAnchorIndex = row.Index;
        }

        row.IsSelected = IsItemSelected(row.DataContext);
        _currentRow = row;
        SelectedIndex = row.Index;
        SelectedItem = row.DataContext;

        if (cell != null)
        {
            if (_currentCell != null && _currentCell != cell)
                _currentCell.IsSelected = false;
            ClearPendingCurrentCellRestore();
            cell.IsSelected = true;
            _currentCell = cell;
        }

        SelectionChanged?.Invoke(this, EventArgs.Empty);

        if (SelectionUnit == DataGridSelectionUnit.Cell && cell != null)
            HandleCellSelection(cell, e);

        e.Handled = true;
    }

    private void HandleCellSelection(DataGridCell cell, PointerPressedEventArgs e)
    {
        var rowIndex = cell.OwningRow!.Index;
        var columnIndex = Columns.IndexOf(cell.Column!);
        if (rowIndex < 0 || columnIndex < 0)
            return;

        var position = new DataGridCellPosition(rowIndex, columnIndex);
        var modifiers = e.KeyModifiers;
        var isCtrl = modifiers.HasFlag(KeyModifiers.Control);
        var isShift = modifiers.HasFlag(KeyModifiers.Shift);
        var anchor = _cellSelectionAnchor ?? position;

        if (isShift)
        {
            ApplyCellSelectionRange(anchor, position, append: isCtrl);
        }
        else if (isCtrl)
        {
            ToggleCellSelection(position);
            _cellSelectionAnchor = position;
        }
        else
        {
            ApplyCellSelectionRange(position, position, append: false);
            _cellSelectionAnchor = position;
        }

        _currentRow = cell.OwningRow;
        SelectedIndex = rowIndex;
        SelectedItem = cell.DataItem;
        ClearPendingCurrentCellRestore();
        if (_currentCell != null && _currentCell != cell)
            _currentCell.IsSelected = false;
        _currentCell = cell;
        cell.IsSelected = true;
        var focused = cell.Focus();
        _isCellSelectionDragging = true;
        _cellSelectionDidDrag = false;
        _cellSelectionAppend = isCtrl;
        _cellSelectionStartPoint = e.GetPosition(this);
        _cellSelectionPointer = e.Pointer;
    }

    internal bool TryBeginRowDrag(DataGridRow row, PointerPressedEventArgs e)
    {
        if (!CanUserReorderRows
            || IsReadOnly
            || _isEditing
            || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || Columns.Any(column => column.IsFiltered)
            || (_searchModel?.Results.Count ?? 0) != 0)
        {
            return false;
        }

        _draggedRow = row;
        _rowDragStartPosition = e.GetPosition(this);
        _rowDragPosition = _rowDragStartPosition;
        _rowDropIndex = row.Index;
        return true;
    }

    internal void UpdateRowDrag(DataGridRow row, PointerEventArgs e)
    {
        if (_draggedRow == null || !ReferenceEquals(row, _draggedRow))
            return;

        var position = e.GetPosition(this);
        _rowDragPosition = position;
        if (!_isRowDragging)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
                || Math.Abs(position.Y - _rowDragStartPosition.Y) < 4)
                return;

            _isRowDragging = true;
            _draggedRow.Opacity = 0;
            _draggedRow.ZIndex = 0;
            CreateDragPreview();
        }

        UpdateDragLayout(position);
        e.Handled = true;
    }

    internal void CompleteRowDrag(DataGridRow row, PointerReleasedEventArgs e)
    {
        if (_draggedRow == null || !ReferenceEquals(row, _draggedRow))
            return;

        if (_isRowDragging)
        {
            CompleteRowDrag();
            e.Handled = true;
        }

        ResetRowDrag(e.Pointer);
    }

    internal void CancelRowDrag(DataGridRow row, IPointer pointer)
    {
        if (_draggedRow != null && ReferenceEquals(row, _draggedRow))
            ResetRowDrag(pointer);
    }

    private void CreateDragPreview()
    {
        if (_scrollPanel == null || _draggedRow == null || _dragPreviewRow != null)
            return;

        _dragPreviewRow = new DataGridRow
        {
            Index = _draggedRow.Index,
            DataContext = _draggedRow.DataContext,
            Height = RowHeight,
            OwningGrid = this,
            IsHitTestVisible = false,
            ZIndex = 35,
            Opacity = 0.98
        };
        _dragPreviewRow.UpdateCells();
        _dragPreviewRow.SetDragVisualState(true);
        _scrollPanel.Children.Add(_dragPreviewRow);
        CreateRowDragFeedback();
    }

    private void CreateRowDragFeedback()
    {
        if (_scrollPanel == null || _draggedRow == null || RowDragFeedbackTemplate == null || _rowDragFeedback != null)
            return;

        var content = RowDragFeedbackTemplate.Build(_draggedRow.DataContext) as Control;
        if (content == null)
            return;

        content.DataContext = _draggedRow.DataContext;
        content.IsHitTestVisible = false;
        content.ZIndex = 60;
        content.Opacity = 0.98;
        _rowDragFeedback = content;
        _scrollPanel.Children.Add(content);
        content.Measure(new Size(Math.Min(420, Math.Max(0, _scrollPanel.Bounds.Width)), 120));
    }

    private void UpdateDragLayout(Point position)
    {
        UpdateRowDropIndex(position);
        _scrollPanel?.InvalidateArrange();
    }

    private void ApplyDragRowOffsets()
    {
        if (!_isRowDragging || _draggedRow == null)
            return;

        var sourceIndex = _draggedRow.Index;
        var targetIndex = _rowDropIndex;
        foreach (var row in _realizedRows)
        {
            if (row == _draggedRow || row == _dragPreviewRow)
                continue;

            var targetOffset = 0d;
            if (sourceIndex < targetIndex && row.Index > sourceIndex && row.Index <= targetIndex)
                targetOffset = -RowHeight;
            else if (sourceIndex > targetIndex && row.Index >= targetIndex && row.Index < sourceIndex)
                targetOffset = RowHeight;

            AnimateRowDragOffset(row, targetOffset);
        }
    }

    private void AnimateRowDragOffset(DataGridRow row, double targetOffset)
    {
        var now = DateTime.UtcNow;
        var currentOffset = GetCurrentRowDragOffset(row, now);
        if (Math.Abs(currentOffset - targetOffset) < 0.01)
            return;

        _rowDragAnimations[row] = new RowDragAnimation
        {
            StartOffset = currentOffset,
            TargetOffset = targetOffset,
            StartTime = now
        };
        EnsureRowDragAnimationTimer();
    }

    private double GetCurrentRowDragOffset(DataGridRow row, DateTime now)
    {
        if (!_rowDragAnimations.TryGetValue(row, out var animation))
            return row.RenderTransform is TranslateTransform transform ? transform.Y : 0;

        var progress = Math.Clamp(
            (now - animation.StartTime).TotalMilliseconds / RowDragAnimationDuration.TotalMilliseconds,
            0,
            1);
        var easedProgress = 1 - Math.Pow(1 - progress, 3);
        return animation.StartOffset + (animation.TargetOffset - animation.StartOffset) * easedProgress;
    }

    private void EnsureRowDragAnimationTimer()
    {
        _rowDragAnimationTimer ??= new DispatcherTimer
        {
            Interval = RowDragAnimationInterval
        };
        if (!_rowDragAnimationTimer.IsEnabled)
        {
            _rowDragAnimationTimer.Tick += OnRowDragAnimationTick;
            _rowDragAnimationTimer.Start();
        }
    }

    private void OnRowDragAnimationTick(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        foreach (var pair in _rowDragAnimations.ToArray())
        {
            var row = pair.Key;
            var animation = pair.Value;
            var progress = Math.Clamp(
                (now - animation.StartTime).TotalMilliseconds / RowDragAnimationDuration.TotalMilliseconds,
                0,
                1);
            var easedProgress = 1 - Math.Pow(1 - progress, 3);
            var offset = animation.StartOffset + (animation.TargetOffset - animation.StartOffset) * easedProgress;

            if (Math.Abs(offset) < 0.01 && animation.TargetOffset == 0 && progress >= 1)
                row.RenderTransform = null;
            else
                row.RenderTransform = new TranslateTransform(0, offset);

            if (progress >= 1)
                _rowDragAnimations.Remove(row);
        }

        if (_dragPreviewAnimation != null && _dragPreviewRow != null)
        {
            var animation = _dragPreviewAnimation;
            var progress = Math.Clamp(
                (now - animation.StartTime).TotalMilliseconds / RowDragAnimationDuration.TotalMilliseconds,
                0,
                1);
            var easedProgress = 1 - Math.Pow(1 - progress, 3);
            _dragPreviewVisualY = animation.StartOffset +
                (animation.TargetOffset - animation.StartOffset) * easedProgress;
            SetDragPreviewVisualOffset();

            if (progress >= 1)
            {
                _dragPreviewVisualY = animation.TargetOffset;
                _dragPreviewAnimation = null;
                SetDragPreviewVisualOffset();
            }
        }

        if (_rowDragAnimations.Count == 0 && _dragPreviewAnimation == null && _rowDragAnimationTimer != null)
        {
            _rowDragAnimationTimer.Stop();
            _rowDragAnimationTimer.Tick -= OnRowDragAnimationTick;
        }
    }

    internal void ArrangeDragPreview(DataGridScrollPanel panel, Size finalSize, double verticalOffset)
    {
        if (_dragPreviewRow == null || _rowDropIndex < 0)
            return;

        var targetY = _rowDropIndex * RowHeight - verticalOffset;
        var now = DateTime.UtcNow;
        var currentY = GetCurrentDragPreviewY(now, targetY);
        if (_dragPreviewVisualY == null)
        {
            _dragPreviewVisualY = targetY;
        }
        else if (_dragPreviewAnimation == null || Math.Abs(_dragPreviewAnimation.TargetOffset - targetY) > 0.01)
        {
            _dragPreviewAnimation = new RowDragAnimation
            {
                StartOffset = currentY,
                TargetOffset = targetY,
                StartTime = now
            };
            EnsureRowDragAnimationTimer();
        }

        _dragPreviewTargetY = targetY;
        _dragPreviewVisualY = GetCurrentDragPreviewY(now, targetY);
        _dragPreviewRow.Arrange(new Rect(0, targetY, finalSize.Width, RowHeight));
        SetDragPreviewVisualOffset();
    }

    private double GetCurrentDragPreviewY(DateTime now, double fallbackTargetY)
    {
        if (_dragPreviewAnimation == null)
            return _dragPreviewVisualY ?? fallbackTargetY;

        var progress = Math.Clamp(
            (now - _dragPreviewAnimation.StartTime).TotalMilliseconds / RowDragAnimationDuration.TotalMilliseconds,
            0,
            1);
        var easedProgress = 1 - Math.Pow(1 - progress, 3);
        return _dragPreviewAnimation.StartOffset +
            (_dragPreviewAnimation.TargetOffset - _dragPreviewAnimation.StartOffset) * easedProgress;
    }

    private void SetDragPreviewVisualOffset()
    {
        if (_dragPreviewRow == null || _dragPreviewVisualY == null)
            return;

        var offset = _dragPreviewVisualY.Value - _dragPreviewTargetY;
        _dragPreviewRow.RenderTransform = Math.Abs(offset) < 0.01
            ? null
            : new TranslateTransform(0, offset);
    }

    internal void ArrangeRowDragFeedback(DataGridScrollPanel panel, Size finalSize)
    {
        if (_rowDragFeedback == null || !_isRowDragging)
            return;

        var panelOrigin = panel.TranslatePoint(default, this);
        if (panelOrigin == null)
            return;

        var pointer = _rowDragPosition - panelOrigin.Value;
        var desired = _rowDragFeedback.DesiredSize;
        var x = Math.Clamp(pointer.X + 18, 0, Math.Max(0, finalSize.Width - desired.Width));
        var y = pointer.Y - desired.Height - 10;
        if (y < 4)
            y = Math.Min(finalSize.Height - desired.Height - 4, pointer.Y + 10);
        y = Math.Clamp(y, 4, Math.Max(4, finalSize.Height - desired.Height - 4));
        _rowDragFeedback.Arrange(new Rect(x, y, desired.Width, desired.Height));
    }

    private void UpdateRowDropIndex(Point position)
    {
        if (_scrollPanel == null || _draggedRow == null)
            return;

        var itemCount = GetItemCount();
        if (itemCount == 0)
            return;

        var panelPosition = position - _scrollPanel.TranslatePoint(default, this)!.Value;
        _rowDropIndex = Math.Clamp(
            (int)Math.Floor((panelPosition.Y + _verticalOffset) / RowHeight),
            0,
            itemCount - 1);

        ApplyDragRowOffsets();
        _scrollPanel.InvalidateArrange();
    }

    private void CompleteRowDrag()
    {
        if (_draggedRow == null || _rowDropIndex < 0)
            return;

        var oldIndex = _draggedRow.Index;
        var newIndex = _rowDropIndex;
        if (newIndex == oldIndex)
            return;

        var item = _draggedRow.DataContext;
        var moved = false;
        if (ItemsSource is IList sourceList && !sourceList.IsReadOnly && !sourceList.IsFixedSize
            && oldIndex >= 0 && oldIndex < sourceList.Count)
        {
            sourceList.RemoveAt(oldIndex);
            sourceList.Insert(newIndex, item);
            moved = true;
        }

        RowReordered?.Invoke(this, new DataGridRowReorderedEventArgs(item, oldIndex, newIndex, moved));
        if (moved)
        {
            InvalidateItemsCache();
            UpdateViewport();
        }
    }

    private void ResetRowDrag(IPointer pointer)
    {
        _rowDragAnimationTimer?.Stop();
        if (_rowDragAnimationTimer != null)
            _rowDragAnimationTimer.Tick -= OnRowDragAnimationTick;
        _rowDragAnimations.Clear();
        _dragPreviewAnimation = null;
        _dragPreviewVisualY = null;
        _dragPreviewTargetY = 0;

        foreach (var row in _realizedRows)
            row.RenderTransform = null;

        if (_dragPreviewRow != null)
        {
            _dragPreviewRow.RenderTransform = null;
            _dragPreviewRow.SetDragVisualState(false);
            _scrollPanel?.Children.Remove(_dragPreviewRow);
            _dragPreviewRow = null;
        }

        if (_rowDragFeedback != null)
        {
            _scrollPanel?.Children.Remove(_rowDragFeedback);
            _rowDragFeedback = null;
        }

        if (_draggedRow != null)
        {
            _draggedRow.Opacity = 1;
            _draggedRow.ZIndex = 0;
            pointer.Capture(null);
        }

        _draggedRow = null;
        _isRowDragging = false;
        _rowDragPosition = default;
        _rowDropIndex = -1;
    }

    internal bool? GetCheckBoxColumnState(DataGridCheckBoxColumn column)
    {
        var items = GetItemsList();
        if (items.Count == 0)
            return false;

        var selectedCount = items.Cast<object>().Count(item => _selectedItems.Contains(item));
        return selectedCount == 0 ? false : selectedCount == items.Count ? true : null;
    }

    internal void SetCheckBoxColumnValues(DataGridCheckBoxColumn column, bool isChecked)
    {
        var items = GetItemsList().Cast<object>().ToList();
        if (isChecked)
        {
            foreach (var item in items)
                _selectedItems.Add(item);
        }
        else
        {
            foreach (var item in items)
                _selectedItems.Remove(item);
        }

        SyncSelectedItemsCollection();
        RefreshRealizedRowSelection();
        RefreshCheckBoxColumnHeaders(column);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshCheckBoxColumnHeaders(DataGridCheckBoxColumn column)
    {
        if (_headersPresenter == null)
            return;

        foreach (var header in _headersPresenter.Children.OfType<DataGridColumnHeader>())
        {
            if (ReferenceEquals(header.OwningColumn, column))
                header.SyncCheckBoxState();
        }
    }

    private void RefreshAllCheckBoxColumnHeaders()
    {
        if (_headersPresenter == null)
            return;

        foreach (var header in _headersPresenter.Children.OfType<DataGridColumnHeader>())
        {
            if (header.OwningColumn is DataGridCheckBoxColumn)
                header.SyncCheckBoxState();
        }
    }

    internal bool IsItemSelected(object? item)
    {
        return item != null && _selectedItems.Contains(item);
    }

    private void SyncSelectedItemsCollection()
    {
        for (var index = _selectedItemsCollection.Count - 1; index >= 0; index--)
        {
            if (!_selectedItems.Contains(_selectedItemsCollection[index]))
                _selectedItemsCollection.RemoveAt(index);
        }

        foreach (var item in ItemsSource?.Cast<object>() ?? Enumerable.Empty<object>())
        {
            if (_selectedItems.Contains(item) && !_selectedItemsCollection.Contains(item))
                _selectedItemsCollection.Add(item);
        }
    }

    private void PruneSelectedItems()
    {
        var sourceItems = ItemsSource?.Cast<object>().ToHashSet(ReferenceEqualityComparer.Instance)
            ?? new HashSet<object>(ReferenceEqualityComparer.Instance);
        _selectedItems.RemoveWhere(item => !sourceItems.Contains(item));
        SyncSelectedItemsCollection();
    }

    private void RefreshRealizedRowSelection()
    {
        foreach (var realizedRow in _realizedRows)
        {
            realizedRow.IsSelected = IsItemSelected(realizedRow.DataContext);
            foreach (var cell in realizedRow.Cells)
                cell.RefreshCheckBoxState();
        }
    }

    private void SetRowSelection(DataGridRow row, bool clearOthers, bool selected = true)
    {
        if (clearOthers)
            _selectedItems.Clear();

        if (row.DataContext != null)
        {
            if (selected)
                _selectedItems.Add(row.DataContext);
            else
                _selectedItems.Remove(row.DataContext);
        }

        SyncSelectedItemsCollection();
        RefreshRealizedRowSelection();
        RefreshAllCheckBoxColumnHeaders();
    }

    private void SelectItem(object item)
    {
        _selectedItems.Clear();
        _selectedItems.Add(item);
        SyncSelectedItemsCollection();
        RefreshRealizedRowSelection();
        RefreshAllCheckBoxColumnHeaders();
        SelectedItem = item;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SelectRange(int firstIndex, int lastIndex)
    {
        var items = GetItemsList();
        if (items.Count == 0) return;
        int start = Math.Clamp(Math.Min(firstIndex, lastIndex), 0, items.Count - 1);
        int end = Math.Clamp(Math.Max(firstIndex, lastIndex), 0, items.Count - 1);

        _selectedItems.Clear();
        for (int i = start; i <= end; i++)
            _selectedItems.Add(items[i]);

        SyncSelectedItemsCollection();
        RefreshRealizedRowSelection();
        RefreshAllCheckBoxColumnHeaders();
    }

    private DataGridCell? HitTestCell(DataGridRow row, double x)
    {
        foreach (var cell in row.Cells)
        {
            var bounds = cell.Bounds;
            if (x >= bounds.X && x < bounds.X + bounds.Width)
                return cell;
        }
        return null;
    }

    public void OnCellPressed(DataGridCell cell, PointerPressedEventArgs e)
    {
        if (cell.OwningRow == null || !e.GetCurrentPoint(cell).Properties.IsLeftButtonPressed)
            return;

        HandlePointerSelection(cell.OwningRow, cell, e);
    }

    private void OnCellSelectionPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isCellSelectionDragging || !ReferenceEquals(e.Pointer, _cellSelectionPointer))
            return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        var point = e.GetPosition(this);
        if (Math.Abs(point.X - _cellSelectionStartPoint.X) < 3 &&
            Math.Abs(point.Y - _cellSelectionStartPoint.Y) < 3)
            return;

        _cellSelectionDidDrag = true;
        e.Pointer.Capture(this);
        var target = FindCellAtPoint(point);
        if (target?.OwningRow == null)
            return;

        var targetPosition = new DataGridCellPosition(
            target.OwningRow.Index,
            Columns.IndexOf(target.Column!));
        if (targetPosition.RowIndex < 0 || targetPosition.ColumnIndex < 0)
            return;

        ApplyCellSelectionRange(_cellSelectionAnchor ?? targetPosition, targetPosition, append: _cellSelectionAppend);
        _currentRow = target.OwningRow;
        SelectedIndex = targetPosition.RowIndex;
        SelectedItem = target.DataItem;
        _currentCell = target;
        target.IsSelected = true;
        e.Handled = true;
    }

    private void OnCellSelectionPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isCellSelectionDragging || !ReferenceEquals(e.Pointer, _cellSelectionPointer))
            return;

        var target = FindCellAtPoint(e.GetPosition(this));
        if (_cellSelectionDidDrag && target?.OwningRow != null)
        {
            var targetPosition = new DataGridCellPosition(
                target.OwningRow.Index,
                Columns.IndexOf(target.Column!));
            if (targetPosition.RowIndex >= 0 && targetPosition.ColumnIndex >= 0)
                ApplyCellSelectionRange(_cellSelectionAnchor ?? targetPosition, targetPosition, append: false);
        }

        var didDrag = _cellSelectionDidDrag;
        e.Pointer.Capture(null);
        _cellSelectionPointer = null;
        _cellSelectionAppend = false;
        _isCellSelectionDragging = false;
        _cellSelectionDidDrag = false;
        if (didDrag)
            e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (ReferenceEquals(e.Pointer, _cellSelectionPointer))
        {
            _cellSelectionPointer = null;
            _cellSelectionAppend = false;
            _isCellSelectionDragging = false;
            _cellSelectionDidDrag = false;
        }
    }

    private bool IsScrollBarEvent(object? source)
    {
        var visual = source as Visual;
        while (visual != null && !ReferenceEquals(visual, this))
        {
            if (visual is ScrollBar)
                return true;
            visual = visual.GetVisualParent();
        }

        return false;
    }

    private bool IsScrollPanelEvent(object? source)
    {
        var visual = source as Visual;
        while (visual != null && !ReferenceEquals(visual, this))
        {
            if (ReferenceEquals(visual, _scrollPanel))
                return true;
            visual = visual.GetVisualParent();
        }

        return false;
    }

    private DataGridCell? FindCellFromEventSource(object? source)
    {
        var visual = source as Visual;
        while (visual != null && !ReferenceEquals(visual, this))
        {
            if (visual is DataGridCell cell)
                return cell;
            visual = visual.GetVisualParent();
        }

        return null;
    }

    private DataGridCell? FindCellAtPoint(Point point)
    {
        foreach (var row in _realizedRows)
        {
            var rowOrigin = row.TranslatePoint(default, this);
            if (rowOrigin is not { } rowPoint ||
                point.Y < rowPoint.Y || point.Y >= rowPoint.Y + row.Bounds.Height)
                continue;

            foreach (var cell in row.Cells)
            {
                var cellOrigin = cell.TranslatePoint(default, this);
                if (cellOrigin is not { } cellPoint)
                    continue;
                if (point.X >= cellPoint.X && point.X < cellPoint.X + cell.Bounds.Width)
                    return cell;
            }
        }
        return null;
    }

    private DataGridRow? FindRowFromEventSource(object? source)
    {
        var visual = source as Visual;
        while (visual != null && !ReferenceEquals(visual, this))
        {
            if (visual is DataGridRow row)
                return row;
            visual = visual.GetVisualParent();
        }

        return null;
    }

    private DataGridRow? FindRowAtPoint(Point point)
    {
        foreach (var row in _realizedRows)
        {
            var rowOrigin = row.TranslatePoint(default, this);
            if (rowOrigin is { } rowPoint &&
                point.Y >= rowPoint.Y && point.Y < rowPoint.Y + row.Bounds.Height)
                return row;
        }

        return null;
    }

    public void SelectCells(DataGridCellPosition anchor, DataGridCellPosition target, bool append = false)
    {
        ApplyCellSelectionRange(anchor, target, append);
        _cellSelectionAnchor = anchor;
    }

    public void ClearSelectedCells()
    {
        if (_selectedCells.Count == 0)
            return;
        _selectedCells.Clear();
        ApplyCellSelectionVisuals();
        SelectedCellsChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task CopySelectedCellsAsync()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        var clipboard = topLevel?.Clipboard;
        if (clipboard == null)
        {
            return;
        }
        if (_selectedCells.Count == 0)
        {
            return;
        }

        var minRow = _selectedCells.Min(position => position.RowIndex);
        var maxRow = _selectedCells.Max(position => position.RowIndex);
        var minColumn = _selectedCells.Min(position => position.ColumnIndex);
        var maxColumn = _selectedCells.Max(position => position.ColumnIndex);
        var items = GetItemsList();
        var lines = new List<string>(maxRow - minRow + 1);

        for (var rowIndex = minRow; rowIndex <= maxRow; rowIndex++)
        {
            var values = new List<string>(maxColumn - minColumn + 1);
            for (var columnIndex = minColumn; columnIndex <= maxColumn; columnIndex++)
            {
                var position = new DataGridCellPosition(rowIndex, columnIndex);
                if (!_selectedCells.Contains(position) || rowIndex < 0 || rowIndex >= items.Count ||
                    columnIndex < 0 || columnIndex >= Columns.Count)
                {
                    values.Add(string.Empty);
                    continue;
                }

                values.Add(GetCellClipboardText(items[rowIndex], Columns[columnIndex]));
            }
            lines.Add(string.Join("\t", values));
        }

        var clipboardText = string.Join(Environment.NewLine, lines);
        await clipboard.SetTextAsync(clipboardText);
    }

    private async Task PasteSelectedCellsAsync()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        var clipboard = topLevel?.Clipboard;
        if (clipboard == null)
        {
            return;
        }
        if (IsReadOnly)
        {
            return;
        }

        var text = await clipboard.TryGetTextAsync();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var start = GetClipboardStartPosition();
        if (start == null)
        {
            return;
        }

        var normalizedText = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (normalizedText.EndsWith('\n'))
            normalizedText = normalizedText[..^1];
        var sourceRows = normalizedText
            .Split('\n')
            .Select(row => row.Split('\t'))
            .ToArray();
        var sourceColumnCount = sourceRows.Max(row => row.Length);
        var fillSelection = _selectedCells.Count > 1;
        var targetRowCount = fillSelection
            ? _selectedCells.Max(position => position.RowIndex) - start.Value.RowIndex + 1
            : sourceRows.Length;
        var targetColumnCount = fillSelection
            ? _selectedCells.Max(position => position.ColumnIndex) - start.Value.ColumnIndex + 1
            : sourceColumnCount;
        var items = GetItemsList();
        var changedPositions = new List<DataGridCellPosition>();

        for (var rowOffset = 0; rowOffset < targetRowCount; rowOffset++)
        {
            var sourceValues = sourceRows[rowOffset % sourceRows.Length];
            for (var columnOffset = 0; columnOffset < targetColumnCount; columnOffset++)
            {
                var rowIndex = start.Value.RowIndex + rowOffset;
                var columnIndex = start.Value.ColumnIndex + columnOffset;
                var position = new DataGridCellPosition(rowIndex, columnIndex);
                if (fillSelection && !_selectedCells.Contains(position))
                {
                    continue;
                }
                if (rowIndex < 0 || rowIndex >= items.Count || columnIndex < 0 || columnIndex >= Columns.Count)
                {
                    continue;
                }

                var item = items[rowIndex];
                var column = Columns[columnIndex];
                if (item == null || column.IsReadOnly ||
                    column is not DataGridBoundColumn boundColumn ||
                    string.IsNullOrWhiteSpace(boundColumn.BindingPath))
                {
                    continue;
                }

                var property = item.GetType().GetProperty(boundColumn.BindingPath);
                var sourceColumnIndex = columnOffset % sourceColumnCount;
                var clipboardValue = sourceColumnIndex < sourceValues.Length
                    ? sourceValues[sourceColumnIndex]
                    : string.Empty;
                if (property?.CanWrite != true)
                {
                    continue;
                }
                if (!TryConvertClipboardValue(clipboardValue, property.PropertyType, out var convertedValue))
                {
                    continue;
                }

                if (Equals(property.GetValue(item), convertedValue))
                {
                    continue;
                }

                property.SetValue(item, convertedValue);
                changedPositions.Add(position);
            }
        }
        foreach (var position in changedPositions)
        {
            var cell = _realizedRows
                .Where(row => row.Index == position.RowIndex)
                .SelectMany(row => row.Cells)
                .FirstOrDefault(cell => Columns.IndexOf(cell.Column!) == position.ColumnIndex);
            cell?.ResetDisplay();
        }
    }

    private DataGridCellPosition? GetClipboardStartPosition()
    {
        if (_selectedCells.Count > 0)
        {
            return new DataGridCellPosition(
                _selectedCells.Min(position => position.RowIndex),
                _selectedCells.Min(position => position.ColumnIndex));
        }

        if (_currentCell?.OwningRow != null && _currentCell.Column != null)
        {
            var columnIndex = Columns.IndexOf(_currentCell.Column);
            if (_currentCell.OwningRow.Index >= 0 && columnIndex >= 0)
                return new DataGridCellPosition(_currentCell.OwningRow.Index, columnIndex);
        }

        return null;
    }

    private static string GetCellClipboardText(object? item, DataGridColumn column)
    {
        if (item == null || column is not DataGridBoundColumn boundColumn ||
            string.IsNullOrWhiteSpace(boundColumn.BindingPath))
            return string.Empty;

        return item.GetType().GetProperty(boundColumn.BindingPath)?.GetValue(item)?.ToString() ?? string.Empty;
    }

    private static bool TryConvertClipboardValue(string text, Type targetType, out object? convertedValue)
    {
        convertedValue = null;
        var valueType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (valueType == typeof(string))
        {
            convertedValue = text;
            return true;
        }

        if (string.IsNullOrWhiteSpace(text))
            return !targetType.IsValueType || Nullable.GetUnderlyingType(targetType) != null;

        if (valueType.IsEnum)
            return Enum.TryParse(valueType, text, ignoreCase: true, out convertedValue);

        try
        {
            convertedValue = Convert.ChangeType(text, valueType, CultureInfo.CurrentCulture);
            return convertedValue != null;
        }
        catch (InvalidCastException)
        {
            return false;
        }
        catch (FormatException)
        {
            return false;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    private void ToggleCellSelection(DataGridCellPosition position)
    {
        var next = new HashSet<DataGridCellPosition>(_selectedCells);
        if (!next.Add(position))
            next.Remove(position);
        ReplaceCellSelection(next);
    }

    private void ApplyCellSelectionRange(DataGridCellPosition anchor, DataGridCellPosition target, bool append)
    {
        var minRow = Math.Min(anchor.RowIndex, target.RowIndex);
        var maxRow = Math.Max(anchor.RowIndex, target.RowIndex);
        var minColumn = Math.Min(anchor.ColumnIndex, target.ColumnIndex);
        var maxColumn = Math.Max(anchor.ColumnIndex, target.ColumnIndex);
        var next = append
            ? new HashSet<DataGridCellPosition>(_selectedCells)
            : new HashSet<DataGridCellPosition>();

        for (var row = minRow; row <= maxRow; row++)
        {
            for (var column = minColumn; column <= maxColumn; column++)
                next.Add(new DataGridCellPosition(row, column));
        }
        ReplaceCellSelection(next);
    }

    private void ReplaceCellSelection(HashSet<DataGridCellPosition> next)
    {
        if (_selectedCells.SetEquals(next))
            return;
        _selectedCells.Clear();
        _selectedCells.UnionWith(next);
        ApplyCellSelectionVisuals();
        SelectedCellsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyCellSelectionVisuals()
    {
        foreach (var row in _realizedRows)
        {
            foreach (var cell in row.Cells)
            {
                var position = new DataGridCellPosition(row.Index, Columns.IndexOf(cell.Column!));
                cell.IsSelected = SelectionUnit == DataGridSelectionUnit.Cell && _selectedCells.Contains(position);
            }
        }

        // Recalculate every selected cell after all neighboring selection states are current.
        foreach (var row in _realizedRows)
        {
            foreach (var cell in row.Cells)
                cell.UpdateBg();
        }
    }

    internal Thickness GetCellSelectionBorderThickness(DataGridCell cell)
    {
        if (SelectionUnit != DataGridSelectionUnit.Cell || cell.OwningRow == null || cell.Column == null)
            return new Thickness(0.5);

        var rowIndex = cell.OwningRow.Index;
        var columnIndex = Columns.IndexOf(cell.Column);
        if (!_selectedCells.Contains(new DataGridCellPosition(rowIndex, columnIndex)))
            return new Thickness(0.5);

        bool hasSelectedLeft = columnIndex > 0 &&
            _selectedCells.Contains(new DataGridCellPosition(rowIndex, columnIndex - 1));
        bool hasSelectedTop = rowIndex > 0 &&
            _selectedCells.Contains(new DataGridCellPosition(rowIndex - 1, columnIndex));
        bool hasSelectedRight = columnIndex + 1 < Columns.Count &&
            _selectedCells.Contains(new DataGridCellPosition(rowIndex, columnIndex + 1));
        bool hasSelectedBottom =
            _selectedCells.Contains(new DataGridCellPosition(rowIndex + 1, columnIndex));

        return new Thickness(
            hasSelectedLeft ? 0 : 0.5,
            hasSelectedTop ? 0 : 0.5,
            hasSelectedRight ? 0 : 0.5,
            hasSelectedBottom ? 0 : 0.5);
    }

    public void BeginEdit(DataGridCell cell)
    {
        if (cell.Column?.IsReadOnly == true || cell.DataItem == null || _isEditing)
        {
            return;
        }

        _isEditing = true;
        ClearPendingCurrentCellRestore();
        _currentCell = cell;
        cell.BeginEdit();
        if (cell.Column != null && cell.OwningRow != null && cell.ContentControl != null)
        {
            RaiseEvent(new DataGridPreparingCellForEditEventArgs(
                cell.Column,
                cell.OwningRow,
                new RoutedEventArgs(),
                cell.ContentControl)
            {
                RoutedEvent = PreparingCellForEditEvent,
                Source = this
            });
        }
    }

    public void CommitEdit()
    {
        if (!_isEditing || _currentCell == null) return;
        var cell = _currentCell;
        var args = new DataGridCellEditEndingEventArgs(cell, cell.Column, DataGridEditAction.Commit);
        CellEditEnding?.Invoke(this, args);
        if (args.Cancel) return;
        _isEditing = false;
        var value = cell.CommitEdit();
        CommitCellValue(cell, value);
        if (SelectionUnit == DataGridSelectionUnit.Cell)
            SetCurrentCell(cell);
        else
            cell.IsSelected = false;

    }

    internal void OnComboBoxDropDownClosed()
    {
        if (_isEditing)
            CommitEdit();
    }

    private static void CommitCellValue(DataGridCell cell, object? value)
    {
        if (cell.DataItem == null || cell.Column is not DataGridBoundColumn boundColumn
            || string.IsNullOrWhiteSpace(boundColumn.BindingPath))
            return;

        var property = cell.DataItem.GetType().GetProperty(boundColumn.BindingPath);
        if (property?.CanWrite != true)
            return;

        var targetType = property.PropertyType;
        var convertedValue = ConvertCellValue(value, targetType);
        if (convertedValue == null && targetType.IsValueType && Nullable.GetUnderlyingType(targetType) == null)
            return;
        if (value != null && convertedValue == null)
            return;

        var currentValue = property.GetValue(cell.DataItem);
        if (Equals(currentValue, convertedValue) ||
            targetType == typeof(string) &&
            string.IsNullOrEmpty(currentValue as string) &&
            string.IsNullOrEmpty(convertedValue as string))
        {
            return;
        }

        property.SetValue(cell.DataItem, convertedValue);
    }

    private void ClearSelectedCellValues()
    {
        var items = GetItemsList();
        foreach (var position in _selectedCells)
        {
            if (position.RowIndex < 0 || position.RowIndex >= items.Count ||
                position.ColumnIndex < 0 || position.ColumnIndex >= Columns.Count)
                continue;

            var item = items[position.RowIndex];
            var column = Columns[position.ColumnIndex];
            if (item == null || column.IsReadOnly || column is not DataGridBoundColumn boundColumn ||
                string.IsNullOrWhiteSpace(boundColumn.BindingPath))
                continue;

            var property = item.GetType().GetProperty(boundColumn.BindingPath);
            if (property?.CanWrite != true)
                continue;

            var clearedValue = GetClearedCellValue(property.PropertyType);
            if (Equals(property.GetValue(item), clearedValue))
                continue;

            property.SetValue(item, clearedValue);

            var realizedCell = _realizedRows
                .Where(row => row.Index == position.RowIndex)
                .SelectMany(row => row.Cells)
                .FirstOrDefault(cell => Columns.IndexOf(cell.Column!) == position.ColumnIndex);
            realizedCell?.ResetDisplay();
        }
    }

    private static object? GetClearedCellValue(Type targetType)
    {
        if (targetType == typeof(string))
            return string.Empty;
        if (!targetType.IsValueType || Nullable.GetUnderlyingType(targetType) != null)
            return null;
        return Activator.CreateInstance(targetType);
    }

    private static object? ConvertCellValue(object? value, Type targetType)
    {
        if (value == null)
            return null;

        var valueType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (valueType.IsInstanceOfType(value))
            return value;

        try
        {
            return Convert.ChangeType(value, valueType);
        }
        catch (InvalidCastException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    public void CancelEdit()
    {
        if (!_isEditing || _currentCell == null) return;
        var args = new DataGridCellEditEndingEventArgs(_currentCell, _currentCell.Column, DataGridEditAction.Cancel);
        CellEditEnding?.Invoke(this, args);
        _currentCell.CancelEdit();
        _isEditing = false;
    }

    private void OnKeyDownRouted(object? sender, KeyEventArgs e)
    {
        var source = e.Source as Control;
        var cell = FindCellFromEventSource(e.Source);
        var inScrollPanel = IsScrollPanelEvent(e.Source);

        if (e.Handled || SelectionUnit != DataGridSelectionUnit.Cell || cell == null && !inScrollPanel)
        {
            return;
        }

        var isControl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (!isControl)
            return;

        if (e.Key == Key.C)
        {
            if (_selectedCells.Count == 0)
            {
                return;
            }
            CommitEdit();
            _ = CopySelectedCellsAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.V)
        {
            CommitEdit();
            _ = PasteSelectedCellsAsync();
            e.Handled = true;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled)
            return;
        if (_isEditing)
        {
            if (_currentCell?.Column is DataGridPopupColumn)
                return;

            if (e.Key == Key.Escape) { CancelEdit(); e.Handled = true; }
            else if (e.Key == Key.Enter) { CommitEdit(); Navigate(0, 1); e.Handled = true; }
            else if (e.Key == Key.Tab) { CommitEdit(); Navigate(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1, 0); e.Handled = true; }
            return;
        }
        switch (e.Key)
        {
            case Key.C when e.KeyModifiers.HasFlag(KeyModifiers.Control)
                && SelectionUnit == DataGridSelectionUnit.Cell && _selectedCells.Count > 0:
                _ = CopySelectedCellsAsync();
                e.Handled = true;
                break;
            case Key.V when e.KeyModifiers.HasFlag(KeyModifiers.Control)
                && SelectionUnit == DataGridSelectionUnit.Cell:
                _ = PasteSelectedCellsAsync();
                e.Handled = true;
                break;
            case Key.Delete when SelectionUnit == DataGridSelectionUnit.Cell && _selectedCells.Count > 0:
                ClearSelectedCellValues();
                e.Handled = true;
                break;
            case Key.F2:
            case Key.Enter:
                if (_currentCell?.Column is { IsReadOnly: false }) { BeginEdit(_currentCell); e.Handled = true; }
                break;
            case Key.F when e.KeyModifiers.HasFlag(KeyModifiers.Control):
                OpenFindBar(false);
                e.Handled = true;
                break;
            case Key.H when e.KeyModifiers.HasFlag(KeyModifiers.Control):
                OpenReplaceDialog();
                e.Handled = true;
                break;
            case Key.Escape when IsSearchBarVisible:
                CloseFindBar();
                e.Handled = true;
                break;
            case Key.Up: Navigate(0, -1); e.Handled = true; break;
            case Key.Down: Navigate(0, 1); e.Handled = true; break;
            case Key.Left: Navigate(-1, 0); e.Handled = true; break;
            case Key.Right: Navigate(1, 0); e.Handled = true; break;
            case Key.PageDown: Navigate(0, Math.Max(1, (int)(Bounds.Height / RowHeight))); e.Handled = true; break;
            case Key.PageUp: Navigate(0, -Math.Max(1, (int)(Bounds.Height / RowHeight))); e.Handled = true; break;
        }
    }

    private void Navigate(int colDelta, int rowDelta)
    {
        var items = GetItemsList();
        if (items.Count == 0) return;

        var currentIndex = SelectedIndex;
        if (currentIndex < 0 && _currentCell?.DataItem != null)
            currentIndex = items.IndexOf(_currentCell.DataItem);
        if (currentIndex < 0)
            currentIndex = 0;

        int newIdx = Math.Clamp(currentIndex + rowDelta, 0, items.Count - 1);
        int colIdx = _currentCell?.Column != null ? Columns.IndexOf(_currentCell.Column) : 0;
        colIdx = Math.Clamp(colIdx + colDelta, 0, Math.Max(0, Columns.Count - 1));

        SelectedIndex = newIdx;
        SelectedItem = items[newIdx];
        EnsureRowVisible(newIdx);
        UpdateScrollBars();
        UpdateViewport();
        FocusCell(newIdx, colIdx);
    }

    private void FocusCell(int rowIndex, int columnIndex)
    {
        var row = _realizedRows.FirstOrDefault(candidate => candidate.Index == rowIndex);
        var targetCell = row?.Cells.FirstOrDefault(candidate => Columns.IndexOf(candidate.Column!) == columnIndex);
        if (targetCell != null)
        {
            SetCurrentCell(targetCell);
            return;
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            UpdateViewport();
            var realizedRow = _realizedRows.FirstOrDefault(candidate => candidate.Index == rowIndex);
            var realizedCell = realizedRow?.Cells.FirstOrDefault(candidate => Columns.IndexOf(candidate.Column!) == columnIndex);
            if (realizedCell != null)
                SetCurrentCell(realizedCell);
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void SetCurrentCell(DataGridCell cell)
    {
        if (_currentCell != null && _currentCell != cell)
            _currentCell.IsSelected = false;

        ClearPendingCurrentCellRestore();
        _currentCell = cell;
        if (SelectionUnit == DataGridSelectionUnit.Cell && cell.OwningRow != null && cell.Column != null)
        {
            var position = new DataGridCellPosition(cell.OwningRow.Index, Columns.IndexOf(cell.Column));
            ApplyCellSelectionRange(position, position, append: false);
            _cellSelectionAnchor = position;
        }
        else
        {
            cell.IsSelected = true;
        }
        cell.Focus();
    }

    private void EnsureRowVisible(int rowIndex)
    {
        double vpH = GetViewportHeight();
        if (vpH <= 0) return;
        double rowTop = rowIndex * RowHeight;
        double rowBottom = rowTop + RowHeight;
        if (rowTop < _verticalOffset)
            _verticalOffset = rowTop;
        else if (rowBottom > _verticalOffset + vpH)
            _verticalOffset = rowBottom - vpH;
        double maxV = Math.Max(0, GetItemCount() * RowHeight - vpH);
        _verticalOffset = Math.Clamp(_verticalOffset, 0, maxV);
    }

    public void ScrollIntoView(object? item)
    {
        if (item == null)
            return;

        void Scroll()
        {
            var items = GetItemsList();
            var index = items.IndexOf(item);
            if (index < 0) return;

            UpdateScrollBars();
            EnsureRowVisible(index);
            UpdateScrollBars();
            UpdateViewport();
            if (SelectScrollIntoViewItem)
                SelectItem(item);
        }

        Scroll();
        Dispatcher.UIThread.Post(Scroll, DispatcherPriority.Loaded);
    }

    private void ScrollToFirstSelectedItem(IEnumerable<object>? candidates)
    {
        var item = candidates?.FirstOrDefault(IsItemSelected)
            ?? (candidates == null ? GetItemsList().Cast<object>().FirstOrDefault(IsItemSelected) : null);
        if (item != null)
            ScrollIntoView(item);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (FloatingBar.IsPopupSource(e.Source))
            return;

        base.OnPointerPressed(e);
        Focus();
    }

    private void OnPointerPressedRouted(object? sender, PointerPressedEventArgs e)
    {
        if (FloatingBar.IsPopupSource(e.Source))
            return;

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ||
            IsScrollBarEvent(e.Source) ||
            !IsScrollPanelEvent(e.Source))
            return;

        var sourceCell = FindCellFromEventSource(e.Source);
        if (_isEditing && ReferenceEquals(sourceCell, _currentCell))
            return;

        var point = e.GetPosition(this);
        var cell = sourceCell ?? FindCellAtPoint(point);
        var row = cell?.OwningRow ?? FindRowFromEventSource(e.Source) ?? FindRowAtPoint(point);
        if (row == null || e.Source is DataGridRowDragHandle)
            return;

        HandlePointerSelection(row, cell, e);
    }

    private INotifyCollectionChanged? _subscribedSource;
    private bool _searchRefreshQueued;

    private void SubscribeCollectionChanged()
    {
        if (ReferenceEquals(_subscribedSource, ItemsSource)) return;

        if (_subscribedSource != null)
        {
            _subscribedSource.CollectionChanged -= OnItemsSourceCollectionChanged;
            _subscribedSource = null;
        }
        if (ItemsSource is INotifyCollectionChanged incc)
        {
            _subscribedSource = incc;
            _subscribedSource.CollectionChanged += OnItemsSourceCollectionChanged;
        }
    }

    private void OnItemsSourceCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        var newItems = e.NewItems?.Cast<object>().ToList();
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            PruneSelectedItems();
            RefreshAllCheckBoxColumnHeaders();
            InvalidateItemsCache();
            UpdateStatusBar();
            UpdateScrollBars();
            UpdateViewport();
            ScrollToFirstSelectedItem(newItems ?? (e.Action == NotifyCollectionChangedAction.Reset ? GetItemsList().Cast<object>() : null));
            ScrollIntoView(ScrollIntoViewItem);

            if (_searchRefreshQueued || _searchAdapter == null) return;
            _searchRefreshQueued = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _searchRefreshQueued = false;
                if (!HasSearchDescriptors())
                {
                    // Nothing is being searched for, so search can neither highlight nor hide a row.
                    // RefreshResults would still raise ResultsChanged, and the handler clears every
                    // realized row, which leaves the viewport empty right after a collection reset.
                    return;
                }

                _searchAdapter?.RefreshResults();
            }, Avalonia.Threading.DispatcherPriority.Background);
        });
    }

    private bool HasSearchDescriptors()
    {
        foreach (var descriptor in _searchModel?.Descriptors ?? Array.Empty<SearchDescriptor>())
        {
            if (!string.IsNullOrEmpty(descriptor.Query) || descriptor.AllowEmpty)
                return true;
        }

        return false;
    }

    public void RefreshRows()
    {
        SubscribeCollectionChanged();
        ClearSelectedCells();
        _cellSelectionAnchor = null;
        InvalidateItemsCache();
        UpdateStatusBar();
        UpdateViewport();
    }

    internal void OnColumnBindingChanged(DataGridColumn column) { }

    internal void SetVerticalOffset(double offset)
    {
        _verticalOffset = offset;
        UpdateScrollBars();
        UpdateViewport();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ItemsSourceProperty)
        {
            _selectedItems.Clear();
            _selectedItemsCollection.Clear();
            InvalidateItemsCache();
            UpdateStatusBar();
            RefreshRows();
            ScrollToFirstSelectedItem(GetItemsList().Cast<object>());
            ScrollIntoView(ScrollIntoViewItem);
        }
        else if (change.Property == EmptyMessageProperty)
        {
            UpdateEmptyState();
        }
        else if (change.Property == ScrollIntoViewItemProperty)
        {
            ScrollIntoView(ScrollIntoViewItem);
        }
        else if (change.Property == SearchModelProperty)
        {
            _usesExternalSearchModel = SearchModel != null;
            AttachSearchModel(SearchModel ?? new SearchModel { HighlightMode = SearchHighlightMode });
        }
        else if (change.Property == IsSearchBarVisibleProperty)
        {
            UpdateSearchBarVisibility();
        }
        else if (change.Property == SelectionUnitProperty)
        {
            ClearSelectedCells();
            _cellSelectionAnchor = null;
            UpdateViewport();
        }
        else if (change.Property == SelectionModeProperty)
        {
            _cellSelectionAnchor = null;
        }
        else if (change.Property == SelectedIndexProperty) UpdateViewport();
        else if (change.Property == GridLinesVisibilityProperty)
        {
            SyncHeaderSeparators();
            foreach (var row in _realizedRows) row.RefreshVisuals();
        }
        else if (change.Property == BorderBrushProperty
                 || change.Property == BorderThicknessProperty
                 || change.Property == CornerRadiusProperty
                 || change.Property == BackgroundProperty)
        {
            SyncTableBorder();
        }
        else if (change.Property == HeaderBackgroundProperty)
        {
            var headerBg = HeaderBackground ?? new SolidColorBrush(Color.Parse("#F0F0F0"));
            if (_headerClipper != null)
                _headerClipper.Background = headerBg;
            if (_statusBarBorder != null)
                _statusBarBorder.Background = headerBg;
        }
    }

    private void SyncTableBorder()
    {
        if (_tableBorder == null) return;
        _tableBorder.Background = Background ?? Brushes.White;
        _tableBorder.BorderBrush = BorderBrush;
        _tableBorder.BorderThickness = BorderThickness;
        _tableBorder.CornerRadius = CornerRadius;
        UpdateTableClip();
    }

    private void UpdateTableClip()
    {
        if (_tableGrid == null) return;
        var width = _tableGrid.Bounds.Width;
        var height = _tableGrid.Bounds.Height;
        var radius = Math.Max(0, CornerRadius.TopLeft - Math.Max(BorderThickness.Left, BorderThickness.Top));
        if (radius <= 0 || width <= 0 || height <= 0)
        {
            _tableGrid.Clip = null;
            return;
        }
        _tableGrid.Clip = new RectangleGeometry(new Rect(0, 0, width, height), radius, radius);
    }

    private void SyncHeaderSeparators()
    {
        if (_headersPresenter == null) return;
        foreach (var header in _headersPresenter.Children.OfType<DataGridColumnHeader>())
            header.SyncSeparators();
    }

    private static void ApplyScrollBarTheme(ScrollBar scrollbar)
    {
        try
        {
            var resourceKey = scrollbar.Orientation == Avalonia.Layout.Orientation.Vertical
                ? "SemiVerticalScrollBar"
                : "SemiScrollBar";
            if (Application.Current?.TryGetResource(resourceKey, null, out var value) == true
                && value is Avalonia.Styling.ControlTheme ct)
            {
                scrollbar.Theme = ct;
                scrollbar.InvalidateVisual();
            }
        }
        catch { }
    }

    #region Validation

    internal static string? GetColumnBindingPath(DataGridColumn column)
    {
        if (column is DataGridBoundColumn bound && !string.IsNullOrEmpty(bound.BindingPath))
            return bound.BindingPath;
        return null;
    }

    internal static void ClearCellValidation(DataGridCell cell)
    {
        cell.SetValidationMessage(null, DataGridValidationSeverity.None, Colors.Transparent);
        cell.IsValid = true;
    }

    internal void RestoreRowValidationState(DataGridRow row)
    {
        if (row.DataContext is not INotifyDataErrorInfo indei)
            return;

        foreach (var cell in row.Cells)
        {
            var col = cell.Column;
            if (col == null)
            {
                cell.SetValidationMessage(null, DataGridValidationSeverity.None, Colors.Transparent);
                continue;
            }
            var path = GetColumnBindingPath(col);
            if (string.IsNullOrWhiteSpace(path))
            {
                cell.SetValidationMessage(null, DataGridValidationSeverity.None, Colors.Transparent);
                continue;
            }

            var errors = indei.GetErrors(path);
            if (errors == null)
            {
                cell.SetValidationMessage(null, DataGridValidationSeverity.None, Colors.Transparent);
                continue;
            }

            var exceptions = ValidationUtil.CreateValidationExceptions(errors);
            if (exceptions.Count == 0)
            {
                cell.SetValidationMessage(null, DataGridValidationSeverity.None, Colors.Transparent);
                continue;
            }

            var severity = ValidationUtil.GetValidationSeverity(exceptions);
            string? message = null;
            if (exceptions.Count > 0)
            {
                message = exceptions.Count == 1
                    ? exceptions[0].Message
                    : string.Join(Environment.NewLine, exceptions.Select(ex => ex.Message));
            }
            cell.IsValid = severity != DataGridValidationSeverity.InValid;
            var iconColor = severity switch
            {
                DataGridValidationSeverity.InValid => Color.Parse("#E81123"),
                DataGridValidationSeverity.Warning => Color.Parse("#FFB900"),
                DataGridValidationSeverity.Info => Color.Parse("#0078D4"),
                _ => Colors.Transparent
            };
            cell.SetValidationMessage(message, severity, iconColor);
        }

        bool hasError = false;
        foreach (var cell in row.Cells)
        {
            if (cell.ValidationSeverity == DataGridValidationSeverity.InValid)
            { hasError = true; break; }
        }
        row.IsValid = !hasError;
        row.ValidationSeverity = hasError ? DataGridValidationSeverity.InValid : DataGridValidationSeverity.None;
        UpdateGridValidationState();
    }

    internal void UpdateGridValidationState()
    {
        bool hasError = false;
        foreach (var row in _realizedRows)
        {
            if (!row.IsValid || row.ValidationSeverity == DataGridValidationSeverity.InValid)
            { hasError = true; break; }
        }
        if (!hasError) hasError = _validationItemsWithError.Count > 0;
        IsValid = !hasError;
    }

    internal void SubscribeItemValidation(object? item)
    {
        if (item is INotifyDataErrorInfo indei)
        {
            if (_validationTrackedItems.Add(indei))
                indei.ErrorsChanged += OnItemErrorsChanged;
        }
    }

    internal void UnsubscribeItemValidation(object? item)
    {
        if (item is INotifyDataErrorInfo indei)
        {
            if (_validationTrackedItems.Remove(indei))
            {
                indei.ErrorsChanged -= OnItemErrorsChanged;
                _validationItemsWithError.Remove(indei);
            }
        }
    }

    private void OnItemErrorsChanged(object? sender, DataErrorsChangedEventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnItemErrorsChanged(sender, e), DispatcherPriority.Render);
            return;
        }

        if (sender is not INotifyDataErrorInfo indei) return;

        bool hasItemError = false;
        foreach (var col in Columns)
        {
            var path = GetColumnBindingPath(col);
            if (string.IsNullOrWhiteSpace(path)) continue;
            var errors = indei.GetErrors(path);
            if (errors == null) continue;
            var exceptions = ValidationUtil.CreateValidationExceptions(errors);
            if (exceptions.Count > 0 && ValidationUtil.GetValidationSeverity(exceptions) == DataGridValidationSeverity.InValid)
            { hasItemError = true; break; }
        }

        if (hasItemError) _validationItemsWithError.Add(indei);
        else _validationItemsWithError.Remove(indei);

        foreach (var row in _realizedRows)
        {
            if (ReferenceEquals(row.DataContext, indei))
            {
                RestoreRowValidationState(row);
                row.RefreshVisuals();
                return;
            }
        }
        UpdateGridValidationState();
    }

    #endregion
}

internal class DataGridScrollPanel : Panel
{
    internal DataGrid? OwningGrid { get; set; }

    private Border? _leftFrozenShadow;
    private Border? _rightFrozenShadow;

    protected override Size MeasureOverride(Size availableSize) => availableSize;

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (OwningGrid == null) return base.ArrangeOverride(finalSize);
        double hOff = OwningGrid.HorizontalOffset;
        double rowH = OwningGrid.RowHeight;
        double vpW = finalSize.Width;
        var columns = OwningGrid.Columns;
        int leftFrozen = Math.Min(OwningGrid.LeftFrozenColumnCount, columns.Count);
        int rightFrozen = Math.Min(OwningGrid.RightFrozenColumnCount, columns.Count);
        int totalCount = columns.Count;

        double leftFrozenW = 0;
        for (int i = 0; i < leftFrozen; i++)
            leftFrozenW += columns[i].GetEffectiveWidth();

        double rightFrozenW = 0;
        for (int i = totalCount - rightFrozen; i < totalCount; i++)
            rightFrozenW += columns[i].GetEffectiveWidth();

        double totalW = columns.Sum(c => c.GetEffectiveWidth());

        double vpH = finalSize.Height;
        int itemCount = OwningGrid.GetItemCount();
        double totalH = itemCount * rowH;
        double vOff = OwningGrid.VerticalOffset;
        if (totalH > vpH)
        {
            double maxV = totalH - vpH;
            if (vOff > maxV)
            {
                vOff = maxV;
                OwningGrid.SetVerticalOffset(vOff);
            }
        }
        else
        {
            if (vOff != 0)
            {
                vOff = 0;
                OwningGrid.SetVerticalOffset(0);
            }
        }

        double scrollableW = totalW - leftFrozenW - rightFrozenW;
        double scrollableVisible = vpW - leftFrozenW - rightFrozenW;
        if (scrollableVisible < 0) scrollableVisible = 0;
        double maxHOff = Math.Max(0, scrollableW - scrollableVisible);
        hOff = Math.Clamp(hOff, 0, maxHOff);

        EnsureFrozenShadows();
        UpdateFrozenShadowVisibility();

        var arrangedRows = 0;
        for (int i = 0; i < Children.Count; i++)
        {
            if (Children[i] is DataGridRow row && row.IsVisible && !ReferenceEquals(row, OwningGrid.DragPreviewRow))
            {
                double y = row.Index * rowH - vOff;
                row.Arrange(new Rect(0, y, vpW, rowH));
                arrangedRows++;
            }
        }

        OwningGrid.ArrangeDragPreview(this, finalSize, vOff);
        OwningGrid.ArrangeRowDragFeedback(this, finalSize);
        return finalSize;
    }

    /// <summary>
    /// 按当前 HorizontalOffset 重新判定冻结列阴影的可见性与位置。
    /// 之所以要从 ArrangeOverride 里单独抽出来、由 DataGrid 在偏移变化时直接调用：Avalonia 只在
    /// Arrange 结果与上一次不同时才会把重排应用到视觉树，若偏移只差零点几个像素、或面板正好
    /// 被跳过一次重排，阴影的 IsVisible 就会停在旧值上（表现为滚回最左边阴影不消失）。
    /// </summary>
    internal void UpdateFrozenShadowVisibility(Size? panelSize = null)
    {
        if (OwningGrid == null)
            return;

        var columns = OwningGrid.Columns;
        int leftFrozen = Math.Min(OwningGrid.LeftFrozenColumnCount, columns.Count);
        int rightFrozen = Math.Min(OwningGrid.RightFrozenColumnCount, columns.Count);
        int totalCount = columns.Count;

        double vpW = panelSize?.Width ?? (Bounds.Width > 0 ? Bounds.Width : OwningGrid.Bounds.Width);
        double panelH = panelSize?.Height ?? Bounds.Height;
        double leftFrozenW = OwningGrid.GetLeftFrozenWidth();
        double rightFrozenW = OwningGrid.GetRightFrozenWidth();
        double totalW = columns.Sum(c => c.GetEffectiveWidth());

        double hOff = OwningGrid.HorizontalOffset;
        double scrollableW = totalW - leftFrozenW - rightFrozenW;
        double scrollableVisible = vpW - leftFrozenW - rightFrozenW;
        if (scrollableVisible < 0) scrollableVisible = 0;
        double maxHOff = Math.Max(0, scrollableW - scrollableVisible);
        hOff = Math.Clamp(hOff, 0, maxHOff);

        double scrollableEnd = leftFrozenW + scrollableW - hOff;
        double rightFrozenMaxX = Math.Max(0, vpW - rightFrozenW);
        scrollableEnd = Math.Min(scrollableEnd, rightFrozenMaxX);

        bool hasLeftShadow = leftFrozen > 0 && scrollableW > scrollableVisible && hOff > 0.5;
        bool hasRightShadow = rightFrozen > 0 && scrollableW > scrollableVisible && hOff < maxHOff - 0.5;

        if (_leftFrozenShadow != null)
        {
            _leftFrozenShadow.IsVisible = hasLeftShadow;
            if (hasLeftShadow)
                _leftFrozenShadow.Arrange(new Rect(leftFrozenW - 6, 0, 6, panelH));
        }
        if (_rightFrozenShadow != null)
        {
            _rightFrozenShadow.IsVisible = hasRightShadow;
            if (hasRightShadow)
                _rightFrozenShadow.Arrange(new Rect(scrollableEnd - 1, 0, 6, panelH));
        }
    }

    private void EnsureFrozenShadows()
    {
        if (_leftFrozenShadow != null) return;
        _leftFrozenShadow = new Border
        {
            IsVisible = false,
            Background = new SolidColorBrush(Colors.Transparent),
            BoxShadow = new BoxShadows(new BoxShadow
            {
                OffsetX = 3,
                Blur = 6,
                Color = Color.Parse("#18000000"),
            }),
            IsHitTestVisible = false,
            ZIndex = 5,
        };
        _rightFrozenShadow = new Border
        {
            IsVisible = false,
            Background = new SolidColorBrush(Colors.Transparent),
            BoxShadow = new BoxShadows(new BoxShadow
            {
                OffsetX = -3,
                Blur = 6,
                Color = Color.Parse("#18000000"),
            }),
            IsHitTestVisible = false,
            ZIndex = 5,
        };
        Children.Add(_leftFrozenShadow);
        Children.Add(_rightFrozenShadow);
    }
}

public class DataGridColumnEventArgs : EventArgs
{
    public DataGridColumn Column { get; }
    public DataGridColumnEventArgs(DataGridColumn c) => Column = c;
}

public class DataGridPreparingCellForEditEventArgs : RoutedEventArgs
{
    public DataGridColumn Column { get; }
    public DataGridRow Row { get; }
    public RoutedEventArgs EditingEventArgs { get; }
    public Control EditingElement { get; }

    public DataGridPreparingCellForEditEventArgs(
        DataGridColumn column,
        DataGridRow row,
        RoutedEventArgs editingEventArgs,
        Control editingElement,
        RoutedEvent? routedEvent = null,
        object? source = null)
        : base(routedEvent, source)
    {
        Column = column;
        Row = row;
        EditingEventArgs = editingEventArgs;
        EditingElement = editingElement;
    }
}

public sealed class DataGridRowReorderedEventArgs : EventArgs
{
    public object? Item { get; }
    public int OldIndex { get; }
    public int NewIndex { get; }
    public bool WasAppliedToItemsSource { get; }

    public DataGridRowReorderedEventArgs(object? item, int oldIndex, int newIndex, bool wasAppliedToItemsSource)
    {
        Item = item;
        OldIndex = oldIndex;
        NewIndex = newIndex;
        WasAppliedToItemsSource = wasAppliedToItemsSource;
    }
}

public enum DataGridEditAction { Commit, Cancel }

public class DataGridCellEditEndingEventArgs : EventArgs
{
    public DataGridCell Cell { get; }
    public DataGridColumn? Column { get; }
    public DataGridEditAction EditAction { get; }
    public bool Cancel { get; set; }
    public DataGridCellEditEndingEventArgs(DataGridCell cell, DataGridColumn? column, DataGridEditAction action)
    { Cell = cell; Column = column; EditAction = action; }
}
