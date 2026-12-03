using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace eShop.WebApp.Services.Operations;
public sealed record WebOperationField(string Name,string Title,Type Type,bool Hidden,bool Optional,WebOperationField[] Children,WebOperationField? Item=null,bool Generate=false,string OwnerType="")
{
    public int MaximumItems=>OwnerType=="ShopOpeningDraft"&&Name=="lines"?10000:200;
    public int MaximumFileBytes=>OwnerType=="CommunityCommand"?5*1024*1024:OwnerType=="WebAgreementUpload"?4*1024*1024:2*1024*1024;
    public string Kind=>Type==typeof(byte[])?"file":Name.EndsWith("password",StringComparison.OrdinalIgnoreCase)||Name is "secretKey" or "accessKey" or "sessionToken"?"password":Item is not null?"array":Children.Length>0?"object":Type==typeof(bool)?"checkbox":Type==typeof(DateOnly)?"date":Type==typeof(TimeOnly)?"time":Type==typeof(DateTime)||Type==typeof(DateTimeOffset)?"datetime-local":Type==typeof(string)||Type==typeof(Guid)?"text":"number";
}
public static class WebOperationFields
{
    public static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> Generated=new(StringComparer.OrdinalIgnoreCase){"idempotencyKey","productKey","purchaseOrderKey","goodsReceiptKey","purchaseReturnKey","stocktakeKey","stockTransferKey","transactionKey","voucherKey","correctionKey","terminalKey","shiftKey","nextShiftKey","accountKey","saleKey","refundKey","requestId","checkoutKey","qrKey","lineKey","documentKey"};
    private static readonly HashSet<string> Sealed=new(StringComparer.OrdinalIgnoreCase){"id","rowVersion","revision","version","openingRevision","expectedRevision","published","draftRevision","expectedVersion","fingerprint","businessFingerprint","draftFingerprint","confirmedAtUtc","confirmedBy","savedAtUtc","confirmationKey"};
    public static WebOperationField[] Schema(Type type)=>type.GetProperties(BindingFlags.Public|BindingFlags.Instance).Where(p=>p.SetMethod is not null&&p.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition!=JsonIgnoreCondition.Always).Select(p=>{
        var optional=Nullable.GetUnderlyingType(p.PropertyType) is not null||!p.PropertyType.IsValueType&&new NullabilityInfoContext().Create(p).ReadState==NullabilityState.Nullable;
        var generated=Generated.Contains(p.Name)&&!optional||p.Name=="Id"&&p.PropertyType==typeof(Guid)&&!optional;
        return Field(p.Name,p.PropertyType) with{Optional=optional,Hidden=Sealed.Contains(p.Name)||generated||(p.Name is "Mime" or "ContentType" or "FileName")&&type.GetProperties().Any(x=>x.PropertyType==typeof(byte[])),Generate=generated,OwnerType=type.Name};
    }).ToArray();
    private static WebOperationField Field(string name,Type type){
        var optional=Nullable.GetUnderlyingType(type) is not null||!type.IsValueType;type=Nullable.GetUnderlyingType(type)??type;
        Type? element=type==typeof(byte[])?null:type.IsArray?type.GetElementType():type.IsGenericType&&typeof(System.Collections.IEnumerable).IsAssignableFrom(type)?type.GetGenericArguments()[0]:null;
        return new(JsonNamingPolicy.CamelCase.ConvertName(name),WebOperationText.Label(name),type,Sealed.Contains(name)||Generated.Contains(name),optional,
            element is null&&type!=typeof(string)&&type!=typeof(byte[])&&!type.IsValueType?Schema(type):[],element is null?null:Field("Item",element) with{Optional=false});
    }
    public static JsonObject New(Type type,JsonNode? source=null)=>NewFields(Schema(type),Unwrap(source));
    public static JsonNode? Unwrap(JsonNode? source)=>source is JsonObject obj?(obj["header"]??obj["order"]??obj["task"]??obj["template"]??source):source;
    public static JsonNode? Find(JsonNode? source,string path){foreach(var part in path.Split('.'))source=(source as JsonObject)?[part];return source;}
    private static JsonObject NewFields(WebOperationField[] fields,JsonNode? source){
        var result=new JsonObject();foreach(var f in fields){var original=source is JsonObject obj?obj.FirstOrDefault(x=>x.Key.Equals(f.Name,StringComparison.OrdinalIgnoreCase)).Value:null;result[f.Name]=NewField(f,original);}return result;
    }
    public static JsonNode? NewField(WebOperationField f,JsonNode? original=null){
        if(f.Type==typeof(byte[]))return original?.DeepClone();
        if(f.Item is not null){var array=new JsonArray();if(original is JsonArray source){foreach(var row in source)array.Add(NewField(f.Item,row));}return array;}
        if(f.Children.Length>0)return original is null&&f.Optional&&!(f.OwnerType=="WebCatalogEdit"&&f.Name=="variants")?null:NewFields(f.Children,original);
        if(original is JsonValue)return original.DeepClone();
        if(f.Generate)return f.Type==typeof(Guid)?JsonValue.Create(Guid.NewGuid()):JsonValue.Create(Guid.NewGuid().ToString("N"));
        if(f.Type==typeof(string))return f.Optional?null:JsonValue.Create("");if(f.Type==typeof(Guid))return f.Optional?null:JsonValue.Create(Guid.Empty);
        var now=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
        if(f.Type==typeof(DateOnly))return JsonValue.Create(now.ToString("yyyy-MM-dd"));
        if(f.Type==typeof(TimeOnly))return JsonValue.Create("00:00:00");
        if(f.Type==typeof(DateTime)||f.Type==typeof(DateTimeOffset))return f.Optional?null:JsonValue.Create(now.ToUniversalTime().ToString("O"));
        if(f.Type==typeof(bool))return JsonValue.Create(false);return f.Optional?null:JsonValue.Create(0);
    }
    public static JsonObject Bind(WebOperationField[] schema,JsonObject baseline,IFormCollection form,string prefix="body"){
        var result=new JsonObject();foreach(var f in schema)result[f.Name]=BindField(f,baseline[f.Name],form,prefix+"."+f.Name);
        foreach(var binary in schema.Where(f=>f.Type==typeof(byte[]))){var file=form.Files.GetFile(prefix+"."+binary.Name);if(file is null||file.Length==0)continue;if(result.ContainsKey("mime"))result["mime"]=file.ContentType;if(result.ContainsKey("contentType"))result["contentType"]=file.ContentType;if(result.ContainsKey("fileName"))result["fileName"]=Path.GetFileName(file.FileName);}
        return result;
    }
    // Used only to redraw an invalid form. These values never become a sealed execution intent.
    public static JsonObject Restore(WebOperationField[] schema,JsonObject baseline,IFormCollection form,string prefix="body"){
        var result=new JsonObject();foreach(var field in schema)result[field.Name]=RestoreField(field,baseline[field.Name],prefix+"."+field.Name);return result;
        JsonNode? RestoreField(WebOperationField field,JsonNode? original,string key){
            if(field.Kind=="password")return JsonValue.Create("");
            if(field.Hidden||field.Type==typeof(byte[]))return original?.DeepClone();
            if(field.Item is not null){var rows=new JsonArray();if(int.TryParse(form[key+".__count"],out var count)&&count>=0&&count<=field.MaximumItems)for(var i=0;i<count;i++)if(form[key+"."+i+".__present"]=="true")rows.Add(RestoreField(field.Item,(original as JsonArray)?.ElementAtOrDefault(i),key+"."+i));return rows;}
            if(field.Children.Length>0)return field.Optional&&form[key+".__enabled"]!="true"?null:Restore(field.Children,original as JsonObject??new(),form,key);
            if(field.Type==typeof(bool))return field.Optional&&string.IsNullOrWhiteSpace(form[key])?null:JsonValue.Create(form[key].Contains("true"));
            return JsonValue.Create(form[key].ToString());
        }
    }
    private static JsonNode? BindField(WebOperationField f,JsonNode? baseline,IFormCollection form,string key){
        if(f.Hidden)return baseline?.DeepClone();
        if(f.Type==typeof(byte[])){
            var file=form.Files.GetFile(key);if(file is null||file.Length==0)return baseline?.DeepClone();if(file.Length>f.MaximumFileBytes)throw new FormatException($"附件不能超过{f.MaximumFileBytes/1024/1024}MB。");
            using var buffer=new MemoryStream();using var stream=file.OpenReadStream();stream.CopyTo(buffer);return JsonValue.Create(Convert.ToBase64String(buffer.ToArray()));
        }
        if(f.Item is not null){
            if(!int.TryParse(form[key+".__count"],out var count)||count<0||count>f.MaximumItems)throw new FormatException("明细行数无效。");
            var array=new JsonArray();for(var i=0;i<count;i++){var rowKey=key+"."+i;if(form[rowKey+".__present"]!="true")continue;var row=(baseline as JsonArray)?.ElementAtOrDefault(i)??NewField(f.Item);array.Add(BindField(f.Item,row,form,rowKey));}return array;
        }
        if(f.Children.Length>0){if(f.Optional&&form[key+".__enabled"]!="true")return null;return Bind(f.Children,baseline as JsonObject??NewFields(f.Children,null),form,key);}
        if(f.Type==typeof(bool))return f.Optional&&string.IsNullOrWhiteSpace(form[key])?null:JsonValue.Create(form[key].Contains("true"));
        var text=f.Kind=="password"?form[key].ToString():form[key].ToString().Trim();if(text.Length>12000)throw new FormatException(f.Title+"内容过长。");
        if(text.Length==0 && f.OwnerType=="ShopVoucherLineInput" && f.Name is "debit" or "credit")
            return JsonValue.Create(0m);
        if(text.Length==0&&f.Optional)return null;
        if(f.Type==typeof(string))return JsonValue.Create(text);
        if(f.Type==typeof(Guid)&&Guid.TryParse(text,out var guid))return JsonValue.Create(guid);
        if(f.Type==typeof(DateOnly)&&DateOnly.TryParseExact(text,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))return JsonValue.Create(date.ToString("yyyy-MM-dd"));
        if(f.Type==typeof(TimeOnly)&&TimeOnly.TryParse(text,CultureInfo.InvariantCulture,out var time))return JsonValue.Create(time.ToString("HH:mm:ss"));
        if((f.Type==typeof(DateTime)||f.Type==typeof(DateTimeOffset))&&DateTime.TryParseExact(text,["yyyy-MM-ddTHH:mm","yyyy-MM-ddTHH:mm:ss"],CultureInfo.InvariantCulture,DateTimeStyles.None,out var local))return JsonValue.Create(new DateTimeOffset(DateTime.SpecifyKind(local,DateTimeKind.Unspecified),TimeSpan.FromHours(8)).ToUniversalTime().ToString("O"));
        if(f.Type==typeof(decimal)&&decimal.TryParse(text,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var amount))return JsonValue.Create(amount);
        if(f.Type==typeof(int)&&int.TryParse(text,NumberStyles.Integer,CultureInfo.InvariantCulture,out var number))return JsonValue.Create(number);
        if(f.Type==typeof(long)&&long.TryParse(text,NumberStyles.Integer,CultureInfo.InvariantCulture,out var integer))return JsonValue.Create(integer);
        if(f.Type==typeof(double)&&double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out var real)&&double.IsFinite(real))return JsonValue.Create(real);
        throw new FormatException("请核对“"+f.Title+"”的填写格式。");
    }
    public static string Input(WebOperationField field,JsonNode? value){
        if(value is null)return "";if(field.Kind=="datetime-local"&&DateTimeOffset.TryParse(value.ToString(),CultureInfo.InvariantCulture,out var date))return date.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-ddTHH:mm");return value.ToString();
    }
}
public static class WebOperationText
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> Labels=new(StringComparer.OrdinalIgnoreCase);
    static WebOperationText(){
        Labels["Center"]="小区中心（WGS84，经纬度同时留空则不参与附近定位）";
        Labels["LineNo"]="分录行号";
        Labels["ConsentId"]="客户确认凭据";
        Labels["PriceTiers"]="阶梯价";
        Labels["Quarantine"]="转入隔离库存";
        Labels["Specification"]="商品规格";
        Labels["UnitNumber"]="唯一实物编号";
        Labels["WeightGrams"]="重量（克）";
        Labels["ListingGroup"]="基础模板";
        Labels["ListingMode"]="办理方式";
        Labels["ListingServiceFamily"]="服务分组";
        Labels["ListingAvailability"]="模板开放状态";
        Labels["ListingExample"]="填写示例";
        Labels["ListingRule"]="发布及履约校验";
        Labels["ListingFields"]="编辑字段";
        Labels["ListingVersion"]="模板版本";
        foreach(var pair in ("AsOf=核对截止日期|PartyId=往来对象编号|IncludeClosed=包含已结清|Days=临期天数|AllowedShopId=适用店铺|CategoryIds=适用商品分类|ToolsReady=备份工具可用|ExternalConfigured=已配置外部副本|ExternalAvailable=外部副本可用|LastAttemptUtc=最近备份尝试|LastSuccessUtc=最近成功备份|LastVerifiedUtc=最近验证时间|KeySavedAtUtc=密钥保存确认时间|IsBusy=正在处理|ActiveOperation=当前任务|FormalSwitchEnabled=正式恢复切换已开放|Bytes=文件大小|VerifiedAtUtc=验证时间|ExternalCopiedAtUtc=外部复制时间|VerificationError=验证问题|Destinations=副本保存位置|StorageServices=存储服务建议|Available=可用|FreeBytes=可用空间|ResultReference=处理结果引用|PlatformNote=平台处理说明|IsPerishable=需管理效期|ExpiryWarningDays=临期提醒天数|ExpiryCriticalDays=紧急提醒天数|DifferenceType=差异类型|ReconciliationStatus=核对状态|DifferenceStatus=差异处理状态|SettlementKey=结算单标识|CollectionKey=线下收款标识|GrossAmount=结算总额|NetAmount=结算净额|PlatformFee=平台费用|ActualAmount=实到账金额|DifferenceAmount=差异金额|SettlementStatus=结算状态|PeriodStart=期间开始|PeriodEnd=期间结束|SettledOnUtc=结算时间|ReceivableAmount=应收金额|PrepaidAmount=预收金额|NetRevenue=净收入|NetCost=净成本|GrossProfit=毛利|GrossMargin=毛利率|CashSales=现金销售|CashRefunds=现金退款|CardSales=银行卡销售|CardRefunds=银行卡退款|QrSales=扫码销售|QrRefunds=扫码退款|ManualQrSales=手工扫码销售|ManualQrRefunds=手工扫码退款|ExpectedCash=应有现金|ExpectedQr=应有扫码款|QrDifference=扫码差异|QrNote=扫码核对说明|Shift=当前班次|LastShiftId=最近班次|CloseSnapshot=交班记录|OpeningDate=期初日期|Eligible=符合条件|Blockers=待处理问题|FundTransactionCount=资金流水数量|PostedVoucherCount=已入账凭证数量|StockCost=库存成本|NonFundNetAssets=非资金净资产|ExpectedOpeningEquity=应有期初权益|ConfirmedOpeningEquity=已核对期初权益|EquityDifference=权益差额|SubsequentFundNet=期初后资金净额|DraftEquity=草稿权益|PlatformAuditAvailable=平台留痕已接入|RecordedBefore=截止前账面余额|IncomeAfter=截止后收入|ExpenseAfter=截止后支出|RecordedCurrent=当前账面余额|ExpectedCurrent=应有当前金额|OpeningAdjustment=期初调整金额|Active=启用|DraftRevision=草稿版本|Confirmation=确认记录|Data=记录|DocumentCount=原单资料数量|NatureNeedsCheck=需核对业务性质|HasPostedCorrection=已有更正入账|OriginalVoucherNumber=原凭证号|ReviewNote=复核意见|ResultVoucherKey=结果凭证|SubmittedAtUtc=提交时间|ReviewedAtUtc=复核时间|DefaultMode=默认复核方式|HasAccountant=有会计复核|HasAdvisorService=有顾问服务|Notice=说明|Policy=备份策略|Backups=备份记录|Cases=恢复申请|KeySaved=密钥已妥善保存|LastBackupAtUtc=最近备份时间|Length=文件大小|Documents=原单资料|IsPrimary=主图|DisplayOrder=排序|DisplayName=姓名|AllowReview=允许复核|Title=项目|Message=说明|Error=错误|Warnings=需关注事项|ReleasedQuantity=已释放数量|ReleasedCount=释放记录数|VoucherKey=凭证标识|TemplateCode=券模板编码|CouponCount=券数量").Split('|')){var parts=pair.Split('=',2);Labels[parts[0]]=parts[1];}
        foreach(var pair in ("Id=编号|Name=名称|Code=编码|Sku=货号|ProductId=商品|ProductName=商品名称|ProductKey=商品标识|WarehouseId=仓库|WarehouseName=仓库名称|SupplierId=供货商|SupplierName=供货商名称|CustomerId=客户|AccountId=资金账户|AccountCode=会计科目|AccountName=账户名称|ParentId=上级|Kind=类型|Direction=方向|Category=类别|CurrencyCode=币种|Price=标价|UnitPrice=单价|UnitCost=单位成本|Quantity=数量|CountedQuantity=实盘数量|GainUnitCost=盘盈单位成本|QuantityOnHand=现存数量|QuantityReserved=预留数量|QuantityAvailable=可用数量|AverageCost=平均成本|ReorderPoint=补货警戒量|Amount=金额|Balance=余额|BalanceAfter=发生后余额|Opening=期初|Closing=期末|Receipts=收款|Payments=付款|Debit=借方|Credit=贷方|TotalDebit=借方合计|TotalCredit=贷方合计|Memo=摘要|Remark=备注|Reason=原因|Note=说明|Summary=摘要|Lines=明细|Items=项目|Data=记录|Order=订单|Header=凭证|Deliveries=发货记录|OrderItemId=订单明细|DeliveryItemId=发货明细|PurchaseOrderLineId=采购明细|GoodsReceiptLineId=收货明细|TaxRate=税率|TaxAmount=税额|DiscountAmount=折扣金额|Subtotal=小计|TotalAmount=合计金额|LineAmount=明细金额|LineTotal=明细合计|PayableAmount=应付金额|OrderNumber=订单号|ReceiptNumber=收货单号|ReturnNumber=退货单号|DeliveryNumber=发货单号|VoucherNumber=凭证号|VoucherDate=凭证日期|OrderDate=采购日期|ExpectedDate=预计到货日期|DueDate=到期日期|ProductionDate=生产日期|ExpiryDate=到期日期|ShelfLifeDays=保质天数|BatchNo=批次号|Carrier=承运人|TrackingNumber=物流单号|Status=状态|StatusLabel=状态|OrderStatus=订单状态|PaymentStatus=付款状态|DeliveryStatus=发货状态|CreatedOnUtc=创建时间|UpdatedOnUtc=更新时间|OccurredOnUtc=发生时间|PostedOnUtc=入账时间|ReceivedOnUtc=收货时间|ReturnedOnUtc=退货时间|DeliveredOnUtc=发货时间|CompletedOnUtc=完成时间|ClosedOnUtc=结账时间|FromWarehouseId=调出仓库|ToWarehouseId=调入仓库|BankName=开户银行|AccountNo=账号|AccountNoLastFour=账号尾号|IsDefault=默认|IsActive=启用|IsLeaf=明细科目|IsBalanced=借贷平衡|BusinessEvent=业务事件|DebitAccountCode=借方科目|CreditAccountCode=贷方科目|TaxAccountCode=税金科目|Auxiliary=辅助核算|AuxiliaryKey=辅助核算对象|Year=年|Month=月|Period=期间|PeriodId=会计期间|PeriodKey=期间标识|SourceType=来源类型|SourceId=来源单据|FundTransactionId=资金流水|CreditPayableKey=应付贷项|ItemKey=往来单据|PostingDate=入账日期|OriginalVoucherKey=原凭证|Evidence=证据与依据|ReviewMode=复核方式|Approve=同意|OriginalHash=原单摘要|RequestHash=请求摘要|State=状态|TerminalId=收银台|TerminalKey=收银台标识|OpeningCash=备用金|OpeningReason=备用金说明|CountedCash=实盘现金|CountedQr=实盘扫码款|CountedCard=实盘银行卡款|CountedOther=其他实盘款|DifferenceReason=差异说明|Close=关班核对|NextCashier=接班人|ShiftId=班次|ShiftKey=班次标识|Cutover=营业日切点|BusinessDay=营业日|DuplicateScan=重复扫码|Discount=折扣|RefundAmount=退款金额|RefundCount=退款次数|CloseDifference=关班差异|Threshold=阈值|Action=处理方式|Cash=现金|Qr=扫码|Card=银行卡|Expected=应有金额|Counted=实盘金额|Difference=差异|NextShiftKey=接班标识|IdempotencyKey=请求编号|RequestId=请求编号|PurchaseOrderKey=采购单标识|GoodsReceiptKey=收货标识|PurchaseReturnKey=采购退货标识|StocktakeKey=盘点标识|StockTransferKey=调拨标识|TransactionKey=资金流水标识|VoucherKey=凭证标识|CorrectionKey=更正标识|AccountKey=账户标识|Version=版本|Revision=版本|RowVersion=版本|OpeningRevision=期初版本|SaleKey=销售标识|RefundKey=退款标识|Item=明细|search=搜索|from=开始日期|to=结束日期|lowStock=仅低库存|paymentStatus=付款状态|deliveryStatus=发货状态|parentId=上级单据编号|shiftId=班次编号|day=营业日|type=类型|QuantityDelivered=已发数量|DeliveredQuantity=已发数量|ReturnedQuantity=已退数量|AvailableToDeliver=可发数量|AvailableToReturn=可退数量|CostAmount=成本金额|PurchaseOrderId=采购单编号|DocumentId=单据编号|DocumentNumber=单据号|SettledAmount=已核销金额|RefundedAmount=已退款金额|Current=未到期|Days0To30=30天内|Days31To60=31至60天|Days61To90=61至90天|Over90=90天以上|Credits=贷项|Total=合计|CanClose=可结账|Checks=检查项目|Passed=通过|Count=数量|PayableAging=应付账龄|ReceivableAging=应收账龄|Revenue=收入|Cost=成本|Expenses=费用|NetIncome=净利润|Assets=资产|Liabilities=负债|Equity=权益|EquityBeforeProfit=结转前权益|AccumulatedProfit=累计利润|Inflows=流入|Outflows=流出|NetFlow=净流量|OperatingNet=经营净流量|InvestingNet=投资净流量|FinancingNet=筹资净流量|UnclassifiedNet=未分类净流量|OpeningQuantity=期初数量|InQuantity=入库数量|OutQuantity=出库数量|ClosingQuantity=期末数量|OpeningAmount=期初金额|InAmount=入库金额|OutAmount=出库金额|ClosingAmount=期末金额|AgeDays=库龄天数|AgeBucket=库龄区间|RemainingQuantity=剩余数量|RetailValue=零售价值|DaysToExpiry=距到期天数|Level=级别|Shifts=班次|LegacyShifts=历史班次|Tenders=收款汇总|Method=收款方式|Orders=订单数|Sales=销售额|Returns=退货笔数|Refunds=退款额|Net=净额|HasMore=还有更多|Basis=统计口径").Split('|')){var parts=pair.Split('=',2);Labels[parts[0]]=parts[1];}
        foreach(var pair in ("Address=地址|AllowsComments=允许评论|AllowsCoupons=允许用券|AllowsRatings=允许评分|Attribute=属性名称|BankAccount=银行账号|Barcode=条码|BusinessLicense=营业执照|CatalogBrandName=品牌|CatalogTypeName=分类|Categories=适用分类|ClaimLimit=每人限领|Combinations=属性组合|Contact=联系人|Control=选择方式|CouponCode=优惠券码|CreditLimit=信用额度|CustomerReviews=供货评价|DefaultWarehouseId=默认仓库|DefinitionId=属性定义|Description=说明|Email=邮箱|Enabled=启用|EndsAt=结束时间|ExpiresOnUtc=到期时间|Finance=结算资料|HasPurchaseLottery=购买参与抽奖|ImageKey=图片标识|InspectionReport=检验报告|IsPercentage=按百分比优惠|IssuanceEnabled=允许领券|LeadTimeDays=供货天数|LotteryTerms=抽奖条款|MinimumAmount=最低消费金额|MinimumQuantity=起始数量|MinimumUnits=最低件数|MinOrderQuantity=最小订货量|Offer=限时优惠|PaymentTermsDays=账期天数|Phone=电话|PriceAdjustment=加减价|PriceIncludesTax=价格含税|ProductIds=供货商品|ProductionLicense=生产许可证|Products=适用商品|PurchaseFields=采购资料|PurchasePrice=采购价|PurchaseTaxRate=采购税率|PurchaseUnit=采购单位|QuantityPrices=满件阶梯价|Reply=回复内容|Required=必选|Stackable=可叠加|StartsAt=开始时间|StartsOnUtc=开始时间|SupplierSku=供货商货号|Tags=标签|TaxId=税号|TaxRegistration=税务登记|TotalLimit=总发放量|TotalPrice=组合总价|TrialMode=试用方式|TrialTerms=试用条款|Value=属性值|ValueIds=属性值组合|Values=可选值|Variants=规格与促销|Issued=已发放|Used=已使用|Expired=已过期|Task=任务|Template=券模板|Comment=客户评价|Rating=评分|ReviewId=评价标识|ProductCount=商品数量|Path=完整分类|Depth=层级|ExpectedRevision=期望版本").Split('|')){var parts=pair.Split('=',2);Labels[parts[0]]=parts[1];}
        foreach(var pair in ("AccessKey=访问密钥|AdvisorId=顾问|AllowReview=允许复核|AuxiliaryCode=辅助核算分类|BackupId=备份记录|Balances=往来余额|BalancesConfirmed=已核对往来余额|Bridge=存量衔接|Bucket=存储桶|BusinessFingerprint=业务摘要|ConfirmationKey=确认标识|Confirmed=已核对|ConfirmedAtUtc=确认时间|ConfirmedBy=确认人|ConsumptionTerms=消费方案条款|ContentType=文件类型|CurrentActual=当前实有金额|CurrentBalance=当前账面余额|CutoffActual=截止日实有金额|CutoffFactsConfirmed=已核对截止日事实|DailyRetentionDays=每日备份保留天数|Decision=处理决定|DocumentKeys=授权附件|DraftFingerprint=草稿摘要|DraftRevision=草稿版本|DryRun=仅核对不启用|Endpoint=服务地址|EquityConfirmed=已核对权益|ExistingItems=现有项目|ExpectedVersion=当前版本|ExpiresAt=授权到期时间|ExternalTargetId=外部备份目标|FileName=文件名称|Fingerprint=核对摘要|Funds=资金明细|FundsConfirmed=已核对资金|HourlyRetentionDays=小时备份保留天数|Input=填写内容|IntervalMinutes=备份间隔（分钟）|LineKey=明细标识|NoBalances=没有往来余额|NoFunds=没有期初资金|NoOther=没有其他项目|OpeningDate=期初日期|OpeningEquity=期初权益|OrdersConfirmed=已核对历史订单|OtherConfirmed=已核对其他项目|OtherItems=其他项目|Party=往来对象|Permissions=岗位权限|Photos=附件照片|Prefix=存储目录|Question=需要协助的问题|ReadVoucher=允许查看凭证|Reference=收款凭据号|Region=区域|SavedAtUtc=保存时间|SecretKey=私密密钥|ServiceName=服务名称|SessionToken=会话凭据|ShowPhone=公开电话|ShowWechat=公开微信|SourceBusinessConfirmed=已核对原业务|Subject=事项标题|SuggestedCost=参考成本|SuggestedQuantity=参考数量|WarehouseCode=仓库编码|WeChatId=微信号|CheckoutKey=客户清单标识|QrKey=收款码标识|DocumentKey=附件标识|OverridePrice=本单改价|Tender=实收款项|Provider=收款方式来源|Method=付款方式|Received=实收金额|FundAccountId=入账资金账户|QrId=商户收款码|MemberCode=会员码|RedeemPoints=抵扣本店积分|ExpectedAmount=核对应收金额|Scope=本单所属|ShopId=店铺编号|Cashier=收银员|CustomerPhone=客户已核验手机|TerminalId=收银台|TerminalKey=收银台标识|Result=核实结果|Simulated=模拟收款|MerchantName=收款商户|AccountMask=收款账号尾号|Image=收款码图片|Mime=图片类型|Mode=托管方式|UserId=人员|Role=岗位|query=商品名称或条码|orderId=销售单号|OpeningCashReason=备用金说明|Subtotal=小计|Discount=优惠|ChangeDue=找零|PaymentHint=付款提示|ReportedMethod=客户申报付款方式|ReportedReference=客户申报凭据|ReceiptReview=收款核实|ReceiptReviewNote=收款核实说明|ExpiresOnUtc=到期时间|IsSimulated=模拟交易").Split('|')){var parts=pair.Split('=',2);Labels[parts[0]]=parts[1];}
    }
    public static bool Known(string key)=>Labels.ContainsKey(key);
    public static void RegisterLabels(IEnumerable<KeyValuePair<string,string>> labels){lock(Labels){foreach(var pair in labels)Labels[pair.Key]=pair.Value;}}
    public static (string Value,string Text)[] Options(WebOperationField field)=>field.Name switch{
        "kind" when field.OwnerType=="WebSupplierDocument"=>[("business-license","营业执照"),("tax-registration","税务登记"),("production-license","生产许可证"),("inspection-report","检验报告")],
        "differenceType" when field.OwnerType=="ShopSettlementResolution"=>[("Supplement","补款"),("Deduction","扣款"),("OnHold","暂挂")],
        "reconciliationStatus" when field.OwnerType=="ShopSettlementCollectionResolution"=>[("2","已对账"),("3","存在差异")],
        "decision" when field.OwnerType=="ShopOpeningOrderReviewRequest"=>[("Reserve","预留待发库存"),("Ignore","不计入本次期初"),("AlreadyShipped","已发货")],
        "result" when field.OwnerType=="PosCheckoutReceiptReview"=>[("Received","已核实到账"),("NotFound","未查到到账记录"),("AmountMismatch","金额不符")],
        "kind" when field.OwnerType=="ShopOpeningMoneyLine"=>eShop.Shop.API.ShopOpeningAuxiliaries.All.Select(x=>(x.Kind,x.Category)).Distinct().ToArray(),
        "trialMode"=>[("None","不参与"),("TryBeforeBuying","先尝后买"),("PayWhenSatisfied","满意后付款")],
        "kind" when field.OwnerType=="StoreTaskInput"=>[("sign_in","签到"),("first_order","首次订单"),("review","评价"),("invite","邀请"),("order_count","订单次数"),("spend_amount","消费金额")],
        "kind" when field.OwnerType=="RecoverySubmission"=>[("Restore","恢复数据"),("Adjustment","更正调整")],
        "kind" when field.OwnerType is "ShopFundAccountCreate" or "ShopFundAccountUpdate" or "ShopOpeningFundLine"=>[("0","现金"),("1","银行"),("2","平台钱包"),("3","其他")],
        "kind" when field.OwnerType=="StoreAttributeInput"=>[("0","枚举"),("1","数字"),("2","布尔")],
        "period" when field.OwnerType=="StoreTaskInput"=>[("once","一次"),("daily","每天"),("weekly","每周"),("monthly","每月")],
        "provider" when field.OwnerType=="PosTenderInput"=>[("Manual","手工确认"),("Sandbox","模拟付款")],
        "provider" when field.OwnerType=="PosQrWrite"=>[("WeChat","微信支付"),("Alipay","支付宝"),("Bank","银行"),("Other","其他")],
        "method" when field.OwnerType=="PosTenderInput"=>[("Cash","现金"),("BankCard","银行卡"),("AggregateQr","手工扫码")],
        "action" when field.OwnerType=="PosLossLimit"=>[("Warn","提示"),("Approve","须审批"),("Block","阻止")],
        "action" when field.OwnerType=="RecoveryDecision"=>[("confirm","店主确认"),("cancel","撤销申请"),("submit-result","提交核对结果")],
        "reviewMode"=>[("Independent","独立复核"),("OwnerSelf","店主按配置办理")],
        _=>[]
    };
    public static string Label(string key)=>Labels.TryGetValue(key,out var text)?text:key;
    public static string Display(string key,JsonNode? value){
        if(value is null)return "—";if(value is JsonValue v&&v.TryGetValue<bool>(out var flag))return flag?"是":"否";
        if((key.Equals("data",StringComparison.OrdinalIgnoreCase)||key.Equals("content",StringComparison.OrdinalIgnoreCase))&&value is JsonValue binary&&binary.TryGetValue<string>(out _))return "已附文件（核对文件名称与类型，可在原单资料中下载查看）";
        if(key.EndsWith("password",StringComparison.OrdinalIgnoreCase))return "已填写（已隐藏）";
        if(key is "secretKey" or "accessKey" or "sessionToken" or "password" or "bankAccount" or "accountNo" or "qr")return "已填写（已隐藏）";
        if((key.EndsWith("Utc",StringComparison.OrdinalIgnoreCase)||key.EndsWith("At",StringComparison.OrdinalIgnoreCase))&&DateTimeOffset.TryParse(value.ToString(),CultureInfo.InvariantCulture,out var date))return date.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm");
        return value.ToString();
    }
    public static bool Technical(string key)=>key is "requestId" or "idempotencyKey" or "rowVersion" or "revision" or "version" or "fingerprint" or "businessFingerprint" or "draftFingerprint" or "requestHash" or "scope" or "confirmationKey";
}
