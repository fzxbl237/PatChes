using System;
using System.Globalization;
using System.Text.RegularExpressions;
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
using Pinnacle21.Validator.Temporal;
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

public readonly record struct Iso8601Date(
    int? Year = null,
    int? Month = null,
    int? Day = null)
{
    private static readonly Regex PartialDatePattern = new(
        @"\A" + CdiscDateTime.DateRegex + @"\z",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(2));

    public bool IsEmpty => Year is null && Month is null && Day is null;

    public static int MaxDayFor(int? year, int? month)
    {
        if (month is not { } m || m is < 1 or > 12)
            return 31;

        var effectiveYear = year is >= 1 and <= 9999 ? year.Value : 2024;
        return DateTime.DaysInMonth(effectiveYear, m);
    }

    public string ToIsoString()
    {
        if (IsEmpty)
            return string.Empty;

        if (Day is { } day)
        {
            var yearPart = Year is { } y ? y.ToString("D4", CultureInfo.InvariantCulture) : "-";
            var monthPart = Month is { } m ? m.ToString("D2", CultureInfo.InvariantCulture) : "-";
            return $"{yearPart}-{monthPart}-{day.ToString("D2", CultureInfo.InvariantCulture)}";
        }

        if (Month is { } month)
        {
            var yearPart = Year is { } y ? y.ToString("D4", CultureInfo.InvariantCulture) : "-";
            return $"{yearPart}-{month.ToString("D2", CultureInfo.InvariantCulture)}";
        }

        return Year!.Value.ToString("D4", CultureInfo.InvariantCulture);
    }

    public static bool TryParse(string? text, out Iso8601Date date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var trimmed = text.Trim();
        var match = PartialDatePattern.Match(trimmed);
        if (!match.Success)
            return false;

        var yearGroup = match.Groups["year"];
        var monthGroup = match.Groups["month"];
        var dayGroup = match.Groups["day"];

        // Trailing missing placeholders (e.g. "2026--", "2026-01--") are invalid; omit trailing missing parts instead.
        if (dayGroup.Success && dayGroup.Value == "-")
            return false;
        if (!dayGroup.Success && monthGroup.Success && monthGroup.Value == "-")
            return false;

        int? year = yearGroup.Success && yearGroup.Value != "-"
            ? int.Parse(yearGroup.Value, CultureInfo.InvariantCulture)
            : null;
        int? month = monthGroup.Success && monthGroup.Value != "-"
            ? int.Parse(monthGroup.Value, CultureInfo.InvariantCulture)
            : null;
        int? day = dayGroup.Success && dayGroup.Value != "-"
            ? int.Parse(dayGroup.Value, CultureInfo.InvariantCulture)
            : null;

        if (year is null && month is null && day is null)
            return false;
        if (year is < 1 or > 9999)
            return false;
        if (month is < 1 or > 12)
            return false;
        if (day is { } d && (d < 1 || d > MaxDayFor(year, month)))
            return false;

        date = new Iso8601Date(year, month, day);
        return true;
    }

    public static bool IsValid(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var trimmed = text.Trim();
        if (TryParse(trimmed, out _))
            return true;

        var tIndex = trimmed.IndexOf('T');
        if (tIndex <= 0)
            return false;

        var datePart = trimmed[..tIndex];
        if (!TryParse(datePart, out _))
            return false;

        var parsed = CdiscDateTime.Parse(trimmed);
        return parsed is { IsDateProvided: true, IsTimeProvided: true } &&
               (parsed.Hour is not null || parsed.Minute is not null || parsed.Second is not null);
    }
}

public sealed class Iso8601DateEditor : Grid
{
    private const double TriggerWidth = 26;
    private static readonly string[] WeekdayHeaders = ["Su", "Mo", "Tu", "We", "Th", "Fr", "Sa"];

    private readonly string _originalText;
    private readonly Control _placementTarget;
    private readonly AtomLineEdit _textInput;
    private readonly AtomIconButton _triggerButton;

    private AtomFlyout? _flyout;
    private TextBlock? _previewText;
    private AtomNumericUpDown? _yearInput;
    private AtomNumericUpDown? _monthInput;
    private AtomNumericUpDown? _dayInput;
    private TextBlock? _calendarHeaderText;
    private Grid? _calendarDaysGrid;
    private int _viewYear;
    private int _viewMonth;
    private bool _syncing;

