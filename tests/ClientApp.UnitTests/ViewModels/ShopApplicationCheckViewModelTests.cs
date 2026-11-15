using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public class ShopApplicationCheckViewModelTests
{
    private static ShopApplicationViewModel Form(CheckService service)
    {
        var navigation=new MockNavigationService();return new(service,navigation,new(service,new ApplicationStatusTestEnvironment(),navigation));
    }
    [TestMethod]
    public async Task ServerIssuesAppearOnFieldsAndClearAfterCorrection()
    {
        var service=new CheckService {Result=new([new("Phone","phone.format","联系电话格式有误。")])};var vm=Form(service);
        await vm.CheckNowCommand.ExecuteAsync(null);
        Assert.AreEqual("联系电话格式有误。",vm.PhoneIssue);Assert.IsTrue(vm.HasAutomaticErrors);
        service.Result=new([]);await vm.CheckNowCommand.ExecuteAsync(null);
        Assert.AreEqual("",vm.PhoneIssue);Assert.IsFalse(vm.HasAutomaticErrors);vm.Stop();
    }
    [TestMethod]
    public async Task SlowStaleResponseCannotOverwriteLatestCheck()
    {
        var service=new CheckService();var pending=new TaskCompletionSource<ShopApplicationCheckResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Next=pending.Task;var vm=Form(service);
        var first=vm.CheckNowCommand.ExecuteAsync(null);
        service.Next=null;service.Result=new([new("Name","name.invalid","最新问题")]);
        // A field change cancels the old request and schedules the latest payload.
        var applied=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(vm.NameIssue)&&vm.NameIssue=="最新问题")applied.TrySetResult();};
        vm.ScheduleAutomaticCheck();await applied.Task.WaitAsync(TimeSpan.FromSeconds(5));
        pending.SetResult(new([new("Name","name.invalid","过期问题")]));await first;
        Assert.AreEqual("最新问题",vm.NameIssue);vm.Stop();
    }
    [TestMethod]
    public async Task UnavailableCheckDoesNotClaimPassedOrBlockDraftSave()
    {
        var service=new CheckService {Fail=true};var vm=Form(service);await vm.InitializeAsync();await vm.CheckNowCommand.ExecuteAsync(null);
        StringAssert.Contains(vm.AutomaticCheckStatus,"未完成");Assert.IsTrue(vm.CanSaveDraft);vm.Stop();
    }
    [TestMethod]
    public async Task MetadataChecksAvoidRepeatedImageUploadsAndPreventInvalidSubmission()
    {
        var service=new CheckService {Result=new([new("AgreementFiles","signing.file.required","请补充签名。")])};var vm=Form(service);
        vm.Latitude = 31.2;
        vm.Longitude = 121.4;
        vm.Logo=new("logo.png",[1,2,3]);vm.AgreementSignature=[1,2];
        var metadata=vm.CreateCheckRequest(false);Assert.IsNull(metadata.Data.Logo);Assert.IsNull(metadata.Data.AgreementSigning!.SignaturePng);Assert.IsTrue(metadata.HasSignature);
        await vm.SubmitCommand.ExecuteAsync(null);Assert.AreEqual(0,service.Submissions);Assert.AreEqual("请补充签名。",vm.AgreementFilesIssue);vm.Stop();
    }
    [TestMethod]
    public async Task UnchangedBadFileRemainsFlaggedDuringLaterTextChecks()
    {
        var service=new CheckService {Result=new([new("Logo","file.invalid","图片无效")])};var vm=Form(service);
        await vm.InitializeAsync();vm.Logo=new("logo.png",[1]);await vm.CheckNowCommand.ExecuteAsync(null);
        service.Result=new([]);await vm.CheckNowCommand.ExecuteAsync(null);
        Assert.AreEqual("图片无效",vm.LogoIssue);Assert.IsTrue(vm.HasAutomaticErrors);vm.Stop();
    }
    private sealed class CheckService:IShopApplicationService
    {
        public ShopApplicationCheckResult Result{get;set;}=new([]);
        public Task<ShopApplicationCheckResult>? Next{get;set;}
        public bool Fail{get;init;}
        public int Submissions{get;private set;}
        public Task<ShopApplicationCheckResult> CheckApplicationAsync(ShopApplicationCheckRequest request,CancellationToken ct)=>Fail?Task.FromException<ShopApplicationCheckResult>(new HttpRequestException()):Next??Task.FromResult(Result);
        public Task<ShopApplicationDraft> GetDraftAsync(CancellationToken ct)=>Task.FromResult(new ShopApplicationDraft(0,null,null));
        public Task<ShopApplicationDraft> SaveDraftAsync(SaveShopApplicationDraftRequest request,CancellationToken ct)=>Task.FromResult(new ShopApplicationDraft(1,DateTime.UtcNow,request.Data));
        public Task<ShopApplicationOptions> GetOptionsAsync(CancellationToken ct)=>Task.FromResult(new ShopApplicationOptions([],"template-v1","协议"));
        public Task<List<ShopApplicationSummary>> GetApplicationsAsync(bool review,CancellationToken ct)=>Task.FromResult(new List<ShopApplicationSummary>());
        public Task<ShopApplicationSummary> SubmitApplicationAsync(SubmitShopApplicationRequest request,CancellationToken ct){Submissions++;throw new NotSupportedException();}
        public string PublicUrl(string path)=>"http://localhost/"+path;
        public Task<string> UploadAgreementAsync(UploadShopAgreementRequest request,CancellationToken ct)=>throw new NotSupportedException();
        public Task<ShopApplicationFile> GetAgreementArchiveAsync(Guid id,string kind,CancellationToken ct)=>throw new NotSupportedException();
        public Task<ShopApplicationImage> GetApplicationImageAsync(Guid id,string kind,CancellationToken ct)=>throw new NotSupportedException();
        public Task<ShopApplicationSummary> ReviewApplicationAsync(Guid id,ReviewShopApplicationRequest request,bool approve,CancellationToken ct)=>throw new NotSupportedException();
    }
}
