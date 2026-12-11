using System;
using System.Globalization;
using Avalonia.Data.Converters;

namespace PatChes.Converters;

public sealed class FileSizeConverter : IValueConverter
{
    public static FileSizeConverter Instance { get; } = new();

    public static string Format(long bytes)
    {
        if (bytes < 0)
            return "0 B";
        if (bytes < 1024)
            return $"{bytes} B";

        double value = bytes / 1024.0;
        if (value < 1024)
            return $"{value:0.#} KB";

        value /= 1024.0;
        if (value < 1024)
            return $"{value:0.##} MB";

        value /= 1024.0;
        return $"{value:0.##} GB";
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value switch
        {
            long bytes => Format(bytes),
            int bytes => Format(bytes),
            _ => string.Empty
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
