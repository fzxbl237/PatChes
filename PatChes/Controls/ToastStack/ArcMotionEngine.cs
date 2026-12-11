// Adapted from TKCode.Arc's Core/Motion and Core/Primitives.
// Copyright (c) 2026 TKCode.Arc contributors
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all
// copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
// SOFTWARE.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;

namespace PatChes.Controls.Arc;

public enum ArcMotionLevel
{
    Off = 0,
    Reduced = 1,
    Full = 2
}

/// <summary>
/// Motion level policy. <see cref="LevelProperty"/> is inherited: set it on a window or any container.
/// Controls whose theme sets <c>arc:ArcMotion.Tracks="True"</c> get <c>:motion-full</c> or <c>:motion-reduced</c>
/// after they are loaded.
/// </summary>
public sealed class ArcMotion
{
    public const string FullPseudoClass = ":motion-full";
    public const string ReducedPseudoClass = ":motion-reduced";

    private ArcMotion()
    {
    }

    public static readonly AttachedProperty<ArcMotionLevel> LevelProperty =
        AvaloniaProperty.RegisterAttached<ArcMotion, AvaloniaObject, ArcMotionLevel>("Level", ArcMotionLevel.Full, inherits: true);

    public static readonly AttachedProperty<bool> TracksProperty =
        AvaloniaProperty.RegisterAttached<ArcMotion, Control, bool>("Tracks");

    public static readonly AttachedProperty<double> MaxFrameRateProperty =
        AvaloniaProperty.RegisterAttached<ArcMotion, AvaloniaObject, double>("MaxFrameRate", 0, inherits: true);

    private static readonly AttachedProperty<bool> ActiveProperty =
        AvaloniaProperty.RegisterAttached<ArcMotion, Control, bool>("Active");

    private static readonly List<Control> s_pending = new();
    private static bool s_flushPosted;

    static ArcMotion()
    {
        TracksProperty.Changed.AddClassHandler<Control>(OnTracksChanged);
        LevelProperty.Changed.AddClassHandler<Control>((c, _) => Refresh(c));
    }

    public static ArcMotionLevel GetLevel(AvaloniaObject element) => element.GetValue(LevelProperty);

    public static void SetLevel(AvaloniaObject element, ArcMotionLevel value) => element.SetValue(LevelProperty, value);

    public static bool GetTracks(Control element) => element.GetValue(TracksProperty);

    public static void SetTracks(Control element, bool value) => element.SetValue(TracksProperty, value);

    public static double GetMaxFrameRate(AvaloniaObject element) => element.GetValue(MaxFrameRateProperty);

    public static void SetMaxFrameRate(AvaloniaObject element, double value) => element.SetValue(MaxFrameRateProperty, value);

    public static ArcMotionLevel GetEffectiveLevel(AvaloniaObject visual) => visual.GetValue(LevelProperty);

    public static bool IsFull(AvaloniaObject visual) => GetEffectiveLevel(visual) == ArcMotionLevel.Full;

    private static void OnTracksChanged(Control control, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            control.Loaded += OnLoaded;
            control.Unloaded += OnUnloaded;
            if (control.IsLoaded)
            {
                Activate(control);
            }
        }
        else
        {
            control.Loaded -= OnLoaded;
            control.Unloaded -= OnUnloaded;
            Deactivate(control);
        }
    }

    private static void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is Control control)
        {
            s_pending.Add(control);
            if (!s_flushPosted)
            {
                s_flushPosted = true;
                Dispatcher.UIThread.Post(FlushPending, DispatcherPriority.Background);
            }
        }
    }

    private static void FlushPending()
    {
        s_flushPosted = false;
        var count = s_pending.Count;
        for (var i = 0; i < count; i++)
        {
            Activate(s_pending[i]);
        }
        s_pending.RemoveRange(0, count);
    }

    private static void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        if (sender is Control control)
        {
            Deactivate(control);
        }
    }

    private static void Activate(Control control)
    {
        if (!control.IsLoaded || control.GetValue(ActiveProperty) || !control.GetValue(TracksProperty))
        {
            return;
        }
        control.SetValue(ActiveProperty, true);
        Refresh(control);
    }

    private static void Deactivate(Control control)
    {
        control.SetValue(ActiveProperty, false);
        var pseudo = (IPseudoClasses)control.Classes;
        pseudo.Set(FullPseudoClass, false);
        pseudo.Set(ReducedPseudoClass, false);
    }

    private static void Refresh(Control control)
    {
        if (!control.GetValue(TracksProperty) || !control.GetValue(ActiveProperty))
        {
            return;
        }
        var level = GetEffectiveLevel(control);
        var pseudo = (IPseudoClasses)control.Classes;
        pseudo.Set(FullPseudoClass, level == ArcMotionLevel.Full);
        pseudo.Set(ReducedPseudoClass, level == ArcMotionLevel.Reduced);
    }
}

