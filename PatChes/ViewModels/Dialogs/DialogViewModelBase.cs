using System.Threading;
using System.Threading.Tasks;
using AtomUI.Desktop.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using PatChes.Services;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;

namespace PatChes.ViewModels.Dialogs;

/// <summary>
/// AtomUI Dialog 版对话框基类。ViewModel 继承它即可获得参数装载与关闭回传能力，
/// 由 <see cref="DialogHostService" /> 负责装载与显示。
/// </summary>
public abstract class DialogViewModelBase : ObservableObject, IDialogHostAware, IDialogAwareDataContext
{
    private IDialog? _dialog;
    private IDialogResult? _pendingResult;

    public IDialogParameters? Parameters { get; set; } = new DialogParameters();

    public abstract Task OnDialogOpenedAsync(IDialogParameters? parameters, CancellationToken cancellationToken);

    protected static void EnsureTitle(IDialogParameters? parameters, string title)
    {
        if (parameters is null || parameters.ContainsKey("Title"))
            return;

        parameters.Add("Title", title);
    }

    void IDialogAwareDataContext.NotifyAttachedToDialog(IDialog dialog)
    {
        _dialog = dialog;
        if (_pendingResult is null)
            return;

        // OnDialogOpenedAsync 在对话框显示之前执行，此时还没有可用的会话，
        // 只能等 Opened 之后再回传结果，行为与原来的 DialogHost.Close 一致。
        var pendingResult = _pendingResult;
        _pendingResult = null;
        dialog.Opened += (_, _) => dialog.Done(pendingResult);
    }

    void IDialogAwareDataContext.NotifyClosed() => _dialog = null;

    /// <summary>关闭对话框并回传结果。</summary>
    protected void Close(IDialogResult? result)
    {
        if (_dialog is null)
        {
            _pendingResult = result;
            return;
        }

        _dialog.Done(result);
    }

    protected void Close() => _dialog?.Done();
}
