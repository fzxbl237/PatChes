using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using PatChes.Controls.Arc;

namespace PatChes.Controls.DataGrid;

/// <summary>
/// Self-drawn selection outline, active cell focus ring, and clipboard/history feedback wash layer.
/// Reads precomputed column geometry directly from <see cref="DataGrid.CurrentLayout"/> with zero per-frame allocations.
/// </summary>
internal sealed class DataGridSelectionOverlay : Control
{
    private readonly DataGrid _grid;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private HashSet<DataGridCellPosition> _flash = new();
    private double _flashStart = -1000;
    private bool _selectionBoundsDirty = true;
    private (int Top, int Bottom, int Left, int Right)? _rectangularSelection;
    private static readonly Pen SelectionPen = new(Brushes.Black, 1);
    private static readonly Pen ActivePen = new(Brushes.Black, 2);

    private const double FlashFadeInMilliseconds = 120;
    internal const double FlashDurationMilliseconds = 900;
    internal static readonly IBrush WashFill = new ImmutableSolidColorBrush(Color.Parse("#663A3A3A"));
    private static readonly SplineEasing WashEasing = new(0, 0, 0.58, 1);

    internal static double GetFlashWash(double elapsed) => elapsed < FlashFadeInMilliseconds
        ? WashEasing.Ease(Math.Clamp(elapsed / FlashFadeInMilliseconds, 0, 1))
        : 1 - WashEasing.Ease(Math.Clamp(
            (elapsed - FlashFadeInMilliseconds) / (FlashDurationMilliseconds - FlashFadeInMilliseconds), 0, 1));