/// <summary>Physical spring parameters (damped harmonic oscillator).</summary>
public readonly record struct SpringSpec(double Stiffness, double Damping, double Mass = 1.0)
{
    public static SpringSpec FromVisual(double visualDuration, double bounce)
    {
        if (visualDuration <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(visualDuration));
        }
        var root = 2 * Math.PI / (1.2 * visualDuration);
        var stiffness = root * root;
        var zeta = Math.Clamp(1 - bounce, 0.05, 1);
        return new SpringSpec(stiffness, 2 * zeta * Math.Sqrt(stiffness));
    }

    public static SpringSpec FromPhysical(double stiffness, double damping, double mass = 1.0)
    {
        if (stiffness <= 0 || damping <= 0 || mass <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(stiffness), "Spring parameters must be positive.");
        }
        return new SpringSpec(stiffness, damping, mass);
    }

    public double NaturalFrequency => Math.Sqrt(Stiffness / Mass);

    public double DampingRatio => Damping / (2 * Math.Sqrt(Stiffness * Mass));

    public TimeSpan EstimateSettle(double restDelta = 0.005, double restSpeed = 0.01)
    {
        const double dt = 1.0 / 240.0;
        double t = 0;
        double lastOutside = 0;
        while (t < 10)
        {
            var (x, v) = SpringSolver.Evaluate(this, -1, 0, t);
            if (Math.Abs(x) > restDelta || Math.Abs(v) > restSpeed)
            {
                lastOutside = t;
            }
            else if (t - lastOutside > 0.25)
            {
                break;
            }
            t += dt;
        }
        return TimeSpan.FromSeconds(Math.Max(lastOutside, dt));
    }
}

public static class SpringSolver
{
    public static (double Displacement, double Velocity) Evaluate(in SpringSpec spec, double x0, double v0, double t)
    {
        var w0 = spec.NaturalFrequency;
        var zeta = spec.DampingRatio;
        if (Math.Abs(zeta - 1) < 1e-6)
        {
            var e = Math.Exp(-w0 * t);
            var bCoef = v0 + w0 * x0;
            var x = e * (x0 + bCoef * t);
            var v = e * (bCoef - w0 * (x0 + bCoef * t));
            return (x, v);
        }
        if (zeta < 1)
        {
            var wd = w0 * Math.Sqrt(1 - zeta * zeta);
            var e = Math.Exp(-zeta * w0 * t);
            var bCoef = (v0 + zeta * w0 * x0) / wd;
            var cos = Math.Cos(wd * t);
            var sin = Math.Sin(wd * t);
            var x = e * (x0 * cos + bCoef * sin);
            var v = e * ((bCoef * wd - zeta * w0 * x0) * cos - (x0 * wd + zeta * w0 * bCoef) * sin);
            return (x, v);
        }
        {
            var wh = w0 * Math.Sqrt(zeta * zeta - 1);
            var e = Math.Exp(-zeta * w0 * t);
            var bCoef = (v0 + zeta * w0 * x0) / wh;
            var cosh = Math.Cosh(wh * t);
            var sinh = Math.Sinh(wh * t);
            var x = e * (x0 * cosh + bCoef * sinh);
            var v = e * ((bCoef * wh - zeta * w0 * x0) * cosh + (x0 * wh - zeta * w0 * bCoef) * sinh);
            return (x, v);
        }
    }
}

public enum ArcSpring
{
    Smooth,
    Snappy,
    Morph,
    Responsive,
    Gentle,
    Quick,
    Settle
}

internal static class ArcMotionPresets
{
    public static readonly SpringSpec Smooth = SpringSpec.FromVisual(0.4, 0);
    public static readonly SpringSpec Snappy = SpringSpec.FromVisual(0.26, 0.12);
    public static readonly SpringSpec Morph = SpringSpec.FromVisual(0.42, 0.16);
    public static readonly SpringSpec Responsive = SpringSpec.FromPhysical(520, 38);
    public static readonly SpringSpec Gentle = SpringSpec.FromPhysical(340, 34);
    public static readonly SpringSpec Quick = SpringSpec.FromVisual(0.25, 0);
    public static readonly SpringSpec Settle = SpringSpec.FromVisual(0.33, 0);

