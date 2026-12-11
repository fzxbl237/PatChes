using System.Collections.Generic;
using AtomUI.Controls;
using AtomUI.Controls.Utils;
using AtomUI.Data;
using AtomUI.Desktop.Controls;
using AtomUI.Desktop.Controls.Primitives;
using AtomUI.Theme.Styling;
using AtomAutoComplete = AtomUI.Desktop.Controls.AutoComplete;
using AbstractAutoComplete = AtomUI.Desktop.Controls.AbstractAutoComplete;
using AtomLineEdit = AtomUI.Desktop.Controls.LineEdit;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.VisualTree;
using TextBlock = Avalonia.Controls.TextBlock;

namespace PatChes.Controls.DataGrid;

public class DataGridAutoCompleteColumn : DataGridBoundColumn
{
    private const double PopupWidth = 500;
    private const string PopupWidthStyleClass = "semantic-popup-fixed-width";

    public static readonly StyledProperty<ICompleteOptionsAsyncLoader?> OptionsAsyncLoaderProperty =
        AvaloniaProperty.Register<DataGridAutoCompleteColumn, ICompleteOptionsAsyncLoader?>(nameof(OptionsAsyncLoader));
    
    public ICompleteOptionsAsyncLoader? OptionsAsyncLoader
    {
        get => GetValue(OptionsAsyncLoaderProperty);
        set => SetValue(OptionsAsyncLoaderProperty, value);
    }
    
    public static readonly StyledProperty<IEnumerable<IAutoCompleteOption>?> OptionsSourceProperty =
        AvaloniaProperty.Register<DataGridAutoCompleteColumn, IEnumerable<IAutoCompleteOption>?>(nameof(OptionsSource));
    
    public IEnumerable<IAutoCompleteOption>? OptionsSource
    {
        get => GetValue(OptionsSourceProperty);
        set => SetValue(OptionsSourceProperty, value);
    }
    
    
    
    public static readonly StyledProperty<IDataTemplate?> OptionTemplateProperty =
        AvaloniaProperty.Register<DataGridAutoCompleteColumn, IDataTemplate?>(nameof(OptionTemplate));
    
    public IDataTemplate? OptionTemplate
    {
        get => GetValue(OptionTemplateProperty);
        set => SetValue(OptionTemplateProperty, value);
    }

    public DataGridAutoCompleteColumn()
    {
        BindingTarget = AbstractAutoComplete.ValueProperty;
    }

