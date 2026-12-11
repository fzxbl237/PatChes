using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace PatChes.Controls.DataGrid;

/// <summary>
/// Panel that arranges DataGridColumnHeader children by column widths.
/// Returns total column width from MeasureOverride (matching RowsCanvas behavior).
/// ProDataGrid pattern: measure each header at its column width, report total.
/// </summary>
public class DataGridColumnHeadersPresenter : Panel
{
    public DataGrid? OwningGrid { get; set; }
    internal double HorizontalOffset { get; set; }

    private DataGridFrozenEdgeOverlay? _frozenEdgeOverlay;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (OwningGrid == null || OwningGrid.Columns.Count == 0)
            return new Size(0, 0);

        double totalWidth = OwningGrid.RowDragHandleOffset;
        double maxHeight = 0;
        for (int i = 0; i < Children.Count; i++)
        {
            var child = Children[i];
            if (child is DataGridColumnHeader header && header.OwningColumn != null)
            {
                double w = header.OwningColumn.GetEffectiveWidth();
                header.Measure(new Size(w, double.PositiveInfinity));
                totalWidth += w;
                maxHeight = Math.Max(maxHeight, header.DesiredSize.Height);
            }
            else if (child is Border slot)
            {
                slot.Measure(new Size(OwningGrid.RowDragHandleOffset, double.PositiveInfinity));
                maxHeight = Math.Max(maxHeight, slot.DesiredSize.Height);
            }
        }
        maxHeight = Math.Max(maxHeight, OwningGrid.ColumnHeaderHeight);
        return new Size(totalWidth, maxHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (OwningGrid == null)
            return base.ArrangeOverride(finalSize);

        double height = finalSize.Height;
        var columns = OwningGrid.Columns;
        int leftFrozen = Math.Min(OwningGrid.LeftFrozenColumnCount, columns.Count);
        int rightFrozen = Math.Min(OwningGrid.RightFrozenColumnCount, columns.Count - leftFrozen);
        int totalCount = columns.Count;
        double hOff = OwningGrid.HorizontalOffset;

        double leftFrozenW = 0;
        for (int i = 0; i < leftFrozen; i++)
            leftFrozenW += columns[i].GetEffectiveWidth();

        double scrollableW = 0;
        for (int i = leftFrozen; i < totalCount - rightFrozen; i++)
            scrollableW += columns[i].GetEffectiveWidth();

        double rightFrozenW = 0;
        for (int i = totalCount - rightFrozen; i < totalCount; i++)
            rightFrozenW += columns[i].GetEffectiveWidth();

        var headerBackground = OwningGrid.HeaderBackground ?? ThemeBrushes.Header;
        bool hasFrozen = leftFrozen > 0 || rightFrozen > 0;

        double scrollableEnd = leftFrozenW + scrollableW - hOff;
        double rightFrozenMaxX = Math.Max(0, finalSize.Width - rightFrozenW - OwningGrid.RowDragHandleOffset);
        scrollableEnd = Math.Min(scrollableEnd, rightFrozenMaxX);

        double layoutScale = LayoutHelper.GetLayoutScale(this);
        foreach (var child in Children)
        {
            if (child is Border slot)
            {
                double slotLeft = leftFrozen > 0 ? 0 : -hOff;
                slot.IsVisible = slotLeft + OwningGrid.RowDragHandleOffset > 0;
                slot.Arrange(new Rect(slotLeft, 0, OwningGrid.RowDragHandleOffset, height));
                continue;
            }

            if (child is DataGridColumnHeader header && header.OwningColumn != null)
            {
                int colIdx = columns.IndexOf(header.OwningColumn);
                double w = header.OwningColumn.GetEffectiveWidth();
                bool isFrozen = colIdx < leftFrozen || colIdx >= totalCount - rightFrozen;

                double headerX;
                if (colIdx < leftFrozen)
                {
                    double pos = 0;
                    for (int i = 0; i < colIdx; i++) pos += columns[i].GetEffectiveWidth();
                    headerX = pos;
                }
                else if (colIdx >= totalCount - rightFrozen)
                {
                    double pos = scrollableEnd;
                    for (int i = totalCount - rightFrozen; i < colIdx; i++) pos += columns[i].GetEffectiveWidth();
                    headerX = pos;
                }
                else
                {
                    double pos = leftFrozenW;
                    for (int i = leftFrozen; i < colIdx; i++) pos += columns[i].GetEffectiveWidth();
                    headerX = pos - hOff;
                }

                double rawLeft = headerX + OwningGrid.RowDragHandleOffset;
                double snappedLeft = LayoutHelper.RoundLayoutValue(rawLeft, layoutScale);
                double snappedRight = LayoutHelper.RoundLayoutValue(rawLeft + w, layoutScale);
                header.Arrange(new Rect(snappedLeft, 0, Math.Max(0, snappedRight - snappedLeft), height));

                header.SetFrozenBackground(!hasFrozen || isFrozen ? headerBackground : Brushes.Transparent);
            }
        }

        EnsureFrozenEdgeOverlay();
        if (_frozenEdgeOverlay != null)
        {
            _frozenEdgeOverlay.Arrange(new Rect(0, 0, finalSize.Width, height));
            _frozenEdgeOverlay.InvalidateVisual();
        }

        return finalSize;
    }

    internal void EnsureFrozenEdgeOverlay()
    {
        _frozenEdgeOverlay ??= new DataGridFrozenEdgeOverlay(() => OwningGrid, isHeader: true);
        if (!Children.Contains(_frozenEdgeOverlay))
            Children.Add(_frozenEdgeOverlay);
    }

    internal void UpdateFrozenShadowVisibility(Size? panelSize = null)
    {
        _frozenEdgeOverlay?.InvalidateVisual();
    }

    internal void OnColumnWidthChanged()
    {
        InvalidateMeasure();
        InvalidateArrange();
    }
}
