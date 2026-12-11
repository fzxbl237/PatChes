// Adapted from TKCode.Arc's Primitives/Popups/{ArcPopup,ArcPopupFrame,ArcPopupMotions}.cs (MIT).
using System;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PatChes.Controls.Arc;

/// <summary>
/// One half (enter or exit) of an <see cref="ArcPopup"/>'s motion, played on the popup's <see cref="ArcPopupFrame"/> so
/// the floating shadow moves with the surface.
/// </summary>
public abstract class ArcPopupMotion
{
    public RelativePoint Origin { get; set; } = new(0.5, 0, RelativeUnit.Relative);
    public Vector Offset { get; set; }
    public double Scale { get; protected set; } = 1;
    public bool FadeOnly { get; set; }
    public bool Fades { get; set; } = true;
    internal abstract MotionSpec OpacitySpec { get; }
    internal abstract MotionSpec TransformSpec { get; }
}

/// <summary>Enter motion: origin-aware scale + offset + fade.</summary>
public sealed class ArcPopupEnterMotion : ArcPopupMotion
{
    private readonly MotionSpec _spec;
    private readonly MotionSpec _transformSpec;

    internal ArcPopupEnterMotion(RelativePoint origin, Vector offset, double scale = 0.97, bool fadeOnly = false,
                                 TimeSpan? duration = null, Easing? easing = null, MotionSpec? transformSpec = null)
    {
        Origin = origin;
        Offset = offset;
        Scale = scale;
        FadeOnly = fadeOnly;
        _spec = MotionSpec.Tween(duration ?? ArcMotionPresets.Fast, easing ?? ArcEasings.Enter);
        _transformSpec = transformSpec ?? _spec;
    }

    internal override MotionSpec OpacitySpec => _spec;
    internal override MotionSpec TransformSpec => _transformSpec;
}

/// <summary>Exit motion: shorter than the enter, fades and shrinks slightly toward the origin.</summary>
public sealed class ArcPopupExitMotion : ArcPopupMotion
{
    private readonly MotionSpec _spec;

    public ArcPopupExitMotion(RelativePoint origin, double scale = 0.98, bool fadeOnly = false, TimeSpan? duration = null)
    {
        Origin = origin;
        Scale = scale;
        FadeOnly = fadeOnly;
        _spec = MotionSpec.Tween(duration ?? ArcMotionPresets.Instant, ArcEasings.Standard);
    }

    internal override MotionSpec OpacitySpec => _spec;
    internal override MotionSpec TransformSpec => _spec;
}

/// <summary>
/// The element an <see cref="ArcPopup"/> puts between its popup host and its surface. It draws the floating shadow
/// around the surface with the surface's corner radius and carries the popup's motion so the shadow fades, travels,
/// and scales with the surface.
/// </summary>
public sealed class ArcPopupFrame : Border
{
    private readonly Panel _slot = new();

    public ArcPopupFrame()
    {
        ClipToBounds = false;
        Child = _slot;
    }

    /// <summary>The popup surface this frame hosts.</summary>
    public Control? Surface
    {
        get => _slot.Children.Count > 0 ? _slot.Children[0] : null;
        internal set
        {
            if (Surface is { } previous)
            {
                previous.PropertyChanged -= HandleSurfacePropertyChanged;
            }
            _slot.Children.Clear();
            if (value is not null)
            {
                _slot.Children.Add(value);
                value.PropertyChanged += HandleSurfacePropertyChanged;
            }
            SyncCornerRadius();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (this.FindAncestorOfType<OverlayPopupHost>() is not { } host)
        {
            return;
        }
        for (var visual = this.GetVisualParent(); visual is not null; visual = visual.GetVisualParent())
        {
            visual.ClipToBounds = false;
            if (ReferenceEquals(visual, host))
            {
                break;
            }
        }
    }

    internal static Thickness RoomFor(BoxShadows shadows)
    {
        double left = 0, top = 0, right = 0, bottom = 0;
        foreach (var shadow in shadows)
        {
            if (shadow.IsInset)
            {
                continue;
            }
            var reach = Math.Max(0, shadow.Blur) + shadow.Spread;
            left = Math.Max(left, reach - shadow.OffsetX);
            right = Math.Max(right, reach + shadow.OffsetX);
            top = Math.Max(top, reach - shadow.OffsetY);
            bottom = Math.Max(bottom, reach + shadow.OffsetY);
        }
        return new Thickness(Math.Ceiling(left), Math.Ceiling(top), Math.Ceiling(right), Math.Ceiling(bottom));
    }

    private void HandleSurfacePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Border.CornerRadiusProperty || e.Property == TemplatedControl.CornerRadiusProperty)
        {
            SyncCornerRadius();
        }
    }

    private void SyncCornerRadius()
    {
        CornerRadius = Surface switch
        {
            Border border => border.CornerRadius,
            TemplatedControl templated => templated.CornerRadius,
            _ => default
        };
    }
}

