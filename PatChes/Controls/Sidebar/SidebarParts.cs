// Adapted from TKCode.Arc's Blocks/AppShell/Sidebar/SidebarParts.cs (MIT).
using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaButton = Avalonia.Controls.Button;

namespace PatChes.Controls.Arc;

/// <summary>
/// Lays its child out at the width it has while the <see cref="Sidebar"/> is open, whatever width it gets now.
/// While the sidebar springs to the icon rail (and back) the rows, header and footer never reflow or re-ellipsize.
/// </summary>
public sealed class SidebarOpenWidthHost : Decorator
{
    public static readonly StyledProperty<bool> ClipsWhenNarrowProperty =
        AvaloniaProperty.Register<SidebarOpenWidthHost, bool>(nameof(ClipsWhenNarrow));

    public bool ClipsWhenNarrow { get => GetValue(ClipsWhenNarrowProperty); set => SetValue(ClipsWhenNarrowProperty, value); }

    private const double ClipRoom = 8;
    private readonly RectangleGeometry _clip = new();
    private Sidebar? _owner;
    private double _openWidth;

    private Sidebar? Owner => _owner ??= this.FindAncestorOfType<Sidebar>();

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child is not { } child)
        {
            return default;
        }
        var openWidth = availableSize.Width + (Owner?.MeasureDeficit ?? 0);
        if (openWidth != _openWidth)
        {
            _openWidth = openWidth;
            InvalidateArrange();
        }
        child.Measure(availableSize.WithWidth(openWidth));
        var desired = child.DesiredSize;
        return new Size(Math.Min(desired.Width, availableSize.Width), desired.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = double.IsFinite(_openWidth) ? Math.Max(finalSize.Width, _openWidth) : finalSize.Width;
        Child?.Arrange(new Rect(0, 0, width, finalSize.Height));
        if (ClipsWhenNarrow && width - finalSize.Width > 0.5)
        {
            var rect = new Rect(-ClipRoom, -ClipRoom, finalSize.Width + ClipRoom, finalSize.Height + 2 * ClipRoom);
            if (rect != _clip.Rect || Clip is null)
            {
                _clip.Rect = rect;
                Clip = _clip;
                InvalidateVisual();
            }
        }
        else if (Clip is not null)
        {
            Clip = null;
        }
        return finalSize;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _owner = null;
    }
}

/// <summary>Root panel of a sidebar's template that arranges the pane and edge line at <see cref="Sidebar.PaneWidth"/>.</summary>
public sealed class SidebarPaneHost : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        var width = 0.0;
        var height = 0.0;
        foreach (var child in Children)
        {
            child.Measure(availableSize);
            width = Math.Max(width, child.DesiredSize.Width);
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = TemplatedParent is Sidebar sidebar ? sidebar.PaneWidth : finalSize.Width;
        var rect = new Rect(0, 0, double.IsNaN(width) ? finalSize.Width : width, finalSize.Height);
        foreach (var child in Children)
        {
            child.Arrange(rect);
        }
        return finalSize;
    }
}

/// <summary>Opens and closes a section's pages or a parent's child pages with a smooth height spring.</summary>
internal sealed class SidebarHeightSpring : Decorator
{
    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<SidebarHeightSpring, bool>(nameof(IsExpanded), true);

    public bool IsExpanded { get => GetValue(IsExpandedProperty); set => SetValue(IsExpandedProperty, value); }
    public bool IsMoving => _height?.IsAnimating == true;
    public bool IsSettledClosed => !IsExpanded && !IsMoving && (_height?.Value ?? 0) <= 0.01;

    private const double ClipRoom = 8;
    private readonly RectangleGeometry _clip = new();
    private MotionValue<double>? _height;
    private double _target;
    private bool _hidePosted;

