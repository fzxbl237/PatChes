using System;
using System.Threading;
using System.Threading.Tasks;
using AtomUI.Desktop.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Microsoft.Extensions.DependencyInjection;
using PatChes.Controls.DataGrid;
using PatChes.ViewModels.Dialogs;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;

namespace PatChes.Services;

public class DialogHostService(IServiceProvider serviceProvider) : IDialogHostService
{
    public async Task<IDialogResult> ShowDialogAsync(string name, IDialogParameters? parameters, string dialogHostName = "Root")
    {
        parameters ??= new DialogParameters();
        using var floatingBarSuspend = FloatingBar.Suspend();
        var dialogContent = serviceProvider.GetRequiredKeyedService<Control>(name);
        if (dialogContent.DataContext is not DialogViewModelBase viewModel)
            throw new InvalidOperationException("A dialog's ViewModel must derive from DialogViewModelBase.");

        viewModel.Parameters = parameters;

        // AtomUI 没有 DialogHost 那样的 Opened 事件钩子，参数装载在显示之前完成
        await viewModel.OnDialogOpenedAsync(parameters, CancellationToken.None);

        var raw = await Dialog.ShowDialogModalAsync(
            dialogContent,
            viewModel,
            new DialogOptions
            {
                Title = parameters.ContainsKey("Title") ? parameters.GetValue<string>("Title") : null,
                IsFooterVisible = false,
                IsResizable = false,
                IsMaximizable = false,
                IsMinimizable = false,
                IsMaskClosable = false
            },
            GetMainWindow());

        var dialogResult = raw as IDialogResult ?? new DialogHostResult { Result = DialogButtonResult.Cancel };
        IDialogAware dialogAware = viewModel;
        await dialogAware.OnDialogClosingAsync(dialogResult, CancellationToken.None);
        await dialogAware.OnDialogClosedAsync(dialogResult, CancellationToken.None);
        return dialogResult;
    }

    private static TopLevel? GetMainWindow()
    {
        return Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
    }
}
