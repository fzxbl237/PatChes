using System;
using System.Collections;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Metadata;
using Avalonia.Styling;
using Avalonia.Threading;
using AtomUI.Controls;
using AtomUI.Theme.Styling;
using CommunityToolkit.Mvvm.Input;
using ComboBox = AtomUI.Desktop.Controls.ComboBox;
using ComboBoxItem = AtomUI.Desktop.Controls.ComboBoxItem;

namespace PatChes.Controls.DataGrid;

public class DataGridComboBoxColumn : DataGridBoundColumn
{
    private const string PopupWidthStyleClass = "semantic-combobox-fixed-width";
    private const double DefaultFontSize = 13;
    private static readonly ConditionalWeakTable<Control, DropDownEdit> DropDownEdits = new();

    internal sealed class DropDownEdit(ComboBox editor)
    {
        public object? OriginalSelection { get; set; }
        public int OpenCount { get; set; }
        public bool HasNewSelection => OpenCount > 0 && editor.SelectedIndex >= 0 &&
            !Equals(OriginalSelection, editor.SelectedItem);
    }

    internal static DropDownEdit? GetDropDownEdit(Control? editingElement) =>
        editingElement != null && DropDownEdits.TryGetValue(editingElement, out var edit) ? edit : null;

    public static readonly StyledProperty<IEnumerable?> ItemsSourceProperty =
        AvaloniaProperty.Register<DataGridComboBoxColumn, IEnumerable?>(nameof(ItemsSource));
    public static readonly StyledProperty<double> FontSizeProperty =
        AvaloniaProperty.Register<DataGridComboBoxColumn, double>(nameof(FontSize), DefaultFontSize);
    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<DataGridComboBoxColumn, IBrush?>(nameof(Foreground));
    public static readonly StyledProperty<IDataTemplate?> ItemTemplateProperty =
        AvaloniaProperty.Register<DataGridComboBoxColumn, IDataTemplate?>(nameof(ItemTemplate));
    public static readonly StyledProperty<IDataTemplate?> SelectionBoxItemTemplateProperty =
        AvaloniaProperty.Register<DataGridComboBoxColumn, IDataTemplate?>(nameof(SelectionBoxItemTemplate));
    public static readonly StyledProperty<double> MaxDropDownHeightProperty =
        AvaloniaProperty.Register<DataGridComboBoxColumn, double>(nameof(MaxDropDownHeight), 300);
    public static readonly StyledProperty<double?> PopupWidthProperty =
        AvaloniaProperty.Register<DataGridComboBoxColumn, double?>(nameof(PopupWidth));

    private BindingBase? _selectedValueBinding;

    public IEnumerable? ItemsSource { get => GetValue(ItemsSourceProperty); set => SetValue(ItemsSourceProperty, value); }
    public double FontSize { get => GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public IDataTemplate? ItemTemplate { get => GetValue(ItemTemplateProperty); set => SetValue(ItemTemplateProperty, value); }
    public IDataTemplate? SelectionBoxItemTemplate { get => GetValue(SelectionBoxItemTemplateProperty); set => SetValue(SelectionBoxItemTemplateProperty, value); }
    public double MaxDropDownHeight { get => GetValue(MaxDropDownHeightProperty); set => SetValue(MaxDropDownHeightProperty, value); }
    public double? PopupWidth { get => GetValue(PopupWidthProperty); set => SetValue(PopupWidthProperty, value); }

    [AssignBinding]
    [InheritDataTypeFromItems(nameof(ItemsSource))]
    public BindingBase? SelectedValueBinding
    {
        get => _selectedValueBinding;
        set
        {
            _selectedValueBinding = value;
            BindingTarget = value != null ? ComboBox.SelectedValueProperty : ComboBox.SelectedItemProperty;
        }
    }

    public DataGridComboBoxColumn() { BindingTarget = ComboBox.SelectedItemProperty; }

    internal override DataGridCellIconKind GetCellTrailingIcon(object? dataItem) => DataGridCellIconKind.ChevronDown;

    internal override double GetCellLeftPadding() => 8d;

    internal override double GetCellFontSize() => FontSize;

    internal override IBrush GetCellForeground() => Foreground ?? DataGridColumn.DefaultCellTextForeground;

    internal override TextTrimming GetCellTextTrimming() => TextTrimming.CharacterEllipsis;

    internal override bool ShouldBeginEditOnSingleClick(DataGridCell cell, PointerPressedEventArgs e) =>
        ShouldBeginEditOnSingleClick(cell.DataItem, e.GetPosition(cell).X, cell.Bounds.Width);

    internal override bool ShouldBeginEditOnSingleClick(object? dataItem, double localX, double cellWidth) =>
        localX >= Math.Max(0, cellWidth - 28);

    public override Control GenerateElement(DataGridCell cell, object? dataItem)
    {
        var panel = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
        };

        var textBlock = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 4, 0),
            FontSize = FontSize,
            Foreground = Foreground ?? DataGridColumn.DefaultCellTextForeground,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        if (Foreground != null)
            textBlock.Foreground = Foreground;