    static SidebarHeightSpring()
    {
        AffectsMeasure<SidebarHeightSpring>(IsExpandedProperty);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsExpandedProperty && change.GetNewValue<bool>())
        {
            SetCurrentValue(IsVisibleProperty, true);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child is not { } child)
        {
            return default;
        }
        child.Measure(availableSize.WithHeight(double.PositiveInfinity));
        var target = IsExpanded ? child.DesiredSize.Height : 0;
        if (_height is null)
        {
            _target = target;
            _height = new MotionValue<double>(this, target, MotionVectors.Double);
            _height.Changed += _ => InvalidateMeasure();
        }
        else if (Math.Abs(target - _target) > 0.25)
        {
            _target = target;
            if (IsLoaded && ArcMotion.IsFull(this))
            {
                _ = _height.AnimateTo(target, MotionSpec.Spring(ArcSpring.Smooth));
            }
            else
            {
                _height.Jump(target);
            }
        }
        return new Size(child.DesiredSize.Width, Math.Max(0, _height.Value));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Child is not { } child)
        {
            return finalSize;
        }
        child.Arrange(new Rect(0, 0, finalSize.Width, child.DesiredSize.Height));
        if (IsMoving || !IsExpanded)
        {
            var rect = new Rect(-ClipRoom, 0, finalSize.Width + 2 * ClipRoom, finalSize.Height);
            if (Clip is null || rect != _clip.Rect)
            {
                _clip.Rect = rect;
                Clip = _clip;
                InvalidateVisual();
            }
            if (IsSettledClosed && !_hidePosted)
            {
                _hidePosted = true;
                Dispatcher.UIThread.Post(HideWhenClosed, DispatcherPriority.Render);
            }
        }
        else if (Clip is not null)
        {
            Clip = null;
        }
        return finalSize;
    }

    private void HideWhenClosed()
    {
        _hidePosted = false;
        if (IsSettledClosed)
        {
            SetCurrentValue(IsVisibleProperty, false);
        }
    }
}

/// <summary>Scrolling content of a <see cref="Sidebar"/> holding the gliding marker and section stack in one coordinate space.</summary>
public sealed class SidebarListPanel : Panel
{
    public static readonly StyledProperty<double> RowGapProperty =
        AvaloniaProperty.Register<SidebarListPanel, double>(nameof(RowGap), 1);

    public static readonly StyledProperty<Thickness> ChildrenMarginProperty =
        AvaloniaProperty.Register<SidebarListPanel, Thickness>(nameof(ChildrenMargin), new Thickness(26, 0, 0, 0));

    public static readonly StyledProperty<Thickness> GuideMarginProperty =
        AvaloniaProperty.Register<SidebarListPanel, Thickness>(nameof(GuideMargin), new Thickness(20, 2, 0, 2));

    public static readonly StyledProperty<IBrush?> GuideBrushProperty =
        AvaloniaProperty.Register<SidebarListPanel, IBrush?>(nameof(GuideBrush));

    public double RowGap { get => GetValue(RowGapProperty); set => SetValue(RowGapProperty, value); }
    public Thickness ChildrenMargin { get => GetValue(ChildrenMarginProperty); set => SetValue(ChildrenMarginProperty, value); }
    public Thickness GuideMargin { get => GetValue(GuideMarginProperty); set => SetValue(GuideMarginProperty, value); }
    public IBrush? GuideBrush { get => GetValue(GuideBrushProperty); set => SetValue(GuideBrushProperty, value); }

    internal Action? Arranged { get; set; }

    static SidebarListPanel()
    {
        AutomationProperties.ControlTypeOverrideProperty.OverrideDefaultValue<SidebarListPanel>(AutomationControlType.Tree);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = 0.0;
        var height = 0.0;
        foreach (var child in Children)
        {
            child.Measure(availableSize);
            width = Math.Max(width, child.DesiredSize.Width);
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var rect = new Rect(finalSize);
        foreach (var child in Children)
        {
            child.Arrange(rect);
        }
        Arranged?.Invoke();
        return finalSize;
    }
}

/// <summary>Lays out a row's label and optional trailing icon right beside it.</summary>
public sealed class SidebarInlinePanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count < 2)
        {
            return Children.Count == 1 ? Measure1(availableSize) : default;
        }
        var label = Children[0];
        var trailing = Children[1];
        trailing.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        var trailingWidth = trailing.IsVisible ? trailing.DesiredSize.Width : 0;
        label.Measure(new Size(Math.Max(0, availableSize.Width - trailingWidth), availableSize.Height));
        return new Size(label.DesiredSize.Width + trailingWidth, Math.Max(label.DesiredSize.Height, trailing.DesiredSize.Height));
    }

    private Size Measure1(Size availableSize)
    {
        Children[0].Measure(availableSize);
        return Children[0].DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count == 0)
        {
            return finalSize;
        }
        var label = Children[0];
        var x = Math.Min(label.DesiredSize.Width, finalSize.Width);
        label.Arrange(new Rect(0, 0, x, finalSize.Height));
        if (Children.Count > 1)
        {
            var trailing = Children[1];
            trailing.Arrange(new Rect(x, 0, trailing.IsVisible ? trailing.DesiredSize.Width : 0, finalSize.Height));
        }
        return finalSize;
    }
}

