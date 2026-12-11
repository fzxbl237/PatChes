
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Path = Avalonia.Controls.Shapes.Path;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PatChes.Controls.Arc;
using PatChes.Controls.DataGrid.Searching;
using AtomCheckBox = AtomUI.Desktop.Controls.CheckBox;

namespace PatChes.Controls.DataGrid;

/// <summary>
/// Represents a cell in a DataGrid row. Manages display/edit element lifecycle.
/// Follows ProDataGrid's DataGridCell pattern with displayElement/editElement swap.
/// </summary>
public class DataGridCell : Control
{
    public DataGridCell()
    {
        Focusable = true;
    }

    public static readonly StyledProperty<DataGridColumn?> ColumnProperty =
        AvaloniaProperty.Register<DataGridCell, DataGridColumn?>(nameof(Column));
    public static readonly StyledProperty<object?> DataItemProperty =
        AvaloniaProperty.Register<DataGridCell, object?>(nameof(DataItem));
    public static readonly StyledProperty<bool> IsSelectedProperty =
        AvaloniaProperty.Register<DataGridCell, bool>(nameof(IsSelected));
    public static readonly StyledProperty<bool> IsEditingProperty =
        AvaloniaProperty.Register<DataGridCell, bool>(nameof(IsEditing));
    public static readonly StyledProperty<bool> IsValidProperty =
        AvaloniaProperty.Register<DataGridCell, bool>(nameof(IsValid), true);
    public static readonly StyledProperty<DataGridValidationSeverity> ValidationSeverityProperty =
        AvaloniaProperty.Register<DataGridCell, DataGridValidationSeverity>(nameof(ValidationSeverity));
    public new static readonly StyledProperty<double> WidthProperty =
        AvaloniaProperty.Register<DataGridCell, double>(nameof(Width));

    private Border? _border;
    private Control? _displayElement;
    private Control? _cellContentElement;
    private Control? _editingElement;
    private object? _uneditedValue;
    private bool _built;

    // Undo/redo feedback: the clipboard wash painted over the cell content. The cell owns it so a
    // viewport refresh during a history replay cannot drop it, and it is drawn instead of being
    // composited, so every frame is guaranteed to land.
    private HistoryFlashLayer? _historyFlashLayer;
    private DispatcherTimer? _historyFlashTimer;
    private long _historyFlashStarted;
    private double _historyFlashWash;

    // Validation indicator (left accent stripe + filled semantic icon)
    private Grid? _innerPanel;
    private Border? _errorIconBorder;
    private Border? _accentBar;
    private Path? _errorIcon;
    private IReadOnlyList<DataGridValidationResult> _validationResults = Array.Empty<DataGridValidationResult>();

    private const double ValidationIndicatorColumnWidth = 24;
    private const double ValidationAccentBarWidth = 2;

    // AntDesign Filled circular semantic icon geometries (1024x1024 viewBox)
    private static readonly Geometry ErrorIconGeometry = Geometry.Parse(
        "M512 64C264.6 64 64 264.6 64 512s200.6 448 448 448 448-200.6 448-448S759.4 64 512 64zm165.4 618.2l-66-.3L512 563.4l-99.3 118.4-66.1.3c-4.4 0-8-3.5-8-8 0-1.9.7-3.7 1.9-5.2l130.1-155L340.5 359a8.32 8.32 0 0 1-1.9-5.2c0-4.4 3.6-8 8-8l66.1.3L512 464.6l99.3-118.4 66-.3c4.4 0 8 3.5 8 8 0 1.9-.7 3.7-1.9 5.2L553.5 514l130 155c1.2 1.5 1.9 3.3 1.9 5.2 0 4.4-3.6 8-8 8z");
    private static readonly Geometry WarningIconGeometry = Geometry.Parse(
        "M512 64C264.6 64 64 264.6 64 512s200.6 448 448 448 448-200.6 448-448S759.4 64 512 64zm-32 232c0-4.4 3.6-8 8-8h48c4.4 0 8 3.6 8 8v272c0 4.4-3.6 8-8 8h-48c-4.4 0-8-3.6-8-8V296zm32 440a48.01 48.01 0 0 1 0-96 48.01 48.01 0 0 1 0 96z");
    private static readonly Geometry InfoIconGeometry = Geometry.Parse(
        "M512 64C264.6 64 64 264.6 64 512s200.6 448 448 448 448-200.6 448-448S759.4 64 512 64zm32 664c0 4.4-3.6 8-8 8h-48c-4.4 0-8-3.6-8-8V456c0-4.4 3.6-8 8-8h48c4.4 0 8 3.6 8 8v272zm-32-344a48.01 48.01 0 0 1 0-96 48.01 48.01 0 0 1 0 96z");
    private const string EditingTextBoxClass = "mini-editing-textbox";
    private const string EditingComboBoxClass = "mini-editing-combobox";

