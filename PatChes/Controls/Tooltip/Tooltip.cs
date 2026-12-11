// Adapted from TKCode.Arc's Overlays/Tooltip/Tooltip.cs (MIT).
using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;

namespace PatChes.Controls.Arc;

public enum TooltipSide
{
    Top,
    Bottom,
    Left,
    Right
}

/// <summary>
/// A short label on hover or keyboard focus. Attach it to any control with <c>arc:Tooltip.Tip="Copy link"</c>
/// (and optionally <c>arc:Tooltip.Side</c>). The first tooltip waits 250ms and rises 3px from its trigger;
/// while any tooltip is open, and for 300ms after the last one closes, the next opens at once with a fade only.
/// String content that changes while open crossfades and the bubble springs to the new size.
/// The <see cref="Tooltip"/> instance itself is the bubble shown in the popup; callers can also pass a
/// custom-styled <see cref="Tooltip"/> instance directly as <see cref="TipProperty"/> without double-wrapping.
/// </summary>
public class Tooltip : ContentControl
{
    /// <summary>Tooltip content: a string, a custom <see cref="Tooltip"/> surface, or any object.</summary>
    public static readonly AttachedProperty<object?> TipProperty =
        AvaloniaProperty.RegisterAttached<Tooltip, Control, object?>("Tip");

    /// <summary>Side of the trigger the bubble opens on: Top (default), Bottom, Left or Right.</summary>
    public static readonly AttachedProperty<TooltipSide> SideProperty =
        AvaloniaProperty.RegisterAttached<Tooltip, Control, TooltipSide>("Side");

    /// <summary>Gap in DIPs between the trigger and the bubble along the placement side; default 8.</summary>
    public static readonly AttachedProperty<double> MarginToAnchorProperty =
        AvaloniaProperty.RegisterAttached<Tooltip, Control, double>("MarginToAnchor", 8);

    /// <summary>Wait before the first tooltip opens after hover or focus; default 250 ms. Open tooltips skip the wait.</summary>
    public static readonly AttachedProperty<TimeSpan> ShowDelayProperty =
        AvaloniaProperty.RegisterAttached<Tooltip, Control, TimeSpan>("ShowDelay", TimeSpan.FromMilliseconds(250));

    /// <summary>Shows or hides the tooltip on the element at once, without ShowDelay.</summary>
    public static readonly AttachedProperty<bool> IsOpenProperty =
        AvaloniaProperty.RegisterAttached<Tooltip, Control, bool>("IsOpen");

    /// <summary>
    /// Shows the tooltip while the target is disabled, for example to say why a button cannot be used.
    /// </summary>
    public static readonly AttachedProperty<bool> ShowOnDisabledProperty =
        AvaloniaProperty.RegisterAttached<Tooltip, Control, bool>("ShowOnDisabled");

    private static readonly AttachedProperty<TooltipSession?> SessionProperty =
        AvaloniaProperty.RegisterAttached<Tooltip, Control, TooltipSession?>("Session");

    public static object? GetTip(Control element) => element.GetValue(TipProperty);
    public static void SetTip(Control element, object? value) => element.SetValue(TipProperty, value);
    public static TooltipSide GetSide(Control element) => element.GetValue(SideProperty);
    public static void SetSide(Control element, TooltipSide value) => element.SetValue(SideProperty, value);
    public static double GetMarginToAnchor(Control element) => element.GetValue(MarginToAnchorProperty);
    public static void SetMarginToAnchor(Control element, double value) => element.SetValue(MarginToAnchorProperty, value);
    public static TimeSpan GetShowDelay(Control element) => element.GetValue(ShowDelayProperty);
    public static void SetShowDelay(Control element, TimeSpan value) => element.SetValue(ShowDelayProperty, value);
    public static bool GetShowOnDisabled(Control element) => element.GetValue(ShowOnDisabledProperty);
    public static void SetShowOnDisabled(Control element, bool value) => element.SetValue(ShowOnDisabledProperty, value);
    public static bool GetIsOpen(Control element) => element.GetValue(IsOpenProperty);
    public static void SetIsOpen(Control element, bool value) => element.SetValue(IsOpenProperty, value);

    /// <summary>The popup hosting <paramref name="target"/>'s bubble (created on first open).</summary>
    internal static ArcPopup? GetPopup(Control target) => target.GetValue(SessionProperty)?.Popup;

    /// <summary>Schedules hover opening for a tooltip attached lazily from a <c>PointerEntered</c> handler.</summary>
    internal static void ScheduleHover(Control target) => target.GetValue(SessionProperty)?.Schedule();

    private static readonly TimeSpan SkipWindow = TimeSpan.FromMilliseconds(300);
    private static int s_openCount;
    private static bool s_warm;
    private static DispatcherTimer? s_coolTimer;

