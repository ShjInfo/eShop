namespace eShop.ClientApp.Exceptions;

public class ServiceAuthenticationException : Exception
{
    public ServiceAuthenticationException()
    {
    }

    public ServiceAuthenticationException(string content)
        : base(string.IsNullOrWhiteSpace(content) ? "服务认证失败。" : content)
    {
        Content = content;
    }

    public string Content { get; }
}
