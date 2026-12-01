using Dapper;
using eShop.Festivals;
using eShop.PlatformAdmin.API;
using Npgsql;
namespace PlatformAdmin.UnitTests;
public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task FestivalSeedDraftPublishConflictAndRestartPreserveThePublishedVersion()
    {
        var ct=CancellationToken.None;
        var initial=await Repository.ReadFestivals(ct);
        Assert.HasCount(27,initial);Assert.IsTrue(initial.All(x=>x.Revision==1&&x.Published is not null));
        var winter=initial.Single(x=>x.Draft.Name=="冬至");Assert.AreEqual(new DateOnly(2026,12,22),winter.Draft.Date);
        var actor=Guid.NewGuid();
        var draft=await Repository.SaveFestival(winter.Draft.Id,new(winter.Revision,winter.Draft with{Headline="一碗暖意，共度冬至",ChangePlatformMark=true,ChangeStreetScene=true}),actor,ct);
        Assert.AreNotEqual(draft.Draft.Headline,draft.Published!.Headline);Assert.AreEqual(2,draft.Revision);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.SaveFestival(winter.Draft.Id,new(1,winter.Draft,true),actor,ct));
        var published=await Repository.SaveFestival(draft.Draft.Id,new(draft.Revision,draft.Draft,true),actor,ct);
        Assert.AreEqual(published.Draft,published.Published);Assert.AreEqual(3,published.Revision);
        await PlatformDatabase.InitializeAsync(Configuration,ct);
        var restored=(await Repository.ReadFestivals(ct)).Single(x=>x.Draft.Id==winter.Draft.Id);
        Assert.AreEqual(published.Draft,restored.Draft);Assert.AreEqual(published.Published,restored.Published);Assert.AreEqual(published.Revision,restored.Revision);
        Assert.IsLessThan(1d,Math.Abs((published.UpdatedOnUtc-restored.UpdatedOnUtc).TotalMilliseconds));
        await using var db=new NpgsqlConnection(ConnectionString);
        Assert.AreEqual(2,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.platformfestivalaudit WHERE festivalid=@id",new{id=winter.Draft.Id}));
    }
}
