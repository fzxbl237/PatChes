using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using AtomContextMenu = AtomUI.Desktop.Controls.ContextMenu;
using AtomMenuItem = AtomUI.Desktop.Controls.MenuItem;

namespace PatChes.Controls.TableView;

internal sealed class TableViewHeader : Border
{
    private readonly TextBlock _title;
    private readonly Border _filterButton;
    private readonly FilterGeometryIcon _filterIcon;
    private readonly TableViewColumn _column;
    private bool _isPointerOverFilterButton;

    private const string FunnelGeometry =
        "M320 352h400l2.88 0.256A16 16 0 0 1 720 384H320a16 16 0 0 1-2.88-31.744L320 352z " +
        "M592 608h-160l-2.88 0.256a16 16 0 0 0 2.88 31.744h160l2.88-0.256A16 16 0 0 0 592 608z " +
        "M368 480h288a16 16 0 0 1 2.88 31.744L656 512h-288a16 16 0 0 1-2.88-31.744L368 480z";

    private const string FunnelWithDotGeometry =
        FunnelGeometry + " M832 288a96 96 0 1 1-192 0 96 96 0 0 1 192 0z";

    private static readonly IBrush FilterBackgroundHover = new SolidColorBrush(Color.Parse("#E0E0E0"));
    private static readonly IBrush FilterIconDefaultBrush = new SolidColorBrush(Color.Parse("#888888"));
    private static readonly IBrush FilterIconActiveBrush = new SolidColorBrush(Color.Parse("#0078D4"));

    public TableViewHeader(TableViewColumn column)
    {
        _column = column;
        Padding = new Thickness(4, 0, 3, 0);
        Background = new SolidColorBrush(Color.Parse("#F0F0F0"));
        BorderBrush = new SolidColorBrush(Color.Parse("#E8E8E8"));
        BorderThickness = new Thickness(0, 0, 0.5, 0.5);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,28") };
        _title = new TextBlock
        {
            Text = column.Header?.ToString() ?? string.Empty,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#333333")),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        _filterIcon = new FilterGeometryIcon
        {
            PathData = FunnelGeometry,
            Fill = FilterIconDefaultBrush,
            Width = 14,
            Height = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _filterButton = new Border
        {
            Width = 22,
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(3),
            Margin = new Thickness(1, 2),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = _filterIcon,
        };
        _filterButton.PointerEntered += (_, _) =>
        {
            _isPointerOverFilterButton = true;
            RefreshState();
        };
        _filterButton.PointerExited += (_, _) =>
        {
            _isPointerOverFilterButton = false;
            RefreshState();
        };
        _filterButton.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(_filterButton).Properties.IsLeftButtonPressed)
                return;

            ShowFilterFlyout();
            e.Handled = true;
        };
        PointerPressed += OnHeaderPointerPressed;

        Grid.SetColumn(_title, 0);
        Grid.SetColumn(_filterButton, 1);
        grid.Children.Add(_title);
        grid.Children.Add(_filterButton);
        Child = grid;
        RefreshState();
    }

    internal void RefreshState()
    {
        _filterIcon.PathData = _column.IsFiltered ? FunnelWithDotGeometry : FunnelGeometry;
        _filterIcon.Fill = _column.IsFiltered ? FilterIconActiveBrush : FilterIconDefaultBrush;
        _filterButton.Background = _isPointerOverFilterButton ? FilterBackgroundHover : Brushes.Transparent;
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
            return;

        ShowHeaderContextMenu();
        e.Handled = true;
    }

    private void ShowHeaderContextMenu()
    {
        var owner = _column.Owner;
        if (owner is null)
            return;

        owner.CloseFilterFlyout();
        var menu = new AtomContextMenu();
        var clearAllItem = new AtomMenuItem
        {
            Header = "清除所有筛选",
            IsEnabled = owner.ActiveFilterCount > 0,
        };
        clearAllItem.Click += (_, _) => owner.ClearAllFilters();
        menu.Items.Add(clearAllItem);
        menu.PlacementTarget = this;
        menu.Open(this);
    }

    private void ShowFilterFlyout()
    {
        _column.Owner?.ShowFilterFlyout(_column, this);
    }
}
