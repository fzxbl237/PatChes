// Adapted from TKCode.Arc's Core/Primitives and Core/Services (MIT).
using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace PatChes.Controls.Arc;

/// <summary>Stroked 24x24 Lucide geometries used by <see cref="Sidebar"/> and navigation rows.</summary>
public static class SidebarIcons
{
    private static readonly ConcurrentDictionary<string, Geometry> s_cache = new(StringComparer.Ordinal);

    private static Geometry Get(string name, string data)
        => s_cache.GetOrAdd(name, static (_, d) => StreamGeometry.Parse(d), data);

    public static Geometry PanelLeft => Get("panel-left",
        "M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1 -2 2h-14a2 2 0 0 1 -2 -2v-14a2 2 0 0 1 2 -2z M9 3v18");

    public static Geometry Search => Get("search",
        "M21 21l-4.34-4.34 M3 11a8 8 0 1 0 16 0a8 8 0 1 0 -16 0z");

    public static Geometry ChevronRight => Get("chevron-right", "M9 18l6-6-6-6");

    public static Geometry ChevronDown => Get("chevron-down", "M6 9l6 6 6-6");

    public static Geometry Check => Get("check", "M20 6 9 17l-5-5");

    public static Geometry LayoutGrid => Get("layout-grid",
        "M4 3h5a1 1 0 0 1 1 1v5a1 1 0 0 1 -1 1h-5a1 1 0 0 1 -1 -1v-5a1 1 0 0 1 1 -1z M15 3h5a1 1 0 0 1 1 1v5a1 1 0 0 1 -1 1h-5a1 1 0 0 1 -1 -1v-5a1 1 0 0 1 1 -1z M15 14h5a1 1 0 0 1 1 1v5a1 1 0 0 1 -1 1h-5a1 1 0 0 1 -1 -1v-5a1 1 0 0 1 1 -1z M4 14h5a1 1 0 0 1 1 1v5a1 1 0 0 1 -1 1h-5a1 1 0 0 1 -1 -1v-5a1 1 0 0 1 1 -1z");

    public static Geometry List => Get("list",
        "M3 5h.01 M3 12h.01 M3 19h.01 M8 5h13 M8 12h13 M8 19h13");

    public static Geometry Settings => Get("settings",
        "M9.671 4.136a2.34 2.34 0 0 1 4.659 0 2.34 2.34 0 0 0 3.319 1.915 2.34 2.34 0 0 1 2.33 4.033 2.34 2.34 0 0 0 0 3.831 2.34 2.34 0 0 1-2.33 4.033 2.34 2.34 0 0 0-3.319 1.915 2.34 2.34 0 0 1-4.659 0 2.34 2.34 0 0 0-3.32-1.915 2.34 2.34 0 0 1-2.33-4.033 2.34 2.34 0 0 0 0-3.831A2.34 2.34 0 0 1 6.35 6.051a2.34 2.34 0 0 0 3.319-1.915 M9 12a3 3 0 1 0 6 0a3 3 0 1 0 -6 0z");

    public static Geometry Folder => Get("folder",
        "M20 20a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-7.9a2 2 0 0 1-1.69-.9L9.6 3.9A2 2 0 0 0 7.93 3H4a2 2 0 0 0-2 2v13a2 2 0 0 0 2 2Z");

    public static Geometry FilePlus => Get("file-plus",
        "M6 22a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h8a2.4 2.4 0 0 1 1.704.706l3.588 3.588A2.4 2.4 0 0 1 20 8v12a2 2 0 0 1-2 2z M14 2v5a1 1 0 0 0 1 1h5 M9 15h6 M12 18v-6");

    public static Geometry Table => Get("table",
        "M12 3v18 M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1 -2 2h-14a2 2 0 0 1 -2 -2v-14a2 2 0 0 1 2 -2z M3 9h18 M3 15h18");

    public static Geometry Database => Get("database",
        "M3 5a9 3 0 1 0 18 0a9 3 0 1 0 -18 0z M3 5V19A9 3 0 0 0 21 19V5 M3 12A9 3 0 0 0 21 12");

