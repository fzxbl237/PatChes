using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using PatChes.Controls.Arc;
using PatChes.Services.Interface;

namespace PatChes.Services;

public sealed class MessageService : IMessageService, IDisposable
{
    private ToastStack? _toastStack;

    public void Info(string message, Action? onClose = null)
    {
        Show(message, ToastKind.Info, onClose);
    }

    public void Success(string message, Action? onClose = null)
    {
        Show(message, ToastKind.Success, onClose);
    }

    public void Warning(string message, Action? onClose = null)
    {
        Show(message, ToastKind.Warning, onClose);
    }

    public void Error(string message, Action? onClose = null)
    {
        Show(message, ToastKind.Error, onClose);
    }

    public ILoadingMessageHandle Loading(string message, Action? onClose = null, TimeSpan? expiration = null)
    {
        if (GetToastStack() is not { } stack)
        {
            return new NoOpLoadingMessageHandle(onClose);
        }

        return ShowLoading(stack, message, onClose, expiration);
    }

    internal static ILoadingMessageHandle ShowLoading(
        ToastStack stack,
        string message,
        Action? onClose = null,
        TimeSpan? expiration = null)
    {
        var duration = expiration is { } value && value > TimeSpan.Zero ? value : (TimeSpan?)null;
        var id = stack.Show(new ToastOptions
        {
            Kind = ToastKind.Loading,
            Title = message,
            Duration = duration,
            OnClose = onClose
        });
        return new ToastLoadingMessageHandle(stack, id, onClose);
    }

    public void Dispose()
    {
        _toastStack = null;
    }

    private void Show(string message, ToastKind kind, Action? onClose = null)
    {
        void ShowOnUiThread()
        {
            if (GetToastStack() is not { } stack)
            {
                onClose?.Invoke();
                return;
            }

            stack.Show(new ToastOptions
            {
                Kind = kind,
                Title = message,
                OnClose = onClose
            });
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            ShowOnUiThread();
        }
        else
        {
            Dispatcher.UIThread.Post(ShowOnUiThread);
        }
    }

    private ToastStack? GetToastStack()
    {
        if (_toastStack is not null && TopLevel.GetTopLevel(_toastStack) is not null)
        {
            return _toastStack;
        }

        _toastStack = null;
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop ||
            desktop.MainWindow is not TopLevel mainWindow)
        {
            return null;
        }

        _toastStack = ToastHost.TryGetStack(mainWindow);
        return _toastStack;
    }

    private sealed class ToastLoadingMessageHandle(
        ToastStack stack,
        string toastId,
        Action? initialOnClose) : ILoadingMessageHandle
    {
        private Action? _initialOnClose = initialOnClose;
        private bool _finished;

        public void Success(string message, Action? onClose = null) => CompleteWith(ToastKind.Success, message, onClose);

        public void Info(string message, Action? onClose = null) => CompleteWith(ToastKind.Info, message, onClose);

        public void Warning(string message, Action? onClose = null) => CompleteWith(ToastKind.Warning, message, onClose);

        public void Error(string message, Action? onClose = null) => CompleteWith(ToastKind.Error, message, onClose);

        public void Close(Action? onClose = null)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                CloseOnUiThread(onClose);
            }
            else
            {
                Dispatcher.UIThread.Post(() => CloseOnUiThread(onClose));
            }
        }

        public void Dispose()
        {
            Close();
        }

        private void CompleteWith(ToastKind kind, string message, Action? onClose)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                CompleteOnUiThread(kind, message, onClose);
            }
            else
            {
                Dispatcher.UIThread.Post(() => CompleteOnUiThread(kind, message, onClose));
            }
        }

        private void CompleteOnUiThread(ToastKind kind, string message, Action? onClose)
        {
            if (_finished)
            {
                return;
            }

            _finished = true;
            var callback = onClose ?? _initialOnClose;
            _initialOnClose = null;

            if (stack.Contains(toastId))
            {
                stack.Update(toastId, new ToastUpdate
                {
                    Kind = kind,
                    Title = message,
                    OnClose = callback
                });
            }
            else
            {
                stack.Show(new ToastOptions
                {
                    Kind = kind,
                    Title = message,
                    OnClose = callback
                });
            }
        }

        private void CloseOnUiThread(Action? onClose)
        {
            if (_finished)
            {
                return;
            }

            _finished = true;
            _initialOnClose = null;
            if (!stack.DismissWithCallback(toastId, onClose))
            {
                onClose?.Invoke();
            }
        }
    }

    private sealed class NoOpLoadingMessageHandle(Action? initialOnClose) : ILoadingMessageHandle
    {
        private Action? _onClose = initialOnClose;
        private bool _closed;

        public void Success(string message, Action? onClose = null) => Close(onClose);

        public void Info(string message, Action? onClose = null) => Close(onClose);

        public void Warning(string message, Action? onClose = null) => Close(onClose);

        public void Error(string message, Action? onClose = null) => Close(onClose);

        public void Close(Action? onClose = null)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            var callback = onClose ?? _onClose;
            _onClose = null;
            callback?.Invoke();
        }

        public void Dispose()
        {
            Close();
        }
    }
}
