using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;

namespace eShop.PlatformAdmin.API;

internal static class GroupBuyingPages
{
    private const string Root = "/group-buying";
    private const string Cookie = "group-buying-session";
    private const string PagePurpose = "GroupBuying.Browser.1";

    [Flags]
    private enum Role { None=0, Admin=1, Buyer=2, Finance=4, Leader=8, Member=16, Captain=32 }

    private sealed record Operation(string Title, string Method, string Path, string Fields = "", string? Action = null);
    private sealed record Page(string Path, string Title, Role Read, Role Write, string Query, Operation[] Actions);
    private sealed record Membership(long ClusterId, string Role, int? ShopId);

    private static Operation Action(string title, string action, string fields = "") =>
        new(title, "POST", "/campaigns/{campaign}/actions", fields, action);

    private const string ClusterFilter = "(@clusterId IS NULL OR c.id=@clusterId)";
    private const string CampaignFilter = "(@campaignId IS NULL OR a.id=@campaignId) AND (@clusterId IS NULL OR a.cluster_id=@clusterId)";
    private const string Scope = "(a.cluster_id=ANY(@clusters) OR @global)";

    private static readonly Page[] Pages =
    [
        new("/admin/clusters", "簇管理", Role.Admin|Role.Buyer|Role.Finance|Role.Leader, Role.Admin,
            $"""
            SELECT c.id AS "簇编号",c.name AS "簇名称",c.hub_type AS "中转类型",c.hub_shop_id AS "中转店",
                   c.captain AS "小区长",count(m.subject) AS "成员数",
                   string_agg(m.subject || ' [' || m.role || ']', ', ' ORDER BY m.subject) AS "成员"
            FROM groupbuy.cluster c LEFT JOIN groupbuy.member m ON m.cluster_id=c.id
            WHERE {ClusterFilter} AND (@global OR c.id=ANY(@clusters)) GROUP BY c.id ORDER BY c.id DESC
            """,
            [new("新建簇","POST","/clusters","name:簇名称,hubType:中转类型（shop/captain）,hubShopId#:中转店编号,captain:小区长账号标识,latitude#:纬度,longitude#:经度"),
             new("配置成员","PUT","/clusters/{cluster}/members","subject:账号标识,shopId#:店铺编号,role:角色（member/leader/captain）")]),
        new("/buyer/campaigns", "活动编辑", Role.Admin|Role.Buyer|Role.Leader, Role.Buyer,
            $"""
            SELECT a.id AS "活动编号",a.cluster_id AS "簇编号",a.category AS "品类",a.supplier_id AS "供应商",
                   a.status AS "状态",a.open_at AS "开放",a.cutoff_at AS "截单",a.delivery_at AS "到货",
                   a.reference_price AS "参考价",
                   (SELECT string_agg(min_qty || '：' || unit_price, ', ' ORDER BY min_qty)
                    FROM groupbuy.tier t WHERE t.campaign_id=a.id) AS "阶梯价"
            FROM groupbuy.campaign a WHERE {CampaignFilter} AND {Scope} ORDER BY a.id DESC
            """,
            [new("登记活动","POST","/clusters/{cluster}/campaigns","category:品类,supplierId#:供应商编号,openAt:开放时间（ISO）,cutoffAt:截单时间（ISO）,deliveryAt:到货时间（ISO）,referencePrice#:参考单价,feeRate#:服务费率,tiers!:阶梯价 JSON"),
             Action("发布活动","open"),Action("截单","close"),Action("发货","ship")]),
        new("/buyer/quotes", "报价审议", Role.Admin|Role.Buyer|Role.Leader, Role.Buyer,
            QuotesQuery,[Action("登记报价","quote","qty#:报价,validUntil:有效期（ISO）"),
             Action("审议报价","review","quoteId#:报价编号,reference:结论（approve/reject）,note:意见")]),
        new("/finance/settlement", "分账结算", Role.Admin|Role.Finance|Role.Member, Role.Finance,
            SettlementQuery,[Action("登记收款","payment","shopId#:店铺编号,qty#:金额,reference:流水号"),
             Action("完成分账","settle"),Action("发布账本","publish")]),
        new("/shop/hall", "集采大厅", Role.Admin|Role.Buyer|Role.Finance|Role.Leader|Role.Member|Role.Captain, Role.Member,
            $"""
            SELECT a.id AS "活动编号",a.cluster_id AS "簇编号",a.category AS "品类",a.status AS "状态",
                   a.cutoff_at AS "截单",coalesce(t.qty,0) AS "已承诺数量",p.unit_price AS "当前阶梯价"
            FROM groupbuy.campaign a
            LEFT JOIN LATERAL (SELECT sum(qty) qty FROM groupbuy.commitment WHERE campaign_id=a.id) t ON true
            LEFT JOIN LATERAL (SELECT unit_price FROM groupbuy.tier WHERE campaign_id=a.id AND min_qty<=t.qty ORDER BY min_qty DESC LIMIT 1) p ON true
            WHERE {CampaignFilter} AND {Scope} AND (a.status<>0 OR @global) ORDER BY a.id DESC
            """,[Action("报名或改量","commit","qty#:承诺量")]),
        new("/shop/orders", "我的集采", Role.Leader|Role.Member, Role.Member,
            OrdersQuery,[Action("确认收货","confirm")]),
        new("/shop/reconciliation", "集采对账", Role.Admin|Role.Finance|Role.Leader|Role.Member, Role.None,
            SettlementQuery,[]),
        new("/captain/receive", "中转点收货", Role.Admin|Role.Captain, Role.Captain,
            OrdersQuery,[Action("登记实收和损耗","receive","shopId#:店铺编号,qty#:实收量,loss#:损耗量"),Action("确认到货","arrive")]),
        new("/captain/distribution", "分货清单", Role.Admin|Role.Captain, Role.Captain,
            OrdersQuery,[]),
        new("/committee/quotes", "报价审议记录", Role.Admin|Role.Buyer|Role.Leader, Role.None, QuotesQuery,[]),
        new("/committee/ledger", "月度账本", Role.Admin|Role.Buyer|Role.Finance|Role.Leader|Role.Member|Role.Captain, Role.None, "",[])
    ];