    public static readonly TimeSpan Instant = TimeSpan.FromMilliseconds(120);
    public static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(160);
    public static readonly TimeSpan Exit = TimeSpan.FromMilliseconds(180);
    public static readonly TimeSpan Standard = TimeSpan.FromMilliseconds(240);
    public static readonly TimeSpan Considered = TimeSpan.FromMilliseconds(480);
    public static readonly TimeSpan CssSpring = TimeSpan.FromMilliseconds(580);

    public static SpringSpec Get(ArcSpring spring) => spring switch
    {
        ArcSpring.Smooth => Smooth,
        ArcSpring.Snappy => Snappy,
        ArcSpring.Morph => Morph,
        ArcSpring.Responsive => Responsive,
        ArcSpring.Gentle => Gentle,
        ArcSpring.Quick => Quick,
        ArcSpring.Settle => Settle,
        _ => Smooth
    };
}

internal static class ArcEasings
{
    public static readonly Easing Enter = new SplineEasing(0.16, 1, 0.3, 1);
    public static readonly Easing Exit = new SplineEasing(0.7, 0, 0.84, 0);
    public static readonly Easing Standard = new SplineEasing(0.22, 1, 0.36, 1);
    public static readonly Easing CssSpring = new ArcLinearEasing(
    [
        0, 0.0258, 0.09, 0.1763, 0.2732, 0.3724, 0.4683, 0.5573, 0.6376, 0.7082, 0.7689, 0.8202, 0.8628, 0.8976,
        0.9256, 0.9476, 0.9648, 0.9778, 0.9875, 0.9945, 0.9994, 1.0026, 1.0047, 1.0058, 1.0062, 1.0062, 1.0059,
        1.0055, 1.0049, 1.0043, 1.0036, 1.0031, 1.0025, 1.002, 1.0016, 1.0013, 1
    ]);
}

public sealed class ArcLinearEasing : Easing
{
    private readonly double[] _points;

    public ArcLinearEasing(double[] points)
    {
        if (points.Length < 2)
        {
            throw new ArgumentException("At least two stops are required.", nameof(points));
        }
        _points = points;
    }

    public override double Ease(double progress)
    {
        if (progress <= 0)
        {
            return _points[0];
        }
        if (progress >= 1)
        {
            return _points[^1];
        }
        var scaled = progress * (_points.Length - 1);
        var index = (int)scaled;
        var frac = scaled - index;
        return _points[index] + (_points[index + 1] - _points[index]) * frac;
    }
}

public sealed class ArcSpringEasing : Easing
{
    private readonly SpringSpec _spec;
    private readonly double _settleSeconds;

    public ArcSpringEasing(SpringSpec spec)
    {
        _spec = spec;
        _settleSeconds = spec.EstimateSettle().TotalSeconds;
    }

    public SpringSpec Spec => _spec;
    public TimeSpan SettleDuration => TimeSpan.FromSeconds(_settleSeconds);

    public override double Ease(double progress)
    {
        if (progress <= 0)
        {
            return 0;
        }
        if (progress >= 1)
        {
            return 1;
        }
        var (x, _) = SpringSolver.Evaluate(_spec, -1, 0, progress * _settleSeconds);
        return 1 + x;
    }

    private static readonly ConcurrentDictionary<ArcSpring, ArcSpringEasing> s_cache = new();

    public static ArcSpringEasing For(ArcSpring spring)
        => s_cache.GetOrAdd(spring, static s => new ArcSpringEasing(ArcMotionPresets.Get(s)));
}

internal static class SpringTransitionConfig
{
    private static readonly ConcurrentDictionary<(double, double), ArcSpringEasing> s_custom = new();

    public static void Apply(TransitionBase transition, ArcSpring spring, double visualDuration, double bounce)
    {
        var easing = visualDuration > 0
            ? s_custom.GetOrAdd((visualDuration, bounce), static key => new ArcSpringEasing(SpringSpec.FromVisual(key.Item1, key.Item2)))
            : ArcSpringEasing.For(spring);
        transition.Easing = easing;
        transition.Duration = easing.SettleDuration;
    }
}

