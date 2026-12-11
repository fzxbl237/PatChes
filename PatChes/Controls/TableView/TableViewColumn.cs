using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using AvaloniaTableViewColumn = Avalonia.Controls.TableViewColumn;

namespace PatChes.Controls.TableView;

public sealed class TableViewColumn : AvaloniaTableViewColumn
{
    private HashSet<string>? _activeFilterValues;

    public string? FilterMemberPath { get; set; }
    public Func<object?, string>? FilterValueSelector { get; set; }
    public bool IsFiltered => _activeFilterValues is not null;
    internal TableView? Owner { get; set; }
    internal IReadOnlySet<string>? ActiveFilterValues => _activeFilterValues;
    internal event Action? FilterChanged;

    internal static TableViewColumn Create<TRow>(UiTextKey header, double width, Func<TRow, string?> getValue,
        IDataTemplate? template = null) => new()
    {
        Header = header,
        Width = new GridLength(width),
        Binding = template is null ? global::PatChes.Controls.TableView.TableView.CreateTextBinding(getValue) : null,
        CellTemplate = template,
        FilterValueSelector = item => item is TRow row ? getValue(row) ?? string.Empty : string.Empty
    };

    internal string GetFilterValue(object? item)
    {
        if (FilterValueSelector is not null)
            return FilterValueSelector(item);

        if (item is null)
            return string.Empty;

        object? value = item;
        if (!string.IsNullOrWhiteSpace(FilterMemberPath))
        {
            foreach (var member in FilterMemberPath.Split('.'))
            {
                value = value?.GetType().GetProperty(member, BindingFlags.Instance | BindingFlags.Public)?.GetValue(value);
                if (value is null)
                    break;
            }
        }

        return Convert.ToString(value, CultureInfo.CurrentCulture) ?? string.Empty;
    }

    internal bool PassesFilter(object? item)
    {
        return _activeFilterValues is null ||
               _activeFilterValues.Contains(GetFilterValue(item));
    }

    internal void SetFilter(IEnumerable<string> values)
    {
        _activeFilterValues = values.ToHashSet(StringComparer.OrdinalIgnoreCase);
        FilterChanged?.Invoke();
        Owner?.OnColumnFilterChanged();
    }

    internal void ClearFilter()
    {
        if (_activeFilterValues is null)
            return;

        ClearFilterWithoutReapplying();
        Owner?.OnColumnFilterChanged();
    }

    internal void ClearFilterWithoutReapplying()
    {
        _activeFilterValues = null;
        FilterChanged?.Invoke();
    }
}
