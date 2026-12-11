// Adapted from TKCode.Arc's Tables/ReorderableList.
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
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PatChes.Controls.Arc;

public class ReorderableListEntry
{
    public ReorderableListEntry() { }

    public ReorderableListEntry(string id, string title, string? detail = null)
    {
        Id = id;
        Title = title;
        Detail = detail;
    }

    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Detail { get; set; }
    public override string ToString() => Title;
}

public sealed class ReorderableListReorderedEventArgs(RoutedEvent routedEvent, object? item, int oldIndex, int newIndex)
    : RoutedEventArgs(routedEvent)
{
    public object? Item { get; } = item;
    public int OldIndex { get; } = oldIndex;
    public int NewIndex { get; } = newIndex;
}

/// <summary>Arc's reorderable list: drag by the grip, or use arrows on a focused grip. Space/Enter
/// picks up or drops a row, and Escape cancels a move in progress.</summary>
[TemplatePart(AnnouncerPart, typeof(TextBlock))]
public class ReorderableList : ItemsControl
{
    public const string AnnouncerPart = "PART_Announcer";

    public static readonly StyledProperty<string> LabelProperty =
        AvaloniaProperty.Register<ReorderableList, string>(nameof(Label), "Reorder items");
    public static readonly StyledProperty<bool> MovesItemsProperty =
        AvaloniaProperty.Register<ReorderableList, bool>(nameof(MovesItems), true);
    public static readonly StyledProperty<Func<object, string>?> ItemTitleSelectorProperty =
        AvaloniaProperty.Register<ReorderableList, Func<object, string>?>(nameof(ItemTitleSelector));
    public static readonly RoutedEvent<ReorderableListReorderedEventArgs> ReorderedEvent =
        RoutedEvent.Register<ReorderableList, ReorderableListReorderedEventArgs>(nameof(Reordered), RoutingStrategies.Bubble);

    private sealed class DragSession
    {
        public required ReorderableListItem[] Rows { get; init; }
        public required double[] Tops { get; init; }
        public required double[] Heights { get; init; }
        public required double[] Targets { get; init; }
        public required int[] Order { get; init; }
        public required int From { get; init; }
        public required object? Item { get; init; }
        public required IPointer? Pointer { get; init; }
        public required double StartY { get; init; }
        public required double Gap { get; init; }
        public int Position { get; set; }
        public Point LastPointer { get; set; }
        public double Offset { get; set; }
    }

    public string Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public bool MovesItems { get => GetValue(MovesItemsProperty); set => SetValue(MovesItemsProperty, value); }
    public Func<object, string>? ItemTitleSelector { get => GetValue(ItemTitleSelectorProperty); set => SetValue(ItemTitleSelectorProperty, value); }

    public event EventHandler<ReorderableListReorderedEventArgs>? Reordered
    {
        add => AddHandler(ReorderedEvent, value);
        remove => RemoveHandler(ReorderedEvent, value);
    }

    private readonly ReorderableListAutoScroller _autoScroll;
    private DragSession? _drag;
    private TextBlock? _announcer;
    private bool _refreshPosted;
    private bool _finishing;

    public ReorderableList() => _autoScroll = new ReorderableListAutoScroller(this, () =>
    {
        if (_drag is { Pointer: not null } drag)
            FollowPointer(drag);
    });

    internal bool IsDragging => _drag is not null;

