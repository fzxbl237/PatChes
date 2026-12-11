// Adapted from TKCode.Arc's Messages/ToastStack/ToastStack.cs and ToastHost.cs.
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
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaButton = Avalonia.Controls.Button;

namespace PatChes.Controls.Arc;

/// <summary>
/// Arc toast stack: short, non-blocking notifications stacked at the edge of the window. New toasts rise from
/// the bottom edge, older ones tuck 14px behind and shrink by 5% per step; hovering or focusing the stack fans
/// it out into a list (Alt+T moves focus in). Toasts pause while expanded, dragged or minimized, swipe right to
/// dismiss, and morph in place when updated (<see cref="Update"/>).
/// </summary>
[TemplatePart(ListPart, typeof(ToastStackPanel))]
[TemplatePart(PoliteRegionPart, typeof(MessagesLiveRegion))]
[TemplatePart(AssertiveRegionPart, typeof(MessagesLiveRegion))]
[PseudoClasses(ExpandedPseudoClass)]
public class ToastStack : TemplatedControl, IToastService
{
    public const string ListPart = "PART_List";
    public const string PoliteRegionPart = "PART_PoliteRegion";
    public const string AssertiveRegionPart = "PART_AssertiveRegion";
    public const string ExpandedPseudoClass = ":expanded";

    public static readonly StyledProperty<TimeSpan> DurationProperty =
        AvaloniaProperty.Register<ToastStack, TimeSpan>(nameof(Duration), TimeSpan.FromSeconds(5));

    public static readonly StyledProperty<int> LimitProperty =
        AvaloniaProperty.Register<ToastStack, int>(nameof(Limit), 12);

    public static readonly StyledProperty<ToastStackPosition> PositionProperty =
        AvaloniaProperty.Register<ToastStack, ToastStackPosition>(nameof(Position));

    public static readonly StyledProperty<bool> IsContainedProperty =
        AvaloniaProperty.Register<ToastStack, bool>(nameof(IsContained));

    public static readonly StyledProperty<int> VisibleToastsProperty =
        AvaloniaProperty.Register<ToastStack, int>(nameof(VisibleToasts), 3);

    public static readonly StyledProperty<bool> IsHotkeyEnabledProperty =
        AvaloniaProperty.Register<ToastStack, bool>(nameof(IsHotkeyEnabled), true);

    public static readonly StyledProperty<string> LabelProperty =
        AvaloniaProperty.Register<ToastStack, string>(nameof(Label), "Notifications");

    public static readonly DirectProperty<ToastStack, int> CountProperty =
        AvaloniaProperty.RegisterDirect<ToastStack, int>(nameof(Count), o => o.Count);

    public static readonly DirectProperty<ToastStack, bool> IsExpandedProperty =
        AvaloniaProperty.RegisterDirect<ToastStack, bool>(nameof(IsExpanded), o => o.IsExpanded);

    internal static readonly StyledProperty<double> MaxListWidthProperty =
        AvaloniaProperty.Register<ToastStack, double>(nameof(MaxListWidth), 360);

    public TimeSpan Duration
    {
        get => GetValue(DurationProperty);
        set => SetValue(DurationProperty, value);
    }

    public int Limit
    {
        get => GetValue(LimitProperty);
        set => SetValue(LimitProperty, value);
    }

    public ToastStackPosition Position
    {
        get => GetValue(PositionProperty);
        set => SetValue(PositionProperty, value);
    }

    public bool IsContained
    {
        get => GetValue(IsContainedProperty);
        set => SetValue(IsContainedProperty, value);
    }

    public int VisibleToasts
    {
        get => GetValue(VisibleToastsProperty);
        set => SetValue(VisibleToastsProperty, value);
    }

    public bool IsHotkeyEnabled
    {
        get => GetValue(IsHotkeyEnabledProperty);
        set => SetValue(IsHotkeyEnabledProperty, value);
    }

