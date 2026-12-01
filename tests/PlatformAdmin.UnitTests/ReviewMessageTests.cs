using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task ReviewQuestionsUseActualApplicantAndRepliesStayAssociatedAndPrivate()
    {
        var applicant="review-recipient-"+Guid.NewGuid();var sender="review-admin-"+Guid.NewGuid();
        var application=await Repository.SubmitApplicationAsync(applicant,Submit(),CancellationToken.None);
        var actor=await OwnerAsync();await using var connection=new NpgsqlConnection(ConnectionString);
        await connection.ExecuteAsync("INSERT INTO dbo.PersonRoles SELECT Id,(SELECT Id FROM dbo.CustomerRole WHERE SystemName='PlatformAdministrators' LIMIT 1) FROM dbo.Person WHERE PersonGuid=@actor ON CONFLICT DO NOTHING;",new{actor});
        await using var app=await TestAppAsync();using var client=app.GetTestClient();client.DefaultRequestHeaders.Add("X-Test-User","admin");client.DefaultRequestHeaders.Add("X-Test-Subject",sender);client.DefaultRequestHeaders.Add("X-Test-Person",actor.ToString());client.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
        var request=new SendPlatformMessage(Guid.NewGuid(),"wrong-or-old-username","审核问题","请补充材料",ApplicationId:application.Id);
        using var sent=await client.PostAsJsonAsync("/api/messages",request);Assert.AreEqual(HttpStatusCode.OK,sent.StatusCode);
        using var retried=await client.PostAsJsonAsync("/api/messages",request);Assert.AreEqual(HttpStatusCode.OK,retried.StatusCode);
        using var separateProblem=await client.PostAsJsonAsync("/api/messages",request with{Id=Guid.NewGuid(),Text="另一个问题单独发"});Assert.AreEqual(HttpStatusCode.Conflict,separateProblem.StatusCode);
        Assert.AreEqual(1,(await Repository.GetUnreadMessagesAsync(applicant,null,CancellationToken.None)).Count);
        Assert.AreEqual(0,(await Repository.GetUnreadMessagesAsync("wrong-or-old-username",null,CancellationToken.None)).Count);
        var related=await client.GetFromJsonAsync<List<PlatformMessage>>($"/api/messages/shop-applications/{application.Id}");Assert.HasCount(1,related!);Assert.AreEqual(application.Id,related![0].ApplicationId);
        var root=related.Single();await Repository.ReplyMessageAsync(root.Id,new(Guid.NewGuid(),"材料已补齐"),applicant,null,"申请人",CancellationToken.None);
        related=await client.GetFromJsonAsync<List<PlatformMessage>>($"/api/messages/shop-applications/{application.Id}");Assert.HasCount(2,related!);Assert.IsTrue(related!.All(x=>x.ApplicationId==application.Id));
        client.DefaultRequestHeaders.Remove("X-Test-Subject");client.DefaultRequestHeaders.Add("X-Test-Subject","different-admin");
        Assert.HasCount(0,(await client.GetFromJsonAsync<List<PlatformMessage>>($"/api/messages/shop-applications/{application.Id}"))!);
        client.DefaultRequestHeaders.Remove("X-Test-User");client.DefaultRequestHeaders.Add("X-Test-User","customer");
        using var forbidden=await client.GetAsync($"/api/messages/shop-applications/{application.Id}");Assert.AreEqual(HttpStatusCode.Forbidden,forbidden.StatusCode);
        using var cannotSend=await client.PostAsJsonAsync("/api/messages",request with{Id=Guid.NewGuid()});Assert.AreEqual(HttpStatusCode.Forbidden,cannotSend.StatusCode);
    }
    [TestMethod]
    public async Task MultipleLocationIssuesAreSentInOneSummaryAndConcurrentSubmissionsCannotSplitIt()
    {
        var applicant="summary-owner-"+Guid.NewGuid();var sender="summary-admin-"+Guid.NewGuid();var actor=Guid.NewGuid();
        var application=await Repository.SubmitApplicationAsync(applicant,Submit(),CancellationToken.None);
        var first=await Repository.ChangeApplicationLocationAsync(application.Id,new(Guid.NewGuid(),"入口一",31,121,"第一个位置问题",application.Location,application.Latitude,application.Longitude),sender,actor,CancellationToken.None);
        await Repository.ChangeApplicationLocationAsync(application.Id,new(Guid.NewGuid(),"入口二",32,122,"第二个位置问题",first.Location,first.Latitude,first.Longitude),sender,actor,CancellationToken.None);
        Assert.AreEqual(0,(await Repository.GetUnreadMessagesAsync(applicant,null,CancellationToken.None)).Count);
        var issues=await Repository.GetApplicationReviewIssuesAsync(application.Id,CancellationToken.None);Assert.HasCount(2,issues.LocationIssues);
        var text="本次审核问题：请补充执照\n"+string.Join("\n",issues.LocationIssues);
        async Task<int> Send(Guid id)
        {try{await Repository.SendMessageAsync(new(id,"applicant","审核问题汇总",text,ApplicationId:application.Id),sender,applicant,"平台",CancellationToken.None);return 200;}catch(ShopRegistrationException ex){return ex.StatusCode;}}
        var results=await Task.WhenAll(Send(Guid.NewGuid()),Send(Guid.NewGuid()));CollectionAssert.AreEquivalent(new[]{200,409},results);
        var delivered=(await Repository.GetMessagesAsync(applicant,null,CancellationToken.None)).Single();Assert.Contains("请补充执照",delivered.Text);Assert.Contains("第一个位置问题",delivered.Text);Assert.Contains("第二个位置问题",delivered.Text);
        Assert.AreEqual(delivered.Id,(await Repository.GetApplicationReviewIssuesAsync(application.Id,CancellationToken.None)).SentMessageId);
    }
    [TestMethod]
    public async Task EarlierIndividualMessagesRemainHistoryAndDoNotBlockNewCombinedSummary()
    {
        var owner="legacy-review-owner-"+Guid.NewGuid();var application=await Repository.SubmitApplicationAsync(owner,Submit(),CancellationToken.None);
        await using var connection=new NpgsqlConnection(ConnectionString);var oldId=Guid.NewGuid();
        await connection.ExecuteAsync("INSERT INTO dbo.PlatformPrivateMessage(Id,ThreadId,FromSubject,FromName,ToSubject,Subject,Text,ApplicationId) VALUES(@oldId,@oldId,'admin','平台',@owner,'原有单项问题','旧私信内容',@id);",new{oldId,owner,id=application.Id});
        await PlatformDatabase.InitializeAsync(Configuration,CancellationToken.None);
        Assert.IsNull((await Repository.GetApplicationReviewIssuesAsync(application.Id,CancellationToken.None)).SentMessageId);
        await Repository.SendMessageAsync(new(Guid.NewGuid(),"owner","本次审核问题汇总","汇总后的完整问题",ApplicationId:application.Id),"admin",owner,"平台",CancellationToken.None);
        var messages=await Repository.GetMessagesAsync(owner,null,CancellationToken.None);Assert.HasCount(2,messages);Assert.IsTrue(messages.Any(x=>x.Id==oldId&&x.Text=="旧私信内容"));
    }
}