/// <summary>
/// Anchored popup for Arc floating surfaces: Avalonia's <see cref="Popup"/> with Arc's placement (requested side,
/// <see cref="MarginToAnchor"/> preserved on flip), floating shadow drawn by an <see cref="ArcPopupFrame"/>,
/// and Arc enter/exit motion played on that frame.
/// </summary>
public class ArcPopup : Popup
{
    public static readonly StyledProperty<double> EnterOffsetProperty =
        AvaloniaProperty.Register<ArcPopup, double>(nameof(EnterOffset), 4);

    public static readonly StyledProperty<double> EnterScaleProperty =
        AvaloniaProperty.Register<ArcPopup, double>(nameof(EnterScale), 0.97);

    public static readonly StyledProperty<bool> IsInstantProperty =
        AvaloniaProperty.Register<ArcPopup, bool>(nameof(IsInstant));

    public static readonly StyledProperty<bool> IsExitInstantProperty =
        AvaloniaProperty.Register<ArcPopup, bool>(nameof(IsExitInstant));

    public static readonly StyledProperty<double> MarginToAnchorProperty =
        AvaloniaProperty.Register<ArcPopup, double>(nameof(MarginToAnchor), 8);

    public static readonly StyledProperty<bool> IsMotionEnabledProperty =
        AvaloniaProperty.Register<ArcPopup, bool>(nameof(IsMotionEnabled), true);

    public static readonly StyledProperty<PlacementMode?> RequestedPlacementProperty =
        AvaloniaProperty.Register<ArcPopup, PlacementMode?>(nameof(RequestedPlacement));

    public static readonly StyledProperty<BoxShadows> PopupRootShadowProperty =
        AvaloniaProperty.Register<ArcPopup, BoxShadows>(nameof(PopupRootShadow));

    public static readonly StyledProperty<BoxShadows> OverlayHostShadowProperty =
        AvaloniaProperty.Register<ArcPopup, BoxShadows>(nameof(OverlayHostShadow));

    public double EnterOffset
    {
        get => GetValue(EnterOffsetProperty);
        set => SetValue(EnterOffsetProperty, value);
    }

    public double EnterScale
    {
        get => GetValue(EnterScaleProperty);
        set => SetValue(EnterScaleProperty, value);
    }

    public bool IsInstant
    {
        get => GetValue(IsInstantProperty);
        set => SetValue(IsInstantProperty, value);
    }

    public bool IsExitInstant
    {
        get => GetValue(IsExitInstantProperty);
        set => SetValue(IsExitInstantProperty, value);
    }

    public double MarginToAnchor
    {
        get => GetValue(MarginToAnchorProperty);
        set => SetValue(MarginToAnchorProperty, value);
    }

    public bool IsMotionEnabled
    {
        get => GetValue(IsMotionEnabledProperty);
        set => SetValue(IsMotionEnabledProperty, value);
    }

    public PlacementMode? RequestedPlacement
    {
        get => GetValue(RequestedPlacementProperty);
        set => SetValue(RequestedPlacementProperty, value);
    }

    public BoxShadows PopupRootShadow
    {
        get => GetValue(PopupRootShadowProperty);
        set => SetValue(PopupRootShadowProperty, value);
    }

    public BoxShadows OverlayHostShadow
    {
        get => GetValue(OverlayHostShadowProperty);
        set => SetValue(OverlayHostShadowProperty, value);
    }

    public ArcPopupMotion? OpenMotion { get; set; }
    public ArcPopupMotion? CloseMotion { get; set; }
    public bool IsVerticalFlipped { get; private set; }
    public bool IsHorizontalFlipped { get; private set; }
    public event EventHandler? PositionFlipped;