public class SpringDoubleTransition : DoubleTransition
{
    private ArcSpring _spring = ArcSpring.Smooth;
    private double _visualDuration;
    private double _bounce;

    public SpringDoubleTransition() => SpringTransitionConfig.Apply(this, _spring, _visualDuration, _bounce);

    public ArcSpring Spring { get => _spring; set { _spring = value; SpringTransitionConfig.Apply(this, _spring, _visualDuration, _bounce); } }
    public double VisualDuration { get => _visualDuration; set { _visualDuration = value; SpringTransitionConfig.Apply(this, _spring, _visualDuration, _bounce); } }
    public double Bounce { get => _bounce; set { _bounce = value; SpringTransitionConfig.Apply(this, _spring, _visualDuration, _bounce); } }
}

public class SpringTransformOperationsTransition : TransformOperationsTransition
{
    private ArcSpring _spring = ArcSpring.Snappy;
    private double _visualDuration;
    private double _bounce;

    public SpringTransformOperationsTransition() => SpringTransitionConfig.Apply(this, _spring, _visualDuration, _bounce);

    public ArcSpring Spring { get => _spring; set { _spring = value; SpringTransitionConfig.Apply(this, _spring, _visualDuration, _bounce); } }
    public double VisualDuration { get => _visualDuration; set { _visualDuration = value; SpringTransitionConfig.Apply(this, _spring, _visualDuration, _bounce); } }
    public double Bounce { get => _bounce; set { _bounce = value; SpringTransitionConfig.Apply(this, _spring, _visualDuration, _bounce); } }
}

public enum ArcTween
{
    Instant,
    Fast,
    Exit,
    Standard,
    Considered,
    Enter,
    Spring
}

public class ArcBrushTransition : InterpolatingTransitionBase<IBrush?>
{
    private ArcTween _tween = ArcTween.Fast;

    public ArcBrushTransition() => ArcTweenConfig.Apply(this, _tween);

    public ArcTween Tween { get => _tween; set { _tween = value; ArcTweenConfig.Apply(this, _tween); } }

    protected override IBrush? Interpolate(double progress, IBrush? from, IBrush? to)
    {
        if (progress >= 1)
        {
            return to;
        }
        if (from is not (ISolidColorBrush or null) || to is not (ISolidColorBrush or null) || (from is null && to is null))
        {
            return progress < 0.5 ? from : to;
        }
        return new ImmutableSolidColorBrush(MixPremultiplied(Effective(from), Effective(to), Math.Max(progress, 0)));
    }

    private static Color Effective(IBrush? brush) => brush is ISolidColorBrush solid
        ? Color.FromArgb((byte)Math.Round(solid.Color.A * Math.Clamp(solid.Opacity, 0, 1)), solid.Color.R, solid.Color.G, solid.Color.B)
        : Colors.Transparent;

    public static Color MixPremultiplied(Color from, Color to, double progress)
    {
        var a1 = from.A / 255.0;
        var a2 = to.A / 255.0;
        var a = a1 + (a2 - a1) * progress;
        if (a <= 0)
        {
            return Color.FromArgb(0, to.R, to.G, to.B);
        }
        byte Channel(byte c1, byte c2) =>
            (byte)Math.Clamp(Math.Round((c1 * a1 * (1 - progress) + c2 * a2 * progress) / a), 0, 255);
        return Color.FromArgb((byte)Math.Round(a * 255), Channel(from.R, to.R), Channel(from.G, to.G), Channel(from.B, to.B));
    }
}

public class ArcDoubleTransition : DoubleTransition
{
    private ArcTween _tween = ArcTween.Fast;

    public ArcDoubleTransition() => ArcTweenConfig.Apply(this, _tween);

    public ArcTween Tween { get => _tween; set { _tween = value; ArcTweenConfig.Apply(this, _tween); } }
}

internal static class ArcTweenConfig
{
    public static void Apply(TransitionBase transition, ArcTween tween)
    {
        transition.Duration = tween switch
        {
            ArcTween.Instant => ArcMotionPresets.Instant,
            ArcTween.Fast => ArcMotionPresets.Fast,
            ArcTween.Exit => ArcMotionPresets.Exit,
            ArcTween.Standard => ArcMotionPresets.Standard,
            ArcTween.Considered => ArcMotionPresets.Considered,
            ArcTween.Enter => ArcMotionPresets.Standard,
            ArcTween.Spring => ArcMotionPresets.CssSpring,
            _ => ArcMotionPresets.Fast
        };
        transition.Easing = tween switch
        {
            ArcTween.Exit => ArcEasings.Exit,
            ArcTween.Considered or ArcTween.Enter => ArcEasings.Enter,
            ArcTween.Spring => ArcEasings.CssSpring,
            _ => ArcEasings.Standard
        };
    }
}

