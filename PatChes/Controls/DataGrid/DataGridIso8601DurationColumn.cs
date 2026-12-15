using System;
using System.Globalization;
using System.Text;
using AtomUI;
using AtomUI.Controls;
using AtomUI.Desktop.Controls;
using AtomUI.Icons.AntDesign;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AtomButton = AtomUI.Desktop.Controls.Button;
using AtomFlyout = AtomUI.Desktop.Controls.Flyout;
using AtomIconButton = AtomUI.Desktop.Controls.IconButton;
using AtomLineEdit = AtomUI.Desktop.Controls.LineEdit;
using AtomNumericUpDown = AtomUI.Desktop.Controls.NumericUpDown;
using Button = Avalonia.Controls.Button;
using TextBlock = Avalonia.Controls.TextBlock;
using TextBox = Avalonia.Controls.TextBox;
using ArcTooltip = PatChes.Controls.Arc.Tooltip;

namespace PatChes.Controls.DataGrid;

public readonly record struct Iso8601Duration(
    int? Years = null,
    int? Months = null,
    int? Weeks = null,
    int? Days = null,
    int? Hours = null,
    int? Minutes = null,
    int? Seconds = null)
{
    public bool IsEmpty =>
        Years is null && Months is null && Weeks is null && Days is null &&
        Hours is null && Minutes is null && Seconds is null;

    public string ToIsoString()
    {
        if (Weeks is { } weeks)
            return $"P{weeks.ToString(CultureInfo.InvariantCulture)}W";

        if (IsEmpty)
            return string.Empty;

        var builder = new StringBuilder("P");
        if (Years is { } years) builder.Append(years.ToString(CultureInfo.InvariantCulture)).Append('Y');
        if (Months is { } months) builder.Append(months.ToString(CultureInfo.InvariantCulture)).Append('M');
        if (Days is { } days) builder.Append(days.ToString(CultureInfo.InvariantCulture)).Append('D');

        if (Hours is not null || Minutes is not null || Seconds is not null)
        {
            builder.Append('T');
            if (Hours is { } hours) builder.Append(hours.ToString(CultureInfo.InvariantCulture)).Append('H');
            if (Minutes is { } minutes) builder.Append(minutes.ToString(CultureInfo.InvariantCulture)).Append('M');
            if (Seconds is { } seconds) builder.Append(seconds.ToString(CultureInfo.InvariantCulture)).Append('S');
        }

        return builder.ToString();
    }

    public static bool TryParse(string? text, out Iso8601Duration duration)
    {
        duration = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var span = text.Trim().AsSpan();
        if (span.Length < 3 || (span[0] != 'P' && span[0] != 'p'))
            return false;

        var body = span[1..];
        var tIndex = IndexOfIgnoreCase(body, 'T');
        if (tIndex < 0 && body.Length >= 2 && (body[^1] == 'W' || body[^1] == 'w'))
        {
            if (int.TryParse(body[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var weeks))
            {
                duration = new Iso8601Duration(Weeks: weeks);
                return true;
            }
            return false;
        }

        var datePart = tIndex >= 0 ? body[..tIndex] : body;
        var timePart = tIndex >= 0 ? body[(tIndex + 1)..] : ReadOnlySpan<char>.Empty;
        if (tIndex >= 0 && timePart.IsEmpty)
            return false;
        if (datePart.IsEmpty && timePart.IsEmpty)
            return false;

        int? years = null, months = null, days = null, hours = null, minutes = null, seconds = null;
        if (!TryParseIntegerPart(datePart, ['Y', 'M', 'D'], ref years, ref months, ref days))
            return false;
        if (!TryParseIntegerPart(timePart, ['H', 'M', 'S'], ref hours, ref minutes, ref seconds))
            return false;

        duration = new Iso8601Duration(years, months, null, days, hours, minutes, seconds);
        return !duration.IsEmpty;
    }

    public static bool IsValid(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var span = text.Trim().AsSpan();
        if (span[0] == '-')
            span = span[1..];
        if (span.Length < 3 || (span[0] != 'P' && span[0] != 'p'))
            return false;

        var body = span[1..];
        var tIndex = IndexOfIgnoreCase(body, 'T');
        if (tIndex < 0 && body.Length >= 2 && (body[^1] == 'W' || body[^1] == 'w'))
            return IsUnsignedDecimal(body[..^1], allowDecimal: true, out _);

        var datePart = tIndex >= 0 ? body[..tIndex] : body;
        var timePart = tIndex >= 0 ? body[(tIndex + 1)..] : ReadOnlySpan<char>.Empty;
        if (tIndex >= 0 && timePart.IsEmpty)
            return false;
        if (datePart.IsEmpty && timePart.IsEmpty)
            return false;

        var dateHasDecimal = false;
        if (!ValidatePart(datePart, ['Y', 'M', 'D'], allowTrailingDecimal: timePart.IsEmpty, out dateHasDecimal))
            return false;
        if (dateHasDecimal && !timePart.IsEmpty)
            return false;
        return ValidatePart(timePart, ['H', 'M', 'S'], allowTrailingDecimal: true, out _);
    }

    private static bool TryParseIntegerPart(
        ReadOnlySpan<char> part,
        ReadOnlySpan<char> units,
        ref int? first,
        ref int? second,
        ref int? third)
    {
        var index = 0;
        var minUnitOrder = 0;
        while (index < part.Length)
        {
            var digitsStart = index;
            while (index < part.Length && char.IsAsciiDigit(part[index]))
                index++;
            if (index == digitsStart || index >= part.Length)
                return false;

            var unit = char.ToUpperInvariant(part[index]);
            var unitOrder = units.IndexOf(unit);
            if (unitOrder < minUnitOrder)
                return false;

            if (!int.TryParse(part[digitsStart..index], NumberStyles.None, CultureInfo.InvariantCulture, out var value))
                return false;

            switch (unitOrder)
            {
                case 0: first = value; break;
                case 1: second = value; break;
                case 2: third = value; break;
            }

            minUnitOrder = unitOrder + 1;
            index++;
        }

        return true;
    }

    private static bool ValidatePart(
        ReadOnlySpan<char> part,
        ReadOnlySpan<char> units,
        bool allowTrailingDecimal,
        out bool hasDecimal)
    {
        hasDecimal = false;
        var index = 0;
        var minUnitOrder = 0;
        while (index < part.Length)
        {
            if (hasDecimal)
                return false;

            var numStart = index;
            while (index < part.Length && (char.IsAsciiDigit(part[index]) || part[index] is '.' or ','))
                index++;
            if (index == numStart || index >= part.Length)
                return false;

            var unit = char.ToUpperInvariant(part[index]);
            var unitOrder = units.IndexOf(unit);
            if (unitOrder < minUnitOrder)
                return false;

            var isLastInPart = index + 1 == part.Length;
            if (!IsUnsignedDecimal(part[numStart..index], allowTrailingDecimal && isLastInPart, out var componentHasDecimal))
                return false;

            hasDecimal |= componentHasDecimal;
            minUnitOrder = unitOrder + 1;
            index++;
        }

        return true;
    }

    private static bool IsUnsignedDecimal(ReadOnlySpan<char> span, bool allowDecimal, out bool hasDecimal)
    {
        hasDecimal = false;
        if (span.IsEmpty)
            return false;

        var digitsBefore = 0;
        var digitsAfter = 0;
        foreach (var ch in span)
        {
            if (char.IsAsciiDigit(ch))
            {
                if (hasDecimal) digitsAfter++;
                else digitsBefore++;
            }
            else if (ch is '.' or ',')
            {
                if (!allowDecimal || hasDecimal)
                    return false;
                hasDecimal = true;
            }
            else
            {
                return false;
            }
        }

        return digitsBefore > 0 && (!hasDecimal || digitsAfter > 0);
    }

    private static int IndexOfIgnoreCase(ReadOnlySpan<char> span, char target)
    {
        var upper = char.ToUpperInvariant(target);
        for (var i = 0; i < span.Length; i++)
        {
            if (char.ToUpperInvariant(span[i]) == upper)
                return i;
        }
        return -1;
    }
}

public sealed class Iso8601DurationEditor : Grid
{
    private const double TriggerWidth = 26;

    private readonly string _originalText;
    private readonly Control _placementTarget;
    private readonly AtomLineEdit _textInput;
    private readonly AtomIconButton _triggerButton;

    private AtomFlyout? _flyout;
    private TextBlock? _previewText;
    private AtomNumericUpDown? _yearsInput;
    private AtomNumericUpDown? _monthsInput;
    private AtomNumericUpDown? _weeksInput;
    private AtomNumericUpDown? _daysInput;
    private AtomNumericUpDown? _hoursInput;
    private AtomNumericUpDown? _minutesInput;
    private AtomNumericUpDown? _secondsInput;
    private bool _syncing;

    public Iso8601DurationEditor(string initialText, Control? placementTarget = null)
    {
        _originalText = initialText ?? string.Empty;
        _placementTarget = placementTarget ?? this;

        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        ColumnDefinitions = new ColumnDefinitions("*,Auto");
        ColumnSpacing = 0;

        _textInput = new AtomLineEdit
        {
            Text = _originalText,
            PlaceholderText = "P18Y",
            IsAllowClear = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(0),
            StyleVariant = InputControlStyleVariant.Borderless
        };
        _textInput.GotFocus += (_, _) => _textInput.CaretIndex = _textInput.Text?.Length ?? 0;
        _textInput.PropertyChanged += OnTextInputPropertyChanged;

        var pickerTip = UiText.Get(UiTextKey.IsoDurationPickerTip);
        _triggerButton = new AtomIconButton
        {
            Icon = new ClockCircleOutlined(),
            Width = TriggerWidth,
            MinWidth = 0,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        AutomationProperties.SetName(_triggerButton, pickerTip);
        ArcTooltip.SetTip(_triggerButton, pickerTip);
        _triggerButton.Click += (_, _) => TogglePicker();

        SetColumn(_textInput, 0);
        SetColumn(_triggerButton, 1);
        Children.Add(_textInput);
        Children.Add(_triggerButton);
    }

    public event Action? CommitRequested;
    public event Action? CancelRequested;

    public string Text
    {
        get => _textInput.Text ?? string.Empty;
        set => _textInput.Text = value ?? string.Empty;
    }

    public bool IsPickerOpen => _flyout?.IsOpen == true;

    internal AtomLineEdit InlineInput => _textInput;
    internal AtomFlyout? ActiveFlyout => _flyout;

    public void FocusInput(bool openPicker = false)
    {
        if (!this.IsAttachedToVisualTree())
            return;

        if (openPicker)
        {
            OpenPicker();
            return;
        }

        _textInput.Focus();
    }

    public void OpenPicker()
    {
        if (!this.IsAttachedToVisualTree())
            return;

        if (_flyout?.IsOpen == true)
            return;

        var content = BuildPickerContent();
        SyncFieldsFromText(_textInput.Text);

        var flyout = new AtomFlyout
        {
            Content = content,
            RequestedPlacement = PlacementMode.BottomEdgeAlignedLeft,
            IsArrowVisible = false,
            IsLightDismissEnabled = true,
            ShouldUseOverlayPopup = true,
        };
        _flyout = flyout;
        flyout.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_flyout, flyout))
                return;

            _flyout = null;
            ClearPickerReferences();
            if (this.IsAttachedToVisualTree())
                CommitRequested?.Invoke();
        };

        flyout.ShowAt(_placementTarget);

        var focusTarget = GetInitialFocusField();
        if (focusTarget != null)
            Dispatcher.UIThread.Post(() => focusTarget.Focus(), DispatcherPriority.Input);
    }

    public void ClosePicker()
    {
        if (_flyout != null)
        {
            var flyout = _flyout;
            _flyout = null;
            ClearPickerReferences();
            flyout.Hide();
        }
    }

    public string Commit()
    {
        ClosePicker();
        var input = _textInput.Text;
        if (input == _originalText)
            return _originalText;
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        var trimmed = input.Trim();
        return Iso8601Duration.IsValid(trimmed) ? trimmed.ToUpperInvariant() : _originalText;
    }

    public void Cancel()
    {
        ClosePicker();
        _textInput.Text = _originalText;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ClosePicker();
        base.OnDetachedFromVisualTree(e);
    }

    private void TogglePicker()
    {
        if (IsPickerOpen)
            ClosePicker();
        else
            OpenPicker();
    }

    private void OnTextInputPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TextBox.TextProperty && !_syncing)
            SyncFieldsFromText(e.NewValue as string);
    }

    private Control BuildPickerContent()
    {
        var title = new TextBlock
        {
            Text = UiText.Get(UiTextKey.IsoDurationTitle),
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = ThemeBrushes.Text,
            VerticalAlignment = VerticalAlignment.Center
        };

        _previewText = new TextBlock
        {
            Name = "PART_DurationPreview",
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = ThemeBrushes.Link,
            VerticalAlignment = VerticalAlignment.Center
        };
        var previewBadge = new Border
        {
            Background = ThemeBrushes.InfoFill,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 2),
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = _previewText
        };

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(0, 0, 0, 10)
        };
        SetColumn(title, 0);
        SetColumn(previewBadge, 1);
        header.Children.Add(title);
        header.Children.Add(previewBadge);

        _yearsInput = CreateUnitInput("PART_Years", isWeeks: false);
        _monthsInput = CreateUnitInput("PART_Months", isWeeks: false);
        _weeksInput = CreateUnitInput("PART_Weeks", isWeeks: true);
        _daysInput = CreateUnitInput("PART_Days", isWeeks: false);
        _hoursInput = CreateUnitInput("PART_Hours", isWeeks: false);
        _minutesInput = CreateUnitInput("PART_Minutes", isWeeks: false);
        _secondsInput = CreateUnitInput("PART_Seconds", isWeeks: false);

        var dateGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*,*"),
            ColumnSpacing = 8,
            Margin = new Thickness(0, 0, 0, 8)
        };
        AddLabeledField(dateGrid, 0, UiText.Get(UiTextKey.IsoDurationYears), _yearsInput);
        AddLabeledField(dateGrid, 1, UiText.Get(UiTextKey.IsoDurationMonths), _monthsInput);
        AddLabeledField(dateGrid, 2, UiText.Get(UiTextKey.IsoDurationWeeks), _weeksInput);
        AddLabeledField(dateGrid, 3, UiText.Get(UiTextKey.IsoDurationDays), _daysInput);

        var timeGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*"),
            ColumnSpacing = 8,
            Margin = new Thickness(0, 0, 0, 8)
        };
        AddLabeledField(timeGrid, 0, UiText.Get(UiTextKey.IsoDurationHours), _hoursInput);
        AddLabeledField(timeGrid, 1, UiText.Get(UiTextKey.IsoDurationMinutes), _minutesInput);
        AddLabeledField(timeGrid, 2, UiText.Get(UiTextKey.IsoDurationSeconds), _secondsInput);

        var hint = new TextBlock
        {
            Text = UiText.Get(UiTextKey.IsoDurationWeekHint),
            FontSize = 11,
            Foreground = ThemeBrushes.MutedText,
            Margin = new Thickness(0, 0, 0, 10)
        };

        var clearButton = new AtomButton
        {
            Name = "PART_ClearDurationButton",
            Content = UiText.Get(UiTextKey.IsoDurationClear),
            ButtonType = ButtonType.Default,
            SizeType = CustomizableSizeType.Small
        };
        clearButton.Click += (_, _) => ClearAllFields();

        var cancelButton = new AtomButton
        {
            Name = "PART_CancelDurationButton",
            Content = UiText.Get(UiTextKey.Cancel),
            ButtonType = ButtonType.Default,
            SizeType = CustomizableSizeType.Small
        };
        cancelButton.Click += (_, _) =>
        {
            ClosePicker();
            CancelRequested?.Invoke();
        };

        var confirmButton = new AtomButton
        {
            Name = "PART_ConfirmDurationButton",
            Content = UiText.Get(UiTextKey.Confirm),
            Color = ButtonColor.Default,
            Variant = ButtonVariant.Solid,
            SizeType = CustomizableSizeType.Small
        };
        confirmButton.Click += (_, _) =>
        {
            ClosePicker();
            CommitRequested?.Invoke();
        };

        var rightButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 6
        };
        rightButtons.Children.Add(cancelButton);
        rightButtons.Children.Add(confirmButton);

        var footer = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*")
        };
        SetColumn(clearButton, 0);
        SetColumn(rightButtons, 1);
        footer.Children.Add(clearButton);
        footer.Children.Add(rightButtons);

        var root = new StackPanel
        {
            Width = 340,
            Margin = new Thickness(4)
        };
        root.Children.Add(header);
        root.Children.Add(dateGrid);
        root.Children.Add(timeGrid);
        root.Children.Add(hint);
        root.Children.Add(footer);
        root.KeyDown += OnPickerKeyDown;
        return root;
    }

    private AtomNumericUpDown CreateUnitInput(string name, bool isWeeks)
    {
        var input = new AtomNumericUpDown
        {
            Name = name,
            Minimum = 0m,
            Maximum = 999999m,
            Increment = 1m,
            FormatString = "0",
            ParsingNumberStyle = NumberStyles.Integer,
            NumberFormat = CultureInfo.InvariantCulture.NumberFormat,
            PlaceholderText = "0",
            IsAllowClear = true,
            SizeType = CustomizableSizeType.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        input.ValueChanged += (_, _) => OnUnitFieldChanged(isWeeks);
        return input;
    }

    private static void AddLabeledField(Grid container, int column, string labelText, Control input)
    {
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(new TextBlock
        {
            Text = labelText,
            FontSize = 11,
            Foreground = ThemeBrushes.MutedText
        });
        stack.Children.Add(input);
        SetColumn(stack, column);
        container.Children.Add(stack);
    }

    private void OnPickerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            ClosePicker();
            CancelRequested?.Invoke();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && e.Source is not Button)
        {
            ClosePicker();
            CommitRequested?.Invoke();
            e.Handled = true;
        }
    }

    private void OnUnitFieldChanged(bool changedWeeks)
    {
        if (_syncing)
            return;

        _syncing = true;
        try
        {
            if (changedWeeks && _weeksInput?.Value is not null)
            {
                SetUnitValue(_yearsInput, null);
                SetUnitValue(_monthsInput, null);
                SetUnitValue(_daysInput, null);
                SetUnitValue(_hoursInput, null);
                SetUnitValue(_minutesInput, null);
                SetUnitValue(_secondsInput, null);
            }
            else if (!changedWeeks && HasNonWeekValue())
            {
                SetUnitValue(_weeksInput, null);
            }

            var formatted = ReadDurationFromFields().ToIsoString();
            _textInput.Text = formatted;
            UpdatePreview(formatted);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void ClearAllFields()
    {
        _syncing = true;
        try
        {
            SetUnitValue(_yearsInput, null);
            SetUnitValue(_monthsInput, null);
            SetUnitValue(_weeksInput, null);
            SetUnitValue(_daysInput, null);
            SetUnitValue(_hoursInput, null);
            SetUnitValue(_minutesInput, null);
            SetUnitValue(_secondsInput, null);
            _textInput.Text = string.Empty;
            UpdatePreview(string.Empty);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void SyncFieldsFromText(string? text)
    {
        _syncing = true;
        try
        {
            if (Iso8601Duration.TryParse(text, out var duration))
            {
                SetUnitValue(_yearsInput, duration.Years);
                SetUnitValue(_monthsInput, duration.Months);
                SetUnitValue(_weeksInput, duration.Weeks);
                SetUnitValue(_daysInput, duration.Days);
                SetUnitValue(_hoursInput, duration.Hours);
                SetUnitValue(_minutesInput, duration.Minutes);
                SetUnitValue(_secondsInput, duration.Seconds);
                UpdatePreview(duration.ToIsoString());
            }
            else if (string.IsNullOrWhiteSpace(text))
            {
                SetUnitValue(_yearsInput, null);
                SetUnitValue(_monthsInput, null);
                SetUnitValue(_weeksInput, null);
                SetUnitValue(_daysInput, null);
                SetUnitValue(_hoursInput, null);
                SetUnitValue(_minutesInput, null);
                SetUnitValue(_secondsInput, null);
                UpdatePreview(string.Empty);
            }
            else
            {
                UpdatePreview(text.Trim());
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private Iso8601Duration ReadDurationFromFields() => new(
        ReadUnitValue(_yearsInput),
        ReadUnitValue(_monthsInput),
        ReadUnitValue(_weeksInput),
        ReadUnitValue(_daysInput),
        ReadUnitValue(_hoursInput),
        ReadUnitValue(_minutesInput),
        ReadUnitValue(_secondsInput));

    private bool HasNonWeekValue() =>
        _yearsInput?.Value is not null ||
        _monthsInput?.Value is not null ||
        _daysInput?.Value is not null ||
        _hoursInput?.Value is not null ||
        _minutesInput?.Value is not null ||
        _secondsInput?.Value is not null;

    private static int? ReadUnitValue(AtomNumericUpDown? input) =>
        input?.Value is { } value ? (int)decimal.Truncate(value) : null;

    private static void SetUnitValue(AtomNumericUpDown? input, int? value)
    {
        if (input != null)
            input.Value = value;
    }

    private void UpdatePreview(string text)
    {
        if (_previewText != null)
            _previewText.Text = string.IsNullOrWhiteSpace(text) ? "—" : text;
    }

    private AtomNumericUpDown? GetInitialFocusField()
    {
        if (_yearsInput?.Value is not null) return _yearsInput;
        if (_monthsInput?.Value is not null) return _monthsInput;
        if (_weeksInput?.Value is not null) return _weeksInput;
        if (_daysInput?.Value is not null) return _daysInput;
        if (_hoursInput?.Value is not null) return _hoursInput;
        if (_minutesInput?.Value is not null) return _minutesInput;
        if (_secondsInput?.Value is not null) return _secondsInput;
        return _yearsInput;
    }

    private void ClearPickerReferences()
    {
        _previewText = null;
        _yearsInput = null;
        _monthsInput = null;
        _weeksInput = null;
        _daysInput = null;
        _hoursInput = null;
        _minutesInput = null;
        _secondsInput = null;
    }
}

public class DataGridIso8601DurationColumn : DataGridBoundColumn
{
    public static readonly StyledProperty<double> FontSizeProperty =
        AvaloniaProperty.Register<DataGridIso8601DurationColumn, double>(nameof(FontSize), 13);
    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<DataGridIso8601DurationColumn, IBrush?>(
            nameof(Foreground), DataGridColumn.DefaultCellTextForeground);
    public static readonly StyledProperty<bool> ShowToolTipProperty =
        AvaloniaProperty.Register<DataGridIso8601DurationColumn, bool>(nameof(ShowToolTip));

    public double FontSize { get => GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public bool ShowToolTip { get => GetValue(ShowToolTipProperty); set => SetValue(ShowToolTipProperty, value); }

    public DataGridIso8601DurationColumn()
    {
        BindingTarget = TextBox.TextProperty;
    }

    internal override DataGridCellIconKind GetCellTrailingIcon(object? dataItem) => DataGridCellIconKind.Clock;

    internal override double GetCellFontSize() => FontSize;

    internal override IBrush GetCellForeground() => Foreground ?? DataGridColumn.DefaultCellTextForeground;

    internal override TextTrimming GetCellTextTrimming() => TextTrimming.CharacterEllipsis;

    internal override bool ShowCellToolTip => ShowToolTip;

    internal override bool ShouldBeginEditOnSingleClick(DataGridCell cell, PointerPressedEventArgs e) =>
        ShouldBeginEditOnSingleClick(cell.DataItem, e.GetPosition(cell).X, cell.Bounds.Width);

    internal override bool ShouldBeginEditOnSingleClick(object? dataItem, double localX, double cellWidth) =>
        localX >= Math.Max(0, cellWidth - 28);

    public override Control GenerateElement(DataGridCell cell, object? dataItem)
    {
        var textBlock = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0),
            FontSize = FontSize,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        if (Foreground != null)
            textBlock.Foreground = Foreground;

        if (Binding != null && dataItem != null)
        {
            var binding = CloneBinding(Binding);
            if (binding is Binding dataBinding)
                dataBinding.Mode = BindingMode.OneWay;
            textBlock.Bind(TextBlock.TextProperty, binding);
            if (ShowToolTip)
                ArcTooltip.SetTip(textBlock, DataGridTextColumn.CreateTextToolTip(textBlock));
        }
        else if (dataItem != null && !string.IsNullOrWhiteSpace(BindingPath))
        {
            var property = dataItem.GetType().GetProperty(BindingPath);
            textBlock.Text = property?.GetValue(dataItem)?.ToString() ?? string.Empty;
        }
        else if (dataItem != null)
        {
            textBlock.Text = dataItem.ToString();
        }

        var icon = new DataGridCellIcon(DataGridCellIconKind.Clock);

        var panel = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        Grid.SetColumn(textBlock, 0);
        Grid.SetColumn(icon, 1);
        panel.Children.Add(textBlock);
        panel.Children.Add(icon);
        return panel;
    }

    internal override bool TryUpdateElement(DataGridCell cell, Control element, object? dataItem)
    {
        return Binding != null && dataItem != null && element is Grid;
    }

    protected override Control? GenerateEditingElementDirect(DataGridCell cell, object? dataItem)
    {
        var initialText = string.Empty;
        if (dataItem != null && !string.IsNullOrWhiteSpace(BindingPath))
        {
            var property = dataItem.GetType().GetProperty(BindingPath);
            initialText = property?.GetValue(dataItem)?.ToString() ?? string.Empty;
        }

        return CreateEditor(cell, initialText);
    }

    public override Control? GenerateEditingElement(DataGridCell cell, object? dataItem) =>
        GenerateEditingElementDirect(cell, dataItem);

    internal override bool SupportsTextInput => true;

    internal override bool UseTabularNumbers => true;

    internal override TextBox? GetTextInputEditor(Control editingElement) =>
        (editingElement as Iso8601DurationEditor)?.InlineInput;

    public override object? PrepareCellForEdit(Control editingElement, RoutedEventArgs? editingEventArgs)
    {
        if (editingElement is not Iso8601DurationEditor editor)
            return null;

        var originalText = editor.Text;
        if (editingEventArgs is not TextInputEventArgs)
            Dispatcher.UIThread.Post(() => editor.FocusInput(openPicker: true), DispatcherPriority.Loaded);
        return originalText;
    }

    public override void CancelCellEdit(Control editingElement, object? uneditedValue)
    {
        if (editingElement is Iso8601DurationEditor editor)
            editor.Cancel();
    }

    public override object? CommitCellEdit(Control editingElement) =>
        editingElement is Iso8601DurationEditor editor ? editor.Commit() : null;

    internal static Iso8601DurationEditor CreateEditor(DataGridCell cell, string initialText)
    {
        var editor = new Iso8601DurationEditor(initialText, cell);
        editor.CommitRequested += () =>
        {
            if (cell.IsEditing)
                cell.OwningRow?.OwningGrid?.CommitEdit();
        };
        editor.CancelRequested += () =>
        {
            if (cell.IsEditing)
                cell.OwningRow?.OwningGrid?.CancelEdit();
        };
        return editor;
    }
}