    static ArcPopup()
    {
        IsLightDismissEnabledProperty.OverrideDefaultValue<ArcPopup>(true);
        ShouldUseOverlayLayerProperty.OverrideDefaultValue<ArcPopup>(true);
        ChildProperty.OverrideMetadata<ArcPopup>(new StyledPropertyMetadata<Control?>(coerce: static (popup, child) =>
            popup is ArcPopup arcPopup ? arcPopup.HostChild(child) : child));
        IsOpenProperty.OverrideMetadata<ArcPopup>(new StyledPropertyMetadata<bool>(coerce: static (popup, open) =>
            popup is ArcPopup arcPopup ? arcPopup.CoerceIsOpen(open) : open));
        InputElement.PointerMovedEvent.AddClassHandler<TopLevel>(TrackPointer, RoutingStrategies.Tunnel, true);
        InputElement.PointerPressedEvent.AddClassHandler<TopLevel>(TrackPointer, RoutingStrategies.Tunnel, true);
    }

    private ArcPopupFrame? _frame;
    private MotionValue<double>? _opacity;
    private MotionValue<Vector>? _translate;
    private MotionValue<double>? _scale;
    private readonly MatrixTransform _motionTransform = new();
    private ArcPopupMotion? _playing;
    private bool _frameMoved;
    private bool _exiting;
    private bool _finishingExit;
    private bool _awaitingRest;
    private int _motionGeneration;
    private TopLevel? _dismissTopLevel;
    private bool _forcedNativeWindow;

    public ArcPopup()
    {
        var floating = this.GetResourceObservable("PatChesToastShadowFloating");
        Bind(PopupRootShadowProperty, floating, BindingPriority.Style);
        Bind(OverlayHostShadowProperty, floating, BindingPriority.Style);
        SetCurrentValue(RequestedPlacementProperty, PlacementMode.Bottom);
        SetCurrentValue(PlacementProperty, PlacementMode.Custom);
        CustomPopupPlacementCallback = HandlePlacement;
        Opened += HandleOpened;
        Closed += HandleClosed;
        UpdateMotions();
    }

    public Control? Surface => Child is ArcPopupFrame frame ? frame.Surface : Child;

    public void Reposition()
    {
        if (!IsOpen)
        {
            return;
        }
        var offset = VerticalOffset;
        SetCurrentValue(VerticalOffsetProperty, offset + 1);
        SetCurrentValue(VerticalOffsetProperty, offset);
    }

    #region Frame

    private Control? HostChild(Control? surface)
    {
        if (surface is null or ArcPopupFrame)
        {
            if (surface is null && _frame is not null)
            {
                _frame.Surface = null;
            }
            return surface;
        }
        if (_frame is null)
        {
            _frame = new ArcPopupFrame();
            _opacity = new MotionValue<double>(_frame, 1, MotionVectors.Double);
            _translate = new MotionValue<Vector>(_frame, default, MotionVectors.Vector);
            _scale = new MotionValue<double>(_frame, 1, MotionVectors.Double);
            _opacity.Changed += _ => ApplyMotion();
            _translate.Changed += _ => ApplyMotion();
            _scale.Changed += _ => ApplyMotion();
            SyncShadow(ShouldUseOverlayLayer);
        }
        if (!ReferenceEquals(_frame.Surface, surface))
        {
            _frame.Surface = null;
            _frame.Surface = surface;
        }
        return _frame;
    }

    private void AvoidOverlayLayerInPopupWindow()
    {
        if (!ShouldUseOverlayLayer || (PlacementTarget ?? Parent as Control) is not { } target ||
            TopLevel.GetTopLevel(target) is not PopupRoot)
        {
            return;
        }
        _forcedNativeWindow = true;
        SetCurrentValue(ShouldUseOverlayLayerProperty, false);
    }

    private void SyncShadow(bool overlay)
    {
        if (_frame is null)
        {
            return;
        }
        var shadow = overlay ? OverlayHostShadow : PopupRootShadow;
        _frame.BoxShadow = shadow;
        _frame.Margin = overlay ? default : ArcPopupFrame.RoomFor(shadow);
    }

    #endregion

    #region Placement

    protected virtual void OnPlacementResolved(CustomPopupPlacement placement, Thickness shadow, double marginToAnchor,
                                               bool isOverlayHost, bool flipX, bool flipY)
    {
    }

    protected virtual void AdjustPlacementAnchor(CustomPopupPlacement placement)
    {
    }

    protected bool IsHostedInPopupWindow(bool isOverlayHost) =>
        !isOverlayHost && Child is { } child && TopLevel.GetTopLevel(child) is PopupRoot;

