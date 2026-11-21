using System.Globalization;
using System.Security.Claims;
using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static class CommitteeEndpoints
{
    private sealed record MemberInput(string Subject, DateOnly StartsOn, DateOnly EndsOn);
    private sealed record ProposalInput(string Title, string Body, string Category, string? LedgerMonth, int? ShopId);
    private sealed record VoteInput(string Choice);
    private sealed record Proposal(long Id, string State, string Author, DateOnly? LedgerMonth, string? LedgerSource, DateTime? LedgerPublishedAt);
    private sealed record LedgerReference(string Source, DateTime PublishedAt);
    private sealed record Totals(int Eligible, int Participating, int Yes, int No, int Abstain);

    internal static void MapCommittee(this WebApplication app)
    {
        var routes = app.MapGroup("/api/governance/committee").RequireAuthorization();
        routes.MapPut("/members", AddMemberAsync);
        routes.MapGet("/proposals", ListAsync);
        routes.MapGet("/proposals/{id:long}", DetailAsync);
        routes.MapPost("/proposals", CreateAsync);
        routes.MapPost("/proposals/{id:long}/open", (HttpContext c, IConfiguration cfg, long id, CancellationToken ct) => ApplyAsync(c,cfg,id,"open",null,ct));
        routes.MapPost("/proposals/{id:long}/second", (HttpContext c, IConfiguration cfg, long id, CancellationToken ct) => ApplyAsync(c,cfg,id,"second",null,ct));
        routes.MapPost("/proposals/{id:long}/start-voting", (HttpContext c, IConfiguration cfg, long id, CancellationToken ct) => ApplyAsync(c,cfg,id,"start-voting",null,ct));
        routes.MapPost("/proposals/{id:long}/vote", (HttpContext c, IConfiguration cfg, long id, VoteInput vote, CancellationToken ct) => ApplyAsync(c,cfg,id,"vote",vote.Choice,ct));
        routes.MapPost("/proposals/{id:long}/close", (HttpContext c, IConfiguration cfg, long id, CancellationToken ct) => ApplyAsync(c,cfg,id,"close",null,ct));
        routes.MapPost("/proposals/{id:long}/publish", (HttpContext c, IConfiguration cfg, long id, CancellationToken ct) => ApplyAsync(c,cfg,id,"publish",null,ct));
    }

    private static string Subject(HttpContext c) => c.User.FindFirstValue("sub") ?? c.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
    private static bool Admin(HttpContext c) => GovernanceAccess.Admin(c.User);
    private static IResult? ReadGuard(HttpContext c) => c.User.IsInRole("Guests") ? Results.Unauthorized() :
        !c.User.IsInRole("Registered") || Subject(c).Length == 0 ? Results.Forbid() : null;
    private static IResult Conflict() => Results.Conflict(new { detail = "当前状态或前置条件不允许此操作。" });
    private static NpgsqlConnection Connection(IConfiguration config) => new(config.GetConnectionString("platformdb"));
    private const string ActiveTerm = "starts_on <= (now() AT TIME ZONE 'Asia/Shanghai')::date AND ends_on > (now() AT TIME ZONE 'Asia/Shanghai')::date";
    private static Task<bool> IsMember(NpgsqlConnection db, NpgsqlTransaction? tx, string subject, CancellationToken ct) =>
        db.ExecuteScalarAsync<bool>(new CommandDefinition($"SELECT EXISTS(SELECT 1 FROM committee.member WHERE subject=@subject AND {ActiveTerm})",
            new { subject },tx,cancellationToken:ct));

    private static async Task<IResult> AddMemberAsync(HttpContext c, IConfiguration config, MemberInput input, CancellationToken ct)
    {
        if (ReadGuard(c) is {} denied) return denied;
        if (!Admin(c)) return Results.Forbid();
        var subject = input.Subject?.Trim();
        if (string.IsNullOrEmpty(subject) || subject.Length > 200 || input.StartsOn >= input.EndsOn) return Results.BadRequest();
        await using var db = Connection(config);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(751041)", transaction:tx,cancellationToken:ct));
        var count = await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO committee.member(subject,starts_on,ends_on)
            SELECT @subject,@StartsOn,@EndsOn WHERE NOT EXISTS(SELECT 1 FROM committee.member
              WHERE subject=@subject AND starts_on<@EndsOn AND ends_on>@StartsOn)
            """,new {subject,input.StartsOn,input.EndsOn},tx,cancellationToken:ct));
        if (count == 0) return Conflict();
        await Audit(db,tx,null,Subject(c),"member-added",null,null,ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<LedgerReference?> FinanceReference(NpgsqlConnection db,NpgsqlTransaction tx,IConfiguration config,DateOnly month,CancellationToken ct)
    {
        var expected = config[$"Committee:VerifiedLedgerBatches:{month:yyyy-MM}"];
        if (string.IsNullOrWhiteSpace(expected) || expected.Contains("fixture",StringComparison.OrdinalIgnoreCase) ||
            expected.Contains("test",StringComparison.OrdinalIgnoreCase)) return null;
        await db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(751039, @month - DATE '2000-01-01')",new {month},tx,cancellationToken:ct));
        return await db.QuerySingleOrDefaultAsync<LedgerReference>(new CommandDefinition("""
            SELECT s.source_reference AS Source,s.published_at AS PublishedAt FROM dbo.platform_pnl_monthly s
            WHERE s.month_start=@month AND s.source_reference=@expected AND s.published_at<=now()
              AND EXISTS (SELECT 1 FROM dbo.platform_pnl_line l WHERE l.month_start=s.month_start AND l.source_reference=s.source_reference)
              AND EXISTS (SELECT 1 FROM dbo.platform_pnl_close_audit a
                   WHERE a.month_start=s.month_start AND a.action='publish' AND a.created_at=s.published_at)
              AND NOT EXISTS (SELECT 1 FROM dbo.platform_pnl_line l WHERE l.month_start=s.month_start
                   AND l.source_reference ~* '(fixture|test)')
            """,new {month,expected},tx,cancellationToken:ct));
    }

    private static async Task<IResult> CreateAsync(HttpContext c,IConfiguration config,ProposalInput input,CancellationToken ct)
    {
        if (ReadGuard(c) is {} denied) return denied;
        var subject=Subject(c);
        await using var db=Connection(config);
        await db.OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var shop = await GovernanceAccess.OwnedShopAsync(c.User, db, tx, input.ShopId, ct);
        if (shop is null) return Results.Forbid();
        if (!await IsMember(db,tx,subject,ct)) return Results.Forbid();
        if (string.IsNullOrWhiteSpace(input.Title) || input.Title.Length>200 || string.IsNullOrWhiteSpace(input.Body) ||
            input.Body.Length>20000 || input.Category is not ("rule" or "budget" or "fee")) return Results.BadRequest();
        DateOnly? month=null;
        LedgerReference? ledger=null;
        if (input.Category!="rule")
        {
            if (!DateOnly.TryParseExact(input.LedgerMonth+"-01","yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var parsed) ||
                input.LedgerMonth!=parsed.ToString("yyyy-MM",CultureInfo.InvariantCulture)) return Results.BadRequest();
            month=parsed;
            ledger=await FinanceReference(db,tx,config,parsed,ct);
            if (ledger is null) return Results.Conflict(new {detail="须引用已发布且经财务核验的正式账本批次。"});
        }
        else if (input.LedgerMonth is not null) return Results.BadRequest();
        var id=await db.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO committee.proposal(title,body,category,author,ledger_month,ledger_source,ledger_published_at,shop_id,shop_name)
            VALUES(@Title,@Body,@Category,@subject,@month,@source,@published,@shopId,@shopName) RETURNING id
            """,new {input.Title,input.Body,input.Category,subject,month,source=ledger?.Source,published=ledger?.PublishedAt,shopId=shop.Id,shopName=shop.Name},tx,cancellationToken:ct));
        await Audit(db,tx,id,subject,"create",null,"draft",ct,shop);
        await tx.CommitAsync(ct);
        return Results.Ok(new {id,state="draft"});
    }

    private static async Task<IResult> ApplyAsync(HttpContext c,IConfiguration config,long id,string action,string? choice,CancellationToken ct)
    {
        if(ReadGuard(c) is {} denied)return denied;
        var subject=Subject(c);
        var memberAction=action is "second" or "vote";
        if(!memberAction && !Admin(c))return Results.Forbid();
        await using var db=Connection(config);
        await db.OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var actorShop = memberAction ? await GovernanceAccess.OwnedShopAsync(c.User, db, tx, null, ct) : null;
        if (memberAction && actorShop is null) return Results.Forbid();
        if(memberAction && !await IsMember(db,tx,subject,ct))return Results.Forbid();
        var proposal=await db.QuerySingleOrDefaultAsync<Proposal>(new CommandDefinition("""
            SELECT id,state,author,ledger_month AS LedgerMonth,ledger_source AS LedgerSource,ledger_published_at AS LedgerPublishedAt
            FROM committee.proposal WHERE id=@id FOR UPDATE
            """,new {id},tx,cancellationToken:ct));
        if(proposal is null)return Results.NotFound();
        var from=proposal.State;
        var to=action switch{ "open" when from=="draft"=>"open", "start-voting" when from=="open"=>"voting",
            "close" when from=="voting"=>"closed", "publish" when from=="closed"=>"published",
            "second" when from=="open"=>from, "vote" when from=="voting"=>from,_=>null};
        if(to is null)return Conflict();
        if(proposal.LedgerMonth is {} month && action is "open" or "start-voting" or "vote" or "close")
        {
            var current=await FinanceReference(db,tx,config,month,ct);
            if(current is null || current.Source!=proposal.LedgerSource || current.PublishedAt!=proposal.LedgerPublishedAt)
                return Results.Conflict(new {detail="引用的财务快照已撤回或变更。"});
        }
        Task<int> Exec(string sql,object args)=>db.ExecuteAsync(new CommandDefinition(sql,args,tx,cancellationToken:ct));
        string? outcome=null;
        switch(action)
        {
            case "second":
                if(subject==proposal.Author || await Exec("INSERT INTO committee.second VALUES(@id,@subject) ON CONFLICT DO NOTHING",new {id,subject})!=1)return Conflict();
                break;
            case "start-voting":
                if(!await db.ExecuteScalarAsync<bool>(new CommandDefinition($"SELECT EXISTS(SELECT 1 FROM committee.second s JOIN committee.member m USING(subject) WHERE s.proposal_id=@id AND {ActiveTerm})",new {id},tx,cancellationToken:ct)))return Conflict();
                if(await Exec($"INSERT INTO committee.elector SELECT DISTINCT @id,subject FROM committee.member WHERE {ActiveTerm}",new {id})<2)return Conflict();
                break;
            case "vote":
                if(choice is not ("yes" or "no" or "abstain"))return Results.BadRequest();
                if(!await db.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM committee.elector WHERE proposal_id=@id AND subject=@subject)",new {id,subject},tx,cancellationToken:ct)))return Results.Forbid();
                if(await Exec("INSERT INTO committee.vote VALUES(@id,@subject,@choice) ON CONFLICT DO NOTHING",new {id,subject,choice})!=1)return Conflict();
                break;
            case "close":
                var totals=await Count(db,tx,id,ct);
                outcome=totals.Participating*3L>=totals.Eligible*2L && totals.Yes>totals.No ? "passed":"rejected";
                break;
        }
        if(to!=from)await Exec("UPDATE committee.proposal SET state=@to,outcome=coalesce(@outcome,outcome) WHERE id=@id",new {id,to,outcome});
        await Audit(db,tx,id,subject,action,from,to,ct,actorShop);
        await tx.CommitAsync(ct);
        return Results.Ok(new {id,state=to,outcome});
    }

    private static Task<int> Audit(NpgsqlConnection db,NpgsqlTransaction tx,long? id,string actor,string action,string? before,string? after,CancellationToken ct,GovernanceAccess.Shop? shop=null) =>
        db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO committee.audit(proposal_id,actor,action,before_state,after_state,actor_shop_id,actor_shop_name)
            VALUES(@id,@actor,@action,@before,@after,@shopId,@shopName)
            """,new {id,actor,action,before,after,shopId=shop?.Id,shopName=shop?.Name},tx,cancellationToken:ct));

    private static Task<Totals> Count(NpgsqlConnection db,NpgsqlTransaction? tx,long id,CancellationToken ct) =>
        db.QuerySingleAsync<Totals>(new CommandDefinition("""
            SELECT count(*)::int Eligible,count(v.subject)::int Participating,
                   count(*) FILTER(WHERE choice='yes')::int Yes,count(*) FILTER(WHERE choice='no')::int No,
                   count(*) FILTER(WHERE choice='abstain')::int Abstain
            FROM committee.elector e LEFT JOIN committee.vote v USING(proposal_id,subject) WHERE e.proposal_id=@id
            """,new {id},tx,cancellationToken:ct));

    private static async Task<IResult> ListAsync(HttpContext c,IConfiguration config,CancellationToken ct)
    {
        if(ReadGuard(c) is {} denied)return denied;
        await using var db=Connection(config);
        if (!await GovernanceAccess.CanReadAsync(c.User, db, null, ledger: false, ct)) return Results.Forbid();
        var subject=Subject(c);
        var admin=Admin(c);
        c.Response.Headers["X-Committee-Member"] = await IsMember(db,null,subject,ct) ? "true" : "false";
        c.Response.Headers.CacheControl = "no-store";
        return Results.Ok(await db.QueryAsync(new CommandDefinition("""
            SELECT id,title,category,state,outcome,shop_id AS "authorShopId",shop_name AS "authorShopName"
            FROM committee.proposal WHERE (state <> 'draft' OR @admin OR author=@subject)
            ORDER BY id DESC LIMIT 100
            """,new {admin,subject},cancellationToken:ct)));
    }

    private static async Task<IResult> DetailAsync(HttpContext c,IConfiguration config,long id,CancellationToken ct)
    {
        if(ReadGuard(c) is {} denied)return denied;
        await using var db=Connection(config);
        if (!await GovernanceAccess.CanReadAsync(c.User, db, null, ledger: false, ct)) return Results.Forbid();
        var subject=Subject(c);
        var member=await IsMember(db,null,subject,ct);
        var admin=Admin(c);
        var proposal=await db.QuerySingleOrDefaultAsync(new CommandDefinition("""
            SELECT id,title,body,category,state,outcome,to_char(ledger_month,'YYYY-MM-DD') AS "ledgerMonth",ledger_source AS "ledgerSource",
                   shop_id AS "authorShopId",shop_name AS "authorShopName"
            FROM committee.proposal WHERE id=@id AND (state<>'draft' OR @admin OR author=@subject)
            """,new {id,admin,subject},cancellationToken:ct));
        if(proposal is null)return Results.NotFound();
        var timeline=await db.QueryAsync(new CommandDefinition("""
            SELECT action,CASE WHEN action<>'vote' THEN actor END actor,created_at AS "createdAt",
                   before_state AS "beforeState",after_state AS "afterState",
                   CASE WHEN action<>'vote' THEN actor_shop_id END AS "actorShopId",
                   CASE WHEN action<>'vote' THEN actor_shop_name END AS "actorShopName"
            FROM committee.audit WHERE proposal_id=@id ORDER BY id
            """,new {id},cancellationToken:ct));
        var state = (string)((IDictionary<string, object>)proposal)["state"];
        var totals = state is "closed" or "published" ? await Count(db,null,id,ct) : null;
        var permissions=await db.QuerySingleAsync<(bool IsAuthor, bool Seconded, bool Voted, bool Elector, bool HasActiveSecond)>(new CommandDefinition($"""
            SELECT author=@subject,
                   EXISTS(SELECT 1 FROM committee.second WHERE proposal_id=@id AND subject=@subject),
                   EXISTS(SELECT 1 FROM committee.vote WHERE proposal_id=@id AND subject=@subject),
                   EXISTS(SELECT 1 FROM committee.elector WHERE proposal_id=@id AND subject=@subject),
                   EXISTS(SELECT 1 FROM committee.second s JOIN committee.member m USING(subject)
                          WHERE s.proposal_id=@id AND {ActiveTerm})
            FROM committee.proposal WHERE id=@id
            """,new {id,subject},cancellationToken:ct));
        var canSecond=state=="open" && member && !permissions.IsAuthor && !permissions.Seconded;
        // Keep the legacy canVote field intact while exposing electorate eligibility to the workbench.
        c.Response.Headers["X-Committee-Elector"] = permissions.Elector ? "true" : "false";
        c.Response.Headers["X-Committee-Active-Second"] = permissions.HasActiveSecond ? "true" : "false";
        c.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new {proposal,totals,timeline,canVote=member,canManage=admin,
            isMember=member,canSecond,hasVoted=permissions.Voted});
    }
}
