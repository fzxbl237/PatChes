using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Input;

namespace PatChes.Controls.Toggles;

/// <summary>
/// One segment of a <see cref="SegmentedControl"/> (ported from the Arc segmented item): a press is answered on release
/// inside the segment, Space or Enter selects the focused one, and the group keeps the selection — the segment only
/// mirrors it through <see cref="IsSelected"/> (<c>:selected</c>). Segments never scale or change weight; only the
/// shared pill moves and the label color follows.
/// </summary>
[PseudoClasses(SelectedPseudoClass, PressedPseudoClass)]
public class SegmentedControlItem : ContentControl
{
    public const string SelectedPseudoClass = ":selected";
    public const string PressedPseudoClass = ":pressed";

    public static readonly StyledProperty<bool> IsSelectedProperty =
        SelectingItemsControl.IsSelectedProperty.AddOwner<SegmentedControlItem>();

    /// <summary>Optional content after the label, such as a badge or a count.</summary>
    public static readonly StyledProperty<object?> AccessoryProperty =
        AvaloniaProperty.Register<SegmentedControlItem, object?>(nameof(Accessory));

    private IPointer? _pressPointer;
    internal IDisposable? LabelBinding { get; set; }

    static SegmentedControlItem()
    {
        FocusableProperty.OverrideDefaultValue<SegmentedControlItem>(true);
    }

    public bool IsSelected
    {
        get => GetValue(IsSelectedProperty);
        set => SetValue(IsSelectedProperty, value);
    }

    /// <inheritdoc cref="AccessoryProperty"/>
    public object? Accessory
    {
        get => GetValue(AccessoryProperty);
        set => SetValue(AccessoryProperty, value);
    }

    private SelectingItemsControl? Owner => ItemsControl.ItemsControlFromItemContainer(this) as SelectingItemsControl;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsSelectedProperty)
        {
            PseudoClasses.Set(SelectedPseudoClass, IsSelected);
        }
        else if (change.Property == IsEffectivelyEnabledProperty && !IsEffectivelyEnabled)
        {
            EndPress();
        }
    }

    /// <summary>Selects this segment through its owner (click, Space, Enter, automation).</summary>
    public void Select()
    {
        if (!IsEffectivelyEnabled || Owner is not { } owner)
        {
            return;
        }

        var index = owner.IndexFromContainer(this);
        if (index >= 0)
        {
            owner.SelectedIndex = index;
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.Handled || !IsEffectivelyEnabled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _pressPointer = e.Pointer;
        e.Pointer.Capture(this);
        PseudoClasses.Set(PressedPseudoClass, true);
        // Pointer focus never shows the ring (focus-visible stays off).
        Focus(NavigationMethod.Pointer);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pressPointer is null || e.Pointer != _pressPointer)
        {
            return;
        }

        var inside = new Rect(Bounds.Size).Contains(e.GetPosition(this));
        EndPress();
        e.Pointer.Capture(null);
        if (inside)
        {
            Select();
        }

        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndPress();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!e.Handled && (e.Key == Key.Space || e.Key == Key.Enter) && IsEffectivelyEnabled)
        {
            Select();
            e.Handled = true;
        }

        base.OnKeyDown(e);
    }

    private void EndPress()
    {
        _pressPointer = null;
        PseudoClasses.Set(PressedPseudoClass, false);
    }
}