    private const string QuotesQuery = $"""
        SELECT a.id AS "活动编号",a.cluster_id AS "簇编号",q.id AS "报价编号",q.supplier_id AS "供应商",
               q.price AS "报价",q.valid_until AS "有效期",q.review_status AS "审议状态",q.review_note AS "意见"
        FROM groupbuy.quote q JOIN groupbuy.campaign a ON a.id=q.campaign_id
        WHERE {CampaignFilter} AND {Scope} ORDER BY q.id DESC
        """;
    private const string SettlementQuery = $"""
        SELECT a.id AS "活动编号",a.cluster_id AS "簇编号",a.category AS "品类",s.shop_id AS "店铺编号",
               s.order_amount AS "订单额",s.loss_amount AS "损耗",s.paid AS "收款",s.amount AS "结算额",
               s.savings AS "节省额",s.fee AS "平台服务费"
        FROM groupbuy.settlement s JOIN groupbuy.campaign a ON a.id=s.campaign_id
        WHERE {CampaignFilter} AND {Scope} AND
              (@global OR a.cluster_id=ANY(@leaderClusters) OR EXISTS (
                SELECT 1 FROM groupbuy.member m WHERE m.cluster_id=a.cluster_id AND m.subject=@subject AND m.shop_id=s.shop_id))
        ORDER BY a.id DESC,s.shop_id
        """;
    private const string OrdersQuery = $"""
        SELECT a.id AS "活动编号",a.cluster_id AS "簇编号",a.category AS "品类",c.shop_id AS "店铺编号",
               c.qty AS "订购量",c.unit_price AS "单价",r.qty AS "实收量",r.loss AS "损耗",r.confirmed_at AS "确认收货时间"
        FROM groupbuy.commitment c JOIN groupbuy.campaign a ON a.id=c.campaign_id
        LEFT JOIN groupbuy.receipt r USING(campaign_id,shop_id)
        WHERE {CampaignFilter} AND {Scope} AND
              (@global OR a.cluster_id=ANY(@leaderClusters) OR a.cluster_id=ANY(@captainClusters) OR EXISTS (
                SELECT 1 FROM groupbuy.member m WHERE m.cluster_id=a.cluster_id AND m.subject=@subject AND m.shop_id=c.shop_id))
        ORDER BY a.id DESC,c.shop_id
        """;

