using System.Globalization;
using System.Net;
using Dapper;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;

namespace eShop.PlatformAdmin.API;

internal static class QuotaAdminPages
{
    private const string Root = "/admin/quotas";
    private const string Cookie = "eshop-quota-session";
    private const string Purpose = "PlatformQuotaAdminSession.v1";

    internal static void MapQuotaAdminPages(this WebApplication app)
    {
        app.MapGet(Root + "/login", () => Html("登录配额管理", """
            <form id="login"><label>账号 <input name="userName" required autocomplete="username"></label>
            <label>密码 <input name="password" type="password" required autocomplete="current-password"></label>
            <button>登录</button></form><p id="status" role="status"></p>
            <script>
            document.getElementById('login').onsubmit=async e=>{
              e.preventDefault();const form=e.target;const data=Object.fromEntries(new FormData(form));
              data.machineId=sessionStorage.getItem('quota-device')||crypto.randomUUID();
              sessionStorage.setItem('quota-device',data.machineId);
              try{const r=await fetch('/identity/api/identity/auth/login',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(data)});
                if(!r.ok)throw Error('登录失败');
                const s=await fetch('./session',{method:'POST',headers:{Authorization:'Bearer '+(await r.json()).access_token}});
                if(!s.ok)throw Error('当前账号无配额管理权限');
                location.replace('./');
              }catch(error){document.getElementById('status').textContent=error.message}
              finally{form.elements.password.value=''}
            };
            </script>
            """)).AllowAnonymous();

        var routes = app.MapGroup(Root).RequireAuthorization("PlatformAdmin");
        routes.AddEndpointFilter(async (invocation, next) =>
        {
            var context = invocation.HttpContext;
            context.Response.Headers.CacheControl = "no-store";
            return context.User.IsInRole("PlatformAdministrators") &&
                Guid.TryParse(context.User.FindFirst("global_person_id")?.Value, out var person) &&
                await context.RequestServices.GetRequiredService<PlatformAdminRepository>()
                    .IsPlatformAdminAsync(person, context.RequestAborted)
                ? await next(invocation) : Results.Forbid();
        });
        routes.MapPost("/session", (HttpContext context, IDataProtectionProvider protection) =>
        {
            var header = context.Request.Headers.Authorization.ToString();
            if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return Results.Unauthorized();
            context.Response.Cookies.Append(Cookie, protection.CreateProtector(Purpose).Protect(header[7..]), new CookieOptions
            {
                HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict,
                Path = context.Request.PathBase + Root, MaxAge = TimeSpan.FromMinutes(20)
            });
            return Results.NoContent();
        });
        routes.MapGet("", OverviewAsync);
        routes.MapGet("/csv", CsvAsync);
        routes.MapGet("/shops/{id:int}", ShopAsync);
        routes.MapPost("/commands/shops/{id:int}", ChangeShopAsync);
        routes.MapPost("/commands/plans", ChangePlanAsync);
    }

    internal static Task ReadBrowserSession(MessageReceivedContext context)
    {
        var request = context.Request;
        if (!request.Path.StartsWithSegments(Root) || request.Headers.ContainsKey("Authorization") ||
            !request.Cookies.TryGetValue(Cookie, out var cookie))
            return Task.CompletedTask;
        var command = HttpMethods.IsPost(request.Method) && request.Path.StartsWithSegments(Root + "/commands") &&
            request.Headers["X-Quota-Command"] == "1" &&
            (!request.Headers.ContainsKey("Sec-Fetch-Site") || request.Headers["Sec-Fetch-Site"] == "same-origin");
        if (!HttpMethods.IsGet(request.Method) && !command) return Task.CompletedTask;
        try
        {
            context.Token = context.HttpContext.RequestServices.GetRequiredService<IDataProtectionProvider>()
                .CreateProtector(Purpose).Unprotect(cookie);
            request.Headers.Authorization = "Bearer " + context.Token;
        }
        catch (System.Security.Cryptography.CryptographicException) { }
        return Task.CompletedTask;
    }

    private sealed record Usage(int ShopId, string Name, string Plan, string Metric, long Used, long Free,
        long Overage, decimal Fee, bool Enabled);

