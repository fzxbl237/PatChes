using System;
using System.ComponentModel;
using System.Globalization;
using Avalonia.Data.Converters;

namespace PatChes.Converters;

public class EnumDescriptionConverter: IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        // Avalonia passes null while a container is still unbound, so null is a normal
        // input here rather than an error.
        if (value == null)
            return null;

        return GetEnumDescription(value);
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return string.Empty;
    }

    private string GetEnumDescription(object enumObj)
    {
        var fi = enumObj.GetType().GetField(enumObj.ToString() ?? string.Empty);

        var attributes = fi?.GetCustomAttributes(typeof(DescriptionAttribute), false) as DescriptionAttribute[];

        if (attributes != null && attributes.Length > 0)
            return attributes[0].Description;
        else
            return enumObj.ToString() ?? string.Empty;
    }
}
