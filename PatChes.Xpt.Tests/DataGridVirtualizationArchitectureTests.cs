using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PatChes.Controls.DataGrid;
using PatChes.Controls.DataGrid.Searching;
using AtomContextMenu = AtomUI.Desktop.Controls.ContextMenu;
using AtomLineEdit = AtomUI.Desktop.Controls.LineEdit;
using AtomMenuItem = AtomUI.Desktop.Controls.MenuItem;
using DataGrid = PatChes.Controls.DataGrid.DataGrid;
using DataGridCell = PatChes.Controls.DataGrid.DataGridCell;
using DataGridColumnHeader = PatChes.Controls.DataGrid.DataGridColumnHeader;
using DataGridRow = PatChes.Controls.DataGrid.DataGridRow;
using DataGridTextColumn = PatChes.Controls.DataGrid.DataGridTextColumn;
using Window = AtomUI.Desktop.Controls.Window;

namespace PatChes.Xpt.Tests;

[Collection(HeadlessUiCollection.Name)]
public sealed class DataGridVirtualizationArchitectureTests(TrialDesignHeadlessFixture headless)
{
    private sealed class TrackedRow : INotifyPropertyChanged
    {
        private string _name = "";
        private string _category = "A";
        private string _tag = "OK";
        private int _value;
        private string _date = "2026-01-15";
        private string _duration = "P10D";
        private PropertyChangedEventHandler? _propertyChanged;

        public int SubscriberCount => _propertyChanged?.GetInvocationList().Length ?? 0;

        public event PropertyChangedEventHandler? PropertyChanged
        {
            add => _propertyChanged += value;
            remove => _propertyChanged -= value;
        }

        public string Name
        {
            get => _name;
            set => SetField(ref _name, value);
        }

        public string Category
        {
            get => _category;
            set => SetField(ref _category, value);
        }

        public string Tag
        {
            get => _tag;
            set => SetField(ref _tag, value);
        }

        public int Value
        {
            get => _value;
            set => SetField(ref _value, value);
        }

        public string Date
        {
            get => _date;
            set => SetField(ref _date, value);
        }

        public string Duration
        {
            get => _duration;
            set => SetField(ref _duration, value);
        }

        private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
                return;
            field = value;
            _propertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    [Fact]
    public async Task StandardColumnsRenderWithZeroBodyRowOrCellControlsAndZeroHostedTemplates()
    {
        var rows = Enumerable.Range(0, 500)
            .Select(i => new TrackedRow { Name = $"Item {i}", Category = i % 2 == 0 ? "A" : "B", Tag = "INFO", Value = i })
            .ToArray();

        await headless.Session.Dispatch(() =>
        {
            var grid = new DataGrid
            {
                IsSearchBarVisible = false,
                RowHeight = 32,
                ColumnHeaderHeight = 34,
                LeftFrozenColumnCount = 1,
                RightFrozenColumnCount = 1,
                ItemsSource = rows,
            };
            grid.Columns.Add(new DataGridCheckBoxColumn { Width = new GridLength(40) });
            grid.Columns.Add(new DataGridTextColumn { Header = "Name", Binding = new Binding(nameof(TrackedRow.Name)), Width = new GridLength(140) });
            grid.Columns.Add(new DataGridNumericUpDownColumn { Header = "Value", Binding = new Binding(nameof(TrackedRow.Value)), Width = new GridLength(90) });
            grid.Columns.Add(new DataGridComboBoxColumn { Header = "Cat", Binding = new Binding(nameof(TrackedRow.Category)), ItemsSource = new[] { "A", "B" }, Width = new GridLength(90) });
            grid.Columns.Add(new DataGridAutoCompleteColumn { Header = "Auto", Binding = new Binding(nameof(TrackedRow.Name)), Width = new GridLength(120) });
            grid.Columns.Add(new DataGridTagColumn { Header = "Tag", Binding = new Binding(nameof(TrackedRow.Tag)), Width = new GridLength(90) });
            grid.Columns.Add(new DataGridIso8601DateColumn { Header = "Date", Binding = new Binding(nameof(TrackedRow.Date)), Width = new GridLength(120) });
            grid.Columns.Add(new DataGridIso8601DurationColumn { Header = "Dur", Binding = new Binding(nameof(TrackedRow.Duration)), Width = new GridLength(110) });

            var window = new Window { Width = 640, Height = 360, Content = grid };
            window.Show();
            try
            {
                Pump(window);

                // Display mode uses purely self-drawn DataGridCellsLayer regions: zero DataGridRow / DataGridCell controls.
                Assert.Empty(grid.GetVisualDescendants().OfType<DataGridRow>());
                Assert.Empty(grid.GetVisualDescendants().OfType<DataGridCell>());
                Assert.Equal(0, grid.HostedTemplateControlCount);
                Assert.Equal(3, grid.GetVisualDescendants().OfType<DataGridCellsLayer>().Count());

                // Only visible rows + overscan are subscribed for INotifyPropertyChanged (not all 500).
                var tracked = grid.VisibleTrackedRowCount;
                Assert.InRange(tracked, 5, 30);
                Assert.Equal(1, rows[0].SubscriberCount);
                Assert.Equal(0, rows[499].SubscriberCount);

                // Scroll to the middle: offscreen top rows unsubscribe, newly visible rows subscribe.
                grid.SetVerticalOffset(200 * 32);
                Pump(window);
                Assert.Empty(grid.GetVisualDescendants().OfType<DataGridRow>());
                Assert.Empty(grid.GetVisualDescendants().OfType<DataGridCell>());
                Assert.Equal(0, rows[0].SubscriberCount);
                Assert.Equal(1, rows[202].SubscriberCount);
                Assert.Equal(0, rows[499].SubscriberCount);
            }
            finally
            {
                window.Close();
            }

            // Visual tree detach unsubscribes every row and clears text caches.
            Assert.All(rows, r => Assert.Equal(0, r.SubscriberCount));
            Assert.Equal(0, grid.CachedTextLayoutCount);
        }, CancellationToken.None);
    }

