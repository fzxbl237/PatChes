using System;
using Avalonia;
using Avalonia.Controls;

namespace PatChes.Controls.Toggles;

/// <summary>
/// One option of a <see cref="SegmentedControl"/> (ported from the Arc segment): a short label, the value it reports
/// as the control's selection, an optional accessory after the label, and a disabled flag. Keep the label short:
/// segments never wrap or shrink.
/// </summary>
public class SegmentedOption : AvaloniaObject
{
    /// <summary>The value reported as the control's <c>SelectedValue</c>.</summary>
    public static readonly StyledProperty<object?> ValueProperty =
        AvaloniaProperty.Register<SegmentedOption, object?>(nameof(Value));

    /// <summary>Segment text; falls back to <see cref="Value"/>.</summary>
    public static readonly StyledProperty<string?> LabelProperty =
        AvaloniaProperty.Register<SegmentedOption, string?>(nameof(Label));

    /// <summary>Optional content after the label, such as a badge or a count.</summary>
    public static readonly StyledProperty<object?> AccessoryProperty =
        AvaloniaProperty.Register<SegmentedOption, object?>(nameof(Accessory));

    /// <summary>A disabled segment cannot be selected and is skipped by the arrow keys.</summary>
    public static readonly StyledProperty<bool> IsDisabledProperty =
        AvaloniaProperty.Register<SegmentedOption, bool>(nameof(IsDisabled));

    internal UiTextKey? LabelResource { get; init; }

    internal Func<PathIcon>? IconFactory { get; init; }

    internal static SegmentedOption Localized(object value, UiTextKey key) =>
        new(value) { LabelResource = key };

    internal static SegmentedOption LocalizedIcon(object value, Func<PathIcon> iconFactory, UiTextKey key) =>
        new(value) { IconFactory = iconFactory, LabelResource = key };

    public SegmentedOption()
    {
    }

    public SegmentedOption(object? value, string? label = null, object? accessory = null)
    {
        Value = value;
        Label = label;
        Accessory = accessory;
    }

    /// <inheritdoc cref="ValueProperty"/>
    public object? Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    /// <inheritdoc cref="LabelProperty"/>
    public string? Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    /// <inheritdoc cref="AccessoryProperty"/>
    public object? Accessory { get => GetValue(AccessoryProperty); set => SetValue(AccessoryProperty, value); }

    /// <inheritdoc cref="IsDisabledProperty"/>
    public bool IsDisabled { get => GetValue(IsDisabledProperty); set => SetValue(IsDisabledProperty, value); }

    public override string ToString() => Label ?? Value?.ToString() ?? string.Empty;
}
