using System;
using System.Linq;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using PatChes.Controls;
using PatChes.Controls.Toggles;
using PatChes.Services;
using PatChes.ViewModels;
using Window = AtomUI.Desktop.Controls.Window;

namespace PatChes.Views;

public partial class MainWindow : Window
{
    
    private bool _allowClose;
    private bool _confirmingClose;

    public MainWindow()
    {
        InitializeComponent();
        Hairline.Attach(this, Resources);
        if (this.FindControl<Button>("InterfacePreferencesButton") is { Flyout: Flyout flyout } button)
        {
            flyout.Popup.ShouldUseOverlayLayer = true;
            flyout.OverlayInputPassThroughElement = button;
        }
        BindPreferenceRow("InterfaceThemeLabel", "InterfaceThemePicker", UiTextKey.InterfaceTheme);
        BindPreferenceRow("InterfaceLanguageLabel", "InterfaceLanguagePicker", UiTextKey.InterfaceLanguage);
        BindPreferenceRow("InterfaceMotionLabel", "InterfaceMotionPicker", UiTextKey.InterfaceMotion);
        this.FindControl<SegmentedControl>("InterfaceThemePicker")?.AddHandler(
            InputElement.KeyDownEvent, OnThemePickerPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(InputElement.KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        Closing += OnClosing;
    }
    
    private void InitializeComponent(){
        AvaloniaXamlLoader.Load(this);
    }

    internal bool TryPrepareForUpdateExit()
    {
        if (ActiveTrialDesign() is { } editor && !editor.TrySaveBeforeClose())
            return false;

        _allowClose = true;
        return true;
    }

    internal void AllowCloseForUpdate()
    {
        _allowClose = true;
    }
    

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose)
            return;

        e.Cancel = true;
        if (_confirmingClose)
            return;

        _confirmingClose = true;
        try
        {
            if (!await UiDialog.ConfirmAsync(UiText.Get(UiTextKey.ExitPrompt), UiText.Get(UiTextKey.Exit)) ||
                (ActiveTrialDesign() is { } editor && !editor.TrySaveBeforeClose()))
                return;

            _allowClose = true;
            Close();
        }
        finally { _confirmingClose = false; }
    }

    private void BindPreferenceRow(string labelName, string pickerName, UiTextKey key)
    {
        // Observe the language catalog directly, including while the popup is already open.
        if (this.FindControl<TextBlock>(labelName) is { } label)
            UiText.Bind(label, TextBlock.TextProperty, key);
        if (this.FindControl<SegmentedControl>(pickerName) is { } picker)
            UiText.Bind(picker, AutomationProperties.NameProperty, key);
    }

    private void OnThemePickerPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        // Block a second selection during a theme change without dropping keyboard focus.
        if (DataContext is MainWindowViewModel { IsApplyingTheme: true } &&
            e.Key is Key.Left or Key.Right or Key.Home or Key.End or Key.Enter or Key.Space)
            e.Handled = true;
    }

    private void OnInterfacePreferencesButtonKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Down || sender is not Button button || button.Flyout is null)
            return;

        button.Flyout.ShowAt(button);
        e.Handled = true;
    }

    internal Point? GetThemeTransitionOrigin()
    {
        if (this.FindControl<SegmentedControl>("InterfaceThemePicker") is { IsVisible: true, SelectedIndex: >= 0 } picker &&
            picker.ContainerFromIndex(picker.SelectedIndex) is { IsVisible: true } segment &&
            segment.Bounds.Width > 0 && segment.Bounds.Height > 0 &&
            TopLevel.GetTopLevel(segment) is not null)
        {
            var screenPoint = segment.PointToScreen(new Point(segment.Bounds.Width / 2, segment.Bounds.Height / 2));
            return this.PointToClient(screenPoint);
        }

        if (this.FindControl<Button>("InterfacePreferencesButton") is { IsVisible: true } button &&
            button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
            button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), this) is { } origin)
        {
            return origin;
        }

        return null;
    }

    private void OnInterfacePreferencesMenuKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (this.FindControl<Button>("InterfacePreferencesButton") is { } button)
            {
                button.Flyout?.Hide();
                button.Focus(NavigationMethod.Tab);
            }
            e.Handled = true;
            return;
        }

        if (e.Key is not (Key.Up or Key.Down))
            return;

        string[] pickerNames = ["InterfaceThemePicker", "InterfaceLanguagePicker", "InterfaceMotionPicker"];
        var currentIndex = -1;
        if (e.Source is Visual source)
        {
            for (var i = 0; i < pickerNames.Length; i++)
            {
                if (this.FindControl<SegmentedControl>(pickerNames[i]) is { } candidate &&
                    (ReferenceEquals(source, candidate) || candidate.IsVisualAncestorOf(source)))
                {
                    currentIndex = i;
                    break;
                }
            }
        }

        var nextIndex = currentIndex < 0
            ? (e.Key == Key.Up ? pickerNames.Length - 1 : 0)
            : (currentIndex + (e.Key == Key.Down ? 1 : pickerNames.Length - 1)) % pickerNames.Length;

        if (this.FindControl<SegmentedControl>(pickerNames[nextIndex]) is { } picker)
            picker.ContainerFromIndex(Math.Max(0, picker.SelectedIndex))?.Focus(NavigationMethod.Directional);
        e.Handled = true;
    }

    private TrialDesignViewModel? ActiveTrialDesign() => this.GetVisualDescendants()
        .OfType<TrialDesignView>()
        .FirstOrDefault(view => view.IsEffectivelyVisible)?.DataContext as TrialDesignViewModel;

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.S || !e.KeyModifiers.HasFlag(KeyModifiers.Control))
            return;

        if (ActiveTrialDesign() is { } editor && editor.SaveCommand.CanExecute(null))
        {
            editor.SaveCommand.Execute(null);
            e.Handled = true;
            return;
        }

        var definesView = this.GetVisualDescendants()
            .OfType<Control>()
            .FirstOrDefault(control => control.GetType().Namespace == "PatChes.Views.Defines");
        if (definesView?.DataContext is not object viewModel ||
            viewModel.GetType().Namespace != "PatChes.ViewModels.Defines")
            return;

        var saveCommand = viewModel.GetType().GetProperty("SaveCommand")?.GetValue(viewModel) as ICommand;
        if (saveCommand?.CanExecute(null) != true)
            return;

        saveCommand.Execute(null);
        e.Handled = true;
    }

    
}