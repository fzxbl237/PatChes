using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using AtomUI;
using AtomUI.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Core;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions.CompiledBindings;
using Avalonia.Media;
using AtomButton = AtomUI.Desktop.Controls.Button;
using ButtonColor = AtomUI.Desktop.Controls.ButtonColor;
using ButtonType = AtomUI.Desktop.Controls.ButtonType;
using ButtonVariant = AtomUI.Desktop.Controls.ButtonVariant;
using AtomCheckBox = AtomUI.Desktop.Controls.CheckBox;
using AtomComboBox = AtomUI.Desktop.Controls.ComboBox;
using AtomLineEdit = AtomUI.Desktop.Controls.LineEdit;
using AtomListBox = AtomUI.Desktop.Controls.ListBox;

namespace PatChes.Controls.TableView;

internal enum FilterMatchMode
{
    Contains,
    StartsWith,
    EndsWith,
    NotContains,
    NotStartsWith,
    NotEndsWith,
}

internal sealed class ExcelFilterItem : INotifyPropertyChanged
{
    private bool _isChecked;

    public required string Value { get; init; }
    public required string DisplayText { get; init; }

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked == value)
                return;

            _isChecked = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

internal sealed class ExcelFilterFlyout : ContentControl
{
    private readonly TableView _owner;
    private readonly TableViewColumn _column;
    private readonly List<ExcelFilterItem> _items;
    private readonly AtomLineEdit _searchBox;
    private readonly AtomComboBox _matchModeBox;
    private readonly AtomCheckBox _selectAllCheckBox;
    private readonly AtomListBox _filterList;
    private readonly TextBlock _loadingText;
    private readonly bool _showEmptyState;
    private readonly AtomButton _applyButton;
    private readonly StackPanel _sortPanel;
    private FilterMatchMode _matchMode;
    private bool _syncingSelectAll;

    public ExcelFilterFlyout(
        TableView owner,
        TableViewColumn column,
        IEnumerable<object> contextItems)
        : this(owner, column, CreateItems(column, contextItems), false)
    {
    }

    internal ExcelFilterFlyout(TableView owner, TableViewColumn column)
        : this(owner, column, new List<ExcelFilterItem>(), true)
    {
    }

    private ExcelFilterFlyout(TableView owner, TableViewColumn column, List<ExcelFilterItem> items, bool isLoading)
    {
        _owner = owner;
        _column = column;
        _items = items;
        _showEmptyState = isLoading;

        Background = ThemeBrushes.Surface;
        Padding = new Thickness(0);
        MinWidth = 240;
        Width = 320;
        MaxWidth = 320;
        MaxHeight = 520;

        _searchBox = new AtomLineEdit
        {
            PlaceholderText = "输入筛选内容...",
            FontSize = 13,
            MinHeight = 32,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        _searchBox.TextChanged += (_, _) => SearchChanged();

        _matchModeBox = new AtomComboBox
        {
            ItemsSource = new[] { "包含", "开头是", "结尾是", "不包含", "开头不是", "结尾不是" },
            SelectedIndex = 0,
            FontSize = 12,
            Height = 32,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        _matchModeBox.SelectionChanged += (_, _) =>
        {
            if (_matchModeBox.SelectedIndex >= 0)
            {
                _matchMode = (FilterMatchMode)_matchModeBox.SelectedIndex;
                SearchChanged();
            }
        };

        _selectAllCheckBox = new AtomCheckBox
        {
            Content = "全选",
            IsThreeState = true,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = ThemeBrushes.Text,
            Margin = new Thickness(20, 3, 8, 3),
        };
        _selectAllCheckBox.PropertyChanged += (_, change) =>
        {
            if (_syncingSelectAll || change.Property != ToggleButton.IsCheckedProperty)
                return;
            SetVisibleItemsChecked(_selectAllCheckBox.IsChecked == true);
        };

        _filterList = new AtomListBox
        {
            IsBorderless = true,
            IsSelectable = false,
            Margin = new Thickness(4, 2),
            MaxHeight = 260,
            Padding = new Thickness(0),
            ItemTemplate = CreateFilterItemTemplate(),
        };
        _filterList.ItemClicked += OnFilterItemClicked;
        ScrollViewer.SetHorizontalScrollBarVisibility(_filterList, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(_filterList, ScrollBarVisibility.Auto);
        _loadingText = new TextBlock
        {
            Text = "正在加载筛选值...",
            FontSize = 12,
            Foreground = ThemeBrushes.MutedText,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(12, 18),
            IsVisible = isLoading,
        };

        var searchGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,112"),
            ColumnSpacing = 6,
            Margin = new Thickness(10, 10, 10, 8),
        };
        Grid.SetColumn(_searchBox, 0);
        Grid.SetColumn(_matchModeBox, 1);
        searchGrid.Children.Add(_searchBox);
        searchGrid.Children.Add(_matchModeBox);

        _sortPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(12, 0, 12, 8),
        };
        var sortAscending = CreateActionButton("↑ A-Z", 60);
        sortAscending.Click += (_, _) => SortItems(true);
        var sortDescending = CreateActionButton("↓ Z-A", 60);
        sortDescending.Click += (_, _) => SortItems(false);
        _sortPanel.Children.Add(sortAscending);
        _sortPanel.Children.Add(sortDescending);

        var actionPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10,
            Margin = new Thickness(12, 8, 12, 12),
        };
        var clearButton = CreateActionButton("清除筛选", 72);
        clearButton.Click += (_, _) =>
        {
            CloseFlyout();
            _column.ClearFilter();
        };
        _applyButton = new AtomButton
        {
            Content = "确定",
            Color = ButtonColor.Default,
            Variant = ButtonVariant.Solid,
            SizeType = CustomizableSizeType.Small,
            FontSize = 13,
            MinWidth = 66,
        };
        _applyButton.Click += (_, _) => ApplyFilter();
        actionPanel.Children.Add(clearButton);
        actionPanel.Children.Add(_applyButton);

        var root = new StackPanel { Spacing = 0 };
        root.Children.Add(searchGrid);
        root.Children.Add(_sortPanel);
        root.Children.Add(CreateSeparator());
        root.Children.Add(_selectAllCheckBox);
        root.Children.Add(CreateSeparator());
        root.Children.Add(_loadingText);
        root.Children.Add(_filterList);
        root.Children.Add(CreateSeparator());
        root.Children.Add(actionPanel);
        Content = root;

        RenderItems();
        UpdateValuesVisibility(isLoading);
    }

