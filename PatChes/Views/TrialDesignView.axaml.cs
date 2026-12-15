using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using AsyncNavigation.Abstractions;
using AtomUI.Controls;
using AtomUI.Icons.AntDesign;
using AtomUI.Theme.Resources;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PatChes.Controls.DataGrid;
using PatChes.Services;
using PatChes.ViewModels;
using AtomAutoComplete = AtomUI.Desktop.Controls.AutoComplete;
using AtomAutoCompleteOption = AtomUI.Desktop.Controls.AutoCompleteOption;
using AtomComboBox = AtomUI.Desktop.Controls.ComboBox;
using AtomContextMenu = AtomUI.Desktop.Controls.ContextMenu;
using AtomLineEdit = AtomUI.Desktop.Controls.LineEdit;
using AtomMenuItem = AtomUI.Desktop.Controls.MenuItem;
using ArcTooltip = PatChes.Controls.Arc.Tooltip;
using AtomNumericUpDown = AtomUI.Desktop.Controls.NumericUpDown;
using CompleteOptionsLoadResult = AtomUI.Desktop.Controls.CompleteOptionsLoadResult;
using IAutoCompleteOption = AtomUI.Desktop.Controls.IAutoCompleteOption;
using ICompleteOptionsAsyncLoader = AtomUI.Desktop.Controls.ICompleteOptionsAsyncLoader;

namespace PatChes.Views;

public partial class TrialDesignView : UserControl, IView
{
    private TrialDesignViewModel? _editor;

    public TrialDesignView()
    {
        InitializeComponent();
        TrialDesignGrid.RowContextRequested += OnRowContextRequested;
        TrialDesignGrid.RowReordered += OnRowReordered;
    }

    private void OnRowReordered(object? sender, DataGridRowReorderedEventArgs e)
    {
        if (e.WasAppliedToItemsSource && e.Item is TrialDesignRow row)
            _editor?.HandleRowReordered(row);
    }

    private void OnRowContextRequested(object? sender, DataGridRowContextRequestedEventArgs e)
    {
        if (_editor is not { IsReady: true } editor || e.Item is not TrialDesignRow row)
            return;

        var menu = new AtomContextMenu
        {
            Placement = e.OriginalEvent.TryGetPosition(null, out _) ? PlacementMode.Pointer : PlacementMode.Bottom
        };
        menu.Items.Add(new AtomMenuItem
        {
            Header = UiText.Get(UiTextKey.TrialCopyRow),
            Icon = new CopyOutlined(),
            CommandParameter = row,
            Command = editor.CopyRowCommand
        });
        var delete = new AtomMenuItem
        {
            Header = UiText.Get(UiTextKey.TrialDeleteRow),
            Icon = new DeleteOutlined(),
            CommandParameter = row,
            Command = editor.RemoveRowCommand
        };
        delete.Bind(AtomMenuItem.ForegroundProperty, new DynamicResourceExtension(SharedTokenKind.ColorError));
        menu.Items.Add(delete);
        menu.Open(e.PlacementTarget);
        e.Handled = true;
    }

    protected override void OnDataContextChanged(System.EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_editor != null)
        {
            _editor.CommittingCellEdit -= CommitCellEdit;
            _editor.RowRevealed -= RevealRow;
        }
        _editor = DataContext as TrialDesignViewModel;
        if (_editor != null)
        {
            _editor.CommittingCellEdit += CommitCellEdit;
            _editor.RowRevealed += RevealRow;
        }
    }

    private void CommitCellEdit() => TrialDesignGrid.CommitEdit();

    private void RevealRow(TrialDesignRow row)
    {
        ValidationSummaryButton.Flyout?.Hide();
        TrialDesignGrid.SelectedItem = row;
        TrialDesignGrid.ScrollIntoView(row);
    }
}

public sealed class TrialDesignChoiceColumn : DataGridTextColumn
{
    public bool IsValue { get; set; }

    internal override bool CanEditItem(object? dataItem) => base.CanEditItem(dataItem) &&
        dataItem is TrialDesignRow row && (IsValue || !row.IsRequired);

    internal override DataGridCellIconKind GetCellTrailingIcon(object? dataItem) =>
        IsValue && dataItem is TrialDesignRow row
            ? row.IsDurationValue
                ? DataGridCellIconKind.Clock
                : row.IsDateValue
                    ? DataGridCellIconKind.Calendar
                    : row.ValueKind == TrialDesignValueKind.Text && row.HasValueOptions
                        ? DataGridCellIconKind.ChevronDown
                        : DataGridCellIconKind.None
            : DataGridCellIconKind.None;

    internal override bool ShouldBeginEditOnSingleClick(object? dataItem, double localX, double cellWidth) =>
        IsValue && dataItem is TrialDesignRow row && (row.HasValueOptions || row.IsDurationValue || row.IsDateValue) &&
        localX >= Math.Max(0, cellWidth - 28);

    internal override bool ShouldBeginEditOnSingleClick(DataGridCell cell, PointerPressedEventArgs e) =>
        ShouldBeginEditOnSingleClick(cell.DataItem, e.GetPosition(cell).X, cell.Bounds.Width);