    public DataGridSelectionOverlay(DataGrid grid)
    {
        _grid = grid;
        ClipToBounds = true;
        IsHitTestVisible = false;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) =>
        {
            InvalidateVisual();
            var flashExpired = _clock.Elapsed.TotalMilliseconds - _flashStart >= FlashDurationMilliseconds;
            if (flashExpired)
            {
                _flash.Clear();
                _timer.Stop();
            }
        };
    }

    internal bool HasVisualOverlay =>
        _flash.Count > 0 || _grid.SelectedCells.Count > 0 || _grid.GetActiveOutlinePosition() is not null;

    public void SelectionChanged()
    {
        _selectionBoundsDirty = true;
        InvalidateVisual();
    }

    public void Flash(HashSet<DataGridCellPosition> cells)
    {
        if (ArcMotion.GetEffectiveLevel(_grid) == ArcMotionLevel.Off)
            return;

        _flash = cells;
        _flashStart = _clock.Elapsed.TotalMilliseconds;
        if (TopLevel.GetTopLevel(this) != null)
            _timer.Start();
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        _flash.Clear();
        base.OnDetachedFromVisualTree(e);
    }

    internal void Reset()
    {
        _timer.Stop();
        _flash.Clear();
        SelectionChanged();
    }

    public override void Render(DrawingContext context)
    {
        var now = _clock.Elapsed.TotalMilliseconds;
        if (now - _flashStart >= FlashDurationMilliseconds)
            _flash.Clear();

        var cellMode = _grid.SelectionUnit == DataGridSelectionUnit.Cell;
        var selected = _grid.SelectedCells;
        var editing = _grid.IsEditing;
        var active = _grid.GetActiveOutlinePosition();
        if (active is null && (!cellMode || selected.Count == 0) && _flash.Count == 0)
            return;

        var layout = _grid.CurrentLayout;
        var itemCount = _grid.GetItemCount();
        var rowHeight = _grid.RowHeight;
        if (layout.ColumnCount == 0 || itemCount <= 0 || rowHeight <= 0 || Bounds.Height <= 0 || Bounds.Width <= 0)
            return;

        var hOff = _grid.HorizontalOffset;
        var vOff = _grid.VerticalOffset;
        var firstVisibleRow = Math.Max(0, (int)Math.Floor(vOff / rowHeight));
        var lastVisibleRow = Math.Min(itemCount - 1, (int)Math.Ceiling((vOff + Bounds.Height) / rowHeight) - 1);
        if (firstVisibleRow > lastVisibleRow)
            return;

        var leftEdge = Math.Clamp(layout.LeftPinEdge, 0d, Bounds.Width);
        var rightEdge = layout.RightFrozenCount > 0
            ? Math.Clamp(layout.GetRightPinEdge(hOff), leftEdge, Bounds.Width)
            : Bounds.Width;

        var clipLeft = new Rect(0, 0, leftEdge, Bounds.Height);
        var clipScroll = new Rect(leftEdge, 0, Math.Max(0, rightEdge - leftEdge), Bounds.Height);
        var clipRight = new Rect(rightEdge, 0, Math.Max(0, Bounds.Width - rightEdge), Bounds.Height);

        Rect GetClip(byte region) => region switch
        {
            DataGridRegion.LeftPinned => clipLeft,
            DataGridRegion.RightPinned => clipRight,
            _ => clipScroll,
        };

        var wash = _flash.Count > 0 ? GetFlashWash(Math.Max(0, now - _flashStart)) : 0d;
        if (wash > 0)
        {
            for (var row = firstVisibleRow; row <= lastVisibleRow; row++)
            {
                var y = row * rowHeight - vOff;
                var runColumn = -1;
                var previousColumn = -1;
                var runX = 0d;
                var runRight = 0d;
                byte runRegion = 0;

                void DrawRun()
                {
                    if (runColumn < 0)
                        return;

                    var clip = GetClip(runRegion);
                    var rect = new Rect(runX, y, runRight - runX, rowHeight);
                    if (rect.Intersects(clip))
                    {
                        using var _ = context.PushClip(clip);
                        using var __ = context.PushOpacity(wash);
                        context.DrawRectangle(WashFill, null, rect);
                    }
                    runColumn = -1;
                }

                for (var col = 0; col < layout.ColumnCount; col++)
                {
                    if (layout.Widths[col] <= 0 || !_flash.Contains(new DataGridCellPosition(row, col)))
                    {
                        DrawRun();
                        previousColumn = -1;
                        continue;
                    }

                    var (colX, colW, colRegion) = layout.GetColumnViewportRect(col, hOff);
                    if (colW <= 0)
                        continue;

                    if (runColumn < 0 || col != previousColumn + 1 || colRegion != runRegion)
                    {
                        DrawRun();
                        runColumn = col;
                        runX = colX;
                        runRegion = colRegion;
                    }

                    runRight = colX + colW;
                    previousColumn = col;
                }

                DrawRun();
            }
        }

        if (cellMode && selected.Count > 0)
        {
            if (_selectionBoundsDirty)
                CacheSelectionBounds(selected);

            if (_rectangularSelection is { } range)
            {
                var top = Math.Max(0, range.Top);
                var bottom = Math.Min(itemCount - 1, range.Bottom);
                if (top <= lastVisibleRow && bottom >= firstVisibleRow && top <= bottom)
                {
                    Rect? leftUnion = null, scrollUnion = null, rightUnion = null;
                    var minCol = Math.Max(0, range.Left);
                    var maxCol = Math.Min(layout.ColumnCount - 1, range.Right);
                    var rectY = top * rowHeight - vOff;
                    var rectH = (bottom - top + 1d) * rowHeight;

                    for (var col = minCol; col <= maxCol; col++)
                    {
                        var (colX, colW, colRegion) = layout.GetColumnViewportRect(col, hOff);
                        if (colW <= 0)
                            continue;
                        var r = new Rect(colX, rectY, colW, rectH);
                        if (colRegion == DataGridRegion.LeftPinned)
                            leftUnion = leftUnion?.Union(r) ?? r;
                        else if (colRegion == DataGridRegion.RightPinned)
                            rightUnion = rightUnion?.Union(r) ?? r;
                        else
                            scrollUnion = scrollUnion?.Union(r) ?? r;
                    }

                    if (leftUnion is { } lu) DrawOutline(lu, clipLeft, SelectionPen);
                    if (scrollUnion is { } su) DrawOutline(su, clipScroll, SelectionPen);
                    if (rightUnion is { } ru) DrawOutline(ru, clipRight, SelectionPen);
                }
            }
            else
            {
                for (var row = firstVisibleRow; row <= lastVisibleRow; row++)
                {
                    var y = row * rowHeight - vOff;
                    for (var col = 0; col < layout.ColumnCount; col++)
                    {
                        if (!selected.Contains(new DataGridCellPosition(row, col)))
                            continue;
                        var (colX, colW, colRegion) = layout.GetColumnViewportRect(col, hOff);
                        if (colW > 0)
                            DrawOutline(new Rect(colX, y, colW, rowHeight), GetClip(colRegion), SelectionPen);
                    }
                }
            }
        }

        if (active is { } pos &&
            pos.RowIndex >= firstVisibleRow && pos.RowIndex <= lastVisibleRow &&
            pos.ColumnIndex >= 0 && pos.ColumnIndex < layout.ColumnCount)
        {
            var (colX, colW, colRegion) = layout.GetColumnViewportRect(pos.ColumnIndex, hOff);
            if (colW > 0)
            {
                var cellRect = new Rect(colX, pos.RowIndex * rowHeight - vOff, colW, rowHeight);
                DrawOutline(cellRect, GetClip(colRegion), editing || cellMode ? ActivePen : SelectionPen);
            }
        }

        void DrawOutline(Rect rect, Rect clip, Pen pen)
        {
            if (rect.Width <= pen.Thickness || rect.Height <= pen.Thickness || !rect.Intersects(clip))
                return;
            using var _ = context.PushClip(clip);
            context.DrawRectangle(null, pen, rect.Deflate(pen.Thickness / 2), 2, 2);
        }
    }

    private void CacheSelectionBounds(IReadOnlyCollection<DataGridCellPosition> selected)
    {
        _selectionBoundsDirty = false;
        int top = int.MaxValue, bottom = int.MinValue, left = int.MaxValue, right = int.MinValue;
        foreach (var position in selected)
        {
            top = Math.Min(top, position.RowIndex);
            bottom = Math.Max(bottom, position.RowIndex);
            left = Math.Min(left, position.ColumnIndex);
            right = Math.Max(right, position.ColumnIndex);
        }
        var rows = (long)bottom - top + 1;
        var columns = (long)right - left + 1;
        _rectangularSelection = rows <= selected.Count && columns <= selected.Count && rows * columns == selected.Count
            ? (top, bottom, left, right)
            : null;
    }
}