    static Tooltip()
    {
        TipProperty.Changed.AddClassHandler<Control>(OnTipChanged);
        IsOpenProperty.Changed.AddClassHandler<Control>((c, e) =>
        {
            var session = c.GetValue(SessionProperty);
            if (session is null || session.IsSyncingIsOpen)
            {
                return;
            }
            if (e.GetNewValue<bool>())
            {
                session.Open();
            }
            else
            {
                session.Close();
            }
        });
        ShowOnDisabledProperty.Changed.AddClassHandler<Control>((c, _) => c.GetValue(SessionProperty)?.UpdateDisabledTracking());
        IsHitTestVisibleProperty.OverrideDefaultValue<Tooltip>(false);
        FocusableProperty.OverrideDefaultValue<Tooltip>(false);
    }

    private static bool HasVisibleTip(object? tip) => tip switch
    {
        null => false,
        string text => !string.IsNullOrWhiteSpace(text),
        TextBlock textBlock => !string.IsNullOrWhiteSpace(textBlock.Text),
        Tooltip custom => HasVisibleTip(custom.Content),
        _ => true
    };

    private static void OnTipChanged(Control target, AvaloniaPropertyChangedEventArgs e)
    {
        var session = target.GetValue(SessionProperty);
        if (e.NewValue is null)
        {
            session?.Dispose();
            target.ClearValue(SessionProperty);
            return;
        }
        if (session is null)
        {
            target.SetValue(SessionProperty, new TooltipSession(target));
        }
        else
        {
            if (!HasVisibleTip(e.NewValue))
            {
                session.Close();
            }
            else
            {
                session.UpdateContent();
            }
        }
    }

    private static void MarkOpened()
    {
        s_openCount++;
        s_coolTimer?.Stop();
        s_warm = true;
    }

    private static void MarkClosed()
    {
        s_openCount = Math.Max(0, s_openCount - 1);
        if (s_openCount > 0)
        {
            return;
        }
        s_coolTimer ??= new DispatcherTimer(SkipWindow, DispatcherPriority.Normal, (_, _) =>
        {
            s_coolTimer!.Stop();
            s_warm = false;
        });
        s_coolTimer.Stop();
        s_coolTimer.Start();
    }

    /// <summary>Per-target state: one popup and bubble, created on first open.</summary>
    private sealed class TooltipSession : IDisposable
    {
        private readonly Control _target;
        private ArcPopup? _popup;
        private Tooltip? _bubble;
        private DispatcherTimer? _delay;
        private bool _counted;
        private TopLevel? _trackedTopLevel;
        private bool _disabledHover;

        public ArcPopup? Popup => _popup;
        public bool IsSyncingIsOpen { get; private set; }

        public TooltipSession(Control target)
        {
            _target = target;
            target.PointerEntered += OnPointerEntered;
            target.PointerExited += OnPointerExited;
            target.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            target.GotFocus += OnGotFocus;
            target.LostFocus += OnLostFocus;
            target.DetachedFromVisualTree += OnDetached;
            target.AttachedToVisualTree += OnAttached;
            target.PropertyChanged += OnTargetPropertyChanged;
            UpdateDisabledTracking();
        }

        private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e) => UpdateDisabledTracking();

