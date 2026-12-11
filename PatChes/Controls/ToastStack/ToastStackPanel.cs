// Adapted from TKCode.Arc's Messages/ToastStack/ToastStackPanel.cs.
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
using Avalonia;
using Avalonia.Controls;
using Avalonia.Rendering;

namespace PatChes.Controls.Arc;

/// <summary>
/// The viewport and list of a <see cref="ToastStack"/>. It fills the stack's area but only the list (the toasts and
/// the gaps between them) takes pointer input, so clicks around the toasts reach the page.
/// </summary>
internal sealed class ToastStackPanel : Panel, ICustomHitTest
{
    internal const double Peek = 14;
    internal const double Gap = 12;
    internal const double Step = 0.05;

    private readonly List<ToastStackItem> _present = new();
    private readonly List<double> _tops = new();
    private Rect _listRect;

    public ToastStack? Owner { get; set; }

    public IReadOnlyList<ToastStackItem> Present => _present;

    public Rect ListRect => _listRect;

    public double ListHeight { get; private set; }

    public double ListWidth { get; private set; }

    public void AddFront(ToastStackItem item)
    {
        _present.Insert(0, item);
        Children.Add(item);
        InvalidateMeasure();
    }

    public void MarkLeaving(ToastStackItem item)
    {
        _present.Remove(item);
        InvalidateMeasure();
    }

    public void RemoveItem(ToastStackItem item)
    {
        _present.Remove(item);
        Children.Remove(item);
        InvalidateMeasure();
    }

    bool ICustomHitTest.HitTest(Point point) => _listRect.Contains(point);

    internal static bool IsTopPosition(ToastStackPosition position) =>
        position is ToastStackPosition.TopLeft or ToastStackPosition.TopCenter or ToastStackPosition.TopRight;

    private (double Width, double Edge, double Inset, bool Center, bool IsTop, bool IsLeft) Geometry(Size size)
    {
        var owner = Owner;
        var contained = owner?.IsContained ?? false;
        var position = owner?.Position ?? ToastStackPosition.TopCenter;
        var isTop = IsTopPosition(position);
        var isLeft = position is ToastStackPosition.TopLeft or ToastStackPosition.BottomLeft;
        var maxWidth = owner?.MaxListWidth ?? 360;
        var width = double.IsInfinity(size.Width) ? maxWidth : Math.Max(0, Math.Min(maxWidth, size.Width - 32));
        var narrow = !contained && !double.IsInfinity(size.Width) && size.Width < 480;
        var edge = contained || narrow || isTop ? 16 : 24;
        var inset = contained ? 16 : 24;
        var center = narrow || position is ToastStackPosition.TopCenter or ToastStackPosition.BottomCenter;
        return (width, edge, inset, center, isTop, isLeft);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var (width, edge, inset, _, _, _) = Geometry(availableSize);
        ListWidth = width;
        foreach (var child in Children)
        {
            child.Measure(new Size(width, double.PositiveInfinity));
        }
        ListHeight = ComputeListHeight();
        var desiredWidth = double.IsInfinity(availableSize.Width) ? width + 2 * inset : availableSize.Width;
        var desiredHeight = ListHeight + edge;
        return new Size(desiredWidth, double.IsInfinity(availableSize.Height) ? desiredHeight : Math.Max(desiredHeight, 0));
    }

    private bool Expanded => Owner?.IsExpanded ?? false;

    private int VisibleCount => Math.Max(1, Owner?.VisibleToasts ?? 3);

    private static double HeightOf(ToastStackItem item) => item.NaturalHeight;

    private double ComputeListHeight()
    {
        if (_present.Count == 0)
        {
            return 0;
        }
        var visible = VisibleCount;
        _tops.Clear();
        _tops.Add(0);
        for (var i = 0; i < _present.Count; i++)
        {
            _tops.Add(_tops[i] + (i < visible ? HeightOf(_present[i]) + Gap : 0));
        }
        var front = HeightOf(_present[0]);
        return Expanded ? _tops[_present.Count] - Gap : front + Peek * (Math.Min(_present.Count, visible) - 1);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (width, edge, inset, center, isTop, isLeft) = Geometry(finalSize);
        var x = center
            ? (finalSize.Width - width) / 2
            : isLeft ? inset : finalSize.Width - inset - width;
        if (isTop)
        {
            var listTop = edge;
            _listRect = new Rect(x, listTop, width, ListHeight);
            foreach (var child in Children)
            {
                var height = child.DesiredSize.Height;
                child.Arrange(new Rect(x, listTop, width, height));
            }
        }
        else
        {
            var listBottom = finalSize.Height - edge;
            _listRect = new Rect(x, listBottom - ListHeight, width, ListHeight);
            foreach (var child in Children)
            {
                var height = child.DesiredSize.Height;
                child.Arrange(new Rect(x, listBottom - height, width, height));
            }
        }
        ApplyTargets();
        return finalSize;
    }

    public void ApplyTargets()
    {
        if (_present.Count == 0)
        {
            return;
        }
        var expanded = Expanded;
        var visible = VisibleCount;
        var isTop = IsTopPosition(Owner?.Position ?? ToastStackPosition.TopCenter);
        var sign = isTop ? 1.0 : -1.0;
        if (_tops.Count != _present.Count + 1)
        {
            ComputeListHeight();
        }
        var front = HeightOf(_present[0]);
        for (var i = 0; i < _present.Count; i++)
        {
            var item = _present[i];
            var shown = i < visible;
            var depth = Math.Min(i, visible);
            var own = HeightOf(item);
            var target = expanded
                ? new ToastStackTarget(sign * _tops[i], 1, own, shown ? 1 : 0, 1)
                : new ToastStackTarget(sign * Peek * depth, 1 - Step * depth, i == 0 ? own : front, shown ? 1 : 0, i == 0 ? 1 : 0);
            item.ZIndex = (int)Math.Min(int.MaxValue, item.Record.Seq);
            item.ApplyTarget(target, expanded, i == 0, !shown, isTop);
        }
    }
}
