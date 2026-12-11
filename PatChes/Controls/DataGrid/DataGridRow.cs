using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace PatChes.Controls.DataGrid;

internal sealed class DataGridRowDragHandle : Border
{
    private readonly DataGridRow _row;
    private bool _isPointerOver;

    internal bool IsPointerOver => _isPointerOver;

    public DataGridRowDragHandle(DataGridRow row)
    {
        _row = row;
        Background = Brushes.Transparent;
        Cursor = new Cursor(StandardCursorType.SizeAll);
        IsHitTestVisible = true;
        ZIndex = 100;
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        _isPointerOver = true;
        _row.InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _isPointerOver = false;
        _row.InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_row.OwningGrid?.TryBeginRowDrag(_row, e) != true)
            return;

        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _row.OwningGrid?.UpdateRowDrag(_row, e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _row.OwningGrid?.CompleteRowDrag(_row, e);
        if (ReferenceEquals(e.Pointer.Captured, this))
            e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _row.OwningGrid?.CancelRowDrag(_row, e.Pointer);
        base.OnPointerCaptureLost(e);
    }
}

public class DataGridRow : Control
{
    public static readonly new StyledProperty<double> HeightProperty =
        AvaloniaProperty.Register<DataGridRow, double>(nameof(Height), 28);
    public static readonly StyledProperty<int> IndexProperty =
        AvaloniaProperty.Register<DataGridRow, int>(nameof(Index));
    public static readonly StyledProperty<bool> IsSelectedProperty =
        AvaloniaProperty.Register<DataGridRow, bool>(nameof(IsSelected));
    public static readonly StyledProperty<bool> IsValidProperty =
        AvaloniaProperty.Register<DataGridRow, bool>(nameof(IsValid), true);
    public static readonly StyledProperty<DataGridValidationSeverity> ValidationSeverityProperty =
        AvaloniaProperty.Register<DataGridRow, DataGridValidationSeverity>(nameof(ValidationSeverity));

    private readonly List<DataGridCell> _cells = new();
    private readonly DataGridRowDragHandle _dragHandle;
    private bool _isPointerOver;
    private bool _isDragging;

    public int Index { get => GetValue(IndexProperty); set => SetValue(IndexProperty, value); }
    internal bool IsPointerOver => _isPointerOver;
    internal bool IsDragging => _isDragging;
    public bool IsSelected { get => GetValue(IsSelectedProperty); set { SetValue(IsSelectedProperty, value); RefreshVisuals(); } }
    public bool IsValid { get => GetValue(IsValidProperty); set => SetValue(IsValidProperty, value); }
    public DataGridValidationSeverity ValidationSeverity { get => GetValue(ValidationSeverityProperty); set => SetValue(ValidationSeverityProperty, value); }
    public new double Height { get => GetValue(HeightProperty); set => SetValue(HeightProperty, value); }
    public IReadOnlyList<DataGridCell> Cells => _cells;
    public DataGrid? OwningGrid { get; internal set; }

    public DataGridRow()
    {
        _dragHandle = new DataGridRowDragHandle(this);
        LogicalChildren.Add(_dragHandle);
        VisualChildren.Add(_dragHandle);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var cell in _cells) cell.EnsureBuilt();
        double w = (OwningGrid?.Columns.Sum(c => c.GetEffectiveWidth()) ?? 0) + (OwningGrid?.RowDragHandleOffset ?? 0);
        return new Size(w, availableSize.Height);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var grid = OwningGrid;
        if (grid?.CanUserReorderRows != true)
            return;

