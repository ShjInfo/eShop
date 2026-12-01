using eShop.Community;

namespace eShop.PlatformAdmin.API;

internal static class CommunityCaptainRules
{
    internal static void Require(bool condition, string message, int status = 409)
    { if (!condition) throw new ShopRegistrationException(message, status); }
    internal static string Text(string? text, int maximum = 4000)
    {
        text = text?.Trim() ?? "";
        Require(text.Length > 0 && text.Length <= maximum, $"请填写 1 至 {maximum} 字的内容。", 400);
        return text;
    }
    internal static bool Captain(CommunityDistrict d, CommunityActor a) => d.Active && d.CaptainId == a.Id;
    internal static CommunityCenter ValidCenter(CommunityCenter center)
    {
        Require(center.Latitude.HasValue==center.Longitude.HasValue,"请在地图上选择完整的小区中心位置。",400);
        Require(!center.Latitude.HasValue||(double.IsFinite(center.Latitude.Value)&&center.Latitude.Value is >= -90 and <= 90&&
            double.IsFinite(center.Longitude!.Value)&&center.Longitude.Value is >= -180 and <= 180&&
            (center.Latitude.Value!=0||center.Longitude.Value!=0)),"小区中心坐标无效，请使用 WGS84 坐标。",400);
        return center;
    }
    internal static void Scope(CommunityDistrict d, CommunityActor a) =>
        Require(a.Admin || Captain(d, a), "当前账号没有本小区的有效任命。", 403);

