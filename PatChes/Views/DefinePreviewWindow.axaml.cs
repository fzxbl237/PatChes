using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using PatChes.Controls;
using PatChes.Controls.Arc;
using PatChes.Services;
using PatChes.Services.Interface;
using Window = AtomUI.Desktop.Controls.Window;

namespace PatChes.Views;

public partial class DefinePreviewWindow : Window
{
    private readonly Grid _rootGrid;
    private readonly ToastStack _toastStack;
    private ILoadingMessageHandle? _loadingMessage;
    private readonly Control _loadError;
    private readonly AcrfPreviewService? _acrfPreviewService;
    private readonly int _projectId;
    private readonly DispatcherTimer _navigationTimeout = new() { Interval = TimeSpan.FromSeconds(30) };
    private NativeWebView? _webView;
    private PreviewDocument? _document;
    private bool _adapterReady;
    private bool _navigationStarted;
    private bool _finished;
    private bool _isClosed;

    public DefinePreviewWindow()
    {
        InitializeComponent();
        Hairline.Attach(this, Resources);
        _rootGrid = this.FindControl<Grid>("RootGrid")!;
        _toastStack = this.FindControl<ToastStack>("ToastStack")!;
        _loadError = this.FindControl<Control>("LoadError")!;
        _navigationTimeout.Tick += (_, _) => FinishNavigation(success: false);
        Opened += OnOpened;
        Closed += OnClosed;
    }

    internal DefinePreviewWindow(AcrfPreviewService acrfPreviewService, int projectId) : this() =>
        (_acrfPreviewService, _projectId) = (acrfPreviewService, projectId);

    internal bool IsClosed => _isClosed;

    internal ToastStack Messages => _toastStack;

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    private void OnOpened(object? sender, EventArgs e)
    {
        _loadingMessage = MessageService.ShowLoading(
            _toastStack,
            UiText.Get(UiTextKey.LoadingDefineXmlPreview));
        // Give the loading message a chance to paint, then start WebView initialization
        // while XML generation and the stylesheet transform are still running.
        Dispatcher.UIThread.Post(AttachWebView, DispatcherPriority.Background);
    }

    private void AttachWebView()
    {
        if (_isClosed)
            return;

        try
        {
            var webView = new PreviewWebView { Background = Background, IsVisible = false };
            webView.AdapterCreated += OnAdapterCreated;
            webView.PropertyChanged += OnWebViewPropertyChanged;
            webView.NavigationStarted += OnNavigationStarted;
            webView.NewWindowRequested += OnNewWindowRequested;
            webView.NavigationCompleted += OnNavigationCompleted;
            _webView = webView;
            _rootGrid.Children.Insert(0, webView);
        }
        catch (Exception exception)
        {
            FinishNavigation(success: false);
            Console.Error.WriteLine($"Define-XML preview initialization failed: {exception.Message}");
        }
    }

    internal void SetDocument(PreviewDocument document)
    {
        if (_isClosed || _finished)
        {
            document.Dispose();
            return;
        }

        _document = document;
        _navigationTimeout.Start();
        TryNavigate();
    }

    private void OnAdapterCreated(object? sender, WebViewAdapterEventArgs e)
    {
        _adapterReady = true;
        TryNavigate();
    }

    private void TryNavigate()
    {
        if (_isClosed || _finished || _navigationStarted || !_adapterReady || _webView == null || _document == null)
            return;

        _navigationStarted = true;
        // Restart timeout once WebView2 adapter is ready and actual navigation begins.
        _navigationTimeout.Stop();
        _navigationTimeout.Start();
        try
        {
            if (_document.FileUri is { } fileUri)
            {
                _webView.Navigate(fileUri);
            }
            else
            {
                try
                {
                    _webView.NavigateToString(_document.Html!, new Uri("about:blank"));
                }
                catch (Exception exception) when (exception is ArgumentException or COMException)
                {
                    // Fallback to a temporary file if WebView2 rejects the inline HTML payload.
                    Console.Error.WriteLine($"Define-XML inline navigation rejected ({exception.Message}); falling back to temporary file.");
                    var fallbackDocument = _document.MaterializeToFile();
                    _document.Dispose();
                    _document = fallbackDocument;
                    _webView.Navigate(fallbackDocument.FileUri!);
                }
            }
        }
        catch (Exception exception)
        {
            FinishNavigation(success: false);
            Console.Error.WriteLine($"Define-XML preview navigation failed: {exception.Message}");
        }
    }

