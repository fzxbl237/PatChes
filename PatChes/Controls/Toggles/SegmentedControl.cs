using System;
using AtomUI.Controls;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PatChes.Controls.Arc;

namespace PatChes.Controls.Toggles;

/// <summary>
/// A row of segments for switching between related views (ported from the Arc segmented control): one selection pill
/// glides between them, segments never scale or change weight and only their label color follows the pointer, the press
/// and the selection. A single segment is a tab stop; the arrow keys (wrapping), Home and End move the selection, and
/// Enter or Space selects the focused segment. When the segments are wider than the control the row scrolls inside
/// itself and the selection is kept in view.
/// <para>
/// Segments are <see cref="SegmentedControlItem"/>s generated from the items: a <see cref="SegmentedOption"/> supplies
/// its label, accessory and disabled flag, any other object is shown through its text.
/// </para>
/// </summary>
[TemplatePart(SelectionPart, typeof(Border))]
[TemplatePart(TrackPart, typeof(Panel))]
public class SegmentedControl : SelectingItemsControl
{
    public const string SelectionPart = "PART_Selection";
    public const string TrackPart = "PART_Track";

    /// <summary>The pill's 1px stroke is centered half a pixel inside the segment, like a CSS border.</summary>
    private const double SelectionInset = 0.5;

    private Border? _selection;
    private Panel? _track;
    private Transitions? _selectionTransitions;
    private Control? _shown;

    static SegmentedControl()
    {
        FocusableProperty.OverrideDefaultValue<SegmentedControl>(false);
        KeyboardNavigation.TabNavigationProperty.OverrideDefaultValue<SegmentedControl>(KeyboardNavigationMode.Once);
    }

    public SegmentedControl()
    {
        SelectionChanged += (_, _) =>
        {
            Place();
            UpdateTabStop();
            ScrollSelectedIntoView();
        };
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (_track is not null)
        {
            _track.SizeChanged -= OnTrackSizeChanged;
        }

        _selection = e.NameScope.Find<Border>(SelectionPart);
        _selectionTransitions = _selection?.Transitions;
        _track = e.NameScope.Find<Panel>(TrackPart);
        if (_track is not null)
        {
            _track.SizeChanged += OnTrackSizeChanged;
        }

        Place(animate: false);
    }