    private string TitleOf(object? item) => item is null ? string.Empty :
        ItemTitleSelector?.Invoke(item) ?? (item is ReorderableListEntry entry
            ? entry.Title
            : Convert.ToString(item, System.Globalization.CultureInfo.CurrentCulture) ?? string.Empty);

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) => new ReorderableListItem(this);
    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey) => NeedsContainer<ReorderableListItem>(item, out recycleKey);

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        base.PrepareContainerForItemOverride(container, item, index);
        if (container is ReorderableListItem row)
        {
            row.ResetMotion();
            if (ItemTemplate is null && row.ContentTemplate is null)
                row.ContentTemplate = ReorderableListEntryTemplate.Instance;
        }
    }

    protected override void ContainerForItemPreparedOverride(Control container, object? item, int index)
    {
        base.ContainerForItemPreparedOverride(container, item, index);
        PostRefresh();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LabelProperty)
            AutomationProperties.SetName(this, Label);
        else if (change.Property == ItemCountProperty)
        {
            if (_drag is not null && !_finishing)
                Finish(commit: false, restoreFocus: false);
            PostRefresh();
        }
        else if (change.Property == ItemTitleSelectorProperty)
            PostRefresh();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ItemsControlAutomationPeer(this);

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _announcer = e.NameScope.Find<TextBlock>(AnnouncerPart);
        AutomationProperties.SetName(this, Label);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Finish(commit: false, restoreFocus: false);
        base.OnDetachedFromVisualTree(e);
    }

    private void PostRefresh()
    {
        if (_refreshPosted)
            return;
        _refreshPosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _refreshPosted = false;
            RefreshPositions();
        }, DispatcherPriority.Loaded);
    }

    internal void RefreshPositions()
    {
        if (_drag is not null)
            return;
        for (var i = 0; i < ItemCount; i++)
            if (ContainerFromIndex(i) is ReorderableListItem row)
                row.SetPosition(TitleOf(Items[i]), i + 1, ItemCount);
    }

    private void Announce(string message)
    {
        if (_announcer is null)
            return;
        _announcer.Text = message;
        AutomationProperties.SetName(_announcer, message);
    }

    /// <summary>Moves an item in the source collection if it is mutable.</summary>
    public void MoveItem(int from, int to)
    {
        if (from < 0 || from >= ItemCount || to < 0 || to >= ItemCount || from == to)
            return;
        MoveInSource(from, to);
        RefreshPositions();
        RaiseMoved(Items[to], from, to);
    }

    private bool MoveInSource(int from, int to)
    {
        if (!MovesItems)
            return false;
        var list = ItemsSource is null ? Items : ItemsSource as IList;
        if (list is null || list.IsReadOnly || list.IsFixedSize)
            return false;
        // A single Move notification keeps the focused row and its grip attached.
        if (list is ObservableCollection<ReorderableListEntry> entries)
        {
            entries.Move(from, to);
            return true;
        }

        var item = list[from];
        list.RemoveAt(from);
        list.Insert(to, item);
        return true;
    }

    private DragSession? Start(ReorderableListItem container, bool keyboard, IPointer? pointer, Point pointerInPanel)
    {
        var index = IndexFromContainer(container);
        var count = ItemCount;
        if (index < 0 || count < 2)
            return null;

        var rows = new ReorderableListItem[count];
        var tops = new double[count];
        var heights = new double[count];
        for (var i = 0; i < count; i++)
        {
            if (ContainerFromIndex(i) is not ReorderableListItem row)
                return null;
            rows[i] = row;
            tops[i] = row.Bounds.Y;
            heights[i] = row.Bounds.Height;
        }

        var order = new int[count];
        for (var i = 0; i < count; i++)
            order[i] = i;
        var drag = new DragSession
        {
            Rows = rows,
            Tops = tops,
            Heights = heights,
            Targets = new double[count],
            Order = order,
            From = index,
            Item = Items[index],
            Pointer = pointer,
            StartY = keyboard ? 0 : pointerInPanel.Y - container.Offset,
            Gap = count > 1 ? Math.Max(0, tops[1] - tops[0] - heights[0]) : 0,
            Position = index,
            Offset = container.Offset
        };
        _ = keyboard;
        container.SetLifted(true);
        container.SetDragging(!keyboard);
        return drag;
    }

    internal bool BeginPointerDrag(ReorderableListItem container, PointerPressedEventArgs e)
    {
        if (_drag is not null || !IsEffectivelyEnabled || ItemsPanelRoot is not { } panel)
            return _drag is not null;
        var drag = Start(container, keyboard: false, e.Pointer, e.GetPosition(panel));
        if (drag is null)
            return false;
        _drag = drag;
        container.Handle?.Focus(NavigationMethod.Pointer);
        e.Pointer.Capture(container.Handle);
        if (TopLevel.GetTopLevel(this) is { } topLevel)
            drag.LastPointer = e.GetPosition(topLevel);
        return true;
    }

    internal void ContinuePointerDrag(PointerEventArgs e)
    {
        if (_drag is not { Pointer: { } pointer } drag || !ReferenceEquals(pointer, e.Pointer) ||
            TopLevel.GetTopLevel(this) is not { } topLevel)
            return;
        drag.LastPointer = e.GetPosition(topLevel);
        FollowPointer(drag);
        _autoScroll.Update(drag.LastPointer);
    }

    internal void EndPointerDrag(IPointer pointer, bool cancel)
    {
        if (_drag is { } drag && ReferenceEquals(drag.Pointer, pointer))
            Finish(commit: !cancel);
    }

    private void FollowPointer(DragSession drag)
    {
        if (ItemsPanelRoot is not { } panel || TopLevel.GetTopLevel(this) is not { } topLevel ||
            topLevel.TranslatePoint(drag.LastPointer, panel) is not { } point)
            return;

        var from = drag.From;
        var offset = point.Y - drag.StartY;
        var last = drag.Tops.Length - 1;
        offset = Math.Clamp(offset, drag.Tops[0] - drag.Tops[from] - 24,
            drag.Tops[last] + drag.Heights[last] - drag.Tops[from] - drag.Heights[from] + 24);
        drag.Offset = offset;
        drag.Rows[from].SetOffset(offset);
        Reorder(drag);
    }

    private static double SlotTop(DragSession drag, int position)
    {
        var top = drag.Tops[0];
        for (var p = 0; p < position; p++)
            top += drag.Heights[drag.Order[p]] + drag.Gap;
        return top;
    }

    private void Reorder(DragSession drag)
    {
        var count = drag.Order.Length;
        var top = drag.Tops[drag.From] + drag.Offset;
        var bottom = top + drag.Heights[drag.From];
        var changed = false;
        for (var guard = 0; guard < count; guard++)
        {
            var position = drag.Position;
            if (position < count - 1)
            {
                var next = drag.Order[position + 1];
                var center = SlotTop(drag, position + 1) + drag.Heights[next] / 2;
                if (bottom > center)
                {
                    Swap(drag, position, position + 1);
                    changed = true;
                    continue;
                }
            }
            if (position > 0)
            {
                var previous = drag.Order[position - 1];
                var center = SlotTop(drag, position - 1) + drag.Heights[previous] / 2;
                if (top < center)
                {
                    Swap(drag, position, position - 1);
                    changed = true;
                    continue;
                }
            }
            break;
        }
        if (changed)
            ApplyArrangement(drag);
    }

    private static void Swap(DragSession drag, int a, int b)
    {
        (drag.Order[a], drag.Order[b]) = (drag.Order[b], drag.Order[a]);
        drag.Position = b;
    }

    private void ApplyArrangement(DragSession drag)
    {
        var count = drag.Order.Length;
        for (var position = 0; position < count; position++)
        {
            var index = drag.Order[position];
            var row = drag.Rows[index];
            row.SetPosition(TitleOf(Items[index]), position + 1, count);
            if (index != drag.From)
            {
                var target = SlotTop(drag, position) - drag.Tops[index];
                drag.Targets[index] = target;
                row.SetOffset(target, animate: true);
            }
        }
    }

    private void Finish(bool commit, bool restoreFocus = true)
    {
        if (_drag is not { } drag || _finishing)
            return;
        _finishing = true;
        try
        {
            _drag = null;
            _autoScroll.Stop();
            if (drag.Pointer is { } pointer && ReferenceEquals(pointer.Captured, drag.Rows[drag.From].Handle))
                pointer.Capture(null);
            drag.Rows[drag.From].SetDragging(false);

            var from = drag.From;
            var to = commit ? drag.Position : from;
            var gripHadFocus = restoreFocus && drag.Rows[from].Handle?.IsFocused == true;
            var moved = to != from && MoveInSource(from, to);
            foreach (var row in drag.Rows)
                row.SetOffset(0, animate: true);
            drag.Rows[from].SetLifted(false);
            RefreshPositions();

            if (moved)
            {
                if (gripHadFocus)
                    FocusMovedGrip(to, drag.Pointer is null ? NavigationMethod.Directional : NavigationMethod.Pointer);
                Announce($"{TitleOf(drag.Item)} moved to position {to + 1} of {ItemCount}.");
                RaiseMoved(drag.Item, from, to);
            }
            else if (drag.Pointer is null)
                Announce(commit ? $"{TitleOf(drag.Item)} dropped at position {from + 1} of {ItemCount}." :
                    $"Reorder cancelled. {TitleOf(drag.Item)} returned to position {from + 1} of {ItemCount}.");
        }
        finally
        {
            _finishing = false;
        }
    }

    private void FocusMovedGrip(int index, NavigationMethod method)
    {
        // The move can recreate the row; realize its template before looking up the grip.
        UpdateLayout();
        if (ContainerFromIndex(index) is ReorderableListItem row)
            row.Handle?.Focus(method);
    }

    private void RaiseMoved(object? item, int from, int to) =>
        RaiseEvent(new ReorderableListReorderedEventArgs(ReorderedEvent, item, from, to));

    internal bool HandleKey(ReorderableListItem container, Key key)
    {
        if (_drag is { } drag)
        {
            if (!ReferenceEquals(drag.Rows[drag.From], container))
                return key == Key.Escape;
            if (key == Key.Escape)
            {
                Finish(commit: false);
                return true;
            }
            if (key is Key.Space or Key.Enter)
            {
                Finish(commit: true);
                return true;
            }
            var position = key switch
            {
                Key.Up => drag.Position - 1,
                Key.Down => drag.Position + 1,
                Key.Home => 0,
                Key.End => drag.Order.Length - 1,
                _ => -1
            };
            if (position < 0)
                return false;
            position = Math.Clamp(position, 0, drag.Order.Length - 1);
            if (position == drag.Position)
                return true;
            var step = position > drag.Position ? 1 : -1;
            while (drag.Position != position)
                Swap(drag, drag.Position, drag.Position + step);
            ApplyArrangement(drag);
            drag.Offset = SlotTop(drag, drag.Position) - drag.Tops[drag.From];
            drag.Rows[drag.From].SetOffset(drag.Offset);
            Announce($"{TitleOf(drag.Item)}, position {drag.Position + 1} of {drag.Order.Length}.");
            return true;
        }

        var index = IndexFromContainer(container);
        if (index < 0)
            return false;
        if (key is Key.Up or Key.Down)
        {
            var target = index + (key == Key.Up ? -1 : 1);
            if (target >= 0 && target < ItemCount && MoveInSource(index, target))
            {
                RefreshPositions();
                FocusMovedGrip(target, NavigationMethod.Directional);
                Announce($"{TitleOf(Items[target])} moved to position {target + 1} of {ItemCount}.");
                RaiseMoved(Items[target], index, target);
            }
            return true;
        }
        if (key is Key.Space or Key.Enter && ItemsPanelRoot is { } panel)
        {
            var dragState = Start(container, keyboard: true, null, default);
            if (dragState is not null)
            {
                _drag = dragState;
                Announce($"Picked up {TitleOf(dragState.Item)}. Position {index + 1} of {ItemCount}. Use arrow keys to move, Space to drop, Escape to cancel.");
            }
            return true;
        }
        return false;
    }

    internal void OnHandleLostFocus(ReorderableListItem container)
    {
        if (_drag is { Pointer: null } drag && ReferenceEquals(drag.Rows[drag.From], container) && !_finishing)
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_drag, drag) && container.Handle?.IsFocused != true)
                    Finish(commit: false, restoreFocus: false);
            });
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape && _drag is not null)
        {
            Finish(commit: false);
            e.Handled = true;
        }
    }
}

