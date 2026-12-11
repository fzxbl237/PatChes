using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaButton = Avalonia.Controls.Button;

namespace PatChes.Controls.Buttons;

/// <summary>Surface of a <see cref="ButtonGroup"/>.</summary>
public enum ButtonGroupVariant
{
    /// <summary>Surface with a border (default).</summary>
    Outline,

    /// <summary>The foreground fill of a primary button, for the main actions of a screen.</summary>
    Solid
}

/// <summary>Size of a <see cref="ButtonGroup"/>.</summary>
public enum ButtonGroupSize
{
    /// <summary>36px segments (default).</summary>
    Medium,

    /// <summary>30px segments.</summary>
    Small
}

/// <summary>Arguments of <see cref="ButtonGroup.ActionInvoked"/>.</summary>
public sealed class ButtonGroupActionEventArgs : RoutedEventArgs
{
    public ButtonGroupActionEventArgs(RoutedEvent routedEvent, ButtonGroupItem item, object? data) : base(routedEvent)
    {
        Item = item;
        Data = data;
    }

    /// <summary>The segment that was activated.</summary>
    public ButtonGroupItem Item { get; }

    /// <summary>The source item (the segment itself for inline items, the data object for <c>ItemsSource</c>).</summary>
    public object? Data { get; }
}

/// <summary>
/// Two to five related actions joined into one surface with hairline dividers (ported from the Arc button group):
/// one soft highlight glides between segments under the pointer or keyboard focus, the dividers beside it step aside
/// and the pressed segment answers in place.
/// <para>
/// Segments are <see cref="ButtonGroupItem"/>s declared inline or generated from <c>ItemsSource</c> (plain data becomes
/// the label). Keyboard: every segment is a Tab stop; the arrow keys along the orientation, Home and End move between
/// segments and wrap; Enter or Space activates.
/// </para>
/// </summary>
[TemplatePart(HighlightPart, typeof(Border))]
[TemplatePart(RowPart, typeof(StackPanel))]
[PseudoClasses(VerticalPseudoClass, SmallPseudoClass, SolidPseudoClass, PressingPseudoClass)]
public class ButtonGroup : ItemsControl
{
    public const string HighlightPart = "PART_Highlight";
    public const string RowPart = "PART_Row";
    public const string VerticalPseudoClass = ":vertical";
    public const string SmallPseudoClass = ":small";
    public const string SolidPseudoClass = ":solid";
    public const string PressingPseudoClass = ":pressing";

    /// <summary>The visible highlight sits 3px inside its segment, so the group border stays crisp.</summary>
    private const double HighlightInset = 3;

    /// <summary>Accessible name of the group, such as "Document actions".</summary>
    public static readonly StyledProperty<string> LabelProperty =
        AvaloniaProperty.Register<ButtonGroup, string>(nameof(Label), "Actions");

    /// <summary>Outline (default) for a bordered surface, or Solid for the main action of a screen.</summary>
    public static readonly StyledProperty<ButtonGroupVariant> VariantProperty =
        AvaloniaProperty.Register<ButtonGroup, ButtonGroupVariant>(nameof(Variant));

    public static readonly StyledProperty<ButtonGroupSize> SizeProperty =
        AvaloniaProperty.Register<ButtonGroup, ButtonGroupSize>(nameof(Size), ButtonGroupSize.Medium);

    /// <summary>Lays the segments out in a row (Horizontal, default) or a column (Vertical).</summary>
    public static readonly StyledProperty<Orientation> OrientationProperty =
        AvaloniaProperty.Register<ButtonGroup, Orientation>(nameof(Orientation), Orientation.Horizontal);

    /// <summary>Raised after a segment's own click handlers and command.</summary>
    public static readonly RoutedEvent<ButtonGroupActionEventArgs> ActionInvokedEvent =
        RoutedEvent.Register<ButtonGroup, ButtonGroupActionEventArgs>(nameof(ActionInvoked), RoutingStrategies.Bubble);

