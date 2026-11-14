using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed class GroupBuyingReminder(IConfiguration configuration, ILogger<GroupBuyingReminder> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try { await SendDueAsync(configuration, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception error) { logger.LogError(error, "Group buying cutoff reminder failed"); }
        }
        while (await timer.WaitForNextTickAsync(ct));
    }

    internal static async Task SendDueAsync(IConfiguration configuration, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(configuration.GetConnectionString("platformdb"));
        await db.ExecuteAsync(new CommandDefinition("""
            WITH due AS MATERIALIZED (
                SELECT id,cluster_id FROM groupbuy.campaign
                WHERE status=1 AND cutoff_at>now() AND cutoff_at<=now()+interval '24 hours'
                ORDER BY id FOR UPDATE SKIP LOCKED
            ), added AS (
                INSERT INTO groupbuy.notice(campaign_id,kind,audience,body)
                SELECT d.id,'截单提醒',m.subject,'集采活动 #' || d.id || ' 将在 24 小时内截单，请确认报名。'
                FROM due d JOIN groupbuy.member m ON m.cluster_id=d.cluster_id AND m.role='member'
                JOIN dbo.shop s ON s.id=m.shop_id AND s.ownersubject=m.subject AND NOT s.isdisabled
                WHERE NOT EXISTS(SELECT 1 FROM groupbuy.commitment c WHERE c.campaign_id=d.id AND c.shop_id=m.shop_id)
                ON CONFLICT DO NOTHING RETURNING audience,body
            ), messages AS (SELECT gen_random_uuid() id,audience,body FROM added)
            INSERT INTO dbo.PlatformPrivateMessage(Id,ThreadId,FromSubject,FromName,ToSubject,Subject,Text)
            SELECT id,id,'group-buying','平台集采',audience,'截单提醒',body FROM messages
            """, cancellationToken:ct));
    }
}