/// <summary>Ghost square icon button used by the sidebar header and rail search.</summary>
public sealed class SidebarIconButton : AvaloniaButton
{
    public static readonly StyledProperty<Geometry?> GlyphProperty =
        AvaloniaProperty.Register<SidebarIconButton, Geometry?>(nameof(Glyph));

    public Geometry? Glyph { get => GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
}

internal static class SidebarPointer
{
    public const string HoveredPseudoClass = ":hovered";
    public const string PressedPseudoClass = ":pressed";
}

/// <summary>One page row of a <see cref="Sidebar"/>.</summary>
[TemplatePart(LabelPart, typeof(TextBlock))]
[TemplatePart(BadgePart, typeof(TextBlock))]
[PseudoClasses(SelectedPseudoClass, CurrentPseudoClass, ParentPseudoClass, ExpandedPseudoClass, RailPseudoClass,
    HasIconPseudoClass, HasBadgePseudoClass, HasTrailingPseudoClass, UnreadPseudoClass, ActionPseudoClass, NestedPseudoClass,
    SidebarPointer.HoveredPseudoClass, SidebarPointer.PressedPseudoClass)]
public sealed class SidebarRow : TemplatedControl
{
    public const string LabelPart = "PART_Label";
    public const string BadgePart = "PART_Badge";
    public const string SelectedPseudoClass = ":selected";
    public const string CurrentPseudoClass = ":current";
    public const string ParentPseudoClass = ":parent";
    public const string ExpandedPseudoClass = ":expanded";
    public const string RailPseudoClass = ":rail";
    public const string HasIconPseudoClass = ":has-icon";
    public const string HasBadgePseudoClass = ":has-badge";
    public const string HasTrailingPseudoClass = ":has-trailing";
    public const string UnreadPseudoClass = ":unread";
    public const string ActionPseudoClass = ":action";
    public const string NestedPseudoClass = ":nested";

    private static readonly FontFeatureCollection s_tabularFigures = new() { FontFeature.Parse("tnum") };

    public static readonly StyledProperty<string> LabelProperty =
        AvaloniaProperty.Register<SidebarRow, string>(nameof(Label), string.Empty);

    public static readonly StyledProperty<Geometry?> GlyphProperty =
        AvaloniaProperty.Register<SidebarRow, Geometry?>(nameof(Glyph));

    public static readonly StyledProperty<object?> IconContentProperty =
        AvaloniaProperty.Register<SidebarRow, object?>(nameof(IconContent));

    public static readonly StyledProperty<Geometry?> TrailingGlyphProperty =
        AvaloniaProperty.Register<SidebarRow, Geometry?>(nameof(TrailingGlyph));

    public static readonly StyledProperty<object?> TrailingContentProperty =
        AvaloniaProperty.Register<SidebarRow, object?>(nameof(TrailingContent));

    public static readonly StyledProperty<bool> IsUnreadProperty =
        AvaloniaProperty.Register<SidebarRow, bool>(nameof(IsUnread));

    public static readonly StyledProperty<bool> IsActionProperty =
        AvaloniaProperty.Register<SidebarRow, bool>(nameof(IsAction));

    public static readonly StyledProperty<string?> MonogramProperty =
        AvaloniaProperty.Register<SidebarRow, string?>(nameof(Monogram));