    private void OnWebViewPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == NativeWebView.AdapterInfoProperty &&
            _webView?.AdapterInfo is DetailedWebViewAdapterInfo { UnavailableReason: not null })
            FinishNavigation(success: false);
    }

    internal void OnNavigationStarted(object? sender, WebViewNavigationStartingEventArgs e)
    {
        // Moving from about:blank to a file must not make unrelated local files navigable.
        if (TryHandleAcrfNavigation(e.Request) ||
            (_document?.FileUri is { } fileUri && e.Request is { IsFile: true } request && !IsSamePreviewFile(request, fileUri)))
            e.Cancel = true;
    }

    internal void OnNewWindowRequested(object? sender, WebViewNewWindowRequestedEventArgs e)
    {
        if (TryHandleAcrfNavigation(e.Request))
            e.Handled = true;
    }

    private bool TryHandleAcrfNavigation(Uri? request)
    {
        if (request is not { IsAbsoluteUri: true } ||
            _document is not { AcrfPageLinkPrefix: { } prefix } document ||
            _acrfPreviewService is not { } service ||
            !request.AbsoluteUri.StartsWith(prefix, StringComparison.Ordinal) ||
            !int.TryParse(request.AbsoluteUri.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var page) ||
            page <= 0)
            return false;

        // Cancel the WebView request synchronously, then open the owned window outside its native callback.
        Dispatcher.UIThread.Post(() =>
        {
            if (!_isClosed && _document == document)
                new AcrfPreviewWindow(service, page, _projectId).Show(this);
        });
        return true;
    }

    private void OnNavigationCompleted(object? sender, WebViewNavigationCompletedEventArgs e)
    {
        if (!_navigationStarted || (_document?.FileUri is { } fileUri && !IsSamePreviewFile(e.Request, fileUri)))
            return;

        FinishNavigation(e.IsSuccess);
    }

    internal static bool IsSamePreviewFile(Uri? request, Uri fileUri)
    {
        if (request is not { IsFile: true })
            return false;

        if (request == fileUri)
            return true;

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(
            Path.GetFullPath(request.LocalPath),
            Path.GetFullPath(fileUri.LocalPath),
            comparison);
    }

    private void FinishNavigation(bool success)
    {
        if (_isClosed || _finished)
            return;

        _finished = true;
        _navigationTimeout.Stop();
        if (!success)
            _document?.Dispose();

        void ApplyFinishedState()
        {
            if (_isClosed)
                return;

            _loadError.IsVisible = !success;
            if (success && _webView != null)
                _webView.IsVisible = true;
        }

        if (_loadingMessage is { } loadingMessage)
        {
            _loadingMessage = null;
            loadingMessage.Close(ApplyFinishedState);
        }
        else
        {
            ApplyFinishedState();
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _isClosed = true;
        _loadingMessage = null;
        _toastStack.Dismiss();
        _navigationTimeout.Stop();
        if (_webView != null)
        {
            _webView.AdapterCreated -= OnAdapterCreated;
            _webView.PropertyChanged -= OnWebViewPropertyChanged;
            _webView.NavigationStarted -= OnNavigationStarted;
            _webView.NewWindowRequested -= OnNewWindowRequested;
            _webView.NavigationCompleted -= OnNavigationCompleted;
            _rootGrid.Children.Remove(_webView);
        }
        _document?.Dispose();
        _document = null;
    }

    internal class PreviewWebView : NativeWebView
    {
        private const int NotEnoughQuota = unchecked((int)0x80070718);

        protected override Type StyleKeyOverride => typeof(NativeWebView);

        protected sealed override void OnGotFocus(FocusChangedEventArgs e)
        {
            try
            {
                ForwardFocus(e);
            }
            catch (COMException exception) when (OperatingSystem.IsWindows() && exception.HResult == NotEnoughQuota)
            {
                // Let activation finish if MoveFocus fails. Later focus changes still use the normal path.
                Console.Error.WriteLine("Define-XML preview WebView2 focus transfer failed (0x80070718).");
            }
        }

        protected virtual void ForwardFocus(FocusChangedEventArgs e) => base.OnGotFocus(e);
    }

    internal sealed class PreviewDocument : IDisposable
    {
        // WebView2 NavigateToString takes a UTF-16 LPCWSTR and rejects payloads exceeding 2 MiB
        // (plus internal data-URI overhead). Enforce a conservative 1 MiB ceiling across both
        // UTF-16 and UTF-8 encodings so large ASCII or CJK documents always load via a local file.
        private const int MaxWebView2HtmlBytes = 1024 * 1024;

        private PreviewDocument(string? html, Uri? fileUri, string? acrfPageLinkPrefix) =>
            (Html, FileUri, AcrfPageLinkPrefix) = (html, fileUri, acrfPageLinkPrefix);

        internal string? Html { get; }
        internal Uri? FileUri { get; }
        internal string? AcrfPageLinkPrefix { get; }

        internal static PreviewDocument Create(string html, bool webView2, string? acrfPageLinkPrefix = null)
        {
            var utf16Bytes = (long)html.Length * sizeof(char);
            if (!webView2 || (utf16Bytes < MaxWebView2HtmlBytes && Encoding.UTF8.GetByteCount(html) < MaxWebView2HtmlBytes))
                return new PreviewDocument(html, null, acrfPageLinkPrefix);

            return CreateFileDocument(html, acrfPageLinkPrefix);
        }

        internal PreviewDocument MaterializeToFile()
        {
            if (FileUri != null)
                return this;

            return CreateFileDocument(Html ?? string.Empty, AcrfPageLinkPrefix);
        }

        private static PreviewDocument CreateFileDocument(string html, string? acrfPageLinkPrefix)
        {
            // WebView2 NavigateToString rejects large documents. A local file also keeps
            // fragment links in the same document without changing the generated HTML.
            var directory = Directory.CreateTempSubdirectory("patches-define-preview-");
            var path = Path.Combine(directory.FullName, "define.html");
            var fileUri = new UriBuilder { Scheme = Uri.UriSchemeFile, Host = string.Empty, Path = path }.Uri;
            var document = new PreviewDocument(null, fileUri, acrfPageLinkPrefix);
            try
            {
                File.WriteAllText(path, html, Encoding.UTF8);
                return document;
            }
            catch
            {
                document.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            if (FileUri == null)
                return;

            try
            {
                File.Delete(FileUri.LocalPath);
                Directory.Delete(Path.GetDirectoryName(FileUri.LocalPath)!);
            }
            catch (DirectoryNotFoundException)
            {
                // Cleanup may already have run.
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Define-XML preview cleanup failed: {exception.Message}");
            }
        }
    }
}
