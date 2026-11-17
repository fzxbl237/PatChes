namespace PatChes.Services.Interface;

public interface INotificationService
{
    void Info(string content);

    void Info(string title, string content);

    void Success(string content);

    void Success(string title, string content);

    void Warning(string content);

    void Warning(string title, string content);

    void Error(string content);

    void Error(string title, string content);
}
