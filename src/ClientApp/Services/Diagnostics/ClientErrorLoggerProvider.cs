using Microsoft.Extensions.Logging;

namespace eShop.ClientApp.Services.Diagnostics;

public sealed class ClientErrorLoggerProvider(ClientErrorLogStore store):ILoggerProvider
{
    public ILogger CreateLogger(string categoryName)=>new ErrorLogger(store,categoryName);
    public void Dispose(){}
    private sealed class ErrorLogger(ClientErrorLogStore store,string source):ILogger
    {
        public IDisposable BeginScope<TState>(TState state) where TState:notnull=>null;
        public bool IsEnabled(LogLevel level)=>level!=LogLevel.None;
        public void Log<TState>(LogLevel level,EventId eventId,TState state,Exception exception,Func<TState,Exception,string> formatter)
        {
            if(level<LogLevel.Error&&exception is null)return;
            _=SaveAsync(exception??new Exception(formatter(state,exception)));
        }
        private async Task SaveAsync(Exception exception){try{await store.AddAsync(exception,source);}catch{}}
    }
}
