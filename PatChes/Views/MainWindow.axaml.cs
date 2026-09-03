using System.Linq;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using PatChes.Diagnostics;
using PatChes.Models;
using PatChes.ViewModels;
using Window = AtomUI.Desktop.Controls.Window;

namespace PatChes.Views;

public partial class MainWindow : Window
{
    private bool _isPointerPressedOnTitleBar;

    private PointerPressedEventArgs? _lastMousePressedEventArgs;
    

    public MainWindow()
    {
        InitializeComponent();
        AddHandler(InputElement.KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
    }
    
    private void InitializeComponent(){
        AvaloniaXamlLoader.Load(this);
    }
    

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.S || !e.KeyModifiers.HasFlag(KeyModifiers.Control))
            return;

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

    private void ProjectComboBoxOnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var comboBox = sender as ComboBox;
        var viewModel = DataContext as MainWindowViewModel;
        var added = e.AddedItems.Count > 0 ? string.Join(",", e.AddedItems.Cast<object>().Select(item => ProjectSwitchDiagnostics.Describe(item as Project))) : "<none>";
        var removed = e.RemovedItems.Count > 0 ? string.Join(",", e.RemovedItems.Cast<object>().Select(item => ProjectSwitchDiagnostics.Describe(item as Project))) : "<none>";

        ProjectSwitchDiagnostics.Write(
            "ProjectComboBox.SelectionChanged",
            $"added=[{added}],removed=[{removed}],selected={ProjectSwitchDiagnostics.Describe(comboBox?.SelectedItem as Project)},viewModel={ProjectSwitchDiagnostics.Describe(viewModel?.CurrentProject)},projectsCount={viewModel?.Projects.Count.ToString() ?? "<null>"}");
    }

    private void TitleBarOnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _isPointerPressedOnTitleBar = true;
            _lastMousePressedEventArgs = e;
        }
    }

    private void TitleBarOnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isPointerPressedOnTitleBar || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }
        _isPointerPressedOnTitleBar = false;
        if(_lastMousePressedEventArgs!=null)
            BeginMoveDrag(_lastMousePressedEventArgs);
    }

    private void TitleBarOnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _isPointerPressedOnTitleBar = false;
    }

    private void TitleBarOnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _isPointerPressedOnTitleBar = false;
    }
}