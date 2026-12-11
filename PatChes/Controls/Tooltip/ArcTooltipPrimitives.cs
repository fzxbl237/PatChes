// Adapted from TKCode.Arc's Primitives/{SpringSizeDecorator,ArcContentSwap}.cs (MIT).
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;

namespace PatChes.Controls.Arc;

/// <summary>Which dimension of <see cref="SpringSizeDecorator"/> follows its content on a spring.</summary>
public enum SpringSizeAxis
{
    Width,
    Height,
    Both
}

/// <summary>
/// The decorator's size follows its child's desired size on a spring. Only content-driven changes animate;
/// passive changes and the first measure jump.
/// </summary>
public class SpringSizeDecorator : Decorator
{
    public static readonly StyledProperty<SpringSizeAxis> AxisProperty =
        AvaloniaProperty.Register<SpringSizeDecorator, SpringSizeAxis>(nameof(Axis), SpringSizeAxis.Width);

    public static readonly StyledProperty<ArcSpring> SpringProperty =
        AvaloniaProperty.Register<SpringSizeDecorator, ArcSpring>(nameof(Spring), ArcSpring.Morph);

    public static readonly StyledProperty<ArcSpring?> ShrinkSpringProperty =
        AvaloniaProperty.Register<SpringSizeDecorator, ArcSpring?>(nameof(ShrinkSpring));

    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<SpringSizeDecorator, bool>(nameof(IsExpanded), true);

    public static readonly StyledProperty<double> ClipOverflowProperty =
        AvaloniaProperty.Register<SpringSizeDecorator, double>(nameof(ClipOverflow), 12);

    public static readonly StyledProperty<double> CrossClipOverflowProperty =
        AvaloniaProperty.Register<SpringSizeDecorator, double>(nameof(CrossClipOverflow), double.NaN);

    public static readonly StyledProperty<bool> IsHeldProperty =
        AvaloniaProperty.Register<SpringSizeDecorator, bool>(nameof(IsHeld));

    public static readonly StyledProperty<bool> CapsToAvailableProperty =
        AvaloniaProperty.Register<SpringSizeDecorator, bool>(nameof(CapsToAvailable));

    public SpringSizeAxis Axis { get => GetValue(AxisProperty); set => SetValue(AxisProperty, value); }
    public ArcSpring Spring { get => GetValue(SpringProperty); set => SetValue(SpringProperty, value); }
    public ArcSpring? ShrinkSpring { get => GetValue(ShrinkSpringProperty); set => SetValue(ShrinkSpringProperty, value); }
    public bool IsExpanded { get => GetValue(IsExpandedProperty); set => SetValue(IsExpandedProperty, value); }
    public double ClipOverflow { get => GetValue(ClipOverflowProperty); set => SetValue(ClipOverflowProperty, value); }
    public double CrossClipOverflow { get => GetValue(CrossClipOverflowProperty); set => SetValue(CrossClipOverflowProperty, value); }
    public bool IsHeld { get => GetValue(IsHeldProperty); set => SetValue(IsHeldProperty, value); }
    public bool CapsToAvailable { get => GetValue(CapsToAvailableProperty); set => SetValue(CapsToAvailableProperty, value); }
    public bool IsMoving => _size?.IsAnimating == true;