    protected override void OnInitialized()
    {
        base.OnInitialized();
        UpdateTabStop();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Dispatcher.UIThread.Post(() =>
        {
            Place(animate: false);
            ScrollSelectedIntoView();
        }, DispatcherPriority.Loaded);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _shown = null;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsEnabledProperty)
        {
            UpdateTabStop();
        }
    }

    #region 容器

    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
    {
        if (item is SegmentedControlItem)
        {
            recycleKey = null;
            return false;
        }

        recycleKey = DefaultRecycleKey;
        return true;
    }

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) =>
        new SegmentedControlItem();

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        base.PrepareContainerForItemOverride(container, item, index);
        if (container is not SegmentedControlItem segment)
        {
            return;
        }

        switch (item)
        {
            case SegmentedOption option:
                if (option.IconFactory is { } iconFactory)
                {
                    var iconPresenter = new IconPresenter
                    {
                        Icon = iconFactory(),
                        Width = 15,
                        Height = 15,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    var brushSubscription = iconPresenter.Bind(
                        IconPresenter.IconBrushProperty,
                        segment.GetObservable(TemplatedControl.ForegroundProperty));
                    segment.Content = iconPresenter;

                    if (option.LabelResource is { } iconKey)
                    {
                        AutomationProperties.SetName(segment, UiText.Get(iconKey));
                        var nameBinding = UiText.Bind(segment, AutomationProperties.NameProperty, iconKey);
                        segment.LabelBinding = new CompositeSubscription(brushSubscription, nameBinding);
                    }
                    else
                    {
                        segment.LabelBinding = brushSubscription;
                    }
                }
                else if (option.LabelResource is { } key)
                {
                    segment.Content = UiText.Get(key);
                    segment.LabelBinding = UiText.Bind(segment, ContentControl.ContentProperty, key);
                }
                else
                {
                    segment.Content = option.Label ?? option.Value?.ToString();
                }
                segment.ClearValue(ContentControl.ContentTemplateProperty);
                segment.Accessory = option.Accessory;
                segment.IsEnabled = !option.IsDisabled;
                break;
            case SegmentedControlItem:
                break;
            default:
                segment.Content = item;
                segment.ClearValue(ContentControl.ContentTemplateProperty);
                break;
        }
    }

    private sealed class CompositeSubscription(params IDisposable?[] disposables) : IDisposable
    {
        public void Dispose()
        {
            foreach (var disposable in disposables)
                disposable?.Dispose();
        }
    }

    protected override void ContainerForItemPreparedOverride(Control container, object? item, int index)
    {
        base.ContainerForItemPreparedOverride(container, item, index);
        UpdateTabStop();
        Place(animate: false);
    }

    protected override void ClearContainerForItemOverride(Control container)
    {
        base.ClearContainerForItemOverride(container);
        if (container is SegmentedControlItem segment)
        {
            segment.LabelBinding?.Dispose();
            segment.LabelBinding = null;
            segment.ClearValue(AutomationProperties.NameProperty);
            segment.ClearValue(ContentControl.ContentProperty);
            segment.ClearValue(SegmentedControlItem.AccessoryProperty);
            segment.ClearValue(IsEnabledProperty);
            if (ReferenceEquals(_shown, segment))
            {
                _shown = null;
            }

            Place(animate: false);
        }
    }

    #endregion

    #region 高亮

    private Rect? Box(Control segment)
    {
        if (_selection?.Parent is not Visual parent ||
            segment.TranslatePoint(default, parent) is not { } origin)
        {
            return null;
        }

        var size = segment.Bounds.Size;
        var inset = Math.Min(SelectionInset, Math.Min(size.Width, size.Height) / 2 - 0.5);
        return new Rect(origin, size).Deflate(Math.Max(0, inset));
    }

    /// <summary>Moves the pill under the selected segment; the first placement snaps so the bar does not glide in.</summary>
    private void Place(bool animate = true)
    {
        if (_selection is null)
        {
            return;
        }

        if (SelectedIndex < 0 || ContainerFromIndex(SelectedIndex) is not { IsVisible: true } segment ||
            Box(segment) is not { } target)
        {
            if (_selection.IsVisible)
            {
                Apply(animate: false, () => _selection.IsVisible = false);
            }

            _shown = null;
            return;
        }

        var snap = !animate || _shown is null || ArcMotion.GetEffectiveLevel(this) == ArcMotionLevel.Off;
        Apply(!snap, () =>
        {
            _selection.Margin = new Thickness(target.X, target.Y, 0, 0);
            _selection.Width = target.Width;
            _selection.Height = target.Height;
            _selection.IsVisible = true;
        });
        _shown = segment;
    }

    private void Apply(bool animate, Action update)
    {
        if (_selection is null)
        {
            return;
        }

        if (!animate)
        {
            _selection.Transitions = null;
        }

        update();

        if (!animate)
        {
            _selection.Transitions = _selectionTransitions;
        }
    }

    private void OnTrackSizeChanged(object? sender, SizeChangedEventArgs e) => Place(animate: false);

    /// <summary>Keeps the selected segment in view when the row scrolls inside its frame.</summary>
    private void ScrollSelectedIntoView()
    {
        if (SelectedIndex < 0)
        {
            return;
        }

        Dispatcher.UIThread.Post(() => ContainerFromIndex(SelectedIndex)?.BringIntoView(), DispatcherPriority.Loaded);
    }

    #endregion

    #region 焦点与键盘

    /// <summary>Only the selected segment is a Tab stop; the rest are reached with the arrow keys.</summary>
    private void UpdateTabStop()
    {
        var stop = SelectedIndex >= 0 ? SelectedIndex : 0;
        for (var i = 0; i < ItemCount; i++)
        {
            if (ContainerFromIndex(i) is { } container)
            {
                container.IsTabStop = i == stop;
            }
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!e.Handled && e.KeyModifiers == KeyModifiers.None && MoveSelection(e.Key))
        {
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    private bool MoveSelection(Key key)
    {
        if (ItemCount == 0)
        {
            return false;
        }

        var rtl = FlowDirection == Avalonia.Media.FlowDirection.RightToLeft;
        var forward = rtl ? Key.Left : Key.Right;
        var backward = rtl ? Key.Right : Key.Left;
        var index = SelectedIndex;

        // Home and End step in from the outside; the arrows continue from the selection and wrap around.
        var target = key == forward ? Find(index, 1)
            : key == backward ? Find(index, -1)
            : key == Key.Home ? Find(-1, 1)
            : key == Key.End ? Find(ItemCount, -1)
            : -1;
        if (target < 0)
        {
            return false;
        }

        SelectedIndex = target;
        ContainerFromIndex(target)?.Focus(NavigationMethod.Directional);
        return true;
    }

    /// <summary>The first usable segment at or after <paramref name="from"/> in the given direction, wrapping once.</summary>
    private int Find(int from, int step)
    {
        var count = ItemCount;
        for (var i = 1; i <= count; i++)
        {
            var index = ((from + step * i) % count + count) % count;
            if (ContainerFromIndex(index) is { IsEffectivelyEnabled: true })
            {
                return index;
            }
        }

        return -1;
    }

    #endregion
}
