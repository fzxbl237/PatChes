using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PatChes.Controls.Arc;

namespace PatChes.Controls;

/// <summary>
/// Port of NextCoWork / TKCode.Arc's <c>ThemeSwitcherTransition</c> (Reveal variant):
/// captures a DPI-aware snapshot of the window before applying the new theme, places it in the
/// window's <see cref="OverlayLayer"/> to prevent any flash, then expands a circular clip outward
/// from the trigger origin over 480 ms (<c>cubic-bezier(0.65, 0, 0.35, 1)</c>) to reveal the new theme.
/// </summary>
internal static class ThemeTransition
{
    private const uint SpiGetClientAreaAnimation = 0x1042;
    private const double MaxSnapshotPixels = 16_000_000;

    /// <summary>Matches Arc's <c>ArcMotionPresets.Considered</c> (480 ms).</summary>
    internal static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(480);

    /// <summary>Matches Arc's <c>ArcEasings.InOut</c> (<c>cubic-bezier(0.65, 0, 0.35, 1)</c>).</summary>
    internal static readonly Easing RevealEasing = new SplineEasing(0.65, 0, 0.35, 1);

    public static async Task<bool> RunAsync(TopLevel? topLevel, Point? originInTopLevel, Func<Task<bool>> apply)
    {
        if (topLevel is null || !IsMotionEnabled(topLevel) || !CanAnimate(topLevel))
            return await apply();

        var layer = ResolveOverlayLayer(topLevel);
        if (layer is not null && (layer.Bounds.Width <= 0 || layer.Bounds.Height <= 0))
        {
            // Avalonia creates VisualLayerManager.OverlayLayer lazily on first access; one layout pass sizes it.
            topLevel.UpdateLayout();
        }

        if (layer is null || layer.Bounds.Width <= 0 || layer.Bounds.Height <= 0)
            return await apply();

        var offset = layer.TranslatePoint(default, topLevel) ?? default;
        var rawOrigin = originInTopLevel ?? new Point(topLevel.Bounds.Width / 2, topLevel.Bounds.Height / 2);
        var origin = new Point(rawOrigin.X - offset.X, rawOrigin.Y - offset.Y);

        RenderTargetBitmap? snapshot = null;
        try
        {
            var scaling = topLevel.RenderScaling;
            var size = topLevel.Bounds.Size;
            var pixels = new PixelSize(
                Math.Max(1, (int)Math.Ceiling(size.Width * scaling)),
                Math.Max(1, (int)Math.Ceiling(size.Height * scaling)));
            snapshot = new RenderTargetBitmap(pixels, new Vector(96 * scaling, 96 * scaling));
            snapshot.Render(topLevel);
        }
        catch (Exception)
        {
            snapshot?.Dispose();
            return await apply();
        }

        var overlay = new ThemeTransitionSnapshot(snapshot, origin, offset, topLevel.Bounds.Size)
        {
            Width = layer.Bounds.Width,
            Height = layer.Bounds.Height
        };

        // Cover the window completely before applying the new theme so no frame flashes underneath.
        overlay.CoverWindow();
        layer.Children.Add(overlay);
        try
        {
            var applied = await apply();
            if (!applied)
                return false;

            // Let the new theme lay out and paint once under the snapshot before opening the reveal clip.
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await overlay.PlayAsync(topLevel, Duration, RevealEasing);
            return true;
        }
        finally
        {
            layer.Children.Remove(overlay);
            snapshot.Dispose();
        }
    }

    private static bool CanAnimate(TopLevel topLevel)
    {
        if (!topLevel.IsVisible || topLevel.Bounds.Width <= 0 || topLevel.Bounds.Height <= 0)
            return false;

        if (topLevel is Window { WindowState: WindowState.Minimized })
            return false;

        var scaling = Math.Max(1.0, topLevel.RenderScaling);
        var scaledPixels = (topLevel.Bounds.Width * scaling) * (topLevel.Bounds.Height * scaling);
        if (scaledPixels > MaxSnapshotPixels)
            return false;

        return true;
    }

    private static OverlayLayer? ResolveOverlayLayer(TopLevel topLevel)
    {
        if (topLevel is ContentControl { Content: Visual contentVisual } &&
            OverlayLayer.GetOverlayLayer(contentVisual) is { } contentLayer)
        {
            return contentLayer;
        }

        if (OverlayLayer.GetOverlayLayer(topLevel) is { } topLayer)
            return topLayer;

        if (topLevel.FindDescendantOfType<VisualLayerManager>() is { } layerManager)
        {
            return (layerManager.Child is { } child ? OverlayLayer.GetOverlayLayer(child) : null)
                ?? OverlayLayer.GetOverlayLayer(layerManager);
        }

        return null;
    }

    internal static bool IsMotionEnabled(TopLevel? topLevel = null) =>
        topLevel is not null
            ? ArcMotion.GetEffectiveLevel(topLevel) == ArcMotionLevel.Full
            : IsSystemMotionEnabled();