    private const string UsageSql = """
        SELECT s.id AS ShopId,s.name,COALESCE(sp.plan_code,'free') plan,p.metric,
            COALESCE(u.count,0) used,p.free_limit AS free,COALESCE(u.overage_count,0) overage,
            COALESCE(e.amount,0) fee,COALESCE(sp.overage_override,p.overage_enabled) AND p.overage_unit_price>0 enabled
        FROM dbo.shop s LEFT JOIN billing.shop_plan sp ON sp.shop_id=s.id
        JOIN billing.quota_plan p ON p.code=COALESCE(sp.plan_code,'free')
        LEFT JOIN billing.usage_counter u ON u.subject_type='shop' AND u.subject_id=s.id::text
            AND u.metric=p.metric AND u.period_start=@period
        LEFT JOIN LATERAL (
            SELECT sum(unit_price) amount FROM billing.usage_event
            WHERE subject_type='shop' AND subject_id=s.id::text AND metric=p.metric AND period_start=@period AND kind='overage'
        ) e ON true
        WHERE (@id IS NULL OR s.id=@id) AND (COALESCE(@search,'')='' OR strpos(lower(s.name),lower(@search))>0)
          AND (COALESCE(@plan,'')='' OR p.code=@plan)
        ORDER BY s.id,p.metric
        """;

    private static async Task<Usage[]> UsageAsync(HttpContext context, QuotaRepository repository,
        TimeProvider clock, CancellationToken ct, int? id = null, bool filter = true)
    {
        var search = filter ? context.Request.Query["search"].ToString().Trim() : "";
        var plan = filter ? context.Request.Query["plan"].ToString().Trim() : "";
        var period = QuotaMonth.Start(clock.GetUtcNow());
        await using var db = repository.Connect();
        return (await db.QueryAsync<Usage>(new CommandDefinition(UsageSql,
            new { search, plan, period, id }, cancellationToken: ct))).ToArray();
    }

    private static async Task<IResult> OverviewAsync(HttpContext context, QuotaRepository repository, TimeProvider clock, CancellationToken ct)
    {
        var usages = await UsageAsync(context, repository, clock, ct);
        var all = context.Request.Query.Count == 0 ? usages : await UsageAsync(context, repository, clock, ct, filter: false);
        var distribution = string.Join(" · ", all.DistinctBy(x => x.ShopId).GroupBy(x => x.Plan)
            .Select(g => $"{H(g.Key)} {g.Count()} 家"));
        var period = QuotaMonth.Start(clock.GetUtcNow());
        await using var db = repository.Connect();
        var userUses = (await db.QueryAsync<(string Metric, long Uses)>(new CommandDefinition("""
            SELECT metric,sum(count)::bigint FROM billing.usage_counter
            WHERE subject_type='user' AND period_start=@period GROUP BY metric
            """, new { period }, cancellationToken: ct))).ToDictionary(x => x.Metric, x => x.Uses);
        var plans = await db.QueryAsync(new CommandDefinition("""
            SELECT code,name,metric,free_limit,overage_enabled,overage_unit_price FROM billing.quota_plan ORDER BY code,metric
            """, cancellationToken: ct));
        var totalFee = await db.ExecuteScalarAsync<decimal>(new CommandDefinition("""
            SELECT COALESCE(sum(unit_price),0) FROM billing.usage_event WHERE period_start=@period AND kind='overage'
            """, new { period }, cancellationToken: ct));
        return Html("平台用量与配额", $"""
            <p>{period:yyyy-MM}（北京时间） · {all.DistinctBy(x => x.ShopId).Count()} 家店铺 · {distribution}</p>
            <p>附近查询 {all.Where(x => x.Metric == "nearby").Sum(x => x.Used) + userUses.GetValueOrDefault("nearby")} 次 ·
               导出 {all.Where(x => x.Metric == "export").Sum(x => x.Used) + userUses.GetValueOrDefault("export")} 次 ·
               超额费用 ¥{totalFee:0.00}</p>
            <form><label>店铺<input name="search" value="{H(context.Request.Query["search"])}"></label>
            <label>计划<input name="plan" value="{H(context.Request.Query["plan"])}"></label><button>筛选</button></form>
            <p><a href="{H(context.Request.PathBase + Root + "/csv" + context.Request.QueryString)}">导出当前筛选 CSV</a></p>
            {UsageTable(usages, context.Request.PathBase)}
            <h2>计划管理</h2>{Rows(plans)}
            <form data-command action="{H(context.Request.PathBase + Root + "/commands/plans")}">
            <label>代码<input name="code" required></label><label>名称<input name="name" required maxlength="50"></label>
            <label>附近额度<input name="nearby" type="number" min="0" required></label><label>附近超额单价<input name="nearbyPrice" type="number" min="0" step="0.00000001" required></label>
            <label>导出额度<input name="export" type="number" min="0" required></label><label>导出超额单价<input name="exportPrice" type="number" min="0" step="0.00000001" required></label>
            <label><input type="checkbox" name="nearbyEnabled" value="true">附近允许超额</label>
            <label><input type="checkbox" name="exportEnabled" value="true">导出允许超额</label>
            {Reason}<button>新增或按代码更新</button></form>
            """);
    }

