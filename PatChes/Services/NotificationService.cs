using System;
using AtomUI.Desktop.Controls;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using PatChes.Services.Interface;
using AtomNotification = AtomUI.Desktop.Controls.Notification;

namespace PatChes.Services;

public sealed class NotificationService : INotificationService, IDisposable
{
    private WindowNotificationManager? _notificationManager;

    public void Info(string content) => Info("Info", content);

    public void Info(string title, string content)
    {
        Show(title, content, NotificationType.Information);
    }

    public void Success(string content) => Success("Success", content);

    public void Success(string title, string content)
    {
        Show(title, content, NotificationType.Success);
    }

    public void Warning(string content) => Warning("Warning", content);

    public void Warning(string title, string content)
    {
        Show(title, content, NotificationType.Warning);
    }

    public void Error(string content) => Error("Error", content);

    public void Error(string title, string content)
    {
        Show(title, content, NotificationType.Error);
    }

    public void Dispose()
    {
        _notificationManager?.Dispose();
        _notificationManager = null;
    }

    private void Show(string title, string content, NotificationType type)
    {
        var wrappedContent = new AtomUI.Desktop.Controls.SelectableTextBlock
        {
            Text = content,
            TextWrapping = TextWrapping.Wrap
        };
        GetNotificationManager()?.Show(new AtomNotification(title, wrappedContent, type));
    }

    private WindowNotificationManager? GetNotificationManager()
    {
        if (_notificationManager is not null)
            return _notificationManager;

        if (Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop ||
            desktop.MainWindow is not TopLevel mainWindow)
            return null;

        _notificationManager = new WindowNotificationManager(mainWindow)
        {
            MaxItems = 3,
            Position = NotificationPosition.TopRight
        };
        return _notificationManager;
    }
}