    internal static void MapGroupBuyingPages(this WebApplication app)
    {
        app.MapGet(Root + "/login", Login).AllowAnonymous();
        app.MapPost(Root + "/session", StartSession).RequireAuthorization();

        app.MapGet(Root, (HttpContext context) => context.User.IsInRole("PlatformAdministrators")
            ? Workspace() : Denied()).AllowAnonymous();
        foreach (var page in Pages)
            app.MapGet(Root + page.Path, (HttpContext context, IConfiguration config, CancellationToken ct) =>
                RenderPage(context, config, page, ct)).AllowAnonymous();
    }

    internal static Task ReadBrowserSession(MessageReceivedContext context)
    {
        var request = context.Request;
        var isPage = HttpMethods.IsGet(request.Method) && request.Path.StartsWithSegments(Root);
        var isSameOriginCommand = request.Path.StartsWithSegments(Root + "/commands") &&
            (HttpMethods.IsPost(request.Method) || HttpMethods.IsPut(request.Method)) &&
            request.Headers["X-Group-Buying-Command"] == "1" &&
            (!request.Headers.ContainsKey("Sec-Fetch-Site") || request.Headers["Sec-Fetch-Site"] == "same-origin");
        if ((isPage || isSameOriginCommand) &&
            !context.Request.Headers.ContainsKey("Authorization") &&
            context.Request.Cookies.TryGetValue(Cookie, out var cookie))
        {
            try
            {
                context.Token = context.HttpContext.RequestServices.GetRequiredService<IDataProtectionProvider>()
                    .CreateProtector(PagePurpose).Unprotect(cookie);
                // Existing identity introspection reads the request bearer header.
                request.Headers.Authorization = "Bearer " + context.Token;
            }
            catch (System.Security.Cryptography.CryptographicException) { }
        }
        return Task.CompletedTask;
    }

    private static IResult StartSession(HttpContext context, IDataProtectionProvider protection)
    {
        var header = context.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return Denied();
        var token = header[7..].Trim();
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Cookies.Append(Cookie, protection.CreateProtector(PagePurpose).Protect(token), new CookieOptions
        {
            HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict,
            Path = Root, MaxAge = TimeSpan.FromMinutes(20), IsEssential = true
        });
        return Results.NoContent();
    }

    private static string H(object? value) => WebUtility.HtmlEncode(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "—");
    private static IResult Html(string title, string body, int status = 200) => Results.Content($$"""
        <!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <title>{{H(title)}}</title><style>
        body{font:16px system-ui;max-width:78rem;margin:2rem auto;padding:0 1rem;color:#162429}
        nav,form,.actions{display:flex;gap:.7rem;align-items:end;flex-wrap:wrap;margin:1rem 0} label{display:grid;gap:.2rem}
        table{border-collapse:collapse} th,td{padding:.5rem;border:1px solid #ccd5d8;text-align:left}
        .scroll{overflow:auto} button,input{font:inherit;padding:.35rem} pre{white-space:pre-wrap}
        footer{margin-top:2rem;padding-top:1rem;border-top:1px solid #ccd5d8;color:#5b6b70;font-size:.85rem}
        </style><main><h1>{{H(title)}}</h1>{{body}}</main>
        <footer>本系统由街商汇信息技术（威海）有限公司提供技术支持</footer></html>
        """, "text/html; charset=utf-8", statusCode: status);

