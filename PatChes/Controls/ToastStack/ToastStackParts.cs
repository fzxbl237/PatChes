// Adapted from TKCode.Arc's Messages/_Shared and Core/Primitives/ArcGlyph.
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
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;

namespace PatChes.Controls.Arc;

internal static class ToastGlyphs
{
    public static Geometry X { get; } = StreamGeometry.Parse("M18 6 L6 18 M6 6 L18 18");

    public static Geometry CircleCheck { get; } =
        StreamGeometry.Parse("M22 12 A10 10 0 1 1 2 12 A10 10 0 1 1 22 12 Z M9 12 L11 14 L15 10");

    public static Geometry Info { get; } =
        StreamGeometry.Parse("M22 12 A10 10 0 1 1 2 12 A10 10 0 1 1 22 12 Z M12 16 V12 M12 8 H12.01");

    public static Geometry TriangleAlert { get; } =
        StreamGeometry.Parse("M21.73 18 L13.73 4 A2 2 0 0 0 10.25 4 L2.25 18 A2 2 0 0 0 4 21 H20 A2 2 0 0 0 21.73 18 Z M12 9 V13 M12 17 H12.01");

    public static Geometry CircleX { get; } =
        StreamGeometry.Parse("M22 12 A10 10 0 1 1 2 12 A10 10 0 1 1 22 12 Z M15 9 L9 15 M9 9 L15 15");

    public static Geometry? For(ToastKind kind) => kind switch
    {
        ToastKind.Success => CircleCheck,
        ToastKind.Info => Info,
        ToastKind.Warning => TriangleAlert,
        ToastKind.Error => CircleX,
        _ => null
    };

    public static string LabelFor(ToastKind kind) => kind switch
    {
        ToastKind.Success => "Success",
        ToastKind.Info => "Info",
        ToastKind.Warning => "Warning",
        ToastKind.Error => "Error",
        _ => "In progress"
    };
}

/// <summary>Draws a stroked Lucide glyph (24x24 viewBox).</summary>
public class ArcGlyph : Control
{
    public static readonly StyledProperty<Geometry?> DataProperty =
        AvaloniaProperty.Register<ArcGlyph, Geometry?>(nameof(Data));

    public static readonly StyledProperty<double> SizeProperty =
        AvaloniaProperty.Register<ArcGlyph, double>(nameof(Size), 16);

    public static readonly StyledProperty<double> StrokeThicknessProperty =
        AvaloniaProperty.Register<ArcGlyph, double>(nameof(StrokeThickness), 1.75);

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<ArcGlyph>();

    static ArcGlyph()
    {
        AffectsMeasure<ArcGlyph>(SizeProperty);
        AffectsRender<ArcGlyph>(DataProperty, StrokeThicknessProperty, ForegroundProperty);
        IsHitTestVisibleProperty.OverrideDefaultValue<ArcGlyph>(false);
    }

    public Geometry? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public double Size
    {
        get => GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public double StrokeThickness
    {
        get => GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    private Pen? _pen;
    private IBrush? _penBrush;
    private double _penThickness;

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    public override void Render(DrawingContext context)
    {
        var data = Data;
        var brush = Foreground;
        if (data is null || brush is null)
        {
            return;
        }
        if (_pen is null || !ReferenceEquals(_penBrush, brush) || Math.Abs(_penThickness - StrokeThickness) > double.Epsilon)
        {
            _pen = new Pen(brush, StrokeThickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            _penBrush = brush;
            _penThickness = StrokeThickness;
        }
        var scale = Math.Min(Bounds.Width, Bounds.Height) / 24.0;
        var offsetX = (Bounds.Width - 24 * scale) / 2;
        var offsetY = (Bounds.Height - 24 * scale) / 2;
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offsetX, offsetY)))
        {
            context.DrawGeometry(null, _pen, data);
        }
    }
}

internal sealed class MessagesLiveRegion : Control
{
    private string? _last;
    private bool _toggle;

    public MessagesLiveRegion()
        : this(AutomationLiveSetting.Polite)
    {
    }