    public static readonly StyledProperty<string?> BadgeProperty =
        AvaloniaProperty.Register<SidebarRow, string?>(nameof(Badge));

    public static readonly StyledProperty<bool> IsParentProperty =
        AvaloniaProperty.Register<SidebarRow, bool>(nameof(IsParent));

    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<SidebarRow, bool>(nameof(IsExpanded));

    public static readonly StyledProperty<bool> IsSelectedProperty =
        AvaloniaProperty.Register<SidebarRow, bool>(nameof(IsSelected));

    public static readonly StyledProperty<bool> IsCurrentProperty =
        AvaloniaProperty.Register<SidebarRow, bool>(nameof(IsCurrent));

    public static readonly StyledProperty<bool> IsRailProperty =
        AvaloniaProperty.Register<SidebarRow, bool>(nameof(IsRail));

    public string Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public Geometry? Glyph { get => GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public object? IconContent { get => GetValue(IconContentProperty); set => SetValue(IconContentProperty, value); }
    public Geometry? TrailingGlyph { get => GetValue(TrailingGlyphProperty); set => SetValue(TrailingGlyphProperty, value); }
    public object? TrailingContent { get => GetValue(TrailingContentProperty); set => SetValue(TrailingContentProperty, value); }
    public bool IsUnread { get => GetValue(IsUnreadProperty); set => SetValue(IsUnreadProperty, value); }
    public bool IsAction { get => GetValue(IsActionProperty); set => SetValue(IsActionProperty, value); }
    public string? Monogram { get => GetValue(MonogramProperty); set => SetValue(MonogramProperty, value); }
    public string? Badge { get => GetValue(BadgeProperty); set => SetValue(BadgeProperty, value); }
    public bool IsParent { get => GetValue(IsParentProperty); set => SetValue(IsParentProperty, value); }
    public bool IsExpanded { get => GetValue(IsExpandedProperty); set => SetValue(IsExpandedProperty, value); }
    public bool IsSelected { get => GetValue(IsSelectedProperty); set => SetValue(IsSelectedProperty, value); }
    public bool IsCurrent { get => GetValue(IsCurrentProperty); set => SetValue(IsCurrentProperty, value); }
    public bool IsRail { get => GetValue(IsRailProperty); set => SetValue(IsRailProperty, value); }

    private bool _pressed;

    static SidebarRow()
    {
        FocusableProperty.OverrideDefaultValue<SidebarRow>(true);
        IsTabStopProperty.OverrideDefaultValue<SidebarRow>(false);
    }

    internal SidebarRow(Sidebar owner, SidebarNode node)
    {
        Owner = owner;
        Node = node;
        PseudoClasses.Set(NestedPseudoClass, node.Parent is not null);
    }

    internal Sidebar Owner { get; }
    internal SidebarNode Node { get; }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (e.NameScope.Find<TextBlock>(BadgePart) is { } badge)
        {
            badge.FontFeatures = s_tabularFigures;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsSelectedProperty)
        {
            PseudoClasses.Set(SelectedPseudoClass, change.GetNewValue<bool>());
        }
        else if (change.Property == IsCurrentProperty)
        {
            PseudoClasses.Set(CurrentPseudoClass, change.GetNewValue<bool>());
        }
        else if (change.Property == IsParentProperty)
        {
            PseudoClasses.Set(ParentPseudoClass, change.GetNewValue<bool>());
        }
        else if (change.Property == IsExpandedProperty)
        {
            var expanded = change.GetNewValue<bool>();
            PseudoClasses.Set(ExpandedPseudoClass, expanded);
            if (IsParent && ControlAutomationPeer.FromElement(this) is SidebarRowAutomationPeer peer)
            {
                peer.RaiseExpandCollapseChanged(!expanded, expanded);
            }
        }
        else if (change.Property == IsRailProperty)
        {
            PseudoClasses.Set(RailPseudoClass, change.GetNewValue<bool>());
        }
        else if (change.Property == GlyphProperty || change.Property == IconContentProperty)
        {
            PseudoClasses.Set(HasIconPseudoClass, Glyph is not null || IconContent is not null);
        }
        else if (change.Property == TrailingGlyphProperty || change.Property == TrailingContentProperty)
        {
            PseudoClasses.Set(HasTrailingPseudoClass, TrailingGlyph is not null || TrailingContent is not null);
        }
        else if (change.Property == BadgeProperty)
        {
            PseudoClasses.Set(HasBadgePseudoClass, !string.IsNullOrEmpty(change.GetNewValue<string?>()));
        }
        else if (change.Property == IsUnreadProperty)
        {
            PseudoClasses.Set(UnreadPseudoClass, change.GetNewValue<bool>());
        }
        else if (change.Property == IsActionProperty)
        {
            PseudoClasses.Set(ActionPseudoClass, change.GetNewValue<bool>());
        }
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        PseudoClasses.Set(SidebarPointer.HoveredPseudoClass, e.Pointer.Type != PointerType.Touch);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        PseudoClasses.Set(SidebarPointer.HoveredPseudoClass, false);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.Handled && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _pressed = true;
            PseudoClasses.Set(SidebarPointer.PressedPseudoClass, true);
            e.Pointer.Capture(this);
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_pressed)
        {
            return;
        }
        var activate = new Rect(Bounds.Size).Contains(e.GetPosition(this));
        _pressed = false;
        PseudoClasses.Set(SidebarPointer.PressedPseudoClass, false);
        e.Pointer.Capture(null);
        e.Handled = true;
        if (activate)
        {
            Owner.OnViewClicked(Node);
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _pressed = false;
        PseudoClasses.Set(SidebarPointer.PressedPseudoClass, false);
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        Owner.OnViewFocused(Node);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new SidebarRowAutomationPeer(this);

    private sealed class SidebarRowAutomationPeer : ControlAutomationPeer, IExpandCollapseProvider, ISelectionItemProvider, IInvokeProvider
    {
        public SidebarRowAutomationPeer(SidebarRow owner) : base(owner) { }

        private SidebarRow Row => (SidebarRow)Owner;

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.TreeItem;

        protected override string? GetNameCore()
            => base.GetNameCore() is { Length: > 0 } name ? name : Row.Label;

        public ExpandCollapseState ExpandCollapseState => !Row.IsParent
            ? ExpandCollapseState.LeafNode
            : Row.IsExpanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;

        public bool ShowsMenu => Row.IsParent && Row.IsRail;
        public void Expand() => Row.Owner.SetNodeExpanded(Row.Node, true);
        public void Collapse() => Row.Owner.SetNodeExpanded(Row.Node, false);
        public bool IsSelected => Row.IsSelected;
        public ISelectionProvider? SelectionContainer => null;
        public void AddToSelection() => Row.Owner.Activate(Row.Node, NavigationMethod.Unspecified);
        public void RemoveFromSelection() { }
        public void Select() => Row.Owner.Activate(Row.Node, NavigationMethod.Unspecified);
        public void Invoke() => Row.Owner.Activate(Row.Node, NavigationMethod.Unspecified);

        public void RaiseExpandCollapseChanged(bool oldValue, bool newValue)
            => RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty,
                oldValue ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed,
                newValue ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed);
    }
}

/// <summary>Heading of a <see cref="SidebarSection"/> and the gap / rail separator above it.</summary>
[PseudoClasses(TitledPseudoClass, GapPseudoClass, CollapsiblePseudoClass, ExpandedPseudoClass, RailPseudoClass,
    SidebarPointer.HoveredPseudoClass, SidebarPointer.PressedPseudoClass)]
public sealed class SidebarSectionHeader : TemplatedControl
{
    public const string TitledPseudoClass = ":titled";
    public const string GapPseudoClass = ":gap";
    public const string CollapsiblePseudoClass = ":collapsible";
    public const string ExpandedPseudoClass = ":expanded";
    public const string RailPseudoClass = ":rail";

    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<SidebarSectionHeader, string?>(nameof(Title));

