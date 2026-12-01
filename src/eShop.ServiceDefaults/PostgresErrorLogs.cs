using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace eShop.ServiceDefaults;

public static partial class Extensions
{
    public static IHostApplicationBuilder AddPostgresErrorLogs(this IHostApplicationBuilder builder)
    {
        var connection=builder.Configuration.GetConnectionString("systemlogs")??builder.Configuration.GetConnectionString("identitydb");
        if(string.IsNullOrWhiteSpace(connection))return builder;
        builder.Services.AddHttpContextAccessor();
        builder.Services.TryAddSingleton<RuntimeLogQueue>();
        builder.Services.AddSingleton<ILoggerProvider>(sp=>new PostgresErrorLoggerProvider(sp.GetRequiredService<RuntimeLogQueue>(),
            sp.GetRequiredService<IHttpContextAccessor>(),builder.Environment.ApplicationName));
        builder.Logging.AddFilter<PostgresErrorLoggerProvider>(null,LogLevel.Trace);
        builder.Services.AddHostedService(sp=>new RuntimeLogWriter(connection,sp.GetRequiredService<RuntimeLogQueue>()));
        // .NET 10 otherwise suppresses handled exception diagnostics by default.
        builder.Services.Configure<ExceptionHandlerOptions>(options=>options.SuppressDiagnosticsCallback=_=>false);
        return builder;
    }
}

public sealed record RuntimeLogEntry(int Level,string Summary,string Details,string? PersonId,string? IpAddress,string? PageUrl,string? ReferrerUrl,DateTime CreatedOnUtc);

public sealed class RuntimeLogQueue
{
    public Channel<RuntimeLogEntry> Channel{get;}=System.Threading.Channels.Channel.CreateBounded<RuntimeLogEntry>(
        new BoundedChannelOptions(2048){SingleReader=true,FullMode=BoundedChannelFullMode.Wait});
    internal static readonly AsyncLocal<bool> Writing=new();
    public bool TryWrite(RuntimeLogEntry entry)=>Channel.Writer.TryWrite(entry);
}

[ProviderAlias("PostgresLog")]
public sealed class PostgresErrorLoggerProvider(RuntimeLogQueue queue,IHttpContextAccessor contexts,string service):ILoggerProvider
{
    private readonly RuntimeLogQueue _queue=queue;
    private readonly IHttpContextAccessor _contexts=contexts;
    private readonly string _service=service;
    private readonly ConditionalWeakTable<Exception,object> _seen=new();
    public ILogger CreateLogger(string categoryName)=>new ErrorLogger(this,categoryName);
    public void Dispose(){}
    private sealed class ErrorLogger(PostgresErrorLoggerProvider owner,string category):ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState:notnull=>null;
        public bool IsEnabled(LogLevel level)=>level!=LogLevel.None&&!RuntimeLogQueue.Writing.Value;
        public void Log<TState>(LogLevel level,EventId eventId,TState state,Exception? exception,Func<TState,Exception?,string> formatter)
        {
            if(!IsEnabled(level)||(level<LogLevel.Error&&exception is null))return;
            if(exception is OperationCanceledException&&owner._contexts.HttpContext?.RequestAborted.IsCancellationRequested==true)return;
            if(exception is not null)
            {
                lock(owner._seen){if(owner._seen.TryGetValue(exception,out _))return;owner._seen.Add(exception,new());}
            }
            try
            {
                var context=owner._contexts.HttpContext;
                var message=LogPrivacy.Redact(formatter(state,exception));
                var source=$"[{owner._service}] {category}";
                var summary=LogPrivacy.Limit($"{source}: {message}",4000);
                var details=LogPrivacy.Limit(LogPrivacy.Redact($"{source}\nEvent: {eventId.Id}\nTraceId: {Activity.Current?.TraceId.ToString()??context?.TraceIdentifier}\n{message}\n{exception}"),128000);
                var row=new RuntimeLogEntry(level==LogLevel.Critical?50:level>=LogLevel.Error?40:30,summary,details,
                    context?.User.FindFirst("sub")?.Value??context?.User.FindFirst(ClaimTypes.NameIdentifier)?.Value,
                    context?.Connection.RemoteIpAddress?.ToString(),context is null?null:$"{context.Request.Method} {context.Request.Path}",
                    LogPrivacy.SafeUrl(context?.Request.Headers.Referer.ToString()),DateTime.UtcNow);
                if(!owner._queue.TryWrite(row))Console.Error.WriteLine("PostgresLog queue full; error remains in standard logs.");
            }
            catch{ /* A diagnostic sink must never fail the caller. */ }
        }
    }
}

