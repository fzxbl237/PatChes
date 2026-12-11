using AsyncNavigation.Abstractions;
using Avalonia.Controls;
using Avalonia.Interactivity;
using PatChes.ViewModels;

namespace PatChes.Views;

public partial class SdtmDefineView : UserControl, IView
{
    public SdtmDefineView()
    {
        InitializeComponent();
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SdtmDefineViewModel viewModel && viewModel.LoadCommand.CanExecute(null))
            viewModel.LoadCommand.Execute(null);
    }
}