    public static Geometry Layers => Get("layers",
        "M12.83 2.18a2 2 0 0 0-1.66 0L2.6 6.08a1 1 0 0 0 0 1.83l8.58 3.91a2 2 0 0 0 1.66 0l8.58-3.9a1 1 0 0 0 0-1.83z M2 12a1 1 0 0 0 .58.91l8.6 3.91a2 2 0 0 0 1.65 0l8.58-3.9A1 1 0 0 0 22 12 M2 17a1 1 0 0 0 .58.91l8.6 3.91a2 2 0 0 0 1.65 0l8.58-3.9A1 1 0 0 0 22 17");
}

/// <summary>
/// One indicator that springs its position and size between items (selection block, hover highlights).
/// Drawn in <see cref="Render"/>: the glide never relayouts.
/// </summary>
public class GlidingIndicator : Control
{
    public static readonly StyledProperty<IBrush?> FillProperty =
        AvaloniaProperty.Register<GlidingIndicator, IBrush?>(nameof(Fill));

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<GlidingIndicator, IBrush?>(nameof(Stroke));

    public static readonly StyledProperty<double> StrokeThicknessProperty =
        AvaloniaProperty.Register<GlidingIndicator, double>(nameof(StrokeThickness));

    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty =
        AvaloniaProperty.Register<GlidingIndicator, CornerRadius>(nameof(CornerRadius));

    public static readonly StyledProperty<BoxShadows> BoxShadowProperty =
        AvaloniaProperty.Register<GlidingIndicator, BoxShadows>(nameof(BoxShadow));

    public static readonly StyledProperty<ArcSpring> SpringProperty =
        AvaloniaProperty.Register<GlidingIndicator, ArcSpring>(nameof(Spring), ArcSpring.Morph);

    public static readonly StyledProperty<TimeSpan> FadeDurationProperty =
        AvaloniaProperty.Register<GlidingIndicator, TimeSpan>(nameof(FadeDuration), ArcMotionPresets.Fast);

    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public IBrush? Stroke { get => GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public double StrokeThickness { get => GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }
    public CornerRadius CornerRadius { get => GetValue(CornerRadiusProperty); set => SetValue(CornerRadiusProperty, value); }
    public BoxShadows BoxShadow { get => GetValue(BoxShadowProperty); set => SetValue(BoxShadowProperty, value); }
    public ArcSpring Spring { get => GetValue(SpringProperty); set => SetValue(SpringProperty, value); }
    public TimeSpan FadeDuration { get => GetValue(FadeDurationProperty); set => SetValue(FadeDurationProperty, value); }

    private MotionValue<Rect>? _rect;
    private MotionValue<double>? _opacity;
    private bool _hasTarget;
    private Pen? _pen;

    static GlidingIndicator()
    {
        AffectsRender<GlidingIndicator>(FillProperty, StrokeProperty, StrokeThicknessProperty, CornerRadiusProperty, BoxShadowProperty);
        IsHitTestVisibleProperty.OverrideDefaultValue<GlidingIndicator>(false);
    }

    public bool HasTarget => _hasTarget;
    public Rect CurrentRect => _rect?.Value ?? default;
    public double CurrentOpacity => _opacity?.Value ?? 0;

    public void MoveTo(Rect target, bool animate = true, ArcSpring? spring = null)
        => Move(target, MotionSpec.Spring(spring ?? Spring), animate);

    public void MoveTo(Rect target, SpringSpec spring, bool animate = true)
        => Move(target, MotionSpec.Spring(spring), animate);

    public void MoveTo(Rect target, TimeSpan duration, Easing easing, bool animate = true)
        => Move(target, MotionSpec.Tween(duration, easing), animate);

    private void Move(Rect target, MotionSpec spec, bool animate)
    {
        _rect ??= Create(target);
        _opacity ??= CreateOpacity();
        var full = animate && IsLoaded && ArcMotion.GetEffectiveLevel(this) == ArcMotionLevel.Full;
        if (!_hasTarget)
        {
            _rect.Jump(target);
            _hasTarget = true;
            if (full)
            {
                _opacity.Jump(0);
                _ = _opacity.AnimateTo(1, MotionSpec.Tween(FadeDuration, ArcEasings.Standard));
            }
            else
            {
                _opacity.Jump(1);
            }
            return;
        }
        if (_opacity.Target < 1)
        {
            if (full)
            {
                _ = _opacity.AnimateTo(1, MotionSpec.Tween(FadeDuration, ArcEasings.Standard));
            }
            else
            {
                _opacity.Jump(1);
            }
        }
        if (full)
        {
            _ = _rect.AnimateTo(target, spec);
        }
        else
        {
            _rect.Jump(target);
        }
    }

    public void Hide(bool animate = true)
    {
        if (_opacity is null)
        {
            return;
        }
        _hasTarget = false;
        if (animate && IsLoaded && ArcMotion.GetEffectiveLevel(this) == ArcMotionLevel.Full)
        {
            _ = _opacity.AnimateTo(0, MotionSpec.Tween(FadeDuration, ArcEasings.Standard));
        }
        else
        {
            _opacity.Jump(0);
        }
    }

    private MotionValue<Rect> Create(Rect initial)
    {
        var value = new MotionValue<Rect>(this, initial, MotionVectors.Rect);
        value.Changed += _ => InvalidateVisual();
        return value;
    }

    private MotionValue<double> CreateOpacity()
    {
        var value = new MotionValue<double>(this, 0, MotionVectors.Double);
        value.Changed += _ => InvalidateVisual();
        return value;
    }

    public override void Render(DrawingContext context)
    {
        if (_rect is null || _opacity is null || _opacity.Value <= 0.001)
        {
            return;
        }
        var rect = _rect.Value;
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }
        var radius = CornerRadius;
        var rounded = new RoundedRect(rect, radius.TopLeft, radius.TopRight, radius.BottomRight, radius.BottomLeft);
        using (context.PushOpacity(_opacity.Value))
        {
            context.DrawRectangle(Fill, StrokePen(), rounded, BoxShadow);
        }
    }

