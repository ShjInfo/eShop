using eShop.Community;
using eShop.PlatformAdmin.API;
using eShop.ServiceDefaults;
using Microsoft.Extensions.Configuration;

namespace PlatformAdmin.UnitTests;

[TestClass]
public sealed class CommunityCaptainTests
{
    [TestMethod]
    public void CenterOnlyCommandRequiresAdminReasonAndCurrentVersionAndPreservesAppointment()
    {
        var d=District(A);var all=new[]{d};var name=d.Name;var captain=d.CaptainId;
        Denied(()=>Apply(d,A,new(){Action="center",Center=new(36,121),Text="选点"},all),403);
        Denied(()=>Apply(d,Admin,new(){Action="center",Center=new(),Text="选点"},all),400);
        Denied(()=>Apply(d,Admin,new(){Action="center",Center=new(36,121)},all),400);
        Denied(()=>CommunityCaptainRules.Apply(d,Admin,new(){Action="center",Version=d.Version+1,Center=new(36,121),Text="过期"},all,People,[Admin]));
        Apply(d,Admin,new(){Action="center",Center=new(36,121),Text="现场核实地图位置"},all);
        Assert.AreEqual(name,d.Name);Assert.AreEqual(captain,d.CaptainId);Assert.IsTrue(d.Active);
        Assert.AreEqual(36d,d.Center.Latitude);Assert.IsTrue(d.History.Any(h=>h.Action=="地图设置小区中心"&&h.Text=="现场核实地图位置"));
    }
    [TestMethod]
    public void SuggestedCenterHandlesMissingInvalidAndDateLineLocations()
    {
        Assert.IsNull(CommunityCenterCalculator.Calculate([new(),new(0,0),new(double.NaN,120),new(91,120)]));
        Assert.AreEqual(new CommunityCenter(36,121),CommunityCenterCalculator.Calculate([new(36,121)]));
        var center=CommunityCenterCalculator.Calculate([new(36,121),new(36.02,121.02)])!;
        Assert.AreEqual(36.01,center.Latitude!.Value,0.00001);Assert.AreEqual(121.01,center.Longitude!.Value,0.00001);
        var dateLine=CommunityCenterCalculator.Calculate([new(10,179),new(10,-179)])!;
        Assert.AreEqual(180,Math.Abs(dateLine.Longitude!.Value),0.00001);
        Assert.IsNull(CommunityCenterCalculator.Calculate([new(0,90),new(0,-90)]));
    }
    [TestMethod]
    public void DistrictCenterRequiresAdministratorAndFinitePairedCoordinates()
    {
        var district=District(A);
        Denied(()=>Apply(district,A,new(){Action="configure",Name=district.Name,Text="中心",Center=new(36,121)},[district]),403);
        Denied(()=>Apply(district,Admin,new(){Action="configure",Name=district.Name,Text="中心",Center=new(36,null)},[district]),400);
        Denied(()=>Apply(district,Admin,new(){Action="configure",Name=district.Name,Text="中心",Center=new(double.NaN,121)},[district]),400);
        Apply(district,Admin,new(){Action="configure",Name=district.Name,Text="设置小区中心",Center=new(36,121)},[district]);
        Assert.AreEqual(36d,district.Center.Latitude!.Value);Assert.AreEqual(121d,district.Center.Longitude!.Value);
    }
    [TestMethod]
    public void MapPromotionPolicyAndSupervisionBelongOnlyToTheAppointedTerritoryCaptain()
    {
        var d=District(A);var all=new[]{d};
        Apply(d,A,new(){Action="map-promotion-policy",MapPromotionPolicy=new(3,15)},all);
        Assert.AreEqual(3,d.MapPromotionPolicy.DisplayDays);Assert.AreEqual(15,d.MapPromotionPolicy.IntervalDays);
        Denied(()=>Apply(d,B,new(){Action="map-promotion-policy",MapPromotionPolicy=new(2,10)},all),403);
        Denied(()=>Apply(d,Admin,new(){Action="map-promotion-policy",MapPromotionPolicy=new(2,10)},all),403);
        Denied(()=>Apply(d,A,new(){Action="map-promotion-policy",MapPromotionPolicy=new(0,0)},all),400);
        Denied(()=>Apply(d,A,new(){Action="map-promotion-hide",ShopId=2,Text="其他小区"},all),403);
        Denied(()=>Apply(d,A,new(){Action="map-promotion-hide",ShopId=1,Text=""},all),400);
        Apply(d,A,new(){Action="map-promotion-hide",ShopId=1,Text="活动说明与商品不一致，待核对"},all);
        Apply(d,A,new(){Action="map-promotion-restore",ShopId=1,Text="已复核整改内容"},all);
        Assert.IsTrue(d.History.Any(h=>h.Action=="暂停街图促销"));Assert.IsTrue(d.History.Any(h=>h.Action=="恢复街图促销"));
    }
    private static readonly CommunityActor Admin = new(Guid.NewGuid(), "管理员", true);
    private static readonly CommunityActor A = new(Guid.NewGuid(), "甲团长", false), B = new(Guid.NewGuid(), "乙团长", false), C = new(Guid.NewGuid(), "丙团长", false);
    private static CommunityPerson[] People => new[] { A, B, C, Admin }.Select(a => new CommunityPerson(a.Id, a.Name)).ToArray();
    private static CommunityDistrict District(CommunityActor actor) => new() { Name = actor.Name + "小区", CaptainId = actor.Id, CaptainName = actor.Name, Shops = [1], Customers = [Guid.NewGuid()], Work = [new() { Title = "调查", Detail = "事实" }] };
    private static void Apply(CommunityDistrict d, CommunityActor actor, CommunityCommand c, CommunityDistrict[] all) => CommunityCaptainRules.Apply(d, actor, c with { Version = d.Version }, all, People, [Admin]);
    private static void Denied(Action action, int status = 409) => Assert.AreEqual(status, Assert.ThrowsExactly<ShopRegistrationException>(action).StatusCode);
    private static void Propose(CommunityDistrict d, CommunityDistrict[] all) => Apply(d, A, new() { Action = "propose", ItemId = d.Work[0].Id, Kind = "停店", ShopId = 1, Text = "证据与处置范围" }, all);

