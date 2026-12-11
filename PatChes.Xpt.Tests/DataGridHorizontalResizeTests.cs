using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PatChes.Controls.DataGrid;
using DataGrid = PatChes.Controls.DataGrid.DataGrid;
using DataGridCell = PatChes.Controls.DataGrid.DataGridCell;
using DataGridColumnHeader = PatChes.Controls.DataGrid.DataGridColumnHeader;
using DataGridRow = PatChes.Controls.DataGrid.DataGridRow;
using DataGridTextColumn = PatChes.Controls.DataGrid.DataGridTextColumn;
using Window = AtomUI.Desktop.Controls.Window;

namespace PatChes.Xpt.Tests;

[Collection(HeadlessUiCollection.Name)]
public sealed class DataGridHorizontalResizeTests(TrialDesignHeadlessFixture headless)
{
    private sealed record SampleRow(
        string Col1, string Col2, string Col3, string Col4,
        string Col5, string Col6, string Col7, string Col8);

    [Fact]
    public async Task MaximizingWindowAfterScrollingRightKeepsHeadersAndAllRowsAligned()
    {
        var items = Enumerable.Range(1, 50)
            .Select(i => new SampleRow($"S{i}", $"{i}", $"G{i}", $"P{i}", $"Parm {i}", $"Val {i}", "CDISC CT", "2026-09-25"))
            .ToArray();

        await headless.Session.Dispatch(() =>
        {
            var grid = new DataGrid
            {
                CanUserReorderRows = true,
                ColumnHeaderHeight = 34,
                RowHeight = 32,
                IsSearchBarVisible = false,
                ItemsSource = items
            };
            grid.Columns.Add(new DataGridTextColumn { Header = "STUDYID", Binding = new Binding(nameof(SampleRow.Col1)), Width = new GridLength(130) });
            grid.Columns.Add(new DataGridTextColumn { Header = "TSSEQ", Binding = new Binding(nameof(SampleRow.Col2)), Width = new GridLength(85) });
            grid.Columns.Add(new DataGridTextColumn { Header = "TSGRPID", Binding = new Binding(nameof(SampleRow.Col3)), Width = new GridLength(105) });
            grid.Columns.Add(new DataGridTextColumn { Header = "TSPARMCD", Binding = new Binding(nameof(SampleRow.Col4)), Width = new GridLength(180) });
            grid.Columns.Add(new DataGridTextColumn { Header = "TSPARM", Binding = new Binding(nameof(SampleRow.Col5)), Width = new GridLength(240) });
            grid.Columns.Add(new DataGridTextColumn { Header = "TSVAL", Binding = new Binding(nameof(SampleRow.Col6)), Width = new GridLength(270) });
            grid.Columns.Add(new DataGridTextColumn { Header = "TSVCDREF", Binding = new Binding(nameof(SampleRow.Col7)), Width = new GridLength(145) });
            grid.Columns.Add(new DataGridTextColumn { Header = "TSVCDVER", Binding = new Binding(nameof(SampleRow.Col8)), Width = new GridLength(130) });

            var window = new Window { Width = 720, Height = 360, Content = grid };
            window.Show();
            try
            {
                Refresh();

                // 1. Scroll horizontally to the far right in a narrow/short window
                grid.SetHorizontalOffset(700);
                Refresh();
                Assert.True(grid.HorizontalOffset > 100);

                var initialRowCount = grid.GetVisualDescendants().OfType<DataGridRow>().Count(r => r.IsVisible);
                Assert.True(initialRowCount > 0 && initialRowCount < items.Length);

                // 2. Partial widen (still needs horizontal scrollbar, but clamps offset smaller)
                window.Width = 1050;
                window.Height = 600;
                Refresh();
                AssertAllHeadersAndRowsAligned(grid, "TSVAL");

                // 3. Full maximize (wider than all columns and taller so new rows realize at the bottom)
                window.Width = 1700;
                window.Height = 960;
                Refresh();
                Assert.Equal(0, grid.HorizontalOffset, precision: 2);

                var expandedRowCount = grid.GetVisualDescendants().OfType<DataGridRow>().Count(r => r.IsVisible);
                Assert.True(expandedRowCount > initialRowCount, "Expected newly realized rows after maximizing taller.");

                AssertAllHeadersAndRowsAligned(grid, "STUDYID");
                AssertAllHeadersAndRowsAligned(grid, "TSPARM");
                AssertAllHeadersAndRowsAligned(grid, "TSVAL");
            }
            finally
            {
                window.Close();
            }

            void Refresh()
            {
                for (var i = 0; i < 3; i++)
                {
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                }
                window.UpdateLayout();
            }
        }, CancellationToken.None);
    }

    private static void AssertAllHeadersAndRowsAligned(DataGrid grid, string columnHeader)
    {
        var column = Assert.Single(grid.Columns, c => c.Header as string == columnHeader);
        var header = Assert.Single(
            grid.GetVisualDescendants().OfType<DataGridColumnHeader>(),
            h => ReferenceEquals(h.OwningColumn, column) && h.IsVisible);
        var headerX = header.TranslatePoint(default, grid)!.Value.X;

        var visibleRows = grid.GetVisualDescendants()
            .OfType<DataGridRow>()
            .Where(r => r.IsVisible)
            .OrderBy(r => r.Index)
            .ToArray();
        Assert.NotEmpty(visibleRows);

        foreach (var row in visibleRows)
        {
            var cell = row.Cells.FirstOrDefault(c => ReferenceEquals(c.Column, column));
            Assert.NotNull(cell);
            var cellX = cell!.TranslatePoint(default, grid)!.Value.X;
            Assert.True(
                Math.Abs(cellX - headerX) < 1.5,
                $"Row {row.Index} column '{columnHeader}' X ({cellX:F1}) misaligned with header X ({headerX:F1}) at HorizontalOffset={grid.HorizontalOffset:F1}.");
        }
    }
}