    public DataGridColumn? Column { get => GetValue(ColumnProperty); set => SetValue(ColumnProperty, value); }
    public object? DataItem { get => GetValue(DataItemProperty); set => SetValue(DataItemProperty, value); }
    public bool IsSelected { get => GetValue(IsSelectedProperty); set { if (IsSelected == value) return; SetValue(IsSelectedProperty, value); UpdateBg(); if (OwningRow?.OwningGrid is { SelectionUnit: DataGridSelectionUnit.FullRow } grid) grid.InvalidateCellOutline(); } }
    public bool IsEditing { get => GetValue(IsEditingProperty); set { if (IsEditing == value) return; SetValue(IsEditingProperty, value); OnIsEditingChanged(); } }
    public bool IsValid { get => GetValue(IsValidProperty); set { if (IsValid == value) return; SetValue(IsValidProperty, value); UpdateBg(); } }
    public DataGridValidationSeverity ValidationSeverity { get => GetValue(ValidationSeverityProperty); set { if (ValidationSeverity == value) return; SetValue(ValidationSeverityProperty, value); UpdateBg(); } }
    public new double Width { get => GetValue(WidthProperty); set => SetValue(WidthProperty, value); }
    public DataGridRow? OwningRow { get; internal set; }
    public bool IsEditingInternal => IsEditing;