    public static readonly StyledProperty<bool> HasGapProperty =
        AvaloniaProperty.Register<SidebarSectionHeader, bool>(nameof(HasGap));

    public static readonly StyledProperty<bool> IsCollapsibleProperty =
        AvaloniaProperty.Register<SidebarSectionHeader, bool>(nameof(IsCollapsible));

    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<SidebarSectionHeader, bool>(nameof(IsExpanded), true);

    public static readonly StyledProperty<bool> IsRailProperty =
        AvaloniaProperty.Register<SidebarSectionHeader, bool>(nameof(IsRail));

    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public bool HasGap { get => GetValue(HasGapProperty); set => SetValue(HasGapProperty, value); }
    public bool IsCollapsible { get => GetValue(IsCollapsibleProperty); set => SetValue(IsCollapsibleProperty, value); }
    public bool IsExpanded { get => GetValue(IsExpandedProperty); set => SetValue(IsExpandedProperty, value); }
    public bool IsRail { get => GetValue(IsRailProperty); set => SetValue(IsRailProperty, value); }

    private bool _pressed;

    static SidebarSectionHeader()
    {
        FocusableProperty.OverrideDefaultValue<SidebarSectionHeader>(false);
        IsTabStopProperty.OverrideDefaultValue<SidebarSectionHeader>(false);
    }

