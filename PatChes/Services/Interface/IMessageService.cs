using System;

namespace PatChes.Services.Interface;

public interface ILoadingMessageHandle : IDisposable
{
    void Success(string message, Action? onClose = null);

    void Info(string message, Action? onClose = null);

    void Warning(string message, Action? onClose = null);

    void Error(string message, Action? onClose = null);

    void Close(Action? onClose = null);
}

public interface IMessageService
{
    void Info(string message, Action? onClose = null);

    void Success(string message, Action? onClose = null);

    void Warning(string message, Action? onClose = null);

    void Error(string message, Action? onClose = null);

    ILoadingMessageHandle Loading(string message, Action? onClose = null, TimeSpan? expiration = null);
}