        var leftFrozen = Math.Min(grid.LeftFrozenColumnCount, grid.Columns.Count);
        var dragWidth = grid.RowDragHandleOffset;
        var handleLeft = leftFrozen > 0 ? 0d : -grid.HorizontalOffset;
        if (handleLeft + dragWidth > 0)
        {
            // 拖动手柄区域不属于任何单元格，悬停/选中时要把行底色补到这条竖条上。
            if (IsSelected || _isPointerOver)
            {
                context.DrawRectangle(
                    grid.GetRowSurfaceBrush(IsSelected, _isPointerOver),
                    null,
                    new Rect(handleLeft, 0, dragWidth, Bounds.Height));
            }

            var handleBounds = new Rect(handleLeft + 6, Math.Max(4, (Bounds.Height - 24) / 2), 24, 24);
            if (_dragHandle.IsPointerOver)
                context.DrawRectangle(ThemeBrushes.Subtle, null, handleBounds, 4, 4);

            var handleBrush = _isDragging ? ThemeBrushes.Link : ThemeBrushes.MutedText;
            var centerX = handleLeft + 18d;
            var centerY = Bounds.Height / 2;
            for (var row = -1; row <= 1; row++)
            {
                for (var column = -1; column <= 0; column++)
                    context.DrawEllipse(handleBrush, null, new Point(centerX + column * 5, centerY + row * 5), 1.1, 1.1);
            }
        }

        if (grid.GridLinesVisibility is DataGridGridLinesVisibility.Horizontal or DataGridGridLinesVisibility.Both)
        {
            var hairline = grid.GridLineThickness;
            var y = Math.Max(0, Bounds.Height - hairline * 0.5);
            context.DrawLine(
                new Pen(ThemeBrushes.Divider, hairline),
                new Point(0, y),
                new Point(Bounds.Width, y));
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var grid = OwningGrid;
        if (grid == null) return base.ArrangeOverride(finalSize);

        var columns = grid.Columns;
        int leftFrozen = Math.Min(grid.LeftFrozenColumnCount, columns.Count);
        int rightFrozen = Math.Min(grid.RightFrozenColumnCount, columns.Count);
        int totalCount = columns.Count;
        double hOff = grid.HorizontalOffset;
        double vpW = finalSize.Width;

        double leftFrozenW = 0;
        for (int i = 0; i < leftFrozen; i++)
            leftFrozenW += columns[i].GetEffectiveWidth();

        double scrollableW = 0;
        for (int i = leftFrozen; i < totalCount - rightFrozen; i++)
            scrollableW += columns[i].GetEffectiveWidth();

        double rightFrozenW = 0;
        for (int i = totalCount - rightFrozen; i < totalCount; i++)
            rightFrozenW += columns[i].GetEffectiveWidth();

        double scrollableEnd = leftFrozenW + scrollableW - hOff;
        double rightFrozenMaxX = Math.Max(0, vpW - rightFrozenW - grid.RowDragHandleOffset);
        scrollableEnd = Math.Min(scrollableEnd, rightFrozenMaxX);

        double handleLeft = leftFrozen > 0 ? 0 : -hOff;
        _dragHandle.IsVisible = grid.CanUserReorderRows && handleLeft + grid.RowDragHandleOffset > 0;
        _dragHandle.ZIndex = leftFrozen > 0 ? 100 : 1;
        _dragHandle.Arrange(new Rect(handleLeft, 0, grid.RowDragHandleOffset, finalSize.Height));

        double layoutScale = LayoutHelper.GetLayoutScale(this);
        foreach (var cell in _cells)
        {
            var col = cell.Column;
            if (col == null) continue;
            int colIdx = columns.IndexOf(col);
            double w = col.GetEffectiveWidth();

            double cellX;
            if (colIdx < leftFrozen)
            {
                double pos = 0;
                for (int i = 0; i < colIdx; i++) pos += columns[i].GetEffectiveWidth();
                cellX = pos;
            }
            else if (colIdx >= totalCount - rightFrozen)
            {
                double pos = scrollableEnd;
                for (int i = totalCount - rightFrozen; i < colIdx; i++) pos += columns[i].GetEffectiveWidth();
                cellX = pos;
            }
            else
            {
                double pos = leftFrozenW;
                for (int i = leftFrozen; i < colIdx; i++) pos += columns[i].GetEffectiveWidth();
                cellX = pos - hOff;
            }

            cell.ZIndex = colIdx < leftFrozen || colIdx >= totalCount - rightFrozen ? 2 : 0;
            double rawLeft = cellX + grid.RowDragHandleOffset;
            double snappedLeft = LayoutHelper.RoundLayoutValue(rawLeft, layoutScale);
            double snappedRight = LayoutHelper.RoundLayoutValue(rawLeft + w, layoutScale);
            cell.Arrange(new Rect(snappedLeft, 0, Math.Max(0, snappedRight - snappedLeft), finalSize.Height));
        }

        ClipToBounds = true;
        return finalSize;
    }