    public MessagesLiveRegion(AutomationLiveSetting setting)
    {
        AutomationProperties.SetLiveSetting(this, setting);
        IsHitTestVisible = false;
        Focusable = false;
    }

    public string? LastAnnouncement => _last;

    public void Announce(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }
        _toggle = text == _last && !_toggle;
        _last = text;
        AutomationProperties.SetName(this, _toggle ? text + "\u200B" : text);
    }

    protected override Size MeasureOverride(Size availableSize) => default;
}

internal sealed class MessagesGlyphSwap : Control
{
    public static readonly StyledProperty<Geometry?> DataProperty =
        AvaloniaProperty.Register<MessagesGlyphSwap, Geometry?>(nameof(Data));

    public static readonly StyledProperty<bool> IsSpinnerProperty =
        AvaloniaProperty.Register<MessagesGlyphSwap, bool>(nameof(IsSpinner));

    public static readonly StyledProperty<double> GlyphSizeProperty =
        AvaloniaProperty.Register<MessagesGlyphSwap, double>(nameof(GlyphSize), 18);

    public static readonly StyledProperty<double> StrokeThicknessProperty =
        AvaloniaProperty.Register<MessagesGlyphSwap, double>(nameof(StrokeThickness), 1.75);

    public static readonly StyledProperty<double> SpinnerSizeProperty =
        AvaloniaProperty.Register<MessagesGlyphSwap, double>(nameof(SpinnerSize), 15);

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<MessagesGlyphSwap>();

    public Geometry? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public bool IsSpinner
    {
        get => GetValue(IsSpinnerProperty);
        set => SetValue(IsSpinnerProperty, value);
    }

    public double GlyphSize
    {
        get => GetValue(GlyphSizeProperty);
        set => SetValue(GlyphSizeProperty, value);
    }

    public double StrokeThickness
    {
        get => GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public double SpinnerSize
    {
        get => GetValue(SpinnerSizeProperty);
        set => SetValue(SpinnerSizeProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    private MessagesGlyphLayer? _current;
    private MessagesGlyphLayer? _exiting;
    private bool _initialized;

    internal MessagesGlyphLayer? CurrentLayer => _current;

    static MessagesGlyphSwap()
    {
        AffectsMeasure<MessagesGlyphSwap>(GlyphSizeProperty);
        IsHitTestVisibleProperty.OverrideDefaultValue<MessagesGlyphSwap>(false);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DataProperty)
        {
            if (!IsSpinner)
            {
                Swap();
            }
        }
        else if (change.Property == IsSpinnerProperty)
        {
            Swap();
        }
        else if (change.Property == GlyphSizeProperty || change.Property == StrokeThicknessProperty ||
                 change.Property == SpinnerSizeProperty)
        {
            _current?.Configure(GlyphSize, StrokeThickness, SpinnerSize);
        }
    }

    private MessagesGlyphLayer CreateLayer()
    {
        var layer = new MessagesGlyphLayer();
        layer.Configure(GlyphSize, StrokeThickness, SpinnerSize);
        layer.Show(Data, IsSpinner);
        VisualChildren.Add(layer);
        LogicalChildren.Add(layer);
        InvalidateMeasure();
        InvalidateArrange();
        return layer;
    }

    private void RemoveLayer(MessagesGlyphLayer layer)
    {
        layer.StopMotion();
        VisualChildren.Remove(layer);
        LogicalChildren.Remove(layer);
    }

    private void Swap()
    {
        if (_current is null)
        {
            _current = CreateLayer();
            _initialized = true;
            return;
        }
        var level = ArcMotion.GetEffectiveLevel(this);
        if (!_initialized || !IsLoaded || !IsEffectivelyVisible || level == ArcMotionLevel.Off)
        {
            _current.Show(Data, IsSpinner);
            return;
        }
        if (_exiting is not null)
        {
            RemoveLayer(_exiting);
        }
        _exiting = _current;
        var outgoing = _exiting;
        RemoveWhenDone(outgoing, outgoing.Leave(level == ArcMotionLevel.Full));
        _current = CreateLayer();
        _current.Enter(level == ArcMotionLevel.Full);
    }

    private void RemoveWhenDone(MessagesGlyphLayer layer, Task<bool> task)
    {
        task.ThenOnUiThread(() =>
        {
            if (_exiting == layer)
            {
                RemoveLayer(layer);
                _exiting = null;
            }
        });
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = Math.Max(GlyphSize, SpinnerSize);
        foreach (var child in VisualChildren)
        {
            if (child is Control control)
            {
                control.Measure(new Size(size, size));
            }
        }
        return new Size(size, size);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var child in VisualChildren)
        {
            if (child is Control control)
            {
                control.Arrange(new Rect(finalSize));
            }
        }
        return finalSize;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_exiting is not null)
        {
            RemoveLayer(_exiting);
            _exiting = null;
        }
        _current?.Settle();
    }
}

