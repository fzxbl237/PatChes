using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using PatChes.Controls.Arc;
using ArcTooltip = PatChes.Controls.Arc.Tooltip;
using Window = AtomUI.Desktop.Controls.Window;

namespace PatChes.Xpt.Tests;

[Collection(HeadlessUiCollection.Name)]
public sealed class SidebarTests(TrialDesignHeadlessFixture headless)
{
    private static Sidebar CreateSampleSidebar(out SidebarItem projectGroup, out SidebarItem projects,
        out SidebarItem config, out SidebarItem fileGroup, out SidebarItem files, out SidebarItem sdtm)
    {
        projects = new SidebarItem { Key = "Projects", Label = "Projects", Icon = SidebarIcons.List };
        config = new SidebarItem { Key = "ProjectConfig", Label = "Project Config", Icon = SidebarIcons.Settings };
        projectGroup = new SidebarItem { Key = "Project", Label = "Project", Icon = SidebarIcons.LayoutGrid, IsExpanded = true };
        projectGroup.Items.Add(projects);
        projectGroup.Items.Add(config);

        files = new SidebarItem { Key = "Files", Label = "Files", Icon = SidebarIcons.FilePlus };
        fileGroup = new SidebarItem { Key = "File", Label = "File", Icon = SidebarIcons.Folder, IsExpanded = false };
        fileGroup.Items.Add(files);
        fileGroup.Items.Add(new SidebarItem { Key = "Xpt", Label = "XPT", Icon = SidebarIcons.Table });

        sdtm = new SidebarItem { Key = "SdtmDefine", Label = "SDTM Define", Icon = SidebarIcons.Database };

        var items = new AvaloniaList<SidebarItem> { projectGroup, fileGroup, sdtm };
        var sidebar = new Sidebar
        {
            ExpandedWidth = 240,
            IsCollapseButtonVisible = false,
            ResizeMode = SidebarResizeMode.Push,
            ItemsSource = items,
            SelectedKey = "Projects"
        };
        ArcMotion.SetLevel(sidebar, ArcMotionLevel.Off);
        return sidebar;
    }

