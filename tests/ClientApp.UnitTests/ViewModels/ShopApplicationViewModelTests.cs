using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public class ShopApplicationViewModelTests
{
    [TestMethod]
    public async Task MissingCoordinatesBlockSubmissionUntilMapPointIsSelected()
    {
        var service = new FakeApplications();
        var vm = Applicant(service);
        vm.Latitude = vm.Longitude = null;
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.IsEmpty(service.Submits);
        Assert.Contains("地图", vm.SubmissionError);
        vm.Latitude = 0;
        vm.Longitude = 121.4;
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.HasCount(1, service.Submits);
    }

    [TestMethod]
    public async Task MissingContactDoesNotSubmit()
    {
        var service = new FakeApplications();
        var vm = Applicant(service);
        vm.ContactName = "";
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.IsEmpty(service.Submits);
        Assert.IsFalse(string.IsNullOrEmpty(vm.Message));
    }

    [TestMethod]
    public async Task ConsentAndNameWithoutSignatureShowSubmissionError()
    {
        var service = new FakeApplications(); var vm = Applicant(service);
        vm.AgreementSignerName="签署人"; vm.AgreementConfirmed=true;
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.IsEmpty(service.Submits); Assert.IsFalse(vm.SubmissionSaved);
        Assert.AreEqual("请手写签名或上传已签署协议。",vm.SubmissionError);
        Assert.AreEqual(vm.Message,vm.SubmissionError);
    }

    [TestMethod]
    public async Task CorrectedSubmissionClearsOldErrorAndReportsSaved()
    {
        var vm = Applicant(new FakeApplications());
        vm.ContactName=""; await vm.SubmitCommand.ExecuteAsync(null);
        Assert.IsFalse(string.IsNullOrEmpty(vm.SubmissionError));
        vm.ContactName="联系人"; await vm.SubmitCommand.ExecuteAsync(null);
        Assert.AreEqual("",vm.SubmissionError); Assert.IsTrue(vm.SubmissionSaved);
    }

    [TestMethod]
    public async Task ResultNavigationFailureDoesNotClaimSavedApplicationWasRejected()
    {
        var service = new FakeApplications(); var vm = Applicant(service,new CaptureNavigation { FailNavigation=true });
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.HasCount(1,service.Submits); Assert.IsTrue(vm.SubmissionSaved); Assert.IsFalse(vm.CanSubmit);
        StringAssert.Contains(vm.SubmissionError,"申请已保存");
        StringAssert.Contains(vm.SubmissionError,"无需重复提交");
    }

    [TestMethod]
    public async Task HostingChoiceIsRequired()
    {
        var service = new FakeApplications();
        var vm = Applicant(service);
        vm.HostingIndex = -1;
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.IsEmpty(service.Submits);
        Assert.AreEqual("请选择服务器承载方式。",vm.Message);
    }

    [TestMethod]
    public async Task AgreementSigningIsIncludedAndRequiresExplicitConsent()
    {
        var service = new FakeApplications(); var vm = Applicant(service);
        vm.AgreementSignerName="签署人"; vm.AgreementSignature=[1,2,3];
        await vm.SubmitCommand.ExecuteAsync(null); Assert.IsEmpty(service.Submits);
        vm.AgreementConfirmed=true;
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.AreEqual("签署人",service.Submits.Single().AgreementSigning?.SignerName);
        Assert.IsTrue(service.Submits.Single().AgreementSigning?.Confirmed == true);
    }

    [TestMethod]
    public void EditingSigningFilesRevokesConsentAndClearRemovesDraft()
    {
        var vm = Applicant(new FakeApplications());
        vm.AgreementSignature=[1]; vm.AgreementSignerName="签署人"; vm.AgreementConfirmed=true;
        vm.SignedAgreementFile=new("signed.pdf",[2],"application/pdf"); Assert.IsFalse(vm.AgreementConfirmed);
        vm.AgreementConfirmed=true; vm.AgreementSignerName="另一个人"; Assert.IsFalse(vm.AgreementConfirmed);
        vm.ClearAgreementSigningCommand.Execute(null);
        Assert.IsNull(vm.CreateAgreementSigning()); Assert.IsNull(vm.AgreementSignature); Assert.IsNull(vm.SignedAgreementFile);
    }

    [TestMethod]
    public async Task AgreementVersionChangeRequiresNewSigning()
    {
        var service = new FakeApplications(); var vm = Applicant(service);
        await vm.InitializeAsync();
        vm.AgreementSignerName="签署人"; vm.AgreementSignature=[1]; vm.AgreementConfirmed=true;
        service.Options=new([],"new-version","新版协议");
        await vm.LoadOptionsAsync();
        Assert.IsNull(vm.AgreementSignature); Assert.IsNull(vm.SignedAgreementFile); Assert.IsFalse(vm.AgreementConfirmed);
        Assert.IsFalse(string.IsNullOrEmpty(vm.AgreementSigningMessage));
    }

    [TestMethod]
    public async Task SelectedImagesAreSentWithApplicationAndCanBeRemoved()
    {
        var service = new FakeApplications();
        var vm = Applicant(service);
        var logo = new ShopApplicationImage("logo.png",[1,2,3]);
        var license = new ShopApplicationImage("license.png",[4,5]);
        vm.Logo=logo; vm.BusinessLicense=license; vm.Storefront=new("front.jpg",[6,7]);
        vm.RemoveImageCommand.Execute("storefront");
        Assert.IsNull(vm.Storefront);
        Assert.AreEqual("未选择门面照",vm.StorefrontFileName);
        await vm.SubmitCommand.ExecuteAsync(null);
        var request = service.Submits.Single();
        Assert.AreSame(logo,request.Logo); Assert.AreSame(license,request.BusinessLicense); Assert.IsNull(request.Storefront);
    }

    [TestMethod]
    public async Task SubmittedApplicationAppearsAndDisablesDuplicateSubmission()
    {
        var service = new FakeApplications();
        var vm = Applicant(service);
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.HasCount(1, vm.Applications);
        Assert.IsFalse(vm.CanSubmit);
        Assert.IsFalse(vm.IsWorking);
    }

    [TestMethod]
    public async Task NetworkRetryReusesApplicationId()
    {
        var service = new FakeApplications { FailSubmit = true };
        var vm = Applicant(service);
        await vm.SubmitCommand.ExecuteAsync(null);
        service.FailSubmit = false;
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.AreEqual(service.Submits[0].Id, service.Submits[1].Id);
        Assert.HasCount(1, vm.Applications);
    }

    [TestMethod]
    public async Task RefreshRecoversPendingRequestAndBlocksResubmission()
    {
        var service = new FakeApplications();
        service.Rows.Add(Application(0));
        var vm = Applicant(service);
        await vm.InitializeAsync();
        Assert.IsFalse(vm.CanSubmit);
        Assert.HasCount(1, vm.Applications);
        Assert.IsFalse(service.LastForReview);
    }

    [TestMethod]
    public async Task RejectedApplicationShowsReasonAndAllowsNewSubmission()
    {
        var service = new FakeApplications();
        service.Rows.Add(Application(3) with { ReviewNote = "请补齐经营资料" });
        var vm = Applicant(service);
        await vm.InitializeAsync();
        Assert.IsTrue(vm.CanSubmit);
        Assert.AreEqual("请补齐经营资料", vm.Applications[0].ReviewText);
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.AreNotEqual(service.Rows[1].Id, service.Submits[0].Id);
    }

    [TestMethod]
    public async Task RejectRequiresReason()
    {
        var service = new FakeApplications();
        var vm = Reviewer(service, Application(0));
        await vm.RejectCommand.ExecuteAsync(null);
        Assert.AreEqual(0, service.Reviews);
        Assert.IsFalse(string.IsNullOrEmpty(vm.ErrorMessage));
    }

    [TestMethod]
    public async Task ApprovalUsesApplicantAndRegistrationFields()
    {
        var service = new FakeApplications();
        var application = Application(0);
        var vm = Reviewer(service, application);
        vm.OwnerGlobalPersonId="";vm.Url="";
        await vm.ApproveCommand.ExecuteAsync(null);
        Assert.AreEqual(application.Id, service.ReviewedId);
        Assert.AreEqual("测试店", service.LastReview?.Shop?.Name);
        Assert.AreEqual(Guid.Empty,service.LastReview?.Shop?.OwnerGlobalPersonId);
        Assert.IsTrue(vm.CanContinue);
        Assert.IsFalse(vm.CanApprove);
    }

    [TestMethod]
    public async Task AuthorizationRetryDoesNotRequestAnotherRegistration()
    {
        var service = new FakeApplications();
        var vm = Reviewer(service, Application(1) with { ShopId = 12 });
        await vm.ApproveCommand.ExecuteAsync(null);
        Assert.IsNull(service.LastReview?.Shop);
        Assert.IsTrue(vm.CanContinue);
        Assert.AreEqual(12, vm.SelectedApplication.ShopId);
    }

    [TestMethod]
    public async Task ContinueNavigatesToLinkedShop()
    {
        var service = new FakeApplications();
        var navigation = new CaptureNavigation();
        var vm = new ShopApplicationReviewViewModel(service, service, navigation)
        { SelectedApplication = Application(2) with { ShopId = 12,DatabaseProvisioningStatus=2,DatabaseName="shop_db" } };
        await vm.ContinueCommand.ExecuteAsync(null);
        Assert.AreEqual("ShopRegistration", navigation.Route);
        Assert.AreEqual(12, navigation.ShopId);
    }

    [TestMethod]
    public async Task LostApprovalResponseRefreshesAuthorizationPendingState()
    {
        var service = new FakeApplications { FailReview = true };
        var pending = Application(0);
        service.Rows.Add(pending with { Status = 1, ShopId = 12 });
        var vm = Reviewer(service, pending);
        await vm.ApproveCommand.ExecuteAsync(null);
        Assert.AreEqual((byte)1, vm.SelectedApplication.Status);
        Assert.IsFalse(vm.CanEditReview);
        Assert.IsTrue(vm.CanApprove);
        Assert.IsTrue(service.LastForReview);
    }

    [TestMethod]
    public void ShopIsOnlyAvailableWhenDatabaseIsPresent()
    {
        var application = Application(2) with { DatabaseProvisioningStatus = 2 };
        Assert.AreEqual("审核通过，等待平台确认初始化结果", application.StatusText);
        Assert.AreEqual("店铺已开通，重新打开应用即可同步管理权限", (application with { DatabaseName = "shop12" }).StatusText);
    }

    private static ShopApplicationSummary Application(byte status) => new(Guid.NewGuid(), "applicant", "测试店", "联系人", "123456789", "说明",
        status, null, Guid.NewGuid(), null, DateTime.UtcNow, null, 0, null);

    [TestMethod]
    public async Task SubmitIncludesSelectedLocationCategoryHostingAndAgreement()
    {
        var service = new FakeApplications();
        var vm = Applicant(service);
        await vm.InitializeAsync();
        vm.SelectedCategory = new ApplicationCategoryOption(1,"测试分类");
        vm.Location = "测试位置"; vm.Latitude = 31.2; vm.Longitude = 121.4; vm.HostingIndex = 1;
        await vm.SubmitCommand.ExecuteAsync(null);
        var request = service.Submits.Single();
        Assert.AreEqual(1,request.CategoryId);
        Assert.AreEqual("测试位置",request.Location);
        Assert.AreEqual(31.2,request.Latitude);
        Assert.AreEqual(121.4,request.Longitude);
        Assert.AreEqual("self",request.HostingMode);
        Assert.AreEqual("template-v1",request.AgreementVersion);
    }

    [TestMethod]
    public void SelfHostedApplicationCannotContinuePlatformProvisioning()
    {
        var application = Application(2) with { ShopId=12, HostingMode="self" };
        Assert.IsFalse(application.CanContinue);
        Assert.AreEqual("审核通过，请下载安装包在本机安装",application.StatusText);
    }

    [TestMethod]
    public void SelectedLocationCanBeCleared()
    {
        var vm = Applicant(new FakeApplications());
        vm.Location = "测试位置"; vm.Latitude=31.2; vm.Longitude=121.4;
        vm.ClearLocationCommand.Execute(null);
        Assert.AreEqual("",vm.Location); Assert.IsNull(vm.Latitude); Assert.IsNull(vm.Longitude);
    }
    private static ShopApplicationViewModel Applicant(FakeApplications service, INavigationService? navigation = null)
    {
        navigation ??= new MockNavigationService();
        return new ShopApplicationViewModel(service, navigation,
            new ShopApplicationStatusViewModel(service, new ApplicationStatusTestEnvironment(), navigation))
        { Name = "测试店", ContactName = "联系人", Phone = "123456789", HostingIndex = 0, Latitude = 31.2, Longitude = 121.4 };
    }

    [TestMethod]
    public async Task SubmissionReplacesFormWithResultAndUpdatesProfileEntry()
    {
        var service = new FakeApplications();
        var navigation = new CaptureNavigation();
        var status = new ShopApplicationStatusViewModel(service, new ApplicationStatusTestEnvironment(), navigation);
        await status.InitializeAsync();
        var vm = new ShopApplicationViewModel(service, navigation, status)
        { Name = "测试店", ContactName = "联系人", Phone = "123456789", HostingIndex = 0, Latitude = 31.2, Longitude = 121.4 };
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.AreEqual("../ShopApplicationResult", navigation.Route);
        Assert.AreEqual("我的申请", status.EntryTitle);
        Assert.HasCount(1, status.Applications);
    }

    [TestMethod]
    public async Task ReapplicationReturnsToExistingResultPage()
    {
        var navigation = new CaptureNavigation();
        var vm = Applicant(new FakeApplications(), navigation);
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["returnToResults"] = true });
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.AreEqual("..", navigation.Route);
    }

    [TestMethod]
    public async Task OpeningFormWithPendingApplicationShowsResultInstead()
    {
        var service = new FakeApplications();
        service.Rows.Add(Application(0));
        var navigation = new CaptureNavigation();
        await Applicant(service, navigation).InitializeAsync();
        Assert.AreEqual("../ShopApplicationResult", navigation.Route);
        Assert.IsEmpty(service.Submits);
    }
    [TestMethod]
    public async Task ReviewNamesMapToIdsAndPickerReturnPreservesInputs()
    {
        var service=new FakeApplications();
        var vm=Reviewer(service,Application(0) with{CategoryId=1,Description="申请中的店铺介绍\n第二行"});
        Assert.AreEqual("测试分类",vm.CategoryDisplayText);
        Assert.AreEqual("默认仓储",vm.StorageDisplayText);
        Assert.AreEqual("申请中的店铺介绍\n第二行",vm.ShortDescription);
        Assert.AreEqual("",vm.FullDescription);
        vm.Name="修改店名";
        vm.OpenReferencePicker();vm.CloseReferencePicker();
        await vm.InitializeAsync();
        Assert.AreEqual("修改店名",vm.Name);
        await vm.ApproveCommand.ExecuteAsync(null);
        Assert.AreEqual("申请中的店铺介绍\n第二行",service.LastReview?.Shop?.ShortDescription);
        Assert.AreEqual("",service.LastReview?.Shop?.FullDescription);
        Assert.AreEqual(0,service.LastReview?.Shop?.AddressId);
        Assert.AreEqual(1,service.LastReview?.Shop?.ShopCategoryId);
    }
    [TestMethod]
    public async Task ReviewUsesExistingApplicationLocationWithoutExtraAddressChoice()
    {
        var service=new FakeApplications();service.Rows.Add(Application(0) with{CategoryId=1,Location="已审核的店铺位置"});
        var vm=new ShopApplicationReviewViewModel(service,service,new MockNavigationService());
        await vm.InitializeAsync();vm.SelectedApplication=service.Rows[0];vm.Url="test";
        Assert.AreEqual("测试分类",vm.CategoryDisplayText);Assert.AreEqual("默认仓储",vm.StorageDisplayText);
        Assert.AreEqual("已审核的店铺位置",vm.LocationText);
        Assert.AreEqual("",vm.AddressId);
        await vm.ApproveCommand.ExecuteAsync(null);
        Assert.AreEqual(1,service.Reviews);Assert.AreEqual(0,service.LastReview?.Shop?.AddressId);
    }

    private static ShopApplicationReviewViewModel Reviewer(FakeApplications service, ShopApplicationSummary application,IDialogService? dialogs=null)
    {
        var vm = new ShopApplicationReviewViewModel(service, service, new MockNavigationService(),dialogs:dialogs);
        vm.InitializeAsync().GetAwaiter().GetResult();
        vm.SelectedApplication=application;
        vm.Applications.Add(application);
        vm.OwnerGlobalPersonId = Guid.NewGuid().ToString();
        vm.ShopCategoryId = vm.StorageId = vm.AddressId = "1";
        vm.Url = "test-shop";
        return vm;
    }

    [TestMethod]
    public async Task ReviewLocationRetryPreservesRequestAndExistingRegistrationInputs()
    {
        var service=new FakeApplications();service.Rows.Add(Application(0) with{Location="原位置",Latitude=31,Longitude=121});
        var vm=new ShopApplicationReviewViewModel(service,service,new MockNavigationService(),service);await vm.InitializeAsync();vm.SelectedApplication=service.Rows[0];
        vm.Name="审核时调整的店名";vm.StorageId="2";vm.ReviewNote="尚未提交的审核说明";
        vm.IsLocationMapOpen=true;await vm.InitializeAsync();Assert.AreEqual("审核时调整的店名",vm.Name);vm.IsLocationMapOpen=false;
        vm.LocationLatitude=31.1;vm.LocationLongitude=121.1;vm.LocationChangeReason="门面入口核对";
        service.FailLocation=true;await vm.SaveLocationCommand.ExecuteAsync(null);Assert.IsFalse(string.IsNullOrEmpty(vm.ErrorMessage));
        service.FailLocation=false;await vm.SaveLocationCommand.ExecuteAsync(null);
        Assert.AreEqual(service.Locations[0].Id,service.Locations[1].Id);Assert.AreEqual(31.1,vm.SelectedApplication.Latitude);
        Assert.AreEqual("审核时调整的店名",vm.Name);Assert.AreEqual("2",vm.StorageId);Assert.AreEqual("尚未提交的审核说明",vm.ReviewNote);
        Assert.Contains("私信",vm.Message);
        vm.SelectedApplication=vm.SelectedApplication with{Status=2};Assert.IsTrue(vm.CanViewLocation);Assert.IsFalse(vm.CanEditLocation);
    }
    [TestMethod]
    public async Task LocationChangeRequiresExplanationBeforeSending()
    {
        var service=new FakeApplications();service.Rows.Add(Application(0) with{Latitude=31,Longitude=121});
        var vm=new ShopApplicationReviewViewModel(service,service,new MockNavigationService(),service);await vm.InitializeAsync();vm.SelectedApplication=service.Rows[0];
        vm.LocationLatitude=32;await vm.SaveLocationCommand.ExecuteAsync(null);Assert.HasCount(0,service.Locations);Assert.Contains("修改说明",vm.ErrorMessage);
        vm.LocationChangeReason="入口核对";vm.LocationLatitude=31;await vm.SaveLocationCommand.ExecuteAsync(null);Assert.HasCount(0,service.Locations);Assert.Contains("未变化",vm.Message);
    }
    [TestMethod]
    public async Task ReviewMessageLinkCarriesApplicantAndQuestionsAndReturnPreservesUnsavedReview()
    {
        var service=new FakeApplications();service.Rows.Add(Application(0) with{ApplicantUserName="test-a"});var navigation=new CaptureNavigation();
        var vm=new ShopApplicationReviewViewModel(service,service,navigation,service);await vm.InitializeAsync();vm.SelectedApplication=service.Rows[0];
        vm.Name="未提交店名";vm.StorageId="7";vm.ReviewNote="请补充营业执照";vm.LocationChangeReason="请核对入口";vm.LocationLatitude=31.2;vm.LocationLongitude=121.4;
        await vm.WriteReviewMessageCommand.ExecuteAsync(null);Assert.AreEqual("Notifications",navigation.Route);
        var context=(ReviewMessageContext)navigation.Parameters!["reviewMessageContext"];
        Assert.AreEqual(vm.SelectedApplication.Id,context.ApplicationId);Assert.AreEqual("test-a",context.ApplicantName);Assert.Contains("请补充营业执照",context.ReviewText);Assert.Contains("请核对入口",context.ReviewText);
        Assert.IsTrue(vm.IsReviewMessageOpen);await vm.InitializeAsync();Assert.IsFalse(vm.IsReviewMessageOpen);
        Assert.AreEqual("未提交店名",vm.Name);Assert.AreEqual("7",vm.StorageId);Assert.AreEqual("请补充营业执照",vm.ReviewNote);Assert.AreEqual(31.2,vm.LocationLatitude);
    }
    private sealed class FakeApplications : IShopApplicationService, IShopRegistrationService, IShopApplicationLocationService, IShopReviewOptionsService
    {
        public List<string> LocationIssues {get;}=[];
        public Task<ApplicationReviewIssues> GetApplicationReviewIssuesAsync(Guid id,CancellationToken ct)=>Task.FromResult(new ApplicationReviewIssues(id,LocationIssues.ToArray(),null));
        public bool FailLocation {get;set;}
        public List<ChangeApplicationLocation> Locations {get;}=[];
        public Task<ShopApplicationSummary> ChangeApplicationLocationAsync(Guid id,ChangeApplicationLocation request,CancellationToken ct)
        {
            Locations.Add(request);if(FailLocation)throw new HttpRequestException();
            LocationIssues.Add("位置修改说明："+request.Reason);
            var row=Rows.Single(x=>x.Id==id);var updated=row with{Location=request.Location,Latitude=request.Latitude,Longitude=request.Longitude};Rows[Rows.IndexOf(row)]=updated;
            return Task.FromResult(updated);
        }
        public Task<ShopApplicationCheckResult> CheckApplicationAsync(ShopApplicationCheckRequest request,CancellationToken ct)=>Task.FromResult(new ShopApplicationCheckResult([]));
        public Task<ShopApplicationDraft> GetDraftAsync(CancellationToken ct) => Task.FromResult(new ShopApplicationDraft(0,null,null));
        public Task<ShopApplicationDraft> SaveDraftAsync(SaveShopApplicationDraftRequest request,CancellationToken ct) => throw new NotSupportedException();
        public Task<ShopApplicationFile> GetAgreementArchiveAsync(Guid id,string kind,CancellationToken ct) => throw new NotSupportedException();
        public Task<ShopApplicationImage> GetApplicationImageAsync(Guid id,string kind,CancellationToken ct) => throw new NotSupportedException();
        public ShopApplicationOptions Options { get; set; } = new([],"template-v1","协议模板");
        public Task<ShopApplicationOptions> GetOptionsAsync(CancellationToken ct) => Task.FromResult(Options);
        public string PublicUrl(string path) => "http://localhost/"+path;
        public Task<string> UploadAgreementAsync(UploadShopAgreementRequest request,CancellationToken ct) => throw new NotSupportedException();
        public ShopReviewOptions ReviewOptions {get;set;}=new([new(1,"测试分类")],[new(1,"默认仓储")]);
        public Task<ShopReviewOptions> GetShopReviewOptionsAsync(CancellationToken ct)=>Task.FromResult(ReviewOptions);
        public List<ShopApplicationSummary> Rows { get; } = new();
        public List<SubmitShopApplicationRequest> Submits { get; } = new();
        public bool FailSubmit { get; set; }
        public bool FailReview { get; init; }
        public bool LastForReview { get; private set; }
        public Guid ReviewedId { get; private set; }
        public int Reviews { get; private set; }
        public ReviewShopApplicationRequest? LastReview { get; private set; }
        public Task<List<ShopApplicationSummary>> GetApplicationsAsync(bool forReview, CancellationToken ct)
        { LastForReview = forReview; return Task.FromResult(Rows.ToList()); }
        public Task<ShopApplicationSummary> SubmitApplicationAsync(SubmitShopApplicationRequest request, CancellationToken ct)
        {
            Submits.Add(request);
            if (FailSubmit) throw new HttpRequestException("timeout");
            var result = Application(0) with { Id = request.Id };
            Rows.Insert(0, result);
            return Task.FromResult(result);
        }
        public Task<ShopApplicationSummary> ReviewApplicationAsync(Guid id, ReviewShopApplicationRequest request, bool approve, CancellationToken ct)
        {
            Reviews++; ReviewedId = id; LastReview = request;
            if (FailReview) throw new HttpRequestException("timeout");
            return Task.FromResult(Application(approve ? (byte)2 : (byte)3) with { Id = id, ShopId = approve ? 12 : null });
        }
        public Task<List<PlatformShopSummary>> GetShopsAsync(CancellationToken ct) => Task.FromResult(new List<PlatformShopSummary>());
        public int ProvisionCalls {get;private set;}
        public bool FailProvision {get;set;}
        public byte ProvisioningStatus {get;set;}
        public Task<PlatformShopSummary> GetShopAsync(int id,CancellationToken ct)
            =>Task.FromResult(new PlatformShopSummary(id,"测试店",1,Guid.NewGuid(),ProvisioningStatus==2?"shop_db":null,ProvisioningStatus,true));
        public Task<PlatformShopSummary> RegisterAsync(RegisterShopRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<ShopProvisioningStart> ProvisionAsync(int id,CancellationToken ct)
        {
            ProvisionCalls++;
            if(FailProvision)throw new HttpRequestException("连接中断");
            ProvisioningStatus=1;
            return Task.FromResult(new ShopProvisioningStart(id,1,true,"已启动"));
        }
    }

    [TestMethod]
    public async Task ApprovalPromptsAndDecliningKeepsInitializationPending()
    {
        var service=new FakeApplications();var dialogs=new InitializationDialogs(false);
        var vm=Reviewer(service,Application(0),dialogs);
        await vm.ApproveCommand.ExecuteAsync(null);
        Assert.AreEqual(1,dialogs.Calls);Assert.AreEqual(0,service.ProvisionCalls);
        Assert.AreEqual((byte)2,vm.SelectedApplication.Status);Assert.IsTrue(vm.CanContinue);
        Assert.Contains("必需步骤",vm.Message);
        dialogs.Accept=true;
        await vm.ContinueCommand.ExecuteAsync(null);
        Assert.AreEqual(2,dialogs.Calls);Assert.AreEqual(1,service.ProvisionCalls);
        Assert.AreEqual((byte)1,vm.SelectedApplication.DatabaseProvisioningStatus);
    }
    [TestMethod]
    public async Task ApprovalAcceptStartsImmediatelyAndFailureKeepsApproval()
    {
        var service=new FakeApplications();var vm=Reviewer(service,Application(0),new InitializationDialogs(true));
        await vm.ApproveCommand.ExecuteAsync(null);
        Assert.AreEqual(1,service.ProvisionCalls);Assert.AreEqual((byte)1,vm.SelectedApplication.DatabaseProvisioningStatus);
        var failed=new FakeApplications{FailProvision=true};
        var retry=Reviewer(failed,Application(0),new InitializationDialogs(true));
        await retry.ApproveCommand.ExecuteAsync(null);
        Assert.AreEqual((byte)2,retry.SelectedApplication.Status);
        Assert.AreEqual(1,failed.ProvisionCalls);Assert.IsFalse(string.IsNullOrEmpty(retry.ErrorMessage));
        Assert.IsTrue(retry.CanContinue);
    }
    [TestMethod]
    public async Task ApplicantExternalRouteIsOptionalAndSubmittedOnlyForSelfHosting()
    {
        var service=new FakeApplications();var vm=Applicant(service,new CaptureNavigation());
        vm.HostingIndex=1;vm.ExternalUrl=" https://self.example.com/shop ";
        Assert.IsTrue(vm.IsSelfHosted);
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.AreEqual("https://self.example.com/shop",service.Submits.Single().ExternalUrl);
        var platform=new FakeApplications();var form=Applicant(platform,new CaptureNavigation());
        form.HostingIndex=0;form.ExternalUrl="https://unused.example.com";
        Assert.IsFalse(form.IsSelfHosted);Assert.IsNull(form.CreateCheckRequest(false).Data.ExternalUrl);
        await form.SubmitCommand.ExecuteAsync(null);
        Assert.IsNull(platform.Submits.Single().ExternalUrl);
    }
    [TestMethod]
    public async Task RejectionDoesNotPromptForInitialization()
    {
        var dialogs=new InitializationDialogs(true);var service=new FakeApplications();var vm=Reviewer(service,Application(0),dialogs);
        vm.ReviewNote="资料不足";await vm.RejectCommand.ExecuteAsync(null);
        Assert.AreEqual(0,dialogs.Calls);Assert.AreEqual(0,service.ProvisionCalls);
    }
    private sealed class InitializationDialogs(bool accept):IDialogService
    {
        public bool Accept {get;set;}=accept;
        public int Calls {get;private set;}
        public Task ShowAlertAsync(string message,string title,string buttonLabel)=>Task.CompletedTask;
        public Task<bool> ShowConfirmationAsync(string message,string title,string yes,string no)
        {Calls++;Assert.Contains("初始化店铺装修包",title);return Task.FromResult(Accept);}
    }

    private sealed class CaptureNavigation : INavigationService
    {
        public bool FailNavigation { get; init; }
        public string? Route { get; private set; }
        public object? ShopId { get; private set; }
        public IDictionary<string,object>? Parameters {get;private set;}
        public Task InitializeAsync() => Task.CompletedTask;
        public void SetAuthenticationState(bool isAuthenticated) { }
        public Task NavigateToAsync(string route, IDictionary<string, object>? routeParameters = null)
        { Route = route;Parameters=routeParameters; ShopId = routeParameters is not null&&routeParameters.TryGetValue("shopId",out var shopId)?shopId:null; return FailNavigation ? Task.FromException(new InvalidOperationException("navigation failed")) : Task.CompletedTask; }
        public Task PopAsync() => Task.CompletedTask;
    }
}