        private void OnTargetPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == IsEffectivelyEnabledProperty)
            {
                UpdateDisabledTracking();
            }
        }

        public void UpdateDisabledTracking(bool detaching = false)
        {
            var wanted = !detaching && GetShowOnDisabled(_target) && !_target.IsEffectivelyEnabled ? TopLevel.GetTopLevel(_target) : null;
            if (ReferenceEquals(wanted, _trackedTopLevel))
            {
                return;
            }
            if (_trackedTopLevel is not null)
            {
                _trackedTopLevel.RemoveHandler(InputElement.PointerMovedEvent, OnTopLevelPointerMoved);
                _trackedTopLevel.PointerExited -= OnTopLevelPointerExited;
            }
            _trackedTopLevel = wanted;
            if (_disabledHover)
            {
                _disabledHover = false;
                Close();
            }
            if (wanted is not null)
            {
                wanted.AddHandler(InputElement.PointerMovedEvent, OnTopLevelPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
                wanted.PointerExited += OnTopLevelPointerExited;
            }
        }

        private void OnTopLevelPointerMoved(object? sender, PointerEventArgs e)
        {
            var over = _target.IsEffectivelyVisible && new Rect(_target.Bounds.Size).Contains(e.GetPosition(_target));
            if (over == _disabledHover)
            {
                return;
            }
            _disabledHover = over;
            if (over)
            {
                Schedule();
            }
            else
            {
                Close();
            }
        }

        private void OnTopLevelPointerExited(object? sender, PointerEventArgs e)
        {
            if (_disabledHover)
            {
                _disabledHover = false;
                Close();
            }
        }

        private void OnPointerEntered(object? sender, PointerEventArgs e) => Schedule();
        private void OnPointerExited(object? sender, PointerEventArgs e) => Close();
        private void OnPointerPressed(object? sender, PointerPressedEventArgs e) => Close();

        private void OnGotFocus(object? sender, FocusChangedEventArgs e)
        {
            if (e.NavigationMethod == NavigationMethod.Tab)
            {
                Schedule();
            }
        }

        private void OnLostFocus(object? sender, FocusChangedEventArgs e) => Close();

        private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
        {
            Close(immediate: true);
            UpdateDisabledTracking(detaching: true);
        }

        public void Schedule()
        {
            if (!HasVisibleTip(GetTip(_target)) || !_target.IsEffectivelyEnabled && !_target.IsPointerOver && !_disabledHover)
            {
                return;
            }
            if (s_warm)
            {
                Open();
                return;
            }
            if (_delay is null)
            {
                _delay = new DispatcherTimer(DispatcherPriority.Normal);
                _delay.Tick += OnDelayElapsed;
            }
            _delay.Stop();
            _delay.Interval = GetShowDelay(_target);
            _delay.Start();
        }

        private void OnDelayElapsed(object? sender, EventArgs e)
        {
            _delay?.Stop();
            Open();
        }

        public void Open()
        {
            _delay?.Stop();
            var tip = GetTip(_target);
            if (!HasVisibleTip(tip) || TopLevel.GetTopLevel(_target) is null)
            {
                return;
            }
            EnsurePopup();
            var popup = _popup!;
            var instant = s_warm;
            popup.IsInstant = instant;
            popup.MarginToAnchor = GetMarginToAnchor(_target);
            popup.Placement = GetSide(_target) switch
            {
                TooltipSide.Bottom => PlacementMode.Bottom,
                TooltipSide.Left => PlacementMode.Left,
                TooltipSide.Right => PlacementMode.Right,
                _ => PlacementMode.Top
            };
            UpdateContent();
            if (!_counted)
            {
                _counted = true;
                MarkOpened();
            }
            if (popup.Parent is null)
            {
                ((ISetLogicalParent)popup).SetParent(_target);
            }
            SyncIsOpen(true);
            popup.IsOpen = true;
        }

        public void UpdateContent()
        {
            if (_popup is null)
            {
                return;
            }
            var tip = GetTip(_target);
            if (tip is Tooltip customBubble)
            {
                if (!ReferenceEquals(_popup.Surface, customBubble))
                {
                    _popup.Child = customBubble;
                }
                if (_bubble is not null)
                {
                    _bubble.Content = null;
                }
            }
            else
            {
                _bubble ??= new Tooltip();
                if (!ReferenceEquals(_popup.Surface, _bubble))
                {
                    _popup.Child = _bubble;
                }
                _bubble.Content = tip;
            }
        }

        public void Close(bool immediate = false)
        {
            _delay?.Stop();
            if (_counted)
            {
                _counted = false;
                MarkClosed();
            }
            SyncIsOpen(false);
            if (_popup is { IsOpen: true } popup)
            {
                if (immediate)
                {
                    popup.IsMotionEnabled = false;
                }
                popup.IsOpen = false;
            }
        }

        private void SyncIsOpen(bool value)
        {
            if (GetIsOpen(_target) == value)
            {
                return;
            }
            IsSyncingIsOpen = true;
            try
            {
                _target.SetCurrentValue(IsOpenProperty, value);
            }
            finally
            {
                IsSyncingIsOpen = false;
            }
        }

        private void EnsurePopup()
        {
            if (_popup is not null)
            {
                return;
            }
            _popup = new ArcPopup
            {
                PlacementTarget = _target,
                IsLightDismissEnabled = false,
                EnterOffset = 3,
                EnterScale = 0.97,
                MarginToAnchor = GetMarginToAnchor(_target),
                TakesFocusFromNativeControl = false,
                WindowManagerAddShadowHint = false
            };
            _popup.Closed += (_, _) =>
            {
                if (_popup is { IsOpen: false } closed && closed.Parent is not null)
                {
                    ((ISetLogicalParent)closed).SetParent(null);
                }
                SyncIsOpen(false);
            };
        }

        public void Dispose()
        {
            Close(immediate: true);
            if (_popup is not null)
            {
                _popup.Child = null;
            }
            if (_bubble is not null)
            {
                _bubble.Content = null;
            }
            _target.PointerEntered -= OnPointerEntered;
            _target.PointerExited -= OnPointerExited;
            _target.RemoveHandler(InputElement.PointerPressedEvent, OnPointerPressed);
            _target.GotFocus -= OnGotFocus;
            _target.LostFocus -= OnLostFocus;
            _target.DetachedFromVisualTree -= OnDetached;
            _target.AttachedToVisualTree -= OnAttached;
            _target.PropertyChanged -= OnTargetPropertyChanged;
            UpdateDisabledTracking(detaching: true);
        }
    }
}

/// <summary>
/// Wraps string tooltip content in a wrapping text block limited to the bubble's text width. A control passes through
/// as itself.
/// </summary>
public sealed class TooltipTextTemplate : IDataTemplate
{
    public double MaxTextWidth { get; set; } = 206;

    public Control? Build(object? param) => param as Control ?? new TextBlock
    {
        Text = param as string ?? Convert.ToString(param, CultureInfo.CurrentCulture),
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = MaxTextWidth
    };

    public bool Match(object? data) => data is string or IFormattable or Control;
}