    private static async Task<IResult> CsvAsync(HttpContext context, QuotaRepository repository, TimeProvider clock, CancellationToken ct)
    {
        var rows = await UsageAsync(context, repository, clock, ct);
        var csv = new System.Text.StringBuilder("ShopId,Shop,Plan,Metric,Used,Limit,Remaining,Overage,FeeCNY\r\n");
        foreach (var r in rows)
            csv.Append(CultureInfo.InvariantCulture,
                $"{r.ShopId},{Csv(r.Name)},{Csv(r.Plan)},{r.Metric},{r.Used},{r.Free},{Math.Max(0,r.Free-r.Used)},{r.Overage},{r.Fee}\r\n");
        return Results.File(System.Text.Encoding.UTF8.GetBytes("\uFEFF" + csv), "text/csv; charset=utf-8", "quota.csv");
    }

    private static async Task<IResult> ShopAsync(int id, HttpContext context, QuotaRepository repository, TimeProvider clock, CancellationToken ct)
    {
        var usage = await UsageAsync(context, repository, clock, ct, id, false);
        if (usage.Length == 0) return Results.NotFound();
        await using var db = repository.Connect();
        var overageOverride = await db.ExecuteScalarAsync<bool?>(new CommandDefinition(
            "SELECT overage_override FROM billing.shop_plan WHERE shop_id=@id", new { id }, cancellationToken: ct));
        var history = await db.QueryAsync(new CommandDefinition("""
            SELECT period_start,metric,count,overage_count FROM billing.usage_counter
            WHERE subject_type='shop' AND subject_id=@subject ORDER BY period_start DESC,metric LIMIT 48
            """, new { subject = id.ToString(CultureInfo.InvariantCulture) }, cancellationToken: ct));
        var events = await db.QueryAsync(new CommandDefinition("""
            SELECT created_at,metric,kind,path,actor,unit_price FROM billing.usage_event
            WHERE subject_type='shop' AND subject_id=@subject ORDER BY id DESC LIMIT 100
            """, new { subject = id.ToString(CultureInfo.InvariantCulture) }, cancellationToken: ct));
        var audit = await db.QueryAsync(new CommandDefinition("""
            SELECT created_at,action,actor,reason,before_state,after_state FROM billing.quota_admin_audit
            WHERE shop_id=@id ORDER BY id DESC LIMIT 100
            """, new { id }, cancellationToken: ct));
        var debts = await db.QueryAsync(new CommandDefinition("""
            SELECT period_start,metric,quantity,amount,currency FROM billing.overage_receivable
            WHERE subject_type='shop' AND subject_id=@subject ORDER BY period_start DESC,metric LIMIT 48
            """, new { subject = id.ToString(CultureInfo.InvariantCulture) }, cancellationToken: ct));
        return Html(usage[0].Name + " · 配额", $"""
            <a href="{H(context.Request.PathBase + Root)}">返回总览</a>
            {UsageTable(usage, context.Request.PathBase)}
            <form data-command action="{H(context.Request.PathBase + Root + "/commands/shops/" + id)}">
            <label>计划代码<input name="plan" required value="{H(usage[0].Plan)}"></label>
            <label>超额设置<select name="overage">
            <option value="inherit" {Selected(overageOverride is null)}>按计划</option>
            <option value="on" {Selected(overageOverride is true)}>开启</option>
            <option value="off" {Selected(overageOverride is false)}>关闭</option></select></label>
            {Reason}<button name="action" value="plan">保存计划及超额设置</button>
            <button name="action" value="reset">重置当月计数（保留已产生的费用）</button></form>
            <h2>历史月份</h2>{Rows(history)}<h2>月度超额应收</h2>{Rows(debts)}
            <h2>最近用量事件</h2>{Rows(events)}<h2>操作审计</h2>{Rows(audit)}
            """);
    }

    private static string Selected(bool active) => active ? "selected" : "";
    private const string Reason = """<label>原因<input name="reason" required maxlength="500"></label>""";

