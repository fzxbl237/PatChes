using Avalonia;
using Avalonia.Controls;
using PatChes.Controls.DataGrid;

namespace PatChes.Controls;

/// <summary>
/// Resolution-aware 1-physical-pixel hairlines shared by borders and dividers, matching the DataGrid grid lines.
/// </summary>
internal static class Hairline
{
    internal const string ThicknessKey = "PatChesHairlineThickness";
    internal const string BottomThicknessKey = "PatChesHairlineBottomThickness";
    internal const string RightThicknessKey = "PatChesHairlineRightThickness";
    internal const string LengthKey = "PatChesHairlineLength";

    internal static double GetLength(TopLevel? topLevel) =>
        DataGridHairline.GetThickness(topLevel?.RenderScaling ?? 1.0);

    internal static void Register(IResourceDictionary resources) => Apply(resources, 1.0);

    internal static void Attach(TopLevel topLevel, IResourceDictionary resources)
    {
        Apply(resources, GetLength(topLevel));
        topLevel.ScalingChanged += (_, _) => Apply(resources, GetLength(topLevel));
    }

    private static void Apply(IResourceDictionary resources, double hairline)
    {
        resources[ThicknessKey] = new Thickness(hairline);
        resources[BottomThicknessKey] = new Thickness(0, 0, 0, hairline);
        resources[RightThicknessKey] = new Thickness(0, 0, hairline, 0);
        resources[LengthKey] = hairline;
    }
}