internal sealed class MessagesGlyphLayer : Control
{
    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<MessagesGlyphLayer>();

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    private const double SpinSeconds = 0.8;

    private readonly ScaleTransform _scale = new();
    private Geometry? _data;
    private bool _spinner;
    private double _glyphSize = 18;
    private double _stroke = 1.75;
    private double _spinnerSize = 15;
    private Pen? _pen;
    private IBrush? _penBrush;
    private double _penThickness;
    private Pen? _ringPen;
    private IBrush? _ringPenBrush;
    private double _ringPenThickness;
    private StreamGeometry? _ring;
    private double _ringSize;
    private bool _blurs;
    private MotionValue<double>? _grow;
    private MotionValue<double>? _fade;
    private LiveLoop? _spin;
    private double _angle;

    static MessagesGlyphLayer()
    {
        AffectsRender<MessagesGlyphLayer>(ForegroundProperty);
        IsHitTestVisibleProperty.OverrideDefaultValue<MessagesGlyphLayer>(false);
    }

    public MessagesGlyphLayer()
    {
        RenderTransform = _scale;
        RenderTransformOrigin = RelativePoint.Center;
    }

    internal bool IsSpinner => _spinner;

    internal bool IsSpinning => _spin is { IsRunning: true };

    public void Configure(double glyphSize, double stroke, double spinnerSize)
    {
        _glyphSize = glyphSize;
        _stroke = stroke;
        _spinnerSize = spinnerSize;
        _ring = null;
        InvalidateVisual();
    }

    public void Show(Geometry? data, bool spinner)
    {
        _data = data;
        _spinner = spinner;
        UpdateSpin();
        InvalidateVisual();
    }

    private (MotionValue<double> Grow, MotionValue<double> Fade) Values()
    {
        if (_grow is null || _fade is null)
        {
            _grow = new MotionValue<double>(this, 1, MotionVectors.Double);
            _grow.Changed += v =>
            {
                _scale.ScaleX = v;
                _scale.ScaleY = v;
            };
            _fade = new MotionValue<double>(this, 1, MotionVectors.Double);
            _fade.Changed += v =>
            {
                var fade = Math.Clamp(v, 0, 1);
                Opacity = fade;
                if (!_blurs)
                {
                    return;
                }
                Effect = ArcBlur.Get(2 * (1 - fade));
            };
        }
        return (_grow, _fade);
    }

    public void Enter(bool full)
    {
        var (grow, fade) = Values();
        if (full)
        {
            _blurs = true;
            grow.Jump(0.6);
            fade.Jump(0);
            _ = grow.AnimateTo(1, MotionSpec.Spring(ArcSpring.Snappy));
            _ = fade.AnimateTo(1, MotionSpec.Tween(ArcMotionPresets.Fast, ArcEasings.Standard));
        }
        else
        {
            _blurs = false;
            Effect = null;
            grow.Jump(1);
            fade.Jump(0);
            _ = fade.AnimateTo(1, MotionSpec.Tween(ArcMotionPresets.Instant, ArcEasings.Standard));
        }
    }