    [Fact]
    public async Task SidebarSelectsByKeyGlidesMarkerAndRestsMarkerOnCollapsedParent()
    {
        await headless.Session.Dispatch(() =>
        {
            var sidebar = CreateSampleSidebar(out var projectGroup, out var projects, out var config,
                out _, out _, out var sdtm);

            var window = new Window { Width = 800, Height = 600, Content = sidebar };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();

                Assert.Same(projects, sidebar.SelectedItem);
                Assert.Equal("Projects", sidebar.SelectedKey);

                var projectsRow = sidebar.RowOf(projects);
                var projectGroupRow = sidebar.RowOf(projectGroup);
                Assert.NotNull(projectsRow);
                Assert.NotNull(projectGroupRow);
                Assert.True(projectsRow.IsSelected);
                Assert.Same(projectsRow, sidebar.MarkerRow);
                Assert.NotNull(sidebar.MarkerBlock);
                Assert.True(sidebar.MarkerBlock.HasTarget);

                // Collapsing parent keeps child selected and moves marker to parent (:current).
                projectGroup.IsExpanded = false;
                Dispatcher.UIThread.RunJobs();
                Assert.Same(projects, sidebar.SelectedItem);
                Assert.Same(projectGroupRow, sidebar.MarkerRow);
                Assert.True(projectGroupRow.IsCurrent);

                // Re-expanding returns marker to child row.
                projectGroup.IsExpanded = true;
                Dispatcher.UIThread.RunJobs();
                Assert.Same(projectsRow, sidebar.MarkerRow);
                Assert.False(projectGroupRow.IsCurrent);

                // Changing SelectedKey updates SelectedItem and invokes SelectionChanged.
                string? changedToKey = null;
                sidebar.SelectionChanged += (_, e) => changedToKey = e.NewKey;
                sidebar.SelectedKey = "SdtmDefine";
                Dispatcher.UIThread.RunJobs();

                Assert.Same(sdtm, sidebar.SelectedItem);
                Assert.Equal("SdtmDefine", changedToKey);
                Assert.Same(sidebar.RowOf(sdtm), sidebar.MarkerRow);
                Assert.False(projectsRow.IsSelected);

                // Parent cannot be selected directly; selecting it preserves current selection.
                sidebar.SelectedItem = projectGroup;
                Assert.Same(sdtm, sidebar.SelectedItem);

                // Selecting another child item works cleanly.
                sidebar.SelectedItem = config;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("ProjectConfig", sidebar.SelectedKey);
                Assert.Same(sidebar.RowOf(config), sidebar.MarkerRow);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task SidebarCollapsesToRailShowsTooltipsOpensFlyoutAndAdaptsToTheme()
    {
        await headless.Session.Dispatch(() =>
        {
            var sidebar = CreateSampleSidebar(out var projectGroup, out var projects, out _,
                out var fileGroup, out var files, out var sdtm);

            var invoked = new List<string?>();
            sidebar.ItemInvoked += (_, e) => invoked.Add(e.Item.Key);

            var window = new Window { Width = 800, Height = 600, Content = sidebar };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(240, sidebar.Width);
                var sdtmRow = sidebar.RowOf(sdtm)!;
                var fileGroupRow = sidebar.RowOf(fileGroup)!;
                Assert.Null(ArcTooltip.GetTip(sdtmRow));

                // Collapse to 64px rail.
                sidebar.ToggleCollapsed();
                Dispatcher.UIThread.RunJobs();

                Assert.True(sidebar.IsCollapsed);
                Assert.Equal(64, sidebar.Width);
                Assert.True(sdtmRow.IsRail);
                Assert.Equal("SDTM Define", ArcTooltip.GetTip(sdtmRow));
                Assert.Equal(TooltipSide.Right, ArcTooltip.GetSide(sdtmRow));
                // Selected child's marker rests on its parent row on the rail.
                Assert.Same(sidebar.RowOf(projectGroup), sidebar.MarkerRow);

                // Activating a parent row on the rail opens its flyout menu.
                sidebar.OnViewClicked(fileGroupRow.Node);
                Dispatcher.UIThread.RunJobs();
                Assert.NotNull(sidebar.Flyout);
                Assert.True(sidebar.Flyout.IsOpen);

                // Selecting a label update refreshes row label and rail tooltip live.
                sdtm.Label = "SDTM 定义";
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("SDTM 定义", sdtmRow.Label);
                Assert.Equal("SDTM 定义", ArcTooltip.GetTip(sdtmRow));

                // Expanding back closes the rail flyout and restores open width.
                sidebar.IsCollapsed = false;
                Dispatcher.UIThread.RunJobs();
                Assert.False(sidebar.Flyout.IsOpen);
                Assert.Equal(240, sidebar.Width);
                Assert.Null(ArcTooltip.GetTip(sdtmRow));

                // Activating a leaf item raises ItemInvoked and updates selection.
                fileGroup.IsExpanded = true;
                Dispatcher.UIThread.RunJobs();
                var filesRow = sidebar.RowOf(files)!;
                sidebar.OnViewClicked(filesRow.Node);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("Files", sidebar.SelectedKey);
                Assert.Contains("Files", invoked);

                // Theme switching updates Sidebar brushes in place.
                ThemeBrushes.Apply(dark: false);
                Assert.Equal(Color.Parse("#FCFCFC"), ThemeBrushes.SidebarPane.Color);
                Assert.Equal(Color.Parse("#1677FF"), ThemeBrushes.SidebarAccent.Color);
                ThemeBrushes.Apply(dark: true);
                Assert.Equal(Color.Parse("#1C1C1C"), ThemeBrushes.SidebarPane.Color);
                Assert.Equal(Color.Parse("#69B1FF"), ThemeBrushes.SidebarAccent.Color);
                ThemeBrushes.Apply(dark: false);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task SidebarAccordionModeKeepsAtMostOneTopLevelParentExpanded()
    {
        await headless.Session.Dispatch(() =>
        {
            var sidebar = CreateSampleSidebar(out var projectGroup, out var projects, out _,
                out var fileGroup, out _, out _);
            sidebar.IsAccordionMode = true;

            var window = new Window { Width = 800, Height = 600, Content = sidebar };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();

                // Initially only Project is expanded and remains expanded.
                Assert.True(projectGroup.IsExpanded);
                Assert.False(fileGroup.IsExpanded);

                // Expanding File via click collapses Project and rests marker on collapsed Project (:current).
                var fileGroupRow = sidebar.RowOf(fileGroup)!;
                var projectGroupRow = sidebar.RowOf(projectGroup)!;
                sidebar.OnViewClicked(fileGroupRow.Node);
                Dispatcher.UIThread.RunJobs();

                Assert.True(fileGroup.IsExpanded);
                Assert.False(projectGroup.IsExpanded);
                Assert.Same(projects, sidebar.SelectedItem);
                Assert.Same(projectGroupRow, sidebar.MarkerRow);
                Assert.True(projectGroupRow.IsCurrent);

                // Clicking the already-expanded File collapses it cleanly (all parents closed).
                sidebar.OnViewClicked(fileGroupRow.Node);
                Dispatcher.UIThread.RunJobs();
                Assert.False(fileGroup.IsExpanded);
                Assert.False(projectGroup.IsExpanded);

                // Programmatically expanding Project closes File when File is open.
                fileGroup.IsExpanded = true;
                Dispatcher.UIThread.RunJobs();
                Assert.True(fileGroup.IsExpanded);

                projectGroup.IsExpanded = true;
                Dispatcher.UIThread.RunJobs();
                Assert.True(projectGroup.IsExpanded);
                Assert.False(fileGroup.IsExpanded);

                // Disabling accordion mode allows multiple parents open; re-enabling keeps only selected item's parent open.
                sidebar.IsAccordionMode = false;
                fileGroup.IsExpanded = true;
                Dispatcher.UIThread.RunJobs();
                Assert.True(projectGroup.IsExpanded);
                Assert.True(fileGroup.IsExpanded);

                sidebar.IsAccordionMode = true;
                Dispatcher.UIThread.RunJobs();
                Assert.True(projectGroup.IsExpanded);
                Assert.False(fileGroup.IsExpanded);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }
}
