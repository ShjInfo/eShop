using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public class ShopApplicationDraftViewModelTests
{
    private static ShopApplicationViewModel Form(DraftService service)
    {
        var navigation=new MockNavigationService();
        return new(service,navigation,new ShopApplicationStatusViewModel(service,new ApplicationStatusTestEnvironment(),navigation));
    }
    [TestMethod]
    public async Task MissingRequiredFieldsCanBeSavedAndRestoredExactly()
    {
        var service=new DraftService(); var vm=Form(service); await vm.InitializeAsync();
        vm.Name="  草稿店  ";vm.Latitude=36.8;vm.Longitude=121.7;vm.AgreementSignerName="未签完";vm.AgreementConfirmed=true;
        vm.Logo=new("logo.png",[1,2,3]);vm.ExternalUrl="https://draft.example.com";
        await vm.SaveDraftCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.DraftSaved); Assert.HasCount(1,service.Saves); Assert.AreEqual("",service.Saves[0].Data.Phone);
        var reopened=Form(service);await reopened.InitializeAsync();
        Assert.AreEqual("https://draft.example.com",reopened.ExternalUrl);Assert.AreEqual(vm.Name,reopened.Name);Assert.AreEqual(-1,reopened.HostingIndex);Assert.AreEqual(vm.Latitude,reopened.Latitude);
        Assert.AreEqual("未签完",reopened.AgreementSignerName);Assert.IsTrue(reopened.AgreementConfirmed);Assert.IsNotNull(reopened.Logo);
        Assert.IsFalse(string.IsNullOrEmpty(reopened.DraftStatusText));
        await reopened.SubmitCommand.ExecuteAsync(null);Assert.AreEqual(0,service.Submissions);
    }
    [TestMethod]
    public async Task ReturningFromOtherPagesDoesNotOverwriteUnsavedEdits()
    {
        var service=new DraftService { Draft=new(1,DateTime.UtcNow,new(Guid.NewGuid(),Name:"saved")) };
        var vm=Form(service);await vm.InitializeAsync();vm.Name="unsaved edit";
        vm.Stop();await vm.InitializeAsync();Assert.AreEqual("unsaved edit",vm.Name);Assert.AreEqual(1,service.Loads);
    }
    [TestMethod]
    public async Task RestoredSigningDraftRetainsOldProtocolAndCanExplicitlySwitch()
    {
        var service=new DraftService { Draft=new(1,DateTime.UtcNow,new(Guid.NewGuid(),AgreementVersion:"old",AgreementName:"旧协议",AgreementSigning:new("签署人",true,[1]))) };
        var vm=Form(service);await vm.InitializeAsync();await vm.LoadOptionsAsync();
        Assert.AreEqual("旧协议",vm.AgreementName);Assert.IsNotNull(vm.AgreementSignature);Assert.IsTrue(vm.AgreementConfirmed);Assert.IsTrue(vm.HasNewerAgreement);
        vm.SwitchToLatestAgreementCommand.Execute(null);Assert.IsNull(vm.AgreementSignature);Assert.IsFalse(vm.AgreementConfirmed);
    }
    [TestMethod]
    public async Task SaveFailureKeepsLocalFieldsAndDoesNotClaimSaved()
    {
        var service=new DraftService { FailSave=true };var vm=Form(service);await vm.InitializeAsync();vm.Name="local fields";
        await vm.SaveDraftCommand.ExecuteAsync(null);Assert.IsFalse(vm.DraftSaved);Assert.AreEqual("local fields",vm.Name);Assert.IsFalse(string.IsNullOrEmpty(vm.DraftError));
    }
    [TestMethod]
    public async Task EditedFieldsShowUnsavedChangesUntilSaved()
    {
        var service=new DraftService();var vm=Form(service);await vm.InitializeAsync();Assert.IsFalse(vm.IsDraftDirty);
        vm.Name="edited";Assert.IsTrue(vm.IsDraftDirty);
        await vm.SaveDraftCommand.ExecuteAsync(null);Assert.IsFalse(vm.IsDraftDirty);
        vm.AgreementSignerName="签署人";Assert.IsTrue(vm.IsDraftDirty);
    }
    private sealed class DraftService : IShopApplicationService
    {
        public ShopApplicationDraft Draft {get;set;}=new(0,null,null);
        public List<SaveShopApplicationDraftRequest> Saves {get;}=[];
        public bool FailSave {get;init;}
        public int Loads {get;private set;}
        public int Submissions {get;private set;}
        public Task<ShopApplicationCheckResult> CheckApplicationAsync(ShopApplicationCheckRequest request,CancellationToken ct)=>Task.FromResult(new ShopApplicationCheckResult([]));
        public Task<ShopApplicationDraft> GetDraftAsync(CancellationToken ct){Loads++;return Task.FromResult(Draft);}
        public Task<ShopApplicationDraft> SaveDraftAsync(SaveShopApplicationDraftRequest request,CancellationToken ct){Saves.Add(request);if(FailSave)throw new HttpRequestException();Draft=new(Draft.Revision+1,DateTime.UtcNow,request.Data);return Task.FromResult(Draft);}
        public Task<ShopApplicationOptions> GetOptionsAsync(CancellationToken ct)=>Task.FromResult(new ShopApplicationOptions([],"template-v1","平台协议"));
        public Task<List<ShopApplicationSummary>> GetApplicationsAsync(bool review,CancellationToken ct)=>Task.FromResult(new List<ShopApplicationSummary>());
        public Task<ShopApplicationSummary> SubmitApplicationAsync(SubmitShopApplicationRequest request,CancellationToken ct){Submissions++;throw new NotSupportedException();}
        public string PublicUrl(string path)=>"http://localhost/"+path;
        public Task<string> UploadAgreementAsync(UploadShopAgreementRequest request,CancellationToken ct)=>throw new NotSupportedException();
        public Task<ShopApplicationFile> GetAgreementArchiveAsync(Guid id,string kind,CancellationToken ct)=>throw new NotSupportedException();
        public Task<ShopApplicationImage> GetApplicationImageAsync(Guid id,string kind,CancellationToken ct)=>throw new NotSupportedException();
        public Task<ShopApplicationSummary> ReviewApplicationAsync(Guid id,ReviewShopApplicationRequest request,bool approve,CancellationToken ct)=>throw new NotSupportedException();
    }
}