internal interface IMotionVector<T> where T : struct
{
    int Dimensions { get; }
    void Write(T value, Span<double> components);
    T Read(ReadOnlySpan<double> components);
}

internal static class MotionVectors
{
    public static readonly IMotionVector<double> Double = new DoubleVector();
    public static readonly IMotionVector<Vector> Vector = new Vector2D();
    public static readonly IMotionVector<Size> Size = new SizeVector();
    public static readonly IMotionVector<Rect> Rect = new RectVector();

    private sealed class DoubleVector : IMotionVector<double>
    {
        public int Dimensions => 1;
        public void Write(double value, Span<double> c) => c[0] = value;
        public double Read(ReadOnlySpan<double> c) => c[0];
    }

    private sealed class Vector2D : IMotionVector<Vector>
    {
        public int Dimensions => 2;
        public void Write(Vector value, Span<double> c) { c[0] = value.X; c[1] = value.Y; }
        public Vector Read(ReadOnlySpan<double> c) => new(c[0], c[1]);
    }

    private sealed class SizeVector : IMotionVector<Size>
    {
        public int Dimensions => 2;
        public void Write(Size value, Span<double> c) { c[0] = value.Width; c[1] = value.Height; }
        public Size Read(ReadOnlySpan<double> c) => new(Math.Max(0, c[0]), Math.Max(0, c[1]));
    }

    private sealed class RectVector : IMotionVector<Rect>
    {
        public int Dimensions => 4;
        public void Write(Rect value, Span<double> c) { c[0] = value.X; c[1] = value.Y; c[2] = value.Width; c[3] = value.Height; }
        public Rect Read(ReadOnlySpan<double> c) => new(c[0], c[1], Math.Max(0, c[2]), Math.Max(0, c[3]));
    }
}

internal interface IMotionDriver
{
    bool Advance(double dt);
    void Snap();
    Visual? Owner { get; }
}

internal sealed class MotionValue<T> : IMotionDriver, IDisposable where T : struct
{
    private readonly IMotionVector<T> _vector;
    private readonly Visual _owner;
    private readonly int _n;
    private double[] _state;
    private MotionSpec _spec = MotionSpec.Instant;
    private double _elapsed;
    private double _delayRemaining;
    private bool _animating;
    private TaskCompletionSource<bool>? _completion;
    private static readonly Task<bool> s_completed = Task.FromResult(true);

    public MotionValue(Visual owner, T initial, IMotionVector<T> vector)
    {
        _owner = owner;
        _vector = vector;
        _n = vector.Dimensions;
        _state = new double[2 * _n];
        vector.Write(initial, PositionBuffer);
        vector.Write(initial, TargetBuffer);
    }

    private Span<double> PositionBuffer => _state.AsSpan(0, _n);
    private Span<double> TargetBuffer => _state.AsSpan(_n, _n);
    private bool HasMotionState => _state.Length > 2 * _n;
    private Span<double> VelocityBuffer => EnsureMotionState().AsSpan(2 * _n, _n);
    private Span<double> SegmentStartBuffer => EnsureMotionState().AsSpan(3 * _n, _n);
    private Span<double> SegmentVelocityBuffer => EnsureMotionState().AsSpan(4 * _n, _n);
    private Span<double> ScratchBuffer => EnsureMotionState().AsSpan(5 * _n, _n);

    private double[] EnsureMotionState()
    {
        if (!HasMotionState)
        {
            var grown = new double[6 * _n];
            _state.AsSpan().CopyTo(grown);
            _state = grown;
        }
        return _state;
    }

    private void ClearVelocity()
    {
        if (HasMotionState)
        {
            _state.AsSpan(2 * _n, _n).Clear();
        }
    }

    public event Action<T>? Changed;

    public T Value => _vector.Read(PositionBuffer);
    public T Target => _vector.Read(TargetBuffer);
    public bool IsAnimating => _animating;

    Visual? IMotionDriver.Owner => _owner;