    [Fact]
    public async Task HybridTemplateLayerHostsOnlyVisibleTemplateCellsAndRecyclesOnScroll()
    {
        var rows = Enumerable.Range(0, 300)
            .Select(i => new TrackedRow { Name = $"Row {i}", Tag = $"T{i}" })
            .ToArray();

        await headless.Session.Dispatch(() =>
        {
            var createdControls = 0;
            var grid = new DataGrid
            {
                IsSearchBarVisible = false,
                RowHeight = 32,
                ColumnHeaderHeight = 34,
                ItemsSource = rows,
            };
            grid.Columns.Add(new DataGridTextColumn { Header = "Name", Binding = new Binding(nameof(TrackedRow.Name)), Width = new GridLength(140) });
            grid.Columns.Add(new DataGridTemplateColumn
            {
                Header = "Badge",
                Width = new GridLength(140),
                CellTemplate = new FuncDataTemplate<TrackedRow>((item, _) =>
                {
                    createdControls++;
                    var tb = new TextBlock();
                    tb.Bind(TextBlock.TextProperty, new Binding(nameof(TrackedRow.Tag)));
                    return tb;
                })
            });

            var window = new Window { Width = 480, Height = 300, Content = grid };
            window.Show();
            try
            {
                Pump(window);

                // Zero DataGridRow/DataGridCell in body; only visible template cells are hosted.
                Assert.Empty(grid.GetVisualDescendants().OfType<DataGridRow>());
                Assert.Empty(grid.GetVisualDescendants().OfType<DataGridCell>());
                var initialHosted = grid.HostedTemplateControlCount;
                Assert.InRange(initialHosted, 5, 25);
                var initialCreated = createdControls;
                Assert.Equal(initialHosted, initialCreated);

                Assert.True(grid.TryGetHostedDisplayControl(0, 1, out var firstHosted));
                Assert.Equal("T0", Assert.IsType<TextBlock>(firstHosted).Text);

                // Scroll through multiple pages: controls are recycled from pool instead of allocating 300 controls.
                for (var page = 1; page <= 10; page++)
                {
                    grid.SetVerticalOffset(page * 240);
                    Pump(window);
                }

                Assert.InRange(grid.HostedTemplateControlCount, 5, 25);
                Assert.True(createdControls <= initialCreated + 16,
                    $"Expected pooled template reuse, but created {createdControls} controls (initial {initialCreated}).");
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task SingleActiveEditorSurvivesScrollingOutOfViewportAndCommitsBackCleanly()
    {
        var rows = Enumerable.Range(0, 200)
            .Select(i => new TrackedRow { Name = $"Initial {i}", Value = i })
            .ToArray();

        await headless.Session.Dispatch(() =>
        {
            var grid = new DataGrid
            {
                IsSearchBarVisible = false,
                RowHeight = 32,
                ColumnHeaderHeight = 34,
                SelectionUnit = DataGridSelectionUnit.Cell,
                ItemsSource = rows,
            };
            grid.Columns.Add(new DataGridTextColumn { Header = "Name", Binding = new Binding(nameof(TrackedRow.Name)), Width = new GridLength(180) });
            grid.Columns.Add(new DataGridTextColumn { Header = "Tag", Binding = new Binding(nameof(TrackedRow.Tag)), Width = new GridLength(120) });

            var window = new Window { Width = 500, Height = 300, Content = grid };
            window.Show();
            try
            {
                Pump(window);
                Assert.Empty(grid.GetVisualDescendants().OfType<DataGridCell>());

                // Enter edit mode on row 0, col 0 -> creates single active DataGridCell in DataGridEditorLayer.
                Assert.True(grid.BeginEdit(0, 0));
                Pump(window);
                Assert.True(grid.IsEditing);
                Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>());
                var editor = Assert.IsAssignableFrom<AtomLineEdit>(grid.ActiveEditor);
                editor.Text = "Edited While Scrolled";

                // Scroll far away so row 0 is completely offscreen -> edit session MUST survive!
                grid.SetVerticalOffset(120 * 32);
                Pump(window);
                Assert.True(grid.IsEditing);
                Assert.Same(editor, grid.ActiveEditor);
                Assert.Equal("Edited While Scrolled", editor.Text);
                Assert.Equal("Initial 0", rows[0].Name);

                // Scroll back and commit -> writes edited value and detaches single editor cell.
                grid.SetVerticalOffset(0);
                Pump(window);
                Assert.True(grid.IsEditing);
                grid.CommitEdit();
                Pump(window);

                Assert.False(grid.IsEditing);
                Assert.Equal("Edited While Scrolled", rows[0].Name);
                Assert.Empty(grid.GetVisualDescendants().OfType<DataGridCell>());
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task ThreeRegionFrozenLayoutAndHeaderVirtualizationStayAlignedAcrossScroll()
    {
        var rows = Enumerable.Range(0, 20)
            .Select(i => new TrackedRow { Name = $"Row {i}", Tag = $"Tag {i}", Category = $"C{i}" })
            .ToArray();

        await headless.Session.Dispatch(() =>
        {
            var grid = new DataGrid
            {
                IsSearchBarVisible = false,
                RowHeight = 32,
                ColumnHeaderHeight = 34,
                LeftFrozenColumnCount = 2,
                RightFrozenColumnCount = 1,
                SelectionUnit = DataGridSelectionUnit.Cell,
                CornerRadius = new CornerRadius(0),
                ItemsSource = rows,
            };

            // 60 columns total: 2 left pinned + 57 scrollable + 1 right pinned
            for (var c = 0; c < 60; c++)
            {
                grid.Columns.Add(new DataGridTextColumn
                {
                    Header = $"Col{c}",
                    Binding = new Binding(nameof(TrackedRow.Name)),
                    Width = new GridLength(100),
                });
            }

            var window = new Window { Width = 700, Height = 320, Content = grid };
            window.Show();
            try
            {
                Pump(window);

                // Virtualized headers only realize visible window + overscan (far fewer than 60 columns).
                var realizedHeaders = grid.GetVisualDescendants().OfType<DataGridColumnHeader>().Count(h => h.IsVisible);
                Assert.InRange(realizedHeaders, 6, 22);

                // Scroll horizontally to the middle and verify all 3 regions hit-test and align with headers.
                grid.SetHorizontalOffset(1500);
                Pump(window);

                AssertHeaderMatchesCell(grid, 0, 0);   // LeftPinned
                AssertHeaderMatchesCell(grid, 0, 1);   // LeftPinned
                AssertHeaderMatchesCell(grid, 0, 18);  // Scrollable middle
                AssertHeaderMatchesCell(grid, 0, 59);  // RightPinned

                // Click left-pinned col 0, scrollable col 18, and right-pinned col 59.
                foreach (var targetCol in new[] { 0, 18, 59 })
                {
                    var rect = grid.GetCellScreenRect(1, targetCol, window);
                    Assert.True(rect.Width > 0 && rect.Height > 0);
                    var pt = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
                    window.MouseMove(pt);
                    window.MouseDown(pt, MouseButton.Left);
                    window.MouseUp(pt, MouseButton.Left);
                    Pump(window);
                    Assert.Equal(new DataGridCellPosition(1, targetCol), grid.CurrentCellPosition);
                }
            }
            finally
            {
                window.Close();
            }

            static void AssertHeaderMatchesCell(DataGrid g, int rowIndex, int colIndex)
            {
                var col = g.Columns[colIndex];
                var header = Assert.Single(g.GetVisualDescendants().OfType<DataGridColumnHeader>(),
                    h => ReferenceEquals(h.OwningColumn, col) && h.IsVisible);
                var headerX = header.TranslatePoint(default, g)!.Value.X;
                var cellRect = g.GetCellScreenRect(rowIndex, colIndex, g);
                Assert.True(Math.Abs(cellRect.X - headerX) < 1.5,
                    $"Column {colIndex} cell X ({cellRect.X:F1}) != header X ({headerX:F1})");
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task RowContextMenuAndRowContextRequestedDeliverClickedRowItem()
    {
        var rows = new[]
        {
            new TrackedRow { Name = "Alpha" },
            new TrackedRow { Name = "Beta" },
            new TrackedRow { Name = "Gamma" },
        };

        await headless.Session.Dispatch(() =>
        {
            var menu = new AtomContextMenu { IsMotionEnabled = false };
            menu.Items.Add(new AtomMenuItem { Header = "Inspect" });

            var grid = new DataGrid
            {
                IsSearchBarVisible = false,
                RowHeight = 32,
                ColumnHeaderHeight = 34,
                CornerRadius = new CornerRadius(0),
                ItemsSource = rows,
                RowContextMenu = menu,
            };
            grid.Columns.Add(new DataGridTextColumn { Header = "Name", Binding = new Binding(nameof(TrackedRow.Name)), Width = new GridLength(180) });

            var window = new Window { Width = 420, Height = 260, Content = grid };
            window.Show();
            try
            {
                Pump(window);

                // 1. Right-clicking row 1 opens RowContextMenu with rows[1] as DataContext, and closing clears it.
                var row1Rect = grid.GetCellScreenRect(1, 0, window);
                var row1Pt = new Point(row1Rect.X + 20, row1Rect.Y + row1Rect.Height / 2);
                window.MouseMove(row1Pt);
                window.MouseDown(row1Pt, MouseButton.Right);
                window.MouseUp(row1Pt, MouseButton.Right);
                Pump(window);

                Assert.True(menu.IsOpen);
                Assert.Same(rows[1], menu.DataContext);
                menu.Close();
                Pump(window);
                Assert.False(menu.IsOpen);
                Assert.Null(menu.DataContext);

                // 2. RowContextRequested handler receives row index & item and can suppress RowContextMenu.
                (int RowIndex, object Item)? captured = null;
                grid.RowContextRequested += (_, args) =>
                {
                    captured = (args.RowIndex, args.Item);
                    args.Handled = true;
                };

                var row2Rect = grid.GetCellScreenRect(2, 0, window);
                var row2Pt = new Point(row2Rect.X + 20, row2Rect.Y + row2Rect.Height / 2);
                window.MouseMove(row2Pt);
                window.MouseDown(row2Pt, MouseButton.Right);
                window.MouseUp(row2Pt, MouseButton.Right);
                Pump(window);

                Assert.NotNull(captured);
                Assert.Equal(2, captured!.Value.RowIndex);
                Assert.Same(rows[2], captured.Value.Item);
                Assert.False(menu.IsOpen);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task FloatingBarSingletonManagerOpensOnHoverWithoutPerCellHostControls()
    {
        var rows = new[]
        {
            new TrackedRow { Name = "First" },
            new TrackedRow { Name = "Second" },
        };

        await headless.Session.Dispatch(async () =>
        {
            var col = new DataGridTextColumn { Header = "Name", Binding = new Binding(nameof(TrackedRow.Name)), Width = new GridLength(200) };
            FloatingBar.SetFloatingBarTemplate(col, new FuncDataTemplate<TrackedRow>((item, _) => new Button { Content = $"Act:{item?.Name}" }));

            var grid = new DataGrid
            {
                IsSearchBarVisible = false,
                RowHeight = 32,
                ColumnHeaderHeight = 34,
                CornerRadius = new CornerRadius(0),
                ItemsSource = rows,
            };
            grid.Columns.Add(col);

            var window = new Window { Width = 420, Height = 260, Content = grid };
            window.Show();
            try
            {
                Pump(window);
                Assert.Empty(grid.GetVisualDescendants().OfType<DataGridCell>());

                var cellRect = grid.GetCellScreenRect(1, 0, window);
                var pt = new Point(cellRect.X + 30, cellRect.Y + cellRect.Height / 2);
                window.MouseMove(pt);

                for (var i = 0; i < 40; i++)
                {
                    await Task.Delay(20);
                    Pump(window);
                    if (window.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "Act:Second")))
                        break;
                }

                // Popup content is built dynamically with the hovered row item as DataContext.
                var barButton = grid.GetLogicalDescendants().OfType<Button>()
                    .Concat(window.GetVisualDescendants().OfType<Button>())
                    .FirstOrDefault(b => Equals(b.Content, "Act:Second"));
                Assert.NotNull(barButton);
                Assert.Same(rows[1], barButton!.DataContext);
            }
            finally
            {
                window.Close();
            }
            return true;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task TextCacheEvictsStaleLayoutsOnScrollAndAdaptsToThemeSwitch()
    {
        var rows = Enumerable.Range(0, 200)
            .Select(i => new TrackedRow { Name = $"TextRow {i}", Tag = $"Tag {i}" })
            .ToArray();

        await headless.Session.Dispatch(() =>
        {
            var grid = new DataGrid
            {
                IsSearchBarVisible = false,
                RowHeight = 32,
                ColumnHeaderHeight = 34,
                ItemsSource = rows,
            };
            grid.Columns.Add(new DataGridTextColumn { Header = "Name", Binding = new Binding(nameof(TrackedRow.Name)), Width = new GridLength(160) });
            grid.Columns.Add(new DataGridTextColumn { Header = "Tag", Binding = new Binding(nameof(TrackedRow.Tag)), Width = new GridLength(120) });

            var window = new Window { Width = 480, Height = 260, Content = grid };
            window.Show();
            try
            {
                Pump(window);

                // Trigger a real headless render pass so DataGridCellsLayer populates DataGridTextCache.
                window.CaptureRenderedFrame();
                var initialCached = grid.CachedTextLayoutCount;
                Assert.InRange(initialCached, 6, 40);

                // Scroll to bottom and render twice (two-generation eviction sweeps old layouts).
                grid.SetVerticalOffset(150 * 32);
                Pump(window);
                window.CaptureRenderedFrame();
                window.CaptureRenderedFrame();

                var afterScrollCached = grid.CachedTextLayoutCount;
                Assert.InRange(afterScrollCached, 6, 40);

                // Theme change invalidates and rebuilds text cache cleanly.
                ThemeBrushes.Apply(dark: true);
                Pump(window);
                window.CaptureRenderedFrame();
                Assert.InRange(grid.CachedTextLayoutCount, 6, 40);

                ThemeBrushes.Apply(dark: false);
                Pump(window);
            }
            finally
            {
                window.Close();
            }

            Assert.Equal(0, grid.CachedTextLayoutCount);
        }, CancellationToken.None);
    }

    private sealed class SelectionRow(int id)
    {
        public int Comparisons { get; private set; }
        public int Id => id;
        public override int GetHashCode() => Id;
        public override bool Equals(object? obj)
        {
            Comparisons++;
            return obj is SelectionRow other && Id == other.Id;
        }
    }

    [Fact]
    public Task SelectAllDoesNotCompareEachRowWithEverySelectedItem() =>
        headless.Session.Dispatch(() =>
        {
            var rows = Enumerable.Range(0, 2000).Select(i => new SelectionRow(i)).ToArray();
            var grid = new DataGrid { ItemsSource = rows };
            var check = new DataGridCheckBoxColumn();
            grid.Columns.Add(check);
            var before = rows.Sum(row => row.Comparisons);
            grid.SetCheckBoxColumnValues(check, true);
            Assert.Equal(rows.Length, grid.SelectedItems.Count);
            Assert.Equal(0, rows.Sum(row => row.Comparisons) - before);
            Assert.True(grid.GetCheckBoxColumnState(check));
            grid.SetCheckBoxColumnValues(check, false);
            Assert.Empty(grid.SelectedItems);
        }, CancellationToken.None);

    [Fact]
    public Task SelectAllPreservesFilteredSelectionsByReferenceAndNotifiesOnlyChanges() =>
        headless.Session.Dispatch(() =>
        {
            var rows = new ObservableCollection<SelectionRow> { new(0), new(1), new(0), new(3) };
            rows.Add(rows[0]);
            var grid = new DataGrid { ItemsSource = rows };
            var check = new DataGridCheckBoxColumn();
            var filter = new DataGridTextColumn { ValueGetter = row => ((SelectionRow)row).Id.ToString() };
            grid.Columns.Add(check);
            grid.Columns.Add(filter);
            var view = Assert.IsType<ReadOnlyObservableCollection<object>>(grid.SelectedItems);
            var added = new List<object>();
            var removed = new List<object>();
            ((INotifyCollectionChanged)view).CollectionChanged += (_, e) =>
            {
                Assert.True(e.Action is NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Remove);
                if (e.NewItems != null) added.AddRange(e.NewItems.Cast<object>());
                if (e.OldItems != null) removed.AddRange(e.OldItems.Cast<object>());
            };

            grid.SetCheckBoxColumnValues(check, true);
            Assert.Equal(4, view.Count);
            Assert.Equal(4, added.Count);
            grid.SetCheckBoxColumnValues(check, true);
            Assert.Equal(4, added.Count);
            filter.SetFilter(new HashSet<string> { "0" });
            grid.SetCheckBoxColumnValues(check, false);
            Assert.False(grid.GetCheckBoxColumnState(check));
            Assert.Equal(2, removed.Count);
            Assert.Same(rows[1], view[0]);
            Assert.Same(rows[3], view[1]);
            filter.ClearFilter();
            Assert.Null(grid.GetCheckBoxColumnState(check));
            grid.SetCheckBoxColumnValues(check, true);
            Assert.Equal(6, added.Count);
            Assert.Equal(2, removed.Count);
            for (var i = 0; i < 4; i++) Assert.Same(rows[i], view[i]);
            rows.RemoveAt(2);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(3, view.Count);
            Assert.Same(view, grid.SelectedItems);
        }, CancellationToken.None);

    private static async Task WaitForSearchAsync(Func<bool> completed)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!completed())
        {
            await Task.Delay(5, timeout.Token);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public Task SearchYieldsBetweenUiReadsAndPublishesOnlyTheLatestQuery() =>
        headless.Session.Dispatch(async () =>
        {
            var rows = Enumerable.Range(0, 10000).Select(i => new TrackedRow { Name = $"old-{i}" }).ToArray();
            rows[^1].Name = "latest";
            var model = new SearchModel();
            var grid = new DataGrid { ItemsSource = rows, SearchModel = model };
            var reads = 0;
            var readsAtInput = -1;
            var wrongThread = false;
            var published = new List<string>();
            model.ResultsChanged += (_, e) =>
            {
                wrongThread |= !Dispatcher.UIThread.CheckAccess();
                published.AddRange(e.NewResults.Select(r => r.Text));
            };
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = "Name",
                ValueGetter = item =>
                {
                    wrongThread |= !Dispatcher.UIThread.CheckAccess();
                    if (++reads == 1)
                        Dispatcher.UIThread.Post(() =>
                        {
                            readsAtInput = reads;
                            model.Apply([new SearchDescriptor("^latest$", SearchMatchMode.Regex)]);
                        }, DispatcherPriority.Input);
                    return ((TrackedRow)item).Name;
                }
            });

            model.Apply([new SearchDescriptor("old")]);
            Assert.Equal(0, reads);
            await WaitForSearchAsync(() => model.CurrentResult?.Text == "latest");
            Assert.InRange(readsAtInput, 1, rows.Length - 1);
            Assert.Equal(new[] { "latest" }, published);
            Assert.Same(rows[^1], Assert.Single(model.Results).Item);
            Assert.Equal(rows.Length - 1, model.CurrentResult!.RowIndex);
            Assert.Equal(1, grid.GetItemCount());
            Assert.False(wrongThread);

            var beforeClear = reads;
            model.Apply([new SearchDescriptor("old")]);
            model.Clear();
            Assert.Empty(model.Results);
            Assert.Equal(0, grid.SearchMatchIndexCount);
            Assert.Equal(rows.Length, grid.GetItemCount());
            Assert.Equal(beforeClear, reads);
            model.Apply([new SearchDescriptor("old-42", SearchMatchMode.Equals)]);
            await WaitForSearchAsync(() => model.CurrentResult?.Text == "old-42");
            Assert.Equal(new[] { "latest", "old-42" }, published);
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task SearchDropsStaleSourceAndModelAndRestartsAfterReattach() =>
        headless.Session.Dispatch(async () =>
        {
            var original = new SearchModel();
            var model = new SearchModel();
            var rows = new ObservableCollection<TrackedRow> { new() { Name = "hit-A" } };
            var grid = new DataGrid { SearchModel = original, ItemsSource = rows };
            grid.Columns.Add(new DataGridTextColumn { Header = "Name", Binding = new Binding(nameof(TrackedRow.Name)) });
            var window = new Window { Width = 460, Height = 260, Content = grid };
            window.Show();
            try
            {
                Pump(window);
                original.Apply([new SearchDescriptor("hit")]);
                model.Apply([new SearchDescriptor("hit-*", SearchMatchMode.Wildcard)]);
                grid.SearchModel = model;
                await WaitForSearchAsync(() => model.Results.Count == 1);
                Assert.Empty(original.Results);
                Assert.Same(rows[0], model.CurrentResult!.Item);
                rows.Add(new TrackedRow { Name = "hit-B" });
                await WaitForSearchAsync(() => model.Results.Count == 2);
                Assert.True(model.MoveNext());
                Assert.Same(rows[1], model.CurrentResult!.Item);
                rows[0].Name = "miss";
                grid.RefreshRows();
                await WaitForSearchAsync(() => model.Results.Count == 1);
                Assert.Same(rows[1], model.CurrentResult!.Item);
                var replacement = new TrackedRow { Name = "hit-C" };
                grid.ItemsSource = new[] { replacement };
                await WaitForSearchAsync(() => ReferenceEquals(model.CurrentResult?.Item, replacement));
                Assert.NotNull(grid.GetCellSearchMatches(replacement, 0, out var current));
                Assert.True(current);

                model.Clear();
                model.Apply([new SearchDescriptor("hit-C")]);
                window.Content = null;
                Pump(window);
                Assert.Empty(model.Results);
                replacement.Name = "hit-D";
                model.Apply([new SearchDescriptor("hit-D")]);
                Assert.Empty(model.Results);
                window.Content = grid;
                Pump(window);
                await WaitForSearchAsync(() => model.CurrentResult?.Text == "hit-D");
                Assert.Equal(1, grid.SearchMatchIndexCount);
                window.Content = null;
                Pump(window);
                model.Clear();
                window.Content = grid;
                Pump(window);
                Assert.Empty(model.Results);
                Assert.False(grid.HasActiveSearchResults);
            }
            finally { window.Close(); }
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task SearchBoxDebouncesInputAndRefreshesAfterReplace() =>
        headless.Session.Dispatch(async () =>
        {
            var rows = new[] { new TrackedRow { Name = "alpha" }, new TrackedRow { Name = "beta" } };
            var grid = new DataGrid { ItemsSource = rows, Focusable = true, SelectionUnit = DataGridSelectionUnit.Cell };
            grid.Columns.Add(new DataGridTextColumn { Header = "Name", Binding = new Binding(nameof(TrackedRow.Name)) });
            var window = new Window { Width = 560, Height = 320, Content = grid };
            window.Show();
            try
            {
                Pump(window);
                var search = Assert.Single(grid.GetVisualDescendants().OfType<AtomLineEdit>(), x => x.IsEffectivelyVisible);
                search.Text = "alpha";
                Pump(window);
                search.Text = "beta";
                Pump(window);
                await WaitForSearchAsync(() => grid.GetCellSearchMatches(rows[1], 0, out _) != null);
                Assert.Equal(1, grid.GetItemCount());
                Assert.Same(rows[1], grid.GetRowItemAt(0));
                grid.FocusCell(0, 0);
                Assert.True(grid.Focus());
                window.KeyPressQwerty(PhysicalKey.H, RawInputModifiers.Control);
                Pump(window);
                var dialog = Assert.Single(window.OwnedWindows);
                var editors = dialog.GetVisualDescendants().OfType<AtomLineEdit>().ToArray();
                Assert.Equal(2, editors.Length);
                editors[0].Text = "beta";
                editors[1].Text = "gamma";
                Assert.True(editors[1].Focus());
                dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                Assert.Equal("gamma", rows[1].Name);
                dialog.Close();
                await WaitForSearchAsync(() => !grid.HasActiveSearchResults);
                search.Text = "gamma";
                Pump(window);
                await WaitForSearchAsync(() => grid.HasActiveSearchResults);
                search.Text = string.Empty;
                Pump(window);
                Assert.False(grid.HasActiveSearchResults);
                Assert.Equal(2, grid.GetItemCount());
            }
            finally { window.Close(); }
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task SearchCancelsChangedCollectionAndReadsScopedTextProviderOncePerCell() =>
        headless.Session.Dispatch(async () =>
        {
            var rows = new ObservableCollection<TrackedRow>(Enumerable.Range(0, 2000)
                .Select(i => new TrackedRow { Name = $"before-{i}" }));
            var model = new SearchModel();
            var grid = new DataGrid { SearchModel = model, ItemsSource = rows };
            var col = new DataGridTextColumn { Header = "Name" };
            var reads = 0;
            var skipped = 0;
            var wrongThread = false;
            DataGridColumnSearch.SetTextProvider(col, item =>
            {
                wrongThread |= !Dispatcher.UIThread.CheckAccess();
                if (++reads == 1)
                    Dispatcher.UIThread.Post(() =>
                    {
                        rows.Clear();
                        rows.Add(new TrackedRow { Name = "after" });
                    }, DispatcherPriority.Input);
                return ((TrackedRow)item).Name;
            });
            grid.Columns.Add(col);
            grid.Columns.Add(new DataGridTextColumn { Header = "Ignored", ValueGetter = _ => ++skipped });
            var publications = 0;
            model.ResultsChanged += (_, _) => publications++;
            model.Apply([
                new SearchDescriptor("before", scope: SearchScope.ExplicitColumns, columnNames: ["Name"]),
                new SearchDescriptor("after", scope: SearchScope.ExplicitColumns, columnNames: ["Name"])
            ]);
            await WaitForSearchAsync(() => model.CurrentResult?.Text == "after");
            Assert.False(wrongThread);
            Assert.Equal(0, skipped);
            Assert.Equal(1, publications);
            Assert.InRange(reads, 2, 513);
            Assert.Same(rows[0], model.CurrentResult!.Item);
            Assert.Equal(0, model.CurrentResult.RowIndex);
            return true;
        }, CancellationToken.None);

    [Fact]
    public async Task SearchHighlightUsesConstantTimeIndexAndUpdatesOnClear()
    {
        var rows = Enumerable.Range(0, 120)
            .Select(i => new TrackedRow { Name = $"Item {i}", Category = i % 3 == 0 ? "Alpha" : "Beta", Tag = $"Tag {i}" })
            .ToArray();

        await headless.Session.Dispatch(async () =>
        {
            var searchModel = new SearchModel { HighlightMode = SearchHighlightMode.TextAndCell };
            var grid = new DataGrid
            {
                IsSearchBarVisible = true,
                SearchModel = searchModel,
                RowHeight = 32,
                ColumnHeaderHeight = 34,
                ItemsSource = rows,
            };
            grid.Columns.Add(new DataGridTextColumn { Header = "Name", Binding = new Binding(nameof(TrackedRow.Name)), Width = new GridLength(140) });
            grid.Columns.Add(new DataGridTextColumn { Header = "Category", Binding = new Binding(nameof(TrackedRow.Category)), Width = new GridLength(120) });

            var window = new Window { Width = 480, Height = 320, Content = grid };
            window.Show();
            try
            {
                Pump(window);

                searchModel.Apply([new SearchDescriptor("\"Item 4\"")]);
                await WaitForSearchAsync(() => searchModel.CurrentResult is not null);
                Pump(window);

                // Matches: Item 4, Item 40..49 -> 11 distinct cells indexed in O(1) dictionary.
                Assert.Equal(11, grid.SearchMatchIndexCount);
                Assert.True(grid.HasActiveSearchResults);

                var hit = grid.GetCellSearchMatches(rows[4], 0, out var isCurrent);
                Assert.NotNull(hit);
                Assert.NotEmpty(hit!);
                Assert.True(isCurrent);

                // Unmatched column and unmatched row return null immediately.
                Assert.Null(grid.GetCellSearchMatches(rows[4], 1, out var otherColCurrent));
                Assert.False(otherColCurrent);
                Assert.Null(grid.GetCellSearchMatches(rows[0], 0, out _));

                // Navigating to next match updates CurrentResult without rebuilding index.
                searchModel.MoveNext();
                Pump(window);
                Assert.NotNull(grid.GetCellSearchMatches(rows[4], 0, out var firstStillCurrent));
                Assert.False(firstStillCurrent);
                Assert.NotNull(grid.GetCellSearchMatches(rows[40], 0, out var secondIsCurrent));
                Assert.True(secondIsCurrent);

                // Clearing resets the O(1) index completely.
                searchModel.Clear();
                Pump(window);
                Assert.Equal(0, grid.SearchMatchIndexCount);
                Assert.False(grid.HasActiveSearchResults);
                Assert.Null(grid.GetCellSearchMatches(rows[4], 0, out _));
                return true;
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task HorizontalScrollTranslatesHeadersWithoutArrangeAndSeparatesDirtyRegions()
    {
        var rows = Enumerable.Range(0, 40)
            .Select(i => new TrackedRow { Name = $"Row {i}", Category = $"Cat {i}" })
            .ToArray();

        await headless.Session.Dispatch(() =>
        {
            var grid = new DataGrid
            {
                IsSearchBarVisible = false,
                RowHeight = 32,
                ColumnHeaderHeight = 34,
                LeftFrozenColumnCount = 2,
                RightFrozenColumnCount = 1,
                CornerRadius = new CornerRadius(0),
                ItemsSource = rows,
            };

            for (var c = 0; c < 30; c++)
            {
                grid.Columns.Add(new DataGridTextColumn
                {
                    Header = $"C{c}",
                    Binding = new Binding(nameof(TrackedRow.Name)),
                    Width = new GridLength(100),
                });
            }

            var window = new Window { Width = 700, Height = 320, Content = grid };
            window.Show();
            try
            {
                Pump(window);
                window.CaptureRenderedFrame();

                var headers = grid.HeadersPresenter!;
                var viewport = grid.Viewport!;

                var arrangeBefore = headers.ArrangeCount;
                var leftBefore = viewport.LeftPinnedInvalidations;
                var rightBefore = viewport.RightPinnedInvalidations;
                var scrollBefore = viewport.ScrollCellsInvalidations;

                // Small horizontal scroll inside 64px step: translates header Canvas with ZERO header Arrange
                // and skips invalidating left/right pinned body layers.
                grid.SetHorizontalOffset(24);
                Pump(window);

                Assert.Equal(arrangeBefore, headers.ArrangeCount);
                Assert.Equal(-24d, headers.ScrollShiftX, precision: 1);
                Assert.Equal(leftBefore, viewport.LeftPinnedInvalidations);
                Assert.Equal(rightBefore, viewport.RightPinnedInvalidations);
                Assert.True(viewport.ScrollCellsInvalidations > scrollBefore);

                // Verify translated header still aligns with scrollable body cell.
                var col3Header = Assert.Single(grid.GetVisualDescendants().OfType<DataGridColumnHeader>(),
                    h => ReferenceEquals(h.OwningColumn, grid.Columns[3]) && h.IsVisible);
                var col3HeaderX = col3Header.TranslatePoint(default, grid)!.Value.X;
                var col3CellX = grid.GetCellScreenRect(0, 3, grid).X;
                Assert.True(Math.Abs(col3HeaderX - col3CellX) < 1.5,
                    $"Translated header X ({col3HeaderX:F1}) != cell X ({col3CellX:F1})");

                // Large horizontal scroll crosses 64px step: realizes new columns and stays aligned.
                grid.SetHorizontalOffset(900);
                Pump(window);
                var col12Header = Assert.Single(grid.GetVisualDescendants().OfType<DataGridColumnHeader>(),
                    h => ReferenceEquals(h.OwningColumn, grid.Columns[12]) && h.IsVisible);
                var col12HeaderX = col12Header.TranslatePoint(default, grid)!.Value.X;
                var col12CellX = grid.GetCellScreenRect(0, 12, grid).X;
                Assert.True(Math.Abs(col12HeaderX - col12CellX) < 1.5,
                    $"Cross-window header X ({col12HeaderX:F1}) != cell X ({col12CellX:F1})");

                // Pure vertical scroll: does NOT arrange headers, and skips frozen edge overlay when contentBottom stays full height.
                var arrangeBeforeVert = headers.ArrangeCount;
                var leftBeforeVert = viewport.LeftPinnedInvalidations;
                var rightBeforeVert = viewport.RightPinnedInvalidations;
                var frozenBeforeVert = viewport.FrozenEdgeInvalidations;

                grid.SetVerticalOffset(64);
                Pump(window);

                Assert.Equal(arrangeBeforeVert, headers.ArrangeCount);
                Assert.True(viewport.LeftPinnedInvalidations > leftBeforeVert);
                Assert.True(viewport.RightPinnedInvalidations > rightBeforeVert);
                Assert.Equal(frozenBeforeVert, viewport.FrozenEdgeInvalidations);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task CellsLayerBatchesGridLinesAndSkipsUnnecessaryPerCellClips()
    {
        var rows = Enumerable.Range(0, 12)
            .Select(i => new TrackedRow { Name = $"N{i}", Category = "Cat", Tag = "info" })
            .ToArray();

        await headless.Session.Dispatch(() =>
        {
            var grid = new DataGrid
            {
                IsSearchBarVisible = false,
                RowHeight = 32,
                ColumnHeaderHeight = 34,
                GridLinesVisibility = DataGridGridLinesVisibility.Both,
                ItemsSource = rows,
            };
            grid.Columns.Add(new DataGridTextColumn { Header = "Col1", Binding = new Binding(nameof(TrackedRow.Name)), Width = new GridLength(120) });
            grid.Columns.Add(new DataGridTextColumn { Header = "Col2", Binding = new Binding(nameof(TrackedRow.Category)), Width = new GridLength(120) });
            grid.Columns.Add(new DataGridTagColumn { Header = "Tag", Binding = new Binding(nameof(TrackedRow.Tag)), Width = new GridLength(120) });
            grid.Columns.Add(new DataGridTextColumn { Header = "Col4", Binding = new Binding(nameof(TrackedRow.Name)), Width = new GridLength(120) });

            var window = new Window { Width = 600, Height = 300, Content = grid };
            window.Show();
            try
            {
                Pump(window);
                window.CaptureRenderedFrame();

                var scrollLayer = grid.Viewport!.ScrollCells;
                // 4 columns across ~8 visible rows: vertical lines are batched to <= 4 (not 4 * 8 = 32).
                Assert.Equal(4, scrollLayer.LastRenderedVerticalLineCount);
                // Horizontal lines are batched to 1 per visible row (not 4 * rows).
                Assert.InRange(scrollLayer.LastRenderedHorizontalLineCount, 6, 12);
                // Well-fitted text and tag cells require zero PushClip calls.
                Assert.Equal(0, scrollLayer.LastPushClipCount);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task ValueGetterFastPathWorksForRenderFilterSearchAndConstantTimeIndex()
    {
        var rows = Enumerable.Range(0, 30)
            .Select(i => new TrackedRow { Name = $"Row {i}", Value = i })
            .ToArray();

        await headless.Session.Dispatch(async () =>
        {
            var searchModel = new SearchModel { HighlightMode = SearchHighlightMode.Cell };
            var getterCalls = 0;
            var col = new DataGridTextColumn
            {
                Header = "Computed",
                Width = new GridLength(180),
                ValueGetter = item =>
                {
                    getterCalls++;
                    return $"FAST-{((TrackedRow)item).Name}";
                },
            };

            var grid = new DataGrid
            {
                IsSearchBarVisible = true,
                SearchModel = searchModel,
                RowHeight = 32,
                ColumnHeaderHeight = 34,
                ItemsSource = rows,
            };
            grid.Columns.Add(col);

            var window = new Window { Width = 480, Height = 320, Content = grid };
            window.Show();
            try
            {
                Pump(window);
                window.CaptureRenderedFrame();

                Assert.True(getterCalls > 0);
                Assert.Equal("FAST-Row 0", grid.Viewport!.ScrollCells.TryGetCachedText(rows[0], 0));
                Assert.Equal(25, grid.FindItemRowIndex(rows[25]));
                Assert.Equal(-1, grid.FindItemRowIndex(new TrackedRow()));

                // Filtering uses ValueGetter without requiring Binding/reflection.
                col.SetFilter(new HashSet<string> { "FAST-Row 5", "FAST-Row 12" });
                Pump(window);
                Assert.Equal(2, grid.GetItemCount());
                Assert.Equal(0, grid.FindItemRowIndex(rows[5]));
                Assert.Equal(1, grid.FindItemRowIndex(rows[12]));
                Assert.Equal(-1, grid.FindItemRowIndex(rows[0]));

                col.ClearFilter();
                Pump(window);
                Assert.Equal(30, grid.GetItemCount());

                // Search uses ValueGetter without requiring Binding/reflection.
                searchModel.Apply([new SearchDescriptor("\"FAST-Row 19\"")]);
                await WaitForSearchAsync(() => searchModel.CurrentResult is not null);
                Pump(window);
                Assert.Equal(1, grid.SearchMatchIndexCount);
                Assert.NotNull(grid.GetCellSearchMatches(rows[19], 0, out var isCurrent));
                Assert.True(isCurrent);
                return true;
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task TailAppendPreservesExistingTextCacheAndDeferRefreshCoalescesMutations()
    {
        var rows = new ObservableCollection<TrackedRow>(
            Enumerable.Range(0, 10).Select(i => new TrackedRow { Name = $"Item {i}" }));

        await headless.Session.Dispatch(() =>
        {
            var grid = new DataGrid
            {
                IsSearchBarVisible = false,
                RowHeight = 32,
                ColumnHeaderHeight = 34,
                ItemsSource = rows,
            };
            grid.Columns.Add(new DataGridTextColumn { Header = "Name", Binding = new Binding(nameof(TrackedRow.Name)), Width = new GridLength(160) });

            var window = new Window { Width = 480, Height = 360, Content = grid };
            window.Show();
            try
            {
                Pump(window);
                window.CaptureRenderedFrame();

                // Materialize O(1) index map and capture baseline state.
                Assert.Equal(0, grid.FindItemRowIndex(rows[0]));
                var fullBeforeAppend = grid.FullRefreshCount;
                var appendBefore = grid.IncrementalAppendCount;
                var row0VersionBefore = grid.VisibleRowTracker.GetItemVersion(rows[0]);

                // Tail append hits incremental fast path: preserves existing row versions & TextLayout cache.
                rows.Add(new TrackedRow { Name = "Item 10" });
                rows.Add(new TrackedRow { Name = "Item 11" });
                rows.Add(new TrackedRow { Name = "Item 12" });
                Pump(window);

                Assert.Equal(appendBefore + 1, grid.IncrementalAppendCount);
                Assert.Equal(fullBeforeAppend, grid.FullRefreshCount);
                Assert.Equal(row0VersionBefore, grid.VisibleRowTracker.GetItemVersion(rows[0]));
                Assert.Equal(13, grid.GetItemCount());
                Assert.Equal(12, grid.FindItemRowIndex(rows[12]));

                // Bulk mutations inside BatchUpdate / DeferRefresh coalesce into a single refresh.
                var fullBeforeBatch = grid.FullRefreshCount;
                grid.BatchUpdate(() =>
                {
                    using (grid.DeferRefresh()) // Verify nested scopes work cleanly
                    {
                        for (var i = 0; i < 25; i++)
                            rows.Add(new TrackedRow { Name = $"Batch {i}" });
                        rows.RemoveAt(0);
                    }
                    // Inner scope exit must NOT flush yet.
                    Assert.Equal(fullBeforeBatch, grid.FullRefreshCount);
                });

                Assert.Equal(fullBeforeBatch + 1, grid.FullRefreshCount);
                Assert.Equal(rows.Count, grid.GetItemCount());
                Assert.Equal(rows.Count - 1, grid.FindItemRowIndex(rows[^1]));
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task TabularNumbersEnabledOnNumericDateDurationAndOptInColumns()
    {
        var rows = new[]
        {
            new TrackedRow { Name = "12345", Category = "98765", Value = 42, Date = "2026-03-15", Duration = "P14D" },
        };

        await headless.Session.Dispatch(() =>
        {
            var grid = new DataGrid
            {
                IsSearchBarVisible = false,
                RowHeight = 32,
                ColumnHeaderHeight = 34,
                ItemsSource = rows,
            };
            grid.Columns.Add(new DataGridTextColumn { Header = "Text", Binding = new Binding(nameof(TrackedRow.Name)), Width = new GridLength(100) });
            grid.Columns.Add(new DataGridTextColumn { Header = "Code", Binding = new Binding(nameof(TrackedRow.Category)), Width = new GridLength(100), IsTabularNumbers = true });
            grid.Columns.Add(new DataGridNumericUpDownColumn { Header = "Num", Binding = new Binding(nameof(TrackedRow.Value)), Width = new GridLength(90) });
            grid.Columns.Add(new DataGridIso8601DateColumn { Header = "Date", Binding = new Binding(nameof(TrackedRow.Date)), Width = new GridLength(120) });
            grid.Columns.Add(new DataGridIso8601DurationColumn { Header = "Dur", Binding = new Binding(nameof(TrackedRow.Duration)), Width = new GridLength(110) });

            var window = new Window { Width = 620, Height = 240, Content = grid };
            window.Show();
            try
            {
                Pump(window);
                window.CaptureRenderedFrame();

                var layer = grid.Viewport!.ScrollCells;
                Assert.Equal(false, layer.TryGetCachedTabularNumbers(rows[0], 0));
                Assert.Equal(true, layer.TryGetCachedTabularNumbers(rows[0], 1));
                Assert.Equal(true, layer.TryGetCachedTabularNumbers(rows[0], 2));
                Assert.Equal(true, layer.TryGetCachedTabularNumbers(rows[0], 3));
                Assert.Equal(true, layer.TryGetCachedTabularNumbers(rows[0], 4));
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task AutoFitColumnSamplesMaxThousandRowsDeduplicatesAndTriggersOnHeaderRightEdgeDoubleClick()
    {
        var distinct = new[]
        {
            "Short",
            "MediumValue",
            "Very Long Repeated Clinical Observation Value",
        };
        var rows = Enumerable.Range(0, 2500)
            .Select(i => new TrackedRow
            {
                Name = i == 2000 ? new string('W', 260) : distinct[i % distinct.Length],
                Category = "OK",
            })
            .ToArray();

        await headless.Session.Dispatch(() =>
        {
            var grid = new DataGrid
            {
                IsSearchBarVisible = false,
                RowHeight = 32,
                ColumnHeaderHeight = 34,
                CornerRadius = new CornerRadius(0),
                ItemsSource = rows,
            };
            grid.Columns.Add(new DataGridTextColumn { Header = "Observation", Binding = new Binding(nameof(TrackedRow.Name)), Width = new GridLength(80) });
            grid.Columns.Add(new DataGridTextColumn { Header = "Status", Binding = new Binding(nameof(TrackedRow.Category)), Width = new GridLength(240) });

            var window = new Window { Width = 640, Height = 300, Content = grid };
            window.Show();
            try
            {
                Pump(window);

                var fullRefreshesBefore = grid.FullRefreshCount;
                var fitted = grid.AutoFitColumn(0);
                Pump(window);

                // Sampled strictly up to AutoFitSampleLimit (1000) and measured only 3 distinct strings
                // (row 2000's 260-char outlier would measure > 2000px and is excluded by sampling).
                Assert.Equal(DataGrid.AutoFitSampleLimit, grid.LastAutoFitSampledRowCount);
                Assert.Equal(3, grid.LastAutoFitMeasuredUniqueCount);
                Assert.InRange(fitted, 180d, 900d);
                Assert.Equal(fitted, grid.Columns[0].Width.Value, precision: 1);

                // AutoFitColumns coalesces width updates without causing a full collection refresh.
                grid.AutoFitColumns();
                Pump(window);
                Assert.Equal(fullRefreshesBefore, grid.FullRefreshCount);
                Assert.True(grid.Columns[1].Width.Value < 180d);

                // Double-clicking the right resize edge of column 0 header triggers AutoFitColumn.
                grid.Columns[0].Width = new GridLength(80);
                Pump(window);
                Assert.Equal(80d, grid.Columns[0].Width.Value, precision: 1);

                var header0 = Assert.Single(grid.GetVisualDescendants().OfType<DataGridColumnHeader>(),
                    h => ReferenceEquals(h.OwningColumn, grid.Columns[0]) && h.IsVisible);
                var edgePt = header0.TranslatePoint(new Point(header0.Bounds.Width - 3, header0.Bounds.Height / 2), window)!.Value;
                window.MouseMove(edgePt);
                window.MouseDown(edgePt, MouseButton.Left);
                window.MouseUp(edgePt, MouseButton.Left);
                window.MouseDown(edgePt, MouseButton.Left);
                window.MouseUp(edgePt, MouseButton.Left);
                Pump(window);

                Assert.Equal(fitted, grid.Columns[0].Width.Value, precision: 1);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    private sealed class ControlledAsyncDataSource : IDataGridDataSource
    {
        private readonly Dictionary<int, TaskCompletionSource<DataGridRowsResult>> _gates = new();
        private readonly List<DataGridRowsRequest> _requests = new();

        public int BlockSize { get; init; } = 20;
        public int TotalRows { get; set; } = 1200;
        public bool AutoComplete { get; set; }
        public int CancelledCount { get; private set; }
        public IReadOnlyList<DataGridRowsRequest> Requests => _requests;

        public Task<DataGridRowsResult> GetRowsAsync(DataGridRowsRequest request, CancellationToken cancellationToken)
        {
            _requests.Add(request);
            var block = request.Start / BlockSize;
            var result = BuildBlockResult(request);

            if (AutoComplete)
                return Task.FromResult(result);

            var tcs = new TaskCompletionSource<DataGridRowsResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _gates[block] = tcs;
            cancellationToken.Register(() =>
            {
                CancelledCount++;
                tcs.TrySetCanceled(cancellationToken);
            });
            return tcs.Task;
        }

        public void CompleteBlock(int block)
        {
            if (_gates.Remove(block, out var tcs))
            {
                var start = block * BlockSize;
                var req = new DataGridRowsRequest(start, start + BlockSize, new Dictionary<string, IReadOnlySet<string>>(), string.Empty);
                tcs.TrySetResult(BuildBlockResult(req));
            }
        }

        private DataGridRowsResult BuildBlockResult(DataGridRowsRequest request)
        {
            var end = Math.Min(request.End, TotalRows);
            var list = new List<object>(Math.Max(0, end - request.Start));
            for (var i = request.Start; i < end; i++)
                list.Add(new TrackedRow { Name = $"DS-Row-{i}", Category = $"B{i / BlockSize}", Value = i });
            return new DataGridRowsResult(list, TotalRows);
        }
    }

    [Fact]
    public async Task AsyncDataSourceLoadsVisibleBlocksEvictsBeyond40BlocksCancelsStaleAndRendersSkeletons()
    {
        await headless.Session.Dispatch(async () =>
        {
            var source = new ControlledAsyncDataSource { BlockSize = 20, TotalRows = 1200, AutoComplete = false };
            var grid = new DataGrid
            {
                IsSearchBarVisible = false,
                RowHeight = 32,
                ColumnHeaderHeight = 34,
                DataSource = source,
            };
            grid.Columns.Add(new DataGridTextColumn { Header = "Name", Binding = new Binding(nameof(TrackedRow.Name)), Width = new GridLength(160) });
            grid.Columns.Add(new DataGridNumericUpDownColumn { Header = "Val", Binding = new Binding(nameof(TrackedRow.Value)), Width = new GridLength(100) });

            var window = new Window { Width = 480, Height = 300, Content = grid };
            window.Show();
            try
            {
                Pump(window);
                window.CaptureRenderedFrame();

                // Phase A: Initial load draws skeleton placeholder bars and keeps empty state hidden.
                Assert.True(grid.IsLoadingInitialData);
                Assert.True(grid.PendingBlockCount >= 1);
                Assert.True(grid.Viewport!.ScrollCells.LastSkeletonRowCount > 0);

                // Phase B: Block 0 arrives -> switches cleanly from skeleton to real cached text.
                source.CompleteBlock(0);
                await Task.Yield();
                Pump(window);
                window.CaptureRenderedFrame();

                Assert.False(grid.IsLoadingInitialData);
                Assert.Equal(1200, grid.GetItemCount());
                Assert.Equal(0, grid.Viewport.ScrollCells.LastSkeletonRowCount);
                var row0 = grid.GetRowItemAt(0);
                Assert.NotNull(row0);
                Assert.Equal("DS-Row-0", grid.Viewport.ScrollCells.TryGetCachedText(row0!, 0));

                // Phase C: Scroll to unloaded block 10 -> renders skeleton bars, then jump to block 40 -> cancels block 10.
                grid.SetVerticalOffset(200 * 32);
                Pump(window);
                window.CaptureRenderedFrame();
                Assert.True(grid.Viewport.ScrollCells.LastSkeletonRowCount > 0);
                Assert.True(grid.PendingBlockCount >= 1);

                grid.SetVerticalOffset(800 * 32);
                Pump(window);
                await Task.Yield();
                Pump(window);
                Assert.True(grid.CancelledBlockRequestCount >= 1);
                Assert.True(source.CancelledCount >= 1);

                // Phase D: Load > 40 blocks sequentially -> farthest-block eviction caps cache at 40 blocks.
                source.AutoComplete = true;
                for (var b = 0; b < 46; b++)
                {
                    grid.SetVerticalOffset(b * 20 * 32);
                    Pump(window);
                }
                await Task.Yield();
                Pump(window);

                Assert.InRange(grid.LoadedBlockCount, 1, DataGrid.MaxDataSourceBlocks);
                Assert.True(grid.EvictedBlockCount >= 5, $"Expected farthest-block eviction, got {grid.EvictedBlockCount}.");

                // Phase E: Applying a column filter resets cached blocks and forwards filter snapshot to DataSource.
                grid.Columns[0].SetFilter(new HashSet<string> { "DS-Row-5" });
                await Task.Yield();
                Pump(window);
                var lastRequest = source.Requests[^1];
                Assert.True(lastRequest.Filters.ContainsKey(nameof(TrackedRow.Name)));
                Assert.Contains("DS-Row-5", lastRequest.Filters[nameof(TrackedRow.Name)]);
            }
            finally
            {
                window.Close();
            }
            return true;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task DragAutoScrollExpandsCellSelectionAcrossViewportEdges()
    {
        var rows = Enumerable.Range(0, 80)
            .Select(i => new TrackedRow { Name = $"Row {i}", Category = $"Cat {i}", Tag = $"Tag {i}" })
            .ToArray();

        await headless.Session.Dispatch(() =>
        {
            var grid = new DataGrid
            {
                IsSearchBarVisible = false,
                RowHeight = 32,
                ColumnHeaderHeight = 34,
                SelectionUnit = DataGridSelectionUnit.Cell,
                CornerRadius = new CornerRadius(0),
                ItemsSource = rows,
            };
            for (var c = 0; c < 12; c++)
                grid.Columns.Add(new DataGridTextColumn { Header = $"Col{c}", Binding = new Binding(nameof(TrackedRow.Name)), Width = new GridLength(120) });

            var window = new Window { Width = 480, Height = 260, Content = grid };
            window.Show();
            try
            {
                Pump(window);

                var viewport = grid.Viewport!;
                var startRect = grid.GetCellScreenRect(0, 0, window);
                var startPt = new Point(startRect.X + 20, startRect.Y + 12);
                window.MouseMove(startPt);
                window.MouseDown(startPt, MouseButton.Left);

                // Drag past the bottom-right edge of the viewport to arm edge AutoScroll.
                var outsideViewport = new Point(viewport.Bounds.Width + 24, viewport.Bounds.Height + 24);
                var outsideWindow = viewport.TranslatePoint(outsideViewport, window)!.Value;
                window.MouseMove(outsideWindow);
                Pump(window);

                Assert.True(grid.IsCellSelectionDragging);
                Assert.True(viewport.IsAutoScrolling);

                // Step auto-scroll deterministically and verify viewport offsets + selection range both grow.
                for (var step = 0; step < 8; step++)
                    Assert.True(viewport.StepDragAutoScroll(outsideViewport));

                Pump(window);
                Assert.True(grid.VerticalOffset > 0d);
                Assert.True(grid.HorizontalOffset > 0d);
                Assert.True(grid.SelectedCells.Max(p => p.RowIndex) >= 6);
                Assert.True(grid.SelectedCells.Max(p => p.ColumnIndex) >= 4);

                // Releasing pointer immediately stops AutoScroll.
                window.MouseUp(outsideWindow, MouseButton.Left);
                Pump(window);
                Assert.False(viewport.IsAutoScrolling);
                Assert.False(grid.IsCellSelectionDragging);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task ClearAllFiltersImmediatelyResetsHeaderFilterIcons()
    {
        var rows = new[]
        {
            new TrackedRow { Name = "AE", Category = "A" },
            new TrackedRow { Name = "DM", Category = "B" },
        };

        await headless.Session.Dispatch(() =>
        {
            var grid = new DataGrid
            {
                IsSearchBarVisible = false,
                RowHeight = 32,
                ColumnHeaderHeight = 34,
                LeftFrozenColumnCount = 2,
                ItemsSource = rows,
            };
            var checkCol = new DataGridCheckBoxColumn { Width = new GridLength(40) };
            var datasetCol = new DataGridTextColumn { Header = "Dataset", Binding = new Binding(nameof(TrackedRow.Name)), Width = new GridLength(120) };
            var categoryCol = new DataGridTextColumn { Header = "Category", Binding = new Binding(nameof(TrackedRow.Category)), Width = new GridLength(120) };
            grid.Columns.Add(checkCol);
            grid.Columns.Add(datasetCol);
            grid.Columns.Add(categoryCol);

            var window = new Window { Width = 480, Height = 240, Content = grid };
            window.Show();
            try
            {
                Pump(window);

                DrawnGeometry GetFilterIcon(DataGridColumn column)
                {
                    var header = grid.GetVisualDescendants()
                        .OfType<DataGridColumnHeader>()
                        .Single(h => ReferenceEquals(h.OwningColumn, column));
                    return header.GetVisualDescendants().OfType<DrawnGeometry>().Single();
                }

                var datasetIcon = GetFilterIcon(datasetCol);
                var categoryIcon = GetFilterIcon(categoryCol);
                var defaultPath = datasetIcon.PathData;
                var defaultFill = datasetIcon.Fill;

                // Applying filters immediately updates realized header icons without waiting for hover/flyout close.
                datasetCol.SetFilter(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "AE" });
                categoryCol.SetFilter(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "A" });
                Assert.NotEqual(defaultPath, datasetIcon.PathData);
                Assert.NotEqual(defaultFill, datasetIcon.Fill);
                Assert.NotEqual(defaultPath, categoryIcon.PathData);
                Assert.NotEqual(defaultFill, categoryIcon.Fill);

                // Clearing all filters synchronously restores both frozen and scrollable header icons.
                grid.ClearAllFilters();
                Assert.Equal(defaultPath, datasetIcon.PathData);
                Assert.Equal(defaultFill, datasetIcon.Fill);
                Assert.Equal(defaultPath, categoryIcon.PathData);
                Assert.Equal(defaultFill, categoryIcon.Fill);

                // Single-column ClearFilter also restores the icon immediately.
                datasetCol.SetFilter(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "DM" });
                Assert.NotEqual(defaultPath, datasetIcon.PathData);
                datasetCol.ClearFilter();
                Assert.Equal(defaultPath, datasetIcon.PathData);
                Assert.Equal(defaultFill, datasetIcon.Fill);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    private static void Pump(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