    private void HandlePlacement(CustomPopupPlacement placement)
    {
        var requested = RequestedPlacement is { } side && side != PlacementMode.Custom ? side : PlacementMode.Bottom;
        var topLevel = TopLevel.GetTopLevel(placement.Target);
        var isOverlayHost = !(Child is { } child && TopLevel.GetTopLevel(child) is PopupRoot);
        var room = Child is ArcPopupFrame frame ? frame.Margin : placement.Deflate;
        var margin = MarginToAnchor;
        if (requested == PlacementMode.Pointer)
        {
            placement.AnchorRectangle = new Rect(PointerPosition(topLevel, placement.AnchorRectangle), new Size(1, 1));
        }
        (placement.Anchor, placement.Gravity) = AnchorAndGravity(requested);
        AdjustPlacementAnchor(placement);
        GrowAnchor(placement, requested, margin, isOverlayHost ? default : room);
        var surfaceSize = placement.PopupSize.Deflate(room);
        var bounds = topLevel is null ? (Rect?)null : ConstraintBounds(topLevel, isOverlayHost);
        var (_, flipX, flipY) = bounds is { } predicted ? Resolve(placement, surfaceSize, predicted) : (default, false, false);
        OnPlacementResolved(placement, room, margin, isOverlayHost, flipX, flipY);
        if (bounds is { } final)
        {
            (var surface, flipX, flipY) = Resolve(placement, surfaceSize, final);
            var hostRoom = placement.Deflate;
            placement.Anchor = PopupAnchor.TopLeft;
            placement.Gravity = PopupGravity.BottomRight;
            placement.AnchorRectangle = new Rect(surface.X + hostRoom.Left - room.Left, surface.Y + hostRoom.Top - room.Top, 1, 1);
            placement.Offset = default;
            var resize = PopupPositionerConstraintAdjustment.None;
            if ((placement.ConstraintAdjustment & PopupPositionerConstraintAdjustment.ResizeX) != 0 && !FitsX(surface, final))
            {
                resize |= PopupPositionerConstraintAdjustment.ResizeX;
            }
            if ((placement.ConstraintAdjustment & PopupPositionerConstraintAdjustment.ResizeY) != 0 && !FitsY(surface, final))
            {
                resize |= PopupPositionerConstraintAdjustment.ResizeY;
            }
            placement.ConstraintAdjustment = resize;
        }
        if (flipX != IsHorizontalFlipped || flipY != IsVerticalFlipped)
        {
            IsHorizontalFlipped = flipX;
            IsVerticalFlipped = flipY;
            PositionFlipped?.Invoke(this, EventArgs.Empty);
        }
    }

    private (PopupAnchor Anchor, PopupGravity Gravity) AnchorAndGravity(PlacementMode placement) => placement switch
    {
        PlacementMode.Top => (PopupAnchor.Top, PopupGravity.Top),
        PlacementMode.Left => (PopupAnchor.Left, PopupGravity.Left),
        PlacementMode.Right => (PopupAnchor.Right, PopupGravity.Right),
        PlacementMode.Center => (PopupAnchor.None, PopupGravity.None),
        PlacementMode.Pointer => (PopupAnchor.TopLeft, PopupGravity.BottomRight),
        PlacementMode.AnchorAndGravity => (PlacementAnchor, PlacementGravity),
        PlacementMode.TopEdgeAlignedLeft => (PopupAnchor.TopLeft, PopupGravity.TopRight),
        PlacementMode.TopEdgeAlignedRight => (PopupAnchor.TopRight, PopupGravity.TopLeft),
        PlacementMode.BottomEdgeAlignedLeft => (PopupAnchor.BottomLeft, PopupGravity.BottomRight),
        PlacementMode.BottomEdgeAlignedRight => (PopupAnchor.BottomRight, PopupGravity.BottomLeft),
        PlacementMode.LeftEdgeAlignedTop => (PopupAnchor.TopLeft, PopupGravity.BottomLeft),
        PlacementMode.LeftEdgeAlignedBottom => (PopupAnchor.BottomLeft, PopupGravity.TopLeft),
        PlacementMode.RightEdgeAlignedTop => (PopupAnchor.TopRight, PopupGravity.BottomRight),
        PlacementMode.RightEdgeAlignedBottom => (PopupAnchor.BottomRight, PopupGravity.TopRight),
        _ => (PopupAnchor.Bottom, PopupGravity.Bottom)
    };

    private static bool IsVertical(PlacementMode placement) => placement is PlacementMode.Top or PlacementMode.Bottom or
        PlacementMode.TopEdgeAlignedLeft or PlacementMode.TopEdgeAlignedRight or
        PlacementMode.BottomEdgeAlignedLeft or PlacementMode.BottomEdgeAlignedRight;