    public string Label
    {
        get => GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public int Count
    {
        get => _count;
        private set => SetAndRaise(CountProperty, ref _count, value);
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        private set => SetAndRaise(IsExpandedProperty, ref _isExpanded, value);
    }

    internal double MaxListWidth
    {
        get => GetValue(MaxListWidthProperty);
        set => SetValue(MaxListWidthProperty, value);
    }

    public event EventHandler? ToastsChanged;

    private readonly List<ToastStackRecord> _records = new();
    private readonly List<ToastStackItem> _leaving = new();
    private readonly List<ToastStackItem> _pending = new();
    private MessagesLiveRegion? _polite;
    private MessagesLiveRegion? _assertive;
    private ToastStackPanel? _panel;
    private int _count;
    private bool _isExpanded;
    private long _seq;
    private bool _hovered;
    private bool _focused;
    private bool _tapped;
    private bool _dragging;
    private bool _windowHidden;
    private bool _paused;
    private TopLevel? _topLevel;
    private IInputElement? _returnFocus;
    private IDisposable? _windowStateSubscription;

    static ToastStack()
    {
        AffectsMeasure<ToastStack>(PositionProperty, IsContainedProperty, MaxListWidthProperty);
        FocusableProperty.OverrideDefaultValue<ToastStack>(false);
    }

    public ToastStack()
    {
        AddHandler(GotFocusEvent, OnDescendantGotFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(LostFocusEvent, OnDescendantLostFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        UpdateAutomationName();
        AutomationProperties.SetLandmarkType(this, AutomationLandmarkType.Region);
    }

    internal bool IsAutoCreated { get; init; }
    internal ToastStackPanel? Panel => _panel;
    internal MessagesLiveRegion? PoliteRegion => _polite;
    internal MessagesLiveRegion? AssertiveRegion => _assertive;
    internal bool IsPaused => _paused;

    public string Show(ToastOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Id is { } existing && Find(existing) is not null)
        {
            Update(existing, new ToastUpdate
            {
                Kind = options.Kind,
                Title = options.Title,
                Description = options.Description,
                RemoveDescription = options.Description is null,
                Action = options.Action,
                RemoveAction = options.Action is null,
                Duration = options.Duration,
                OnClose = options.OnClose
            });
            return existing;
        }
        _seq++;
        var record = new ToastStackRecord
        {
            Id = options.Id ?? $"toast-{_seq}",
            Kind = options.Kind,
            Title = options.Title,
            Description = options.Description,
            Action = options.Action,
            Duration = options.Duration ?? DurationFor(options.Kind),
            OnClose = options.OnClose,
            Seq = _seq
        };
        _records.Insert(0, record);
        var item = new ToastStackItem(this, record);
        _panel?.AddFront(item);
        item.RestartTimer(record.Duration, _paused);
        if (_panel is null)
        {
            _pending.Add(item);
        }
        while (_records.Count > Math.Max(1, Limit))
        {
            Remove(_records[^1]);
        }
        Announce(record);
        Changed();
        return record.Id;
    }

    public void Update(string id, ToastUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        var record = Find(id);
        if (record is null)
        {
            return;
        }
        if (update.Kind is { } kind)
        {
            record.Kind = kind;
        }
        if (update.Title is { } title)
        {
            record.Title = title;
        }
        if (update.RemoveDescription)
        {
            record.Description = null;
        }
        if (update.Description is { } description)
        {
            record.Description = description;
        }
        if (update.RemoveAction)
        {
            record.Action = null;
        }
        if (update.Action is { } action)
        {
            record.Action = action;
        }
        if (update.OnClose is { } onClose)
        {
            record.OnClose = onClose;
        }
        record.Duration = update.Duration ?? DurationFor(record.Kind);
        record.Version++;
        if (ItemOf(record) is { } item)
        {
            item.ApplyRecord();
            item.RestartTimer(record.Duration, _paused);
        }
        Announce(record);
        Changed();
    }

    public void Dismiss(string? id = null)
    {
        if (id is null)
        {
            foreach (var record in _records.ToArray())
            {
                Remove(record);
            }
            Changed();
            return;
        }
        if (Find(id) is { } found)
        {
            Remove(found);
            Changed();
        }
    }

    internal bool DismissWithCallback(string id, Action? onClose)
    {
        if (Find(id) is not { } found)
        {
            return false;
        }
        if (onClose is not null)
        {
            found.OnClose = onClose;
        }
        Remove(found);
        Changed();
        return true;
    }

    internal bool Contains(string id) => Find(id) is not null;

    private TimeSpan? DurationFor(ToastKind kind) => kind switch
    {
        ToastKind.Loading => null,
        ToastKind.Warning or ToastKind.Error => TimeSpan.FromTicks((long)(Duration.Ticks * 1.6)),
        _ => Duration
    };

    private ToastStackRecord? Find(string id)
    {
        foreach (var record in _records)
        {
            if (record.Id == id)
            {
                return record;
            }
        }
        return null;
    }

    private ToastStackItem? ItemOf(ToastStackRecord record)
    {
        if (_panel is not null)
        {
            foreach (var item in _panel.Present)
            {
                if (item.Record == record)
                {
                    return item;
                }
            }
        }
        foreach (var item in _pending)
        {
            if (item.Record == record)
            {
                return item;
            }
        }
        return null;
    }

    private void Changed()
    {
        Count = _records.Count;
        if (_records.Count == 0)
        {
            _tapped = false;
        }
        UpdateExpanded();
        _panel?.InvalidateMeasure();
        ToastsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Announce(ToastStackRecord record)
    {
        var text = string.IsNullOrEmpty(record.Description)
            ? $"{ToastGlyphs.LabelFor(record.Kind)}: {record.Title}"
            : $"{ToastGlyphs.LabelFor(record.Kind)}: {record.Title}. {record.Description}";
        (record.Kind == ToastKind.Error ? _assertive : _polite)?.Announce(text);
    }

    private void Remove(ToastStackRecord record)
    {
        _records.Remove(record);
        var onClose = record.OnClose;
        record.OnClose = null;
        var item = ItemOf(record);
        if (item is null)
        {
            InvokeCloseCallback(onClose);
            return;
        }
        _pending.Remove(item);
        if (_panel is null)
        {
            item.StopTimer();
            InvokeCloseCallback(onClose);
            return;
        }
        HandOffFocus(item);
        _panel.MarkLeaving(item);
        _leaving.Add(item);
        RemoveWhenGone(item, item.Leave(), onClose);
    }

    private void RemoveWhenGone(ToastStackItem item, Task exit, Action? onClose)
    {
        exit.ThenOnUiThread(() =>
        {
            _leaving.Remove(item);
            _panel?.RemoveItem(item);
            InvokeCloseCallback(onClose);
        });
    }

    private static void InvokeCloseCallback(Action? callback)
    {
        if (callback is null)
        {
            return;
        }
        try
        {
            callback();
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"Toast close callback failed: {exception.Message}");
        }
    }

    internal void RunAction(ToastStackItem item, bool keyboard)
    {
        var record = item.Record;
        if (record.Action is not { } action || Find(record.Id) is null)
        {
            return;
        }
        var version = record.Version;
        action.Invoke(record.Id);
        if (Find(record.Id) is { } after && after.Version == version)
        {
            Dismiss(record.Id);
        }
        else if (keyboard && Find(record.Id) is { Action: null })
        {
            item.CloseButton?.Focus(NavigationMethod.Tab);
        }
    }

    internal void OnItemTimedOut(ToastStackItem item)
    {
        if (item.IsPresent)
        {
            Dismiss(item.Id);
        }
    }

    internal void OnItemDragChanged(bool dragging)
    {
        _dragging = dragging;
        UpdatePaused();
    }

    internal void OnItemTapped()
    {
        _tapped = !_tapped;
        UpdateExpanded();
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (_panel is not null)
        {
            _panel.PointerEntered -= OnListPointerEntered;
            _panel.PointerMoved -= OnListPointerMoved;
            _panel.PointerExited -= OnListPointerExited;
            _panel.Owner = null;
        }
        _panel = e.NameScope.Find<ToastStackPanel>(ListPart);
        _polite = e.NameScope.Find<MessagesLiveRegion>(PoliteRegionPart);
        _assertive = e.NameScope.Find<MessagesLiveRegion>(AssertiveRegionPart);
        if (_assertive is not null)
        {
            AutomationProperties.SetLiveSetting(_assertive, AutomationLiveSetting.Assertive);
        }
        if (_panel is not null)
        {
            _panel.Owner = this;
            _panel.PointerEntered += OnListPointerEntered;
            _panel.PointerMoved += OnListPointerMoved;
            _panel.PointerExited += OnListPointerExited;
            foreach (var item in _pending)
            {
                _panel.AddFront(item);
            }
            _pending.Clear();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null)
        {
            ToastHost.Register(_topLevel, this);
            _topLevel.AddHandler(KeyDownEvent, OnTopLevelKeyDown, RoutingStrategies.Tunnel);
            _topLevel.AddHandler(PointerPressedEvent, OnTopLevelPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            if (_topLevel is Window window)
            {
                _windowStateSubscription = window.GetObservable(Window.WindowStateProperty).Subscribe(new WindowStateObserver(this));
            }
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_topLevel is not null)
        {
            ToastHost.Unregister(_topLevel, this);
            _topLevel.RemoveHandler(KeyDownEvent, OnTopLevelKeyDown);
            _topLevel.RemoveHandler(PointerPressedEvent, OnTopLevelPointerPressed);
        }
        _windowStateSubscription?.Dispose();
        _windowStateSubscription = null;
        _topLevel = null;

        // Clear remaining items silently when the host window closes.
        foreach (var record in _records)
        {
            record.OnClose = null;
        }
        _records.Clear();
        foreach (var item in _pending)
        {
            item.StopTimer();
        }
        _pending.Clear();
        if (_panel is not null)
        {
            foreach (var item in _panel.Present.ToArray())
            {
                item.StopTimer();
                _panel.RemoveItem(item);
            }
            foreach (var item in _leaving.ToArray())
            {
                item.StopTimer();
                _panel.RemoveItem(item);
            }
        }
        _leaving.Clear();
        Count = 0;
        _hovered = false;
        _focused = false;
        _tapped = false;
        _dragging = false;
        UpdateExpanded();
    }

    private sealed class WindowStateObserver(ToastStack owner) : IObserver<WindowState>
    {
        public void OnCompleted() { }
        public void OnError(Exception error) { }

        public void OnNext(WindowState value)
        {
            owner._windowHidden = value == WindowState.Minimized;
            owner.UpdatePaused();
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LabelProperty || change.Property == IsHotkeyEnabledProperty)
        {
            UpdateAutomationName();
        }
        else if (change.Property == VisibleToastsProperty)
        {
            _panel?.InvalidateMeasure();
        }
        else if (change.Property == LimitProperty)
        {
            while (_records.Count > Math.Max(1, Limit))
            {
                Remove(_records[^1]);
            }
            Changed();
        }
    }

    private void UpdateAutomationName()
    {
        AutomationProperties.SetName(this, IsHotkeyEnabled ? $"{Label} (Alt+T)" : Label);
    }

    private void UpdateExpanded()
    {
        var expanded = _records.Count > 0 && (_hovered || _focused || _tapped);
        if (expanded != IsExpanded)
        {
            IsExpanded = expanded;
            PseudoClasses.Set(ExpandedPseudoClass, expanded);
            _panel?.InvalidateMeasure();
        }
        UpdatePaused();
    }

    private void UpdatePaused()
    {
        var paused = IsExpanded || _dragging || _windowHidden;
        if (paused == _paused)
        {
            return;
        }
        _paused = paused;
        if (_panel is null)
        {
            return;
        }
        foreach (var item in _panel.Present.ToArray())
        {
            item.SetPaused(paused);
        }
    }

    private void OnListPointerEntered(object? sender, PointerEventArgs e)
    {
        if (e.Pointer.Type == PointerType.Mouse)
        {
            _hovered = true;
            UpdateExpanded();
        }
    }

    private void OnListPointerMoved(object? sender, PointerEventArgs e)
    {
        if (e.Pointer.Type == PointerType.Mouse && !_hovered)
        {
            _hovered = true;
            UpdateExpanded();
        }
    }

    private void OnListPointerExited(object? sender, PointerEventArgs e)
    {
        if (e.Pointer.Type == PointerType.Mouse)
        {
            _hovered = false;
            UpdateExpanded();
        }
    }

    private void OnTopLevelPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_tapped && e.Source is Visual source && !this.IsVisualAncestorOf(source))
        {
            _tapped = false;
            UpdateExpanded();
        }
    }

    private void OnDescendantGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.OldFocusedElement is not Visual old || !this.IsVisualAncestorOf(old))
        {
            _returnFocus ??= e.OldFocusedElement;
        }
        if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional)
        {
            _focused = true;
            UpdateExpanded();
        }
    }

    private void OnDescendantLostFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.NewFocusedElement is Visual next && this.IsVisualAncestorOf(next))
        {
            return;
        }
        _focused = false;
        _returnFocus = null;
        UpdateExpanded();
    }

    private void OnTopLevelKeyDown(object? sender, KeyEventArgs e)
    {
        if (!IsHotkeyEnabled || e.Key != Key.T || e.KeyModifiers != KeyModifiers.Alt)
        {
            return;
        }
        if (FocusInto())
        {
            e.Handled = true;
        }
    }

    public bool FocusInto()
    {
        var target = FirstButton(_panel?.Present.FirstOrDefault(i => !i.IsInert));
        if (target is null)
        {
            return false;
        }
        var focused = _topLevel?.FocusManager?.GetFocusedElement();
        if (focused is not Visual v || !this.IsVisualAncestorOf(v))
        {
            _returnFocus = focused;
        }
        target.Focus(NavigationMethod.Tab);
        _focused = true;
        UpdateExpanded();
        return true;
    }

    private static AvaloniaButton? FirstButton(ToastStackItem? item)
    {
        if (item is null)
        {
            return null;
        }
        if (item.ActionButton is { IsEffectivelyVisible: true, Focusable: true } action && item.HasAction)
        {
            return action;
        }
        return item.CloseButton;
    }

    private void HandOffFocus(ToastStackItem leaving)
    {
        var focused = _topLevel?.FocusManager?.GetFocusedElement();
        if (focused is not Visual visual || !leaving.IsVisualAncestorOf(visual))
        {
            return;
        }
        var keyboard = visual is StyledElement element && element.Classes.Contains(":focus-visible");
        ToastStackItem? next = null;
        if (_panel is not null)
        {
            var present = _panel.Present;
            var at = -1;
            for (var i = 0; i < present.Count; i++)
            {
                if (present[i] == leaving)
                {
                    at = i;
                }
            }
            for (var i = 0; i < present.Count; i++)
            {
                var candidate = present[i];
                if (candidate == leaving || candidate.IsInert)
                {
                    continue;
                }
                next = candidate;
                if (i > at)
                {
                    break;
                }
            }
        }
        var button = FirstButton(next);
        if (keyboard && button is not null)
        {
            button.Focus(NavigationMethod.Tab);
        }
        else if (keyboard && _returnFocus is Visual back && TopLevel.GetTopLevel(back) is not null)
        {
            _returnFocus.Focus(NavigationMethod.Tab);
        }
        else
        {
            _topLevel?.FocusManager?.Focus(null);
        }
    }
}