    internal static bool IsSystemMotionEnabled()
    {
        if (!OperatingSystem.IsWindows())
            return true;

        try
        {
            return !SystemParametersInfo(SpiGetClientAreaAnimation, 0, out var enabled, 0) || enabled != 0;
        }
        catch (Exception)
        {
            return true;
        }
    }

    [DllImport("user32.dll", SetLastError = false)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, out int pvParam, uint fWinIni);
}

/// <summary>Draws the pre-switch window snapshot over the new theme with an expanding circular cutout.</summary>
internal sealed class ThemeTransitionSnapshot : Control
{
    private readonly Bitmap _image;
    private readonly Point _origin;
    private readonly Point _offset;
    private readonly Size _imageSize;
    private readonly RectangleGeometry _bounds = new();
    private readonly EllipseGeometry _disc = new();
    private readonly CombinedGeometry _clip;
    private double _radius;
    private double _reach = double.PositiveInfinity;

    public ThemeTransitionSnapshot(Bitmap image, Point origin, Point offset, Size imageSize)
    {
        _image = image;
        _origin = origin;
        _offset = offset;
        _imageSize = imageSize;
        IsHitTestVisible = true;
        _clip = new CombinedGeometry(GeometryCombineMode.Exclude, _bounds, _disc);
    }

    public void CoverWindow() => Update(0);

    public async Task PlayAsync(TopLevel topLevel, TimeSpan duration, Easing easing)
    {
        var durationMs = duration.TotalMilliseconds;
        if (durationMs <= 0)
        {
            Update(1);
            return;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var startTick = Stopwatch.GetTimestamp();
        var completed = false;
        using var safetyCts = new CancellationTokenSource();

        void Complete()
        {
            if (completed)
                return;

            completed = true;
            DetachedFromVisualTree -= OnDetached;
            Update(1);
            tcs.TrySetResult();
        }

        void OnDetached(object? sender, VisualTreeAttachmentEventArgs e) => Complete();

        void OnFrame(TimeSpan _)
        {
            if (completed)
                return;

            var elapsedMs = Stopwatch.GetElapsedTime(startTick).TotalMilliseconds;
            var t = Math.Clamp(elapsedMs / durationMs, 0, 1);
            if (t >= 1)
            {
                Complete();
                return;
            }

            Update(Math.Clamp(easing.Ease(t), 0, 1));
            topLevel.RequestAnimationFrame(OnFrame);
        }

        DetachedFromVisualTree += OnDetached;
        Update(0);
        topLevel.RequestAnimationFrame(OnFrame);

        // Guard against OS/compositor suspending frame ticks (e.g., window minimized or locked session).
        _ = CompleteAfterSafetyTimeoutAsync(duration + TimeSpan.FromMilliseconds(500), safetyCts.Token, Complete);
        try
        {
            await tcs.Task;
        }
        finally
        {
            safetyCts.Cancel();
        }
    }

    private static async Task CompleteAfterSafetyTimeoutAsync(TimeSpan timeout, CancellationToken ct, Action complete)
    {
        try
        {
            await Task.Delay(timeout, ct);
            await Dispatcher.UIThread.InvokeAsync(complete);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Update(double progress)
    {
        var w = Bounds.Width > 0 ? Bounds.Width : Width;
        var h = Bounds.Height > 0 ? Bounds.Height : Height;
        _bounds.Rect = new Rect(0, 0, w, h);

        _reach = Math.Max(
            Math.Max(Distance(_origin, new Point(0, 0)), Distance(_origin, new Point(w, 0))),
            Math.Max(Distance(_origin, new Point(0, h)), Distance(_origin, new Point(w, h))));
        _radius = _reach * progress;

        _disc.Center = _origin;
        _disc.RadiusX = _radius;
        _disc.RadiusY = _radius;
        _clip.Geometry2 = null;
        _clip.Geometry2 = _disc;
        InvalidateVisual();
    }

    private static double Distance(Point a, Point b) =>
        Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>
    /// <see cref="DrawingContext.DrawImage(IImage, Rect, Rect)"/> reads the source rectangle in pixels
    /// while <see cref="Bitmap.Size"/> is in DIPs; using <see cref="Bitmap.PixelSize"/> keeps 1:1 framing on HiDPI.
    /// </summary>
    internal static Rect SourceRect(Bitmap image) => new(0, 0, image.PixelSize.Width, image.PixelSize.Height);

    public override void Render(DrawingContext context)
    {
        if (_radius >= _reach)
            return;

        var dest = new Rect(-_offset.X, -_offset.Y, _imageSize.Width, _imageSize.Height);
        var source = SourceRect(_image);
        if (_radius <= 0.01)
        {
            context.DrawImage(_image, source, dest);
            return;
        }

        using (context.PushGeometryClip(_clip))
        {
            context.DrawImage(_image, source, dest);
        }
    }
}