    private static bool IsHorizontal(PlacementMode placement) => placement is PlacementMode.Left or PlacementMode.Right or
        PlacementMode.LeftEdgeAlignedTop or PlacementMode.LeftEdgeAlignedBottom or
        PlacementMode.RightEdgeAlignedTop or PlacementMode.RightEdgeAlignedBottom;

    private static void GrowAnchor(CustomPopupPlacement placement, PlacementMode requested, double margin, Thickness windowShadow)
    {
        var anchor = placement.AnchorRectangle;
        if (IsVertical(requested))
        {
            var above = margin + windowShadow.Bottom;
            var below = margin + windowShadow.Top;
            placement.AnchorRectangle = new Rect(anchor.X, anchor.Y - above, anchor.Width, anchor.Height + above + below);
        }
        else if (IsHorizontal(requested))
        {
            var before = margin + windowShadow.Right;
            var after = margin + windowShadow.Left;
            placement.AnchorRectangle = new Rect(anchor.X - before, anchor.Y, anchor.Width + before + after, anchor.Height);
        }
        else if (requested == PlacementMode.Pointer && margin != 0)
        {
            placement.AnchorRectangle = anchor.Inflate(margin);
        }
    }

    private static Rect ConstraintBounds(TopLevel topLevel, bool isOverlayHost)
    {
        if (!isOverlayHost && topLevel.Screens?.ScreenFromTopLevel(topLevel) is { } screen)
        {
            var area = screen.WorkingArea;
            var topLeft = topLevel.PointToClient(area.TopLeft);
            var bottomRight = topLevel.PointToClient(area.BottomRight);
            return new Rect(topLeft, bottomRight);
        }
        var insets = topLevel.InsetsManager?.SafeAreaPadding ?? default;
        return new Rect(topLevel.ClientSize).Deflate(insets);
    }

    private static (Rect Surface, bool FlipX, bool FlipY) Resolve(CustomPopupPlacement placement, Size size, Rect bounds)
    {
        var adjustment = placement.ConstraintAdjustment;
        var rect = Unconstrained(placement, placement.Anchor, placement.Gravity, size);
        var flipX = false;
        var flipY = false;
        if ((adjustment & PopupPositionerConstraintAdjustment.FlipX) != 0 && !FitsX(rect, bounds))
        {
            var flipped = Unconstrained(placement, FlipX(placement.Anchor), FlipX(placement.Gravity), size);
            if (FitsX(flipped, bounds))
            {
                rect = rect.WithX(flipped.X);
                flipX = true;
            }
        }
        if ((adjustment & PopupPositionerConstraintAdjustment.SlideX) != 0)
        {
            rect = rect.WithX(Math.Max(rect.X, bounds.X));
            if (rect.Right > bounds.Right)
            {
                rect = rect.WithX(bounds.Right - rect.Width);
            }
        }
        if ((adjustment & PopupPositionerConstraintAdjustment.FlipY) != 0 && !FitsY(rect, bounds))
        {
            var flipped = Unconstrained(placement, FlipY(placement.Anchor), FlipY(placement.Gravity), size);
            if (FitsY(flipped, bounds))
            {
                rect = rect.WithY(flipped.Y);
                flipY = true;
            }
        }
        if ((adjustment & PopupPositionerConstraintAdjustment.SlideY) != 0)
        {
            rect = rect.WithY(Math.Max(rect.Y, bounds.Y));
            if (rect.Bottom > bounds.Bottom)
            {
                rect = rect.WithY(bounds.Bottom - rect.Height);
            }
        }
        return (rect, flipX, flipY);
    }

    private static bool FitsX(Rect rect, Rect bounds) => rect.X >= bounds.X && rect.Right <= bounds.Right;
    private static bool FitsY(Rect rect, Rect bounds) => rect.Y >= bounds.Y && rect.Bottom <= bounds.Bottom;

    private static Rect Unconstrained(CustomPopupPlacement placement, PopupAnchor anchor, PopupGravity gravity, Size size)
    {
        var rect = placement.AnchorRectangle;
        var x = (anchor & PopupAnchor.Left) != 0 ? rect.X : (anchor & PopupAnchor.Right) != 0 ? rect.Right : rect.X + rect.Width / 2;
        var y = (anchor & PopupAnchor.Top) != 0 ? rect.Y : (anchor & PopupAnchor.Bottom) != 0 ? rect.Bottom : rect.Y + rect.Height / 2;
        x += (gravity & PopupGravity.Left) != 0 ? -size.Width : (gravity & PopupGravity.Right) != 0 ? 0 : -size.Width / 2;
        y += (gravity & PopupGravity.Top) != 0 ? -size.Height : (gravity & PopupGravity.Bottom) != 0 ? 0 : -size.Height / 2;
        return new Rect(new Point(x, y) + placement.Offset, size);
    }