    public void UpdateCells()
    {
        var grid = OwningGrid;
        if (grid == null || DataContext == null)
            return;

        var columns = grid.Columns;
        int leftFrozen = Math.Min(grid.LeftFrozenColumnCount, columns.Count);
        int rightFrozen = Math.Min(grid.RightFrozenColumnCount, columns.Count);
        int totalCount = columns.Count;

        var needed = new HashSet<DataGridColumn>();
        for (int ci = 0; ci < columns.Count; ci++)
        {
            if (!columns[ci].IsVisible || !grid.ShouldRealizeColumn(ci))
                continue;
            needed.Add(columns[ci]);
        }

        // During a scrollbar drag the viewport can briefly report an invalid size.
        // Keep the current cells instead of allowing a transient empty set.
        if (needed.Count == 0)
        {
            if (_cells.Count > 0)
                return;
            for (int ci = 0; ci < columns.Count; ci++)
            {
                if (!columns[ci].IsVisible)
                    continue;
                needed.Add(columns[ci]);
            }
        }

        var retained = new HashSet<DataGridColumn>();
        for (int i = _cells.Count - 1; i >= 0; i--)
        {
            var cell = _cells[i];
            if (cell.Column != null && needed.Contains(cell.Column))
            {
                retained.Add(cell.Column);
                if (!ReferenceEquals(cell.DataItem, DataContext))
                {
                    cell.DataItem = DataContext;
                    if (!cell.TryReuseDisplay())
                        cell.ResetDisplay();
                }
                continue;
            }

            if (cell.IsEditing)
                cell.CancelEdit();
            LogicalChildren.Remove(cell);
            VisualChildren.Remove(cell);
            _cells.RemoveAt(i);
        }

        void AddCell(DataGridColumn column, bool frozen)
        {
            if (retained.Contains(column))
                return;
            var cell = new DataGridCell
            {
                Column = column,
                DataItem = DataContext,
                OwningRow = this,
                Width = column.GetEffectiveWidth(),
                ZIndex = frozen ? 2 : 0,
            };
            cell.EnsureBuilt();
            _cells.Add(cell);
            LogicalChildren.Add(cell);
            VisualChildren.Add(cell);
        }

        for (int ci = 0; ci < columns.Count; ci++)
        {
            if (!needed.Contains(columns[ci]))
                continue;
            if (ci >= leftFrozen && ci < totalCount - rightFrozen)
                AddCell(columns[ci], frozen: false);
        }
        for (int ci = 0; ci < columns.Count; ci++)
        {
            if (!needed.Contains(columns[ci]))
                continue;
            if (ci < leftFrozen || ci >= totalCount - rightFrozen)
                AddCell(columns[ci], frozen: true);
        }

        InvalidateMeasure();
        InvalidateArrange();
        RefreshVisuals();
        grid.RestoreRowValidationState(this);
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        _isPointerOver = true;
        _dragHandle.InvalidateVisual();
        RefreshVisuals();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _isPointerOver = false;
        _dragHandle.InvalidateVisual();
        RefreshVisuals();
    }

    internal void SetDragVisualState(bool isDragging)
    {
        _isDragging = isDragging;
        RefreshVisuals();
        InvalidateVisual();
    }

    public void RefreshVisuals()
    {
        InvalidateVisual();
        foreach (var cell in _cells)
        {
            if (cell == null) continue;
            cell.UpdateBg();
        }
    }

    public void RefreshSearchHighlights()
    {
        foreach (var cell in _cells)
            cell.UpdateSearchHighlight();
    }
}