    public Task<bool> AnimateTo(T target, MotionSpec spec, T? initialVelocity = null)
    {
        var owner = _owner;
        if (spec is MotionSpec.InstantSpec)
        {
            Jump(target);
            return s_completed;
        }
        var level = ArcMotion.GetEffectiveLevel(owner);
        if (level == ArcMotionLevel.Off || (level == ArcMotionLevel.Reduced && spec is MotionSpec.SpringMotion))
        {
            Jump(target);
            return s_completed;
        }
        if (_animating && initialVelocity is null && _completion is { } running && _spec.Equals(spec))
        {
            _vector.Write(target, ScratchBuffer);
            if (ScratchBuffer.SequenceEqual(TargetBuffer))
            {
                return running.Task;
            }
        }
        _vector.Write(target, TargetBuffer);
        if (initialVelocity is { } iv)
        {
            _vector.Write(iv, VelocityBuffer);
        }
        PositionBuffer.CopyTo(SegmentStartBuffer);
        VelocityBuffer.CopyTo(SegmentVelocityBuffer);
        _spec = spec;
        _elapsed = 0;
        _delayRemaining = spec.Delay.TotalSeconds;
        _completion?.TrySetResult(false);
        _completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_animating)
        {
            _animating = true;
            if (!MotionScheduler.Register(this, owner))
            {
                Jump(target);
                return s_completed;
            }
        }
        return _completion.Task;
    }

    public void Jump(T value)
    {
        _vector.Write(value, PositionBuffer);
        _vector.Write(value, TargetBuffer);
        ClearVelocity();
        StopInternal(true);
        Changed?.Invoke(value);
    }

    public void Stop()
    {
        PositionBuffer.CopyTo(TargetBuffer);
        ClearVelocity();
        StopInternal(false);
    }

    void IMotionDriver.Snap()
    {
        if (_animating)
        {
            Jump(Target);
        }
    }

    bool IMotionDriver.Advance(double dt)
    {
        if (!_animating)
        {
            return false;
        }
        if (_delayRemaining > 0)
        {
            _delayRemaining -= dt;
            if (_delayRemaining > 0)
            {
                return true;
            }
            dt = -_delayRemaining;
        }
        _elapsed += dt;
        var atRest = true;
        var state = EnsureMotionState();
        var n = _n;
        var position = state.AsSpan(0, n);
        var target = state.AsSpan(n, n);
        var velocity = state.AsSpan(2 * n, n);
        var segmentStart = state.AsSpan(3 * n, n);
        switch (_spec)
        {
            case MotionSpec.SpringMotion spring:
            {
                var segmentVelocity = state.AsSpan(4 * n, n);
                for (var i = 0; i < n; i++)
                {
                    var x0 = segmentStart[i] - target[i];
                    var (x, v) = SpringSolver.Evaluate(spring.Spec, x0, segmentVelocity[i], _elapsed);
                    position[i] = target[i] + x;
                    velocity[i] = v;
                    var granular = Math.Abs(x0) < 5;
                    var restDelta = granular ? 0.005 : 0.5;
                    var restSpeed = granular ? 0.01 : 2;
                    if (Math.Abs(x) > restDelta || Math.Abs(v) > restSpeed)
                    {
                        atRest = false;
                    }
                }
                break;
            }
            case MotionSpec.TweenMotion tween:
            {
                var duration = Math.Max(tween.Duration.TotalSeconds, 1e-6);
                var p = Math.Min(1, _elapsed / duration);
                var eased = tween.Easing.Ease(p);
                for (var i = 0; i < n; i++)
                {
                    var previous = position[i];
                    position[i] = segmentStart[i] + (target[i] - segmentStart[i]) * eased;
                    velocity[i] = dt > 0 ? (position[i] - previous) / dt : 0;
                }
                atRest = p >= 1;
                break;
            }
        }
        if (atRest)
        {
            target.CopyTo(position);
            velocity.Clear();
            Changed?.Invoke(Value);
            StopInternal(true);
            return false;
        }
        Changed?.Invoke(Value);
        return true;
    }

    private void StopInternal(bool reachedTarget)
    {
        _animating = false;
        var completion = _completion;
        _completion = null;
        completion?.TrySetResult(reachedTarget);
    }

    public void Dispose() => StopInternal(false);
}

internal abstract record MotionSpec(TimeSpan Delay)
{
    public static readonly MotionSpec Instant = new InstantSpec();