    public Task<bool> Leave(bool full)
    {
        var (grow, fade) = Values();
        if (full)
        {
            _blurs = true;
            _ = grow.AnimateTo(0.6, MotionSpec.Tween(ArcMotionPresets.Fast, ArcEasings.Standard));
            return fade.AnimateTo(0, MotionSpec.Tween(ArcMotionPresets.Fast, ArcEasings.Standard));
        }
        _blurs = false;
        Effect = null;
        return fade.AnimateTo(0, MotionSpec.Tween(ArcMotionPresets.Instant, ArcEasings.Standard));
    }

    public void Settle()
    {
        _grow?.Jump(1);
        _fade?.Jump(1);
        Effect = null;
    }

    public void StopMotion()
    {
        _grow?.Stop();
        _fade?.Stop();
        _spin?.Dispose();
        _spin = null;
    }

    private void UpdateSpin()
    {
        if (!_spinner)
        {
            _spin?.Stop();
            return;
        }
        _spin ??= new LiveLoop(this, StepSpin);
        _spin.Start();
    }

    private bool StepSpin(double seconds)
    {
        _angle = (_angle + seconds / SpinSeconds * 360) % 360;
        InvalidateVisual();
        return true;
    }

    public override void Render(DrawingContext context)
    {
        var brush = Foreground;
        if (brush is null)
        {
            return;
        }
        var bounds = Bounds.Size;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }
        if (_spinner)
        {
            RenderSpinner(context, brush, bounds);
            return;
        }
        if (_data is null)
        {
            return;
        }
        if (_pen is null || !ReferenceEquals(_penBrush, brush) || Math.Abs(_penThickness - _stroke) > double.Epsilon)
        {
            _pen = new Pen(brush, _stroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            _penBrush = brush;
            _penThickness = _stroke;
        }
        var scale = _glyphSize / 24.0;
        var offsetX = (bounds.Width - _glyphSize) / 2;
        var offsetY = (bounds.Height - _glyphSize) / 2;
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offsetX, offsetY)))
        {
            context.DrawGeometry(null, _pen, _data);
        }
    }

    private void RenderSpinner(DrawingContext context, IBrush brush, Size bounds)
    {
        var size = _spinnerSize;
        var t = _stroke;
        if (_ring is null || Math.Abs(_ringSize - size) > double.Epsilon)
        {
            var radius = (size - t) / 2;
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                var start = new Point(radius * Math.Cos(Math.PI / 4), radius * Math.Sin(Math.PI / 4));
                var end = new Point(radius * Math.Cos(-Math.PI / 4), radius * Math.Sin(-Math.PI / 4));
                ctx.BeginFigure(start, false);
                ctx.ArcTo(end, new Size(radius, radius), 0, true, SweepDirection.Clockwise);
                ctx.EndFigure(false);
            }
            _ring = geometry;
            _ringSize = size;
        }
        if (_ringPen is null || !ReferenceEquals(_ringPenBrush, brush) || Math.Abs(_ringPenThickness - t) > double.Epsilon)
        {
            _ringPen = new Pen(brush, t, lineCap: PenLineCap.Flat);
            _ringPenBrush = brush;
            _ringPenThickness = t;
        }
        var center = new Point(bounds.Width / 2, bounds.Height / 2);
        using (context.PushTransform(Matrix.CreateRotation(_angle * Math.PI / 180.0) * Matrix.CreateTranslation(center.X, center.Y)))
        {
            context.DrawGeometry(null, _ringPen, _ring);
        }
    }
}