/// <summary>
/// Finds the <see cref="ToastStack"/> of a window. A <see cref="ToastStack"/> placed in the window registers
/// itself when attached; otherwise the first request creates one on the window's overlay layer.
/// </summary>
public static class ToastHost
{
    private static readonly ConditionalWeakTable<TopLevel, List<ToastStack>> s_stacks = new();

    public static IToastService GetService(Visual owner) => GetStack(owner);

    public static ToastStack GetStack(Visual owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var topLevel = owner as TopLevel ?? TopLevel.GetTopLevel(owner)
            ?? throw new InvalidOperationException("Toasts need an owner that is attached to a window.");
        if (Find(topLevel) is { } existing)
        {
            return existing;
        }
        var overlay = FindOverlay(owner, topLevel)
            ?? throw new InvalidOperationException("The window has no overlay layer; place a ToastStack in it instead.");
        var stack = CreateStack(overlay, topLevel.ClientSize);
        Register(topLevel, stack);
        return stack;
    }

    public static ToastStack? TryGetStack(Visual owner)
    {
        var topLevel = owner as TopLevel ?? TopLevel.GetTopLevel(owner);
        if (topLevel is null)
        {
            return null;
        }
        if (Find(topLevel) is { } existing)
        {
            return existing;
        }
        var overlay = FindOverlay(owner, topLevel);
        if (overlay is null)
        {
            return null;
        }
        var stack = CreateStack(overlay, topLevel.ClientSize);
        Register(topLevel, stack);
        return stack;
    }