    public Iso8601DateEditor(string initialText, Control? placementTarget = null)
    {
        _originalText = initialText ?? string.Empty;
        _placementTarget = placementTarget ?? this;

        var today = DateTime.Today;
        _viewYear = today.Year;
        _viewMonth = today.Month;

        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        ColumnDefinitions = new ColumnDefinitions("*,Auto");
        ColumnSpacing = 0;

        _textInput = new AtomLineEdit
        {
            Text = _originalText,
            PlaceholderText = "YYYY-MM-DD",
            IsAllowClear = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(0),
            StyleVariant = InputControlStyleVariant.Borderless
        };
        _textInput.GotFocus += (_, _) => _textInput.CaretIndex = _textInput.Text?.Length ?? 0;
        _textInput.PropertyChanged += OnTextInputPropertyChanged;

        var pickerTip = UiText.Get(UiTextKey.IsoDatePickerTip);
        _triggerButton = new AtomIconButton
        {
            Icon = new CalendarOutlined(),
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

        var focusTarget = _yearInput;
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
        return Iso8601Date.IsValid(trimmed) ? trimmed : _originalText;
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
            Text = UiText.Get(UiTextKey.IsoDateTitle),
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = ThemeBrushes.Text,
            VerticalAlignment = VerticalAlignment.Center
        };

        _previewText = new TextBlock
        {
            Name = "PART_DatePreview",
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

        _yearInput = CreatePartInput("PART_Year", 1900m, 9999m, "0", "----");
        _monthInput = CreatePartInput("PART_Month", 1m, 12m, "00", "--");
        _dayInput = CreatePartInput("PART_Day", 1m, 31m, "00", "--");

        var partsGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("1.35*,*,*"),
            ColumnSpacing = 8,
            Margin = new Thickness(0, 0, 0, 8)
        };
        AddLabeledField(partsGrid, 0, UiText.Get(UiTextKey.IsoDateYear), _yearInput);
        AddLabeledField(partsGrid, 1, UiText.Get(UiTextKey.IsoDateMonth), _monthInput);
        AddLabeledField(partsGrid, 2, UiText.Get(UiTextKey.IsoDateDay), _dayInput);

        var calendarBorder = BuildCalendarPanel();

        var hint = new TextBlock
        {
            Text = UiText.Get(UiTextKey.IsoDatePartialHint),
            FontSize = 11,
            Foreground = ThemeBrushes.MutedText,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 10)
        };

        var todayButton = new AtomButton
        {
            Name = "PART_TodayDateButton",
            Content = UiText.Get(UiTextKey.IsoDateToday),
            ButtonType = ButtonType.Default,
            SizeType = CustomizableSizeType.Small
        };
        todayButton.Click += (_, _) => SelectDate(DateOnly.FromDateTime(DateTime.Today));

        var clearButton = new AtomButton
        {
            Name = "PART_ClearDateButton",
            Content = UiText.Get(UiTextKey.IsoDurationClear),
            ButtonType = ButtonType.Default,
            SizeType = CustomizableSizeType.Small
        };
        clearButton.Click += (_, _) => ClearAllFields();

        var cancelButton = new AtomButton
        {
            Name = "PART_CancelDateButton",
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
            Name = "PART_ConfirmDateButton",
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

        var leftButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6
        };
        leftButtons.Children.Add(todayButton);
        leftButtons.Children.Add(clearButton);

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
        SetColumn(leftButtons, 0);
        SetColumn(rightButtons, 1);
        footer.Children.Add(leftButtons);
        footer.Children.Add(rightButtons);