    public string Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    /// <inheritdoc cref="VariantProperty"/>
    public ButtonGroupVariant Variant { get => GetValue(VariantProperty); set => SetValue(VariantProperty, value); }

    public ButtonGroupSize Size { get => GetValue(SizeProperty); set => SetValue(SizeProperty, value); }

    /// <inheritdoc cref="OrientationProperty"/>
    public Orientation Orientation { get => GetValue(OrientationProperty); set => SetValue(OrientationProperty, value); }

    public event EventHandler<ButtonGroupActionEventArgs>? ActionInvoked
    {
        add => AddHandler(ActionInvokedEvent, value);
        remove => RemoveHandler(ActionInvokedEvent, value);
    }

    private readonly List<Control> _segments = new();
    private readonly List<Control> _navigable = new();
    private Border? _highlight;
    private Transitions? _highlightTransitions;
    private StackPanel? _row;
    private Control? _hover;
    private Control? _pressed;
    private Control? _focused;
    private Control? _shown;

    static ButtonGroup()
    {
        FocusableProperty.OverrideDefaultValue<ButtonGroup>(false);
    }

    public ButtonGroup()
    {
        AddHandler(AvaloniaButton.ClickEvent, OnSegmentClick);
        AddHandler(PointerPressedEvent, OnAnyPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnAnyPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnTunnelKeyDown, RoutingStrategies.Tunnel);
    }

    internal bool IsSmall => Size == ButtonGroupSize.Small;

    /// <summary>The segment that holds the highlight: pointer, else the pressed one (touch), else keyboard focus.</summary>
    internal Control? ActiveSegment => _hover ?? _pressed ?? _focused;

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (_row is not null)
        {
            _row.SizeChanged -= OnRowSizeChanged;
        }

        _highlight = e.NameScope.Find<Border>(HighlightPart);
        _highlightTransitions = _highlight?.Transitions;
        _row = e.NameScope.Find<StackPanel>(RowPart);
        if (_row is not null)
        {
            _row.SizeChanged += OnRowSizeChanged;
        }