    private static IResult Denied() => Html("403 无权访问", """<p>当前账号无权访问此页面。</p><a href="/group-buying/login">登录或切换账号</a>""", 403);
    private static IResult Login() => Html("登录集采工作台", """
        <form id="login"><label>账号<input name="userName" required autocomplete="username"></label>
        <label>密码<input name="password" required type="password" autocomplete="current-password"></label>
        <button>登录</button></form><p id="status" role="status"></p>
        <script>
        document.querySelector('form').onsubmit=async event=>{
          event.preventDefault();
          const body=Object.fromEntries(new FormData(event.target));
          body.machineId=sessionStorage.getItem('group-buying-device') || crypto.randomUUID();
          sessionStorage.setItem('group-buying-device',body.machineId);
          const status=document.getElementById('status');
          try{
            const response=await fetch('/identity/api/identity/auth/login',{method:'POST',
              headers:{'Content-Type':'application/json'},body:JSON.stringify(body)});
            if(!response.ok)throw Error('登录失败，请检查账号和密码。');
            const token=(await response.json()).access_token;
            const session=await fetch('/group-buying/session',{method:'POST',headers:{Authorization:'Bearer '+token}});
            if(!session.ok)throw Error('工作台会话建立失败。');
            sessionStorage.removeItem('group-buying-token');
            location.replace('/group-buying/shop/hall');
          }catch(error){status.textContent=error.message;}
          finally{event.target.elements.password.value='';}
        };
        </script>
        """);

    private static IResult Workspace() => Html("平台集采内部入口", """
        <p>此入口仅供平台管理员使用。</p><a href="/group-buying/admin/clusters">进入簇管理</a>
        """);