    private static ToastStack CreateStack(Panel overlay, Size fallback)
    {
        var stack = new ToastStack { IsAutoCreated = true, ZIndex = 100000 };
        stack.Width = overlay.Bounds.Width > 0 ? overlay.Bounds.Width : fallback.Width;
        stack.Height = overlay.Bounds.Height > 0 ? overlay.Bounds.Height : fallback.Height;
        overlay.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.BoundsProperty && e.NewValue is Rect bounds)
            {
                stack.Width = bounds.Width;
                stack.Height = bounds.Height;
            }
        };
        overlay.Children.Add(stack);
        return stack;
    }

    private static OverlayLayer? FindOverlay(Visual owner, TopLevel topLevel)
    {
        var overlay = OverlayLayer.GetOverlayLayer(owner) ?? OverlayLayer.GetOverlayLayer(topLevel);
        if (overlay is not null)
        {
            return overlay;
        }
        var manager = owner.FindAncestorOfType<VisualLayerManager>(includeSelf: true)
                      ?? topLevel.GetVisualDescendants().OfType<VisualLayerManager>().FirstOrDefault();
        if (manager is null)
        {
            return null;
        }
        manager.EnableOverlayLayer = true;
        return OverlayLayer.GetOverlayLayer(owner) ?? OverlayLayer.GetOverlayLayer(topLevel);
    }

    public static ToastStack? Find(TopLevel topLevel)
    {
        if (!s_stacks.TryGetValue(topLevel, out var stacks) || stacks.Count == 0)
        {
            return null;
        }
        for (var i = stacks.Count - 1; i >= 0; i--)
        {
            if (!stacks[i].IsAutoCreated)
            {
                return stacks[i];
            }
        }
        return stacks[^1];
    }

    internal static void Register(TopLevel topLevel, ToastStack stack)
    {
        var stacks = s_stacks.GetValue(topLevel, static _ => new List<ToastStack>());
        if (!stacks.Contains(stack))
        {
            stacks.Add(stack);
        }
    }

    internal static void Unregister(TopLevel topLevel, ToastStack stack)
    {
        if (s_stacks.TryGetValue(topLevel, out var stacks))
        {
            stacks.Remove(stack);
        }
    }
}