    /// <summary>
    /// The current content control displayed in the cell (display or edit element).
    /// </summary>
    public Control? ContentControl { get; internal set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_border != null) { _border.Measure(availableSize); return _border.DesiredSize; }
        return new Size(0, 0);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _border?.Arrange(new Rect(finalSize));
        return finalSize;
    }

    public void EnsureBuilt()
    {
        if (_built && _border != null) return;
        var grid = OwningRow?.OwningGrid;
        if (_border == null)
        {
            _border = new Border
            {
                ClipToBounds = true,
            };
            LogicalChildren.Add(_border);
            VisualChildren.Add(_border);
        }

        _cellContentElement = Column?.GenerateElement(this, DataItem);
        _displayElement = _cellContentElement;
        if (_displayElement != null && Column != null && DataItem != null)
        {
            _displayElement = FloatingBar.Build(Column, this, _displayElement, DataItem);
            ContentControl = _displayElement;
            BuildInnerContent();
        }
        _built = true;
        UpdateBg();
        UpdateSearchHighlight();
    }

    private void BuildInnerContent()
    {
        if (_border == null) return;

        _innerPanel?.Children.Clear();
        _innerPanel = null;
        _errorIconBorder = null;
        _accentBar = null;
        _errorIcon = null;
        _historyFlashLayer = null;

        _border.Child = _displayElement;
        UpdateValidationIcon();
        if (_historyFlashWash > 0)
            EnsureHistoryFlashLayer();
    }

    private Grid EnsureInnerPanel()
    {
        if (_innerPanel != null)
            return _innerPanel;

        var panel = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("0,*"),
        };
        if (_border != null && ReferenceEquals(_border.Child, _displayElement))
            _border.Child = null;
        if (_displayElement != null)
        {
            Grid.SetColumn(_displayElement, 1);
            panel.Children.Add(_displayElement);
        }
        _innerPanel = panel;
        if (_border != null && !IsEditing)
            _border.Child = panel;
        return panel;
    }

    private void EnsureValidationVisuals()
    {
        if (_errorIconBorder != null && _errorIcon != null && _accentBar != null)
            return;

        var panel = EnsureInnerPanel();
        _accentBar = new Border
        {
            Width = ValidationAccentBarWidth,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
            IsHitTestVisible = false,
        };

        _errorIcon = new Path
        {
            Data = ErrorIconGeometry,
            Stretch = Stretch.Uniform,
            Width = 13,
            Height = 13,
            IsVisible = false,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Margin = new Thickness(ValidationAccentBarWidth + 2, 0, 0, 0),
        };

        var indicatorHost = new Grid
        {
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
        };
        indicatorHost.Children.Add(_accentBar);
        indicatorHost.Children.Add(_errorIcon);

        _errorIconBorder = new Border
        {
            Width = ValidationIndicatorColumnWidth,
            IsVisible = false,
            Background = Brushes.Transparent,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
            IsHitTestVisible = true,
            ZIndex = 1,
            Child = indicatorHost,
        };
        _errorIconBorder.PointerPressed += (_, e) =>
        {
            if (e.Pointer.Type != PointerType.Touch && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                return;
            OwningRow?.OwningGrid?.ShowValidationCard(this, immediate: true);
            e.Handled = true;
        };

        Grid.SetColumn(_errorIconBorder, 0);
        panel.Children.Add(_errorIconBorder);
    }

    private void EnsureHistoryFlashLayer()
    {
        if (_historyFlashLayer != null)
            return;

        var panel = EnsureInnerPanel();
        // A child of the content grid: it is painted after the displayed value in the same pass, so
        // neither the border background nor a display/edit swap can hide the wash.
        _historyFlashLayer = new HistoryFlashLayer(this) { IsHitTestVisible = false };
        Grid.SetColumn(_historyFlashLayer, 0);
        Grid.SetColumnSpan(_historyFlashLayer, 2);
        panel.Children.Add(_historyFlashLayer);
    }

    internal void RefreshCheckBoxState()
    {
        if (Column is not DataGridCheckBoxColumn || _displayElement is not AtomCheckBox checkBox)
            return;

        checkBox.IsChecked = OwningRow?.OwningGrid?.IsItemSelected(DataItem) == true;
    }

    internal bool TryReuseDisplay()
    {
        if (_border == null || _displayElement == null || _cellContentElement == null || Column == null)
            return false;

        if (!Column.TryUpdateElement(this, _cellContentElement, DataItem))
            return false;

        if (!FloatingBar.TryUpdateRow(Column, _displayElement, DataItem))
            return false;

        ContentControl = _displayElement;
        UpdateBg();
        return true;
    }

    public void ResetDisplay()
    {
        if (_border == null) return;
        _cellContentElement = Column?.GenerateElement(this, DataItem);
        _displayElement = _cellContentElement;
        if (_displayElement != null && Column != null && DataItem != null)
        {
            _displayElement = FloatingBar.Build(Column, this, _displayElement, DataItem);
            ContentControl = _displayElement;
            BuildInnerContent();
        }
        UpdateBg();
    }

    /// <summary>
    /// Enters editing mode: swaps display element for editing element.
    /// </summary>
    public void BeginEdit(RoutedEventArgs? editingEventArgs = null)
    {
        if (Column == null || !Column.CanEditItem(DataItem) || IsEditing) return;
        _editingElement = Column.GenerateEditingElement(this, DataItem);
        if (_editingElement == null) return;

        // Suppress TextBox/ComboBox built-in DataValidationErrors display (red border + error text).
        // Apply a class so the style-based selectors in PatChes.Controls.DataGridThemes.axaml take effect.
        if (_editingElement is TextBox tb)
        {
            tb.Classes.Add(EditingTextBoxClass);
        }
        else if (_editingElement is ComboBox cb)
        {
            cb.Classes.Add(EditingComboBoxClass);
        }

        _uneditedValue = Column.PrepareCellForEdit(_editingElement, editingEventArgs);

        // During editing, bypass the grid and put editing element directly in the border
        if (_border != null)
        {
            _border.Child = _editingElement;
            ContentControl = _editingElement;
        }
        IsEditing = true;
        if (editingEventArgs is not TextInputEventArgs)
            _editingElement.Focus();
    }

    internal void ApplyInitialTextInput(string text)
    {
        if (!IsEditing || _editingElement is not { } element)
            return;

        if (element is TemplatedControl control)
            control.ApplyTemplate();
        if (Column?.GetTextInputEditor(element) is not { } editor)
        {
            element.Focus();
            return;
        }

        // Nested editors (such as NumericUpDown) may need layout before they can take focus.
        if (TopLevel.GetTopLevel(editor) == null)
            UpdateLayout();
        editor.ApplyTemplate();
        editor.Focus();
        editor.SelectAll();
        editor.RaiseEvent(new TextInputEventArgs { RoutedEvent = TextInputEvent, Text = text });
    }

    /// <summary>
    /// Commits the current edit and returns to display mode.
    /// </summary>
    public object? CommitEdit()
    {
        if (!IsEditing || _editingElement == null || Column == null) return null;
        var value = Column.CommitCellEdit(_editingElement);
        IsEditing = false;
        SwapToDisplayElement();
        return value;
    }

    /// <summary>
    /// Cancels the current edit, reverts to unedited value, returns to display mode.
    /// </summary>
    public void CancelEdit()
    {
        if (!IsEditing || _editingElement == null || Column == null) return;
        Column.CancelCellEdit(_editingElement, _uneditedValue);
        IsEditing = false;
        SwapToDisplayElement();
    }

    private void SwapToDisplayElement()
    {
        if (_border == null) return;
        _cellContentElement = Column?.GenerateElement(this, DataItem);
        _displayElement = _cellContentElement;
        if (_displayElement != null && Column != null && DataItem != null)
        {
            _displayElement = FloatingBar.Build(Column, this, _displayElement, DataItem);
            ContentControl = _displayElement;
            BuildInnerContent();
        }
        _editingElement = null;
        _uneditedValue = null;
    }

    private void OnIsEditingChanged()
    {
        if (IsEditing)
            OwningRow?.OwningGrid?.DismissValidationCard(this);
        UpdateValidationIcon();
        UpdateBg();
        OwningRow?.OwningGrid?.InvalidateCellOutline();
    }

    internal void UpdateSearchHighlight()
    {
        UpdateBg();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        EnsureBuilt();
        UpdateBg();
        AddHandler(DoubleTappedEvent, OnDoubleTapped);
    }

    /// <summary>
    /// Plays the same gray fade-in/fade-out wash as clipboard feedback on this cell.
    /// The cell owns the layer so a viewport refresh during a history replay cannot drop it.
    /// </summary>
    internal void FlashHistoryChange()
    {
        if (ArcMotion.GetEffectiveLevel(this) == ArcMotionLevel.Off)
            return;
        if (!IsEditing)
            EnsureHistoryFlashLayer();
        _historyFlashStarted = Stopwatch.GetTimestamp();
        if (_historyFlashTimer == null)
        {
            _historyFlashTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _historyFlashTimer.Tick += OnHistoryFlashTick;
        }
        _historyFlashTimer.Start();
        AdvanceHistoryFlash();
    }

    private void OnHistoryFlashTick(object? sender, EventArgs e) => AdvanceHistoryFlash();

    private void AdvanceHistoryFlash()
    {
        var elapsed = Stopwatch.GetElapsedTime(_historyFlashStarted).TotalMilliseconds;
        if (elapsed >= DataGridSelectionOverlay.FlashDurationMilliseconds)
        {
            StopHistoryFlash();
            return;
        }

        _historyFlashWash = DataGridSelectionOverlay.GetFlashWash(elapsed);
        _historyFlashLayer?.InvalidateVisual();
    }

    private void StopHistoryFlash()
    {
        _historyFlashTimer?.Stop();
        if (_historyFlashWash <= 0) return;
        _historyFlashWash = 0;
        _historyFlashLayer?.InvalidateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // A recycled cell now shows a different record; the old highlight no longer applies.
        if (change.Property == DataItemProperty)
            StopHistoryFlash();
        if (change.Property == DataItemProperty || change.Property == ColumnProperty)
            OwningRow?.OwningGrid?.DismissValidationCard(this);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        OwningRow?.OwningGrid?.DismissValidationCard(this);
        RemoveHandler(DoubleTappedEvent, OnDoubleTapped);
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        if (e.Pointer.Type != PointerType.Touch && CanShowValidationCard)
            OwningRow?.OwningGrid?.ShowValidationCard(this);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        OwningRow?.OwningGrid?.LeaveValidationCardAnchor(this);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (FloatingBar.IsPopupSource(e.Source))
            return;

        base.OnPointerPressed(e);
        if (!e.Handled)
            OwningRow?.OwningGrid?.DismissValidationCard(this);
        if (e.Handled || (Column is DataGridPagesColumn && DataGridPagesColumn.IsPageLinkSource(e.Source)))
            return;
        if (IsEditing)
        {
            if (Column is DataGridAutoCompleteColumn || IsAutoCompleteEditingElement(_editingElement)) return;
            e.Handled = true;
            return;
        }
        if (OwningRow?.OwningGrid != null && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            OwningRow.OwningGrid.OnCellPressed(this, e);
    }

    private static bool IsAutoCompleteEditingElement(Control? element) =>
        element is AtomUI.Desktop.Controls.AbstractAutoComplete ||
        (element is Panel panel && panel.Children.OfType<AtomUI.Desktop.Controls.AbstractAutoComplete>().Any());

    internal bool IsValidationIndicatorSource(object? source) => _errorIconBorder is { } indicator &&
        source is Visual visual && (ReferenceEquals(indicator, visual) || indicator.IsVisualAncestorOf(visual));

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (IsValidationIndicatorSource(e.Source)) return;
        if (OwningRow?.OwningGrid != null && !IsEditing && Column?.CanEditItem(DataItem) == true)
        {
            if (Column is DataGridCheckBoxColumn ||
                (Column is DataGridPagesColumn && DataGridPagesColumn.IsPageLinkSource(e.Source))) return;
            OwningRow.OwningGrid.BeginEdit(this);
            e.Handled = true;
        }
    }

    private bool HasValidationIssues =>
        ValidationSeverity != DataGridValidationSeverity.None && _validationResults.Count > 0;

    internal bool CanShowValidationCard => !IsEditing && HasValidationIssues && IsEffectivelyVisible;

    internal void ClearValidation() =>
        SetValidationState(Array.Empty<DataGridValidationResult>(), DataGridValidationSeverity.None);

    internal void SetValidationState(
        IReadOnlyList<DataGridValidationResult>? results,
        DataGridValidationSeverity severity)
    {
        var normalizedResults = results is { Count: > 0 } && severity != DataGridValidationSeverity.None
            ? results
            : Array.Empty<DataGridValidationResult>();
        var normalizedSeverity = normalizedResults.Count > 0 ? severity : DataGridValidationSeverity.None;
        var nextIsValid = normalizedSeverity is not (DataGridValidationSeverity.Error or DataGridValidationSeverity.InValid);

        if (ValidationSeverity == normalizedSeverity &&
            IsValid == nextIsValid &&
            ValidationResultsEqual(_validationResults, normalizedResults))
        {
            return;
        }

        OwningRow?.OwningGrid?.DismissValidationCard(this);
        _validationResults = normalizedResults;

        // Update both properties before painting once to avoid redundant UpdateBg passes.
        SetValue(IsValidProperty, nextIsValid);
        SetValue(ValidationSeverityProperty, normalizedSeverity);
        UpdateValidationIcon();
        UpdateBg();
    }

    private static bool ValidationResultsEqual(
        IReadOnlyList<DataGridValidationResult> left,
        IReadOnlyList<DataGridValidationResult> right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left.Count != right.Count)
            return false;
        for (var i = 0; i < left.Count; i++)
        {
            if (left[i].Severity != right[i].Severity ||
                !string.Equals(left[i].Message, right[i].Message, StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }

    private void UpdateValidationIcon()
    {
        if (!HasValidationIssues)
        {
            if (_errorIconBorder != null && _errorIcon != null)
            {
                var wasVisible = _errorIconBorder.IsVisible ||
                                 (_innerPanel is { ColumnDefinitions.Count: > 0 } &&
                                  _innerPanel.ColumnDefinitions[0].Width.Value > 0);
                _errorIconBorder.IsVisible = false;
                _errorIcon.IsVisible = false;
                if (_innerPanel != null && _innerPanel.ColumnDefinitions.Count > 0)
                    _innerPanel.ColumnDefinitions[0].Width = new GridLength(0, GridUnitType.Pixel);
                if (wasVisible)
                {
                    InvalidateMeasure();
                    InvalidateArrange();
                }
            }

            return;
        }

        EnsureValidationVisuals();
        if (_errorIconBorder == null || _errorIcon == null || _accentBar == null) return;

        bool showIcon = !IsEditing;
        var layoutChanged = _errorIconBorder.IsVisible != showIcon ||
                            (_innerPanel is { ColumnDefinitions.Count: > 0 } &&
                             Math.Abs(_innerPanel.ColumnDefinitions[0].Width.Value - ValidationIndicatorColumnWidth) > 0.01);
        _errorIconBorder.IsVisible = showIcon;
        _errorIcon.IsVisible = showIcon;
        if (_innerPanel != null && _innerPanel.ColumnDefinitions.Count > 0)
            _innerPanel.ColumnDefinitions[0].Width = new GridLength(ValidationIndicatorColumnWidth, GridUnitType.Pixel);
        if (layoutChanged)
        {
            InvalidateMeasure();
            InvalidateArrange();
        }

        var (accentBrush, iconGeometry) = ResolveSeverityIcon(ValidationSeverity);
        _accentBar.Background = accentBrush;
        _errorIcon.Data = iconGeometry;
        _errorIcon.Fill = accentBrush;
    }

    private static (IBrush AccentBrush, Geometry IconGeometry) ResolveSeverityIcon(DataGridValidationSeverity severity) =>
        severity switch
        {
            DataGridValidationSeverity.InValid or DataGridValidationSeverity.Error =>
                (ThemeBrushes.ErrorAccent, ErrorIconGeometry),
            DataGridValidationSeverity.Warning =>
                (ThemeBrushes.WarningAccent, WarningIconGeometry),
            DataGridValidationSeverity.Info =>
                (ThemeBrushes.InfoAccent, InfoIconGeometry),
            _ => (Brushes.Transparent, ErrorIconGeometry),
        };

    private static (IBrush Background, IBrush Border, IBrush BadgeBackground, IBrush BadgeText) ResolveSeveritySurface(
        DataGridValidationSeverity severity) =>
        severity switch
        {
            DataGridValidationSeverity.InValid or DataGridValidationSeverity.Error =>
                (ThemeBrushes.ErrorTip, ThemeBrushes.ErrorBorder, ThemeBrushes.ErrorFill, ThemeBrushes.ErrorText),
            DataGridValidationSeverity.Info =>
                (ThemeBrushes.InfoTip, ThemeBrushes.InfoBorder, ThemeBrushes.InfoFill, ThemeBrushes.InfoText),
            _ =>
                (ThemeBrushes.WarningTip, ThemeBrushes.WarningBorder, ThemeBrushes.WarningFill, ThemeBrushes.WarningText),
        };

    internal Border? CreateValidationCard()
    {
        if (!CanShowValidationCard)
            return null;

        var (surfaceBackground, surfaceBorder, _, _) = ResolveSeveritySurface(ValidationSeverity);

        var container = new StackPanel
        {
            Spacing = 0,
            MaxWidth = 340,
        };

        var itemCount = 0;
        for (var r = 0; r < _validationResults.Count; r++)
        {
            var result = _validationResults[r];
            var (itemAccent, itemIconGeometry) = ResolveSeverityIcon(result.Severity);
            var (_, itemBadgeBorder, itemBadgeBg, itemBadgeText) = ResolveSeveritySurface(result.Severity);

            var lines = (result.Message ?? string.Empty)
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (lines.Length == 0)
                continue;

            for (var i = 0; i < lines.Length; i++)
            {
                var hairline = DataGridHairline.GetThickness(this);
                if (itemCount++ > 0)
                {
                    container.Children.Add(new Border
                    {
                        Height = hairline,
                        Background = ThemeBrushes.Divider,
                        Margin = new Thickness(0, 8),
                    });
                }

                var (ruleId, bodyText) = SplitRulePrefix(lines[i]);
                var rowGrid = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                    ColumnSpacing = 8,
                };

                var icon = new Path
                {
                    Data = itemIconGeometry,
                    Stretch = Stretch.Uniform,
                    Width = 14,
                    Height = 14,
                    Fill = itemAccent,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
                    Margin = new Thickness(0, ruleId != null ? 2 : 3, 0, 0),
                };
                Grid.SetColumn(icon, 0);
                rowGrid.Children.Add(icon);

                if (ruleId != null)
                {
                    var contentStack = new StackPanel { Spacing = 4 };
                    var ruleBadge = new Border
                    {
                        Background = itemBadgeBg,
                        BorderBrush = itemBadgeBorder,
                        BorderThickness = new Thickness(hairline),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(6, 1),
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                        Child = new SelectableTextBlock
                        {
                            IsTabStop = false,
                            Background = Brushes.Transparent,
                            SelectionBrush = ThemeBrushes.Selected,
                            Text = ruleId,
                            FontSize = 11,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = itemBadgeText,
                        },
                    };
                    var messageText = CreateValidationMessage(bodyText);
                    contentStack.Children.Add(ruleBadge);
                    contentStack.Children.Add(messageText);
                    Grid.SetColumn(contentStack, 1);
                    rowGrid.Children.Add(contentStack);
                }
                else
                {
                    var messageText = CreateValidationMessage(bodyText);
                    messageText.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
                    Grid.SetColumn(messageText, 1);
                    rowGrid.Children.Add(messageText);
                }

                container.Children.Add(rowGrid);
            }
        }

        if (itemCount == 0)
            return null;

        return new Border
        {
            Child = new ScrollViewer
            {
                Content = container,
                MaxHeight = 240,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            Background = surfaceBackground,
            BorderBrush = surfaceBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10),
            MaxWidth = 366,
        };
    }

    private static SelectableTextBlock CreateValidationMessage(string text) => new()
    {
        IsTabStop = false,
        Background = Brushes.Transparent,
        SelectionBrush = ThemeBrushes.Selected,
        Text = text,
        Foreground = ThemeBrushes.Text,
        FontSize = 12.5,
        LineHeight = 18,
        TextWrapping = TextWrapping.Wrap,
    };

    private static (string? RuleId, string Message) SplitRulePrefix(string line)
    {
        if (line.Length > 3 && line[0] == '[')
        {
            var closeIdx = line.IndexOf(']');
            if (closeIdx > 1 && closeIdx < 24)
            {
                var ruleId = line[1..closeIdx].Trim();
                var rest = line[(closeIdx + 1)..].Trim();
                if (ruleId.Length > 0 && rest.Length > 0)
                    return (ruleId, rest);
            }
        }
        return (null, line);
    }

    internal void UpdateBg()
    {
        if (_border == null) return;
        var grid = OwningRow?.OwningGrid;
        double hairline = grid?.GridLineThickness ?? DataGridHairline.GetThickness(this);
        bool showVertical = grid?.GridLinesVisibility is
            DataGridGridLinesVisibility.Vertical or DataGridGridLinesVisibility.Both;
        bool showHorizontal = grid?.GridLinesVisibility is
            DataGridGridLinesVisibility.Horizontal or DataGridGridLinesVisibility.Both;
        double right = showVertical ? hairline : 0;
        double bottom = showHorizontal ? hairline : 0;

        bool isRowSelected = OwningRow?.IsSelected == true;
        if (IsEditing)
        {
            _border.Background = grid?.GetRowSurfaceBrush(isRowSelected, OwningRow?.IsPointerOver == true)
                ?? ThemeBrushes.Surface;
            _border.BorderBrush = ThemeBrushes.Divider;
            _border.BorderThickness = new Thickness(0, 0, right, bottom);
        }
        else if (IsSelected)
        {
            // The selection overlay draws the outline without changing cell padding or validation colors.
            _border.Background = ValidationSeverity switch
            {
                DataGridValidationSeverity.InValid or DataGridValidationSeverity.Error =>
                    ThemeBrushes.ErrorFill,
                DataGridValidationSeverity.Warning =>
                    ThemeBrushes.WarningFill,
                DataGridValidationSeverity.Info =>
                    ThemeBrushes.InfoFill,
                _ => grid?.GetRowSurfaceBrush(isRowSelected, OwningRow?.IsPointerOver == true)
                     ?? Brushes.Transparent,
            };
            _border.BorderBrush = ThemeBrushes.Divider;
            _border.BorderThickness = new Thickness(0, 0, right, bottom);
        }
        else if (isRowSelected)
        {
            _border.Background = ValidationSeverity switch
            {
                DataGridValidationSeverity.InValid or DataGridValidationSeverity.Error =>
                    ThemeBrushes.ErrorFill,
                DataGridValidationSeverity.Warning =>
                    ThemeBrushes.WarningFill,
                DataGridValidationSeverity.Info =>
                    ThemeBrushes.InfoFill,
                _ => grid?.GetRowSurfaceBrush(true, false)
                     ?? ThemeBrushes.Selected,
            };
            _border.BorderBrush = ThemeBrushes.Divider;
            _border.BorderThickness = new Thickness(0, 0, right, bottom);
        }
        else if (ValidationSeverity is DataGridValidationSeverity.InValid or DataGridValidationSeverity.Error)
        {
            _border.Background = ThemeBrushes.ErrorFill;
            _border.BorderBrush = ThemeBrushes.Divider;
            _border.BorderThickness = new Thickness(0, 0, right, bottom);
        }
        else if (ValidationSeverity == DataGridValidationSeverity.Warning)
        {
            _border.Background = ThemeBrushes.WarningFill;
            _border.BorderBrush = ThemeBrushes.Divider;
            _border.BorderThickness = new Thickness(0, 0, right, bottom);
        }
        else if (ValidationSeverity == DataGridValidationSeverity.Info)
        {
            _border.Background = ThemeBrushes.InfoFill;
            _border.BorderBrush = ThemeBrushes.Divider;
            _border.BorderThickness = new Thickness(0, 0, right, bottom);
        }
        else if (IsFrozenCell())
        {
            _border.Background = OwningRow?.IsPointerOver == true
                ? grid?.RowHoverBackground ?? Brushes.Transparent
                : grid?.RowBackground ?? ThemeBrushes.Surface;
            _border.BorderBrush = ThemeBrushes.Divider;
            _border.BorderThickness = new Thickness(0, 0, right, bottom);
        }
        else
        {
            _border.Background = OwningRow?.IsPointerOver == true
                ? grid?.RowHoverBackground ?? Brushes.Transparent
                : Brushes.Transparent;
            _border.BorderBrush = ThemeBrushes.Divider;
            _border.BorderThickness = new Thickness(0, 0, right, bottom);
        }

        ApplySearchHighlight();
    }

    private void ApplySearchHighlight()
    {
        if (_border == null) return;
        var grid = OwningRow?.OwningGrid;
        if (grid?.EffectiveSearchHighlightMode is not (Searching.SearchHighlightMode.Cell or Searching.SearchHighlightMode.TextAndCell))
            return;
        var matches = grid.GetCellSearchMatches(this);
        if (matches is { Count: > 0 })
        {
            var isCurrent = grid.GetCellSearchResult(this) != null;
            _border.Background = isCurrent ? ThemeBrushes.CurrentSearchFill : ThemeBrushes.SearchFill;
        }
    }

    private bool IsFrozenCell()
    {
        var grid = OwningRow?.OwningGrid;
        if (grid == null || Column == null) return false;
        int idx = grid.Columns.IndexOf(Column);
        return idx < grid.LeftFrozenColumnCount || idx >= grid.Columns.Count - grid.RightFrozenColumnCount;
    }

    // Draws the shared clipboard wash over the content without a separate compositor animation.
    private sealed class HistoryFlashLayer(DataGridCell owner) : Control
    {
        public override void Render(DrawingContext context)
        {
            var wash = owner._historyFlashWash;
            if (wash <= 0) return;
            using var opacity = context.PushOpacity(wash);
            context.FillRectangle(DataGridSelectionOverlay.WashFill, new Rect(Bounds.Size));
        }
    }
}