using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Input;
using ArcTooltip = PatChes.Controls.Arc.Tooltip;

namespace PatChes.Controls.Buttons;

/// <summary>
/// One segment of a <see cref="ButtonGroup"/> (ported from the Arc button group): icon and label, or the icon alone
/// (<see cref="IsIconOnly"/>, the label moves to the accessible name and a tooltip). <see cref="IsDisabled"/> keeps the
/// segment focusable (aria-disabled) but swallows activation; <see cref="IsDanger"/> marks a destructive action.
/// </summary>
[PseudoClasses(IconOnlyPseudoClass, HasIconPseudoClass, VerticalPseudoClass, SmallPseudoClass, SolidPseudoClass,
    JoinedPseudoClass, QuietPseudoClass, ActivePseudoClass, InertPseudoClass, DangerPseudoClass)]
public class ButtonGroupItem : Button
{
    public const string IconOnlyPseudoClass = ":icon-only";
    public const string HasIconPseudoClass = ":has-icon";
    public const string VerticalPseudoClass = ":vertical";
    public const string SmallPseudoClass = ":small";
    public const string SolidPseudoClass = ":solid";
    public const string JoinedPseudoClass = ":joined";
    public const string QuietPseudoClass = ":quiet";
    public const string ActivePseudoClass = ":active";
    public const string InertPseudoClass = ":inert";
    public const string DangerPseudoClass = ":danger";

    public static readonly StyledProperty<string> LabelProperty =
        AvaloniaProperty.Register<ButtonGroupItem, string>(nameof(Label), string.Empty);

    public static readonly StyledProperty<PathIcon?> IconProperty =
        AvaloniaProperty.Register<ButtonGroupItem, PathIcon?>(nameof(Icon));

    public static readonly StyledProperty<bool> IsIconOnlyProperty =
        AvaloniaProperty.Register<ButtonGroupItem, bool>(nameof(IsIconOnly));

    public static readonly StyledProperty<bool> IsDisabledProperty =
        AvaloniaProperty.Register<ButtonGroupItem, bool>(nameof(IsDisabled));

    public static readonly StyledProperty<bool> IsDangerProperty =
        AvaloniaProperty.Register<ButtonGroupItem, bool>(nameof(IsDanger));

    /// <summary>Visible text and always the accessible name.</summary>
    public string Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    /// <summary>16px glyph, typically supplied by an AtomUI icon provider (IconPark or Ant Design).</summary>
    public PathIcon? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }

    /// <summary>Shows only the icon; the label becomes the accessible name and the tooltip.</summary>
    public bool IsIconOnly { get => GetValue(IsIconOnlyProperty); set => SetValue(IsIconOnlyProperty, value); }

    /// <summary>Unavailable but still focusable (aria-disabled): activation is swallowed and the content dims.</summary>
    public bool IsDisabled { get => GetValue(IsDisabledProperty); set => SetValue(IsDisabledProperty, value); }

    /// <summary>Destructive action: the content uses the error color.</summary>
    public bool IsDanger { get => GetValue(IsDangerProperty); set => SetValue(IsDangerProperty, value); }

    internal ButtonGroup? Group { get; set; }

    /// <summary>Hover and press show nothing on a disabled segment; keyboard focus still does.</summary>
    internal bool IsInert => IsDisabled || !IsEffectivelyEnabled;

    internal void SyncFromGroup()
    {
        var group = Group;
        PseudoClasses.Set(VerticalPseudoClass, group?.Orientation == Avalonia.Layout.Orientation.Vertical);
        PseudoClasses.Set(SmallPseudoClass, group?.IsSmall == true);
        PseudoClasses.Set(SolidPseudoClass, group?.Variant == ButtonGroupVariant.Solid);
        SyncVisualState();
    }

    internal void SetSegmentState(bool joined, bool quiet, bool active)
    {
        PseudoClasses.Set(JoinedPseudoClass, joined);
        PseudoClasses.Set(QuietPseudoClass, quiet);
        PseudoClasses.Set(ActivePseudoClass, active);
    }

    protected override void OnInitialized()
    {
        base.OnInitialized();
        SyncVisualState();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LabelProperty || change.Property == IconProperty ||
            change.Property == IsIconOnlyProperty || change.Property == IsDisabledProperty ||
            change.Property == IsDangerProperty)
        {
            SyncVisualState();
        }
    }

    private void SyncVisualState()
    {
        PseudoClasses.Set(IconOnlyPseudoClass, Icon is not null && IsIconOnly);
        PseudoClasses.Set(HasIconPseudoClass, Icon is not null);
        PseudoClasses.Set(InertPseudoClass, IsInert);
        PseudoClasses.Set(DangerPseudoClass, IsDanger);
        AutomationProperties.SetName(this, Label);
        if (Icon is not null && IsIconOnly)
        {
            SetValue(ArcTooltip.TipProperty, Label);
        }
        else
        {
            ClearValue(ArcTooltip.TipProperty);
        }
    }

    protected override void OnClick()
    {
        // Disabled segments stay focusable (aria-disabled) so the keyboard can find them; activation is swallowed.
        if (IsDisabled)
        {
            return;
        }

        base.OnClick();
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        Group?.OnSegmentFocused(this, e.NavigationMethod);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ButtonGroupItemAutomationPeer(this);

    private sealed class ButtonGroupItemAutomationPeer : ButtonAutomationPeer
    {
        public ButtonGroupItemAutomationPeer(ButtonGroupItem owner) : base(owner)
        {
        }

        private ButtonGroupItem Item => (ButtonGroupItem)Owner;

        protected override bool IsEnabledCore() => base.IsEnabledCore() && !Item.IsDisabled;
    }
}
