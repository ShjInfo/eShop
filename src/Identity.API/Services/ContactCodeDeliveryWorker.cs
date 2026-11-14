using System.Threading.Channels;

namespace eShop.Identity.API.Services;

public sealed record PendingContactCode(Guid Id,string Purpose,string Channel,string Destination,string Code,DateTime CreatedOnUtc,DateTime ExpiresOnUtc);

public sealed class ContactCodeDeliveryQueue
{
    private readonly Channel<PendingContactCode> _queue=Channel.CreateBounded<PendingContactCode>(512);
    public bool TryWrite(PendingContactCode code)=>_queue.Writer.TryWrite(code);
    public IAsyncEnumerable<PendingContactCode> ReadAsync(CancellationToken ct)=>_queue.Reader.ReadAllAsync(ct);
}

public sealed class ContactCodeDeliveryWorker(ContactCodeDeliveryQueue queue,IServiceScopeFactory scopes,
    ILogger<ContactCodeDeliveryWorker> logger):BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        =>Task.WhenAll(Enumerable.Range(0,4).Select(_=>RunAsync(stoppingToken)));

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        await foreach(var message in queue.ReadAsync(stoppingToken))
        {
            if(message.ExpiresOnUtc<=DateTime.UtcNow)continue;
            try
            {
                await using var scope=scopes.CreateAsyncScope();
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                deadline.CancelAfter(TimeSpan.FromSeconds(20));
                await scope.ServiceProvider.GetRequiredService<IContactCodeDelivery>().SendAsync(message.Channel,message.Destination,message.Purpose,message.Code,deadline.Token);
                var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                await db.Database.CreateExecutionStrategy().ExecuteAsync(async()=>
                {
                    await using var tx=await db.Database.BeginTransactionAsync(stoppingToken);
                    await db.ContactCodeChallenges.Where(c=>c.Id==message.Id).ExecuteUpdateAsync(u=>u.SetProperty(c=>c.Delivered,true),stoppingToken);
                    await db.ContactCodeChallenges.Where(c=>c.Channel==message.Channel&&c.Destination==message.Destination
                        &&c.Purpose==message.Purpose&&c.CreatedOnUtc<message.CreatedOnUtc&&c.ConsumedOnUtc==null)
                        .ExecuteUpdateAsync(u=>u.SetProperty(c=>c.ConsumedOnUtc,DateTime.UtcNow),stoppingToken);
                    await tx.CommitAsync(stoppingToken);
                });
            }
            catch(OperationCanceledException)when(stoppingToken.IsCancellationRequested){return;}
            catch(Exception ex)
            {
                // Do not log provider payloads: some gateways echo codes and recipients in errors.
                logger.LogWarning("验证码未确认发送成功；通道 {Channel}，类型 {FailureType}",message.Channel,ex.GetType().Name);
            }
        }
    }
}