    private static PopupAnchor FlipX(PopupAnchor anchor) => (anchor & PopupAnchor.HorizontalMask) switch
    {
        PopupAnchor.Left => (anchor & ~PopupAnchor.HorizontalMask) | PopupAnchor.Right,
        PopupAnchor.Right => (anchor & ~PopupAnchor.HorizontalMask) | PopupAnchor.Left,
        _ => anchor
    };

    private static PopupAnchor FlipY(PopupAnchor anchor) => (anchor & PopupAnchor.VerticalMask) switch
    {
        PopupAnchor.Top => (anchor & ~PopupAnchor.VerticalMask) | PopupAnchor.Bottom,
        PopupAnchor.Bottom => (anchor & ~PopupAnchor.VerticalMask) | PopupAnchor.Top,
        _ => anchor
    };

    private static PopupGravity FlipX(PopupGravity gravity) =>
        (gravity & (PopupGravity.Left | PopupGravity.Right)) switch
        {
            PopupGravity.Left => (gravity & ~PopupGravity.Left) | PopupGravity.Right,
            PopupGravity.Right => (gravity & ~PopupGravity.Right) | PopupGravity.Left,
            _ => gravity
        };

    private static PopupGravity FlipY(PopupGravity gravity) =>
        (gravity & (PopupGravity.Top | PopupGravity.Bottom)) switch
        {
            PopupGravity.Top => (gravity & ~PopupGravity.Top) | PopupGravity.Bottom,
            PopupGravity.Bottom => (gravity & ~PopupGravity.Bottom) | PopupGravity.Top,
            _ => gravity
        };

    private sealed class PointerSlot
    {
        public Point Position;
    }

    private static readonly ConditionalWeakTable<TopLevel, PointerSlot> s_pointers = new();

    private static void TrackPointer(TopLevel topLevel, PointerEventArgs e) =>
        s_pointers.GetOrCreateValue(topLevel).Position = e.GetPosition(topLevel);

    private static Point PointerPosition(TopLevel? topLevel, Rect anchor) =>
        topLevel is not null && s_pointers.TryGetValue(topLevel, out var slot) ? slot.Position : anchor.Center;