    private static List<ExcelFilterItem> CreateItems(TableViewColumn column, IEnumerable<object> contextItems)
    {
        return contextItems
            .Select(column.GetFilterValue)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .Select(value => CreateItem(column, value))
            .ToList();
    }

    private static ExcelFilterItem CreateItem(TableViewColumn column, string value) => new()
    {
        Value = value,
        DisplayText = string.IsNullOrEmpty(value) ? "(空白)" : value,
        IsChecked = column.ActiveFilterValues is null || column.ActiveFilterValues.Contains(value),
    };

    internal void RefreshItems(IEnumerable<object> contextItems)
    {
        _items.Clear();
        _items.AddRange(CreateItems(_column, contextItems));
        RenderItems();
        UpdateValuesVisibility(isLoading: false);
    }

    internal void RefreshValues(IReadOnlyList<string> values)
    {
        _items.Clear();
        foreach (var value in values)
            _items.Add(CreateItem(_column, value));

        RenderItems();
        UpdateValuesVisibility(isLoading: false);
    }

    private void UpdateValuesVisibility(bool isLoading)
    {
        var showEmptyState = _showEmptyState && !isLoading && _items.Count == 0;
        var ready = !isLoading && !showEmptyState;
        _applyButton.IsEnabled = ready;
        _selectAllCheckBox.IsEnabled = ready;
        _sortPanel.IsEnabled = ready;
        _searchBox.IsEnabled = ready;
        _matchModeBox.IsEnabled = ready;
        _loadingText.Text = isLoading ? "正在加载筛选值..." : "没有可筛选值";
        _loadingText.IsVisible = isLoading || showEmptyState;
        _filterList.IsVisible = ready;
    }

    private static AtomButton CreateActionButton(string text, double minWidth) => new()
    {
        Content = text,
        ButtonType = ButtonType.Default,
        SizeType = CustomizableSizeType.Small,
        FontSize = 12,
        MinWidth = minWidth,
        Height = 26,
    };

    private static Border CreateSeparator() => new()
    {
        Background = ThemeBrushes.Divider,
        Height = 1,
        Margin = new Thickness(12, 0),
    };