internal sealed class MessagesTextSwap : Control
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<MessagesTextSwap, string?>(nameof(Text));

    public static readonly StyledProperty<TextWrapping> TextWrappingProperty =
        TextBlock.TextWrappingProperty.AddOwner<MessagesTextSwap>();

    public static readonly StyledProperty<TextTrimming> TextTrimmingProperty =
        TextBlock.TextTrimmingProperty.AddOwner<MessagesTextSwap>();

    public static readonly StyledProperty<TextAlignment> TextAlignmentProperty =
        TextBlock.TextAlignmentProperty.AddOwner<MessagesTextSwap>();

    public static readonly StyledProperty<double> LineHeightProperty =
        TextBlock.LineHeightProperty.AddOwner<MessagesTextSwap>();

    public static readonly StyledProperty<double> FontSizeProperty =
        TextElement.FontSizeProperty.AddOwner<MessagesTextSwap>();

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public TextWrapping TextWrapping
    {
        get => GetValue(TextWrappingProperty);
        set => SetValue(TextWrappingProperty, value);
    }

    public TextTrimming TextTrimming
    {
        get => GetValue(TextTrimmingProperty);
        set => SetValue(TextTrimmingProperty, value);
    }

    public TextAlignment TextAlignment
    {
        get => GetValue(TextAlignmentProperty);
        set => SetValue(TextAlignmentProperty, value);
    }

    public double LineHeight
    {
        get => GetValue(LineHeightProperty);
        set => SetValue(LineHeightProperty, value);
    }

    public double FontSize
    {
        get => GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    internal TextBlock? CurrentBlock => _current?.Block;

    private sealed class Layer
    {
        public required TextBlock Block { get; init; }
        public required TranslateTransform Translate { get; init; }
        public MotionValue<double>? Progress { get; set; }
        public int Generation { get; set; }
    }

    private static readonly Easing s_linear = new LinearEasing();
    private readonly List<Layer> _exiting = new();
    private readonly Stack<Layer> _pool = new();
    private Layer? _current;
    private bool _initialized;

    static MessagesTextSwap()
    {
        AffectsMeasure<MessagesTextSwap>(TextWrappingProperty, TextTrimmingProperty, LineHeightProperty);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty)
        {
            Swap(change.GetNewValue<string?>());
        }
        else if (change.Property == TextWrappingProperty || change.Property == TextTrimmingProperty ||
                 change.Property == TextAlignmentProperty || change.Property == LineHeightProperty)
        {
            if (_current is not null)
            {
                Configure(_current.Block);
            }
            foreach (var layer in _exiting)
            {
                Configure(layer.Block);
            }
        }
    }

    private void Configure(TextBlock block)
    {
        block.TextWrapping = TextWrapping;
        block.TextTrimming = TextTrimming;
        block.TextAlignment = TextAlignment;
        block.LineHeight = LineHeight;
    }

    private Layer Rent(string text)
    {
        Layer layer;
        if (_pool.Count > 0)
        {
            layer = _pool.Pop();
        }
        else
        {
            var translate = new TranslateTransform();
            var block = new TextBlock
            {
                RenderTransform = translate,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Top
            };
            layer = new Layer { Block = block, Translate = translate };
        }
        Configure(layer.Block);
        layer.Block.Text = text;
        layer.Block.Opacity = 1;
        layer.Block.Effect = null;
        layer.Translate.Y = 0;
        layer.Generation++;
        AutomationProperties.SetAccessibilityView(layer.Block, AccessibilityView.Default);
        LogicalChildren.Add(layer.Block);
        VisualChildren.Add(layer.Block);
        return layer;
    }

    private void Return(Layer layer)
    {
        layer.Progress?.Stop();
        layer.Generation++;
        _exiting.Remove(layer);
        LogicalChildren.Remove(layer.Block);
        VisualChildren.Remove(layer.Block);
        layer.Block.Effect = null;
        if (_pool.Count < 2)
        {
            _pool.Push(layer);
        }
    }

    private void Swap(string? text)
    {
        var empty = string.IsNullOrEmpty(text);
        var level = ArcMotion.GetEffectiveLevel(this);
        var animate = _initialized && IsLoaded && IsEffectivelyVisible && level != ArcMotionLevel.Off;
        _initialized = true;
        if (!animate)
        {
            foreach (var layer in _exiting.ToArray())
            {
                Return(layer);
            }
            if (empty)
            {
                if (_current is not null)
                {
                    Return(_current);
                    _current = null;
                }
            }
            else if (_current is null)
            {
                _current = Rent(text!);
            }
            else
            {
                _current.Block.Text = text;
            }
            InvalidateMeasure();
            InvalidateArrange();
            return;
        }
        var full = level == ArcMotionLevel.Full;
        if (_current is not null)
        {
            var outgoing = _current;
            _exiting.Add(outgoing);
            StartExit(outgoing, full);
        }
        _current = empty ? null : Rent(text!);
        if (_current is not null)
        {
            StartEnter(_current, full);
        }
        InvalidateMeasure();
        InvalidateArrange();
    }

    private double Travel => 0.3 * (double.IsNaN(FontSize) || FontSize <= 0 ? 14 : FontSize);

    private void StartEnter(Layer layer, bool full)
    {
        var from = full ? Travel : 0;
        layer.Block.Opacity = 0;
        layer.Translate.Y = from;
        if (full)
        {
            layer.Block.Effect = ArcBlur.Get(4);
        }
        var progress = new MotionValue<double>(layer.Block, 0, MotionVectors.Double);
        layer.Progress = progress;
        progress.Changed += p =>
        {
            layer.Block.Opacity = Math.Clamp(p, 0, 1);
            if (!full)
            {
                return;
            }
            layer.Translate.Y = from * (1 - p);
            layer.Block.Effect = ArcBlur.Get(4 * (1 - p));
        };
        _ = progress.AnimateTo(1, full
            ? MotionSpec.Tween(ArcMotionPresets.Standard, ArcEasings.Enter)
            : MotionSpec.Tween(ArcMotionPresets.Instant, s_linear));
    }

    private void StartExit(Layer layer, bool full)
    {
        layer.Progress?.Stop();
        AutomationProperties.SetAccessibilityView(layer.Block, AccessibilityView.Raw);
        var startOpacity = layer.Block.Opacity;
        var startY = layer.Translate.Y;
        var to = full ? -Travel : startY;
        var generation = layer.Generation;
        var progress = new MotionValue<double>(layer.Block, 0, MotionVectors.Double);
        layer.Progress = progress;
        progress.Changed += p =>
        {
            layer.Block.Opacity = startOpacity * (1 - p);
            if (full)
            {
                layer.Translate.Y = startY + (to - startY) * p;
                layer.Block.Effect = ArcBlur.Get(2 * p);
            }
        };
        FinishExit(layer, generation, progress.AnimateTo(1, full
            ? MotionSpec.Tween(ArcMotionPresets.Fast, ArcEasings.Standard)
            : MotionSpec.Tween(ArcMotionPresets.Instant, s_linear)));
    }

    private void FinishExit(Layer layer, int generation, Task<bool> task)
    {
        task.ThenOnUiThread(() =>
        {
            if (layer.Generation == generation && _exiting.Contains(layer))
            {
                Return(layer);
            }
        });
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var layer in _exiting)
        {
            layer.Block.Measure(availableSize);
        }
        if (_current is null)
        {
            return default;
        }
        _current.Block.Measure(availableSize);
        return _current.Block.DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var layer in _exiting)
        {
            ArrangeLayer(layer, finalSize);
        }
        if (_current is not null)
        {
            ArrangeLayer(_current, finalSize);
        }
        return finalSize;
    }

    private void ArrangeLayer(Layer layer, Size finalSize)
    {
        var block = layer.Block;
        var current = layer == _current;
        var height = Math.Max(block.DesiredSize.Height, current ? finalSize.Height : 0);
        var width = current ? finalSize.Width : Math.Max(finalSize.Width, block.DesiredSize.Width);
        block.Arrange(new Rect(0, 0, width, height));
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        foreach (var layer in _exiting.ToArray())
        {
            Return(layer);
        }
        if (_current is not null)
        {
            _current.Progress?.Stop();
            _current.Block.Opacity = 1;
            _current.Block.Effect = null;
            _current.Translate.Y = 0;
        }
    }
}