    [TestMethod]
    public void CaptainCannotReadOrMutateAnotherDistrictOrAppointSelf()
    {
        var d = District(A);
        Denied(() => CommunityCaptainRules.Scope(d, B), 403);
        Denied(() => Apply(d, A, new() { Action = "configure", Name = "越权", Text = "自我任命" }, [d]), 403);
        Denied(() => Apply(d, A, new() { Action = "create-work", Kind = "事务", Name = "越权", Text = "事实", ShopId = 99 }, [d]), 403);
        Denied(() => Apply(d, A, new() { Action = "create-work", Kind = "事务", Name = "越权", Text = "事实", PersonId = Guid.NewGuid() }, [d]), 403);
    }
    [TestMethod]
    public void OneOrTwoDistrictsRequireSeparateAdminAgreementAndNoFilingApproval()
    {
        foreach (var count in new[] { 1, 2 })
        {
            var d = District(A); var all = count == 1 ? new[] { d } : new[] { d, District(B) };
            Propose(d, all); var id = d.Decisions[0].Id;
            Denied(() => Apply(d, A, new() { Action = "execute", ItemId = id, Text = "执行" }, all));
            Apply(d, A, new() { Action = "confirm", ItemId = id, Text = "本人确认" }, all);
            Denied(() => Apply(d, A, new() { Action = "execute", ItemId = id, Text = "执行" }, all));
            Apply(d, Admin, new() { Action = "confirm", ItemId = id, Text = "管理员协商一致" }, all);
            Apply(d, A, new() { Action = "execute", ItemId = id, Text = "按决定执行" }, all);
            Assert.AreEqual("已执行", d.Decisions[0].State); Assert.IsNull(d.Decisions[0].FilingNumber);
            Denied(() => Apply(d, A, new() { Action = "execute", ItemId = id, Text = "重复执行" }, all));
        }
    }
    [TestMethod]
    public void ThreeDistrictsRequireMeetingConsensusThenFilingAndOnlyLocalCaptainExecutes()
    {
        var d = District(A); var b = District(B); b.Shops = [2]; var c = District(C); c.Shops = [3]; var all = new[] { d, b, c };
        Propose(d, all); var id = d.Decisions[0].Id;
        foreach (var actor in new[] { A, B, C }) Apply(d, actor, new() { Action = "confirm", ItemId = id, Text = "协商一致" }, all);
        Denied(() => Apply(d, Admin, new() { Action = "confirm", ItemId = id, Text = "管理员不能代团长确认" }, all), 403);
        Denied(() => Apply(d, A, new() { Action = "execute", ItemId = id, Text = "未备案" }, all));
        Apply(d, A, new() { Action = "file", ItemId = id }, all);
        Assert.AreEqual("已备案", d.Decisions[0].State); Assert.IsNotNull(d.Decisions[0].FilingNumber);
        Denied(() => Apply(d, B, new() { Action = "execute", ItemId = id, Text = "跨区执行" }, all), 403);
        Denied(() => Apply(d, Admin, new() { Action = "execute", ItemId = id, Text = "管理员替执行" }, all), 403);
        Apply(d, A, new() { Action = "execute", ItemId = id, Text = "按备案决定执行" }, all);
        Assert.AreEqual("已执行", d.Decisions[0].State);
    }
    [TestMethod]
    public void RevocationAndDistrictCountChangesInvalidateExecution()
    {
        var d = District(A); var all = new[] { d }; Propose(d, all); var id = d.Decisions[0].Id;
        Apply(d, A, new() { Action = "confirm", ItemId = id, Text = "一致" }, all);
        Apply(d, Admin, new() { Action = "confirm", ItemId = id, Text = "一致" }, all);
        Denied(() => Apply(d, A, new() { Action = "execute", ItemId = id, Text = "规模变化" }, [d, District(B), District(C)]));
        Apply(d, Admin, new() { Action = "configure", Name = d.Name, PersonId = B.Id, Text = "变更团长" }, all);
        Denied(() => Apply(d, A, new() { Action = "create-work", Kind = "事务", Name = "旧身份", Text = "事实" }, all), 403);
        Denied(() => Apply(d, B, new() { Action = "execute", ItemId = id, Text = "原协商身份失效" }, all));
        Assert.AreEqual(1, d.Work.Count);
    }
    [TestMethod]
    public void ForgedRefundTargetAndAmountAreRejectedAndRefundIsNotReportedAsPaid()
    {
        var d = District(A); var all = new[] { d };
        var input = new CommunityCommand { Action = "propose", ItemId = d.Work[0].Id, Kind = "退款裁定", ShopId = 1, Text = "退款依据", OrderReference = "ORDER-1", Amount = -1 };
        Denied(() => Apply(d, A, input, all), 400);
        Apply(d, A, input with { Amount = 12.50m }, all); var id = d.Decisions[0].Id;
        Apply(d, A, new() { Action = "confirm", ItemId = id, Text = "确认金额" }, all);
        Apply(d, Admin, new() { Action = "confirm", ItemId = id, Text = "协商一致" }, all);
        Apply(d, A, new() { Action = "execute", ItemId = id, Text = "执行裁定" }, all);
        Assert.AreEqual("待财务退款", d.Decisions[0].State); Assert.AreEqual(12.50m, d.Decisions[0].Amount);
    }
    [TestMethod]
    public void StaleUpdatesAndRemovalOfUnfinishedSubjectsAreRejected()
    {
        var d = District(A); var all = new[] { d };
        Apply(d, A, new() { Action = "create-work", Kind = "投诉", Name = "投诉", Text = "事实", ShopId = 1 }, all);
        Denied(() => CommunityCaptainRules.Apply(d, A, new() { Version = 0, Action = "notice", Kind = "通知", Name = "旧页面", Text = "内容" }, all, People, [Admin]));
        Denied(() => Apply(d, Admin, new() { Action = "shop", ShopId = 1, Active = false, Text = "移出" }, all));
        var w = d.Work.Last(); Apply(d, A, new() { Action = "work", ItemId = w.Id, State = "已办结", Text = "双方确认" }, all);
        Apply(d, A, new() { Action = "work", ItemId = w.Id, State = "办理中", Text = "新证据重开" }, all);
        Assert.AreEqual("办理中", w.State); Assert.AreEqual(3, w.Records.Count);
    }
    [TestMethod]
    public void HundredShopLimitAppliesToGroupAndTotalAcrossAppointments()
    {
        var d = District(A); d.Shops = Enumerable.Range(1, 99).ToList();
        Apply(d, Admin, new() { Action = "shop", ShopId = 100, Active = true, Text = "核对归属" }, [d]);
        Assert.HasCount(100, d.Shops);
        Denied(() => Apply(d, Admin, new() { Action = "shop", ShopId = 101, Active = true, Text = "第101家" }, [d]));
        var another = District(B); another.Shops = [101];
        Denied(() => Apply(another, Admin, new() { Action = "configure", PersonId = A.Id, Name = another.Name, Text = "不能绕过跨辖区上限" }, [d, another]));
        another.CaptainId = A.Id; another.Shops.Clear();
        Denied(() => Apply(another, Admin, new() { Action = "shop", ShopId = 101, Active = true, Text = "跨辖区第101家" }, [d, another]));
    }
    [TestMethod]
    public void OfficeRequiresLocalAuthorityValidAddressHoursAndCoordinates()
    {
        var d=District(A);
        Denied(()=>Apply(d,B,new() {Action="office",Office=new("服务站","9:00—17:00","服务电话")},[d]),403);
        Denied(()=>Apply(d,A,new() {Action="office",Office=new("服务站","9:00—17:00","服务电话",double.NaN,120)},[d]),400);
        Apply(d,A,new() {Action="office",Office=new("甲小区服务站1号","9:00—17:00","服务电话",40,120),Text="维护办公地点"},[d]);
        Assert.AreEqual("甲小区服务站1号",d.Office.Address);
    }
    [TestMethod]
    public void EvidenceValidatesContentAndDecisionKeepsOriginalEvidenceSnapshot()
    {
        var d=District(A);var id=d.Work[0].Id;
        Denied(()=>Apply(d,A,new() {Action="attach",ItemId=id,FileName="test.pdf",ContentType="application/pdf",Data=[1,2,3]},[d]),400);
        Apply(d,A,new() {Action="attach",ItemId=id,FileName="调查.pdf",ContentType="application/pdf",Data="%PDF-1.7"u8.ToArray()},[d]);
        Propose(d,[d]);Assert.HasCount(1,d.Decisions[0].Evidence);
        Apply(d,A,new() {Action="attach",ItemId=id,FileName="补充.pdf",ContentType="application/pdf",Data="%PDF-1.7"u8.ToArray()},[d]);
        Assert.HasCount(1,d.Decisions[0].Evidence);Assert.HasCount(2,d.Work[0].Files);
    }
    [TestMethod]
    public void AccountExecutionTicketIsBoundToActorTargetDecisionAndExpiry()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["CommunityCaptains:ExecutionKey"] = new string('x', 64) }).Build();
        var now = DateTimeOffset.UtcNow;
        var ticket = new CommunityAccountExecution(A.Id, B.Id, false, "决定依据", Guid.NewGuid(), now.AddMinutes(2).ToUnixTimeSeconds());
        var signature = ticket.Sign(config)!;
        Assert.IsTrue(ticket.Verify(config, signature, now));
        Assert.IsFalse((ticket with { Active = true }).Verify(config, signature, now));
        Assert.IsFalse((ticket with { Person = C.Id }).Verify(config, signature, now));
        Assert.IsFalse(ticket.Verify(config, signature, now.AddMinutes(3)));
        Assert.IsFalse(ticket.Verify(new ConfigurationBuilder().Build(), signature, now));
    }
}
