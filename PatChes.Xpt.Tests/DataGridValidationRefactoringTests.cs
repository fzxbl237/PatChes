using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AtomUI.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PatChes.Constants;
using PatChes.Controls.DataGrid;
using PatChes.Extensions;
using PatChes.Models.Dto;
using PatChes.ViewModels.Dialogs;
using PatChes.Services;
using PatChes.Validations;
using HyperLinkButton = AtomUI.Desktop.Controls.HyperLinkButton;
using AtomAutoComplete = AtomUI.Desktop.Controls.AutoComplete;
using AtomComboBox = AtomUI.Desktop.Controls.ComboBox;
using AtomLineEdit = AtomUI.Desktop.Controls.LineEdit;
using AtomSelect = AtomUI.Desktop.Controls.Select;
using DataGrid = PatChes.Controls.DataGrid.DataGrid;
using DataGridCell = PatChes.Controls.DataGrid.DataGridCell;
using DataGridRow = PatChes.Controls.DataGrid.DataGridRow;
using DataGridTextColumn = PatChes.Controls.DataGrid.DataGridTextColumn;
using Window = AtomUI.Desktop.Controls.Window;

namespace PatChes.Xpt.Tests;

[Collection(HeadlessUiCollection.Name)]
public sealed class DataGridValidationRefactoringTests(TrialDesignHeadlessFixture headless)
{
    private sealed class CountingValidatedRow : INotifyDataErrorInfo
    {
        private readonly Dictionary<string, List<DataGridValidationResult>> _errors = new(StringComparer.Ordinal);
        public string Col1 { get; set; } = "";
        public string Col2 { get; set; } = "";
        public Dictionary<string, int> GetErrorsCallCounts { get; } = new(StringComparer.Ordinal);
        public int SubscriberCount { get; private set; }

        public bool HasErrors => _errors.Count > 0;

        private EventHandler<DataErrorsChangedEventArgs>? _errorsChanged;
        public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged
        {
            add { _errorsChanged += value; SubscriberCount++; }
            remove { _errorsChanged -= value; SubscriberCount = Math.Max(0, SubscriberCount - 1); }
        }

        public IEnumerable GetErrors(string? propertyName)
        {
            if (propertyName != null)
            {
                GetErrorsCallCounts.TryGetValue(propertyName, out var count);
                GetErrorsCallCounts[propertyName] = count + 1;
                if (_errors.TryGetValue(propertyName, out var list))
                    return list;
            }
            return Array.Empty<object>();
        }

        public void SetErrors(string propertyName, params DataGridValidationResult[] results)
        {
            if (results.Length == 0)
                _errors.Remove(propertyName);
            else
                _errors[propertyName] = [.. results];
            _errorsChanged?.Invoke(this, new DataErrorsChangedEventArgs(propertyName));
        }
    }

    private sealed record PlainRow(string Col1, string Col2);

