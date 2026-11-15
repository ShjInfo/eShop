using eShop.ClientApp.Models.Shops;

namespace eShop.ClientApp.ViewModels;

public partial class ShopApplicationViewModel
{
    private bool _draftLoaded;
    private long? _draftRevision;
    private Guid _draftSaveId;
    private bool _preserveDraftAgreement;
    private string _latestAgreementVersion;
    private string _latestAgreementName;
    [ObservableProperty] private string _draftStatusText = "";
    [ObservableProperty] private string _draftError = "";
    [ObservableProperty] private bool _draftSaved;
    [ObservableProperty] private bool _hasNewerAgreement;
    [ObservableProperty] private bool _isDraftDirty;
    private static readonly HashSet<string> DraftFields = [nameof(Name),nameof(ContactName),nameof(Phone),nameof(Description),nameof(SelectedCategory),nameof(Location),nameof(Latitude),nameof(Longitude),nameof(HostingIndex),nameof(ExternalUrl),nameof(Logo),nameof(BusinessLicense),nameof(Storefront),nameof(AgreementName),nameof(AgreementSignerName),nameof(AgreementConfirmed),nameof(AgreementSignature),nameof(SignedAgreementFile)];
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_draftLoaded && !IsWorking && e.PropertyName is { } name && DraftFields.Contains(name))
        {
            IsDraftDirty=true;
            ScheduleAutomaticCheck(AttachmentFields.Contains(name));
        }
    }
    public bool CanSaveDraft => !IsWorking && !SubmissionSaved && !Applications.Any(x=>x.Status is 0 or 1);

    public ShopApplicationDraftData CaptureDraft() => new(_requestId,Name ?? "",ContactName ?? "",Phone ?? "",Description ?? "",SelectedCategory?.Id,SelectedCategory?.Name,
        Location ?? "",Latitude,Longitude,HostingIndex,_agreementVersion,AgreementName,Logo,BusinessLicense,Storefront,
        new ShopAgreementSigning(AgreementSignerName ?? "",AgreementConfirmed,AgreementSignature,SignedAgreementFile),ExternalUrl);

    private async Task LoadDraftOnceAsync(CancellationToken ct)
    {
        if (_draftLoaded || Applications.Any(x=>x.Status is 0 or 1)) return;
        var draft = await service.GetDraftAsync(ct);
        _draftRevision = draft.Revision; _draftLoaded = true;
        if (draft.Data is not { } data) return;
        RestoreDraft(data);
        IsDraftDirty=false;
        DraftStatusText = $"已恢复后台草稿（{draft.UpdatedOnUtc?.ToLocalTime():yyyy-MM-dd HH:mm}），可继续填写。";
    }

    private void RestoreDraft(ShopApplicationDraftData data)
    {
        _requestId=data.RequestId;
        Name=data.Name ?? ""; ContactName=data.ContactName ?? ""; Phone=data.Phone ?? ""; Description=data.Description ?? "";
        SelectedCategory=data.CategoryId is int category ? Categories.FirstOrDefault(x=>x.Id==category) ?? new(category,data.CategoryName ?? $"分类 {category}") : null;
        Location=data.Location ?? ""; Latitude=data.Latitude; Longitude=data.Longitude; HostingIndex=data.HostingIndex;ExternalUrl=data.ExternalUrl??"";
        Logo=data.Logo; BusinessLicense=data.BusinessLicense; Storefront=data.Storefront;
        AgreementSignerName=data.AgreementSigning?.SignerName ?? "";
        AgreementSignature=data.AgreementSigning?.SignaturePng; SignedAgreementFile=data.AgreementSigning?.SignedFile;
        AgreementConfirmed=data.AgreementSigning?.Confirmed ?? false;
        if (!string.IsNullOrEmpty(data.AgreementVersion))
        {
            _agreementVersion=data.AgreementVersion; AgreementName=data.AgreementName ?? AgreementName;
            _preserveDraftAgreement=true;
            HasNewerAgreement=!string.IsNullOrEmpty(_latestAgreementVersion) && _latestAgreementVersion!=_agreementVersion;
            if (HasNewerAgreement) AgreementSigningMessage="平台已有新版协议，已保留草稿中的原协议和签署资料。";
        }
    }

    [RelayCommand(CanExecute=nameof(CanOperate))]
    private void SwitchToLatestAgreement()
    {
        if (string.IsNullOrEmpty(_latestAgreementVersion)) return;
        ClearAgreementSigning(); _agreementVersion=_latestAgreementVersion; AgreementName=_latestAgreementName;
        _preserveDraftAgreement=false; HasNewerAgreement=false;
        AgreementSigningMessage="已切换新版协议，请重新签署或上传已签文件，并保存草稿。";
    }

    [RelayCommand(CanExecute=nameof(CanSaveDraft))]
    private async Task SaveDraftAsync()
    {
        DraftError=""; DraftSaved=false;
        await RunAsync(async ct =>
        {
            if (!_draftLoaded)
            {
                var existing = await service.GetDraftAsync(ct);
                if (existing.Data is not null) throw new InvalidOperationException("后台已有草稿。为避免覆盖，当前内容尚未保存，请先保留当前填写内容，再重新打开申请页恢复后台草稿。");
                _draftRevision=existing.Revision; _draftLoaded=true;
            }
            if (_draftSaveId==Guid.Empty) _draftSaveId=Guid.NewGuid();
            var saved = await service.SaveDraftAsync(new(_draftSaveId,_draftRevision ?? 0,CaptureDraft()),ct);
            _draftRevision=saved.Revision; _draftSaveId=Guid.NewGuid(); _preserveDraftAgreement=true;
            DraftSaved=true; IsDraftDirty=false;
            DraftStatusText=$"草稿已保存到后台（{saved.UpdatedOnUtc?.ToLocalTime():yyyy-MM-dd HH:mm}）。下次打开将恢复，尚未提交审核。";
        });
        if (!DraftSaved) DraftError=string.IsNullOrEmpty(Message) ? "草稿保存结果未确认，请检查网络后重试；当前填写内容仍保留。" : Message;
        else ScheduleAutomaticCheck();
    }
}
