using System.Security.Claims;
using Dapper;
using eShop.LifeTips;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class PlatformAdminRepository
{
    private sealed record TipVisibility(string Id, bool Published);

    internal static Task InitializeLifeTips(NpgsqlConnection db, NpgsqlTransaction tx, CancellationToken ct) =>
        db.ExecuteAsync(new CommandDefinition("""
            CREATE TABLE IF NOT EXISTS dbo.platformlifetipvisibility (
                id text PRIMARY KEY,
                published boolean NOT NULL,
                updatedby uuid NOT NULL,
                updatedonutc timestamptz NOT NULL
            );
            """, transaction: tx, cancellationToken: ct));

    internal async Task<LifeTip[]> ReadLifeTips(CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        var overrides = (await db.QueryAsync<TipVisibility>(new CommandDefinition(
            "SELECT id Id, published Published FROM dbo.platformlifetipvisibility", cancellationToken: ct)))
            .ToDictionary(row => row.Id, row => row.Published, StringComparer.Ordinal);
        return PlatformLifeTips.Catalog.Select(tip => tip with { Published = overrides.GetValueOrDefault(tip.Id, true) }).ToArray();
    }

    internal async Task SetLifeTipVisibility(string id, bool published, Guid actor, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.platformlifetipvisibility(id, published, updatedby, updatedonutc)
            VALUES (@id, @published, @actor, now())
            ON CONFLICT(id) DO UPDATE SET published = EXCLUDED.published, updatedby = EXCLUDED.updatedby, updatedonutc = EXCLUDED.updatedonutc
            """, new { id, published, actor }, cancellationToken: ct));
    }
}

public static class PlatformLifeTips
{
    internal static readonly LifeTip[] Catalog =
    [
        new("use-first", "食材收纳", "冰箱留个先吃区", "把开封和较早买的食材放在同一处，做饭前先看这里。",
            ["挑一个一拉开冰箱就能看见的位置。", "把要优先处理的食材归到这里，生食和熟食仍分开放。", "补货时把新买的放到旧的后面。"]),
        new("unit-price", "购物节省", "用单位价比大小包装", "比较每 100 克或每 100 毫升的价格，别只看标价。",
            ["把两件商品的净含量换成同一单位。", "用售价除以净含量，再乘以 100。", "两者价差不大时，选能在保质期内用完的那份。"]),
        new("soft-cloth", "家居清洁", "擦桌先处理碎屑", "先扫掉桌上的碎屑，再用适合台面的清洁方式擦拭。",
            ["用软刷或干布把碎屑集中收走。", "按台面材质选用清洁方式，在角落先试。", "最后把台面擦干，避免留下水印。"]),
        new("dated-box", "食材收纳", "冷冻盒标上日期", "在盒盖写下食材名和分装日期，找东西时不用逐盒打开。",
            ["用适合冷冻的容器按一餐用量分装。", "在盒盖贴上标签，写清食材和分装日期。", "同类食材放一起，把较早分装的放到前面。"]),
        new("check-before-buy", "购物节省", "出门前看一眼库存", "先看冰箱和储物柜，再把真正缺的东西写到清单上。",
            ["列出接下来几顿饭或几天要用的东西。", "查看家里已有的同类用品，划掉可以替代的项目。", "在清单旁写下需要的数量，按量买。"]),
        new("door-dust", "家居清洁", "把灰尘留在门口", "在进门处安排擦鞋垫和常穿鞋的位置，减少地面带进的沙粒。",
            ["清出门边一小块放鞋空间。", "把鞋垫平放在不妨碍开门的位置。", "垫子积尘时，按材质说明抖落或清洗。"]),
        new("portion-first", "食材收纳", "常用食材按一餐分装", "把计划冷冻的食材分成平时一餐的用量，取用更方便。",
            ["按家里一餐常用的分量先分好。", "用合适的容器装好并标注名称。", "记录已经分好的份数，补货前先核对。"]),
        new("coupon-total", "购物节省", "凑单前算到手总价", "把原清单和凑单方案的实付总额摆在一起比较。",
            ["先记下原清单加上运费后的实付金额。", "再算凑单后包含额外商品的实付金额。", "用总价差判断是否值得，额外商品也要确实用得到。"]),
        new("clean-high-low", "家居清洁", "除尘从高处往低处", "先擦层板和桌面，再清理地面，掉下来的灰尘可以一次处理。",
            ["先清掉桌面和搁板上的物品。", "从最高的可安全触及位置开始，向下擦。", "最后清理地面，并把已擦净的物品放回。"]),
        new("visible-produce", "食材收纳", "买来的蔬果先盘点", "收纳前先看一遍状态，把需要优先使用的记到备餐清单里。",
            ["按每种蔬果适合的方式分别收纳。", "把需要优先用掉的写到今天或明天的备餐清单。", "做饭前先看清单，再决定是否开新的一份。"]),
        new("wait-list", "购物节省", "非急用先放清单", "想买但暂时用不到的东西，先记下来，隔一天再决定。",
            ["写下东西的名称、价格和打算怎么用。", "第二天检查家里有没有同用途的物品。", "如果当天仍有明确用途，再把它移到购买清单。"]),
        new("cloth-zones", "家居清洁", "给抹布分个用途", "用不同颜色区分厨房、桌面和地面用布，取用时一眼就能认出来。",
            ["按用途挑不同颜色的布或加上标签。", "用完按材质说明洗净并晾干。", "把干净和用过的布分开放。"]),
        new("tomato-egg", "简易食谱", "番茄炒蛋先分开炒", "鸡蛋先炒熟盛出，番茄炒软出汁后再合锅。",
            ["番茄切块，鸡蛋打散。", "锅中加少许油，把蛋液炒至完全凝固，盛出。", "将番茄炒软出汁，加少许盐，倒回鸡蛋拌匀。"]),
        new("walk-break", "日常养生", "给久坐安排个活动间隙", "把接水或整理桌面当作起身活动的提醒。",
            ["选一个适合自己工作节奏的间隙。", "在方便时起身走几步，或做几下舒适的舒展。", "把适合自己的安排写进日常提醒。"]),
        new("mushroom-tofu", "简易食谱", "用菌菇给豆腐汤提味", "先把切好的菌菇炒香，再加水和豆腐一起煮。",
            ["选购常见的可食用栽培菌菇，清洗后切片，豆腐切小块。", "用少许油将菌菇炒香，再加水煮沸。", "加入豆腐，煮至食材熟透，按口味加盐。"]),
        new("bedtime-routine", "日常养生", "给睡前留一段收尾时间", "把备好明天用品和放下手机安排在同一段睡前流程里。",
            ["选一段方便坚持的睡前时间。", "先备好第二天要带的东西，把待办记在纸上。", "把手机放到固定位置，再继续洗漱等睡前准备。"]),
        new("cabbage-noodles", "简易食谱", "一锅做青菜鸡蛋面", "先下耐煮的菜梗，菜叶和熟鸡蛋留到出锅前。",
            ["青菜洗净后把梗和叶分开，鸡蛋另外煮熟。", "烧水下面，按面条包装上的时间煮，途中加入菜梗。", "放入菜叶煮熟，盛出后放上熟鸡蛋，按口味调味。"]),
        new("water-cup", "日常养生", "把水杯放在手边", "为水杯选一个固定又顺手的位置，忙起来也容易想起喝水。",
            ["挑个离电脑和纸张稍远的位置放杯子。", "开始工作前装好水，休息时顺手补充。", "结束一天的使用后洗净水杯。"])
    ];

    public static void MapLifeTips(this WebApplication app)
    {
        app.MapGet("/api/life-tips/today", async (HttpContext http, PlatformAdminRepository repo, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var active = (await repo.ReadLifeTips(ct)).Where(tip => tip.Published).ToArray();
            if (active.Length < 2) return active;
            var day = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).DateTime);
            var featured = active.Where(tip => tip.Category is "简易食谱" or "日常养生").ToArray();
            var everyday = active.Where(tip => tip.Category is not ("简易食谱" or "日常养生")).ToArray();
            if (featured.Length > 0 && everyday.Length > 0)
                return new[] { featured[day.DayNumber % featured.Length], everyday[day.DayNumber % everyday.Length] };
            var start = day.DayNumber * 2 % active.Length;
            return new[] { active[start], active[(start + 1) % active.Length] };
        }).AllowAnonymous().RequireRateLimiting("public-nearby");

        var admin = app.MapGroup("/api/platform/life-tips").RequireAuthorization("PlatformAdmin");
        admin.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            var repo = http.RequestServices.GetRequiredService<PlatformAdminRepository>();
            if (!Guid.TryParse(http.User.FindFirstValue("global_person_id"), out var actor) ||
                !await repo.IsPlatformAdminAsync(actor, http.RequestAborted)) return Results.Forbid();
            http.Items["life-tip-actor"] = actor;
            return await next(context);
        });
        admin.MapGet("", async (PlatformAdminRepository repo, CancellationToken ct) => await repo.ReadLifeTips(ct));
        admin.MapPut("/{id}", async (string id, LifeTipVisibility request, HttpContext http, PlatformAdminRepository repo, CancellationToken ct) =>
        {
            if (!Catalog.Any(tip => tip.Id == id)) return Results.NotFound();
            await repo.SetLifeTipVisibility(id, request.Published, (Guid)http.Items["life-tip-actor"]!, ct);
            return Results.NoContent();
        });
    }
}