    internal SidebarSectionHeader(Sidebar owner, SidebarNode node)
    {
        Owner = owner;
        Node = node;
        PseudoClasses.Set(ExpandedPseudoClass, true);
    }

    internal Sidebar Owner { get; }
    internal SidebarNode Node { get; }

    public bool IsInteractive => IsCollapsible && !string.IsNullOrEmpty(Title) && !IsRail;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TitleProperty)
        {
            PseudoClasses.Set(TitledPseudoClass, !string.IsNullOrEmpty(change.GetNewValue<string?>()));
            AutomationProperties.SetName(this, change.GetNewValue<string?>());
            UpdateInteractive();
        }
        else if (change.Property == HasGapProperty)
        {
            PseudoClasses.Set(GapPseudoClass, change.GetNewValue<bool>());
        }
        else if (change.Property == IsCollapsibleProperty)
        {
            PseudoClasses.Set(CollapsiblePseudoClass, change.GetNewValue<bool>());
            UpdateInteractive();
        }
        else if (change.Property == IsExpandedProperty)
        {
            PseudoClasses.Set(ExpandedPseudoClass, change.GetNewValue<bool>());
        }
        else if (change.Property == IsRailProperty)
        {
            PseudoClasses.Set(RailPseudoClass, change.GetNewValue<bool>());
            UpdateInteractive();
        }
    }

    private void UpdateInteractive()
    {
        var interactive = IsInteractive;
        Focusable = interactive;
        Cursor = interactive ? new Cursor(StandardCursorType.Hand) : null;
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        PseudoClasses.Set(SidebarPointer.HoveredPseudoClass, IsInteractive && e.Pointer.Type != PointerType.Touch);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        PseudoClasses.Set(SidebarPointer.HoveredPseudoClass, false);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.Handled && IsInteractive && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _pressed = true;
            PseudoClasses.Set(SidebarPointer.PressedPseudoClass, true);
            e.Pointer.Capture(this);
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_pressed)
        {
            return;
        }
        var activate = new Rect(Bounds.Size).Contains(e.GetPosition(this));
        _pressed = false;
        PseudoClasses.Set(SidebarPointer.PressedPseudoClass, false);
        e.Pointer.Capture(null);
        e.Handled = true;
        if (activate)
        {
            Owner.OnViewClicked(Node);
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _pressed = false;
        PseudoClasses.Set(SidebarPointer.PressedPseudoClass, false);
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        Owner.OnViewFocused(Node);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new SidebarSectionHeaderAutomationPeer(this);

    private sealed class SidebarSectionHeaderAutomationPeer : ControlAutomationPeer, IExpandCollapseProvider
    {
        public SidebarSectionHeaderAutomationPeer(SidebarSectionHeader owner) : base(owner) { }

        private SidebarSectionHeader Header => (SidebarSectionHeader)Owner;

        protected override AutomationControlType GetAutomationControlTypeCore()
            => Header.IsCollapsible ? AutomationControlType.Button : AutomationControlType.Text;

        protected override bool IsContentElementCore() => !string.IsNullOrEmpty(Header.Title);
        protected override bool IsControlElementCore() => !string.IsNullOrEmpty(Header.Title);

        public ExpandCollapseState ExpandCollapseState => !Header.IsCollapsible
            ? ExpandCollapseState.LeafNode
            : Header.IsExpanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;

        public bool ShowsMenu => false;
        public void Expand() => Header.Owner.SetNodeExpanded(Header.Node, true);
        public void Collapse() => Header.Owner.SetNodeExpanded(Header.Node, false);
    }
}