    private static async Task<IResult> ChangeShopAsync(int id, HttpContext context, QuotaRepository repository,
        TimeProvider clock, CancellationToken ct)
    {
        if (!context.Request.HasFormContentType) return Results.BadRequest();
        var form = await context.Request.ReadFormAsync(ct);
        var reason = form["reason"].ToString().Trim();
        var action = form["action"].ToString();
        var plan = form["plan"].ToString();
        var overage = form["overage"].ToString();
        if (reason.Length is < 1 or > 500 || action is not ("plan" or "reset")) return Results.BadRequest("请填写原因。");
        if (action == "plan" && overage is not ("on" or "off" or "inherit")) return Results.BadRequest("超额选项无效。");
        var period = QuotaMonth.Start(clock.GetUtcNow());
        var actor = context.User.FindFirst("global_person_id")!.Value;
        bool? enabled = overage == "inherit" ? null : overage == "on";
        var values = new { id, reason, plan, enabled, actor, period, subject = id.ToString(CultureInfo.InvariantCulture) };
        await using var db = repository.Connect();
        await db.OpenAsync(ct);
        await using var transaction = await db.BeginTransactionAsync(ct);
        if (await db.ExecuteScalarAsync<int?>(new CommandDefinition("SELECT id FROM dbo.shop WHERE id=@id FOR UPDATE",
            values, transaction, cancellationToken: ct)) is null) return Results.NotFound();
        if (action == "plan" && await db.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT count(*)::int FROM billing.quota_plan WHERE code=@plan", values, transaction, cancellationToken: ct)) != 2)
            return Results.BadRequest("计划不存在或缺少指标。");

        var sql = action == "plan" ? """
            WITH before AS MATERIALIZED (SELECT to_jsonb(s) value FROM billing.shop_plan s WHERE shop_id=@id),
            changed AS (
                INSERT INTO billing.shop_plan AS s(shop_id,plan_code,overage_override,effective_from,updated_by)
                VALUES (@id,@plan,@enabled,@period,@actor)
                ON CONFLICT (shop_id) DO UPDATE SET plan_code=excluded.plan_code,overage_override=excluded.overage_override,
                    effective_from=excluded.effective_from,updated_by=excluded.updated_by,updated_at=now()
                RETURNING to_jsonb(s) value
            )
            INSERT INTO billing.quota_admin_audit(actor,action,shop_id,before_state,after_state,reason)
            SELECT @actor,'shop_plan',@id,(SELECT value FROM before),(SELECT value FROM changed),@reason
            """ : """
            WITH before AS MATERIALIZED (
                SELECT to_jsonb(u) value FROM billing.usage_counter u
                WHERE subject_type='shop' AND subject_id=@subject AND period_start=@period FOR UPDATE
            ), changed AS (
                UPDATE billing.usage_counter u SET count=0,overage_count=0
                WHERE subject_type='shop' AND subject_id=@subject AND period_start=@period
                    AND (SELECT count(*) FROM before)>=0
                RETURNING to_jsonb(u) value
            )
            INSERT INTO billing.quota_admin_audit(actor,action,shop_id,before_state,after_state,reason)
            SELECT @actor,'reset',@id,(SELECT jsonb_agg(value) FROM before),(SELECT jsonb_agg(value) FROM changed),@reason
            """;
        await db.ExecuteAsync(new CommandDefinition(sql, values, transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ChangePlanAsync(HttpContext context, QuotaRepository repository, CancellationToken ct)
    {
        if (!context.Request.HasFormContentType) return Results.BadRequest();
        var form = await context.Request.ReadFormAsync(ct);
        var code = form["code"].ToString().Trim();
        var name = form["name"].ToString().Trim();
        var reason = form["reason"].ToString().Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(code, "^[a-z][a-z0-9_-]{1,23}$") ||
            name.Length is < 1 or > 50 || reason.Length is < 1 or > 500 ||
            !Read("nearby", out var nearby, out var nearbyPrice, out var nearbyEnabled) ||
            !Read("export", out var export, out var exportPrice, out var exportEnabled))
            return Results.BadRequest("计划、价格或原因无效。");
        var actor = context.User.FindFirst("global_person_id")!.Value;
        await using var db = repository.Connect();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(751045,hashtext(@code))",
            new { code }, tx, cancellationToken: ct));
        await db.ExecuteAsync(new CommandDefinition("""
            WITH before AS MATERIALIZED (SELECT to_jsonb(p) value FROM billing.quota_plan p WHERE code=@code),
            changed AS (
                INSERT INTO billing.quota_plan AS p(code,name,metric,free_limit,overage_enabled,overage_unit_price,currency)
                VALUES (@code,@name,'export',@export,@exportEnabled,@exportPrice,'CNY'),
                       (@code,@name,'nearby',@nearby,@nearbyEnabled,@nearbyPrice,'CNY')
                ON CONFLICT (code,metric) DO UPDATE SET name=excluded.name,free_limit=excluded.free_limit,
                    overage_enabled=excluded.overage_enabled,overage_unit_price=excluded.overage_unit_price
                RETURNING to_jsonb(p) value
            )
            INSERT INTO billing.quota_admin_audit(actor,action,before_state,after_state,reason)
            SELECT @actor,'edit_plan',(SELECT jsonb_agg(value) FROM before),(SELECT jsonb_agg(value) FROM changed),@reason
            """, new { code, name, nearby, nearbyPrice, nearbyEnabled, export, exportPrice, exportEnabled, actor, reason },
            tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return Results.NoContent();

        bool Read(string key, out long limit, out decimal price, out bool enabled)
        {
            enabled = form[key + "Enabled"] == "true";
            var limitOk = long.TryParse(form[key], NumberStyles.None, CultureInfo.InvariantCulture, out limit);
            var priceOk = decimal.TryParse(form[key + "Price"], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out price);
            return limitOk && limit is >= 0 and <= 1_000_000_000 && priceOk && price is >= 0 and <= 1_000_000 &&
                decimal.Round(price, 8) == price && (!enabled || price > 0);
        }
    }

    private static string UsageTable(IEnumerable<Usage> rows, PathString pathBase) =>
        "<table><thead><tr><th>店铺</th><th>计划</th><th>指标</th><th>已用 / 额度</th><th>剩余</th><th>超额</th><th>费用（元）</th></tr></thead><tbody>" +
        string.Concat(rows.Select(r => $"""
            <tr><td><a href="{H(pathBase + Root + "/shops/" + r.ShopId)}">{H(r.Name)}</a></td><td>{H(r.Plan)}</td><td>{H(r.Metric)}</td>
            <td>{r.Used} / {r.Free}</td><td>{Math.Max(0,r.Free-r.Used)}</td><td>{r.Overage} · {(r.Enabled ? "可超额" : "禁止超额")}</td><td>{r.Fee:0.00}</td></tr>
            """)) + "</tbody></table>";

    private static string Rows(IEnumerable<dynamic> source)
    {
        var rows = source.Cast<IDictionary<string, object>>().ToArray();
        if (rows.Length == 0) return "<p>暂无记录。</p>";
        return "<div class=\"scroll\"><table><thead><tr>" + string.Concat(rows[0].Keys.Select(k => "<th>" + H(k) + "</th>")) +
            "</tr></thead><tbody>" + string.Concat(rows.Select(r => "<tr>" + string.Concat(r.Values.Select(v => "<td>" + H(v) + "</td>")) + "</tr>")) +
            "</tbody></table></div>";
    }

    private static string H(object? value) => WebUtility.HtmlEncode(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");
    private static string Csv(string value) => "\"" +
        (value.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@' or '\t' or '\r' or '\n' ? "'" : "") +
        value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static IResult Html(string title, string body) => Results.Content($$"""
        <!doctype html><html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <title>{{H(title)}}</title><style>
        body{font:16px system-ui;max-width:75rem;margin:2rem auto;padding:0 1rem;color:#172b2d} h2{margin-top:2rem}
        table{border-collapse:collapse;width:100%;margin:1rem 0}th,td{border:1px solid #ccd5d8;padding:.55rem;text-align:left;overflow-wrap:anywhere}
        th{background:#e8efef} form{display:flex;flex-wrap:wrap;align-items:end;gap:.75rem;margin:1rem 0}
        label{display:grid;gap:.25rem}input,button,select{font:inherit;padding:.35rem}.scroll{overflow:auto}
        footer{margin-top:2rem;padding-top:1rem;border-top:1px solid #ccd5d8;color:#5b6b70;font-size:.85rem}
        </style></head><body><main><h1>{{H(title)}}</h1>{{body}}<p id="command-status" role="status"></p></main>
        <footer>本系统由街商汇信息技术（威海）有限公司提供技术支持</footer>
        <script>
        for(const form of document.querySelectorAll('form[data-command]'))form.onsubmit=async e=>{
          e.preventDefault();const status=document.getElementById('command-status');const submitter=e.submitter;
          const data=new URLSearchParams(new FormData(form,submitter));submitter.disabled=true;
          try{const r=await fetch(form.action,{method:'POST',headers:{'X-Quota-Command':'1'},body:data});
            if(!r.ok){status.textContent=await r.text()||'提交失败';return;} location.reload();
          }catch{status.textContent='提交未完成，请刷新查看结果。'}finally{submitter.disabled=false;}
        };
        </script></body></html>
        """, "text/html; charset=utf-8");
}
