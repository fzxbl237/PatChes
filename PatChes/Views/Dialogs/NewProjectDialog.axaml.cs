using System;
using System.IO;
using AtomUI.Controls;
using AtomUI.Desktop.Controls;
using Avalonia.Controls;
using PatChes.Extensions;
using PatChes.ViewModels.Dialogs;

namespace PatChes.Views.Dialogs;

public partial class NewProjectDialog : UserControl
{
    public NewProjectDialog()
    {
        InitializeComponent();
    }

    private void HandleCurrentChangeRequested(object? sender, StepsCurrentChangeRequestedEventArgs e)
    {
        if (DataContext is NewProjectViewModel viewModel)
        {
            viewModel.TryNavigateToStepAsync(e.Current).AwaitWithOpt();
        }
    }

    private void HandlePdfUploadAboutToScheduling(object? sender, UploadTaskAboutToSchedulingEventArgs e)
    {
        var ext = Path.GetExtension(e.UploadFileInfo.Name);
        if (!ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            e.Result = UploadPredicateResult.Cancel;
            e.CancelReason = "仅支持上传 .pdf 文件";
            (DataContext as NewProjectViewModel)?.NotifyInvalidFileRejected($"文件 {e.UploadFileInfo.Name} 不是 PDF 格式，已忽略。");
        }
    }

    private void HandleXptUploadAboutToScheduling(object? sender, UploadTaskAboutToSchedulingEventArgs e)
    {
        var ext = Path.GetExtension(e.UploadFileInfo.Name);
        if (!ext.Equals(".xpt", StringComparison.OrdinalIgnoreCase))
        {
            e.Result = UploadPredicateResult.Cancel;
            e.CancelReason = "仅支持上传 .xpt 文件";
            (DataContext as NewProjectViewModel)?.NotifyInvalidFileRejected($"文件 {e.UploadFileInfo.Name} 不是 XPT 格式，已忽略。");
        }
    }
}