        SyncLayout();
    }

    protected override void OnInitialized()
    {
        base.OnInitialized();
        AutomationProperties.SetName(this, Label);
        SyncLayout();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Dispatcher.UIThread.Post(() => Place(animate: false), DispatcherPriority.Loaded);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _hover = null;
        _pressed = null;
        _focused = null;
        _shown = null;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LabelProperty)
        {
            AutomationProperties.SetName(this, Label);
        }
        else if (change.Property == SizeProperty || change.Property == OrientationProperty ||
                 change.Property == VariantProperty)
        {
            SyncLayout();
        }
    }

    private void SyncLayout()
    {
        var vertical = Orientation == Orientation.Vertical;
        PseudoClasses.Set(VerticalPseudoClass, vertical);
        PseudoClasses.Set(SmallPseudoClass, IsSmall);
        PseudoClasses.Set(SolidPseudoClass, Variant == ButtonGroupVariant.Solid);
        for (var i = 0; i < ItemCount; i++)
        {
            if (ContainerFromIndex(i) is ButtonGroupItem item)
            {
                item.SyncFromGroup();
            }
        }

        Place(animate: false);
    }

    #region 容器

    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
    {
        if (item is ButtonGroupItem)
        {
            recycleKey = null;
            return false;
        }

        recycleKey = DefaultRecycleKey;
        return true;
    }

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) =>
        new ButtonGroupItem();

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        base.PrepareContainerForItemOverride(container, item, index);
        if (container is ButtonGroupItem segment)
        {
            if (!ReferenceEquals(item, segment) && string.IsNullOrEmpty(segment.Label))
            {
                segment.Label = item?.ToString() ?? string.Empty;
            }

            if (!ReferenceEquals(segment.Group, this))
            {
                segment.Group = this;
                segment.PropertyChanged += OnSegmentPropertyChanged;
            }

            segment.SyncFromGroup();
        }
    }

    protected override void ContainerForItemPreparedOverride(Control container, object? item, int index)
    {
        base.ContainerForItemPreparedOverride(container, item, index);
        Place(animate: false);
    }

    protected override void ClearContainerForItemOverride(Control container)
    {
        base.ClearContainerForItemOverride(container);
        if (container is ButtonGroupItem segment)
        {
            segment.PropertyChanged -= OnSegmentPropertyChanged;
            segment.Group = null;
            if (ReferenceEquals(_hover, segment))
            {
                _hover = null;
            }

            if (ReferenceEquals(_pressed, segment))
            {
                _pressed = null;
            }

            if (ReferenceEquals(_focused, segment))
            {
                _focused = null;
            }

            Place(animate: false);
        }
    }

    /// <summary>The visible segments in order. Reuses one list (no allocation per pointer move).</summary>
    private List<Control> Segments()
    {
        _segments.Clear();
        for (var i = 0; i < ItemCount; i++)
        {
            if (ContainerFromIndex(i) is ButtonGroupItem { IsVisible: true } segment)
            {
                _segments.Add(segment);
            }
        }

        return _segments;
    }

    private static bool IsInert(Control segment) => segment is ButtonGroupItem item
        ? item.IsInert
        : !segment.IsEffectivelyEnabled;

    #endregion

    #region 高亮

    private Rect? Box(Control segment)
    {
        if (_highlight?.Parent is not Visual parent ||
            segment.TranslatePoint(default, parent) is not { } origin)
        {
            return null;
        }

        var size = segment.Bounds.Size;
        var inset = Math.Min(HighlightInset, Math.Min(size.Width, size.Height) / 2 - 0.5);
        return new Rect(origin, size).Deflate(Math.Max(0, inset));
    }

    /// <summary>
    /// Moves the highlight to the active segment, and marks the dividers on both sides of it as quiet. The first
    /// placement after the template is applied snaps into place so an opening bar does not animate from its corner.
    /// </summary>
    private void Place(bool animate = true)
    {
        var segments = Segments();
        var active = ActiveSegment;
        var activeIndex = active is null ? -1 : segments.IndexOf(active);
        for (var i = 0; i < segments.Count; i++)
        {
            var joined = i > 0;
            var quiet = activeIndex >= 0 && (i == activeIndex || i == activeIndex + 1);
            if (segments[i] is ButtonGroupItem item)
            {
                item.SetSegmentState(joined, quiet, i == activeIndex);
            }
        }

        PseudoClasses.Set(PressingPseudoClass, _pressed is not null && ReferenceEquals(_pressed, active));
        if (_highlight is null)
        {
            return;
        }

        // Hovering or pressing a disabled segment shows nothing; keyboard focus on one still shows where the keyboard is.
        if (active is null || activeIndex < 0 ||
            (IsInert(active) && !ReferenceEquals(active, _focused)) ||
            Box(active) is not { } target)
        {
            if (_highlight.IsVisible)
            {
                ApplyHighlight(animate: false, () => _highlight.IsVisible = false);
            }

            _shown = null;
            return;
        }

        var snap = !animate || _shown is null;
        ApplyHighlight(!snap, () =>
        {
            _highlight.Margin = new Thickness(target.X, target.Y, 0, 0);
            _highlight.Width = target.Width;
            _highlight.Height = target.Height;
            _highlight.IsVisible = true;
        });
        _shown = active;
    }

    private void ApplyHighlight(bool animate, Action update)
    {
        if (_highlight is null)
        {
            return;
        }

        if (!animate)
        {
            _highlight.Transitions = null;
        }

        update();

        if (!animate)
        {
            _highlight.Transitions = _highlightTransitions;
        }
    }

    private void Follow(Control segment)
    {
        if (ReferenceEquals(segment, _shown) || ReferenceEquals(segment, ActiveSegment))
        {
            Place(animate: false);
        }
    }

    private void OnRowSizeChanged(object? sender, SizeChangedEventArgs e) => Place(animate: false);

    private void OnSegmentPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (sender is not Control segment)
        {
            return;
        }

        if (e.Property == BoundsProperty)
        {
            Follow(segment);
        }
        else if (e.Property == AvaloniaButton.IsPressedProperty)
        {
            if (!e.GetNewValue<bool>() && ReferenceEquals(segment, _pressed))
            {
                _pressed = null;
                Place();
            }
        }
        else if (e.Property == IsEffectivelyEnabledProperty || e.Property == ButtonGroupItem.IsDisabledProperty ||
                 e.Property == IsVisibleProperty)
        {
            // A segment that turns disabled or hidden under a still pointer drops the highlight.
            Place(animate: false);
        }
    }

    private Control? HitSegment(PointerEventArgs e)
    {
        foreach (var segment in Segments())
        {
            var point = e.GetPosition(segment);
            if (point.X >= 0 && point.Y >= 0 &&
                point.X < segment.Bounds.Width && point.Y < segment.Bounds.Height)
            {
                return IsInert(segment) ? null : segment;
            }
        }

        return null;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        // Touch has no hover; it gets the highlight from the press.
        if (e.Pointer.Type == PointerType.Touch)
        {
            return;
        }

        var hit = HitSegment(e);
        if (!ReferenceEquals(hit, _hover))
        {
            _hover = hit;
            Place();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hover is not null)
        {
            _hover = null;
            Place();
        }
    }

    private void OnAnyPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type == PointerType.Mouse && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var hit = HitSegment(e);
        if (!ReferenceEquals(hit, _pressed))
        {
            _pressed = hit;
            Place();
        }
    }

    private void OnAnyPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_pressed is not null)
        {
            _pressed = null;
            Place();
        }
    }

    #endregion

    #region 焦点与键盘

    /// <summary>Keyboard focus shows the highlight; a click focuses without it, so nothing stays lit after the pointer leaves.</summary>
    internal void OnSegmentFocused(Control segment, NavigationMethod method)
    {
        _focused = method is NavigationMethod.Tab or NavigationMethod.Directional ? segment : null;
        Place();
    }

    private void OnTunnelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        _navigable.Clear();
        var index = -1;
        foreach (var segment in Segments())
        {
            if (!segment.IsEffectivelyEnabled)
            {
                continue;
            }

            if (segment.IsFocused)
            {
                index = _navigable.Count;
            }

            _navigable.Add(segment);
        }

        if (index < 0)
        {
            return;
        }

        var vertical = Orientation == Orientation.Vertical;
        var rtl = !vertical && FlowDirection == Avalonia.Media.FlowDirection.RightToLeft;
        var forward = vertical ? Key.Down : rtl ? Key.Left : Key.Right;
        var backward = vertical ? Key.Up : rtl ? Key.Right : Key.Left;
        var last = _navigable.Count - 1;
        var target = e.Key == forward ? (index == last ? 0 : index + 1)
            : e.Key == backward ? (index == 0 ? last : index - 1)
            : e.Key == Key.Home ? 0
            : e.Key == Key.End ? last
            : -1;
        if (target < 0)
        {
            return;
        }

        e.Handled = true;
        _navigable[target].Focus(NavigationMethod.Directional);
    }

    #endregion

    private void OnSegmentClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is ButtonGroupItem item && ReferenceEquals(item.Group, this))
        {
            var data = ItemFromContainer(item) ?? item;
            RaiseEvent(new ButtonGroupActionEventArgs(ActionInvokedEvent, item, data));
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ButtonGroupAutomationPeer(this);

    private sealed class ButtonGroupAutomationPeer : ItemsControlAutomationPeer
    {
        public ButtonGroupAutomationPeer(ButtonGroup owner) : base(owner)
        {
        }

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
    }
}