    internal static void Apply(CommunityDistrict d, CommunityActor actor, CommunityCommand c,
        CommunityDistrict[] districts, CommunityPerson[] people, CommunityActor[] administrators)
    {
        Require(c.Version == d.Version, "记录已更新，请刷新后重新操作。");
        var meetingAction = c.Action is "discuss" or "confirm";
        if (!meetingAction) Scope(d, actor);
        CommunityHistory Record(string action, string text) => new(actor.Id, actor.Name, action, text, DateTimeOffset.UtcNow);
        void Admin() => Require(actor.Admin, "只有平台管理员可以维护辖区和团长任命。", 403);
        void Target(int? shop, Guid? customer)
        {
            Require(!shop.HasValue || d.Shops.Contains(shop.Value), "店铺不属于本辖区。", 403);
            Require(!customer.HasValue || d.Customers.Contains(customer.Value), "客户不属于本辖区。", 403);
        }
        switch (c.Action)
        {
            case "center":
                Admin();
                Require(c.Center is {Latitude:not null,Longitude:not null},"请在地图上选择小区中心。",400);
                var centerReason=Text(c.Text,500);
                d.Center=ValidCenter(c.Center!);
                d.History.Add(Record("地图设置小区中心",centerReason));
                break;
            case "card-theme":
                Require(Captain(d,actor),"仅本小区在任团长可临时更换名片模板。",403);
                if(c.CardTheme is {} theme){
                    Require(eShop.ShopCards.ShopCardTemplates.Contains(theme.TemplateId),"请选择平台提供的有效模板。",400);
                    Require(theme.StartsAt<theme.EndsAt&&theme.EndsAt>DateTimeOffset.UtcNow,"请选择有效的开始和结束日期时间。",400);
                    d.CardTheme=theme with{StartsAt=theme.StartsAt.ToUniversalTime(),EndsAt=theme.EndsAt.ToUniversalTime()};
                }else d.CardTheme=null;
                d.History.Add(Record("临时更换名片模板",d.CardTheme is {} selected?$"{selected.TemplateId}：{selected.StartsAt:O} 至 {selected.EndsAt:O}":"取消临时模板，恢复店主选择。"));
                break;
            case "map-promotion-policy":
                Require(Captain(d,actor),"仅本小区在任团长可设置街图促销展示规则。",403);
                Require(c.MapPromotionPolicy is {DisplayDays:>=1 and <=30,IntervalDays:>=1 and <=365},"展示天数须为1至30天，间隔天数须为1至365天。",400);
                d.MapPromotionPolicy=c.MapPromotionPolicy!;
                d.History.Add(Record("设置街图促销规则",$"展示{d.MapPromotionPolicy.DisplayDays}天；结束后间隔超过{d.MapPromotionPolicy.IntervalDays}天。"));
                break;
            case "map-promotion-hide":
            case "map-promotion-restore":
                Require(Captain(d,actor),"仅本小区在任团长可监督街图促销。",403);
                Require(c.ShopId.HasValue&&d.Shops.Contains(c.ShopId.Value),"只能监督本小区店铺的促销。",403);
                d.History.Add(Record(c.Action=="map-promotion-hide"?"暂停街图促销":"恢复街图促销",Text(c.Text,500)));
                break;
            case "office":
                Require(c.Office is not null, "请填写办公地点。",400);
                var office=c.Office!;
                var address=Text(office.Address,300);var hours=Text(office.Hours,200);var contact=office.Contact?.Trim()??"";
                Require(contact.Length<=100,"其他对外联系方式最多100字。",400);
                Require(office.Latitude.HasValue==office.Longitude.HasValue,"请同时填写经纬度，或同时留空。",400);
                Require(!office.Latitude.HasValue||(double.IsFinite(office.Latitude.Value)&&office.Latitude.Value is >= -90 and <= 90 &&
                    double.IsFinite(office.Longitude!.Value)&&office.Longitude.Value is >= -180 and <= 180),"办公地点坐标无效。",400);
                d.Office=new(address,hours,contact,office.Latitude,office.Longitude);
                break;
            case "configure":case "appoint":case "revoke-captain":
                Admin();
                var reason = Text(c.Text);
                if(c.Action=="appoint")Require(c.PersonId.HasValue,"请选择要任命的注册账号。",400);
                if(c.Action=="revoke-captain")Require(d.CaptainId.HasValue,"本小区尚未任命团长。");
                if(c.Action=="configure"){if(c.Center is not null)d.Center=ValidCenter(c.Center);d.Name = Text(c.Name, 100);d.Active = c.Active;}
                var nominee=c.Action=="revoke-captain"?null:c.PersonId;
                if (nominee.HasValue)
                {
                    var person = people.SingleOrDefault(p => p.Id == nominee);
                    Require(person is not null, "团长必须是有效的平台用户。", 400);
                    Require(!administrators.Any(a => a.Id == nominee), "团长与管理员须由不同人员担任，以保留协商确认的独立性。", 400);
                    Require(districts.Where(x => x.Id != d.Id && x.CaptainId == nominee).SelectMany(x => x.Shops).Concat(d.Shops).Distinct().Count() <= CommunityLimits.ShopsPerCaptain,
                        "该团长负责的店铺总数将超过 100 家，请分团并指定其他团长。");
                    d.CaptainId = person!.Id; d.CaptainName = person.Name;
                    if(c.Action=="appoint")d.Active=true;
                }
                else { d.CaptainId = null; d.CaptainName = ""; }
                // Pending work belongs to the district and survives appointment changes.
                d.History.Add(Record(c.Action=="appoint"?"任命小区团长":c.Action=="revoke-captain"?"撤销团长任命":"任命与辖区调整", reason));
                break;
            case "shop":
                Admin(); Require(c.ShopId is > 0, "请选择店铺。", 400); Text(c.Text);
                Require(!c.Active || !districts.Any(x => x.Id != d.Id && x.Shops.Contains(c.ShopId!.Value)), "店铺已分配到其他小区，请先办理原辖区交接。");
                if (c.Active)
                {
                    Require(d.Shops.Append(c.ShopId!.Value).Distinct().Count() <= CommunityLimits.ShopsPerCaptain,
                        "本管理小区已达到 100 家店铺上限，请拆分为其他管理小区。");
                    if (d.CaptainId.HasValue) Require(districts.Where(x => x.CaptainId == d.CaptainId).SelectMany(x => x.Shops).Append(c.ShopId.Value).Distinct().Count() <= CommunityLimits.ShopsPerCaptain,
                        "该团长负责的店铺总数将超过 100 家，请分团并指定其他团长。");
                }
                if (c.Active && !d.Shops.Contains(c.ShopId!.Value)) d.Shops.Add(c.ShopId.Value);
                if (!c.Active) Require(!d.Work.Any(w => w.ShopId == c.ShopId && w.State is not ("已办结" or "已撤销")) &&
                    !d.Decisions.Any(x => x.ShopId == c.ShopId && x.State is not ("已执行" or "已撤销")), "该店铺仍有未结事项，须先完成交接。");
                if (!c.Active) d.Shops.Remove(c.ShopId!.Value);
                break;
            case "customer":
                Admin(); Require(c.PersonId.HasValue && people.Any(p => p.Id == c.PersonId), "请选择有效的平台客户。", 400); Text(c.Text);
                Require(!c.Active || !districts.Any(x => x.Id != d.Id && x.Customers.Contains(c.PersonId!.Value)), "客户已关联其他小区，请先核对并办理交接。");
                if (c.Active && !d.Customers.Contains(c.PersonId!.Value)) d.Customers.Add(c.PersonId.Value);
                if (!c.Active) Require(!d.Work.Any(w => w.CustomerId == c.PersonId && w.State is not ("已办结" or "已撤销")) &&
                    !d.Decisions.Any(x => x.CustomerId == c.PersonId && x.State is not ("已执行" or "已撤销")), "该客户仍有未结事项，须先完成交接。");
                if (!c.Active) d.Customers.Remove(c.PersonId!.Value);
                break;
            case "create-work":
                Require(c.Kind is "事务" or "咨询" or "需求" or "巡查" or "整改" or "投诉" or "履职报告" or "交接" or "申诉", "事项类型无效。", 400);
                Target(c.ShopId, c.PersonId);
                d.Work.Add(new() { Kind = c.Kind, Title = Text(c.Name, 200), Detail = Text(c.Text), ShopId = c.ShopId,
                    CustomerId = c.PersonId, DueAt = c.DueAt, Records = [Record("登记", c.Text.Trim())] });
                break;
            case "work":
                var work = d.Work.SingleOrDefault(x => x.Id == c.ItemId);
                Require(work is not null, "事项不存在。", 404);
                var note = Text(c.Text);
                Require(c.State is "待受理" or "办理中" or "待反馈" or "待协作" or "已办结" or "已撤销", "事项状态无效。", 400);
                Require(work!.State is not ("已办结" or "已撤销") || c.State == "办理中", "已结束事项须先说明原因并重新打开。");
                work.State = c.State; work.Records.Add(Record(c.State, note));
                break;
            case "attach":
                var evidenceWork = d.Work.SingleOrDefault(x => x.Id == c.ItemId);
                Require(evidenceWork is not null, "事项不存在。", 404);
                Require(evidenceWork!.Files.Count < 10, "每个事项最多保存 10 份证据附件。", 400);
                Require(c.Data is { Length: > 0 and <= 5242880 }, "证据附件须在 5MB 以内。", 400);
                var valid = c.ContentType switch
                {
                    "image/png" => c.Data.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
                    "image/jpeg" => c.Data.AsSpan().StartsWith(new byte[] { 255, 216, 255 }),
                    "application/pdf" => c.Data.AsSpan().StartsWith("%PDF-"u8),
                    _ => false
                };
                Require(valid, "仅支持内容有效的 PNG、JPEG 和 PDF 证据附件。", 400);
                var fileName = Text(c.FileName, 150);
                Require(fileName == Path.GetFileName(fileName) && !fileName.Contains('/') && !fileName.Contains('\\'), "附件名称无效。", 400);
                evidenceWork.Files.Add(new(Guid.NewGuid(), fileName, c.ContentType, c.Data.Length));
                evidenceWork.Records.Add(Record("补充证据", fileName));
                break;
            case "request-assistance":
                var assistanceWork=d.Work.SingleOrDefault(w=>w.Id==c.ItemId);
                Require(assistanceWork is not null,"事项不存在。",404);
                Require(assistanceWork!.State is not ("已办结" or "已撤销"),"请先重新打开已结束事项。");
                assistanceWork.State="待协作";assistanceWork.Records.Add(Record("请求平台协助",Text(c.Text)));
                break;
            case "notice":
                Require(c.Kind is "通知" or "活动", "通知类型无效。", 400);
                d.Notices.Add(new() { Kind = c.Kind, Title = Text(c.Name, 200), Text = Text(c.Text) });
                break;
            case "withdraw-notice":
                var notice = d.Notices.SingleOrDefault(n => n.Id == c.ItemId);
                Require(notice is not null, "通知不存在。", 404); Text(c.Text);
                notice!.Withdrawn = true; break;
            case "propose":
                Require(Captain(d, actor), "由该区有效团长提报处置议题。", 403);
                Require(d.Work.Any(w => w.Id == c.ItemId), "请关联已登记的调查或投诉事项。", 400);
                Require(c.Kind is "停店" or "恢复营业" or "封号" or "解封" or "处罚" or "退款裁定", "处置措施无效。", 400);
                Target(c.ShopId, c.PersonId);
                Require((c.ShopId.HasValue ^ c.PersonId.HasValue), "每项决定须明确一个店铺或客户。", 400);
                Require(c.Kind is not ("停店" or "恢复营业") || c.ShopId.HasValue, "营业处置须指定店铺。", 400);
                Require(c.Kind is not ("封号" or "解封") || c.PersonId.HasValue, "账号处置须指定客户。", 400);
                Require(c.Kind != "处罚" || c.Amount == 0, "财务处罚尚未接入，不可借普通处罚扣款。", 400);
                Require(c.Kind != "退款裁定" || (c.Amount > 0 && c.Amount <= 10000000m && decimal.Round(c.Amount, 2) == c.Amount && !string.IsNullOrWhiteSpace(c.OrderReference)), "退款裁定须填写原订单号和有效金额（两位小数）。", 400);
                Require((c.OrderReference?.Length ?? 0) <= 200, "订单号过长。", 400);
                var active = districts.Where(x => x.Active).ToArray();
                var participants = active.Where(x => x.CaptainId.HasValue).Select(x => x.CaptainId!.Value).Distinct()
                    .Select(id => people.SingleOrDefault(p => p.Id == id)).Where(p => p is not null).Cast<CommunityPerson>().ToList();
                Require(active.Length <= 2 || participants.Count >= 2, "至少需要两位有效团长参与协商。");
                d.Decisions.Add(new() { WorkId = c.ItemId!.Value, Measure = c.Kind, Reason = Text(c.Text, 2000),
                    EvidenceSummary = d.Work.Single(w=>w.Id==c.ItemId).Title+"\n"+d.Work.Single(w=>w.Id==c.ItemId).Detail,
                    Evidence = d.Work.Single(w=>w.Id==c.ItemId).Files.ToList(),
                    ShopId = c.ShopId, CustomerId = c.PersonId, Amount = c.Amount, OrderReference = c.OrderReference?.Trim() ?? "",
                    JointWithAdmin = active.Length <= 2, DistrictsAtProposal = active.Select(x => x.Id).Order().ToList(),
                    Participants = active.Length <= 2 ? [new(actor.Id, actor.Name)] : participants,
                    Records = [Record("提报", c.Text.Trim())] });
                break;
            case "discuss": case "confirm": case "file": case "withdraw-decision": case "execute":
                var decision = d.Decisions.SingleOrDefault(x => x.Id == c.ItemId);
                Require(decision is not null, "处置议题不存在。", 404);
                var item = decision!;
                if (meetingAction)
                {
                    Require(item.State == "协商中", "该议题已结束协商。");
                    var participant = item.Participants.Any(p => p.Id == actor.Id) && districts.Any(x => Captain(x, actor));
                    Require(item.JointWithAdmin && actor.Admin || participant, "当前账号不是本议题协商人员。", 403);
                    item.Records.Add(Record(c.Action == "confirm" ? "确认协商一致" : "协商意见", Text(c.Text)));
                    if (c.Action == "confirm")
                    {
                        if (item.JointWithAdmin && actor.Admin) item.AdminConfirmedBy = actor.Id;
                        else if (!item.ConfirmedBy.Contains(actor.Id)) item.ConfirmedBy.Add(actor.Id);
                    }
                }
                else if (c.Action == "withdraw-decision")
                {
                    Require(Captain(d, actor) && item.State is "协商中" or "已备案", "仅该区团长可撤回尚未执行的议题或备案决定。", 403);
                    item.State = "已撤销"; item.Records.Add(Record("撤回", Text(c.Text)));
                }
                else
                {
                    Require(Captain(d, actor), "仅该区当前有效团长可以备案和执行。", 403);
                    Ready(item, districts, people, administrators);
                    if (c.Action == "file")
                    {
                        Require(!item.JointWithAdmin && item.State == "协商中", "此议题无需备案或已经备案。");
                        item.FiledAt = DateTimeOffset.UtcNow; item.FilingNumber = "团备-" + item.Id.ToString("N");
                        item.State = "已备案"; item.Records.Add(Record("备案", "管理员备案完成，无审批环节。"));
                    }
                    else
                    {
                        Require(item.JointWithAdmin ? item.State == "协商中" : item.State == "已备案", "尚未完成协商或备案，或该决定已经执行。");
                        // The service performs the actual operation before committing this transition.
                        item.State = item.Measure == "退款裁定" ? "待财务退款" : "已执行";
                        item.ExecutedAt = DateTimeOffset.UtcNow;
                        item.Records.Add(Record("执行", Text(c.Text)));
                    }
                }
                break;
            default: throw new ShopRegistrationException("不支持的工作台操作。", 400);
        }
        d.Version++;
        d.History.Add(Record(c.Action, string.IsNullOrWhiteSpace(c.Text) ? c.Name : c.Text.Trim()));
    }

