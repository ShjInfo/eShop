using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using eShop.ClientApp.Services.Settings;
using eShop.Shop.API;

namespace eShop.ClientApp.Services.Shops;

public sealed record ShopOperationsTarget(int Id, string Name, bool Direct)
{
    public string DisplayName => Direct ? $"{Name}（直连）" : Name;
}

public sealed class ShopOperationsRequestException(HttpStatusCode status, string message, string problemType = null) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
    public string ProblemType { get; } = problemType;
}

public sealed partial class ShopRegistrationService
{
    public Task<T> GetOperationAsync<T>(ShopOperationsTarget shop, string path, CancellationToken ct) =>
        SendOperationAsync<T>(shop, HttpMethod.Get, path, null, null, ct);

    public Task<PosCustomerOrderPage> GetPosCustomerOrdersAsync(PosCustomerOrderRow after, CancellationToken ct)
    {
        var query = after is null ? "" : FormattableString.Invariant(
            $"?before={Uri.EscapeDataString(after.CreatedOnUtc.ToUniversalTime().ToString("O"))}&beforeKey={after.SaleKey:D}&beforeShop={after.ShopId}");
        return SendAsync(HttpMethod.Get, query, null, OperationsJson<PosCustomerOrderPage>(), ct, "api/pos-orders", shopOperation: true);
    }

    public Task<PosCustomerOrderDetail> GetPosCustomerOrderAsync(int shop, Guid key, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, $"/{shop}/{key:D}", null, OperationsJson<PosCustomerOrderDetail>(), ct, "api/pos-orders", shopOperation: true);

    public Task<Guid> ClaimPosCustomerOrderAsync(int shop, Guid code, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"/{shop}/claim", JsonContent.Create(new PosOrderClaim(code), OperationsJson<PosOrderClaim>()),
            OperationsJson<Guid>(), ct, "api/pos-orders", shopOperation: true);

    public Task<PosMemberIdentity> GetPosMemberCodeAsync(int shop, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"/{shop}/member", null, OperationsJson<PosMemberIdentity>(), ct, "api/pos-orders", shopOperation: true);
    public Task<PlatformMemberState> GetPlatformMemberStateAsync(bool issue,CancellationToken ct)=>
        SendAsync(issue?HttpMethod.Post:HttpMethod.Get,issue?"/member-code":"/member-inbox",null,OperationsJson<PlatformMemberState>(),ct,"api/pos-orders",shopOperation:true);
    public Task<ShopMemberConsumptionPlan> GetMemberConsumptionPlanAsync(int shop,CancellationToken ct)=>
        SendAsync(HttpMethod.Get,$"/{shop}/member-plan",null,OperationsJson<ShopMemberConsumptionPlan>(),ct,"api/pos-orders",shopOperation:true);
    public Task<CustomerConsumptionPage> GetCustomerConsumptionHistoryAsync(int shop,int page,CancellationToken ct)=>
        SendAsync(HttpMethod.Get,$"/{shop}/consumption-history?page={page}&size=20",null,OperationsJson<CustomerConsumptionPage>(),ct,"api/pos-orders",shopOperation:true);

    public Task<PlatformConsumptionMonth> GetPlatformConsumptionAsync(DateOnly? month, CancellationToken ct)
    {
        var query = month is { } value ? FormattableString.Invariant($"?month={value:yyyy-MM-dd}") : "";
        return SendAsync(HttpMethod.Get, "/consumption-calendar" + query, null,
            OperationsJson<PlatformConsumptionMonth>(), ct, "api/pos-orders", shopOperation: true);
    }

    public Task<PosCustomerCheckout[]> GetPosCustomerCheckoutsAsync(int shop,CancellationToken ct)=>
        SendAsync(HttpMethod.Get,$"/{shop}/checkouts",null,OperationsJson<PosCustomerCheckout[]>(),ct,"api/pos-orders",shopOperation:true);
    public Task<PosCustomerCheckout> DecidePosCustomerCheckoutAsync(int shop,Guid key,bool confirm,CancellationToken ct)=>
        SendAsync(HttpMethod.Post,$"/{shop}/checkouts/{key:D}/decision",
            JsonContent.Create(new PosCheckoutDecision(confirm),OperationsJson<PosCheckoutDecision>()),
            OperationsJson<PosCustomerCheckout>(),ct,"api/pos-orders",shopOperation:true);
    public Task<PosCustomerCheckout> ReportPosCustomerPaymentAsync(int shop,Guid key,PosCheckoutPaymentReport report,CancellationToken ct)=>
        SendAsync(HttpMethod.Post,$"/{shop}/checkouts/{key:D}/payment-report",JsonContent.Create(report,OperationsJson<PosCheckoutPaymentReport>()),
            OperationsJson<PosCustomerCheckout>(),ct,"api/pos-orders",shopOperation:true);

