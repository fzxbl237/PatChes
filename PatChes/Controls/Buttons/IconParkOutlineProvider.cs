using System;
using AtomUI.Controls;
using AtomUI.Icons.IconPark;

namespace PatChes.Controls.Buttons;

/// <summary>IconPark glyphs default to the filled theme, where fill slots are painted with the stroke brush.
/// Forcing the outlined theme renders fills as transparent and keeps only the strokes, which reads
/// correctly at button sizes.</summary>
public sealed class IconParkOutlineProvider : IconParkIconProvider
{
    public IconParkOutlineProvider()
    {
    }

    public IconParkOutlineProvider(IconParkIconKind kind)
        : base(kind)
    {
    }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var icon = (Icon)base.ProvideValue(serviceProvider);
        icon.IconTheme = IconThemeType.Outlined;
        return icon;
    }
}
