using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using Avalonia;
using Avalonia.Data;

namespace PatChes.Controls.DataGrid;

/// <summary>
/// Evaluates an Avalonia <see cref="BindingBase"/> (including AOT-safe CompiledBinding with converters/StringFormat)
/// one-way against row items without instantiating display controls.
/// </summary>
internal sealed class DataGridBindingProbe : StyledElement
{
    public static readonly StyledProperty<object?> ValueProperty =
        AvaloniaProperty.Register<DataGridBindingProbe, object?>("Value", defaultBindingMode: BindingMode.OneWay);

    private readonly IDisposable _subscription;

    public DataGridBindingProbe(BindingBase binding)
    {
        _subscription = Bind(ValueProperty, CloneOneWay(binding));
    }

    public object? Read(object item)
    {
        if (!ReferenceEquals(DataContext, item))
            DataContext = item;

        var value = GetValue(ValueProperty);
        if (ReferenceEquals(value, AvaloniaProperty.UnsetValue))
            return null;
        if (value is BindingNotification notification)
            return ReferenceEquals(notification.Value, AvaloniaProperty.UnsetValue) ? null : notification.Value;

        return value;
    }

    public void Release()
    {
        if (DataContext is not null)
            DataContext = null;
    }

    public void Dispose()
    {
        Release();
        _subscription.Dispose();
    }

    private static BindingBase CloneOneWay(BindingBase source) => source switch
    {
        CompiledBinding compiled => new CompiledBinding
        {
            Path = compiled.Path,
            Source = compiled.Source,
            Converter = compiled.Converter,
            ConverterParameter = compiled.ConverterParameter,
            ConverterCulture = compiled.ConverterCulture,
            FallbackValue = compiled.FallbackValue,
            TargetNullValue = compiled.TargetNullValue,
            StringFormat = compiled.StringFormat,
            Priority = compiled.Priority,
            Mode = BindingMode.OneWay,
        },
        Binding reflection => new Binding
        {
            Path = reflection.Path,
            Source = reflection.Source,
            Converter = reflection.Converter,
            ConverterParameter = reflection.ConverterParameter,
            ConverterCulture = reflection.ConverterCulture,
            FallbackValue = reflection.FallbackValue,
            TargetNullValue = reflection.TargetNullValue,
            StringFormat = reflection.StringFormat,
            Priority = reflection.Priority,
            Mode = BindingMode.OneWay,
        },
        _ => source,
    };
}

/// <summary>
/// Caches one <see cref="DataGridBindingProbe"/> per column to evaluate display values efficiently
/// without visual controls, releasing all <see cref="StyledElement.DataContext"/> references after each frame.
/// </summary>
internal sealed class DataGridValueAccessor : IDisposable
{
    private static readonly ConcurrentDictionary<(Type Type, string Path), PropertyInfo?> PropertyCache = new();
    private readonly Dictionary<DataGridColumn, (BindingBase? Binding, DataGridBindingProbe? Probe)> _probes = new();

    public object? ReadValue(DataGridColumn column, object? item)
    {
        if (item is null)
            return null;

        if (column.ValueGetter is { } getter)
            return getter(item);

        if (column is DataGridBoundColumn bound)
        {
            if (bound.Binding is { } binding)
            {
                var probe = GetOrCreateProbe(column, binding);
                if (probe is not null)
                    return probe.Read(item);
            }

            if (!string.IsNullOrWhiteSpace(bound.BindingPath))
                return ReadByPath(item, bound.BindingPath);
        }

        return item;
    }

    public string ReadText(DataGridColumn column, object? item)
    {
        var value = ReadValue(column, item);
        return value?.ToString() ?? string.Empty;
    }

    private DataGridBindingProbe? GetOrCreateProbe(DataGridColumn column, BindingBase binding)
    {
        if (_probes.TryGetValue(column, out var cached))
        {
            if (ReferenceEquals(cached.Binding, binding))
                return cached.Probe;

            cached.Probe?.Dispose();
        }

        var probe = new DataGridBindingProbe(binding);
        _probes[column] = (binding, probe);
        return probe;
    }

    private static object? ReadByPath(object item, string path)
    {
        if (!path.Contains('.'))
        {
            var prop = PropertyCache.GetOrAdd((item.GetType(), path),
                static key => key.Type.GetProperty(key.Path, BindingFlags.Public | BindingFlags.Instance));
            return prop?.GetValue(item);
        }

        object? current = item;
        foreach (var part in path.Split('.'))
        {
            if (current is null)
                return null;
            var prop = PropertyCache.GetOrAdd((current.GetType(), part),
                static key => key.Type.GetProperty(key.Path, BindingFlags.Public | BindingFlags.Instance));
            if (prop is null)
                return null;
            current = prop.GetValue(current);
        }
        return current;
    }

    /// <summary>Clears probe DataContexts at the end of a frame so row items are never retained.</summary>
    public void ReleaseAll()
    {
        foreach (var entry in _probes.Values)
            entry.Probe?.Release();
    }

    public void Clear()
    {
        foreach (var entry in _probes.Values)
            entry.Probe?.Dispose();
        _probes.Clear();
    }

    public void Dispose() => Clear();
}
