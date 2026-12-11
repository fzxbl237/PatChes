using System;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using PatChes.Controls.PdfPreview;
using PatChes.Services;
using Window = AtomUI.Desktop.Controls.Window;

namespace PatChes.Views;

public partial class AcrfPreviewWindow : Window
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly PdfViewer _viewer;

    public AcrfPreviewWindow()
    {
        AvaloniaXamlLoader.Load(this);
        _viewer = this.FindControl<PdfViewer>("Preview")!;
        Closed += (_, _) =>
        {
            _lifetime.Cancel();
            _lifetime.Dispose();
            _viewer.Dispose();
        };
    }

    internal AcrfPreviewWindow(AcrfPreviewService service, int pageNumber, int? projectId = null) : this() =>
        Opened += (_, _) => LoadDocument(service, pageNumber, projectId);

    private async void LoadDocument(AcrfPreviewService service, int pageNumber, int? projectId)
    {
        var token = _lifetime.Token;
        _viewer.ShowLoading();
        try
        {
            var document = projectId is { } id
                ? await service.LoadAsync(id, token)
                : await service.LoadCurrentAsync(token);
            token.ThrowIfCancellationRequested();
            if (document.Bytes is { } bytes)
                await _viewer.LoadDocumentAsync(bytes, pageNumber, token);
            else
                _viewer.ShowError(UiText.Get(document.Error ?? UiTextKey.AcrfPreviewLoadFailed));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            Console.Error.WriteLine($"aCRF preview failed: {ex.Message}");
            _viewer.ShowError(UiText.Get(UiTextKey.AcrfPreviewLoadFailed));
        }
    }
}