    private static readonly MotionSpec[] s_presets = Enum.GetValues<ArcSpring>()
        .Select(s => (MotionSpec)new SpringMotion(ArcMotionPresets.Get(s), default))
        .ToArray();

    public static MotionSpec Spring(ArcSpring spring, TimeSpan delay = default)
        => delay == default && (int)spring >= 0 && (int)spring < s_presets.Length
            ? s_presets[(int)spring]
            : new SpringMotion(ArcMotionPresets.Get(spring), delay);

    public static MotionSpec Spring(SpringSpec spec, TimeSpan delay = default) => new SpringMotion(spec, delay);

    public static MotionSpec Tween(TimeSpan duration, Easing easing, TimeSpan delay = default)
        => new TweenMotion(duration, easing, delay);

    public sealed record InstantSpec() : MotionSpec(TimeSpan.Zero);

    public sealed record SpringMotion(SpringSpec Spec, TimeSpan SpringDelay) : MotionSpec(SpringDelay);

    public sealed record TweenMotion(TimeSpan Duration, Easing Easing, TimeSpan TweenDelay) : MotionSpec(TweenDelay);
}

internal static class MotionScheduler
{
    private static readonly ConditionalWeakTable<TopLevel, Batch> s_batches = new();

    internal static bool Register(IMotionDriver driver, Visual owner)
    {
        var topLevel = TopLevel.GetTopLevel(owner);
        if (topLevel is null)
        {
            return false;
        }
        var batch = s_batches.GetValue(topLevel, static t => new Batch(t));
        batch.Add(driver);
        return true;
    }

    private sealed class Batch
    {
        private readonly WeakReference<TopLevel> _topLevel;
        private readonly HashSet<IMotionDriver> _drivers = new();
        private readonly List<IMotionDriver> _snapshot = new();
        private bool _requested;
        private TimeSpan? _last;

        public Batch(TopLevel topLevel) => _topLevel = new WeakReference<TopLevel>(topLevel);

        public void Add(IMotionDriver driver)
        {
            _drivers.Add(driver);
            Request();
        }

        private void Request()
        {
            if (_requested || !_topLevel.TryGetTarget(out var topLevel))
            {
                return;
            }
            _requested = true;
            topLevel.RequestAnimationFrame(OnFrame);
        }

        private void OnFrame(TimeSpan timestamp)
        {
            _requested = false;
            var dt = _last is { } last ? (timestamp - last).TotalSeconds : 1.0 / 60.0;
            _last = timestamp;
            if (dt <= 0)
            {
                dt = 1.0 / 60.0;
            }
            _snapshot.Clear();
            _snapshot.AddRange(_drivers);
            foreach (var driver in _snapshot)
            {
                var owner = driver.Owner;
                if (owner is null || TopLevel.GetTopLevel(owner) is null || !owner.IsEffectivelyVisible)
                {
                    driver.Snap();
                    _drivers.Remove(driver);
                    continue;
                }
                var keep = driver.Advance(Math.Min(dt, 0.25));
                if (!keep)
                {
                    _drivers.Remove(driver);
                }
            }
            if (_drivers.Count > 0)
            {
                Request();
            }
            else
            {
                _last = null;
            }
        }
    }
}

internal sealed class LiveLoop : IMotionDriver, IDisposable
{
    private readonly Visual _owner;
    private readonly Func<double, bool> _step;
    private bool _active;
    private bool _running;
    private bool _attached;
    private bool _disposed;
    private double _minStep;
    private double _pending;

    public LiveLoop(Visual owner, Func<double, bool> step)
    {
        _owner = owner;
        _step = step;
        _attached = TopLevel.GetTopLevel(owner) is not null;
        ReadMaxFrameRate();
        owner.AttachedToVisualTree += OnAttached;
        owner.DetachedFromVisualTree += OnDetached;
        owner.PropertyChanged += OnOwnerPropertyChanged;
    }

    public bool IsRunning => _running;

    private bool CanRun =>
        !_disposed &&
        _attached &&
        _owner.IsVisible &&
        _owner.IsEffectivelyVisible &&
        ArcMotion.GetEffectiveLevel(_owner) >= ArcMotionLevel.Full;

    Visual? IMotionDriver.Owner => _owner;

    public void Start()
    {
        if (_active && _running)
        {
            return;
        }
        _active = true;
        Refresh();
    }

    public void Stop()
    {
        _active = false;
        Refresh();
    }