internal sealed class MessagesPresenceFrame : Decorator
{
    public static readonly StyledProperty<bool> IsOpenProperty =
        AvaloniaProperty.Register<MessagesPresenceFrame, bool>(nameof(IsOpen), true);

    public static readonly StyledProperty<Orientation> OrientationProperty =
        AvaloniaProperty.Register<MessagesPresenceFrame, Orientation>(nameof(Orientation), Orientation.Vertical);

    public bool IsOpen
    {
        get => GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    public Orientation Orientation
    {
        get => GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    public SpringSpec SizeSpring { get; set; } = ArcMotionPresets.Smooth;
    public TimeSpan EnterFade { get; set; } = ArcMotionPresets.Standard;
    public Easing EnterEasing { get; set; } = ArcEasings.Enter;
    public TimeSpan ExitFade { get; set; } = ArcMotionPresets.Fast;
    public TimeSpan ReducedFade { get; set; } = TimeSpan.Zero;

    public event EventHandler<bool>? Settled;

    private MotionValue<double>? _size;
    private MotionValue<double>? _fade;
    private RectangleGeometry? _clip;
    private bool _initialized;
    private int _generation;
    private static readonly Easing s_standard = ArcEasings.Standard;

    static MessagesPresenceFrame()
    {
        AffectsMeasure<MessagesPresenceFrame>(OrientationProperty);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsOpenProperty)
        {
            Run(change.GetNewValue<bool>());
        }
        else if (change.Property == ChildProperty && change.NewValue is Control child && _initialized)
        {
            child.IsVisible = IsOpen || (_size?.IsAnimating ?? false);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!_initialized)
        {
            _initialized = true;
            Snap(IsOpen);
        }
    }

    private void Snap(bool open)
    {
        _generation++;
        EnsureValues();
        _size!.Jump(open ? 1 : 0);
        _fade!.Jump(open ? 1 : 0);
        if (Child is { } child)
        {
            child.IsVisible = open;
        }
        InvalidateMeasure();
    }

    private void EnsureValues()
    {
        if (_size is not null)
        {
            return;
        }
        _size = new MotionValue<double>(this, IsOpen ? 1 : 0, MotionVectors.Double);
        _size.Changed += _ => InvalidateMeasure();
        _fade = new MotionValue<double>(this, IsOpen ? 1 : 0, MotionVectors.Double);
        _fade.Changed += v => Opacity = Math.Clamp(v, 0, 1);
    }

    private void Run(bool open)
    {
        if (!_initialized || !IsLoaded)
        {
            if (_initialized)
            {
                Snap(open);
                Settled?.Invoke(this, open);
            }
            return;
        }
        EnsureValues();
        var level = ArcMotion.GetEffectiveLevel(this);
        if (level == ArcMotionLevel.Off || (level == ArcMotionLevel.Reduced && ReducedFade <= TimeSpan.Zero))
        {
            Snap(open);
            Settled?.Invoke(this, open);
            return;
        }
        var generation = ++_generation;
        if (open && Child is { } child)
        {
            child.IsVisible = true;
        }
        Task<bool> sizeTask;
        Task<bool> fadeTask;
        if (level == ArcMotionLevel.Reduced)
        {
            if (open)
            {
                _size!.Jump(1);
            }
            sizeTask = Task.FromResult(true);
            fadeTask = _fade!.AnimateTo(open ? 1 : 0, MotionSpec.Tween(ReducedFade, s_standard));
        }
        else
        {
            sizeTask = _size!.AnimateTo(open ? 1 : 0, MotionSpec.Spring(SizeSpring));
            fadeTask = _fade!.AnimateTo(open ? 1 : 0, open
                ? MotionSpec.Tween(EnterFade, EnterEasing)
                : MotionSpec.Tween(ExitFade, s_standard));
        }
        InvalidateMeasure();
        Complete(generation, open, sizeTask, fadeTask);
    }

    private void Complete(int generation, bool open, Task<bool> sizeTask, Task<bool> fadeTask)
    {
        Task.WhenAll(sizeTask, fadeTask).ThenOnUiThread(() =>
        {
            if (generation != _generation)
            {
                return;
            }
            if (!open)
            {
                _size?.Jump(0);
                if (Child is { } child)
                {
                    child.IsVisible = false;
                }
            }
            InvalidateMeasure();
            Settled?.Invoke(this, open);
        });
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var child = Child;
        if (child is null)
        {
            return default;
        }
        var vertical = Orientation == Orientation.Vertical;
        child.Measure(vertical ? availableSize.WithHeight(double.PositiveInfinity) : availableSize.WithWidth(double.PositiveInfinity));
        var desired = child.IsVisible ? child.DesiredSize : default;
        var fraction = Math.Max(0, _size?.Value ?? (IsOpen ? 1 : 0));
        var result = vertical ? desired.WithHeight(desired.Height * fraction) : desired.WithWidth(desired.Width * fraction);
        UpdateClip(result, fraction);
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
        var rect = Orientation == Orientation.Vertical
            ? new Rect(0, 0, finalSize.Width, Math.Max(desired.Height, finalSize.Height))
            : new Rect(0, 0, Math.Max(desired.Width, finalSize.Width), finalSize.Height);
        child.Arrange(rect);
        return finalSize;
    }

    private void UpdateClip(Size size, double fraction)
    {
        var moving = (_size?.IsAnimating ?? false) || fraction < 0.999;
        if (!moving)
        {
            Clip = null;
            return;
        }
        var rect = Orientation == Orientation.Vertical
            ? new Rect(-16, 0, size.Width + 32, size.Height)
            : new Rect(0, -16, size.Width, size.Height + 32);
        _clip ??= new RectangleGeometry();
        _clip.Rect = rect;
        Clip = _clip;
        InvalidateVisual();
    }
}

internal sealed class ToastSwipeTracker
{
    private const double Slop = 6;
    private const int Capacity = 16;
    private readonly double[] _sampleX = new double[Capacity];
    private readonly ulong[] _sampleT = new ulong[Capacity];
    private int _sampleStart;
    private int _sampleCount;
    private Point _start;
    private double _origin;