        var arrow = new DataGridCellIcon(DataGridCellIconKind.ChevronDown);

        Grid.SetColumn(textBlock, 0);
        Grid.SetColumn(arrow, 1);
        panel.Children.Add(textBlock);
        panel.Children.Add(arrow);

        if (Binding != null && dataItem != null)
        {
            var binding = CloneBinding(Binding);
            if (binding is Binding dataBinding)
                dataBinding.Mode = BindingMode.OneWay;
            textBlock.Bind(TextBlock.TextProperty, binding);
        }
        else if (dataItem != null && !string.IsNullOrWhiteSpace(BindingPath))
        {
            var property = dataItem.GetType().GetProperty(BindingPath);
            textBlock.Text = property?.GetValue(dataItem)?.ToString();
        }
        else if (dataItem != null)
        {
            textBlock.Text = dataItem.ToString();
        }

        return panel;
    }

    internal override bool TryUpdateElement(DataGridCell cell, Control element, object? dataItem)
    {
        return Binding != null && dataItem != null && element is Grid;
    }

    public override Control? GenerateEditingElement(DataGridCell cell, object? dataItem)
    {
        var editingElement = GenerateEditingElementDirect(cell, dataItem);
        if (editingElement is not ComboBox comboBox || dataItem == null)
            return editingElement;

        AvaloniaProperty targetProperty = SelectedValueBinding != null
            ? ComboBox.SelectedValueProperty
            : ComboBox.SelectedItemProperty;

        comboBox.DataContext = dataItem;

        if (Binding != null)
        {
            // Seed the editor once. A model notification during the popup must not look like a new choice.
            var binding = Binding is CompiledBinding { Mode: not BindingMode.OneTime } compiled
                ? new CompiledBinding
                {
                    Path = compiled.Path,
                    Source = compiled.Source,
                    Converter = compiled.Converter,
                    ConverterParameter = compiled.ConverterParameter,
                    ConverterCulture = compiled.ConverterCulture,
                    FallbackValue = compiled.FallbackValue,
                    TargetNullValue = compiled.TargetNullValue,
                    StringFormat = compiled.StringFormat,
                    Priority = compiled.Priority,
                    Mode = BindingMode.OneTime,
                }
                : CloneBinding(Binding);
            if (binding is Binding dataBinding)
                dataBinding.Mode = BindingMode.OneTime;
            comboBox.Bind(targetProperty, binding);
        }
        else if (!string.IsNullOrWhiteSpace(BindingPath))
        {
            var property = dataItem.GetType().GetProperty(BindingPath);
            comboBox.SetCurrentValue(targetProperty, property?.GetValue(dataItem));
        }

        return comboBox;
    }

    protected override Control? GenerateEditingElementDirect(DataGridCell cell, object? dataItem)
    {
        var cb = CreateAutoHeightComboBox();
        cb.SelectedValueBinding = SelectedValueBinding;
        cb.ItemsSource = ItemsSource;
        cb.MaxDropDownHeight = MaxDropDownHeight;
        ApplyCellEditorStyle(cb, FontSize);

        AttachDropDownEditHandler(cb, cell, cb);

        if (ItemTemplate != null) cb.ItemTemplate = ItemTemplate;
        if (SelectionBoxItemTemplate != null) cb.SelectionBoxItemTemplate = SelectionBoxItemTemplate;
        if (PopupWidth is { } popupWidth && popupWidth > 0) ApplyPopupWidth(cb, popupWidth);

        return cb;
    }

    internal static void AttachDropDownEditHandler(ComboBox editor, DataGridCell cell, Control editingElement)
    {
        // Avalonia checks key bindings before routed key events. Escape belongs to the cell, not the page's Discard shortcut.
        editor.KeyBindings.Add(new KeyBinding
        {
            Gesture = new KeyGesture(Key.Escape),
            Command = new RelayCommand(() => cell.OwningRow?.OwningGrid?.EndComboBoxEdit(cell, editingElement, false)),
        });

        var edit = new DropDownEdit(editor);
        DropDownEdits.Add(editingElement, edit);
        editor.PropertyChanged += (_, change) =>
        {
            if (change.Property != ComboBox.IsDropDownOpenProperty)
                return;
            if (change.GetNewValue<bool>())
            {
                edit.OriginalSelection = editor.SelectedItem;
                edit.OpenCount++;
                return;
            }

            // AtomUI changes IsDropDownOpen before the popup's close lifecycle completes. Do not wait for DropDownClosed.
            var closingOpenCount = edit.OpenCount;
            Dispatcher.UIThread.Post(() =>
            {
                if (edit.OpenCount == closingOpenCount && !editor.IsDropDownOpen)
                    cell.OwningRow?.OwningGrid?.EndComboBoxEdit(cell, editingElement, edit.HasNewSelection);
            }, DispatcherPriority.Input);
        };
    }

    internal static void ApplyCellEditorStyle(ComboBox comboBox, double? fontSize = null)
    {
        if (fontSize is { } size)
            comboBox.FontSize = size;
        else if (!comboBox.IsSet(ComboBox.FontSizeProperty))
            comboBox.FontSize = DefaultFontSize;
        comboBox.MinHeight = 22;
        comboBox.HorizontalAlignment = HorizontalAlignment.Stretch;
        comboBox.VerticalAlignment = VerticalAlignment.Stretch;
        comboBox.FocusAdorner = null;
        comboBox.StyleVariant = InputControlStyleVariant.Borderless;
        comboBox.BorderThickness = new Thickness(0);
        comboBox.Background = new SolidColorBrush(Colors.Transparent);
    }

    internal static ComboBox CreateAutoHeightComboBox() => new AutoHeightComboBox();

    internal static void ApplyPopupWidth(ComboBox comboBox, double popupWidth)
    {
        comboBox.Classes.Add(PopupWidthStyleClass);
        comboBox.Styles.Add(new Style(x => x.Class(PopupWidthStyleClass))
        {
            Children =
            {
                new ComboBoxPopupRootStyle
                {
                    Setters =
                    {
                        new Setter(Layoutable.WidthProperty, popupWidth),
                        new Setter(Layoutable.MinWidthProperty, popupWidth),
                        new Setter(Layoutable.MaxWidthProperty, popupWidth),
                    }
                }
            }
        });
    }

    private sealed class AutoHeightComboBox : ComboBox
    {
        protected override Type StyleKeyOverride => typeof(ComboBox);

        protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
        {
            base.PrepareContainerForItemOverride(container, item, index);
            if (container is ComboBoxItem comboBoxItem)
            {
                comboBoxItem.Height = double.NaN;
                comboBoxItem.MinHeight = 32;
            }
        }
    }

    public override object? PrepareCellForEdit(Control editingElement, RoutedEventArgs? editingEventArgs)
    {
        if (editingElement is ComboBox cb)
        {
            var originalValue = SelectedValueBinding != null ? cb.SelectedValue : cb.SelectedItem;
            Dispatcher.UIThread.Post(() =>
            {
                if (TopLevel.GetTopLevel(cb) != null)
                    cb.IsDropDownOpen = true;
            }, DispatcherPriority.Loaded);
            return originalValue;
        }
        return null;
    }

    public override void CancelCellEdit(Control editingElement, object? uneditedValue)
    {
        if (editingElement is ComboBox cb)
        {
            if (SelectedValueBinding != null) cb.SelectedValue = uneditedValue;
            else cb.SelectedItem = uneditedValue;
        }
    }

    public override object? CommitCellEdit(Control editingElement)
    {
        if (editingElement is ComboBox cb)
            return SelectedValueBinding != null ? cb.SelectedValue : cb.SelectedItem;
        return null;
    }

}