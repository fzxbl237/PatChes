using System;
using HyperLinkButton = AtomUI.Desktop.Controls.HyperLinkButton;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace PatChes.Controls.DataGrid;

public sealed class DataGridPagesColumn : DataGridTextColumn
{
    internal static readonly RoutedEvent<PageLinkEventArgs> PageRequestedEvent =
        RoutedEvent.Register<PageLink, PageLinkEventArgs>("PageRequested", RoutingStrategies.Bubble);

    public override Control GenerateElement(DataGridCell cell, object? dataItem)
    {
        var display = new PagesDisplay(FontSize, FontWeight, Foreground);
        if (Binding is { } binding)
        {
            var displayBinding = CloneBinding(binding);
            if (displayBinding is Binding reflectionBinding) reflectionBinding.Mode = BindingMode.OneWay;
            display.Bind(PagesDisplay.PagesProperty, displayBinding);
        }
        else
            display.SetValue(PagesDisplay.PagesProperty, dataItem?.ToString());
        return display;
    }

    internal override bool UsesHostedDisplay => true;

    internal override bool TryUpdateHostedElement(Control element, object? dataItem)
    {
        if (CellTemplate != null || element is not PagesDisplay display || dataItem == null)
            return false;

        display.DataContext = dataItem;
        if (Binding == null)
            display.SetValue(PagesDisplay.PagesProperty, dataItem.ToString());
        return true;
    }

    internal override bool TryUpdateElement(DataGridCell cell, Control element, object? dataItem) =>
        TryUpdateHostedElement(element, dataItem);

    internal static bool IsPageLinkSource(object? source) => source is Visual visual &&
        (visual is PageLink || visual.FindAncestorOfType<PageLink>() != null);

    internal sealed class PageLinkEventArgs(int pageNumber) : RoutedEventArgs(PageRequestedEvent)
    {
        internal int PageNumber { get; } = pageNumber;
    }

    private sealed class PageLink : HyperLinkButton
    {
        public PageLink(string label, int pageNumber)
        {
            Content = label;
            Click += (_, args) =>
            {
                args.Handled = true;
                RaiseEvent(new PageLinkEventArgs(pageNumber));
            };
        }

        protected override Type StyleKeyOverride => typeof(HyperLinkButton);
    }

    private sealed class PagesDisplay : ScrollViewer
    {
        internal static readonly StyledProperty<string?> PagesProperty =
            AvaloniaProperty.Register<PagesDisplay, string?>("Pages", defaultBindingMode: BindingMode.OneWay);

        private readonly StackPanel _links = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
        private readonly double _fontSize;
        private readonly Avalonia.Media.FontWeight _fontWeight;
        private readonly Avalonia.Media.IBrush? _foreground;

        internal PagesDisplay(double fontSize, Avalonia.Media.FontWeight fontWeight, Avalonia.Media.IBrush? foreground)
        {
            (_fontSize, _fontWeight, _foreground) = (fontSize, fontWeight, foreground);
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            Margin = new Thickness(4, 0);
            Content = _links;
        }

        protected override Type StyleKeyOverride => typeof(ScrollViewer);

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property != PagesProperty) return;
            _links.Children.Clear();
            Offset = default;
            if (change.GetNewValue<string?>() is not { } pages || string.IsNullOrWhiteSpace(pages)) return;

            foreach (var token in pages.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                // Keep invalid tokens visible, without treating them as PDF page destinations.
                if (int.TryParse(token, out var pageNumber) && pageNumber > 0)
                    _links.Children.Add(new PageLink(token, pageNumber)
                    {
                        FontSize = _fontSize, FontWeight = _fontWeight, Padding = new Thickness(0),
                        MinWidth = 0, MinHeight = 0, Height = 18, VerticalAlignment = VerticalAlignment.Center
                    });
                else
                    _links.Children.Add(new TextBlock
                    {
                        Text = token, FontSize = _fontSize, FontWeight = _fontWeight, Foreground = _foreground,
                        VerticalAlignment = VerticalAlignment.Center
                    });
            }
        }
    }
}
