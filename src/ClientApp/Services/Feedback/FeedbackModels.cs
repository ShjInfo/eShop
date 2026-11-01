 #nullable enable
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Net;
using eShop.ClientApp.Services.RequestProvider;
using eShop.ClientApp.Exceptions;

namespace eShop.ClientApp.Services.Feedback;

public enum FeedbackLevel
{
    Info,
    Success,
    Warning,
    Error
}

public sealed record FeedbackMessage(
    FeedbackLevel Level,
    string Title,
    string Message,
    DateTimeOffset CreatedAt)
{
    public string LevelText => Level switch
    {
        FeedbackLevel.Success => "成功",
        FeedbackLevel.Warning => "警告",
        FeedbackLevel.Error => "错误",
        _ => "提示"
    };

    public string DisplayTitle => $"{LevelText} · {Title}";
}

public interface IUserFeedbackService
{
    ObservableCollection<FeedbackMessage> Messages { get; }
    bool IsConnecting { get; }
    string ConnectionMessage { get; }
    event EventHandler? ConnectionChanged;
    void SetConnectionState(bool isConnecting, string message = "正在连接服务器，请稍候...");

    FeedbackMessage Publish(FeedbackLevel level, string title, string message);

    FeedbackMessage PublishException(Exception exception, string title, string fallbackMessage);

    void Clear();
}

public sealed class UserFeedbackService : IUserFeedbackService
{
    public bool IsConnecting { get; private set; }
    public string ConnectionMessage { get; private set; } = "正在连接服务器，请稍候...";
    public event EventHandler? ConnectionChanged;
    public ObservableCollection<FeedbackMessage> Messages { get; } = new();

    public FeedbackMessage Publish(FeedbackLevel level, string title, string message)
    {
        var feedback = new FeedbackMessage(
            level,
            string.IsNullOrWhiteSpace(title) ? "提示" : title,
            string.IsNullOrWhiteSpace(message) ? "操作未返回提示信息。" : message.Trim(),
            DateTimeOffset.Now);
        Messages.Insert(0, feedback);
        return feedback;
    }

    public FeedbackMessage PublishException(Exception exception, string title, string fallbackMessage)
    {
        var level = exception switch
        {
            ServiceAuthenticationException => FeedbackLevel.Warning,
            HttpRequestExceptionEx requestException when requestException.HttpCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity
                => FeedbackLevel.Warning,
            _ => FeedbackLevel.Error
        };

        var backendMessage = exception switch
        {
            HttpRequestExceptionEx requestException => ExtractBackendMessage(requestException.Message),
            ServiceAuthenticationException authenticationException =>
                ExtractBackendMessage(authenticationException.Content) ?? ExtractBackendMessage(authenticationException.Message),
            _ => null
        };
        return Publish(level, title, backendMessage ?? fallbackMessage);
    }

    public void Clear() => Messages.Clear();

    public void SetConnectionState(bool isConnecting, string message = "正在连接服务器，请稍候...")
    {
        IsConnecting = isConnecting;
        ConnectionMessage = message;
        ConnectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private static string? ExtractBackendMessage(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var text = raw.Trim();
        if (!text.StartsWith('{') && !text.StartsWith('['))
            return text;

        try
        {
            using var document = JsonDocument.Parse(text);
            return FindMessage(document.RootElement);
        }
        catch (JsonException)
        {
            return text;
        }
    }

    private static string? FindMessage(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String)
            return element.GetString();

        if (element.ValueKind == JsonValueKind.Array)
        {
            var values = element.EnumerateArray()
                .Select(FindMessage)
                .Where(value => !string.IsNullOrWhiteSpace(value));
            return string.Join("\n", values);
        }

        if (element.ValueKind != JsonValueKind.Object)
            return null;

        foreach (var propertyName in new[] { "message", "detail", "error", "title", "errors" })
        {
            if (element.TryGetProperty(propertyName, out var property))
            {
                var message = FindMessage(property);
                if (!string.IsNullOrWhiteSpace(message))
                    return message;
            }
        }

        return null;
    }
}
