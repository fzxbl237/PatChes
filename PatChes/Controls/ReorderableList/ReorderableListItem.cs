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
using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace PatChes.Controls.Arc;

[TemplatePart(HandlePart, typeof(ReorderableListHandle))]
[PseudoClasses(LiftedPseudoClass, DraggingPseudoClass)]
internal sealed class ReorderableListItem : ContentControl
{
    public const string HandlePart = "PART_Handle";
    public const string LiftedPseudoClass = ":lifted";
    public const string DraggingPseudoClass = ":dragging";

    internal static readonly DirectProperty<ReorderableListItem, string> PositionTextProperty =
        AvaloniaProperty.RegisterDirect<ReorderableListItem, string>(nameof(PositionText), o => o.PositionText);

    private readonly ReorderableList _list;
    private readonly TranslateTransform _transform = new();

    private ReorderableListHandle? _handle;
    private string _positionText = "01";
    private int _position;

    public ReorderableListItem(ReorderableList list)
    {
        _list = list;
        _transform.Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = TranslateTransform.YProperty,
                Duration = TimeSpan.FromMilliseconds(180),
                Easing = new SplineEasing(0.22, 1, 0.36, 1)
            }
        };
        RenderTransform = _transform;
    }

    internal string PositionText
    {
        get => _positionText;
        private set => SetAndRaise(PositionTextProperty, ref _positionText, value);
    }

    internal ReorderableList List => _list;
    internal ReorderableListHandle? Handle => _handle;
    internal double Offset => _transform.Y;

    public void SetPosition(string title, int position, int count)
    {
        if (position != _position)
        {
            _position = position;
            PositionText = position.ToString("00", CultureInfo.InvariantCulture);
        }

        _handle?.Describe(title, position, count);
    }

    public void SetOffset(double offset, bool animate = false)
    {
        if (animate)
        {
            _transform.Y = offset;
            return;
        }

        var transitions = _transform.Transitions;
        _transform.Transitions = null;
        _transform.Y = offset;
        _transform.Transitions = transitions;
    }

    public void SetLifted(bool lifted)
    {
        PseudoClasses.Set(LiftedPseudoClass, lifted);
        ZIndex = lifted ? 1 : 0;
    }

    public void SetDragging(bool dragging)
    {
        PseudoClasses.Set(DraggingPseudoClass, dragging);
        if (_handle is not null)
            _handle.Cursor = dragging ? s_grabbing : s_grab;
    }

    internal static readonly Cursor s_grab = new(StandardCursorType.Hand);
    private static readonly Cursor s_grabbing = new(StandardCursorType.DragMove);

    public void ResetMotion()
    {
        SetOffset(0);
        PseudoClasses.Set(LiftedPseudoClass, false);
        PseudoClasses.Set(DraggingPseudoClass, false);
        ZIndex = 0;
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _handle = e.NameScope.Find<ReorderableListHandle>(HandlePart);
        if (_handle is not null)
            _handle.Owner = this;
        _list.RefreshPositions();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ListItemAutomationPeer(this);
}

internal sealed class ReorderableListHandle : Decorator
{
    private ImmutablePen? _focusPen;
    private Color _focusColor;

    public static readonly StyledProperty<IBrush?> BackgroundProperty = Border.BackgroundProperty.AddOwner<ReorderableListHandle>();
    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty = Border.CornerRadiusProperty.AddOwner<ReorderableListHandle>();
    public static readonly StyledProperty<IBrush?> FocusRingBrushProperty = AvaloniaProperty.Register<ReorderableListHandle, IBrush?>(nameof(FocusRingBrush));

    static ReorderableListHandle() => AffectsRender<ReorderableListHandle>(BackgroundProperty, CornerRadiusProperty);

    public IBrush? Background { get => GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
    public CornerRadius CornerRadius { get => GetValue(CornerRadiusProperty); set => SetValue(CornerRadiusProperty, value); }
    public IBrush? FocusRingBrush { get => GetValue(FocusRingBrushProperty); set => SetValue(FocusRingBrushProperty, value); }
    internal ReorderableListItem? Owner { get; set; }

    private string? _describedTitle;
    private int _describedPosition;
    private int _describedCount;

    public ReorderableListHandle()
    {
        Focusable = true;
        IsTabStop = true;
        Cursor = ReorderableListItem.s_grab;
        FocusAdorner = null;
    }

    public void Describe(string title, int position, int count)
    {
        if (position == _describedPosition && count == _describedCount && string.Equals(title, _describedTitle, StringComparison.Ordinal))
            return;

        _describedTitle = title;
        _describedPosition = position;
        _describedCount = count;
        AutomationProperties.SetName(this, $"Reorder {title}. Position {position} of {count}. Use arrow keys.");
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Owner is { } owner && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && !e.Handled)
            e.Handled = owner.List.BeginPointerDrag(owner, e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Owner?.List.ContinuePointerDrag(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        Owner?.List.EndPointerDrag(e.Pointer, cancel: false);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        Owner?.List.EndPointerDrag(e.Pointer, cancel: false);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && Owner is { } owner)
            e.Handled = owner.List.HandleKey(owner, e.Key);
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        if (Owner is { } owner)
            owner.List.OnHandleLostFocus(owner);
        InvalidateVisual();
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (Background is { } background)
            context.DrawRectangle(background, null, new Rect(Bounds.Size), CornerRadius.TopLeft, CornerRadius.TopLeft);

        if (IsFocused && Classes.Contains(":focus-visible") && FocusRingBrush is ISolidColorBrush ring)
        {
            if (_focusPen is null || _focusColor != ring.Color)
            {
                _focusColor = ring.Color;
                _focusPen = new ImmutablePen(new ImmutableSolidColorBrush(ring.Color), 2);
            }

            var radius = CornerRadius.TopLeft + 3;
            context.DrawRectangle(null, _focusPen, new Rect(Bounds.Size).Inflate(3), radius, radius);
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new HandlePeer(this);

    private sealed class HandlePeer(ReorderableListHandle owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
        protected override bool IsContentElementCore() => true;
        protected override bool IsControlElementCore() => true;
    }
}

internal sealed class ReorderableListEntryTemplate : IDataTemplate
{
    public static readonly ReorderableListEntryTemplate Instance = new();

    public bool Match(object? data) => true;

    public Control? Build(object? param)
    {
        var title = new TextBlock
        {
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            FontWeight = FontWeight.Medium
        };
        var detail = new TextBlock
        {
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Foreground = Brushes.Gray
        };
        var stack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { title, detail } };
        Fill(param);
        return stack;

        void Fill(object? data)
        {
            if (data is ReorderableListEntry entry)
            {
                title.Text = entry.Title;
                detail.Text = entry.Detail;
                detail.IsVisible = !string.IsNullOrEmpty(entry.Detail);
            }
            else
            {
                title.Text = Convert.ToString(data, CultureInfo.CurrentCulture);
                detail.IsVisible = false;
            }
        }
    }
}