    static SpringSizeDecorator()
    {
        AffectsMeasure<SpringSizeDecorator>(AxisProperty, IsExpandedProperty, IsHeldProperty, CapsToAvailableProperty);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsHeldProperty && !change.GetNewValue<bool>() && _hasSize && !SameSize(_size?.Target ?? _rest, _lastTarget))
        {
            if (!IsLoaded || !ArcMotion.IsFull(this))
            {
                JumpTo(_lastTarget);
            }
            else
            {
                var current = Current;
                var shrinking = _lastTarget.Width < current.Width || _lastTarget.Height < current.Height;
                AnimateTo(_lastTarget, shrinking);
            }
        }
    }

    private MotionValue<Size>? _size;
    private Size _rest;
    private bool _hasSize;
    private Size? _lastAvailable;
    private Size _lastTarget;
    private RectangleGeometry? _clip;
    private double _measuredHeight;
    private Size _laidOut;
    private double _scale = 1;

    protected override Size MeasureOverride(Size availableSize)
    {
        var child = Child;
        if (child is null)
        {
            return default;
        }
        var axis = Axis;
        var caps = CapsToAvailable;
        var measureSize = axis switch
        {
            SpringSizeAxis.Width => caps ? availableSize : availableSize.WithWidth(double.PositiveInfinity),
            SpringSizeAxis.Height => availableSize.WithHeight(double.PositiveInfinity),
            _ => caps ? availableSize : new Size(double.PositiveInfinity, double.PositiveInfinity)
        };
        child.Measure(measureSize);
        var target = child.DesiredSize;
        if (axis != SpringSizeAxis.Width && !IsExpanded)
        {
            target = target.WithHeight(0);
        }
        if (!_hasSize)
        {
            _hasSize = true;
            _rest = target;
            _lastTarget = target;
        }
        var passive = _lastAvailable is { } last && !SameSize(last, availableSize);
        _lastAvailable = availableSize;
        if (!SameSize(target, _lastTarget))
        {
            var shrinking = target.Width < _lastTarget.Width || target.Height < _lastTarget.Height;
            _lastTarget = target;
            if (!IsHeld)
            {
                if (!IsLoaded || passive || !ArcMotion.IsFull(this))
                {
                    JumpTo(target);
                }
                else
                {
                    AnimateTo(target, shrinking);
                }
            }
        }
        var current = Current;
        var result = axis switch
        {
            SpringSizeAxis.Width => new Size(current.Width, target.Height),
            SpringSizeAxis.Height => new Size(target.Width, current.Height),
            _ => current
        };
        _measuredHeight = result.Height;
        if (axis != SpringSizeAxis.Height)
        {
            UpdateClip(result);
        }
        return new Size(Math.Min(result.Width, availableSize.Width), Math.Min(result.Height, availableSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var child = Child;
        if (child is null)
        {
            return finalSize;
        }
        var desired = child.DesiredSize;
        var rect = Axis switch
        {
            SpringSizeAxis.Width => new Rect(child.HorizontalAlignment switch
            {
                HorizontalAlignment.Left => 0,
                HorizontalAlignment.Right => finalSize.Width - desired.Width,
                _ => (finalSize.Width - desired.Width) / 2
            }, 0, desired.Width, finalSize.Height),
            SpringSizeAxis.Height => new Rect(0, 0, finalSize.Width, Math.Max(desired.Height, 0)),
            _ => new Rect(0, 0, desired.Width, desired.Height)
        };
        child.Arrange(rect);
        if (Axis == SpringSizeAxis.Height)
        {
            UpdateClip(new Size(finalSize.Width, _measuredHeight));
        }
        return finalSize;
    }

    private Size Current => _size?.Value ?? _rest;

    private void JumpTo(Size target)
    {
        if (_size is null)
        {
            _rest = target;
            return;
        }
        _size.Jump(target);
    }

    private void AnimateTo(Size target, bool shrinking)
    {
        _size ??= CreateValue(_rest);
        var spring = shrinking && ShrinkSpring is { } shrink ? shrink : Spring;
        _ = _size.AnimateTo(target, MotionSpec.Spring(spring));
    }

    private MotionValue<Size> CreateValue(Size initial)
    {
        var value = new MotionValue<Size>(this, initial, MotionVectors.Size);
        value.Changed += v =>
        {
            var snapped = new Size(Math.Round(v.Width * _scale), Math.Round(v.Height * _scale));
            if (snapped != _laidOut || SameSize(v, value.Target))
            {
                _laidOut = snapped;
                InvalidateMeasure();
            }
        };
        return value;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
    }

    private void UpdateClip(Size size)
    {
        var animating = _size?.IsAnimating == true || (IsHeld && _hasSize && !SameSize(Current, _lastTarget));
        var cross = CrossClipOverflow;
        Rect? clip;
        if (Axis == SpringSizeAxis.Width)
        {
            cross = double.IsNaN(cross) ? size.Height * 0.5 : cross;
            clip = animating ? new Rect(-ClipOverflow, -cross, size.Width + 2 * ClipOverflow, size.Height + 2 * cross) : null;
        }
        else
        {
            cross = Axis == SpringSizeAxis.Height && !double.IsNaN(cross) ? cross : 0;
            clip = animating || !IsExpanded ? new Rect(-cross, 0, size.Width + 2 * cross, size.Height) : null;
        }
        if (clip is not { } rect)
        {
            if (Clip is not null)
            {
                Clip = null;
            }
            return;
        }
        _clip ??= new RectangleGeometry();
        _clip.Rect = rect;
        Clip = _clip;
        InvalidateVisual();
    }

    private static bool SameSize(Size a, Size b) => Same(a.Width, b.Width) && Same(a.Height, b.Height);
    private static bool Same(double a, double b) => a.Equals(b) || Math.Abs(a - b) < 0.5;
}

/// <summary>How <see cref="ArcContentSwap"/> moves between contents.</summary>
public enum ContentSwapMode
{
    None,
    Fade,
    BlurSwap,
    Roll,
    Pop,
    Slide,
    Label,
    Crossfade,
    Lift
}

/// <summary>
/// Content presenter that animates content changes (blur swap, fade, directional roll).
/// </summary>
public class ArcContentSwap : Control
{
    public static readonly StyledProperty<object?> ContentProperty =
        ContentControl.ContentProperty.AddOwner<ArcContentSwap>();

    public static readonly StyledProperty<IDataTemplate?> ContentTemplateProperty =
        ContentControl.ContentTemplateProperty.AddOwner<ArcContentSwap>();

    public static readonly StyledProperty<ContentSwapMode> ModeProperty =
        AvaloniaProperty.Register<ArcContentSwap, ContentSwapMode>(nameof(Mode), ContentSwapMode.BlurSwap);

    public static readonly StyledProperty<int> DirectionProperty =
        AvaloniaProperty.Register<ArcContentSwap, int>(nameof(Direction), 1);

    public static readonly StyledProperty<HorizontalAlignment> HorizontalContentAlignmentProperty =
        ContentControl.HorizontalContentAlignmentProperty.AddOwner<ArcContentSwap>();

    public static readonly StyledProperty<TimeSpan?> EnterDurationProperty =
        AvaloniaProperty.Register<ArcContentSwap, TimeSpan?>(nameof(EnterDuration));

    public static readonly StyledProperty<TimeSpan?> ExitDurationProperty =
        AvaloniaProperty.Register<ArcContentSwap, TimeSpan?>(nameof(ExitDuration));

    public static readonly StyledProperty<TimeSpan?> EnterDelayProperty =
        AvaloniaProperty.Register<ArcContentSwap, TimeSpan?>(nameof(EnterDelay));

    public static readonly StyledProperty<double?> EnterOffsetProperty =
        AvaloniaProperty.Register<ArcContentSwap, double?>(nameof(EnterOffset));

    public static readonly StyledProperty<bool> MeasuresExitingProperty =
        AvaloniaProperty.Register<ArcContentSwap, bool>(nameof(MeasuresExiting));

    public static readonly StyledProperty<VerticalAlignment> VerticalContentAlignmentProperty =
        ContentControl.VerticalContentAlignmentProperty.AddOwner<ArcContentSwap>();

    public object? Content { get => GetValue(ContentProperty); set => SetValue(ContentProperty, value); }
    public IDataTemplate? ContentTemplate { get => GetValue(ContentTemplateProperty); set => SetValue(ContentTemplateProperty, value); }
    public ContentSwapMode Mode { get => GetValue(ModeProperty); set => SetValue(ModeProperty, value); }
    public int Direction { get => GetValue(DirectionProperty); set => SetValue(DirectionProperty, value); }
    public HorizontalAlignment HorizontalContentAlignment { get => GetValue(HorizontalContentAlignmentProperty); set => SetValue(HorizontalContentAlignmentProperty, value); }
    public VerticalAlignment VerticalContentAlignment { get => GetValue(VerticalContentAlignmentProperty); set => SetValue(VerticalContentAlignmentProperty, value); }
    public TimeSpan? EnterDuration { get => GetValue(EnterDurationProperty); set => SetValue(EnterDurationProperty, value); }
    public TimeSpan? ExitDuration { get => GetValue(ExitDurationProperty); set => SetValue(ExitDurationProperty, value); }
    public TimeSpan? EnterDelay { get => GetValue(EnterDelayProperty); set => SetValue(EnterDelayProperty, value); }
    public double? EnterOffset { get => GetValue(EnterOffsetProperty); set => SetValue(EnterOffsetProperty, value); }
    public bool MeasuresExiting { get => GetValue(MeasuresExitingProperty); set => SetValue(MeasuresExitingProperty, value); }

    private Layer? _current;
    private readonly List<Layer> _exiting = new();
    private readonly List<Layer> _free = new();

    static ArcContentSwap()
    {
        AffectsArrange<ArcContentSwap>(HorizontalContentAlignmentProperty, VerticalContentAlignmentProperty);
        AffectsMeasure<ArcContentSwap>(MeasuresExitingProperty);
    }

    private enum LayerMotion
    {
        None,
        Enter,
        Exit,
        PopEnter,
        PopExit
    }

    private sealed class Layer
    {
        public required ContentPresenter Presenter { get; init; }
        public required TranslateTransform Translate { get; init; }
        public bool Blurs;
        public MotionValue<double>? Progress;
        public MotionValue<double>? Grow;
        public ScaleTransform? Scale;
        public Rect LastRect;
        public int Generation;
        public LayerMotion Motion;
        public bool Full;
        public bool Horizontal;
        public bool Blur;
        public double FromOffset;
        public double BlurRadius;
        public double StartOpacity;
        public double Start;
        public double ToOffset;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ContentProperty)
        {
            Swap(change.NewValue);
        }
        else if (change.Property == ContentTemplateProperty && _current is not null)
        {
            _current.Presenter.ContentTemplate = _current.Presenter.Content is null ? null : ContentTemplate;
        }
        else if (change.Property == HorizontalContentAlignmentProperty || change.Property == VerticalContentAlignmentProperty)
        {
            if (_current is not null)
            {
                _current.Presenter.HorizontalContentAlignment = HorizontalContentAlignment;
                _current.Presenter.VerticalContentAlignment = VerticalContentAlignment;
            }
            foreach (var layer in _exiting)
            {
                layer.Presenter.HorizontalContentAlignment = HorizontalContentAlignment;
                layer.Presenter.VerticalContentAlignment = VerticalContentAlignment;
            }
        }
    }

    private Layer AcquireLayer(object? content)
    {
        Layer layer;
        if (_free.Count > 0)
        {
            layer = _free[^1];
            _free.RemoveAt(_free.Count - 1);
            layer.Generation++;
            layer.Progress?.Stop();
            layer.Grow?.Stop();
            layer.Motion = LayerMotion.None;
            layer.Blurs = false;
            layer.Translate.X = 0;
            layer.Translate.Y = 0;
            var presenter = layer.Presenter;
            presenter.Opacity = 1;
            presenter.Effect = null;
            presenter.RenderTransform = layer.Translate;
            presenter.HorizontalContentAlignment = HorizontalContentAlignment;
            presenter.VerticalContentAlignment = VerticalContentAlignment;
            SetContent(presenter, content);
        }
        else
        {
            var translate = new TranslateTransform();
            var presenter = new ContentPresenter
            {
                Content = content,
                ContentTemplate = content is null ? null : ContentTemplate,
                RenderTransform = translate,
                HorizontalContentAlignment = HorizontalContentAlignment,
                VerticalContentAlignment = VerticalContentAlignment
            };
            layer = new Layer { Presenter = presenter, Translate = translate };
        }
        LogicalChildren.Add(layer.Presenter);
        VisualChildren.Add(layer.Presenter);
        return layer;
    }

    private void SetContent(ContentPresenter presenter, object? content)
    {
        if (content is null)
        {
            presenter.ContentTemplate = null;
            presenter.Content = null;
        }
        else if (ReferenceEquals(presenter.ContentTemplate, ContentTemplate))
        {
            presenter.Content = content;
        }
        else
        {
            presenter.Content = content;
            presenter.ContentTemplate = ContentTemplate;
        }
    }

    private void RemoveLayer(Layer layer)
    {
        layer.Generation++;
        layer.Motion = LayerMotion.None;
        layer.Progress?.Stop();
        layer.Grow?.Stop();
        SetContent(layer.Presenter, null);
        LogicalChildren.Remove(layer.Presenter);
        VisualChildren.Remove(layer.Presenter);
        _exiting.Remove(layer);
        _free.Add(layer);
        if (MeasuresExiting)
        {
            InvalidateMeasure();
        }
    }

    private void Swap(object? content)
    {
        if (content is Control control)
        {
            for (var i = _exiting.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(_exiting[i].Presenter.Content, control))
                {
                    RemoveLayer(_exiting[i]);
                }
            }
        }
        if (_current is null)
        {
            _current = AcquireLayer(content);
            InvalidateMeasure();
            return;
        }
        var level = ArcMotion.GetEffectiveLevel(this);
        if (!IsLoaded || Mode == ContentSwapMode.None || level == ArcMotionLevel.Off || !IsEffectivelyVisible)
        {
            SetContent(_current.Presenter, content);
            return;
        }
        var outgoing = _current;
        _exiting.Add(outgoing);
        _current = AcquireLayer(content);
        var full = level == ArcMotionLevel.Full && Mode != ContentSwapMode.Fade;
        var dir = Direction >= 0 ? 1 : -1;
        if (Mode == ContentSwapMode.Pop)
        {
            StartPopEnter(_current, full);
            StartPopExit(outgoing, full);
            InvalidateMeasure();
            return;
        }
        if (Mode is ContentSwapMode.Label or ContentSwapMode.Crossfade or ContentSwapMode.Lift)
        {
            StartQuietSwap(outgoing, _current, level == ArcMotionLevel.Full);
            InvalidateMeasure();
            return;
        }
        if (Mode == ContentSwapMode.Slide)
        {
            StartEnter(_current, full, 12.0 * dir, horizontal: true, blur: false);
            StartExit(outgoing, full, -12.0 * dir, horizontal: true, blur: false, duration: TimeSpan.FromMilliseconds(140));
            InvalidateMeasure();
            return;
        }
        var travel = Mode == ContentSwapMode.Roll ? 8.0 : 4.0;
        StartEnter(_current, full, travel * dir);
        StartExit(outgoing, full, (Mode == ContentSwapMode.Roll ? -8.0 : -3.0) * dir);
        InvalidateMeasure();
    }

    private static readonly Easing s_linear = new LinearEasing();

    private MotionValue<double> BeginProgress(Layer layer)
    {
        if (layer.Progress is null)
        {
            var progress = new MotionValue<double>(this, 0, MotionVectors.Double);
            progress.Changed += p => OnProgress(layer, p);
            layer.Progress = progress;
            return progress;
        }
        layer.Motion = LayerMotion.None;
        layer.Progress.Jump(0);
        return layer.Progress;
    }

    private static void OnProgress(Layer layer, double p)
    {
        var presenter = layer.Presenter;
        switch (layer.Motion)
        {
            case LayerMotion.Enter:
                presenter.Opacity = p;
                if (layer.Full)
                {
                    SetOffset(layer, layer.Horizontal, layer.FromOffset * (1 - p));
                    var radius = layer.BlurRadius * (1 - p);
                    if (radius < 0.05)
                    {
                        presenter.Effect = null;
                    }
                    else if (layer.Blurs)
                    {
                        presenter.Effect = ArcBlur.Get(radius);
                    }
                }
                break;
            case LayerMotion.Exit:
                presenter.Opacity = layer.StartOpacity * (1 - p);
                if (layer.Full)
                {
                    SetOffset(layer, layer.Horizontal, layer.Start + (layer.ToOffset - layer.Start) * p);
                    if (layer.Blur && layer.Blurs)
                    {
                        presenter.Effect = ArcBlur.Get(2 * p);
                    }
                }
                break;
            case LayerMotion.PopEnter:
                presenter.Opacity = p;
                if (layer.Blurs)
                {
                    var radius = 4 * (1 - p);
                    if (radius < 0.05)
                    {
                        presenter.Effect = null;
                    }
                    else
                    {
                        presenter.Effect = ArcBlur.Get(radius);
                    }
                }
                break;
            case LayerMotion.PopExit:
                presenter.Opacity = layer.StartOpacity * (1 - p);
                if (layer.Full)
                {
                    var s = 1 - 0.4 * p;
                    layer.Scale!.ScaleX = s;
                    layer.Scale.ScaleY = s;
                    if (layer.Blurs)
                    {
                        presenter.Effect = ArcBlur.Get(4 * p);
                    }
                }
                break;
        }
    }

    private async Task RemoveWhenDone(Layer layer, Task<bool> exit)
    {
        var generation = layer.Generation;
        await exit;
        if (layer.Generation == generation && _exiting.Contains(layer))
        {
            RemoveLayer(layer);
        }
    }

    private void StartEnter(Layer layer, bool full, double fromOffset, bool horizontal = false, bool blur = true,
        TimeSpan? duration = null, Easing? easing = null, TimeSpan delay = default)
    {
        var progress = BeginProgress(layer);
        layer.Presenter.Opacity = 0;
        var blurRadius = full && blur ? 4.0 : 0;
        if (full)
        {
            SetOffset(layer, horizontal, fromOffset);
            if (blurRadius > 0)
            {
                layer.Blurs = true;
                layer.Presenter.Effect = ArcBlur.Get(blurRadius);
            }
        }
        layer.Full = full;
        layer.Horizontal = horizontal;
        layer.FromOffset = fromOffset;
        layer.BlurRadius = blurRadius;
        layer.Motion = LayerMotion.Enter;
        var spec = full
            ? MotionSpec.Tween(duration ?? ArcMotionPresets.Standard, easing ?? ArcEasings.Enter, delay)
            : MotionSpec.Tween(ArcMotionPresets.Instant, s_linear);
        _ = progress.AnimateTo(1, spec);
    }

    private static readonly TimeSpan QuietExit = TimeSpan.FromMilliseconds(100);

    private void StartQuietSwap(Layer outgoing, Layer incoming, bool full)
    {
        var mode = Mode;
        var exit = ExitDuration ?? QuietExit;
        var enter = EnterDuration ?? ArcMotionPresets.Fast;
        var delay = EnterDelay ?? (mode == ContentSwapMode.Lift ? exit : TimeSpan.Zero);
        var rise = EnterOffset ?? mode switch
        {
            ContentSwapMode.Label => 2.0,
            ContentSwapMode.Lift => 4.0,
            _ => 0.0
        };
        var easing = mode == ContentSwapMode.Label ? ArcEasings.Enter : ArcEasings.Standard;
        StartEnter(incoming, full, rise, blur: false, duration: enter, easing: easing, delay: delay);
        StartExit(outgoing, full, outgoing.Translate.Y, blur: false, duration: exit);
    }

    private static void SetOffset(Layer layer, bool horizontal, double value)
    {
        if (horizontal)
        {
            layer.Translate.X = value;
        }
        else
        {
            layer.Translate.Y = value;
        }
    }

    private static readonly SpringSpec PopSpring = SpringSpec.FromVisual(0.5, 0.06);

    private static ScaleTransform EnsureScale(Layer layer, double scale)
    {
        var transform = layer.Scale ??= new ScaleTransform();
        transform.ScaleX = scale;
        transform.ScaleY = scale;
        return transform;
    }

    private void StartPopEnter(Layer layer, bool full)
    {
        var fade = BeginProgress(layer);
        var scale = EnsureScale(layer, full ? 0.6 : 1);
        layer.Presenter.RenderTransformOrigin = RelativePoint.Center;
        layer.Presenter.RenderTransform = scale;
        layer.Presenter.Opacity = 0;
        if (full)
        {
            layer.Blurs = true;
            layer.Presenter.Effect = ArcBlur.Get(4);
        }
        layer.Motion = LayerMotion.PopEnter;
        _ = fade.AnimateTo(1, full
            ? MotionSpec.Tween(TimeSpan.FromSeconds(0.36), ArcEasings.Enter, TimeSpan.FromSeconds(0.03))
            : MotionSpec.Tween(ArcMotionPresets.Instant, s_linear));
        if (full)
        {
            if (layer.Grow is null)
            {
                var grow = new MotionValue<double>(this, 0.6, MotionVectors.Double);
                grow.Changed += v =>
                {
                    if (layer.Scale is { } s)
                    {
                        s.ScaleX = v;
                        s.ScaleY = v;
                    }
                };
                layer.Grow = grow;
            }
            else
            {
                layer.Grow.Jump(0.6);
            }
            _ = layer.Grow.AnimateTo(1, MotionSpec.Spring(PopSpring));
        }
    }

    private void StartPopExit(Layer layer, bool full)
    {
        var startOpacity = layer.Presenter.Opacity;
        var progress = BeginProgress(layer);
        var scale = EnsureScale(layer, 1);
        layer.Presenter.RenderTransformOrigin = RelativePoint.Center;
        layer.Presenter.RenderTransform = scale;
        if (full)
        {
            layer.Blurs = true;
        }
        layer.StartOpacity = startOpacity;
        layer.Full = full;
        layer.Motion = LayerMotion.PopExit;
        _ = RemoveWhenDone(layer, progress.AnimateTo(1, full
            ? MotionSpec.Tween(TimeSpan.FromSeconds(0.24), ArcEasings.Standard)
            : MotionSpec.Tween(ArcMotionPresets.Instant, s_linear)));
    }

    private void StartExit(Layer layer, bool full, double toOffset, bool horizontal = false, bool blur = true, TimeSpan? duration = null)
    {
        var startOpacity = layer.Presenter.Opacity;
        var progress = BeginProgress(layer);
        if (full && blur)
        {
            layer.Blurs = true;
        }
        layer.Start = horizontal ? layer.Translate.X : layer.Translate.Y;
        layer.StartOpacity = startOpacity;
        layer.Full = full;
        layer.Horizontal = horizontal;
        layer.Blur = blur;
        layer.ToOffset = toOffset;
        layer.Motion = LayerMotion.Exit;
        var spec = full
            ? MotionSpec.Tween(duration ?? ArcMotionPresets.Fast, ArcEasings.Standard)
            : MotionSpec.Tween(ArcMotionPresets.Instant, s_linear);
        _ = RemoveWhenDone(layer, progress.AnimateTo(1, spec));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var layer in _exiting)
        {
            layer.Presenter.Measure(availableSize);
        }
        if (_current is null)
        {
            return default;
        }
        _current.Presenter.Measure(availableSize);
        var size = _current.Presenter.DesiredSize;
        if (MeasuresExiting)
        {
            foreach (var layer in _exiting)
            {
                size = new Size(Math.Max(size.Width, layer.Presenter.DesiredSize.Width), Math.Max(size.Height, layer.Presenter.DesiredSize.Height));
            }
        }
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var layer in _exiting)
        {
            var size = layer.Presenter.DesiredSize;
            var x = HorizontalContentAlignment switch
            {
                HorizontalAlignment.Left => 0,
                HorizontalAlignment.Right => finalSize.Width - size.Width,
                _ => (finalSize.Width - size.Width) / 2
            };
            var y = VerticalContentAlignment switch
            {
                VerticalAlignment.Top => 0,
                VerticalAlignment.Bottom => finalSize.Height - size.Height,
                _ => (finalSize.Height - size.Height) / 2
            };
            layer.Presenter.Arrange(new Rect(x, y, size.Width, size.Height));
        }
        if (_current is not null)
        {
            var rect = new Rect(finalSize);
            _current.Presenter.Arrange(rect);
            _current.LastRect = rect;
        }
        return finalSize;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        for (var i = _exiting.Count - 1; i >= 0; i--)
        {
            RemoveLayer(_exiting[i]);
        }
        if (_current is not null)
        {
            _current.Motion = LayerMotion.None;
            _current.Progress?.Stop();
            _current.Presenter.Opacity = 1;
            _current.Presenter.Effect = null;
            _current.Translate.Y = 0;
        }
    }
}