    internal static void Ready(CommunityDecision d, CommunityDistrict[] districts, CommunityPerson[] people, CommunityActor[] administrators)
    {
        var active = districts.Where(x => x.Active).ToArray();
        Require(d.DistrictsAtProposal.SequenceEqual(active.Select(x => x.Id).Order()), "启用小区已变化，请撤回议题并重新协商。");
        Require(d.Participants.All(p => people.Any(x => x.Id == p.Id) && active.Any(x => x.CaptainId == p.Id)), "协商人员任命已变化，请撤回议题并重新协商。");
        if(!d.JointWithAdmin) Require(d.Participants.Select(p=>p.Id).Distinct().Order().SequenceEqual(
            active.Where(x=>x.CaptainId.HasValue&&people.Any(p=>p.Id==x.CaptainId)).Select(x=>x.CaptainId!.Value).Distinct().Order()),
            "团长会议人员已变化，请撤回议题并重新协商。");
        Require(d.Participants.All(p => d.ConfirmedBy.Contains(p.Id)), "协商人员尚未全部确认一致意见。");
        if (d.JointWithAdmin) Require(d.AdminConfirmedBy.HasValue && administrators.Any(a => a.Id == d.AdminConfirmedBy), "须与当前有效管理员协商一致后执行。");
    }
}