    public bool IsTracking { get; private set; }
    public bool IsDragging { get; private set; }
    public double RawOffset { get; private set; }

    public void Begin(Point position, double origin)
    {
        IsTracking = true;
        IsDragging = false;
        _start = position;
        _origin = origin;
        RawOffset = origin;
        _sampleStart = 0;
        _sampleCount = 0;
    }

    public bool Move(Point position, ulong timestamp)
    {
        if (!IsTracking)
        {
            return false;
        }
        var started = false;
        if (!IsDragging)
        {
            var dx = position.X - _start.X;
            var dy = position.Y - _start.Y;
            if (Math.Sqrt(dx * dx + dy * dy) < Slop)
            {
                return false;
            }
            if (Math.Abs(dy) > Math.Abs(dx))
            {
                IsTracking = false;
                return false;
            }
            IsDragging = true;
            started = true;
            _start = position;
        }
        RawOffset = _origin + position.X - _start.X;
        AddSample(timestamp, RawOffset);
        return started;
    }

    public double End(ulong timestamp, bool cancelled)
    {
        var dragging = IsDragging;
        IsTracking = false;
        IsDragging = false;
        if (!dragging || cancelled || _sampleCount < 2)
        {
            return 0;
        }
        var first = _sampleStart;
        var last = (_sampleStart + _sampleCount - 1) % Capacity;
        var t0 = _sampleT[first];
        var t1 = _sampleT[last];
        if (t1 <= t0 || timestamp > t1 + 60)
        {
            return 0;
        }
        return (_sampleX[last] - _sampleX[first]) / (t1 - t0) * 1000.0;
    }

    private void AddSample(ulong timestamp, double x)
    {
        var index = (_sampleStart + _sampleCount) % Capacity;
        if (_sampleCount == Capacity)
        {
            _sampleStart = (_sampleStart + 1) % Capacity;
            _sampleCount--;
            index = (_sampleStart + _sampleCount) % Capacity;
        }
        _sampleT[index] = timestamp;
        _sampleX[index] = x;
        _sampleCount++;
        while (_sampleCount > 2 && timestamp - _sampleT[_sampleStart] > 100)
        {
            _sampleStart = (_sampleStart + 1) % Capacity;
            _sampleCount--;
        }
    }

    public static double Project(double velocity) => velocity / 1000.0 * 0.99 / (1 - 0.99);

    public static double RubberBand(double distance, double dimension)
        => dimension <= 0 ? 0 : (1 - 1 / (distance * 0.55 / dimension + 1)) * dimension;
}