    [Fact]
    public Task PagesLinksActivateWithoutEditingAndLineEditKeepsPagesValidation() =>
        headless.Session.Dispatch(async () =>
        {
            var row = new CommentDto { Pages = " 02  5 " };
            var column = new DataGridPagesColumn { Header = "Pages", Binding = new Binding(nameof(CommentDto.Pages)), Width = new GridLength(180) };
            var grid = new DataGrid
            {
                ItemsSource = new[] { row }, RowHeight = 32, SelectionUnit = DataGridSelectionUnit.Cell,
                IsSearchBarVisible = false
            };
            grid.Columns.Add(column);
            var window = new Window { Width = 480, Height = 260, Content = grid };
            var requested = new List<int>();
            window.AddHandler(DataGridPagesColumn.PageRequestedEvent, (_, args) => requested.Add(args.PageNumber));
            window.Show();
            try
            {
                Refresh();
                var cell = Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>(), cell => cell.Column == column);
                var links = cell.GetVisualDescendants().OfType<HyperLinkButton>().ToArray();
                Assert.Equal(new[] { "02", "5" }, links.Select(link => link.Content));
                foreach (var link in links) ClickAt(link, link.Bounds.Width / 2);
                Assert.Equal(new[] { 2, 5 }, requested);
                Assert.False(cell.IsEditing);
                Assert.Equal(" 02  5 ", row.Pages);

                Assert.True(cell.Focus());
                window.KeyPressQwerty(PhysicalKey.F2, RawInputModifiers.None);
                Refresh();
                var input = Assert.IsType<AtomLineEdit>(cell.ContentControl);
                Assert.Equal(" 02  5 ", input.Text);
                input.Text = "5 5 bad";
                grid.CommitEdit();
                var validator = new CommentValidator(new CurrentProjectService());
                await validator.ValidateDtoAsync(row, nameof(CommentDto.Pages));
                Refresh();
                Assert.Equal("5 5 bad", row.Pages);
                Assert.Equal(DataGridValidationSeverity.Error, cell.ValidationSeverity);
                Assert.Equal("Pages must be a space-separated collection of unique ascending numbers",
                    Assert.Single(row.Errors[nameof(CommentDto.Pages)]).Message);
                Assert.Contains(cell.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "bad");

                ClickAt(cell, cell.Bounds.Width - 12);
                ClickAt(cell, cell.Bounds.Width - 12);
                Refresh();
                Assert.IsType<AtomLineEdit>(cell.ContentControl);
                grid.CancelEdit();
                row.Pages = "1 9";
                await validator.ValidateDtoAsync(row, nameof(CommentDto.Pages));
                Refresh();
                Assert.Equal(DataGridValidationSeverity.None, cell.ValidationSeverity);
                Assert.Equal(new[] { "1", "9" }, cell.GetVisualDescendants().OfType<HyperLinkButton>().Select(link => link.Content));
            }
            finally { window.Close(); }

            void ClickAt(Control control, double x)
            {
                var point = Assert.NotNull(control.TranslatePoint(new Point(x, control.Bounds.Height / 2), window));
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }

            void Refresh()
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
        }, CancellationToken.None);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task TypingStartsTextNumericAndAutocompleteEdits(bool selectRows) =>
        headless.Session.Dispatch(async () =>
        {
            var model = new KeyboardRow();
            // Headless hit testing doesn't descend through the table's rounded clip.
            var grid = new DataGrid
            {
                ItemsSource = new[] { model },
                SelectionUnit = selectRows ? DataGridSelectionUnit.FullRow : DataGridSelectionUnit.Cell,
                SelectScrollIntoViewItem = selectRows,
                ScrollIntoViewItem = selectRows ? model : null,
                Focusable = true,
                CornerRadius = new CornerRadius(0),
                IsSearchBarVisible = true,
            };
            grid.Columns.Add(new DataGridTextColumn { Binding = new Binding(nameof(KeyboardRow.Text)) });
            grid.Columns.Add(new DataGridNumericUpDownColumn { Binding = new Binding(nameof(KeyboardRow.Number)) });
            grid.Columns.Add(new DataGridAutoCompleteColumn { Binding = new Binding(nameof(KeyboardRow.Term)) });
            grid.Columns.Add(new DataGridTextColumn { Binding = new Binding(nameof(KeyboardRow.Text)), IsReadOnly = true });
            grid.Columns.Add(new DataGridComboBoxColumn { Binding = new Binding(nameof(KeyboardRow.Term)) });
            var window = new Window { Width = 800, Height = 300, Content = grid };
            window.Show();
            try
            {
                var cell = SelectCell(window, grid, 0, 0);
                window.KeyTextInput("中");
                Assert.Equal("中", Assert.IsType<AtomLineEdit>(cell.ContentControl).Text);
                window.KeyTextInput("A");
                var input = Assert.IsType<AtomLineEdit>(cell.ContentControl);
                Assert.Equal("中A", input.Text);
                var clipboard = Assert.IsAssignableFrom<IClipboard>(window.Clipboard);
                input.SelectAll();
                window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
                Assert.Equal("中A", await clipboard.TryGetTextAsync());
                await clipboard.SetTextAsync("editor paste");
                window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
                RefreshKeyboardGrid(window);
                Assert.Equal("editor paste", input.Text);
                Assert.Equal("old", model.Text);
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                Assert.False(cell.IsEditing);
                Assert.Equal("old", model.Text);
                window.KeyTextInput("new");
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                Assert.Equal("new", model.Text);

                cell = SelectCell(window, grid, 0, 1);
                window.KeyTextInput("7");
                window.KeyTextInput("3");
                Assert.True(cell.IsEditing);
                grid.CommitEdit();
                Assert.Equal(73, model.Number);

                cell = SelectCell(window, grid, 0, 2);
                window.KeyTextInput("新");
                window.KeyTextInput("term");
                RefreshKeyboardGrid(window);
                Assert.Equal("新term", Assert.IsAssignableFrom<AtomAutoComplete>(cell.ContentControl).Value);
                grid.CommitEdit();
                Assert.Equal("新term", model.Term);

                foreach (var index in new[] { 3, 4 })
                {
                    cell = SelectCell(window, grid, 0, index);
                    window.KeyTextInput("ignored");
                    Assert.False(cell.IsEditing);
                }
                var search = Assert.Single(grid.GetVisualDescendants().OfType<AtomLineEdit>(), input => input.IsEffectivelyVisible);
                Assert.True(search.Focus());
                window.KeyTextInput("find me");
                Assert.Equal("find me", search.Text);
                search.SelectAll();
                window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
                Assert.Equal("find me", await clipboard.TryGetTextAsync());
                await clipboard.SetTextAsync("search paste");
                window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
                RefreshKeyboardGrid(window);
                Assert.Equal("search paste", search.Text);
                Assert.Equal("新term", model.Term);
                Assert.False(cell.IsEditing);
                return true;
            }
            finally { window.Close(); }
        }, CancellationToken.None);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PasteRepeatsOneAxisAndDoesNotFillSparseHoles(bool transpose) =>
        headless.Session.Dispatch(async () =>
        {
            var rows = Enumerable.Range(0, 3).Select(_ => new KeyboardRow()).ToArray();
            var grid = new DataGrid { ItemsSource = rows, SelectionUnit = DataGridSelectionUnit.Cell,
                SelectionMode = DataGridSelectionMode.Extended, CornerRadius = new CornerRadius(0), IsSearchBarVisible = false };
            grid.Columns.Add(new DataGridTextColumn { Binding = new Binding(nameof(KeyboardRow.Text)) });
            grid.Columns.Add(new DataGridTextColumn { Binding = new Binding(nameof(KeyboardRow.Term)) });
            var window = new Window { Width = 480, Height = 300, Content = grid };
            window.Show();
            try
            {
                var clipboard = Assert.IsAssignableFrom<IClipboard>(window.Clipboard);
                void Shortcut(PhysicalKey key) => window.KeyPressQwerty(key, RawInputModifiers.Control);

                // Copy a real grid cell in both formats, then paste into a selection smaller on one axis.
                SelectCell(window, grid, 0, 0);
                Shortcut(PhysicalKey.C);
                Assert.Equal("old", await clipboard.TryGetTextAsync());
                using (var transfer = await clipboard.TryGetDataAsync())
                    Assert.True(transfer!.Contains(DataFormat.CreateBytesPlatformFormat(
                        OperatingSystem.IsWindows() ? "HTML Format" : OperatingSystem.IsMacOS() ? "public.html" : "text/html")));
                SelectCell(window, grid, transpose ? 0 : 2, transpose ? 1 : 0, RawInputModifiers.Shift);
                await clipboard.SetTextAsync(transpose ? "A\nB" : "A\tB");
                Shortcut(PhysicalKey.V);
                RefreshKeyboardGrid(window);
                Assert.Equal(transpose ? new[] { "A", "B", "old" } : new[] { "A", "A", "A" }, rows.Select(row => row.Text));
                Assert.Equal(transpose ? new[] { "A", "B", "old term" } : new[] { "B", "B", "B" }, rows.Select(row => row.Term));
                Shortcut(PhysicalKey.Z);
                Assert.All(rows, row => { Assert.Equal("old", row.Text); Assert.Equal("old term", row.Term); });

                SelectCell(window, grid, 0, 0);
                SelectCell(window, grid, 2, 1, RawInputModifiers.Control);
                Shortcut(PhysicalKey.C);
                Assert.Equal("old\t\n\t\n\told term", await clipboard.TryGetTextAsync());
                await clipboard.SetTextAsync("fill");
                Shortcut(PhysicalKey.V);
                RefreshKeyboardGrid(window);
                Assert.Equal(new[] { "fill", "old", "old" }, rows.Select(row => row.Text));
                Assert.Equal(new[] { "old term", "old term", "fill" }, rows.Select(row => row.Term));
                return true;
            }
            finally { window.Close(); }
        }, CancellationToken.None);

    [Theory]
    [InlineData("<table><tr><td>HTML &amp;<br>second</td><td>blocked</td></tr></table>", "HTML &\nsecond")]
    [InlineData("<table><tr></tr></table>", "TSV\tdata")]
    public Task ClipboardPrefersHtmlAndFallsBackToTsv(string html, string expected) =>
        headless.Session.Dispatch(async () =>
        {
            var model = new KeyboardRow();
            var grid = new DataGrid
            {
                ItemsSource = new[] { model }, SelectionUnit = DataGridSelectionUnit.Cell,
                Focusable = true, CornerRadius = new CornerRadius(0), IsSearchBarVisible = false
            };
            grid.Columns.Add(new DataGridTextColumn { Binding = new Binding(nameof(KeyboardRow.Text)) });
            grid.Columns.Add(new DataGridTextColumn { Binding = new Binding(nameof(KeyboardRow.Term)), IsReadOnly = true });
            var window = new Window { Width = 480, Height = 300, Content = grid };
            window.Show();
            try
            {
                SelectCell(window, grid, 0, 0);
                Assert.True(grid.Focus());
                var clipboard = Assert.IsAssignableFrom<IClipboard>(window.Clipboard);
                var item = new DataTransferItem();
                item.SetText("\"TSV\tdata\"\tblocked");
                item.Set(DataFormat.CreateBytesPlatformFormat(
                    OperatingSystem.IsWindows() ? "HTML Format" : OperatingSystem.IsMacOS() ? "public.html" : "text/html"),
                    Encoding.UTF8.GetBytes(html));
                var transfer = new DataTransfer();
                transfer.Add(item);
                await clipboard.SetDataAsync(transfer);
                window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
                RefreshKeyboardGrid(window);
                Assert.Equal(expected, model.Text);
                Assert.Equal("old term", model.Term);
                window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
                Assert.Equal("old", model.Text);
                return true;
            }
            finally { window.Close(); }
        }, CancellationToken.None);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PasteAbortsWhenItsTargetChangesDuringClipboardRead(bool reorderItems) =>
        headless.Session.Dispatch(async () =>
        {
            var rows = new ObservableCollection<KeyboardRow> { new(), new() };
            var grid = new DataGrid
            {
                ItemsSource = rows, SelectionUnit = DataGridSelectionUnit.Cell,
                CornerRadius = new CornerRadius(0), IsSearchBarVisible = false
            };
            grid.Columns.Add(new DataGridTextColumn { Binding = new Binding(nameof(KeyboardRow.Text)) });
            var window = new Window { Width = 480, Height = 300, Content = grid };
            window.Show();
            try
            {
                var original = SelectCell(window, grid, 0, 0).DataItem;
                var readCount = 0;
                var item = new DataTransferItem();
                item.Set(DataFormat.Text, () =>
                {
                    readCount++;
                    if (reorderItems)
                        rows.Move(0, 1);
                    else
                        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                    return "stale paste";
                });
                var transfer = new DataTransfer();
                transfer.Add(item);
                var clipboard = Assert.IsAssignableFrom<IClipboard>(window.Clipboard);
                await clipboard.SetDataAsync(transfer);
                Assert.Equal(0, readCount);
                window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
                RefreshKeyboardGrid(window);
                Assert.Equal(1, readCount);
                if (reorderItems)
                    Assert.Same(original, rows[1]);
                else
                    Assert.Same(rows[1], grid.CurrentCell?.DataItem);
                Assert.All(rows, row => Assert.Equal("old", row.Text));
                Assert.False(grid.CanUndo);
                return true;
            }
            finally { window.Close(); }
        }, CancellationToken.None);

    [Theory]
    [InlineData(false, "2024", "2", "025-06-25", "2025-06-25")]
    [InlineData(true, "P18Y", "p", "3m", "P3M")]
    public Task TypingEditsIsoTextWithoutOpeningPicker(bool duration, string original, string first, string rest, string expected) =>
        headless.Session.Dispatch(() =>
        {
            var model = new KeyboardRow { Text = original };
            var grid = new DataGrid
            {
                ItemsSource = new[] { model }, SelectionUnit = DataGridSelectionUnit.Cell,
                CornerRadius = new CornerRadius(0), IsSearchBarVisible = false
            };
            var binding = new Binding(nameof(KeyboardRow.Text));
            grid.Columns.Add(duration
                ? new DataGridIso8601DurationColumn { Binding = binding }
                : new DataGridIso8601DateColumn { Binding = binding });
            var window = new Window { Width = 480, Height = 300, Content = grid };
            window.Show();
            try
            {
                var cell = SelectCell(window, grid, 0, 0);
                window.KeyTextInput(first);
                window.KeyTextInput(rest);
                RefreshKeyboardGrid(window);
                var input = Assert.Single(cell.GetVisualDescendants().OfType<AtomLineEdit>());
                Assert.Equal(first + rest, input.Text);
                Assert.True(input.IsKeyboardFocusWithin);
                Assert.False(IsPickerOpen());
                Assert.Equal(original, model.Text);
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                Assert.False(cell.IsEditing);
                Assert.Equal(expected, model.Text);

                window.KeyPressQwerty(PhysicalKey.F2, RawInputModifiers.None);
                RefreshKeyboardGrid(window);
                Assert.True(IsPickerOpen());
                grid.CancelEdit();
                Assert.Equal(expected, model.Text);
                return true;

                bool IsPickerOpen() => duration
                    ? Assert.IsType<Iso8601DurationEditor>(cell.ContentControl).IsPickerOpen
                    : Assert.IsType<Iso8601DateEditor>(cell.ContentControl).IsPickerOpen;
            }
            finally { window.Close(); }
        }, CancellationToken.None);

    private sealed class KeyboardRow
    {
        public string Text { get; set; } = "old";
        public string Term { get; set; } = "old term";
        public int Number { get; set; } = 42;
    }

    private static void RefreshKeyboardGrid(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static DataGridCell SelectCell(Window window, DataGrid grid, int row, int column,
        RawInputModifiers modifiers = RawInputModifiers.None)
    {
        RefreshKeyboardGrid(window);
        var cell = Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>(),
            cell => cell.OwningRow?.Index == row && cell.Column == grid.Columns[column]);
        if (grid.SelectionUnit == DataGridSelectionUnit.FullRow)
        {
            Assert.True(grid.Focus());
            while (grid.CurrentCell?.Column != cell.Column)
            {
                var previous = grid.CurrentCell?.Column?.Index ?? 0;
                var key = previous > column ? PhysicalKey.ArrowLeft : PhysicalKey.ArrowRight;
                window.KeyPressQwerty(key, RawInputModifiers.None);
                RefreshKeyboardGrid(window);
                Assert.NotEqual(previous, grid.CurrentCell?.Column?.Index);
            }
        }
        else
        {
            var point = Assert.NotNull(cell.TranslatePoint(new Point(10, cell.Bounds.Height / 2), window));
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left, modifiers);
            window.MouseUp(point, MouseButton.Left, modifiers);
            RefreshKeyboardGrid(window);
        }
        Assert.Same(cell, grid.CurrentCell);
        Assert.True(cell.Focus());
        return cell;
    }

    private sealed class AsyncEditorProvider(Func<DataGridDynamicEditorContext, Task<Control?>> createEditor)
        : IDataGridDynamicEditorProvider
    {
        public async Task<Control?> CreateEditorAsync(DataGridDynamicEditorContext context, CancellationToken cancellationToken)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            return await createEditor(context);
        }
    }

    [Theory]
    [InlineData("ComboBox", null)]
    [InlineData("ComboBox", 15d)]
    [InlineData("LineEdit", null)]
    [InlineData("AutoComplete", null)]
    [InlineData("Select", null)]
    public async Task DynamicEditorUsesBorderlessCellStyleAndCommits(string editorKind, double? fontSize)
    {
        await headless.Session.Dispatch(() =>
        {
            var item = new WhereClauseDto { Values = "A", Comparator = "IN", HasCodeListValues = true };
            item.Terms.Add(new AtomUI.Desktop.Controls.SelectOption { Header = "A", Content = "A" });
            item.Terms.Add(new AtomUI.Desktop.Controls.SelectOption { Header = "B", Content = "B" });
            item.SyncValueAndSelection();
            var whereClauseProvider = new WhereClauseEditorViewModel(null!, null!);
            var dynamicColumn = new DataGridDynamicColumn
            {
                Binding = new Binding(nameof(WhereClauseDto.Values)),
                Width = new GridLength(160),
                EditorProvider = new AsyncEditorProvider(context => editorKind == "Select"
                    ? whereClauseProvider.CreateEditorAsync(context, CancellationToken.None)
                    : Task.FromResult<Control?>(editorKind switch
                    {
                        "ComboBox" => CreateComboBox(),
                        "LineEdit" => new AtomLineEdit(),
                        "AutoComplete" => new AtomAutoComplete(),
                        _ => throw new ArgumentOutOfRangeException(nameof(editorKind))
                    }))
            };
            var standardColumn = new DataGridComboBoxColumn
            {
                Binding = new Binding(nameof(WhereClauseDto.Values)),
                ItemsSource = new[] { "A", "B" },
                Width = new GridLength(160)
            };
            if (fontSize is { } size)
                standardColumn.FontSize = size;
            var grid = new DataGrid { IsSearchBarVisible = false, RowHeight = 44, ItemsSource = new[] { item } };
            grid.Columns.Add(dynamicColumn);
            grid.Columns.Add(standardColumn);
            var window = new Window { Width = 520, Height = 300, Content = grid };
            window.Show();
            try
            {
                Refresh();
                var cell = FindCell(dynamicColumn);
                grid.BeginEdit(cell);
                var host = Assert.IsAssignableFrom<ContentControl>(cell.ContentControl);
                var loading = Assert.IsType<AtomLineEdit>(host.Content);
                Assert.False(loading.IsEnabled);
                Assert.Equal(InputControlStyleVariant.Borderless, loading.StyleVariant);
                Refresh();

                var control = Assert.IsAssignableFrom<Control>(host.Content);
                Assert.NotSame(loading, control);
                Assert.Equal(InputControlStyleVariant.Borderless,
                    Assert.IsAssignableFrom<IInputControlStyleVariantAware>(control).StyleVariant);
                Assert.Equal(VerticalAlignment.Stretch, control.VerticalAlignment);
                Assert.Equal(HorizontalAlignment.Stretch, control.HorizontalAlignment);
                Assert.Equal(new Thickness(0), control.Margin);

                switch (control)
                {
                    case AtomComboBox combo:
                        Assert.Equal("A", combo.SelectedItem);
                        Assert.True(combo.IsDropDownOpen);
                        Assert.Equal(new Thickness(0), combo.BorderThickness);
                        Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(combo.Background).Color);
                        var comboSize = combo.Bounds.Size;
                        var valuesBeforeCommit = new List<string?>();
                        grid.CellEditEnding += (_, args) =>
                        {
                            if (args.EditAction == DataGridEditAction.Commit)
                                valuesBeforeCommit.Add(item.Values);
                        };
                        ClickComboOption(combo, 1);
                        Refresh();
                        Assert.Equal("A", Assert.Single(valuesBeforeCommit));
                        Assert.False(cell.IsEditing);
                        Assert.Equal("B", item.Values);

                        var standardCell = FindCell(standardColumn);
                        grid.BeginEdit(standardCell);
                        Refresh();
                        var standard = Assert.IsAssignableFrom<AtomComboBox>(standardCell.ContentControl);
                        Assert.Equal(standard.StyleVariant, combo.StyleVariant);
                        Assert.Equal(standard.FontSize, combo.FontSize);
                        Assert.Equal(standard.MinHeight, combo.MinHeight);
                        Assert.Equal(standard.Bounds.Size, comboSize);
                        break;
                    case AtomLineEdit line:
                        Assert.Equal("A", line.Text);
                        line.Text = "B";
                        break;
                    case AtomAutoComplete autoComplete:
                        var input = Assert.Single(autoComplete.GetVisualDescendants().OfType<AtomLineEdit>(),
                            lineEdit => lineEdit.Name == "PART_TextBox");
                        Assert.Equal(InputControlStyleVariant.Borderless, input.StyleVariant);
                        Assert.Equal(VerticalAlignment.Stretch, input.VerticalAlignment);
                        Assert.Equal("A", autoComplete.Value);
                        autoComplete.Value = "B";
                        break;
                    case AtomSelect select:
                        Assert.Equal("Multiple", select.Mode.ToString());
                        Assert.Same(item.Terms[0], Assert.Single(select.SelectedOptions!));
                        select.SelectedOptions = [item.Terms[1]];
                        Assert.Same(item.Terms[1], Assert.Single(item.SelectedTerms!));
                        break;
                    default:
                        throw new InvalidOperationException($"Unexpected editor: {control.GetType()}");
                }

                grid.CommitEdit();
                Assert.False(cell.IsEditing);
                Assert.Equal("B", item.Values);
            }
            finally
            {
                window.Close();
            }

            AtomComboBox CreateComboBox()
            {
                var comboBox = new AtomComboBox { ItemsSource = new[] { "A", "B" } };
                comboBox.Bind(fontSize == null ? (AvaloniaProperty)AtomComboBox.SelectedItemProperty : AtomComboBox.SelectedValueProperty,
                    new Binding(nameof(WhereClauseDto.Values)) { Source = item, Mode = BindingMode.TwoWay });
                if (fontSize is { } size)
                    comboBox.FontSize = size;
                return comboBox;
            }

            DataGridCell FindCell(DataGridColumn column) => Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>(),
                cell => ReferenceEquals(cell.Column, column) && ReferenceEquals(cell.DataItem, item));

            void Refresh()
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public Task ComboBoxSelectedValueCommitsOnceAndIgnoresDismissedEditors() =>
        headless.Session.Dispatch(() =>
        {
            var item = new WhereClauseDto { Values = "A", Comparator = "EQ" };
            var column = new DataGridComboBoxColumn
            {
                Binding = CompiledBinding.Create<WhereClauseDto, string?>(row => row.Values),
                SelectedValueBinding = CompiledBinding.Create<CodeDescriptionOption, string>(option => option.Code),
                ItemsSource = new CodeDescriptionOption[] { new("A", "Option A"), new("B", "Option B") },
            };
            var readOnlyColumn = new DataGridComboBoxColumn { IsReadOnly = true, Binding = column.Binding, ItemsSource = column.ItemsSource };
            var grid = new DataGrid { SelectionUnit = DataGridSelectionUnit.Cell, ItemsSource = new[] { item } };
            grid.Columns.Add(column);
            grid.Columns.Add(readOnlyColumn);
            grid.Columns.Add(new DataGridTextColumn { Binding = new Binding(nameof(WhereClauseDto.Comparator)) });
            var window = new Window { Width = 520, Height = 300, Content = grid };
            window.Show();
            try
            {
                RefreshKeyboardGrid(window);
                var cell = Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>(), cell => cell.Column == column);
                var readOnly = Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>(), cell => cell.Column == readOnlyColumn);
                grid.BeginEdit(readOnly);
                Assert.False(readOnly.IsEditing);

                var dismissed = OpenEditor();
                dismissed.IsDropDownOpen = false;
                item.Comparator = "IN";
                RefreshKeyboardGrid(window);
                Assert.False(cell.IsEditing);
                Assert.Equal("IN", item.Comparator);
                Assert.False(grid.CanUndo);

                var oldEditor = OpenEditor();
                oldEditor.IsDropDownOpen = false;
                grid.CancelEdit();
                var editor = OpenEditor(); // Process the old close notification with a new editor active on the same cell.
                Assert.NotSame(oldEditor, editor);
                Assert.False(grid.CanUndo);

                var valuesBeforeCommit = new List<string?>();
                grid.CellEditEnding += (_, args) =>
                {
                    if (args.EditAction == DataGridEditAction.Commit)
                        valuesBeforeCommit.Add(item.Values);
                };
                item.Comparator = "NE"; // This change is independent of the upcoming combo commit.
                ClickComboOption(editor, 1);
                RefreshKeyboardGrid(window);
                Assert.Equal("A", Assert.Single(valuesBeforeCommit));
                Assert.False(cell.IsEditing);
                Assert.Equal("B", item.Values);
                Assert.True(grid.CanUndo);
                grid.Undo();
                Assert.Equal("A", item.Values);
                Assert.Equal("NE", item.Comparator);
                Assert.False(grid.CanUndo);
                grid.Redo();
                Assert.Equal("B", item.Values);

                AtomComboBox OpenEditor()
                {
                    grid.BeginEdit(cell);
                    RefreshKeyboardGrid(window);
                    var editor = Assert.IsAssignableFrom<AtomComboBox>(cell.ContentControl);
                    Assert.True(editor.IsDropDownOpen);
                    Assert.Equal("A", editor.SelectedValue);
                    return editor;
                }
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);

    [Fact]
    public Task ComboBoxDismissalDoesNotWriteAndAnExplicitEmptyChoiceDoes() =>
        headless.Session.Dispatch(() =>
        {
            var item = new WhereClauseDto { Values = "Not in list" };
            var grid = new DataGrid
            {
                ItemsSource = new[] { item }, SelectionUnit = DataGridSelectionUnit.Cell,
                CornerRadius = new CornerRadius(0), IsSearchBarVisible = false
            };
            grid.Columns.Add(new DataGridComboBoxColumn
            {
                Binding = new Binding(nameof(WhereClauseDto.Values)), ItemsSource = new[] { string.Empty, "A" },
                Width = new GridLength(160)
            });
            grid.Columns.Add(new DataGridTextColumn { Binding = new Binding(nameof(WhereClauseDto.Comparator)), Width = new GridLength(160) });
            var window = new Window { Width = 520, Height = 300, Content = grid };
            var actions = new List<DataGridEditAction>();
            grid.CellEditEnding += (_, args) => actions.Add(args.EditAction);
            window.Show();
            try
            {
                RefreshKeyboardGrid(window);
                var cell = Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>(), cell => cell.Column == grid.Columns[0]);
                var other = Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>(), cell => cell.Column == grid.Columns[1]);

                Assert.Equal(-1, Open().SelectedIndex);
                var point = Assert.NotNull(other.TranslatePoint(new Point(other.Bounds.Width / 2, other.Bounds.Height / 2), window));
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                RefreshKeyboardGrid(window);
                Assert.False(cell.IsEditing);
                Assert.Equal("Not in list", item.Values);

                item.Values = "A";
                var combo = Open();
                item.Values = null; // An unrelated model update must not turn dismissal into a commit.
                Assert.Equal("A", combo.SelectedItem);
                combo.IsDropDownOpen = false;
                RefreshKeyboardGrid(window);
                Assert.False(cell.IsEditing);
                Assert.Null(item.Values);
                Assert.False(grid.CanUndo);

                combo = Open();
                Assert.Equal(-1, combo.SelectedIndex);
                ClickComboOption(combo, 0);
                RefreshKeyboardGrid(window);
                Assert.False(cell.IsEditing);
                Assert.Equal(string.Empty, item.Values);
                Assert.True(grid.CanUndo);

                combo = Open();
                Assert.Equal(0, combo.SelectedIndex);
                ClickComboOption(combo, 0);
                RefreshKeyboardGrid(window);
                Assert.False(cell.IsEditing);
                Assert.Equal([DataGridEditAction.Cancel, DataGridEditAction.Cancel, DataGridEditAction.Commit, DataGridEditAction.Cancel], actions);
                grid.Undo();
                Assert.Null(item.Values);
                Assert.False(grid.CanUndo);

                AtomComboBox Open()
                {
                    grid.BeginEdit(cell);
                    RefreshKeyboardGrid(window);
                    var editor = Assert.IsAssignableFrom<AtomComboBox>(cell.ContentControl);
                    Assert.True(editor.IsDropDownOpen);
                    return editor;
                }
            }
            finally { window.Close(); }
        }, CancellationToken.None);

    private static void ClickComboOption(AtomComboBox combo, int index)
    {
        var option = Assert.IsAssignableFrom<AtomUI.Desktop.Controls.ComboBoxItem>(combo.ContainerFromIndex(index));
        var root = TopLevel.GetTopLevel(option);
        Assert.NotNull(root);
        var point = Assert.NotNull(option.TranslatePoint(new Point(option.Bounds.Width / 2, option.Bounds.Height / 2), root));
        root.MouseMove(point);
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
        Assert.False(combo.IsDropDownOpen);
    }

    [Fact]
    public async Task LazyValidationCardRendersPerItemSeverityAndPropertyScopedErrorsAvoidUnrelatedColumns()
    {
        var item = new CountingValidatedRow { Col1 = "Bad", Col2 = "Ok" };
        item.SetErrors(
            nameof(CountingValidatedRow.Col1),
            new DataGridValidationResult("[SD0020] Exceeds 8 chars", DataGridValidationSeverity.Error),
            new DataGridValidationResult("[SD1021] Leading space", DataGridValidationSeverity.Warning));

        await headless.Session.Dispatch(() =>
        {
            var grid = new DataGrid { IsSearchBarVisible = false, ItemsSource = new[] { item } };
            grid.Columns.Add(new DataGridTextColumn { Header = "Col1", Binding = new Binding(nameof(CountingValidatedRow.Col1)), Width = new GridLength(160) });
            grid.Columns.Add(new DataGridTextColumn { Header = "Col2", Binding = new Binding(nameof(CountingValidatedRow.Col2)), Width = new GridLength(160) });

            var window = new Window { Width = 500, Height = 300, Content = grid };
            window.Show();
            try
            {
                Refresh();

                var col1Cell = Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>(), c => c.Column?.Header as string == "Col1");
                Assert.Equal(DataGridValidationSeverity.Error, col1Cell.ValidationSeverity);
                Assert.False(col1Cell.IsValid);
                Assert.False(grid.IsValid);

                Assert.Null(grid.ValidationCardPopup);
                grid.ShowValidationCard(col1Cell, immediate: true);
                Refresh();
                var popup = grid.ValidationCardPopup;
                Assert.NotNull(popup);
                Assert.True(popup.IsOpen);
                var surface = Assert.IsType<Border>(popup.Surface);
                var badges = surface.GetVisualDescendants().OfType<SelectableTextBlock>().ToArray();
                var errorBadge = Assert.Single(badges, t => t.Text == "SD0020");
                var warningBadge = Assert.Single(badges, t => t.Text == "SD1021");
                Assert.Equal(ThemeBrushes.ErrorText, errorBadge.Foreground);
                Assert.Equal(ThemeBrushes.WarningText, warningBadge.Foreground);
                Assert.Contains(badges, text => text.Text == "Exceeds 8 chars");
                Assert.Contains(badges, text => text.Text == "Leading space");

                // Property-scoped ErrorsChanged on Col1 must NOT re-query Col2!
                item.GetErrorsCallCounts.Clear();
                item.SetErrors(nameof(CountingValidatedRow.Col1),
                    new DataGridValidationResult("[SD1021] Warning only", DataGridValidationSeverity.Warning));
                Refresh();

                Assert.True(item.GetErrorsCallCounts.GetValueOrDefault(nameof(CountingValidatedRow.Col1)) >= 1);
                Assert.Equal(0, item.GetErrorsCallCounts.GetValueOrDefault(nameof(CountingValidatedRow.Col2)));
                Assert.Equal(DataGridValidationSeverity.Warning, col1Cell.ValidationSeverity);
                Assert.False(popup.IsOpen);
                Assert.Null(popup.Surface);
                Assert.True(col1Cell.IsValid);
                Assert.True(grid.IsValid);

                // Switching to a non-INotifyDataErrorInfo row clears stale validation on recycled row/cell
                grid.ItemsSource = new[] { new PlainRow("Clean1", "Clean2") };
                Refresh();
                var plainRow = Assert.Single(grid.GetVisualDescendants().OfType<DataGridRow>(), r => r.IsVisible);
                var plainCol1 = Assert.Single(plainRow.Cells, c => c.Column?.Header as string == "Col1");
                Assert.True(plainRow.IsValid);
                Assert.Equal(DataGridValidationSeverity.None, plainRow.ValidationSeverity);
                Assert.Equal(DataGridValidationSeverity.None, plainCol1.ValidationSeverity);
                Assert.False(plainCol1.CanShowValidationCard);
            }
            finally
            {
                window.Close();
            }

            // Detaching from visual tree unsubscribes all ErrorsChanged handlers (no memory leak)
            Assert.Equal(0, item.SubscriberCount);

            void Refresh()
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public Task ValidationCardAllowsHoverAndDragCopyWithoutChangingGridSelection() =>
        headless.Session.Dispatch(async () =>
        {
            const string message = "Decoded values must be all empty or all exist";
            var rows = Enumerable.Range(0, 60).Select(i => new CountingValidatedRow { Col1 = $"Row {i}" }).ToArray();
            rows[0].SetErrors(nameof(CountingValidatedRow.Col1), new DataGridValidationResult(message, DataGridValidationSeverity.Error));
            rows[1].SetErrors(nameof(CountingValidatedRow.Col1),
                Enumerable.Range(1, 20).Select(i => new DataGridValidationResult($"Second row warning {i}",
                    DataGridValidationSeverity.Warning)).ToArray());
            var grid = new DataGrid
            {
                IsSearchBarVisible = false, RowHeight = 32, SelectionUnit = DataGridSelectionUnit.Cell,
                ItemsSource = rows, CornerRadius = new CornerRadius(0),
            };
            grid.Columns.Add(new DataGridTextColumn { Header = "Value", Binding = new Binding(nameof(CountingValidatedRow.Col1)), Width = new GridLength(240) });
            var window = new Window { Width = 520, Height = 320, Content = grid };
            window.Show();
            try
            {
                RefreshKeyboardGrid(window);
                var first = Cell(0);
                var second = Cell(1);
                var selected = SelectCell(window, grid, 2, 0);
                var blank = new Point(window.ClientSize.Width - 40, window.ClientSize.Height / 2);

                // Briefly passing across an invalid cell does not construct the card.
                var hover = PointIn(first, new Point(45, 16));
                window.MouseMove(hover);
                window.MouseMove(blank);
                await Task.Delay(350);
                Assert.Null(grid.ValidationCardPopup);

                window.MouseMove(hover);
                Assert.Null(grid.ValidationCardPopup);
                await WaitUntil(() => grid.ValidationCardPopup?.IsOpen == true);
                RefreshKeyboardGrid(window);
                var popup = grid.ValidationCardPopup;
                Assert.NotNull(popup);
                var text = Message(popup.Surface);
                Assert.Equal(message, text.Text);

                // Passing through the small gap into the card cancels the delayed close.
                window.MouseMove(PointIn(first, new Point(45, first.Bounds.Height + 1)));
                var start = TextPoint(text, 0);
                window.MouseMove(start);
                await Task.Delay(350);
                Assert.True(popup.IsOpen);
                Assert.Same(text, window.InputHitTest(start));
                Assert.True(text.IsPointerOver);

                window.MouseDown(start, MouseButton.Left);
                Assert.True(text.IsFocused);
                var end = TextPoint(text, 14);
                Assert.NotEqual(start, end);
                window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                window.MouseUp(end, MouseButton.Left);
                Assert.Equal("Decoded values", text.SelectedText);
                Assert.Same(ThemeBrushes.Selected, text.SelectionBrush);
                var clipboard = Assert.IsAssignableFrom<IClipboard>(window.Clipboard);
                await clipboard.SetTextAsync("not copied yet");
                window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
                Assert.Equal("Decoded values", await clipboard.TryGetTextAsync());
                window.KeyTextInput("x");
                Assert.Same(selected, grid.CurrentCell);
                Assert.False(selected.IsEditing);
                Assert.Equal("Row 2", rows[2].Col1);

                // Escape must not reopen a card for the invalid cell exposed under the stationary pointer.
                Assert.True(text.IsFocused);
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                Assert.False(popup.IsOpen);
                Assert.True(selected.IsFocused);
                RefreshKeyboardGrid(window);
                Assert.Contains(window.InputHitTest(end) is Visual hit ? hit.GetSelfAndVisualAncestors() : [],
                    visual => ReferenceEquals(visual, second));
                await Task.Delay(350);
                Assert.False(popup.IsOpen);

                // A real move within that cell resumes hover. An indicator click can still select the cell.
                window.MouseMove(end + new Vector(1, 0));
                await WaitUntil(() => popup.IsOpen);
                Assert.Same(second, popup.PlacementTarget);
                window.MouseMove(blank);
                await WaitUntil(() => !popup.IsOpen);

                // Text focus lets Ctrl+C copy, but should not pin the card after the pointer leaves.
                text = await HoverFirstMessage();
                start = TextPoint(text, 0);
                end = TextPoint(text, 14);
                window.MouseMove(start);
                window.MouseDown(start, MouseButton.Left);
                window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                window.MouseUp(end, MouseButton.Left);
                Assert.Equal("Decoded values", text.SelectedText);
                Assert.True(text.IsFocused);
                window.MouseMove(hover);
                await Task.Delay(350);
                Assert.True(popup.IsOpen);
                window.MouseMove(blank);
                await WaitUntil(() => !popup.IsOpen);
                Assert.True(selected.IsFocused);

                // A drag can cross the edge without closing the card until the button is released.
                text = await HoverFirstMessage();
                start = TextPoint(text, 0);
                window.MouseMove(start);
                window.MouseDown(start, MouseButton.Left);
                window.MouseMove(blank, RawInputModifiers.LeftMouseButton);
                await Task.Delay(350);
                Assert.True(popup.IsOpen);
                window.MouseUp(blank, MouseButton.Left);
                await WaitUntil(() => !popup.IsOpen);
                Assert.True(selected.IsFocused);

                Click(PointIn(second, new Point(12, 16)));
                RefreshKeyboardGrid(window);
                Assert.Same(popup, grid.ValidationCardPopup);
                Assert.Same(second, popup.PlacementTarget);
                Assert.Same(second, grid.CurrentCell);
                Assert.False(second.IsEditing);
                var scroll = Assert.IsType<Avalonia.Controls.ScrollViewer>(Assert.IsType<Border>(popup.Surface).Child);
                Assert.Contains(scroll.GetVisualDescendants().OfType<SelectableTextBlock>(), t => t.Text == "Second row warning 1");
                Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
                var scrollPoint = PointIn(scroll, new Point(20, 20));
                window.MouseMove(scrollPoint);
                window.MouseWheel(scrollPoint, new Vector(0, -1));
                RefreshKeyboardGrid(window);
                Assert.True(scroll.Offset.Y > 0);
                Assert.Equal(0, grid.VerticalOffset);
                Assert.True(popup.IsOpen);

                window.MouseMove(blank);
                await WaitUntil(() => !popup.IsOpen);
                Click(PointIn(second, new Point(12, 16)));
                RefreshKeyboardGrid(window);
                Click(blank);
                Assert.False(popup.IsOpen);

                // Touch opens the card without hover, and lifting a finger inside is not a mouse exit.
                Tap(PointIn(first, new Point(12, 16)));
                Assert.True(popup.IsOpen);
                RefreshKeyboardGrid(window);
                Tap(TextPoint(Message(popup.Surface), 0));
                await Task.Delay(350);
                Assert.True(popup.IsOpen);
                Tap(blank);
                Assert.False(popup.IsOpen);

                // A card over another row must not swallow Escape from an active editor.
                grid.BeginEdit(selected);
                Assert.True(selected.IsEditing);
                grid.ShowValidationCard(first, immediate: true);
                Assert.True(popup.IsOpen);
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                Assert.False(selected.IsEditing);
                Assert.False(popup.IsOpen);

                Click(PointIn(second, new Point(12, 16)));
                Assert.True(popup.IsOpen);
                window.MouseWheel(blank, new Vector(0, -6));
                RefreshKeyboardGrid(window);
                Assert.True(grid.VerticalOffset > 0);
                Assert.False(popup.IsOpen);
                Assert.Null(popup.PlacementTarget);
                Assert.Null(popup.Surface);
                return true;

                async Task<SelectableTextBlock> HoverFirstMessage()
                {
                    window.MouseMove(hover);
                    await WaitUntil(() => popup.IsOpen);
                    RefreshKeyboardGrid(window);
                    Assert.Same(first, popup.PlacementTarget);
                    return Message(popup.Surface);
                }

                DataGridCell Cell(int index) => Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>(),
                    cell => ReferenceEquals(cell.DataItem, rows[index]));

                static SelectableTextBlock Message(Control? surface) =>
                    Assert.Single(Assert.IsType<Border>(surface).GetVisualDescendants().OfType<SelectableTextBlock>());

                Point PointIn(Control control, Point point) => Assert.NotNull(control.TranslatePoint(point, window));

                Point TextPoint(SelectableTextBlock control, int index)
                {
                    var position = control.TextLayout.HitTestTextPosition(index);
                    return PointIn(control, new Point(position.X + 0.1, position.Center.Y));
                }

                void Click(Point point)
                {
                    window.MouseMove(point);
                    window.MouseDown(point, MouseButton.Left);
                    window.MouseUp(point, MouseButton.Left);
                }

                void Tap(Point point)
                {
                    using var contact = window.TouchBegin(point);
                    window.TouchEnd(contact, point);
                }

                static async Task WaitUntil(Func<bool> condition)
                {
                    for (var i = 0; i < 100 && !condition(); i++)
                        await Task.Delay(20);
                    Assert.True(condition());
                }
            }
            finally { window.Close(); }
        }, CancellationToken.None);

    [Fact]
    public async Task GridIsValidRemainsAccurateWhenErroredRowScrollsOutOfViewportAndDetachUnsubscribes()
    {
        var rows = Enumerable.Range(0, 60)
            .Select(i => new CountingValidatedRow { Col1 = $"R{i}", Col2 = $"V{i}" })
            .ToArray();
        rows[0].SetErrors(nameof(CountingValidatedRow.Col1),
            new DataGridValidationResult("[SD0002] Required", DataGridValidationSeverity.Error));

        await headless.Session.Dispatch(() =>
        {
            var grid = new DataGrid { IsSearchBarVisible = false, RowHeight = 32, ItemsSource = rows };
            grid.Columns.Add(new DataGridTextColumn { Header = "Col1", Binding = new Binding(nameof(CountingValidatedRow.Col1)), Width = new GridLength(160) });
            grid.Columns.Add(new DataGridTextColumn { Header = "Col2", Binding = new Binding(nameof(CountingValidatedRow.Col2)), Width = new GridLength(160) });

            var window = new Window { Width = 500, Height = 260, Content = grid };
            window.Show();
            try
            {
                Refresh();
                Assert.False(grid.IsValid);
                Assert.True(rows[0].SubscriberCount > 0);

                // Scroll far past row 0 so row 0 is recycled out of viewport -> grid.IsValid must STILL be false!
                grid.SetVerticalOffset(1500);
                Refresh();
                Assert.Equal(0, rows[0].SubscriberCount);
                Assert.False(grid.IsValid);

                // Clear row 0's error and re-evaluate -> grid.IsValid becomes true
                rows[0].SetErrors(nameof(CountingValidatedRow.Col1));
                grid.UpdateGridValidationState();
                Assert.True(grid.IsValid);
            }
            finally
            {
                window.Close();
            }

            // Every subscribed item must be unsubscribed after window close / visual tree detach
            Assert.All(rows, r => Assert.Equal(0, r.SubscriberCount));

            void Refresh()
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
        }, CancellationToken.None);
    }
}