/// <summary>
/// Lightweight Arc-styled popup menu shown beside a collapsed parent row on the icon rail.
/// </summary>
internal sealed class SidebarRailFlyout
{
    private readonly Sidebar _owner;
    private readonly Popup _popup;
    private readonly StackPanel _entriesStack;
    private readonly TextBlock _headerText;
    private readonly List<AvaloniaButton> _buttons = new();
    private Control? _anchor;

    public event Action<SidebarItem>? ItemClicked;
    public event Action? Closed;

    public bool IsOpen => _popup.IsOpen;

    public SidebarRailFlyout(Sidebar owner)
    {
        _owner = owner;
        _headerText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeight.Medium,
            Margin = new Thickness(10, 6, 10, 4)
        };
        _headerText.Bind(TextBlock.ForegroundProperty, _headerText.GetResourceObservable("PatChesSidebarTextMutedBrush"));

        _entriesStack = new StackPanel { Spacing = 2 };

        var content = new StackPanel
        {
            MinWidth = 176,
            Children = { _headerText, _entriesStack }
        };

        var card = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(4),
            Margin = new Thickness(8),
            Child = content
        };
        card.Bind(Border.BorderThicknessProperty, card.GetResourceObservable(Hairline.ThicknessKey));
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("PatChesSurfaceBrush"));
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("PatChesBorderBrush"));
        card.Bind(Border.BoxShadowProperty, card.GetResourceObservable("PatChesSidebarFlyoutShadow"));
        card.KeyDown += OnCardKeyDown;

        _popup = new Popup
        {
            Placement = PlacementMode.RightEdgeAlignedTop,
            IsLightDismissEnabled = true,
            ShouldUseOverlayLayer = true,
            WindowManagerAddShadowHint = false,
            Child = card
        };
        _popup.Closed += (_, _) => Closed?.Invoke();
    }

    public void Open(Control anchor, string title, IReadOnlyList<SidebarItem> children, SidebarItem? selectedItem, double horizontalOffset, bool focusFirst)
    {
        _anchor = anchor;
        _headerText.Text = title;
        _entriesStack.Children.Clear();
        _buttons.Clear();

        foreach (var item in children)
        {
            var isSelected = ReferenceEquals(item, selectedItem);
            var button = BuildEntryButton(item, isSelected);
            _entriesStack.Children.Add(button);
            if (item.IsEnabled)
            {
                _buttons.Add(button);
            }
        }

        _popup.PlacementTarget = anchor;
        _popup.HorizontalOffset = Math.Max(0, horizontalOffset - 8);
        _popup.VerticalOffset = -8;
        if (_popup.Parent is null)
        {
            ((ISetLogicalParent)_popup).SetParent(_owner);
        }
        _popup.IsOpen = true;

        if (focusFirst && _buttons.Count > 0)
        {
            Dispatcher.UIThread.Post(() => _buttons[0].Focus(NavigationMethod.Directional), DispatcherPriority.Input);
        }
    }

    public void Close(bool returnFocus)
    {
        if (!_popup.IsOpen)
        {
            return;
        }
        _popup.IsOpen = false;
        if (returnFocus)
        {
            _anchor?.Focus(NavigationMethod.Directional);
        }
    }

    private AvaloniaButton BuildEntryButton(SidebarItem item, bool isSelected)
    {
        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            VerticalAlignment = VerticalAlignment.Center
        };

        if (item.Icon is Geometry geometry)
        {
            var glyph = new ArcGlyph
            {
                Data = geometry,
                Size = 15,
                StrokeThickness = 1.6,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            glyph.Bind(ArcGlyph.ForegroundProperty, glyph.GetResourceObservable(
                isSelected ? "PatChesSidebarAccentBrush" : "PatChesSidebarTextMutedBrush"));
            rowGrid.Children.Add(glyph);
        }

        var label = new TextBlock
        {
            Text = item.Label,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        label.Bind(TextBlock.ForegroundProperty, label.GetResourceObservable(
            isSelected ? "PatChesTextBrush" : "PatChesSidebarTextSecondaryBrush"));
        Grid.SetColumn(label, 1);
        rowGrid.Children.Add(label);

        if (isSelected)
        {
            var check = new ArcGlyph
            {
                Data = SidebarIcons.Check,
                Size = 14,
                StrokeThickness = 2,
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            check.Bind(ArcGlyph.ForegroundProperty, check.GetResourceObservable("PatChesSidebarAccentBrush"));
            Grid.SetColumn(check, 2);
            rowGrid.Children.Add(check);
        }
        else if (!string.IsNullOrEmpty(item.Badge))
        {
            var badge = new TextBlock
            {
                Text = item.Badge,
                FontSize = 12,
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            badge.Bind(TextBlock.ForegroundProperty, badge.GetResourceObservable("PatChesSidebarTextMutedBrush"));
            Grid.SetColumn(badge, 2);
            rowGrid.Children.Add(badge);
        }

        var button = new AvaloniaButton
        {
            Content = rowGrid,
            IsEnabled = item.IsEnabled,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Height = 32,
            Padding = new Thickness(10, 0),
            Cursor = item.IsEnabled ? new Cursor(StandardCursorType.Hand) : Cursor.Default,
            Classes = { "sidebar-flyout-entry" }
        };
        if (isSelected)
        {
            button.Classes.Add("selected");
        }
        button.Click += (_, _) =>
        {
            Close(returnFocus: false);
            ItemClicked?.Invoke(item);
        };
        return button;
    }

    private void OnCardKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape || e.Key == Key.Left)
        {
            Close(returnFocus: true);
            e.Handled = true;
            return;
        }
        if (_buttons.Count == 0)
        {
            return;
        }
        var current = -1;
        for (var i = 0; i < _buttons.Count; i++)
        {
            if (_buttons[i].IsFocused)
            {
                current = i;
                break;
            }
        }
        switch (e.Key)
        {
            case Key.Down:
                _buttons[(current + 1) % _buttons.Count].Focus(NavigationMethod.Directional);
                e.Handled = true;
                break;
            case Key.Up:
                _buttons[(current <= 0 ? _buttons.Count : current) - 1].Focus(NavigationMethod.Directional);
                e.Handled = true;
                break;
            case Key.Home:
                _buttons[0].Focus(NavigationMethod.Directional);
                e.Handled = true;
                break;
            case Key.End:
                _buttons[^1].Focus(NavigationMethod.Directional);
                e.Handled = true;
                break;
        }
    }
}