    #endregion

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == PlacementProperty && change.GetNewValue<PlacementMode>() is var placement &&
            placement != PlacementMode.Custom)
        {
            SetCurrentValue(RequestedPlacementProperty, placement);
            SetCurrentValue(PlacementProperty, PlacementMode.Custom);
        }
        if (change.Property == PlacementProperty || change.Property == RequestedPlacementProperty || change.Property == EnterOffsetProperty ||
            change.Property == EnterScaleProperty || change.Property == IsInstantProperty || change.Property == IsExitInstantProperty ||
            change.Property == ArcMotion.LevelProperty || change.Property == PlacementTargetProperty)
        {
            UpdateMotions();
        }
        if (change.Property == IsOpenProperty && change.GetNewValue<bool>())
        {
            UpdateMotions();
            AvoidOverlayLayerInPopupWindow();
            SyncShadow(ShouldUseOverlayLayer);
        }
        else if (change.Property == PopupRootShadowProperty || change.Property == OverlayHostShadowProperty ||
                 change.Property == ShouldUseOverlayLayerProperty)
        {
            SyncShadow(IsOpen ? IsUsingOverlayLayer : ShouldUseOverlayLayer);
        }
        else if (change.Property == MarginToAnchorProperty || change.Property == RequestedPlacementProperty)
        {
            Reposition();
        }
        base.OnPropertyChanged(change);
    }

    private void UpdateMotions()
    {
        var level = MotionLevel();
        IsMotionEnabled = level != ArcMotionLevel.Off;
        var (origin, direction) = OriginFor(RequestedPlacement ?? Placement);
        var fadeOnly = level == ArcMotionLevel.Reduced || IsInstant;
        var offset = direction * EnterOffset;
        OpenMotion = new ArcPopupEnterMotion(origin, offset, EnterScale, fadeOnly,
            duration: fadeOnly ? ArcMotionPresets.Instant : ArcMotionPresets.Fast,
            transformSpec: fadeOnly ? null : MotionSpec.Spring(ArcSpring.Snappy));
        CloseMotion = IsExitInstant && level == ArcMotionLevel.Full
            ? null
            : new ArcPopupExitMotion(origin, 0.98, level == ArcMotionLevel.Reduced);
    }

    private ArcMotionLevel MotionLevel() =>
        PlacementTarget is { } target ? ArcMotion.GetEffectiveLevel(target) : ArcMotion.GetEffectiveLevel(this);

    internal static (RelativePoint Origin, Vector Direction) OriginFor(PlacementMode placement) => placement switch
    {
        PlacementMode.Top or PlacementMode.TopEdgeAlignedLeft or PlacementMode.TopEdgeAlignedRight
            => (new RelativePoint(0.5, 1, RelativeUnit.Relative), new Vector(0, 1)),
        PlacementMode.Left or PlacementMode.LeftEdgeAlignedTop or PlacementMode.LeftEdgeAlignedBottom
            => (new RelativePoint(1, 0.5, RelativeUnit.Relative), new Vector(1, 0)),
        PlacementMode.Right or PlacementMode.RightEdgeAlignedTop or PlacementMode.RightEdgeAlignedBottom
            => (new RelativePoint(0, 0.5, RelativeUnit.Relative), new Vector(-1, 0)),
        PlacementMode.Pointer => (new RelativePoint(0, 0, RelativeUnit.Relative), new Vector(0, -1)),
        _ => (new RelativePoint(0.5, 0, RelativeUnit.Relative), new Vector(0, -1))
    };

    #region Motion

    private bool CanAnimate(ArcPopupMotion? motion) =>
        motion is not null && IsMotionEnabled && _frame is { } frame && TopLevel.GetTopLevel(frame) is not null &&
        MotionLevel() != ArcMotionLevel.Off;

    private bool CoerceIsOpen(bool open)
    {
        if (open)
        {
            if (_exiting)
            {
                _exiting = false;
                var generation = ++_motionGeneration;
                Dispatcher.UIThread.Post(() =>
                {
                    if (generation == _motionGeneration && IsOpen)
                    {
                        PlayEnter(fromCurrent: true);
                    }
                });
            }
            return true;
        }
        if (_finishingExit || _frame is not { } frame || !IsInsidePopup(frame))
        {
            return false;
        }
        if (_exiting)
        {
            return true;
        }
        if (!CanAnimate(CloseMotion))
        {
            return false;
        }
        _exiting = true;
        var exit = ++_motionGeneration;
        Dispatcher.UIThread.Post(() => PlayExit(exit));
        return true;
    }

    private void HandleOpened(object? sender, EventArgs e)
    {
        SyncShadow(IsUsingOverlayLayer);
        HookLightDismiss();
        HookAnchorTracking();
        if (!CanAnimate(OpenMotion))
        {
            StopMotion();
            return;
        }
        PlayEnter(fromCurrent: false);
    }

    private void HandleClosed(object? sender, EventArgs e)
    {
        if (_forcedNativeWindow)
        {
            _forcedNativeWindow = false;
            SetCurrentValue(ShouldUseOverlayLayerProperty, true);
        }
        _exiting = false;
        _motionGeneration++;
        UnhookLightDismiss();
        UnhookAnchorTracking();
        StopMotion();
    }

    private void PlayEnter(bool fromCurrent)
    {
        if (OpenMotion is not { } motion || !CanAnimate(motion) || _opacity is null || _translate is null || _scale is null)
        {
            StopMotion();
            return;
        }
        _motionGeneration++;
        _playing = motion;
        if (!fromCurrent)
        {
            _opacity.Jump(motion.Fades ? 0 : 1);
            _translate.Jump(motion.FadeOnly ? default : motion.Offset);
            _scale.Jump(motion.FadeOnly ? 1 : motion.Scale);
        }
        _opacity.AnimateTo(1, motion.OpacitySpec);
        _translate.AnimateTo(default, motion.TransformSpec);
        _scale.AnimateTo(1, motion.TransformSpec);
        AwaitRest();
    }

    private void PlayExit(int generation)
    {
        if (generation != _motionGeneration || !_exiting)
        {
            return;
        }
        if (CloseMotion is not { } motion || !CanAnimate(motion) || _opacity is null || _translate is null || _scale is null)
        {
            FinishExit();
            return;
        }
        _playing = motion;
        _opacity.AnimateTo(motion.Fades ? 0 : 1, motion.OpacitySpec);
        _translate.AnimateTo(motion.FadeOnly ? default : motion.Offset, motion.TransformSpec);
        _scale.AnimateTo(motion.FadeOnly ? 1 : motion.Scale, motion.TransformSpec);
        AwaitRest();
    }

    private void AwaitRest()
    {
        _awaitingRest = true;
        CheckRest();
    }

    private void CheckRest()
    {
        if (!_awaitingRest || _opacity is null || _translate is null || _scale is null ||
            _opacity.Value != _opacity.Target || _translate.Value != _translate.Target || _scale.Value != _scale.Target)
        {
            return;
        }
        _awaitingRest = false;
        var generation = _motionGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _motionGeneration)
            {
                return;
            }
            if (_exiting)
            {
                FinishExit();
            }
            else
            {
                ResetFrame();
            }
        });
    }

    private void FinishExit()
    {
        _exiting = false;
        _finishingExit = true;
        try
        {
            CoerceValue(IsOpenProperty);
        }
        finally
        {
            _finishingExit = false;
        }
    }

    private void StopMotion()
    {
        _awaitingRest = false;
        if (_frameMoved)
        {
            _opacity?.Jump(1);
            _translate?.Jump(default);
            _scale?.Jump(1);
        }
        ResetFrame();
    }

    private void ApplyMotion()
    {
        if (_frame is not { } frame || _opacity is null || _translate is null || _scale is null)
        {
            return;
        }
        var scale = _scale.Value;
        var translate = _translate.Value;
        frame.Opacity = Math.Clamp(_opacity.Value, 0, 1);
        frame.RenderTransformOrigin = _playing?.Origin ?? RelativePoint.TopLeft;
        _motionTransform.Matrix = Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(translate.X, translate.Y);
        if (!ReferenceEquals(frame.RenderTransform, _motionTransform))
        {
            frame.RenderTransform = _motionTransform;
        }
        _frameMoved = true;
        CheckRest();
    }

    private void ResetFrame()
    {
        if (!_frameMoved || _frame is not { } frame)
        {
            return;
        }
        _frameMoved = false;
        frame.Opacity = 1;
        if (ReferenceEquals(frame.RenderTransform, _motionTransform))
        {
            frame.RenderTransform = null;
        }
    }

    #endregion

    #region Anchor tracking

    private Control? _trackedAnchor;
    private Rect _trackedRect;

    private void HookAnchorTracking()
    {
        UnhookAnchorTracking();
        if (PlacementTarget is not { } anchor)
        {
            return;
        }
        _trackedAnchor = anchor;
        _trackedRect = AnchorRect(anchor);
        anchor.LayoutUpdated += HandleAnchorLayoutUpdated;
    }

    private void UnhookAnchorTracking()
    {
        if (_trackedAnchor is { } anchor)
        {
            anchor.LayoutUpdated -= HandleAnchorLayoutUpdated;
            _trackedAnchor = null;
        }
    }

    private void HandleAnchorLayoutUpdated(object? sender, EventArgs e)
    {
        if (_trackedAnchor is not { } anchor || !IsOpen)
        {
            return;
        }
        var rect = AnchorRect(anchor);
        if (rect == _trackedRect)
        {
            return;
        }
        _trackedRect = rect;
        Reposition();
    }

    private static Rect AnchorRect(Control anchor) =>
        TopLevel.GetTopLevel(anchor) is { } topLevel && anchor.TransformToVisual(topLevel) is { } transform
            ? new Rect(anchor.Bounds.Size).TransformToAABB(transform)
            : default;

    #endregion

    #region Light dismiss

    private void HookLightDismiss()
    {
        UnhookLightDismiss();
        if (!IsLightDismissEnabled || OverlayDismissEventPassThrough)
        {
            return;
        }
        var anchor = PlacementTarget ?? Parent as Visual;
        if (anchor is null || TopLevel.GetTopLevel(anchor) is not { } topLevel)
        {
            return;
        }
        _dismissTopLevel = topLevel;
        topLevel.AddHandler(InputElement.PointerPressedEvent, HandleTopLevelPressed, RoutingStrategies.Tunnel, true);
    }

    private void UnhookLightDismiss()
    {
        if (_dismissTopLevel is { } topLevel)
        {
            topLevel.RemoveHandler(InputElement.PointerPressedEvent, HandleTopLevelPressed);
            _dismissTopLevel = null;
        }
    }

    private void HandleTopLevelPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!IsOpen || !IsLightDismissEnabled || OverlayDismissEventPassThrough || !IsLightDismissLayer(e.Source))
        {
            return;
        }
        e.Handled = true;
        SetCurrentValue(IsOpenProperty, false);
    }

    private static bool IsLightDismissLayer(object? source) =>
        source is Border border && border.GetVisualParent() is VisualLayerManager manager && !ReferenceEquals(manager.Child, border);

    #endregion
}
