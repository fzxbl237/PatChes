using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace PatChes.Controls.TableView;

internal sealed class FilterGeometryIcon : Control
{
    public static readonly StyledProperty<string?> PathDataProperty =
        AvaloniaProperty.Register<FilterGeometryIcon, string?>(nameof(PathData));

    public static readonly StyledProperty<IBrush?> FillProperty =
        AvaloniaProperty.Register<FilterGeometryIcon, IBrush?>(nameof(Fill));

    private Image? _image;

    public string? PathData
    {
        get => GetValue(PathDataProperty);
        set => SetValue(PathDataProperty, value);
    }

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        EnsureImage();
        _image!.Measure(availableSize);
        return _image.DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        EnsureImage();
        _image!.Arrange(new Rect(finalSize));
        return finalSize;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PathDataProperty || change.Property == FillProperty)
            UpdateImage();
    }

    private void EnsureImage()
    {
        if (_image is not null)
            return;

        _image = new Image { Stretch = Stretch.Uniform };
        LogicalChildren.Add(_image);
        VisualChildren.Add(_image);
        UpdateImage();
    }

    private void UpdateImage()
    {
        EnsureImage();
        if (string.IsNullOrEmpty(PathData) || Fill is null)
        {
            _image!.Source = null;
            return;
        }

        _image!.Source = new DrawingImage(new GeometryDrawing
        {
            Geometry = Geometry.Parse(PathData),
            Brush = Fill,
        });
        _image.InvalidateMeasure();
        _image.InvalidateVisual();
        InvalidateMeasure();
        InvalidateVisual();
    }
}