public static class LogPrivacy
{
    private static readonly Regex Secrets=new(@"(?i)(password|pwd|client_secret|access_token|refresh_token|authorization|cookie)""?\s*[:=]\s*(""[^""]*""|'[^']*'|[^\s;,]+)",RegexOptions.Compiled,TimeSpan.FromMilliseconds(100));
    private static readonly Regex Bearer=new(@"(?i)\bBearer\s+[A-Za-z0-9._~+/-]+=*",RegexOptions.Compiled,TimeSpan.FromMilliseconds(100));
    private static readonly Regex MemberPresentation=new(@"(?i)\b[PM]-[0-9A-F]{30,32}\b",RegexOptions.Compiled,TimeSpan.FromMilliseconds(100));
    public static string Redact(string value)=>Secrets.Replace(Bearer.Replace(MemberPresentation.Replace(value,"[MEMBER CODE REDACTED]"),"Bearer [REDACTED]"),"$1=[REDACTED]");
    public static string Limit(string value,int max)=>value.Length<=max?value:value[..max]+" [truncated]";
    public static string? SafeUrl(string? value)=>string.IsNullOrWhiteSpace(value)?null:Limit(value.Split('?', '#')[0],4000);
}

public sealed class RuntimeLogWriter(string connection,RuntimeLogQueue queue):BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        RuntimeLogQueue.Writing.Value=true;
        while(await queue.Channel.Reader.WaitToReadAsync(stoppingToken))
        {
            var batch=new List<RuntimeLogEntry>(32);
            while(batch.Count<32&&queue.Channel.Reader.TryRead(out var entry))batch.Add(entry);
            while(!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await using var db=new NpgsqlConnection(connection);await db.OpenAsync(stoppingToken);
                    await using var tx=await db.BeginTransactionAsync(stoppingToken);
                    foreach(var row in batch)
                    {
                        await using var cmd=new NpgsqlCommand("""
                            INSERT INTO "Log" ("LogLevelId","ShortMessage","FullMessage","IpAddress","PersonId","PageUrl","ReferrerUrl","CreatedOnUtc")
                            VALUES (@level,@summary,@details,@ip,(SELECT "Id" FROM "AspNetUsers" WHERE "Id"=@person),@page,@referrer,@created)
                            """,db,tx){CommandTimeout=5};
                        cmd.Parameters.AddWithValue("level",row.Level);cmd.Parameters.AddWithValue("summary",row.Summary);
                        cmd.Parameters.AddWithValue("details",row.Details);cmd.Parameters.AddWithValue("created",row.CreatedOnUtc);
                        cmd.Parameters.AddWithValue("ip",NpgsqlTypes.NpgsqlDbType.Varchar,(object?)row.IpAddress??DBNull.Value);
                        cmd.Parameters.AddWithValue("person",NpgsqlTypes.NpgsqlDbType.Varchar,(object?)row.PersonId??DBNull.Value);
                        cmd.Parameters.AddWithValue("page",NpgsqlTypes.NpgsqlDbType.Text,(object?)row.PageUrl??DBNull.Value);
                        cmd.Parameters.AddWithValue("referrer",NpgsqlTypes.NpgsqlDbType.Text,(object?)row.ReferrerUrl??DBNull.Value);
                        await cmd.ExecuteNonQueryAsync(stoppingToken);
                    }
                    await tx.CommitAsync(stoppingToken);break;
                }
                catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){return;}
                catch(Exception ex)
                {
                    // Never ILogger here: failure of this sink must not recursively enqueue itself.
                    Console.Error.WriteLine($"PostgresLog write deferred ({ex.GetType().Name}); retrying in 5 seconds.");
                    await Task.Delay(TimeSpan.FromSeconds(5),stoppingToken);
                }
            }
        }
    }
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        queue.Channel.Writer.TryComplete();
        try{if(ExecuteTask is not null)await ExecuteTask.WaitAsync(cancellationToken);}
        finally{await base.StopAsync(cancellationToken);}
    }
}
