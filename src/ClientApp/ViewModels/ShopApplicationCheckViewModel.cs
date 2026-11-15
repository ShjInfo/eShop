using eShop.ClientApp.Models.Shops;

namespace eShop.ClientApp.ViewModels;

public partial class ShopApplicationViewModel
{
    private CancellationTokenSource _automaticCheck;
    private long _checkGeneration;
    private bool _checkFilesPending;
    private IReadOnlyList<ShopApplicationIssue> _fileIssues=Array.Empty<ShopApplicationIssue>();
    private static readonly HashSet<string> AttachmentFields=[nameof(Logo),nameof(BusinessLicense),nameof(Storefront),nameof(AgreementSignature),nameof(SignedAgreementFile)];
    [ObservableProperty] private IReadOnlyList<ShopApplicationIssue> _automaticIssues=Array.Empty<ShopApplicationIssue>();
    [ObservableProperty] private string _automaticCheckStatus="填写资料后，后台将自动检查；检查不代替管理员审核。";
    [ObservableProperty] private bool _isChecking;
    public bool CanCheckNow=>!IsWorking&&!IsChecking;
    public bool HasAutomaticIssues=>AutomaticIssues.Count>0;
    public bool HasAutomaticErrors=>AutomaticIssues.Any(x=>x.Severity=="error");
    private string IssueText(string field)=>string.Join("\n",AutomaticIssues.Where(x=>x.Field==field).Select(x=>x.Message).Distinct());
    public string NameIssue=>IssueText("Name");
    public string ContactNameIssue=>IssueText("ContactName");
    public string PhoneIssue=>IssueText("Phone");
    public string CategoryIdIssue=>IssueText("CategoryId");
    public string ExternalUrlIssue=>IssueText("ExternalUrl");
    public string HostingIndexIssue=>IssueText("HostingIndex");
    public string LocationIssue=>IssueText("Location");
    public string DescriptionIssue=>IssueText("Description");
    public string LogoIssue=>IssueText("Logo");
    public string BusinessLicenseIssue=>IssueText("BusinessLicense");
    public string StorefrontIssue=>IssueText("Storefront");
    public string AgreementVersionIssue=>IssueText("AgreementVersion");
    public string AgreementSignerNameIssue=>IssueText("AgreementSignerName");
    public string AgreementFilesIssue=>IssueText("AgreementFiles");
    public string AgreementConfirmedIssue=>IssueText("AgreementConfirmed");
    partial void OnIsCheckingChanged(bool value){OnPropertyChanged(nameof(CanCheckNow));CheckNowCommand.NotifyCanExecuteChanged();}

    public ShopApplicationCheckRequest CreateCheckRequest(bool files)
    {
        var data=CaptureDraft();
        if(HostingIndex!=1)data=data with{ExternalUrl=null};
        if(!files) data=data with {Logo=null,BusinessLicense=null,Storefront=null,AgreementSigning=data.AgreementSigning is { } signing ? signing with {SignaturePng=null,SignedFile=null} : null};
        return new(data,AgreementSignature is not null,SignedAgreementFile is not null,files,_draftRevision);
    }
    private void ApplyAutomaticCheck(ShopApplicationCheckResult check,bool filesChecked=true)
    {
        if(filesChecked)_fileIssues=check.Issues.Where(x=>x.Code=="file.invalid").ToArray();
        AutomaticIssues=check.Issues.Concat(_fileIssues).Distinct().ToArray();
        OnPropertyChanged(nameof(HasAutomaticIssues));OnPropertyChanged(nameof(HasAutomaticErrors));
        foreach(var field in new[]{"Name","ContactName","Phone","CategoryId","HostingIndex","ExternalUrl","Location","Description","Logo","BusinessLicense","Storefront","AgreementVersion","AgreementSignerName","AgreementFiles","AgreementConfirmed"})
            OnPropertyChanged(field+"Issue");
        var errors=AutomaticIssues.Count(x=>x.Severity=="error");
        AutomaticCheckStatus=errors>0 ? $"后台自动检查发现 {errors} 项需修改的问题。修改后会重新检查；草稿仍可保存。"
            : "后台自动检查未发现阻止提交的问题，仍需平台管理员审核。";
    }
    public void ScheduleAutomaticCheck(bool files=false)
    {
        _checkFilesPending|=files;
        _automaticCheck?.Cancel();
        var generation=++_checkGeneration;
        AutomaticCheckStatus="资料已修改，等待后台检查…";
        _automaticCheck=CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _=ExecuteAutomaticCheckAsync(_automaticCheck,generation,true);
    }
    [RelayCommand(CanExecute=nameof(CanCheckNow))]
    private Task CheckNowAsync()
    {
        _automaticCheck?.Cancel();var generation=++_checkGeneration;
        _automaticCheck=CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        return ExecuteAutomaticCheckAsync(_automaticCheck,generation,false);
    }
    private async Task ExecuteAutomaticCheckAsync(CancellationTokenSource cancellation,long generation,bool delay)
    {
        try
        {
            if(delay)await Task.Delay(600,cancellation.Token);
            cancellation.CancelAfter(TimeSpan.FromSeconds(15));
            IsChecking=true;AutomaticCheckStatus="正在由后台检查资料…";
            var files=_checkFilesPending;
            var result=await service.CheckApplicationAsync(CreateCheckRequest(files),cancellation.Token);
            if(generation!=_checkGeneration||_lifetime.IsCancellationRequested)return;
            ApplyAutomaticCheck(result,files);_checkFilesPending=false;
        }
        catch(OperationCanceledException) when(generation!=_checkGeneration||_lifetime.IsCancellationRequested) { }
        catch(Exception)
        {
            if(generation==_checkGeneration&&!_lifetime.IsCancellationRequested)
                AutomaticCheckStatus="后台检查暂未完成，请检查网络或点击“立即检查资料”重试；当前资料未被判定为检查通过，仍可保存草稿。";
        }
        finally
        {
            if(generation==_checkGeneration)IsChecking=false;
            cancellation.Dispose();
            if(ReferenceEquals(_automaticCheck,cancellation))_automaticCheck=null;
        }
    }
    private async Task ValidateBeforeSubmitAsync(CancellationToken ct)
    {
        _automaticCheck?.Cancel();++_checkGeneration;IsChecking=false;
        AutomaticCheckStatus="正在由后台复核提交资料…";
        ShopApplicationCheckResult result;
        var files=_checkFilesPending;
        try{result=await service.CheckApplicationAsync(CreateCheckRequest(files),ct);}
        catch{AutomaticCheckStatus="提交前的后台检查未完成，请重试；仍可保存草稿。";throw;}
        ApplyAutomaticCheck(result,files);if(files)_checkFilesPending=false;
        if(HasAutomaticErrors)throw new ShopApplicationValidationException(AutomaticIssues.ToList());
    }
    private void StopAutomaticCheck(){++_checkGeneration;_automaticCheck?.Cancel();IsChecking=false;}
}