    private void Refresh()
    {
        var run = _active && CanRun;
        if (run == _running)
        {
            return;
        }
        if (run && !MotionScheduler.Register(this, _owner))
        {
            return;
        }
        _running = run;
        _pending = 0;
    }

    bool IMotionDriver.Advance(double dt)
    {
        if (!_running)
        {
            return false;
        }
        if (_minStep > 0)
        {
            _pending += dt;
            if (_pending < _minStep * 0.9)
            {
                return true;
            }
            dt = _pending;
            _pending = 0;
        }
        if (!_step(dt))
        {
            _active = false;
            _running = false;
            return false;
        }
        return _running;
    }

    void IMotionDriver.Snap()
    {
        _running = false;
        _pending = 0;
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _attached = true;
        Refresh();
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        Refresh();
    }

    private void OnOwnerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.IsVisibleProperty || e.Property == ArcMotion.LevelProperty)
        {
            Refresh();
        }
        else if (e.Property == ArcMotion.MaxFrameRateProperty)
        {
            ReadMaxFrameRate();
        }
    }

    private void ReadMaxFrameRate()
    {
        var rate = _owner.GetValue(ArcMotion.MaxFrameRateProperty);
        _minStep = rate > 0 && double.IsFinite(rate) ? 1 / rate : 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _active = false;
        _running = false;
        _disposed = true;
        _owner.AttachedToVisualTree -= OnAttached;
        _owner.DetachedFromVisualTree -= OnDetached;
        _owner.PropertyChanged -= OnOwnerPropertyChanged;
    }
}

internal static class ArcBlur
{
    public const double Step = 0.25;
    public const double MaxRadius = 10;

    private static readonly ImmutableBlurEffect?[] s_effects = new ImmutableBlurEffect?[(int)(MaxRadius / Step) + 1];

    public static IEffect? Get(double radius)
    {
        if (!(radius > 0))
        {
            return null;
        }
        var index = (int)Math.Round(Math.Min(radius, MaxRadius) / Step);
        if (index <= 0)
        {
            return null;
        }
        return s_effects[index] ??= new ImmutableBlurEffect(index * Step);
    }
}

internal sealed class PausableTimer : IDisposable
{
    private readonly Action _callback;
    private readonly DispatcherTimer _timer = new();
    private TimeSpan _remaining;
    private long _startedAt;
    private bool _running;
    private bool _disposed;

    public PausableTimer(TimeSpan duration, Action callback)
    {
        _remaining = duration;
        _callback = callback;
        _timer.Tick += OnTick;
    }

    public bool IsRunning => _running;

    public TimeSpan Remaining
    {
        get
        {
            if (!_running)
            {
                return _remaining;
            }
            var elapsed = Stopwatch.GetElapsedTime(_startedAt);
            var left = _remaining - elapsed;
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    public void Start()
    {
        if (_disposed || _running)
        {
            return;
        }
        if (_remaining <= TimeSpan.Zero)
        {
            Fire();
            return;
        }
        _running = true;
        _startedAt = Stopwatch.GetTimestamp();
        _timer.Interval = _remaining;
        _timer.Start();
    }

    public void Pause()
    {
        if (_disposed || !_running)
        {
            return;
        }
        _remaining = Remaining;
        _running = false;
        _timer.Stop();
    }

    public void Resume()
    {
        if (_disposed || _running)
        {
            return;
        }
        Start();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        _timer.Stop();
        _running = false;
        _remaining = TimeSpan.Zero;
        Fire();
    }

    private void Fire()
    {
        if (_disposed)
        {
            return;
        }
        _callback();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _running = false;
        _timer.Stop();
        _timer.Tick -= OnTick;
    }
}

internal static class MotionTaskExtensions
{
    public static void ThenOnUiThread(this Task task, Action action)
    {
        if (task.IsCompleted)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                action();
            }
            else
            {
                Dispatcher.UIThread.Post(action);
            }
            return;
        }

        _ = AwaitAsync(task, action);

        static async Task AwaitAsync(Task pending, Action callback)
        {
            try
            {
                await pending.ConfigureAwait(false);
            }
            catch
            {
                // Motion cancellation or interruption still finishes cleanup.
            }

            if (Dispatcher.UIThread.CheckAccess())
            {
                callback();
            }
            else
            {
                Dispatcher.UIThread.Post(callback);
            }
        }
    }
}