    private Pen? StrokePen()
    {
        if (Stroke is not { } stroke || StrokeThickness <= 0)
        {
            return null;
        }
        if (_pen is null || !ReferenceEquals(_pen.Brush, stroke) || _pen.Thickness != StrokeThickness)
        {
            _pen = new Pen(stroke, StrokeThickness);
        }
        return _pen;
    }
}

/// <summary>Horizontal row where one child marked <see cref="IsShrinkableProperty"/> takes remaining width.</summary>
public class ArcShrinkRow : Panel
{
    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<ArcShrinkRow, double>(nameof(Spacing));

    public static readonly AttachedProperty<bool> IsShrinkableProperty =
        AvaloniaProperty.RegisterAttached<ArcShrinkRow, Control, bool>("IsShrinkable");

    static ArcShrinkRow()
    {
        AffectsMeasure<ArcShrinkRow>(SpacingProperty);
        AffectsParentMeasure<ArcShrinkRow>(IsShrinkableProperty);
    }

    public double Spacing { get => GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    public static bool GetIsShrinkable(Control control) => control.GetValue(IsShrinkableProperty);
    public static void SetIsShrinkable(Control control, bool value) => control.SetValue(IsShrinkableProperty, value);

    private Control? Shrinkable()
    {
        foreach (var child in Children)
        {
            if (child.IsVisible && GetIsShrinkable(child))
            {
                return child;
            }
        }
        return null;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var shrinkable = Shrinkable();
        var fixedWidth = 0.0;
        var height = 0.0;
        var visible = 0;
        foreach (var child in Children)
        {
            if (!child.IsVisible)
            {
                continue;
            }
            visible++;
            if (ReferenceEquals(child, shrinkable))
            {
                continue;
            }
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            fixedWidth += child.DesiredSize.Width;
            height = Math.Max(height, child.DesiredSize.Height);
        }
        var gaps = Math.Max(0, visible - 1) * Spacing;
        var width = fixedWidth + gaps;
        if (shrinkable is not null)
        {
            var room = double.IsInfinity(availableSize.Width) ? double.PositiveInfinity : Math.Max(0, availableSize.Width - width);
            shrinkable.Measure(new Size(room, availableSize.Height));
            width += shrinkable.DesiredSize.Width;
            height = Math.Max(height, shrinkable.DesiredSize.Height);
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var shrinkable = Shrinkable();
        var others = 0.0;
        var visible = 0;
        foreach (var child in Children)
        {
            if (!child.IsVisible)
            {
                continue;
            }
            visible++;
            if (!ReferenceEquals(child, shrinkable))
            {
                others += child.DesiredSize.Width;
            }
        }
        var room = Math.Max(0, finalSize.Width - others - Math.Max(0, visible - 1) * Spacing);
        var x = 0.0;
        var first = true;
        foreach (var child in Children)
        {
            if (!child.IsVisible)
            {
                continue;
            }
            if (!first)
            {
                x += Spacing;
            }
            first = false;
            var width = ReferenceEquals(child, shrinkable) ? Math.Min(child.DesiredSize.Width, room) : child.DesiredSize.Width;
            child.Arrange(new Rect(x, 0, width, finalSize.Height));
            x += width;
        }
        return finalSize;
    }
}

internal enum NavigationOrientation
{
    Vertical,
    Horizontal
}

/// <summary>One-tab-stop list keyboard navigator with typeahead.</summary>
internal sealed class ListKeyboardNavigator
{
    private readonly Func<int> _count;
    private readonly Func<int, bool> _isEnabled;
    private readonly Func<int, string?>? _label;
    private string _typeAhead = string.Empty;
    private DateTime _lastTyped;

    public ListKeyboardNavigator(Func<int> count, Func<int, bool> isEnabled, Func<int, string?>? label = null)
    {
        _count = count;
        _isEnabled = isEnabled;
        _label = label;
    }

    public bool Wrap { get; set; } = true;
    public int PageSize { get; set; } = 8;
    public int Columns { get; set; } = 1;
    public NavigationOrientation Orientation { get; set; } = NavigationOrientation.Vertical;

    public int? Navigate(int current, Key key)
    {
        var count = _count();
        if (count == 0)
        {
            return null;
        }
        var vertical = Orientation == NavigationOrientation.Vertical;
        return key switch
        {
            Key.Down when Columns > 1 => Move(current, Columns),
            Key.Up when Columns > 1 => Move(current, -Columns),
            Key.Right when Columns > 1 => Move(current, 1),
            Key.Left when Columns > 1 => Move(current, -1),
            Key.Down when vertical => Move(current, 1),
            Key.Up when vertical => Move(current, -1),
            Key.Right when !vertical => Move(current, 1),
            Key.Left when !vertical => Move(current, -1),
            Key.Home => FirstEnabled(0, 1),
            Key.End => FirstEnabled(count - 1, -1),
            Key.PageDown => Clamp(current, PageSize),
            Key.PageUp => Clamp(current, -PageSize),
            _ => null
        };
    }

    public int? TypeAhead(int current, string text)
    {
        if (_label is null || string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        var now = DateTime.UtcNow;
        _typeAhead = (now - _lastTyped).TotalMilliseconds > 500 ? text : _typeAhead + text;
        _lastTyped = now;
        var count = _count();
        for (var step = 1; step <= count; step++)
        {
            var index = (current + step) % count;
            if (_isEnabled(index) && (_label(index)?.StartsWith(_typeAhead, StringComparison.CurrentCultureIgnoreCase) ?? false))
            {
                return index;
            }
        }
        return null;
    }

    private int? Move(int current, int delta)
    {
        var count = _count();
        var index = current;
        for (var i = 0; i < count; i++)
        {
            index += delta;
            if (index < 0 || index >= count)
            {
                if (!Wrap)
                {
                    return current;
                }
                index = ((index % count) + count) % count;
            }
            if (_isEnabled(index))
            {
                return index;
            }
        }
        return current;
    }

    private int? Clamp(int current, int delta)
    {
        var count = _count();
        var target = Math.Clamp(current + delta, 0, count - 1);
        return FirstEnabled(target, delta > 0 ? -1 : 1) ?? current;
    }

    private int? FirstEnabled(int start, int step)
    {
        var count = _count();
        for (var index = start; index >= 0 && index < count; index += step)
        {
            if (_isEnabled(index))
            {
                return index;
            }
        }
        return null;
    }
}