    public Task SavePosCustomerReviewAsync(int shop, Guid key, long product, PosCustomerReview input, CancellationToken ct) =>
        SendAsync(HttpMethod.Put, $"/{shop}/{key:D}/products/{product}/review", JsonContent.Create(input, OperationsJson<PosCustomerReview>()),
            OperationsJson<Guid>(), ct, "api/pos-orders", shopOperation: true);

    internal string ElectronicReceiptUrl(ShopOperationsTarget shop,string token)
    {
        if(!shop.Direct)return PublicUrl($"api/hosted-shops/{shop.Id}/r#{token}");
        var endpoint=settings.GatewayCatalogEndpointBase;
        if(string.IsNullOrWhiteSpace(endpoint))endpoint=LocalBackendEndpoints.Gateway;
        return $"{endpoint.TrimEnd('/')}/api/shop/r#{token}";
    }

    internal Task<byte[]> DownloadReceiptAsync(ShopOperationsTarget shop, long order, CancellationToken ct) =>
        DownloadPosAsync(shop, $"/pos/sales/{order}/receipt.pdf", ct);

    internal Task<byte[]> DownloadPosAsync(ShopOperationsTarget shop, string path, CancellationToken ct) =>
        SendAsync<byte[]>(HttpMethod.Get, path, null, null, ct,
            shop.Direct ? "api/shop" : $"api/hosted-shops/{shop.Id}/api/shop", shop.Direct, shopOperation: true,
            readDownload: (response, token) => response.Content.ReadAsByteArrayAsync(token));

    public Task<TResult> PostOperationAsync<TRequest, TResult>(ShopOperationsTarget shop, string path,
        TRequest body, string key, CancellationToken ct) =>
        SendOperationAsync<TResult>(shop, HttpMethod.Post, path,
            body is null ? null : JsonContent.Create(body, OperationsJson<TRequest>()), key, ct);

    public Task<TResult> PutOperationAsync<TRequest, TResult>(ShopOperationsTarget shop, string path,
        TRequest body, string key, CancellationToken ct) =>
        SendOperationAsync<TResult>(shop, HttpMethod.Put, path, JsonContent.Create(body, OperationsJson<TRequest>()), key, ct);

    public Task<List<ShopDirectoryEntry>> GetOperationsDirectoryAsync(CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "?operations=true", null, EShopJsonSerializerContext.Default.ListShopDirectoryEntry,
            ct, "api/shops/directory");

    private Task<T> SendOperationAsync<T>(ShopOperationsTarget shop, HttpMethod method, string path,
        HttpContent body, string key, CancellationToken ct)
    {
        var root = shop.Direct ? "api/shop" : $"api/hosted-shops/{shop.Id}/api/shop";
        return SendAsync(method, path, body, OperationsJson<T>(), ct, root, shop.Direct, key, shopOperation: true);
    }

    internal static string OperationFingerprint<T>(T value) => JsonSerializer.Serialize(value, OperationsJson<T>());

