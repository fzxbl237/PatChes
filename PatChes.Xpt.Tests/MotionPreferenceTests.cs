using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using PatChes.Controls;
using PatChes.Controls.Arc;
using PatChes.Controls.Toggles;
using PatChes.Services;
using Window = AtomUI.Desktop.Controls.Window;

namespace PatChes.Xpt.Tests;

[Collection(HeadlessUiCollection.Name)]
public sealed class MotionPreferenceTests(TrialDesignHeadlessFixture headless)
{
    [Fact]
    public void UnsetPreferenceFollowsSystemMotionAndTracksSystemChangesUntilOverridden()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"patches_motion_{Guid.NewGuid():N}.json");
        try
        {
            var systemEnabled = false;
            var settings = new SettingsService(tempPath);
            var app = new App(settings, () => systemEnabled);

            Assert.Equal(ArcMotionLevel.Off, app.EffectiveMotionLevel);
            Assert.Equal(UiMotion.Off, app.MotionPreference);

            // System turns animations back on -> automatically follows Full
            ArcMotionLevel? observed = null;
            app.MotionLevelChanged += level => observed = level;
            systemEnabled = true;
            Assert.True(app.RefreshSystemMotion());
            Assert.Equal(ArcMotionLevel.Full, app.EffectiveMotionLevel);
            Assert.Equal(UiMotion.Full, app.MotionPreference);
            Assert.Equal(ArcMotionLevel.Full, observed);

            // Explicit user selection overrides system detection and stops auto-overwriting
            Assert.True(app.ChangeMotionPreference(UiMotion.Reduced));
            Assert.Equal(ArcMotionLevel.Reduced, app.EffectiveMotionLevel);
            Assert.Equal(UiMotion.Reduced, app.MotionPreference);

            systemEnabled = false;
            Assert.False(app.RefreshSystemMotion());
            Assert.Equal(ArcMotionLevel.Reduced, app.EffectiveMotionLevel);
        }
        finally
        {
            try { File.Delete(tempPath); } catch { }
        }
    }

    [Fact]
    public async Task ExplicitMotionPreferencePersistsAcrossRestartsAndOverridesSystemSetting()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"patches_motion_{Guid.NewGuid():N}.json");
        try
        {
            var settings = new SettingsService(tempPath);
            await settings.SetAsync(UiMotion.PreferenceKey, UiMotion.Reduced);
            await settings.SaveAsync();

            var reloaded = new SettingsService(tempPath);
            var appWhenSystemOn = new App(reloaded, () => true);
            Assert.Equal(ArcMotionLevel.Reduced, appWhenSystemOn.EffectiveMotionLevel);
            Assert.Equal(UiMotion.Reduced, appWhenSystemOn.MotionPreference);

            var appWhenSystemOff = new App(reloaded, () => false);
            Assert.Equal(ArcMotionLevel.Reduced, appWhenSystemOff.EffectiveMotionLevel);
            Assert.False(appWhenSystemOff.RefreshSystemMotion());
        }
        finally
        {
            try { File.Delete(tempPath); } catch { }
        }
    }

    [Fact]
    public async Task ArcMotionLevelPropagatesToSidebarThemeTransitionAndSegmentedControl()
    {
        await headless.Session.Dispatch(() =>
        {
            var sidebar = new Sidebar();
            var segmented = new SegmentedControl
            {
                ItemsSource = new[]
                {
                    new SegmentedOption(UiMotion.Full, "Full"),
                    new SegmentedOption(UiMotion.Reduced, "Reduced"),
                    new SegmentedOption(UiMotion.Off, "Off")
                },
                SelectedIndex = 0
            };
            var panel = new StackPanel();
            panel.Children.Add(sidebar);
            panel.Children.Add(segmented);

            var window = new Window { Width = 600, Height = 400, Content = panel };
            ArcMotion.SetLevel(window, ArcMotionLevel.Full);
            window.Show();
            try
            {
                Refresh();
                Assert.True(ThemeTransition.IsMotionEnabled(window));
                Assert.Contains(ArcMotion.FullPseudoClass, sidebar.Classes);
                Assert.DoesNotContain(ArcMotion.ReducedPseudoClass, sidebar.Classes);

                // Reduced: disables heavy ThemeTransition and switches Sidebar to :motion-reduced (no Width spring)
                ArcMotion.SetLevel(window, ArcMotionLevel.Reduced);
                Refresh();
                Assert.False(ThemeTransition.IsMotionEnabled(window));
                Assert.DoesNotContain(ArcMotion.FullPseudoClass, sidebar.Classes);
                Assert.Contains(ArcMotion.ReducedPseudoClass, sidebar.Classes);

                // Off: clears all motion pseudo-classes and snaps SegmentedControl cleanly
                ArcMotion.SetLevel(window, ArcMotionLevel.Off);
                Refresh();
                Assert.False(ThemeTransition.IsMotionEnabled(window));
                Assert.DoesNotContain(ArcMotion.FullPseudoClass, sidebar.Classes);
                Assert.DoesNotContain(ArcMotion.ReducedPseudoClass, sidebar.Classes);
                segmented.SelectedIndex = 2;
                Refresh();
                Assert.Equal(2, segmented.SelectedIndex);
            }
            finally
            {
                window.Close();
            }

            void Refresh()
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
        }, CancellationToken.None);
    }
}