    public override Control GenerateElement(DataGridCell cell, object? dataItem)
    {
        if (CellTemplate != null)
            return CellTemplate.Build(dataItem)!;

        var content = base.GenerateElement(cell, dataItem);
        if (!IsValue || dataItem is not TrialDesignRow row)
            return content;

        var icon = new DataGridCellIcon();
        BindRowIcon(
            icon,
            row,
            static r => r.IsDurationValue
                ? DataGridCellIconKind.Clock
                : r.IsDateValue
                    ? DataGridCellIconKind.Calendar
                    : r.ValueKind == TrialDesignValueKind.Text && r.HasValueOptions
                        ? DataGridCellIconKind.ChevronDown
                        : DataGridCellIconKind.None,
            nameof(TrialDesignRow.HasValueOptions),
            nameof(TrialDesignRow.IsDurationValue),
            nameof(TrialDesignRow.IsDateValue));

        var panel = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        Grid.SetColumn(content, 0);
        Grid.SetColumn(icon, 1);
        panel.Children.Add(content);
        panel.Children.Add(icon);
        return panel;
    }

    internal override bool TryUpdateElement(DataGridCell cell, Control element, object? dataItem)
    {
        if (CellTemplate != null)
            return dataItem is TrialDesignRow;

        if (IsValue)
            return Binding != null && dataItem is TrialDesignRow && element is Grid;

        return base.TryUpdateElement(cell, element, dataItem);
    }

