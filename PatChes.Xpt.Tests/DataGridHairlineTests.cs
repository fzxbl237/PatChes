using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PatChes.Controls.DataGrid;
using PatChes.Controls.TableView;
using DataGrid = PatChes.Controls.DataGrid.DataGrid;
using DataGridCell = PatChes.Controls.DataGrid.DataGridCell;
using DataGridColumnHeader = PatChes.Controls.DataGrid.DataGridColumnHeader;
using RecordTable = PatChes.Controls.TableView.TableView;
using TableViewColumn = PatChes.Controls.TableView.TableViewColumn;
using Window = AtomUI.Desktop.Controls.Window;

namespace PatChes.Xpt.Tests;

[Collection(HeadlessUiCollection.Name)]
public sealed class DataGridHairlineTests(TrialDesignHeadlessFixture headless)
{
    private sealed record SampleRow(string A, string B);

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2.0)]
    [InlineData(2.5)]
    public void GetThicknessMapsEveryScaleToOnePhysicalPixelAfterLayoutRounding(double scale)
    {
        var thickness = DataGridHairline.GetThickness(scale);
        var rounded = LayoutHelper.RoundLayoutValue(thickness, scale);

        Assert.True(rounded > 0);
        Assert.Equal(1.0, rounded * scale, precision: 6);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void GetThicknessFallsBackToOneDipForInvalidScale(double scale)
    {
        Assert.Equal(1.0, DataGridHairline.GetThickness(scale));
    }

    [Fact]
    public async Task DataGridCellsHeadersAndChromeUseOnePhysicalPixelGridLinesAt100PercentScale()
    {
        await headless.Session.Dispatch(() =>
        {
            var grid = new DataGrid
            {
                IsSearchBarVisible = false,
                GridLinesVisibility = DataGridGridLinesVisibility.Both,
                ItemsSource = new[] { new SampleRow("A1", "B1"), new SampleRow("A2", "B2") }
            };
            grid.Columns.Add(new DataGridTextColumn { Header = "A", Binding = new Binding(nameof(SampleRow.A)), Width = new GridLength(120) });
            grid.Columns.Add(new DataGridTextColumn { Header = "B", Binding = new Binding(nameof(SampleRow.B)), Width = new GridLength(120) });

            var window = new Window { Width = 400, Height = 240, Content = grid };
            window.Show();
            try
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                var expected = DataGridHairline.GetThickness(grid);
                Assert.Equal(1.0, expected * LayoutHelper.GetLayoutScale(grid), precision: 6);

                // Option B: display mode uses self-drawn DataGridCellsLayer (zero DataGridCell controls in body)
                Assert.Empty(grid.GetVisualDescendants().OfType<DataGridCell>());
                var bodyLayers = grid.GetVisualDescendants().OfType<DataGridCellsLayer>().ToList();
                Assert.NotEmpty(bodyLayers);
                Assert.All(bodyLayers, layer => Assert.Equal(expected, layer.RenderedGridLineThickness, precision: 6));

                var headers = grid.GetVisualDescendants().OfType<DataGridColumnHeader>().ToList();
                Assert.Equal(2, headers.Count);
                foreach (var header in headers)
                {
                    var headerRoot = header.GetVisualChildren().OfType<Border>().FirstOrDefault();
                    Assert.NotNull(headerRoot);
                    Assert.Equal(new Thickness(0, 0, expected, 0), headerRoot!.BorderThickness);
                }

                // Explicit BorderThickness must remain respected.
                grid.BorderThickness = new Thickness(2);
                window.UpdateLayout();
                var outerTableBorder = grid.GetVisualDescendants()
                    .OfType<Border>()
                    .FirstOrDefault(b => b.BorderThickness == new Thickness(2));
                Assert.NotNull(outerTableBorder);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task TableViewCellsAndHeadersUseOnePhysicalPixelGridLinesAt100PercentScale()
    {
        await headless.Session.Dispatch(() =>
        {
            var table = new RecordTable
            {
                SourceItems = new[] { new SampleRow("A1", "B1") }
            };
            table.Columns.Add(new TableViewColumn
            {
                Header = "A",
                Binding = RecordTable.CreateTextBinding<SampleRow>(r => r.A),
                Width = new GridLength(120)
            });
            table.Columns.Add(new TableViewColumn
            {
                Header = "B",
                Binding = RecordTable.CreateTextBinding<SampleRow>(r => r.B),
                Width = new GridLength(120)
            });

            var window = new Window { Width = 400, Height = 240, Content = table };
            window.Show();
            try
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                var expected = DataGridHairline.GetThickness(table);
                var expectedThickness = new Thickness(0, 0, expected, expected);

                var cells = table.GetVisualDescendants().OfType<TableViewCell>().ToList();
                Assert.NotEmpty(cells);
                Assert.All(cells, cell => Assert.Equal(expectedThickness, cell.BorderThickness));

                var headers = table.GetVisualDescendants().OfType<TableViewHeader>().ToList();
                Assert.Equal(2, headers.Count);
                Assert.All(headers, header => Assert.Equal(expectedThickness, header.BorderThickness));
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }
}
