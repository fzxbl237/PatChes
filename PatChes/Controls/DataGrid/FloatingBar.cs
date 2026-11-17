using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PatChes.Controls.DataGrid;

/// <summary>
/// Provides a hover-activated floating action bar for a DataGridColumn.
/// Ported from ProDataGrid's DataGridColumnPopupBar, renamed to FloatingBar.
/// </summary>
public static class FloatingBar
{
    internal static readonly AttachedProperty<bool> IsPopupElementProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsFloatingBarPopup", typeof(FloatingBar));

    public static readonly AttachedProperty<IDataTemplate?> FloatingBarTemplateProperty =
        AvaloniaProperty.RegisterAttached<DataGridColumn, IDataTemplate?>(
            "FloatingBarTemplate",
            typeof(FloatingBar));

    public static IDataTemplate? GetFloatingBarTemplate(AvaloniaObject column)
    {
        return column.GetValue(FloatingBarTemplateProperty);
    }

    public static void SetFloatingBarTemplate(AvaloniaObject column, IDataTemplate? value)
    {
        column.SetValue(FloatingBarTemplateProperty, value);
    }

    internal static bool TryUpdateRow(DataGridColumn column, Control displayElement, object? row)
    {
        if (GetFloatingBarTemplate(column) is null)
            return true;

        return row is not null && displayElement is FloatingBarHost host && host.TryUpdateRow(row);
    }

    public static IDisposable Suspend()
    {
        FloatingBarHost.PushSuspend();
        return new SuspendScope();
    }

    private sealed class SuspendScope : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            FloatingBarHost.PopSuspend();
        }
    }

    internal static bool IsPopupSource(object? source)
    {
        var visual = source as Visual;
        while (visual != null)
        {
            if (visual.GetValue(IsPopupElementProperty) ||
                visual is PopupRoot ||
                visual is OverlayPopupHost)
                return true;
            visual = visual.GetVisualParent();
        }

        return false;
    }

    internal static Control Build(DataGridColumn column, DataGridCell cell, Control cellContent, object row)
    {
        var template = GetFloatingBarTemplate(column);
        if (template is null)
            return cellContent;

        var host = new FloatingBarHost(row, template, cell)
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        host.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = cellContent
        });

        return host;
    }
}

internal sealed class FloatingBarHost : Panel
{
    private const int HideDelayMilliseconds = 250;
    private const int RowOverlapPixels = 6;
    private static FloatingBarHost? s_activeHost;
    private static int s_suspendCount;

    private object _row;
    private readonly IDataTemplate _template;
    private readonly DataGridCell _cell;
    private readonly DispatcherTimer _hideTimer;
    private Popup? _popup;
    private bool _pointerOverHost;
    private bool _pointerOverPopup;
    private bool _suppressReopen;

    public FloatingBarHost(object row, IDataTemplate template, DataGridCell cell)
    {
        _row = row;
        _template = template;
        _cell = cell;
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(HideDelayMilliseconds) };
        _hideTimer.Tick += OnHideTimerTick;
    }

    internal static void PushSuspend()
    {
        s_suspendCount++;
        s_activeHost?.ForceClose();
    }

    internal static void PopSuspend()
    {
        if (s_suspendCount > 0)
            s_suspendCount--;
    }

    internal bool TryUpdateRow(object row)
    {
        if (ReferenceEquals(_row, row))
            return true;

        ForceClose();
        _row = row;
        return true;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _cell.PointerEntered += OnCellPointerEntered;
        _cell.PointerExited += OnCellPointerExited;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _cell.PointerEntered -= OnCellPointerEntered;
        _cell.PointerExited -= OnCellPointerExited;
        ForceClose();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnCellPointerEntered(object? sender, PointerEventArgs e)
    {
        _pointerOverHost = true;
        _hideTimer.Stop();
        if (_suppressReopen || s_suspendCount > 0)
            return;

        OpenPopup();
    }

    private void OnCellPointerExited(object? sender, PointerEventArgs e)
    {
        _pointerOverHost = false;
        _suppressReopen = false;
        Dispatcher.UIThread.Post(ScheduleHide, DispatcherPriority.Input);
    }

    private void OnHideTimerTick(object? sender, EventArgs e)
    {
        _hideTimer.Stop();
        if (!_pointerOverHost && !_pointerOverPopup)
            ClosePopup();
    }

    private void EnsurePopup()
    {
        if (_popup is not null)
            return;

        var content = _template.Build(_row) as Control;
        if (content is null)
            return;

        content.SetValue(FloatingBar.IsPopupElementProperty, true);
        WirePopupPointerHandlers(content);
        content.AddHandler(
            InputElement.PointerReleasedEvent,
            OnPopupContentPointerReleased,
            RoutingStrategies.Bubble,
            handledEventsToo: true);
        _popup = new Popup
        {
            PlacementTarget = this,
            Placement = PlacementMode.Top,
            VerticalOffset = RowOverlapPixels,
            IsLightDismissEnabled = false,
            ShouldUseOverlayLayer = true,
            Child = content
        };
        _popup.SetValue(FloatingBar.IsPopupElementProperty, true);
        WirePopupPointerHandlers(_popup);
        Children.Add(_popup);
    }

    private void OpenPopup()
    {
        if (_suppressReopen || s_suspendCount > 0)
            return;

        EnsurePopup();
        if (_popup is null)
            return;

        if (s_activeHost is not null && !ReferenceEquals(s_activeHost, this))
            s_activeHost.ForceClose();

        s_activeHost = this;
        _popup.IsOpen = true;
    }

    private void ClosePopup()
    {
        if (_popup is not null)
        {
            _popup.IsOpen = false;
            Children.Remove(_popup);
            _popup.Child = null;
            _popup = null;
        }

        if (ReferenceEquals(s_activeHost, this))
            s_activeHost = null;
    }

    private void ForceClose()
    {
        _hideTimer.Stop();
        _pointerOverHost = false;
        _pointerOverPopup = false;
        ClosePopup();
    }

    private void ScheduleHide()
    {
        _hideTimer.Stop();
        if (!_pointerOverHost && !_pointerOverPopup)
            _hideTimer.Start();
    }

    private void WirePopupPointerHandlers(InputElement element)
    {
        element.PointerEntered += OnPopupPointerEntered;
        element.PointerExited += OnPopupPointerExited;
    }

    private void OnPopupPointerEntered(object? sender, PointerEventArgs e)
    {
        _pointerOverPopup = true;
        _hideTimer.Stop();
    }

    private void OnPopupPointerExited(object? sender, PointerEventArgs e)
    {
        _pointerOverPopup = false;
        Dispatcher.UIThread.Post(ScheduleHide, DispatcherPriority.Input);
    }

    private void OnPopupContentPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.None)
            return;

        // Command already executed during bubble. Tear the overlay host down now
        // so it cannot linger above a dialog.
        _suppressReopen = true;
        ForceClose();
    }
}