        var root = new StackPanel
        {
            Width = 310,
            Margin = new Thickness(4)
        };
        root.Children.Add(header);
        root.Children.Add(partsGrid);
        root.Children.Add(calendarBorder);
        root.Children.Add(hint);
        root.Children.Add(footer);
        root.KeyDown += OnPickerKeyDown;
        return root;
    }

    private Border BuildCalendarPanel()
    {
        var prevMonth = new AtomButton
        {
            Name = "PART_PrevMonthButton",
            Content = "‹",
            ButtonType = ButtonType.Text,
            SizeType = CustomizableSizeType.Small,
            Width = 24,
            Padding = new Thickness(0)
        };
        prevMonth.Click += (_, _) => ShiftCalendarMonth(-1);

        var nextMonth = new AtomButton
        {
            Name = "PART_NextMonthButton",
            Content = "›",
            ButtonType = ButtonType.Text,
            SizeType = CustomizableSizeType.Small,
            Width = 24,
            Padding = new Thickness(0)
        };
        nextMonth.Click += (_, _) => ShiftCalendarMonth(1);

        _calendarHeaderText = new TextBlock
        {
            Name = "PART_CalendarHeader",
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = ThemeBrushes.Text,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var navRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Margin = new Thickness(0, 0, 0, 6)
        };
        SetColumn(prevMonth, 0);
        SetColumn(_calendarHeaderText, 1);
        SetColumn(nextMonth, 2);
        navRow.Children.Add(prevMonth);
        navRow.Children.Add(_calendarHeaderText);
        navRow.Children.Add(nextMonth);

        var weekdayRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*,*,*,*,*"),
            Margin = new Thickness(0, 0, 0, 4)
        };
        for (var i = 0; i < WeekdayHeaders.Length; i++)
        {
            var label = new TextBlock
            {
                Text = WeekdayHeaders[i],
                FontSize = 11,
                Foreground = ThemeBrushes.MutedText,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            SetColumn(label, i);
            weekdayRow.Children.Add(label);
        }

        _calendarDaysGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*,*,*,*,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,Auto"),
            RowSpacing = 2,
            ColumnSpacing = 2
        };

        var stack = new StackPanel();
        stack.Children.Add(navRow);
        stack.Children.Add(weekdayRow);
        stack.Children.Add(_calendarDaysGrid);

        return new Border
        {
            BorderBrush = ThemeBrushes.Divider,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6),
            Child = stack
        };
    }

    private AtomNumericUpDown CreatePartInput(string name, decimal min, decimal max, string format, string placeholder)
    {
        var input = new AtomNumericUpDown
        {
            Name = name,
            Minimum = min,
            Maximum = max,
            Increment = 1m,
            FormatString = format,
            ParsingNumberStyle = NumberStyles.Integer,
            NumberFormat = CultureInfo.InvariantCulture.NumberFormat,
            PlaceholderText = placeholder,
            IsAllowClear = true,
            SizeType = CustomizableSizeType.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        input.ValueChanged += (_, _) => OnPartFieldChanged();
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

    private void OnPartFieldChanged()
    {
        if (_syncing)
            return;

        _syncing = true;
        try
        {
            var year = ReadPartValue(_yearInput);
            var month = ReadPartValue(_monthInput);
            var maxDay = Iso8601Date.MaxDayFor(year, month);
            if (_dayInput != null)
            {
                _dayInput.Maximum = maxDay;
                if (_dayInput.Value is { } dayValue && dayValue > maxDay)
                    _dayInput.Value = maxDay;
            }

            if (year is { } y)
                _viewYear = y;
            if (month is { } m)
                _viewMonth = m;

            var date = ReadDateFromFields();
            var formatted = date.ToIsoString();
            _textInput.Text = formatted;
            UpdatePreview(formatted);
            RebuildCalendarDays(date);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void SelectDate(DateOnly selected)
    {
        _syncing = true;
        try
        {
            _viewYear = selected.Year;
            _viewMonth = selected.Month;
            SetPartValue(_yearInput, selected.Year);
            SetPartValue(_monthInput, selected.Month);
            if (_dayInput != null)
                _dayInput.Maximum = DateTime.DaysInMonth(selected.Year, selected.Month);
            SetPartValue(_dayInput, selected.Day);

            var date = new Iso8601Date(selected.Year, selected.Month, selected.Day);
            var formatted = date.ToIsoString();
            _textInput.Text = formatted;
            UpdatePreview(formatted);
            RebuildCalendarDays(date);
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
            SetPartValue(_yearInput, null);
            SetPartValue(_monthInput, null);
            if (_dayInput != null)
                _dayInput.Maximum = 31;
            SetPartValue(_dayInput, null);
            _textInput.Text = string.Empty;
            UpdatePreview(string.Empty);
            RebuildCalendarDays(default);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void ShiftCalendarMonth(int delta)
    {
        var anchor = new DateOnly(_viewYear, _viewMonth, 1).AddMonths(delta);
        if (anchor.Year is < 1900 or > 9999)
            return;

        _viewYear = anchor.Year;
        _viewMonth = anchor.Month;
        RebuildCalendarDays(ReadDateFromFields());
    }

    private void SyncFieldsFromText(string? text)
    {
        _syncing = true;
        try
        {
            if (Iso8601Date.TryParse(text, out var date))
            {
                if (date.Year is { } y) _viewYear = y;
                if (date.Month is { } m) _viewMonth = m;
                SetPartValue(_yearInput, date.Year);
                SetPartValue(_monthInput, date.Month);
                if (_dayInput != null)
                    _dayInput.Maximum = Iso8601Date.MaxDayFor(date.Year, date.Month);
                SetPartValue(_dayInput, date.Day);
                var formatted = date.ToIsoString();
                UpdatePreview(formatted);
                RebuildCalendarDays(date);
            }
            else if (string.IsNullOrWhiteSpace(text))
            {
                SetPartValue(_yearInput, null);
                SetPartValue(_monthInput, null);
                if (_dayInput != null)
                    _dayInput.Maximum = 31;
                SetPartValue(_dayInput, null);
                UpdatePreview(string.Empty);
                RebuildCalendarDays(default);
            }
            else
            {
                UpdatePreview(text.Trim());
                RebuildCalendarDays(default);
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void RebuildCalendarDays(Iso8601Date selected)
    {
        if (_calendarHeaderText == null || _calendarDaysGrid == null)
            return;

        _calendarHeaderText.Text = $"{_viewYear:D4}-{_viewMonth:D2}";
        _calendarDaysGrid.Children.Clear();

        var firstDay = new DateOnly(_viewYear, _viewMonth, 1);
        var startOffset = (int)firstDay.DayOfWeek;
        var daysInMonth = DateTime.DaysInMonth(_viewYear, _viewMonth);

        for (var day = 1; day <= daysInMonth; day++)
        {
            var slot = startOffset + day - 1;
            var row = slot / 7;
            var col = slot % 7;
            var currentDay = day;
            var isSelected = selected.Year == _viewYear && selected.Month == _viewMonth && selected.Day == currentDay;

            var button = new AtomButton
            {
                Name = $"PART_Day_{currentDay}",
                Content = currentDay.ToString(CultureInfo.InvariantCulture),
                ButtonType = isSelected ? ButtonType.Default : ButtonType.Text,
                Color = isSelected ? ButtonColor.Default : null,
                Variant = isSelected ? ButtonVariant.Solid : null,
                SizeType = CustomizableSizeType.Small,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(0, 2),
                MinWidth = 0
            };
            button.Click += (_, _) => SelectDate(new DateOnly(_viewYear, _viewMonth, currentDay));
            SetRow(button, row);
            SetColumn(button, col);
            _calendarDaysGrid.Children.Add(button);
        }
    }

    private Iso8601Date ReadDateFromFields() => new(
        ReadPartValue(_yearInput),
        ReadPartValue(_monthInput),
        ReadPartValue(_dayInput));

    private static int? ReadPartValue(AtomNumericUpDown? input) =>
        input?.Value is { } value ? (int)decimal.Truncate(value) : null;

    private static void SetPartValue(AtomNumericUpDown? input, int? value)
    {
        if (input != null)
            input.Value = value;
    }

    private void UpdatePreview(string text)
    {
        if (_previewText != null)
            _previewText.Text = string.IsNullOrWhiteSpace(text) ? "—" : text;
    }

    private void ClearPickerReferences()
    {
        _previewText = null;
        _yearInput = null;
        _monthInput = null;
        _dayInput = null;
        _calendarHeaderText = null;
        _calendarDaysGrid = null;
    }
}

public class DataGridIso8601DateColumn : DataGridBoundColumn
{
    public static readonly StyledProperty<double> FontSizeProperty =
        AvaloniaProperty.Register<DataGridIso8601DateColumn, double>(nameof(FontSize), 13);
    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<DataGridIso8601DateColumn, IBrush?>(
            nameof(Foreground), DataGridColumn.DefaultCellTextForeground);
    public static readonly StyledProperty<bool> ShowToolTipProperty =
        AvaloniaProperty.Register<DataGridIso8601DateColumn, bool>(nameof(ShowToolTip));

    public double FontSize { get => GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public bool ShowToolTip { get => GetValue(ShowToolTipProperty); set => SetValue(ShowToolTipProperty, value); }

    public DataGridIso8601DateColumn()
    {
        BindingTarget = TextBox.TextProperty;
    }

    internal override DataGridCellIconKind GetCellTrailingIcon(object? dataItem) => DataGridCellIconKind.Calendar;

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

        var icon = new DataGridCellIcon(DataGridCellIconKind.Calendar);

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
        (editingElement as Iso8601DateEditor)?.InlineInput;

    public override object? PrepareCellForEdit(Control editingElement, RoutedEventArgs? editingEventArgs)
    {
        if (editingElement is not Iso8601DateEditor editor)
            return null;

        var originalText = editor.Text;
        if (editingEventArgs is not TextInputEventArgs)
            Dispatcher.UIThread.Post(() => editor.FocusInput(openPicker: true), DispatcherPriority.Loaded);
        return originalText;
    }

    public override void CancelCellEdit(Control editingElement, object? uneditedValue)
    {
        if (editingElement is Iso8601DateEditor editor)
            editor.Cancel();
    }

    public override object? CommitCellEdit(Control editingElement) =>
        editingElement is Iso8601DateEditor editor ? editor.Commit() : null;

    internal static Iso8601DateEditor CreateEditor(DataGridCell cell, string initialText)
    {
        var editor = new Iso8601DateEditor(initialText, cell);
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