    internal static void BindRowIcon(
        DataGridCellIcon target,
        TrialDesignRow initialRow,
        Func<TrialDesignRow, DataGridCellIconKind> getter,
        params string[] propertyNames)
    {
        TrialDesignRow? currentRow = null;

        void UpdateIcon() =>
            target.Kind = currentRow is not null ? getter(currentRow) : DataGridCellIconKind.None;

        void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.PropertyName) ||
                Array.IndexOf(propertyNames, e.PropertyName) >= 0)
            {
                UpdateIcon();
            }
        }

        void Attach(TrialDesignRow? nextRow)
        {
            if (ReferenceEquals(currentRow, nextRow))
            {
                UpdateIcon();
                return;
            }

            if (currentRow is not null)
                currentRow.PropertyChanged -= OnRowPropertyChanged;

            currentRow = nextRow;
            if (currentRow is not null)
                currentRow.PropertyChanged += OnRowPropertyChanged;

            UpdateIcon();
        }

        target.DataContextChanged += (_, _) => Attach(target.DataContext as TrialDesignRow);
        target.AttachedToVisualTree += (_, _) => Attach(target.DataContext as TrialDesignRow ?? initialRow);
        target.DetachedFromVisualTree += (_, _) =>
        {
            if (currentRow is not null)
            {
                currentRow.PropertyChanged -= OnRowPropertyChanged;
                currentRow = null;
            }
        };

        Attach(target.DataContext as TrialDesignRow ?? initialRow);
    }

    internal static void BindRowVisibility(
        Control target,
        TrialDesignRow initialRow,
        Func<TrialDesignRow, bool> getter,
        params string[] propertyNames)
    {
        TrialDesignRow? currentRow = null;

        void UpdateVisibility() =>
            target.IsVisible = currentRow is not null && getter(currentRow);

        void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.PropertyName) ||
                Array.IndexOf(propertyNames, e.PropertyName) >= 0)
            {
                UpdateVisibility();
            }
        }

        void Attach(TrialDesignRow? nextRow)
        {
            if (ReferenceEquals(currentRow, nextRow))
            {
                UpdateVisibility();
                return;
            }

            if (currentRow is not null)
                currentRow.PropertyChanged -= OnRowPropertyChanged;

            currentRow = nextRow;
            if (currentRow is not null)
                currentRow.PropertyChanged += OnRowPropertyChanged;

            UpdateVisibility();
        }

        target.DataContextChanged += (_, _) => Attach(target.DataContext as TrialDesignRow);
        target.AttachedToVisualTree += (_, _) => Attach(target.DataContext as TrialDesignRow ?? initialRow);
        target.DetachedFromVisualTree += (_, _) =>
        {
            if (currentRow is not null)
            {
                currentRow.PropertyChanged -= OnRowPropertyChanged;
                currentRow = null;
            }
        };

        Attach(target.DataContext as TrialDesignRow ?? initialRow);
    }

    public override Control? GenerateEditingElement(DataGridCell cell, object? dataItem) =>
        dataItem is TrialDesignRow row && CanEditItem(row) ? new ChoiceEditor(cell, row, IsValue) : null;

    public override object? PrepareCellForEdit(Control editingElement, RoutedEventArgs? editingEventArgs)
    {
        if (editingElement is ChoiceEditor editor)
            Dispatcher.UIThread.Post(() => editor.FocusInput(openDropDown: true), DispatcherPriority.Loaded);
        return null;
    }

    public override void CancelCellEdit(Control editingElement, object? uneditedValue)
    {
        if (editingElement is ChoiceEditor editor)
            editor.Cancel();
    }

    public override object? CommitCellEdit(Control editingElement) =>
        (editingElement as ChoiceEditor)?.Commit();

    private sealed class ChoiceEditor : Grid
    {
        private readonly DataGridCell _cell;
        private readonly TrialDesignRow _row;
        private readonly bool _isValue;
        private readonly Control _editor;
        private readonly object? _originalChoice;
        private readonly string _originalText;
        private TrialDesignTerm? _selectedAutoCompleteTerm;

        public ChoiceEditor(DataGridCell cell, TrialDesignRow row, bool isValue)
        {
            _cell = cell;
            _row = row;
            _isValue = isValue;
            _originalText = isValue ? row.Val : row.ParmCode;
            _originalChoice = isValue ? row.SelectedValue : (object?)row.SelectedParameterCode;
            var valueKind = isValue ? row.ValueKind : TrialDesignValueKind.Text;
            var hasChoices = valueKind == TrialDesignValueKind.Text &&
                (isValue ? row.HasValueOptions : row.ParameterCodes.Count != 0);
            var isExtensible = isValue ? row.IsValueExtensible : row.IsParameterCodeExtensible;

            if (valueKind == TrialDesignValueKind.Duration)
            {
                _editor = DataGridIso8601DurationColumn.CreateEditor(cell, _originalText);
            }
            else if (valueKind == TrialDesignValueKind.Date)
            {
                _editor = DataGridIso8601DateColumn.CreateEditor(cell, _originalText);
            }
            else if (valueKind is TrialDesignValueKind.Integer or TrialDesignValueKind.Decimal)
            {
                _editor = new NumericValueEditor(_originalText,
                    valueKind == TrialDesignValueKind.Integer ? NumberStyles.Integer : NumberStyles.Float)
                {
                    IsAllowClear = true,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    StyleVariant = InputControlStyleVariant.Borderless
                };
            }
            else if (hasChoices && isExtensible)
            {
                var loader = isValue
                    ? row.HasAsyncValueOptions
                        ? (ICompleteOptionsAsyncLoader)new TrialDesignAsyncTermOptionsLoader(row, _originalText)
                        : new TrialDesignTermOptionsLoader(row.ValueOptions)
                    : new TrialDesignParameterCodeOptionsLoader(row.ParameterCodes, row.ParameterNameFor);
                var template = new FuncDataTemplate<IAutoCompleteOption>((option, _) => option switch
                {
                    TrialDesignTermAutoCompleteOption termOption => CreateTwoLineItem(termOption.Term.Value, termOption.Term.Detail),
                    TrialDesignParameterCodeOption codeOption => CreateTwoLineItem(codeOption.Code, codeOption.Description),
                    _ => CreateTwoLineItem(option?.Content?.ToString() ?? option?.Header?.ToString(), null)
                });
                var autoComplete = DataGridAutoCompleteColumn.CreateEditor(_originalText, loader, template, popupWidth: 500);
                var choicesLabel = UiText.Get(isValue ? UiTextKey.TrialValueChoices : UiTextKey.TrialParameterChoices);
                AutomationProperties.SetName(autoComplete, choicesLabel);
                ArcTooltip.SetTip(autoComplete, choicesLabel);
                autoComplete.SelectionChanged += (_, _) =>
                {
                    if (autoComplete.SelectedOption is TrialDesignTermAutoCompleteOption termOption)
                        _selectedAutoCompleteTerm = termOption.Term;
                    else if (autoComplete.SelectedOption == null)
                        _selectedAutoCompleteTerm = null;
                };
                autoComplete.ValueChanged += (_, _) =>
                {
                    if (_selectedAutoCompleteTerm != null &&
                        !string.Equals(_selectedAutoCompleteTerm.Value, autoComplete.Value ?? string.Empty, StringComparison.Ordinal))
                    {
                        _selectedAutoCompleteTerm = null;
                    }
                };
                DataGridAutoCompleteColumn.AttachCandidateCommitted(autoComplete, option =>
                {
                    if (!cell.IsEditing || !ReferenceEquals(cell.ContentControl, this))
                        return;
                    if (isValue && option is TrialDesignTermAutoCompleteOption termOption)
                    {
                        _selectedAutoCompleteTerm = termOption.Term;
                        if (termOption.Term.Value == (autoComplete.Value ?? string.Empty) &&
                            !MatchesRow(termOption.Term, _row))
                        {
                            cell.OwningRow?.OwningGrid?.CommitEdit();
                        }
                    }
                    else if (!isValue && !string.Equals(autoComplete.Value, _originalText, StringComparison.Ordinal))
                    {
                        cell.OwningRow?.OwningGrid?.CommitEdit();
                    }
                });
                autoComplete.DropDownClosed += (_, _) =>
                {
                    if (!cell.IsEditing || !ReferenceEquals(cell.ContentControl, this))
                        return;
                    if (isValue && _selectedAutoCompleteTerm is { } term &&
                        term.Value == (autoComplete.Value ?? string.Empty) &&
                        !MatchesRow(term, _row))
                    {
                        cell.OwningRow?.OwningGrid?.CommitEdit();
                    }
                    else if (!isValue && autoComplete.SelectedOption != null &&
                        !string.Equals(autoComplete.Value, _originalText, StringComparison.Ordinal))
                    {
                        cell.OwningRow?.OwningGrid?.CommitEdit();
                    }
                };
                _editor = autoComplete;
            }
            else if (hasChoices)
            {
                var combo = DataGridComboBoxColumn.CreateAutoHeightComboBox();
                combo.ItemsSource = isValue ? row.ValueOptions : row.ParameterCodes;
                combo.SelectedItem = _originalChoice;
                combo.MaxDropDownHeight = 300;
                combo.HorizontalAlignment = HorizontalAlignment.Stretch;
                combo.VerticalAlignment = VerticalAlignment.Stretch;
                combo.StyleVariant = InputControlStyleVariant.Borderless;
                DataGridComboBoxColumn.ApplyPopupWidth(combo, 500);
                var choicesLabel = UiText.Get(isValue ? UiTextKey.TrialValueChoices : UiTextKey.TrialParameterChoices);
                AutomationProperties.SetName(combo, choicesLabel);
                ArcTooltip.SetTip(combo, choicesLabel);
                if (isValue)
                {
                    combo.ItemTemplate = new FuncDataTemplate<TrialDesignTerm>((term, _) =>
                        CreateTwoLineItem(term?.Value, term?.Detail));
                    combo.SelectionBoxItemTemplate = new FuncDataTemplate<TrialDesignTerm>((term, _) => new TextBlock
                    {
                        Text = term?.Value,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                }
                else
                {
                    combo.ItemTemplate = new FuncDataTemplate<string>((code, _) =>
                        CreateTwoLineItem(code, code != null ? row.ParameterNameFor(code) : null));
                    combo.SelectionBoxItemTemplate = new FuncDataTemplate<string>((code, _) => new TextBlock
                    {
                        Text = code,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                }
                combo.Bind(WidthProperty, cell.GetObservable(DataGridCell.WidthProperty)
                    .Select(width => width > 0 ? width : double.NaN));
                combo.DropDownClosed += (_, _) =>
                {
                    if (combo.SelectedItem is { } selected && !Equals(selected, _originalChoice) &&
                        cell.IsEditing && ReferenceEquals(cell.ContentControl, this))
                        cell.OwningRow?.OwningGrid?.CommitEdit();
                };
                _editor = combo;
            }
            else
            {
                var text = new AtomLineEdit
                {
                    Text = _originalText,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    StyleVariant = InputControlStyleVariant.Borderless
                };
                text.GotFocus += (_, _) => text.CaretIndex = text.Text?.Length ?? 0;
                _editor = text;
            }

            if (string.IsNullOrEmpty(AutomationProperties.GetName(_editor)))
                AutomationProperties.SetName(_editor, isValue ? "TSVAL" : "TSPARMCD");

            HorizontalAlignment = HorizontalAlignment.Stretch;
            VerticalAlignment = VerticalAlignment.Stretch;
            Children.Add(_editor);
        }

        public void FocusInput(bool openDropDown = false)
        {
            if (!this.IsAttachedToVisualTree() || !_cell.IsEditing || !ReferenceEquals(_cell.ContentControl, this))
                return;
            if (_editor is AtomComboBox combo)
            {
                combo.Focus();
                if (openDropDown)
                    combo.IsDropDownOpen = true;
            }
            else if (_editor is AtomAutoComplete autoComplete)
            {
                autoComplete.Focus();
                if (openDropDown)
                    DataGridAutoCompleteColumn.PrepareEditorForEdit(autoComplete);
            }
            else if (_editor is Iso8601DurationEditor durationEditor)
            {
                durationEditor.FocusInput(openPicker: openDropDown);
            }
            else if (_editor is Iso8601DateEditor dateEditor)
            {
                dateEditor.FocusInput(openPicker: openDropDown);
            }
            else
            {
                _editor.Focus();
            }
        }

        public void Cancel()
        {
            if (_editor is Iso8601DurationEditor durationEditor)
                durationEditor.Cancel();
            else if (_editor is Iso8601DateEditor dateEditor)
                dateEditor.Cancel();
        }

        public string Commit()
        {
            if (_editor is AtomComboBox combo)
            {
                if (!_isValue) return combo.SelectedItem as string ?? _originalText;
                if (combo.SelectedItem is TrialDesignTerm term) _row.SelectedValue = term;
                return _row.Val;
            }

            if (_editor is AtomAutoComplete autoComplete)
            {
                var value = autoComplete.Value ?? string.Empty;
                var selectedTerm = _selectedAutoCompleteTerm ??
                    (autoComplete.SelectedOption as TrialDesignTermAutoCompleteOption)?.Term;
                if (_isValue && selectedTerm != null && selectedTerm.Value == value)
                {
                    _row.ApplySelectedTerm(selectedTerm);
                    return _row.Val;
                }
                return value;
            }

            if (_editor is Iso8601DurationEditor durationEditor)
                return durationEditor.Commit();
            if (_editor is Iso8601DateEditor dateEditor)
                return dateEditor.Commit();
            if (_editor is not AtomNumericUpDown numeric)
                return ((AtomLineEdit)_editor).Text ?? "";

            var input = numeric.Text;
            if (input == _originalText)
                return _originalText;
            if (string.IsNullOrWhiteSpace(input))
                return "";
            // TSVAL is stored as text; validate the number without rounding or reformatting it.
            var valid = numeric.ParsingNumberStyle == NumberStyles.Integer
                ? BigInteger.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
                : double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number);
            return valid ? input.Trim() : _originalText;
        }
        private static bool MatchesRow(TrialDesignTerm term, TrialDesignRow row) =>
            string.Equals(term.Value, row.Val, StringComparison.Ordinal) &&
            TrialDesignCatalog.IgnoreCase.Equals(term.Code, row.ValCode) &&
            TrialDesignCatalog.IgnoreCase.Equals(term.Reference, row.Ref) &&
            TrialDesignCatalog.IgnoreCase.Equals(term.Version, row.Version);
    }

    internal static Control CreateTwoLineItem(string? title, string? subtitle)
    {
        var panel = new StackPanel
        {
            Margin = new Thickness(0, 4),
            Spacing = 2
        };
        panel.Children.Add(new TextBlock
        {
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Left,
            Text = title ?? string.Empty,
            TextWrapping = TextWrapping.Wrap
        });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            panel.Children.Add(new TextBlock
            {
                FontSize = 12,
                Foreground = ThemeBrushes.MutedText,
                HorizontalAlignment = HorizontalAlignment.Left,
                Text = subtitle,
                TextWrapping = TextWrapping.Wrap
            });
        }
        return panel;
    }

    private sealed record TrialDesignTermAutoCompleteOption : AtomAutoCompleteOption
    {
        public required TrialDesignTerm Term { get; init; }
    }

    private sealed record TrialDesignParameterCodeOption : AtomAutoCompleteOption
    {
        public required string Code { get; init; }
        public string? Description { get; init; }
    }

    private sealed class TrialDesignAsyncTermOptionsLoader(TrialDesignRow row, string initialValue) : ICompleteOptionsAsyncLoader
    {
        private readonly Dictionary<TrialDesignTerm, TrialDesignTermAutoCompleteOption> _optionCache = new();
        private readonly string _initialValue = initialValue.Trim();

        public async Task<CompleteOptionsLoadResult> LoadAsync(string? context, CancellationToken token)
        {
            var query = context?.Trim() ?? string.Empty;
            var terms = await row.SearchAsyncValueOptionsAsync(query, token);
            if (_initialValue.Length > 0 && TrialDesignCatalog.IgnoreCase.Equals(query, _initialValue))
            {
                var browseTerms = await row.SearchAsyncValueOptionsAsync(string.Empty, token);
                if (browseTerms.Length > 0)
                {
                    var merged = new List<TrialDesignTerm>(Math.Min(50, terms.Length + browseTerms.Length));
                    var seen = new HashSet<TrialDesignTerm>();
                    foreach (var term in terms)
                    {
                        if (seen.Add(term))
                            merged.Add(term);
                    }
                    foreach (var term in browseTerms)
                    {
                        if (merged.Count >= 50)
                            break;
                        if (seen.Add(term))
                            merged.Add(term);
                    }
                    terms = merged.ToArray();
                }
            }

            List<IAutoCompleteOption> data = new(terms.Length);
            foreach (var term in terms)
            {
                if (!_optionCache.TryGetValue(term, out var option))
                {
                    option = new TrialDesignTermAutoCompleteOption
                    {
                        Header = term.Label,
                        Content = term.Value,
                        Term = term
                    };
                    _optionCache[term] = option;
                }
                data.Add(option);
            }

            return new CompleteOptionsLoadResult { Data = data };
        }
    }

    private sealed class TrialDesignTermOptionsLoader(IReadOnlyList<TrialDesignTerm> terms) : ICompleteOptionsAsyncLoader
    {
        private readonly TrialDesignTermAutoCompleteOption[] _options = terms
            .Select(term => new TrialDesignTermAutoCompleteOption
            {
                Header = term.Label,
                Content = term.Value,
                Term = term
            })
            .ToArray();

        public Task<CompleteOptionsLoadResult> LoadAsync(string? context, CancellationToken token)
        {
            var query = context?.Trim();
            var isExactExisting = !string.IsNullOrEmpty(query) &&
                _options.Any(o => TrialDesignCatalog.IgnoreCase.Equals(o.Term.Value, query));
            List<IAutoCompleteOption> data = [];
            foreach (var option in _options)
            {
                var term = option.Term;
                if (!string.IsNullOrEmpty(query) && !isExactExisting &&
                    !term.Value.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !term.Description.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !term.Code.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !term.Reference.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !term.Version.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                data.Add(option);
            }

            return Task.FromResult(new CompleteOptionsLoadResult { Data = data });
        }
    }

    private sealed class TrialDesignParameterCodeOptionsLoader(
        IReadOnlyList<string> codes,
        Func<string, string?> parameterNameFor) : ICompleteOptionsAsyncLoader
    {
        private readonly TrialDesignParameterCodeOption[] _options = codes
            .Select(code => new TrialDesignParameterCodeOption
            {
                Header = code,
                Content = code,
                Code = code,
                Description = parameterNameFor(code)
            })
            .ToArray();

        public Task<CompleteOptionsLoadResult> LoadAsync(string? context, CancellationToken token)
        {
            var query = context?.Trim();
            var isExactExisting = !string.IsNullOrEmpty(query) &&
                _options.Any(o => TrialDesignCatalog.IgnoreCase.Equals(o.Code, query));
            List<IAutoCompleteOption> data = [];
            foreach (var option in _options)
            {
                if (!string.IsNullOrEmpty(query) && !isExactExisting &&
                    !option.Code.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    option.Description?.Contains(query, StringComparison.OrdinalIgnoreCase) != true)
                {
                    continue;
                }

                data.Add(option);
            }

            return Task.FromResult(new CompleteOptionsLoadResult { Data = data });
        }
    }

    private sealed class NumericValueEditor : AtomNumericUpDown
    {
        public NumericValueEditor(string text, NumberStyles parsingStyle)
        {
            NumberFormat = CultureInfo.InvariantCulture.NumberFormat;
            ParsingNumberStyle = parsingStyle;
            // Avalonia defaults Increment to 1.0m (scale 1), which turns integer spins like 12 + 1.0m
            // into "13.0" and causes integer validation in ChoiceEditor.Commit() to reject the edit.
            Increment = 1m;
            TextConverter = new RawTextConverter(this);
            Value = ParseForSpinner(text);
            Text = text;
        }

        protected override Type StyleKeyOverride => typeof(AtomNumericUpDown);

        protected override void NotifyClearButtonClicked() => SetCurrentValue(TextProperty, string.Empty);

        private decimal? ParseForSpinner(string? text) =>
            decimal.TryParse(text, ParsingNumberStyle, NumberFormat, out var value) ? value : null;

        // NumericUpDown reapplies its decimal value on initialization and focus loss. Keep the
        // input text when that value has not changed; only format a new value from the spinner.
        private sealed class RawTextConverter(NumericValueEditor editor) : IValueConverter
        {
            public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
                editor.ParseForSpinner(value as string);

            public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
                Equals(editor.ParseForSpinner(editor.Text), value)
                    ? editor.Text
                    : value is decimal number
                        ? editor.ParsingNumberStyle == NumberStyles.Integer
                            ? decimal.Truncate(number).ToString("0", editor.NumberFormat)
                            : number.ToString(editor.NumberFormat)
                        : null;
        }
    }
}

public sealed class TrialDesignValueCodeColumn : DataGridTextColumn
{
    internal override DataGridCellIconKind GetCellTrailingIcon(object? dataItem) =>
        dataItem is TrialDesignRow { HasAsyncValueOptions: true }
            ? DataGridCellIconKind.ChevronDown
            : DataGridCellIconKind.None;

    internal override bool ShouldBeginEditOnSingleClick(object? dataItem, double localX, double cellWidth) =>
        dataItem is TrialDesignRow { HasAsyncValueOptions: true } &&
        localX >= Math.Max(0, cellWidth - 28);

    internal override bool ShouldBeginEditOnSingleClick(DataGridCell cell, PointerPressedEventArgs e) =>
        ShouldBeginEditOnSingleClick(cell.DataItem, e.GetPosition(cell).X, cell.Bounds.Width);

    public override Control GenerateElement(DataGridCell cell, object? dataItem)
    {
        var content = base.GenerateElement(cell, dataItem);
        if (dataItem is not TrialDesignRow row)
            return content;

        var arrow = new DataGridCellIcon(DataGridCellIconKind.ChevronDown);
        TrialDesignChoiceColumn.BindRowVisibility(
            arrow,
            row,
            static r => r.HasAsyncValueOptions,
            nameof(TrialDesignRow.HasAsyncValueOptions));

        var panel = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        Grid.SetColumn(content, 0);
        Grid.SetColumn(arrow, 1);
        panel.Children.Add(content);
        panel.Children.Add(arrow);
        return panel;
    }

    internal override bool TryUpdateElement(DataGridCell cell, Control element, object? dataItem)
    {
        return Binding != null && dataItem is TrialDesignRow && element is Grid;
    }

    public override Control? GenerateEditingElement(DataGridCell cell, object? dataItem) =>
        dataItem is TrialDesignRow row && CanEditItem(row) ? new ValueCodeEditor(cell, row) : base.GenerateEditingElement(cell, dataItem);

    public override object? PrepareCellForEdit(Control editingElement, RoutedEventArgs? editingEventArgs)
    {
        if (editingElement is ValueCodeEditor editor)
        {
            Dispatcher.UIThread.Post(() => editor.FocusInput(openDropDown: true), DispatcherPriority.Loaded);
            return editor.OriginalText;
        }

        return base.PrepareCellForEdit(editingElement, editingEventArgs);
    }

    public override void CancelCellEdit(Control editingElement, object? uneditedValue)
    {
        if (editingElement is ValueCodeEditor editor)
        {
            editor.Cancel(uneditedValue as string);
            return;
        }

        base.CancelCellEdit(editingElement, uneditedValue);
    }

    public override object? CommitCellEdit(Control editingElement) =>
        editingElement is ValueCodeEditor editor ? editor.Commit() : base.CommitCellEdit(editingElement);

    private sealed class ValueCodeEditor : Grid
    {
        private readonly DataGridCell _cell;
        private readonly TrialDesignRow _row;
        private readonly Control _editor;
        private TrialDesignTerm? _selectedTerm;

        public string OriginalText { get; }

        public ValueCodeEditor(DataGridCell cell, TrialDesignRow row)
        {
            _cell = cell;
            _row = row;
            OriginalText = row.ValCode;

            if (row.HasAsyncValueOptions)
            {
                var loader = new AsyncTermCodeOptionsLoader(row, OriginalText);
                var template = new FuncDataTemplate<IAutoCompleteOption>((option, _) => option switch
                {
                    TermCodeAutoCompleteOption codeOption => TrialDesignChoiceColumn.CreateTwoLineItem(
                        codeOption.Term.Code,
                        string.Join(" · ", new[] { codeOption.Term.Value, codeOption.Term.Reference, codeOption.Term.Version }
                            .Where(s => !string.IsNullOrWhiteSpace(s)))),
                    _ => TrialDesignChoiceColumn.CreateTwoLineItem(option?.Content?.ToString() ?? option?.Header?.ToString(), null)
                });
                var autoComplete = DataGridAutoCompleteColumn.CreateEditor(OriginalText, loader, template, popupWidth: 500);
                AutomationProperties.SetName(autoComplete, "TSVALCD");
                autoComplete.SelectionChanged += (_, _) =>
                {
                    if (autoComplete.SelectedOption is TermCodeAutoCompleteOption codeOption)
                        _selectedTerm = codeOption.Term;
                    else if (autoComplete.SelectedOption == null)
                        _selectedTerm = null;
                };
                autoComplete.ValueChanged += (_, _) =>
                {
                    if (_selectedTerm != null &&
                        !TrialDesignCatalog.IgnoreCase.Equals(_selectedTerm.Code, autoComplete.Value ?? string.Empty))
                    {
                        _selectedTerm = null;
                    }
                };
                DataGridAutoCompleteColumn.AttachCandidateCommitted(autoComplete, option =>
                {
                    if (!cell.IsEditing || !ReferenceEquals(cell.ContentControl, this))
                        return;
                    if (option is TermCodeAutoCompleteOption codeOption)
                    {
                        _selectedTerm = codeOption.Term;
                        if (TrialDesignCatalog.IgnoreCase.Equals(codeOption.Term.Code, autoComplete.Value ?? string.Empty) &&
                            !MatchesRow(codeOption.Term, _row))
                        {
                            cell.OwningRow?.OwningGrid?.CommitEdit();
                        }
                    }
                });
                autoComplete.DropDownClosed += (_, _) =>
                {
                    if (!cell.IsEditing || !ReferenceEquals(cell.ContentControl, this))
                        return;
                    if (_selectedTerm is { } term &&
                        TrialDesignCatalog.IgnoreCase.Equals(term.Code, autoComplete.Value ?? string.Empty) &&
                        !MatchesRow(term, _row))
                    {
                        cell.OwningRow?.OwningGrid?.CommitEdit();
                    }
                };
                _editor = autoComplete;
            }
            else
            {
                var lineEdit = new AtomLineEdit
                {
                    Text = OriginalText,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    StyleVariant = InputControlStyleVariant.Borderless
                };
                lineEdit.GotFocus += (_, _) => lineEdit.CaretIndex = lineEdit.Text?.Length ?? 0;
                AutomationProperties.SetName(lineEdit, "TSVALCD");
                _editor = lineEdit;
            }

            HorizontalAlignment = HorizontalAlignment.Stretch;
            VerticalAlignment = VerticalAlignment.Stretch;
            Children.Add(_editor);
        }

        public void FocusInput(bool openDropDown = false)
        {
            if (!this.IsAttachedToVisualTree() || !_cell.IsEditing || !ReferenceEquals(_cell.ContentControl, this))
                return;

            if (_editor is AtomAutoComplete autoComplete)
            {
                autoComplete.Focus();
                if (openDropDown)
                    DataGridAutoCompleteColumn.PrepareEditorForEdit(autoComplete);
            }
            else
            {
                _editor.Focus();
            }
        }

        public void Cancel(string? uneditedValue)
        {
            if (_editor is AtomAutoComplete autoComplete)
                autoComplete.Value = uneditedValue ?? OriginalText;
            else if (_editor is AtomLineEdit lineEdit)
                lineEdit.Text = uneditedValue ?? OriginalText;
        }

        public string Commit()
        {
            if (_editor is AtomAutoComplete autoComplete)
            {
                var value = autoComplete.Value ?? string.Empty;
                var selectedTerm = _selectedTerm ?? (autoComplete.SelectedOption as TermCodeAutoCompleteOption)?.Term;
                if (selectedTerm != null && TrialDesignCatalog.IgnoreCase.Equals(selectedTerm.Code, value))
                {
                    _row.ApplySelectedTerm(selectedTerm);
                    return _row.ValCode;
                }
                return value;
            }

            return ((AtomLineEdit)_editor).Text ?? string.Empty;
        }

        private static bool MatchesRow(TrialDesignTerm term, TrialDesignRow row) =>
            string.Equals(term.Value, row.Val, StringComparison.Ordinal) &&
            TrialDesignCatalog.IgnoreCase.Equals(term.Code, row.ValCode) &&
            TrialDesignCatalog.IgnoreCase.Equals(term.Reference, row.Ref) &&
            TrialDesignCatalog.IgnoreCase.Equals(term.Version, row.Version);
    }

    private sealed record TermCodeAutoCompleteOption : AtomAutoCompleteOption
    {
        public required TrialDesignTerm Term { get; init; }
    }

    private sealed class AsyncTermCodeOptionsLoader(TrialDesignRow row, string initialCode) : ICompleteOptionsAsyncLoader
    {
        private readonly Dictionary<TrialDesignTerm, TermCodeAutoCompleteOption> _optionCache = new();
        private readonly string _initialCode = initialCode.Trim();

        public async Task<CompleteOptionsLoadResult> LoadAsync(string? context, CancellationToken token)
        {
            var query = context?.Trim() ?? string.Empty;
            var terms = await row.SearchAsyncValueOptionsAsync(query, token, prioritizeCode: true);
            if (_initialCode.Length > 0 && TrialDesignCatalog.IgnoreCase.Equals(query, _initialCode))
            {
                var browseTerms = await row.SearchAsyncValueOptionsAsync(string.Empty, token, prioritizeCode: true);
                if (browseTerms.Length > 0)
                {
                    var merged = new List<TrialDesignTerm>(Math.Min(50, terms.Length + browseTerms.Length));
                    var seen = new HashSet<TrialDesignTerm>();
                    foreach (var term in terms)
                    {
                        if (seen.Add(term))
                            merged.Add(term);
                    }
                    foreach (var term in browseTerms)
                    {
                        if (merged.Count >= 50)
                            break;
                        if (seen.Add(term))
                            merged.Add(term);
                    }
                    terms = merged.ToArray();
                }
            }

            List<IAutoCompleteOption> data = new(terms.Length);
            foreach (var term in terms)
            {
                if (!_optionCache.TryGetValue(term, out var option))
                {
                    option = new TermCodeAutoCompleteOption
                    {
                        Header = term.Code,
                        Content = term.Code,
                        Term = term
                    };
                    _optionCache[term] = option;
                }
                data.Add(option);
            }

            return new CompleteOptionsLoadResult { Data = data };
        }
    }
}

public sealed class TrialDesignVersionColumn : DataGridComboBoxColumn
{
    internal override DataGridCellIconKind GetCellTrailingIcon(object? dataItem) =>
        dataItem is TrialDesignRow { HasVersionOptions: true }
            ? DataGridCellIconKind.ChevronDown
            : DataGridCellIconKind.None;

    internal override bool ShouldBeginEditOnSingleClick(object? dataItem, double localX, double cellWidth) =>
        dataItem is TrialDesignRow { HasVersionOptions: true } &&
        localX >= Math.Max(0, cellWidth - 28);

    internal override bool ShouldBeginEditOnSingleClick(DataGridCell cell, PointerPressedEventArgs e) =>
        ShouldBeginEditOnSingleClick(cell.DataItem, e.GetPosition(cell).X, cell.Bounds.Width);

    public override Control GenerateElement(DataGridCell cell, object? dataItem)
    {
        var element = base.GenerateElement(cell, dataItem);
        if (element is Grid panel && dataItem is TrialDesignRow row)
        {
            foreach (var child in panel.Children)
            {
                if (child is DataGridCellIcon arrow)
                {
                    TrialDesignChoiceColumn.BindRowVisibility(
                        arrow,
                        row,
                        static r => r.HasVersionOptions,
                        nameof(TrialDesignRow.HasVersionOptions));
                    break;
                }
            }
        }

        return element;
    }

    public override Control? GenerateEditingElement(DataGridCell cell, object? dataItem)
    {
        if (dataItem is not TrialDesignRow row)
            return base.GenerateEditingElement(cell, dataItem);

        if (!row.HasVersionOptions)
        {
            var lineEdit = new AtomLineEdit
            {
                Text = row.Version,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(0),
                StyleVariant = InputControlStyleVariant.Borderless
            };
            AutomationProperties.SetName(lineEdit, "TSVCDVER");
            return lineEdit;
        }

        var cb = new AtomComboBox
        {
            ItemsSource = row.VersionOptions,
            SelectedItem = row.SelectedVersion,
            MaxDropDownHeight = MaxDropDownHeight,
            FontSize = FontSize,
            MinHeight = 22,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            FocusAdorner = null,
            StyleVariant = InputControlStyleVariant.Borderless
        };
        AutomationProperties.SetName(cb, "TSVCDVER");
        AttachDropDownEditHandler(cb, cell, cb);
        return cb;
    }

    public override object? PrepareCellForEdit(Control editingElement, RoutedEventArgs? editingEventArgs)
    {
        if (editingElement is AtomLineEdit lineEdit)
        {
            var uneditedText = lineEdit.Text ?? string.Empty;
            lineEdit.GotFocus += (_, _) => lineEdit.CaretIndex = lineEdit.Text?.Length ?? 0;
            lineEdit.CaretIndex = uneditedText.Length;
            return uneditedText;
        }

        return base.PrepareCellForEdit(editingElement, editingEventArgs);
    }

    public override void CancelCellEdit(Control editingElement, object? uneditedValue)
    {
        if (editingElement is AtomLineEdit lineEdit)
        {
            lineEdit.Text = uneditedValue as string ?? string.Empty;
            return;
        }

        base.CancelCellEdit(editingElement, uneditedValue);
    }

    public override object? CommitCellEdit(Control editingElement)
    {
        if (editingElement is AtomLineEdit lineEdit)
            return lineEdit.Text;

        if (editingElement is AtomComboBox cb)
            return cb.SelectedItem as string ?? (cb.DataContext is TrialDesignRow row ? row.Version : null);

        return base.CommitCellEdit(editingElement);
    }
}
