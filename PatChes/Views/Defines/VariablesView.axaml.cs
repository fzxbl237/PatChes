using System;
using System.Threading;
using System.Threading.Tasks;
using AsyncNavigation.Abstractions;
using Avalonia.Controls;
using PatChes.ViewModels.Defines;
using ReactiveUI;
using ReactiveUI.Primitives.Disposables;

namespace PatChes.Views.Defines;

public partial class VariablesView : UserControl, IActivatableView, IView
{
    public VariablesView()
    {
        InitializeComponent();
        this.WhenActivated((MultipleDisposable disposables) =>
        {
            if (DataContext is not VariablesViewModel vm)
                return;

            disposables.Add(vm.RegisterActiveProjectRefresh(() => LoadAsync(vm)));
            if (!vm.IsInitialLoadCompleted)
                _ = LoadAsync(vm);
        });
    }

    private async Task LoadAsync(VariablesViewModel vm)
    {
        await vm.ExecuteLoadingAsync(async () =>
        {
            //await Task.Delay(200);
            await vm.LoadInitialDataAsync();
            await WaitForGridLayoutAsync();

            vm.CompleteInitialLoad();
        });
    }

    private Task WaitForGridLayoutAsync()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler? handler = null;
        handler = (_, _) =>
        {
            VariablesGrid.LayoutUpdated -= handler;
            completion.TrySetResult();
        };
        VariablesGrid.LayoutUpdated += handler;
        VariablesGrid.InvalidateMeasure();
        return completion.Task;
    }
}
