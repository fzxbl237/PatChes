using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PatChes.Controls.DataGrid;
using DataGrid = PatChes.Controls.DataGrid.DataGrid;
using DataGridTextColumn = PatChes.Controls.DataGrid.DataGridTextColumn;
using Window = AtomUI.Desktop.Controls.Window;

namespace PatChes.Xpt.Tests;

[Collection(HeadlessUiCollection.Name)]
public sealed class DataGridFrozenEdgeOverlayTests(TrialDesignHeadlessFixture headless)
{
    private sealed record SampleRow(string A, string B, string C, string D, string E);

    [Fact]
    public async Task ComputesArcStyleEdgeAndShadowMetricsAcrossScrollPositionsAndHeights()
    {
        await headless.Session.Dispatch(() =>
        {
            var grid = CreateGrid(leftFrozen: 1, rightFrozen: 1, rowCount: 3, canReorder: false);
            var viewport = new Size(360, 400);

            // Total columns: 5 * 100 = 500; left=100, right=100, scrollable=300, scrollableVisible=160, maxHOff=140.
            // At HorizontalOffset = 0: left edge visible (no left shadow), right edge + 10px right shadow visible,
            // and contentBottom is clamped to 3 rows * RowHeight instead of full 400px viewport.
            var atStart = DataGridFrozenEdgeOverlay.ComputeMetrics(grid, viewport, isHeader: false);
            Assert.True(atStart.HasLeftEdge);
            Assert.False(atStart.HasLeftShadow);
            Assert.Equal(100, atStart.LeftEdgeX);
            Assert.Equal(0, atStart.LeftShadowWidth);
            Assert.True(atStart.HasRightEdge);
            Assert.True(atStart.HasRightShadow);
            Assert.Equal(260, atStart.RightEdgeX);
            Assert.Equal(DataGridFrozenEdgeOverlay.ShadowWidth, atStart.RightShadowWidth);
            Assert.Equal(3 * grid.RowHeight, atStart.ContentBottom);

            // Header overlay always spans full header height even if there are 0 rows.
            var headerMetrics = DataGridFrozenEdgeOverlay.ComputeMetrics(grid, new Size(360, 34), isHeader: true);
            Assert.Equal(34, headerMetrics.ContentBottom);
            Assert.True(headerMetrics.HasLeftEdge);
            Assert.True(headerMetrics.HasRightShadow);

            // Scrolled to middle (HorizontalOffset = 50): both left and right shadows active.
            grid.SetHorizontalOffset(50);
            var atMiddle = DataGridFrozenEdgeOverlay.ComputeMetrics(grid, viewport, isHeader: false);
            Assert.True(atMiddle.HasLeftShadow);
            Assert.Equal(DataGridFrozenEdgeOverlay.ShadowWidth, atMiddle.LeftShadowWidth);
            Assert.True(atMiddle.HasRightShadow);
            Assert.Equal(DataGridFrozenEdgeOverlay.ShadowWidth, atMiddle.RightShadowWidth);

            // Scrolled to far right (HorizontalOffset = 140): left shadow active, right shadow hidden.
            grid.SetHorizontalOffset(140);
            var atEnd = DataGridFrozenEdgeOverlay.ComputeMetrics(grid, viewport, isHeader: false);
            Assert.True(atEnd.HasLeftShadow);
            Assert.True(atEnd.HasRightEdge);
            Assert.False(atEnd.HasRightShadow);
            Assert.Equal(0, atEnd.RightShadowWidth);

            // With row reorder drag handle enabled, left frozen edge shifts right by RowDragHandleOffset.
            grid.CanUserReorderRows = true;
            var withHandle = DataGridFrozenEdgeOverlay.ComputeMetrics(grid, viewport, isHeader: false);
            Assert.Equal(100 + grid.RowDragHandleOffset, withHandle.LeftEdgeX);
        }, CancellationToken.None);
    }

    [Fact]
    public async Task GridUsesSelfDrawnFrozenEdgeOverlayWithoutBoxShadowBordersAndAdaptsToTheme()
    {
        await headless.Session.Dispatch(() =>
        {
            var grid = CreateGrid(leftFrozen: 1, rightFrozen: 1, rowCount: 4, canReorder: false);
            var window = new Window
            {
                Width = 360,
                Height = 260,
                Content = grid
            };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();

                var overlays = grid.GetVisualDescendants().OfType<DataGridFrozenEdgeOverlay>().ToList();
                Assert.Equal(2, overlays.Count);

                // Ensure no legacy BoxShadow Border shadows remain inside DataGridScrollPanel or HeadersPresenter.
                var legacyShadowBorders = grid.GetVisualDescendants()
                    .OfType<Border>()
                    .Where(b => b.ZIndex == 5 && b.BoxShadow.Count > 0)
                    .ToList();
                Assert.Empty(legacyShadowBorders);

                // Rebuilding columns must keep the header frozen edge overlay attached.
                grid.Columns.Add(new DataGridTextColumn { Header = "F", Width = new GridLength(100), Binding = new Binding(nameof(SampleRow.E)) });
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(2, grid.GetVisualDescendants().OfType<DataGridFrozenEdgeOverlay>().Count());

                // Theme switching updates FrozenEdgeShadow alpha for balanced contrast in both light and dark modes.
                ThemeBrushes.Apply(dark: false);
                Assert.Equal(Color.FromArgb(28, 0, 0, 0), ThemeBrushes.FrozenEdgeShadow.Color);
                ThemeBrushes.Apply(dark: true);
                Assert.Equal(Color.FromArgb(82, 0, 0, 0), ThemeBrushes.FrozenEdgeShadow.Color);
                ThemeBrushes.Apply(dark: false);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    private static DataGrid CreateGrid(int leftFrozen, int rightFrozen, int rowCount, bool canReorder)
    {
        var grid = new DataGrid
        {
            LeftFrozenColumnCount = leftFrozen,
            RightFrozenColumnCount = rightFrozen,
            CanUserReorderRows = canReorder,
            RowHeight = 32,
            ColumnHeaderHeight = 34,
            IsSearchBarVisible = false,
            ItemsSource = Enumerable.Range(0, rowCount)
                .Select(i => new SampleRow($"A{i}", $"B{i}", $"C{i}", $"D{i}", $"E{i}"))
                .ToList()
        };
        grid.Columns.Add(new DataGridTextColumn { Header = "A", Width = new GridLength(100), Binding = new Binding(nameof(SampleRow.A)) });
        grid.Columns.Add(new DataGridTextColumn { Header = "B", Width = new GridLength(100), Binding = new Binding(nameof(SampleRow.B)) });
        grid.Columns.Add(new DataGridTextColumn { Header = "C", Width = new GridLength(100), Binding = new Binding(nameof(SampleRow.C)) });
        grid.Columns.Add(new DataGridTextColumn { Header = "D", Width = new GridLength(100), Binding = new Binding(nameof(SampleRow.D)) });
        grid.Columns.Add(new DataGridTextColumn { Header = "E", Width = new GridLength(100), Binding = new Binding(nameof(SampleRow.E)) });
        return grid;
    }
}