    internal static readonly CompiledBindingPath FilterItemIsCheckedPath = new CompiledBindingPathBuilder()
        .Property(
            new ClrPropertyInfo(
                nameof(ExcelFilterItem.IsChecked),
                target => target is ExcelFilterItem filterItem && filterItem.IsChecked,
                (target, value) =>
                {
                    if (target is ExcelFilterItem filterItem)
                        filterItem.IsChecked = value is true;
                },
                typeof(bool)),
            PropertyInfoAccessorFactory.CreateInpcPropertyAccessor)
        .Build();

    private static IDataTemplate CreateFilterItemTemplate()
    {
        return new FuncDataTemplate<ExcelFilterItem>((item, _) =>
        {
            var checkBox = new AtomCheckBox
            {
                IsHitTestVisible = false,
                VerticalAlignment = VerticalAlignment.Center,
            };
            checkBox.Bind(ToggleButton.IsCheckedProperty, new CompiledBinding(FilterItemIsCheckedPath)
            {
                Mode = BindingMode.TwoWay,
            });

            var text = new TextBlock
            {
                FontSize = 13,
                Foreground = ThemeBrushes.Text,
                Text = item?.DisplayText ?? string.Empty,
                TextWrapping = TextWrapping.NoWrap,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
            };
            content.Children.Add(checkBox);
            content.Children.Add(text);

            return new Border
            {
                Cursor = new Cursor(StandardCursorType.Hand),
                Padding = new Thickness(10, 3),
                Child = content,
            };
        });
    }

    private IEnumerable<ExcelFilterItem> VisibleItems
    {
        get
        {
            var text = _searchBox.Text?.Trim() ?? string.Empty;
            return string.IsNullOrEmpty(text) ? _items : _items.Where(item => Matches(item.Value, text));
        }
    }

    private bool Matches(string value, string text)
    {
        var comparison = StringComparison.OrdinalIgnoreCase;
        return _matchMode switch
        {
            FilterMatchMode.StartsWith => value.StartsWith(text, comparison),
            FilterMatchMode.EndsWith => value.EndsWith(text, comparison),
            FilterMatchMode.NotContains => !value.Contains(text, comparison),
            FilterMatchMode.NotStartsWith => !value.StartsWith(text, comparison),
            FilterMatchMode.NotEndsWith => !value.EndsWith(text, comparison),
            _ => value.Contains(text, comparison),
        };
    }

    private void SearchChanged()
    {
        foreach (var item in VisibleItems)
            item.IsChecked = true;
        RenderItems();
    }

    private void RenderItems()
    {
        var visibleItems = VisibleItems.ToList();
        _filterList.ItemsSource = visibleItems;
        SyncSelectAll(visibleItems);
    }

    private void OnFilterItemClicked(object? sender, AtomUI.Desktop.Controls.ListBoxItemClickedEventArgs e)
    {
        if (e.Item.Content is not ExcelFilterItem item)
            return;

        item.IsChecked = !item.IsChecked;
        SyncSelectAll(VisibleItems.ToList());
    }

    private void SetVisibleItemsChecked(bool value)
    {
        foreach (var item in VisibleItems)
            item.IsChecked = value;
        RenderItems();
    }

    private void SyncSelectAll(IReadOnlyCollection<ExcelFilterItem> visibleItems)
    {
        _syncingSelectAll = true;
        try
        {
            var allChecked = visibleItems.Count > 0 && visibleItems.All(item => item.IsChecked);
            var noneChecked = visibleItems.Count == 0 || visibleItems.All(item => !item.IsChecked);
            _selectAllCheckBox.IsChecked = allChecked ? true : noneChecked ? false : null;
        }
        finally
        {
            _syncingSelectAll = false;
        }
    }

    private void SortItems(bool ascending)
    {
        _items.Sort((first, second) => ascending
            ? StringComparer.OrdinalIgnoreCase.Compare(first.Value, second.Value)
            : StringComparer.OrdinalIgnoreCase.Compare(second.Value, first.Value));
        RenderItems();
    }

    private void ApplyFilter()
    {
        if (!_applyButton.IsEnabled)
            return;

        var selected = VisibleItems.Where(item => item.IsChecked).Select(item => item.Value).ToList();
        CloseFlyout();
        if (selected.Count > 0 && selected.Count == _items.Count)
            _column.ClearFilter();
        else
            _column.SetFilter(selected);
    }

    private void CloseFlyout()
    {
        (Parent as Popup)?.Close();
        _owner.CloseFilterFlyout();
    }
}