internal sealed class SidebarNode
{
    public SidebarNode(SidebarSection section, SidebarItem? item, SidebarNode? parent)
    {
        Section = section;
        Item = item;
        Parent = parent;
    }

    public SidebarSection Section { get; }
    public SidebarItem? Item { get; }
    public SidebarNode? Parent { get; }
    public SidebarRow? Row { get; set; }
    public SidebarSectionHeader? Header { get; set; }
    public Control? Root { get; set; }
    public SidebarHeightSpring? ChildrenHost { get; set; }
    public Panel? ChildrenStack { get; set; }
    public StackPanel? ChildrenRows { get; set; }
    public List<SidebarNode> Children { get; } = new();
    public SidebarHeightSpring? SectionBody { get; set; }
    public StackPanel? SectionStack { get; set; }
    public List<SidebarNode> SectionItems { get; } = new();
    public int Index { get; set; }
    public bool HasHeader { get; set; }
    public Control? SectionRoot { get; set; }
    public bool IsShown { get; set; }
    public bool IsOpen { get; set; }
    public bool IsHeading => Item is null;
    public Control? View => Row is { } row ? row : Header;
    public string Label => Item?.Label ?? Section.Header ?? string.Empty;
    public bool IsEnabled => Item?.IsEnabled ?? true;
}