internal sealed class ReorderableListAutoScroller(Control owner, Action scrolled)
{
    private const double Zone = 48;
    private const double MaxSpeed = 900;
    private ScrollViewer? _scroller;
    private TopLevel? _topLevel;
    private Point _pointer;
    private bool _armed;
    private bool _requested;
    private TimeSpan? _last;

    public void Update(Point pointerInTopLevel)
    {
        _pointer = pointerInTopLevel;
        if (!_armed)
        {
            _armed = true;
            _topLevel = TopLevel.GetTopLevel(owner);
            _scroller = owner.FindAncestorOfType<ScrollViewer>();
            _last = null;
        }
        Request();
    }

    public void Stop()
    {
        _armed = false;
        _scroller = null;
    }

    private void Request()
    {
        if (_requested || !_armed || _topLevel is null || _scroller is null || Speed() == 0)
            return;
        _requested = true;
        _topLevel.RequestAnimationFrame(OnFrame);
    }

    private double Speed()
    {
        if (_scroller is null || _topLevel is null || _scroller.TranslatePoint(default, _topLevel) is not { } origin)
            return 0;
        var top = origin.Y;
        var bottom = origin.Y + _scroller.Bounds.Height;
        var offset = _scroller.Offset.Y;
        var max = Math.Max(0, _scroller.Extent.Height - _scroller.Viewport.Height);
        if (_pointer.Y < top + Zone && offset > 0)
        {
            var depth = Math.Clamp((top + Zone - _pointer.Y) / Zone, 0, 1);
            return -MaxSpeed * depth * depth;
        }
        if (_pointer.Y > bottom - Zone && offset < max)
        {
            var depth = Math.Clamp((_pointer.Y - (bottom - Zone)) / Zone, 0, 1);
            return MaxSpeed * depth * depth;
        }
        return 0;
    }

    private void OnFrame(TimeSpan time)
    {
        _requested = false;
        if (!_armed || _scroller is null)
            return;
        var dt = _last is { } last ? Math.Clamp((time - last).TotalSeconds, 0, 0.05) : 1.0 / 60;
        _last = time;
        var speed = Speed();
        if (speed == 0)
        {
            _last = null;
            return;
        }
        var max = Math.Max(0, _scroller.Extent.Height - _scroller.Viewport.Height);
        var next = Math.Clamp(_scroller.Offset.Y + speed * dt, 0, max);
        _scroller.Offset = new Vector(_scroller.Offset.X, next);
        scrolled();
        Request();
    }
}

