using System;
using Avalonia;
using Avalonia.Controls;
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

    private Border? _leftFrozenShadow;
    private Border? _rightFrozenShadow;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (OwningGrid == null || OwningGrid.Columns.Count == 0)
            return new Size(0, 0);

        double totalWidth = OwningGrid.RowDragHandleOffset;
        double maxHeight = 0;
        foreach (var child in Children)
        {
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
        int rightFrozen = Math.Min(OwningGrid.RightFrozenColumnCount, columns.Count);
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

        double totalW = leftFrozenW + scrollableW + rightFrozenW;

        IBrush frozenHeaderBg = new SolidColorBrush(OwningGrid.HeaderBackground is SolidColorBrush hb ? hb.Color : Color.Parse("#F0F0F0"));
        bool hasFrozen = leftFrozen > 0 || rightFrozen > 0;

        double scrollableEnd = leftFrozenW + scrollableW - hOff;
        double rightFrozenMaxX = finalSize.Width - rightFrozenW;
        if (rightFrozenMaxX < 0) rightFrozenMaxX = 0;
        scrollableEnd = Math.Min(scrollableEnd, rightFrozenMaxX);

        foreach (var child in Children)
        {
            if (child is Border slot)
            {
                slot.Arrange(new Rect(0, 0, OwningGrid.RowDragHandleOffset, height));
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

                header.Arrange(new Rect(headerX + OwningGrid.RowDragHandleOffset, 0, w, height));

                if (hasFrozen)
                {
                    header.SetFrozenBackground(isFrozen ? frozenHeaderBg : Brushes.Transparent);
                }
            }
        }

        // 表头行也要有和行区域一致的冻结列阴影（表头没有行拖拽把手，所以不带 RowDragHandleOffset）。
        EnsureFrozenShadows();
        UpdateFrozenShadowVisibility(new Size(finalSize.Width, height), leftFrozenW, rightFrozenW, scrollableEnd, totalW);

        return finalSize;
    }

    private void EnsureFrozenShadows()
    {
        if (_leftFrozenShadow != null) return;
        _leftFrozenShadow = new Border
        {
            IsVisible = false,
            Background = new SolidColorBrush(Colors.Transparent),
            BoxShadow = new BoxShadows(new BoxShadow
            {
                OffsetX = 3,
                Blur = 6,
                Color = Color.Parse("#18000000"),
            }),
            IsHitTestVisible = false,
            ZIndex = 5,
        };
        _rightFrozenShadow = new Border
        {
            IsVisible = false,
            Background = new SolidColorBrush(Colors.Transparent),
            BoxShadow = new BoxShadows(new BoxShadow
            {
                OffsetX = -3,
                Blur = 6,
                Color = Color.Parse("#18000000"),
            }),
            IsHitTestVisible = false,
            ZIndex = 5,
        };
        Children.Add(_leftFrozenShadow);
        Children.Add(_rightFrozenShadow);
    }

    /// <summary>
    /// 按当前 HorizontalOffset 重新判定表头行冻结列阴影的可见性与位置。
    /// 与 DataGridScrollPanel.UpdateFrozenShadowVisibility 同一套判定，供 DataGrid 在偏移变化时直接调用，
    /// 避免只依赖 Arrange 的副作用（偏移只差零点几个像素时阴影会停在旧状态）。
    /// </summary>
    internal void UpdateFrozenShadowVisibility(Size? panelSize = null)
    {
        if (OwningGrid == null)
            return;

        var columns = OwningGrid.Columns;
        int leftFrozen = Math.Min(OwningGrid.LeftFrozenColumnCount, columns.Count);
        int rightFrozen = Math.Min(OwningGrid.RightFrozenColumnCount, columns.Count);
        int totalCount = columns.Count;

        double leftFrozenW = 0;
        for (int i = 0; i < leftFrozen; i++)
            leftFrozenW += columns[i].GetEffectiveWidth();

        double rightFrozenW = 0;
        for (int i = totalCount - rightFrozen; i < totalCount; i++)
            rightFrozenW += columns[i].GetEffectiveWidth();

        double totalW = 0;
        for (int i = 0; i < totalCount; i++)
            totalW += columns[i].GetEffectiveWidth();

        double panelW = panelSize?.Width ?? (Bounds.Width > 0 ? Bounds.Width : OwningGrid.Bounds.Width);
        double panelH = panelSize?.Height ?? Bounds.Height;
        double scrollableW = totalW - leftFrozenW - rightFrozenW;
        double scrollableVisible = panelW - leftFrozenW - rightFrozenW;
        if (scrollableVisible < 0) scrollableVisible = 0;
        double maxHOff = Math.Max(0, scrollableW - scrollableVisible);
        double hOff = Math.Clamp(OwningGrid.HorizontalOffset, 0, maxHOff);

        double scrollableEnd = leftFrozenW + scrollableW - hOff;
        double rightFrozenMaxX = Math.Max(0, panelW - rightFrozenW);
        scrollableEnd = Math.Min(scrollableEnd, rightFrozenMaxX);

        UpdateFrozenShadowVisibility(new Size(panelW, panelH), leftFrozenW, rightFrozenW, scrollableEnd, totalW);
    }

    private void UpdateFrozenShadowVisibility(Size panelSize, double leftFrozenW, double rightFrozenW, double scrollableEnd, double totalW)
    {
        if (OwningGrid == null)
            return;

        int leftFrozen = Math.Min(OwningGrid.LeftFrozenColumnCount, OwningGrid.Columns.Count);
        int rightFrozen = Math.Min(OwningGrid.RightFrozenColumnCount, OwningGrid.Columns.Count);

        double scrollableW = totalW - leftFrozenW - rightFrozenW;
        double scrollableVisible = panelSize.Width - leftFrozenW - rightFrozenW;
        if (scrollableVisible < 0) scrollableVisible = 0;
        double maxHOff = Math.Max(0, scrollableW - scrollableVisible);
        double hOff = Math.Clamp(OwningGrid.HorizontalOffset, 0, maxHOff);

        bool hasLeftShadow = leftFrozen > 0 && scrollableW > scrollableVisible && hOff > 0.5;
        bool hasRightShadow = rightFrozen > 0 && scrollableW > scrollableVisible && hOff < maxHOff - 0.5;

        if (_leftFrozenShadow != null)
        {
            _leftFrozenShadow.IsVisible = hasLeftShadow;
            if (hasLeftShadow)
                _leftFrozenShadow.Arrange(new Rect(leftFrozenW - 6, 0, 6, panelSize.Height));
        }
        if (_rightFrozenShadow != null)
        {
            _rightFrozenShadow.IsVisible = hasRightShadow;
            if (hasRightShadow)
                _rightFrozenShadow.Arrange(new Rect(scrollableEnd - 1, 0, 6, panelSize.Height));
        }
    }

    internal void OnColumnWidthChanged()
    {
        InvalidateMeasure();
        InvalidateArrange();
    }
}