    private static async Task<IResult> RenderPage(HttpContext context, IConfiguration config, Page page, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var subject = GroupBuyingEndpoints.Subject(context);
        if (context.User.Identity?.IsAuthenticated != true || subject.Length == 0 || context.User.IsInRole("Guests"))
            return Denied();

        await using var db = GroupBuyingEndpoints.Open(config);
        var memberships = (await db.QueryAsync<Membership>(new CommandDefinition("""
            SELECT m.cluster_id AS ClusterId,m.role,m.shop_id AS ShopId
            FROM groupbuy.member m JOIN groupbuy.cluster c ON c.id=m.cluster_id LEFT JOIN dbo.shop s ON s.id=m.shop_id
            WHERE m.subject=@subject AND (m.role<>'captain' OR c.captain=m.subject)
              AND (m.role<>'member' OR (s.ownersubject=m.subject AND NOT s.isdisabled))
            """,new {subject},cancellationToken:ct))).ToArray();
        var platform = Role.None;
        if (context.User.IsInRole("PlatformAdministrators")) platform |= Role.Admin;
        if (context.User.IsInRole("PlatformBuyers")) platform |= Role.Buyer;
        if (context.User.IsInRole("PlatformProcurementFinance")) platform |= Role.Finance;
        var roles = memberships.Aggregate(platform, (all, m) => all | MemberRole(m.Role));
        if ((roles & page.Read) == 0) return Denied();

        var clusterId = PositiveId(context.Request.Query["clusterId"]);
        var campaignId = PositiveId(context.Request.Query["campaignId"]);
        if ((context.Request.Query.ContainsKey("clusterId") && clusterId is null && !string.IsNullOrWhiteSpace(context.Request.Query["clusterId"])) ||
            (context.Request.Query.ContainsKey("campaignId") && campaignId is null && !string.IsNullOrWhiteSpace(context.Request.Query["campaignId"])))
            return Html(page.Title, "<p>请输入有效编号。</p>", 400);
        var global = (platform & page.Read) != 0;
        var scoped = memberships.Where(m => (MemberRole(m.Role) & page.Read) != 0).ToArray();
        if (!global && clusterId is { } cluster && !scoped.Any(m => m.ClusterId == cluster)) return Denied();
        if (!global && campaignId is { } campaign)
        {
            var ownerCluster = await db.ExecuteScalarAsync<long?>(new CommandDefinition(
                "SELECT cluster_id FROM groupbuy.campaign WHERE id=@campaign",
                new {campaign},cancellationToken:ct));
            if (ownerCluster is null || !scoped.Any(m => m.ClusterId == ownerCluster)) return Denied();
        }

        var month = context.Request.Query["month"].ToString();
        if (string.IsNullOrWhiteSpace(month)) month = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM",CultureInfo.InvariantCulture);
        var nav = string.Join(" ", Pages.Where(p => (roles & p.Read) != 0 &&
            (p.Path != "/finance/settlement" || (platform & (Role.Admin|Role.Finance)) != 0))
            .Select(p => $"<a href=\"{Root}{p.Path}\">{H(p.Title)}</a>"));
        var form = $"""
            <nav aria-label="角色页面">{nav} <a href="/group-buying/login">切换账号</a></nav>
            <form method="get"><label>簇编号<input name="clusterId" id="cluster" type="number" min="1" value="{H(clusterId?.ToString() ?? "")}"></label>
            {(page.Query.Length == 0 ? $"<label>月份<input name=\"month\" type=\"month\" value=\"{H(month)}\" required></label>" :
                $"<label>活动编号<input name=\"campaignId\" id=\"campaign\" type=\"number\" min=\"1\" value=\"{H(campaignId?.ToString() ?? "")}\"></label>")}
            <button>查询</button></form>
            """;
        if (page.Query.Length == 0)
        {
            var detail = "<p>按簇和月份查询已公示数据。Windows 客户端可在「平台公开月度账本 → 集采」查看同一账本。</p>";
            if (clusterId is { } ledgerCluster)
            {
                var ledger = await GroupBuyingEndpoints.LedgerAsync(context,config,ledgerCluster,month,ct);
                if (ledger is IStatusCodeHttpResult { StatusCode: 401 or 403 }) return ledger;
                if (ledger is not IValueHttpResult { Value: IDictionary<string,object> values })
                    return Html(page.Title,form+"<p>月份格式须为 yyyy-MM。</p>",400);
                detail += $"<dl><dt>采购额</dt><dd>{H(values["procurement"])}</dd><dt>节省额</dt><dd>{H(values["savings"])}</dd><dt>平台服务费</dt><dd>{H(values["platform_fee"])}</dd></dl>";
            }
            return Html(page.Title, form + detail);
        }

        var rows = (await db.QueryAsync(new CommandDefinition(page.Query + " LIMIT 500",new
        {
            clusterId,campaignId,subject,global,
            clusters=scoped.Select(m=>m.ClusterId).Distinct().ToArray(),
            leaderClusters=scoped.Where(m=>m.Role=="leader").Select(m=>m.ClusterId).ToArray(),
            captainClusters=scoped.Where(m=>m.Role=="captain").Select(m=>m.ClusterId).ToArray()
        },cancellationToken:ct))).Cast<IDictionary<string,object>>().ToArray();
        if (page.Path == "/finance/settlement" && context.Request.Query["format"] == "csv" &&
            (platform & Role.Finance) != 0)
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(Csv(rows))).ToArray(),
                "text/csv; charset=utf-8", "group-buying-settlement.csv");
        var export = page.Path == "/finance/settlement" && (platform & Role.Finance) != 0
            ? $"<p><a href=\"?clusterId={clusterId}&amp;campaignId={campaignId}&amp;format=csv\">导出 CSV</a></p>" : "";
        var actions = (roles & page.Write) == 0 ? "" : RenderActions(page.Actions);
        return Html(page.Title,form + export + Table(rows) + actions);
    }

    private static Role MemberRole(string role) => role switch
    {
        "leader" => Role.Leader, "member" => Role.Member, "captain" => Role.Captain, _ => Role.None
    };

    private static long? PositiveId(string? value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;

    private static string Table(IDictionary<string,object>[] rows)
    {
        if (rows.Length == 0) return "<p>没有符合条件的记录。</p>";
        var headers = string.Concat(rows[0].Keys.Select(key => $"<th scope=\"col\">{H(key)}</th>"));
        var data = string.Concat(rows.Select(row => "<tr>" + string.Concat(row.Values.Select(value => $"<td>{H(value)}</td>")) + "</tr>"));
        return $"<div class=\"scroll\"><table><thead><tr>{headers}</tr></thead><tbody>{data}</tbody></table></div>";
    }

    private static string Csv(IDictionary<string,object>[] rows)
    {
        static string Cell(object? value) => "\"" + (Convert.ToString(value,CultureInfo.InvariantCulture) ?? "").Replace("\"","\"\"") + "\"";
        if (rows.Length == 0) return "";
        return string.Join("\r\n",rows.Select(row=>string.Join(",",row.Values.Select(Cell)))
            .Prepend(string.Join(",",rows[0].Keys.Select(Cell)))) + "\r\n";
    }

    private static string RenderActions(Operation[] actions)
    {
        if (actions.Length == 0) return "";
        var json = JsonSerializer.Serialize(actions, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return """
            <h2>操作</h2><div id="actions" class="actions"></div><form id="operation"></form><p id="status" role="status"></p>
            <script type="application/json" id="operations">
            """ + json + """
            </script><script>
            const operations=JSON.parse(document.getElementById('operations').textContent);
            const form=document.getElementById('operation'), status=document.getElementById('status');
            for(const operation of operations){
              const button=document.createElement('button');button.textContent=operation.title;
              button.onclick=()=>show(operation);document.getElementById('actions').append(button);
            }
            function show(operation){
              status.textContent='';form.replaceChildren();
              for(const field of operation.fields.split(',').filter(Boolean)){
                const [spec,title]=field.split(':');const label=document.createElement('label');
                label.textContent=title;const input=document.createElement('input');
                input.name=spec.replace(/[#!]$/,'');input.dataset.format=spec.slice(-1);
                if(spec.endsWith('#')){input.type='number';input.step='any';}
                label.append(input);form.append(label);
              }
              const button=document.createElement('button');button.textContent='提交：'+operation.title;form.append(button);
              form.onsubmit=async event=>{
                event.preventDefault();button.disabled=true;
                try{
                  const path=operation.path.replace(/\{(cluster|campaign)\}/g,(_,key)=>{
                    const id=document.getElementById(key)?.value;
                    if(!/^[1-9][0-9]*$/.test(id))throw Error('请填写簇编号或活动编号。');
                    return id;
                  });
                  const body=operation.action?{action:operation.action}:{};
                  for(const input of form.querySelectorAll('input')){
                    if(!input.value)continue;
                    body[input.name]=input.dataset.format==='#'?Number(input.value):
                      input.dataset.format==='!'?JSON.parse(input.value):input.value;
                  }
                  const response=await fetch('/group-buying/commands'+path,{method:operation.method,headers:{
                    'X-Group-Buying-Command':'1','Content-Type':'application/json'},body:JSON.stringify(body)});
                  if(!response.ok){
                    const problem=await response.json().catch(()=>null);
                    throw Error(problem?.detail||(response.status===403?'当前账号无权操作。':'操作失败，请检查输入和活动状态。'));
                  }
                  const result=await response.json().catch(()=>null);
                  status.textContent=result?.id?'操作完成，编号 '+result.id+'。请查询最新记录。':'操作完成。请查询最新记录。';
                }catch(error){status.textContent=error.message;}
                finally{button.disabled=false;}
              };
            }
            </script>
            """;
    }
}
