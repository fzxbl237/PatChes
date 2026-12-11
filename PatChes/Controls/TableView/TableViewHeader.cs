using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using PatChes.Controls.DataGrid;
using AtomContextMenu = AtomUI.Desktop.Controls.ContextMenu;
using AtomMenuItem = AtomUI.Desktop.Controls.MenuItem;

namespace PatChes.Controls.TableView;

internal sealed class TableViewHeader : Border
{
    private readonly Border? _filterButton;
    private readonly FilterGeometryIcon? _filterIcon;
    private readonly TableViewColumn? _filterColumn;
    private TopLevel? _attachedTopLevel;
    private bool _isPointerOverFilterButton;

    private const string FunnelGeometry =
        "M320 352h400l2.88 0.256A16 16 0 0 1 720 384H320a16 16 0 0 1-2.88-31.744L320 352z " +
        "M592 608h-160l-2.88 0.256a16 16 0 0 0 2.88 31.744h160l2.88-0.256A16 16 0 0 0 592 608z " +
        "M368 480h288a16 16 0 0 1 2.88 31.744L656 512h-288a16 16 0 0 1-2.88-31.744L368 480z";

    private const string FunnelWithDotGeometry =
        FunnelGeometry + " M832 288a96 96 0 1 1-192 0 96 96 0 0 1 192 0z";

    private static readonly IBrush FilterBackgroundHover = ThemeBrushes.Pressed;
    private static readonly IBrush FilterIconDefaultBrush = ThemeBrushes.MutedText;
    private static readonly IBrush FilterIconActiveBrush = ThemeBrushes.Link;

    public TableViewHeader(object? title, TableViewColumn? filterColumn = null, bool highlighted = false)
    {
        _filterColumn = filterColumn;
        Padding = new Thickness(4, 0, 3, 0);
        Background = highlighted ? ThemeBrushes.InfoFill : ThemeBrushes.Header;
        BorderBrush = ThemeBrushes.Divider;
        RefreshHairline();

        var label = new TextBlock
        {
            Text = title is UiTextKey key ? UiText.Get(key) : title?.ToString(),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13,
            FontWeight = highlighted ? FontWeight.Bold : FontWeight.SemiBold,
            Foreground = ThemeBrushes.Text,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        if (title is UiTextKey textKey)
            UiText.Bind(label, TextBlock.TextProperty, textKey);

        if (filterColumn is null)
        {
            Child = label;
            return;
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,28") };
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

        Grid.SetColumn(_filterButton, 1);
        grid.Children.Add(label);
        grid.Children.Add(_filterButton);
        Child = grid;
        RefreshState();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        DataGridHairline.AttachScalingListener(this, ref _attachedTopLevel, OnTopLevelScalingChanged);
        RefreshHairline();
        if (_filterColumn is not null)
        {
            _filterColumn.FilterChanged += RefreshState;
            RefreshState();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DataGridHairline.DetachScalingListener(ref _attachedTopLevel, OnTopLevelScalingChanged);
        if (_filterColumn is not null)
            _filterColumn.FilterChanged -= RefreshState;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnTopLevelScalingChanged(object? sender, EventArgs e) => RefreshHairline();

    private void RefreshHairline()
    {
        var hairline = DataGridHairline.GetThickness(this);
        BorderThickness = new Thickness(0, 0, hairline, hairline);
    }

    private void RefreshState()
    {
        if (_filterColumn is null || _filterIcon is null || _filterButton is null)
            return;

        _filterIcon.PathData = _filterColumn.IsFiltered ? FunnelWithDotGeometry : FunnelGeometry;
        _filterIcon.Fill = _filterColumn.IsFiltered ? FilterIconActiveBrush : FilterIconDefaultBrush;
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
        var owner = _filterColumn?.Owner;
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
        if (_filterColumn is not null)
            _filterColumn.Owner?.ShowFilterFlyout(_filterColumn, this);
    }
}