    private static JsonTypeInfo<T> OperationsJson<T>() =>
        (JsonTypeInfo<T>)ShopOperationsJsonContext.Default.GetTypeInfo(typeof(T));
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(PosTerminal[]))]
[JsonSerializable(typeof(PosCustomerCheckoutInput))]
[JsonSerializable(typeof(PosCustomerCheckout))]
[JsonSerializable(typeof(PosCustomerCheckout[]))]
[JsonSerializable(typeof(PosCheckoutDecision))]
[JsonSerializable(typeof(PosCheckoutPaymentReport))]
[JsonSerializable(typeof(PosCheckoutReceiptReview))]
[JsonSerializable(typeof(PosCheckoutCompletion))]
[JsonSerializable(typeof(PosPickupInput))]
[JsonSerializable(typeof(PosPickupResult))]
[JsonSerializable(typeof(PosPickupPreview))]
[JsonSerializable(typeof(PosQr[]))]
[JsonSerializable(typeof(PosQr))]
[JsonSerializable(typeof(PosQrWrite))]
[JsonSerializable(typeof(PosQrState))]
[JsonSerializable(typeof(PosTerminal))]
[JsonSerializable(typeof(PosTerminalInput))]
[JsonSerializable(typeof(PosShift))]
[JsonSerializable(typeof(PosOpenShift))]
[JsonSerializable(typeof(PosCloseShift))]
[JsonSerializable(typeof(PosShiftHandover))]
[JsonSerializable(typeof(PosShiftHandoverResult))]
[JsonSerializable(typeof(PosDaySnapshot))]
[JsonSerializable(typeof(PosDayCut))]
[JsonSerializable(typeof(PosDayCutChange))]
[JsonSerializable(typeof(PosQrReconcile))]
[JsonSerializable(typeof(PosShiftSummary))]
[JsonSerializable(typeof(PosActiveShift))]
[JsonSerializable(typeof(PosProduct[]))]
[JsonSerializable(typeof(PosLowStock[]))]
[JsonSerializable(typeof(PosLowStock))]
[JsonSerializable(typeof(PosReorderPoint))]
[JsonSerializable(typeof(PosSaleInput))]
[JsonSerializable(typeof(PosSaleScope))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(PosLossRules))]
[JsonSerializable(typeof(PosLossDecision))]
[JsonSerializable(typeof(PosLossScan))]
[JsonSerializable(typeof(PosLossLogRow[]))]
[JsonSerializable(typeof(PosLossScan[]))]
[JsonSerializable(typeof(PosReceipt))]
[JsonSerializable(typeof(PosCustomerOrderPage))]
[JsonSerializable(typeof(PosCustomerOrderDetail))]
[JsonSerializable(typeof(PosMemberIdentity))]
[JsonSerializable(typeof(PlatformMemberState))]
[JsonSerializable(typeof(PlatformMemberNotice))]
[JsonSerializable(typeof(ShopMemberConsumptionPlan))]
[JsonSerializable(typeof(ShopMemberConsumptionPlanWrite))]
[JsonSerializable(typeof(CustomerConsumptionPage))]
[JsonSerializable(typeof(PosOrderClaim))]
[JsonSerializable(typeof(PosCustomerReview))]
[JsonSerializable(typeof(Guid))]
[JsonSerializable(typeof(PosRefundInput))]
[JsonSerializable(typeof(PosRefundResult))]
[JsonSerializable(typeof(PosMember))]
[JsonSerializable(typeof(PosMemberInput))]
[JsonSerializable(typeof(PosPlatformMemberLookup))]
[JsonSerializable(typeof(PosCouponInfo))]
[JsonSerializable(typeof(PosCouponQuote))]
[JsonSerializable(typeof(PosCouponInput))]
[JsonSerializable(typeof(ShopCapabilitiesDto))]
[JsonSerializable(typeof(ShopFinanceRole))]
[JsonSerializable(typeof(ShopProductExpirySettings))]
[JsonSerializable(typeof(ShopInventoryReportPage<ShopExpiryRow>))]
[JsonSerializable(typeof(ShopFundAccount[]))]
[JsonSerializable(typeof(ShopFundBalance[]))]
[JsonSerializable(typeof(ShopFundAccountCreate))]
[JsonSerializable(typeof(ShopFundAccountUpdate))]
[JsonSerializable(typeof(ShopFundAccountToggle))]
[JsonSerializable(typeof(ShopFundPost))]
[JsonSerializable(typeof(ShopFundReverse))]
[JsonSerializable(typeof(ShopFundTransaction))]
[JsonSerializable(typeof(ShopFundTransactionPage))]
[JsonSerializable(typeof(ShopSettlementPage))]
[JsonSerializable(typeof(ShopSettlementSummary))]
[JsonSerializable(typeof(ShopSettlementDetail))]
[JsonSerializable(typeof(ShopSettlementResolution))]
[JsonSerializable(typeof(ShopSettlementCollectionResolution))]
[JsonSerializable(typeof(ShopSettlementCollection))]
[JsonSerializable(typeof(ShopRefundAccount))]
[JsonSerializable(typeof(ShopGrossProfitPage<ShopGrossProfitOrder>))]
[JsonSerializable(typeof(ShopGrossProfitPage<ShopGrossProfitProduct>))]
[JsonSerializable(typeof(ShopGrossProfitPage<ShopGrossProfitCustomer>))]
[JsonSerializable(typeof(ShopGrossProfitDetail))]
[JsonSerializable(typeof(ShopAccountingAccount[]))]
[JsonSerializable(typeof(ShopAccountingAccountNode[]))]
[JsonSerializable(typeof(ShopAccountingPeriod[]))]
[JsonSerializable(typeof(ShopAccountingPeriod))]
[JsonSerializable(typeof(ShopAccountMapping[]))]
[JsonSerializable(typeof(ShopAccountMapping))]
[JsonSerializable(typeof(ShopAccountMappingUpdate))]
[JsonSerializable(typeof(ShopAccountingOpeningBalances))]
[JsonSerializable(typeof(ShopAccountingOpeningUpdate))]
[JsonSerializable(typeof(ShopVoucherPage))]
[JsonSerializable(typeof(ShopVoucherDraft))]
[JsonSerializable(typeof(ShopVoucherDetail))]
[JsonSerializable(typeof(ShopVoucherReversal))]
[JsonSerializable(typeof(ShopVoucherCorrection))]
[JsonSerializable(typeof(ShopVoucherCorrection[]))]
[JsonSerializable(typeof(ShopVoucherCorrectionSubmit))]
[JsonSerializable(typeof(ShopVoucherCorrectionReview))]
[JsonSerializable(typeof(ShopVoucherCorrectionPost))]
[JsonSerializable(typeof(ShopVoucherCorrectionPolicy))]
[JsonSerializable(typeof(ShopLedgerPage))]
[JsonSerializable(typeof(ShopTrialBalance))]
[JsonSerializable(typeof(ShopIncomeStatement))]
[JsonSerializable(typeof(ShopBalanceSheet))]
[JsonSerializable(typeof(ShopCashFlowStatement))]
[JsonSerializable(typeof(ShopSalesChannelRow[]))]
[JsonSerializable(typeof(ShopPeriodCloseStatus))]
[JsonSerializable(typeof(ShopPeriodReopenRequest))]
[JsonSerializable(typeof(ShopWarehouseDto[]))]
[JsonSerializable(typeof(ShopInventoryBalancePage))]
[JsonSerializable(typeof(ShopProductPurchaseDetails))]
[JsonSerializable(typeof(ShopProductPurchaseReadiness))]
[JsonSerializable(typeof(ShopInventoryReconciliation))]
[JsonSerializable(typeof(ShopOpeningLine[]))]
[JsonSerializable(typeof(ShopOpeningRequest))]
[JsonSerializable(typeof(ShopOpeningDraft))]
[JsonSerializable(typeof(ShopOpeningFinancialRecord))]
[JsonSerializable(typeof(ShopOpeningResult))]
[JsonSerializable(typeof(ShopOpeningOrderPage))]
[JsonSerializable(typeof(ShopOpeningOrderDto))]
[JsonSerializable(typeof(ShopOpeningScan))]
[JsonSerializable(typeof(ShopOpeningBridgeReport))]
[JsonSerializable(typeof(ShopOpeningBridgeRequest))]
[JsonSerializable(typeof(ShopOpeningOrderReviewRequest))]
[JsonSerializable(typeof(ShopMaintenanceRequest))]
[JsonSerializable(typeof(ShopInventoryLedgerPage))]
[JsonSerializable(typeof(ShopInventoryReservationPage))]
[JsonSerializable(typeof(ShopInventoryAdjustmentRequest))]
[JsonSerializable(typeof(ShopInventoryAdjustmentResult))]
[JsonSerializable(typeof(ShopSalesPage<ShopSalesOrder>))]
[JsonSerializable(typeof(ShopSalesPage<ShopSalesReturn>))]
[JsonSerializable(typeof(ShopSalesOrderDetail))]
[JsonSerializable(typeof(ShopSalesDeliveryRequest))]
[JsonSerializable(typeof(ShopSalesDeliveryResult))]
[JsonSerializable(typeof(ShopSalesReturnRequest))]
[JsonSerializable(typeof(ShopSalesReturn))]
[JsonSerializable(typeof(ShopSalesCompletionResult))]
[JsonSerializable(typeof(ShopPurchaseOrderPage))]
[JsonSerializable(typeof(ShopPurchaseOrder))]
[JsonSerializable(typeof(ShopPurchaseOrderCreateRequest))]
[JsonSerializable(typeof(ShopPurchaseOrderUpdateRequest))]
[JsonSerializable(typeof(ShopPurchaseOrderTransitionRequest))]
[JsonSerializable(typeof(ShopGoodsReceipt))]
[JsonSerializable(typeof(ShopGoodsReceiptCreateRequest))]
[JsonSerializable(typeof(ShopPurchaseReturn))]
[JsonSerializable(typeof(ShopPurchaseReturnCreateRequest))]
[JsonSerializable(typeof(ShopStocktakeCreateRequest))]
[JsonSerializable(typeof(ShopStocktakeDocument))]
[JsonSerializable(typeof(ShopStockTransferCreateRequest))]
[JsonSerializable(typeof(ShopStockTransferDocument))]
[JsonSerializable(typeof(ShopInventoryReportPage<ShopPurchasingOption>))]
[JsonSerializable(typeof(ShopInventoryReportPage<ShopPurchasingDocument>))]
[JsonSerializable(typeof(ShopInventoryReportPage<ShopPayableRow>))]
[JsonSerializable(typeof(ShopInventoryReportPage<ShopStockSummaryRow>))]
[JsonSerializable(typeof(ShopInventoryReportPage<ShopStockMovementRow>))]
[JsonSerializable(typeof(ShopInventoryReportPage<ShopLowStockRow>))]
[JsonSerializable(typeof(ShopInventoryReportPage<ShopStockAgeRow>))]
[JsonSerializable(typeof(eShop.Shop.API.ShopBusinessDay[]))]
[JsonSerializable(typeof(ShopOpeningHome))]
[JsonSerializable(typeof(PlatformConsumptionMonth))]
internal partial class ShopOperationsJsonContext : JsonSerializerContext;
