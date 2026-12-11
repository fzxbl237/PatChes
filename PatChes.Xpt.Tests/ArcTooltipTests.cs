using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using PatChes.Controls.Arc;
using PatChes.Controls.Buttons;
using ArcTooltip = PatChes.Controls.Arc.Tooltip;
using Window = AtomUI.Desktop.Controls.Window;

namespace PatChes.Xpt.Tests;

[Collection(HeadlessUiCollection.Name)]
public sealed class ArcTooltipTests(TrialDesignHeadlessFixture headless)
{
    [Fact]
    public async Task ArcTooltipOpensStringAndCustomSurfaceAndTracksThemeBrushes()
    {
        await headless.Session.Dispatch(() =>
        {
            var trigger = new Button { Content = "Copy", Width = 80, Height = 32 };
            ArcMotion.SetLevel(trigger, ArcMotionLevel.Off);
            ArcTooltip.SetTip(trigger, "Copy link");
            ArcTooltip.SetSide(trigger, TooltipSide.Right);
            ArcTooltip.SetMarginToAnchor(trigger, 10);

            var customSurface = new ArcTooltip
            {
                Content = new TextBlock { Text = "Validation detail" },
                Background = ThemeBrushes.ErrorTip,
                BorderBrush = ThemeBrushes.ErrorBorder,
                CornerRadius = new CornerRadius(8),
                MaxWidth = 366,
            };
            var customTrigger = new Border { Width = 80, Height = 32 };
            ArcMotion.SetLevel(customTrigger, ArcMotionLevel.Off);
            ArcTooltip.SetTip(customTrigger, customSurface);

            var emptyTrigger = new Border { Width = 40, Height = 32 };
            ArcMotion.SetLevel(emptyTrigger, ArcMotionLevel.Off);
            ArcTooltip.SetTip(emptyTrigger, "   ");

            var iconButton = new ButtonGroupItem
            {
                Label = "Save",
                Icon = new PathIcon(),
                IsIconOnly = true,
            };

            var host = new StackPanel
            {
                Children = { trigger, customTrigger, emptyTrigger, iconButton }
            };
            var window = new Window { Width = 600, Height = 400, Content = host };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();

                // String tip opens in an ArcPopup with default Tooltip bubble.
                ArcTooltip.SetIsOpen(trigger, true);
                Dispatcher.UIThread.RunJobs();

                var popup = ArcTooltip.GetPopup(trigger);
                Assert.NotNull(popup);
                Assert.True(popup.IsOpen);
                Assert.Equal(PlacementMode.Right, popup.RequestedPlacement);
                Assert.Equal(10, popup.MarginToAnchor);
                var bubble = Assert.IsType<ArcTooltip>(popup.Surface);
                Assert.Equal("Copy link", bubble.Content);

                // Updating tip text while open updates bubble content live.
                ArcTooltip.SetTip(trigger, "Copied!");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("Copied!", bubble.Content);

                // Closing resets IsOpen cleanly and allows reopening.
                ArcTooltip.SetIsOpen(trigger, false);
                Dispatcher.UIThread.RunJobs();
                Assert.False(popup.IsOpen);
                Assert.False(ArcTooltip.GetIsOpen(trigger));

                ArcTooltip.SetIsOpen(trigger, true);
                Dispatcher.UIThread.RunJobs();
                Assert.True(popup.IsOpen);
                ArcTooltip.SetIsOpen(trigger, false);
                Dispatcher.UIThread.RunJobs();

                // Custom Tooltip surface is hosted directly without double-wrapping.
                ArcTooltip.SetIsOpen(customTrigger, true);
                Dispatcher.UIThread.RunJobs();
                var customPopup = ArcTooltip.GetPopup(customTrigger);
                Assert.NotNull(customPopup);
                Assert.True(customPopup.IsOpen);
                Assert.Same(customSurface, customPopup.Surface);
                Assert.Equal(366, customSurface.MaxWidth);
                ArcTooltip.SetIsOpen(customTrigger, false);
                Dispatcher.UIThread.RunJobs();

                // Whitespace-only tips never open.
                ArcTooltip.SetIsOpen(emptyTrigger, true);
                Dispatcher.UIThread.RunJobs();
                Assert.Null(ArcTooltip.GetPopup(emptyTrigger));

                // ButtonGroupItem icon-only attaches Arc Tooltip (not Avalonia ToolTip).
                Assert.Equal("Save", ArcTooltip.GetTip(iconButton));
                Assert.Null(ToolTip.GetTip(iconButton));

                // Theme switching updates Tooltip brushes in place.
                ThemeBrushes.Apply(dark: false);
                var lightBg = ThemeBrushes.TooltipBackground.Color;
                var lightFg = ThemeBrushes.TooltipForeground.Color;
                ThemeBrushes.Apply(dark: true);
                Assert.NotEqual(lightBg, ThemeBrushes.TooltipBackground.Color);
                Assert.NotEqual(lightFg, ThemeBrushes.TooltipForeground.Color);
                ThemeBrushes.Apply(dark: false);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }
}