    public override Control GenerateElement(DataGridCell cell, object? dataItem)
    {
        if (dataItem != null && CellTemplate?.Build(dataItem) is { } content)
        {
            content.DataContext = dataItem;
            return content;
        }

        var textBlock = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0),
            Foreground = DataGridColumn.DefaultCellTextForeground,
        };

        if (Binding != null && dataItem != null)
        {
            var binding = CloneBinding(Binding);
            if (binding is Binding dataBinding) dataBinding.Mode = BindingMode.OneWay;
            textBlock.Bind(TextBlock.TextProperty, binding);
        }
        else if (dataItem != null)
        {
            textBlock.Text = dataItem.ToString();
        }

        return textBlock;
    }

    internal override bool TryUpdateElement(DataGridCell cell, Control element, object? dataItem)
    {
        if (CellTemplate != null)
        {
            if (dataItem == null)
                return false;
            element.DataContext = dataItem;
            return true;
        }

        if (element is not TextBlock textBlock)
            return false;

        if (Binding != null && dataItem != null)
            return true;

        if (Binding == null && dataItem != null)
        {
            textBlock.Text = dataItem.ToString();
            return true;
        }

        return false;
    }

    protected override Control? GenerateEditingElementDirect(DataGridCell cell, object? dataItem)
    {
        var autoComplete = CreateConfiguredAutoComplete(PopupWidth);

        BindUtils.RelayBind(this, OptionsAsyncLoaderProperty, autoComplete, AbstractAutoComplete.OptionsAsyncLoaderProperty);
        BindUtils.RelayBind(this, OptionsSourceProperty, autoComplete, AbstractAutoComplete.OptionsSourceProperty);
        BindUtils.RelayBind(this, OptionTemplateProperty, autoComplete, AbstractAutoComplete.OptionTemplateProperty);

        return autoComplete;
    }

    internal static AtomAutoComplete CreateEditor(
        string? initialValue,
        ICompleteOptionsAsyncLoader optionsAsyncLoader,
        IDataTemplate? optionTemplate = null,
        double popupWidth = PopupWidth)
    {
        var autoComplete = CreateConfiguredAutoComplete(popupWidth);
        autoComplete.IsAllowClear = true;
        autoComplete.OptionsAsyncLoader = optionsAsyncLoader;
        if (optionTemplate != null)
            autoComplete.OptionTemplate = optionTemplate;
        autoComplete.Value = initialValue ?? string.Empty;
        return autoComplete;
    }

    internal static void PrepareEditorForEdit(AtomAutoComplete autoComplete)
    {
        void OpenDropDown()
        {
            if (autoComplete.IsKeyboardFocusWithin)
                autoComplete.IsDropDownOpen = true;
        }

        void OpenAfterPopulate(object? _, CompletePopulatedEventArgs __)
        {
            autoComplete.Populated -= OpenAfterPopulate;
            Avalonia.Threading.Dispatcher.UIThread.Post(OpenDropDown,
                Avalonia.Threading.DispatcherPriority.Background);
        }

        autoComplete.Populated += OpenAfterPopulate;
        Avalonia.Threading.Dispatcher.UIThread.Post(OpenDropDown,
            Avalonia.Threading.DispatcherPriority.Background);
    }

    private static DataGridAutoComplete CreateConfiguredAutoComplete(double popupWidth)
    {
        var autoComplete = new DataGridAutoComplete
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(0),
            StyleVariant = InputControlStyleVariant.Borderless,
            // 弹层宽度固定且允许超出单元格，不能再跟随编辑控件宽度。
            IsPopupMatchSelectWidth = false,
            MinimumPrefixLength = 0,
            Filter = new PassThroughValueFilter(),
            FilterValueSelector = ValueFilterPropertySelector
        };

        // 通过 AutoComplete 的 popup.root 语义部件覆盖弹层根 Border 的宽度。
        // 用 class 选择器而不是 OfType，避免任何类型匹配，AOT 下更稳妥。
        autoComplete.Classes.Add(PopupWidthStyleClass);
        autoComplete.Styles.Add(new Style(x => x.Class(PopupWidthStyleClass))
        {
            Children =
            {
                new AutoCompletePopupRootStyle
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
        return autoComplete;
    }

    public override Control? GenerateEditingElement(DataGridCell cell, object? dataItem)
    {
        var element = GenerateEditingElementDirect(cell, dataItem);
        if (element is not AtomAutoComplete autoComplete || Binding == null || dataItem == null)
            return element;

        autoComplete.DataContext = dataItem;
        var binding = CloneBinding(Binding);
        if (binding is Binding valueBinding) valueBinding.Mode = BindingMode.OneWay;
        autoComplete.Bind(AbstractAutoComplete.ValueProperty, binding);
        return autoComplete;
    }

    internal override bool SupportsTextInput => true;

    internal override Avalonia.Controls.TextBox? GetTextInputEditor(Control editingElement) =>
        (editingElement as DataGridAutoComplete)?.Editor;

    public override object? PrepareCellForEdit(Control editingElement, RoutedEventArgs? editingEventArgs)
    {
        if (editingElement is not AtomAutoComplete autoComplete)
            return null;

        var originalValue = autoComplete.GetValue(AbstractAutoComplete.ValueProperty);
        if (editingEventArgs is TextInputEventArgs && autoComplete is DataGridAutoComplete editor)
            editor.IsTextInputEdit = true;
        else
            PrepareEditorForEdit(autoComplete);
        return originalValue;
    }

    public override void CancelCellEdit(Control editingElement, object? uneditedValue)
    {
        if (editingElement is AtomAutoComplete autoComplete)
            autoComplete.SetValue(AbstractAutoComplete.ValueProperty, uneditedValue);
    }

    public override object? CommitCellEdit(Control editingElement)
    {
        return editingElement is AtomAutoComplete autoComplete ? autoComplete.Value : null;
    }

    private static readonly DefaultFilterValueSelector ValueFilterPropertySelector = data =>
    {
        if (data is IAutoCompleteOption option)
        {
            return option.Content;
        }
        return null;
    };

    internal static void AttachCandidateCommitted(AtomAutoComplete autoComplete, System.Action<IAutoCompleteOption> handler)
    {
        if (autoComplete is DataGridAutoComplete dataGridAutoComplete)
            dataGridAutoComplete.CandidateCommitted += handler;
    }

    internal static void ApplyTextInputCellEditorStyle(Avalonia.Controls.TextBox textBox)
    {
        // AtomUI aligns the inner text box to the top by default.
        textBox.VerticalAlignment = VerticalAlignment.Stretch;
        textBox.HorizontalAlignment = HorizontalAlignment.Stretch;
        textBox.Margin = new Thickness(0);
        if (textBox is AtomLineEdit lineEdit)
            lineEdit.StyleVariant = InputControlStyleVariant.Borderless;
    }

    private sealed class DataGridAutoComplete : AtomAutoComplete
    {
        private ICandidateList? _attachedCandidateList;
        private Avalonia.Controls.TextBox? _attachedTextBox;

        internal Avalonia.Controls.TextBox? Editor => _attachedTextBox;
        internal bool IsTextInputEdit { get; set; }
        internal event System.Action<IAutoCompleteOption>? CandidateCommitted;

        protected override System.Type StyleKeyOverride => typeof(AtomAutoComplete);

        protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
        {
            if (_attachedCandidateList != null)
            {
                _attachedCandidateList.Commit -= OnCandidateListCommitted;
                _attachedCandidateList = null;
            }
            if (_attachedTextBox != null)
            {
                _attachedTextBox.RemoveHandler(Avalonia.Controls.Button.ClickEvent, OnTextInputBoxButtonClick);
                _attachedTextBox = null;
            }

            base.OnApplyTemplate(e);

            if (CandidateList != null)
            {
                _attachedCandidateList = CandidateList;
                _attachedCandidateList.Commit += OnCandidateListCommitted;
            }

            var textBox = TextInputBox ?? e.NameScope.Find<Avalonia.Controls.TextBox>("PART_TextBox");
            if (textBox == null)
                return;

            _attachedTextBox = textBox;
            _attachedTextBox.AddHandler(Avalonia.Controls.Button.ClickEvent, OnTextInputBoxButtonClick,
                RoutingStrategies.Bubble, handledEventsToo: true);

            ApplyTextInputCellEditorStyle(textBox);

            if (IsTextInputEdit)
            {
                IsTextInputEdit = false;
                return;
            }

            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                textBox.Focus();
                var end = textBox.Text?.Length ?? 0;
                textBox.SelectionStart = end;
                textBox.SelectionEnd = end;
                textBox.CaretIndex = end;
            }, Avalonia.Threading.DispatcherPriority.Input);
        }

        private void OnTextInputBoxButtonClick(object? sender, RoutedEventArgs e)
        {
            if (e.Source is not Visual source || !IsClearButtonSource(source))
                return;

            SetCurrentValue(SelectedOptionProperty, null);
            if (TextInputBox is { } textBox)
            {
                if (!string.IsNullOrEmpty(textBox.Text))
                    textBox.Clear();
                textBox.Focus();
            }

            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!IsKeyboardFocusWithin || !string.IsNullOrEmpty(TextInputBox?.Text))
                    return;
                if (!string.IsNullOrEmpty(Value))
                    SetCurrentValue(ValueProperty, string.Empty);
                if (!IsDropDownOpen)
                    SetCurrentValue(IsDropDownOpenProperty, true);
            }, Avalonia.Threading.DispatcherPriority.Background);
        }

        private static bool IsClearButtonSource(Visual source)
        {
            for (Visual? current = source; current != null; current = current.GetVisualParent())
            {
                if (current is Avalonia.Controls.Button button &&
                    string.Equals(button.Name, "PART_ClearButton", System.StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        private void OnCandidateListCommitted(object? sender, RoutedEventArgs e)
        {
            // Work around an AtomUI AbstractAutoComplete bug:
            // UpdateTextCompletion checks `SelectedOption != obj` by reference, then calls
            // `SetCurrentValue(SelectedOptionProperty, obj)` which uses record value equality.
            // When an existing value matches a newly instantiated record option, SelectedOptionProperty.Changed
            // is suppressed and `_skipSelectedOptionTextUpdate` remains stuck at true, causing the
            // next popup item click to silently skip updating Value and TextInputBox.Text.
            if (_attachedCandidateList?.SelectedItem is not IAutoCompleteOption option)
                return;

            var optionText = option.Content?.ToString()
                ?? option.Header?.ToString()
                ?? option.ItemKey?.Value;
            if (optionText == null)
                return;

            if (!string.Equals(Value, optionText, System.StringComparison.Ordinal))
                SetCurrentValue(ValueProperty, optionText);

            if (TextInputBox is { } textBox)
            {
                if (!string.Equals(textBox.Text, optionText, System.StringComparison.Ordinal))
                    textBox.Text = optionText;
                var end = textBox.Text?.Length ?? 0;
                textBox.SelectionStart = end;
                textBox.SelectionEnd = end;
                textBox.CaretIndex = end;
            }

            CandidateCommitted?.Invoke(option);
        }
    }
    
}

public sealed class PassThroughValueFilter : IValueFilter
{
    public ValueFilterMode Mode => ValueFilterMode.None;
    public bool Filter(object? value, object? filterValue) => true;
}
