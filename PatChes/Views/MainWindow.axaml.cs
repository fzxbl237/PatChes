using System.Linq;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using PatChes.Services;
using PatChes.ViewModels;
using Window = AtomUI.Desktop.Controls.Window;

namespace PatChes.Views;

public partial class MainWindow : Window
{
    
    private bool _allowClose;

    public MainWindow()
    {
        InitializeComponent();
        AddHandler(InputElement.KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        Closing += OnClosing;
    }
    
    private void InitializeComponent(){
        AvaloniaXamlLoader.Load(this);
    }
    

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose)
            return;

        e.Cancel = true;
        var confirmed = await UiDialog.ConfirmAsync("确定要退出吗？", "退出");
        if (!confirmed)
            return;

        _allowClose = true;
        Close();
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

    
}