#nullable enable
using static eShop.ClientApp.Services.Help.HelpRoles;

namespace eShop.ClientApp.Services.Help;

public static partial class HelpCatalog
{
    private static readonly string[] AccountingStaff = [Owner, Accountant];
    private static readonly string[] ReportReaders = [Owner, Accountant, Viewer];
    private static readonly string[] FundReaders = [Owner, Accountant, Viewer, Cashier];
    private static readonly string[] Stock = [Owner, Warehouse];

    private static readonly HelpTopic[] Topics =
    [
        Note(HelpKeys.General, "店铺操作帮助", "先确认当前店铺、角色和查询条件。",
            "选择与手头单据相同的店铺，核对日期和状态，再查询或重试。"),
        Page(HelpKeys.InventoryOpening, "店主开店向导", "逐步核对库存、订单、资金与往来，保存草稿并试算平衡后，再确认启用。", 2, [Owner],
            eShop.ClientApp.Services.Shops.InventoryOpeningGuide.Steps, [HelpKeys.InventoryNotEnabled]),
        Page(HelpKeys.Cashflow, "资金流怎么用", "核对收付款、退款和平台到账记录。", 9, FundReaders,
            ["选择店铺、账户和日期。", "按流水来源核对金额和状态。", "遇到差异时查看对应业务单据。"],
            [HelpKeys.Allocation, HelpKeys.Aging, HelpKeys.Difference, HelpKeys.Refunds]),
        Page(HelpKeys.Analysis, "经营分析怎么用", "按订单、商品或客户查看净收入、净成本和毛利。", 12, ReportReaders,
            ["选择店铺和日期范围。", "按订单、商品或客户汇总。", "打开明细，核对发货和退货。"],
            [HelpKeys.GrossProfit]),
        Page(HelpKeys.Accounting, "财务核算怎么用", "查看科目、会计期间、期初和业务映射。", 13, AccountingStaff,
            ["核对店铺和会计月份。", "按需要打开科目树、期间、期初或映射。", "用试算平衡核对借贷合计。"],
            [HelpKeys.Account, HelpKeys.Period, HelpKeys.Opening, HelpKeys.Mapping]),
        Page(HelpKeys.Vouchers, "会计凭证怎么用", "凭证记录每笔业务分别记到哪些科目。", 14, AccountingStaff,
            ["按月份、来源或状态筛选。", "打开凭证核对科目及借贷。", "录入手工凭证时先保存草稿，再检查并过账。"],
            [HelpKeys.DebitCredit, HelpKeys.VoucherDate, HelpKeys.Auxiliary]),
        Page(HelpKeys.Reports, "核算报表怎么用", "用同一个月份核对总账、明细账、试算和三张报表。", 13, ReportReaders,
            ["选择店铺和月份。", "先核对试算的借贷合计。", "切换报表并从科目下钻到明细。", "按需要打开明细对应的凭证。"], [HelpKeys.ReportAuxiliary, HelpKeys.ReportExport]),
        Page(HelpKeys.Close, "月结怎么用", "结账前要检查凭证、库存和应收应付。", 15, AccountingStaff,
            ["选中要结账的月份并查询。", "依次处理七项检查中的未通过项。", "由店主确认结账，完成后该期间为只读。"], [HelpKeys.CloseOrReopen]),
        Note(HelpKeys.CloseOrReopen, "店主结账与重开", "七项检查通过后，店主可以结账。",
            "确需重开时核对后续已结账期间，填写原因并确认。重开会留下审计记录。", 15, [Owner], HelpKeys.Close),
        Page(HelpKeys.Receiving, "采购收货怎么用", "到货后按采购单录入实收数量并入库。", 8, Stock,
            ["打开已审核或部分收货的采购单。", "核对仓库、商品和实收数量，保存收货草稿。", "过账后核对库存和暂估应付。"], [HelpKeys.ReceiptFields]),
        Page(HelpKeys.PurchaseReturns, "采购退货怎么用", "将退回供应商的商品关联到原收货单。", 8, Stock,
            ["从已过账的原收货单发起退货。", "核对可退数量及原仓库，保存退货草稿。", "过账后复核库存出库和暂估应付冲减。"], [HelpKeys.ReturnFields]),
        Page(HelpKeys.Stocktake, "库存盘点怎么用", "将现场实数和系统库存比较。", 8, Stock,
            ["选择盘点仓库和商品，保存实盘数量。", "在草稿中核对账面、实盘及差异。", "核对后过账。盘点期间库存已变动时，请重新盘点。"], [HelpKeys.StocktakeFields]),
        Page(HelpKeys.Transfer, "库存调拨怎么用", "记录商品从一个仓库移到另一个仓库。", 8, Stock,
            ["选择不同的源仓和目标仓。", "核对源仓可用数量，保存调拨草稿。", "一次过账同时记入源仓出库和目标仓入库。"], [HelpKeys.TransferFields]),
        Note(HelpKeys.ReceiptFields, "收货数量和批次", "实收数量不能超过采购行剩余数量。",
            "只填本次到货的行。批次、生产日期和有效期按实物填写，可留空。", 8, Stock, HelpKeys.Receiving),
        Note(HelpKeys.ReturnFields, "原收货行和可退数量", "退货从原仓库出库，沿用原收货成本。",
            "按原收货行填写本次退货数量，先核对已有退货记录和剩余可退数量。", 8, Stock, HelpKeys.PurchaseReturns),
        Note(HelpKeys.StocktakeFields, "实盘数量和盘盈成本", "实盘填写现场数到的总量，可以填零。",
            "保存后核对实盘与账面差异。盘盈单位成本留空时使用当前均价。", 8, Stock, HelpKeys.Stocktake),
        Note(HelpKeys.TransferFields, "源仓、目标仓和调拨量", "源仓和目标仓须不同，调拨量须大于零。",
            "按源仓可用量填写。过账后在库存变动中核对两边的数量和金额。", 8, Stock, HelpKeys.Transfer),
        Note(HelpKeys.Opening, "期初余额", "启用系统前已经存在的科目余额。",
            "逐项核对余额，借贷合计必须相等。保存整套期初会生成新的期初版本。", 13, AccountingStaff, HelpKeys.Accounting),
        Note(HelpKeys.Period, "会计期间", "按自然月组织凭证和报表。",
            "打开要处理的月份。未建立的期间可由店主在财务核算的期间页建立。", 13, AccountingStaff, HelpKeys.Accounting),
        Note(HelpKeys.Account, "科目", "按用途给账目分类，例如库存现金和库存商品。",
            "录入明细时选择启用的末级科目。", 13, AccountingStaff, HelpKeys.Accounting),
        Note(HelpKeys.Mapping, "业务映射", "决定收货、退款等业务自动记到哪些科目。",
            "核对当前月份与业务来源。需要调整时请由店主保存该月份的配置。", 13, AccountingStaff, HelpKeys.Accounting),
        Note(HelpKeys.DebitCredit, "借方和贷方", "借贷是记账方向，一张凭证的借贷合计必须相等。",
            "资产或费用增加通常记借方。负债、权益或收入增加通常记贷方。", 14, AccountingStaff, HelpKeys.Vouchers),
        Note(HelpKeys.VoucherDate, "凭证日期", "日期决定凭证进入哪个会计月份。",
            "按业务实际日期选择月份。红冲凭证记入当前开放期间。", 14, AccountingStaff, HelpKeys.Vouchers),
        Note(HelpKeys.Auxiliary, "辅助核算", "在科目下继续按客户、供应商、商品或仓库区分。",
            "按所选科目的要求填入相应辅助项。", 14, AccountingStaff, HelpKeys.Vouchers),
        Note(HelpKeys.Allocation, "核销", "把收付款和对应的未清款项配对。",
            "核对流水可用金额和未清余额，按较小的可用金额填写。", 15, AccountingStaff, HelpKeys.Cashflow),
        Note(HelpKeys.Aging, "账龄", "按到期天数查看还没结清的应收或应付。",
            "核对截止日、逾期区间、贷项与合计，再定位对应未清项。", 15, ReportReaders, HelpKeys.Cashflow),
        Note(HelpKeys.Difference, "结算差异", "比较平台应结金额和实际到账金额。",
            "对照平台回单、退款和佣金。由有权限的同事确认差异并记录依据。", 11, [Owner, Accountant, Cashier], HelpKeys.Cashflow),
        Note(HelpKeys.GrossProfit, "净毛利口径", "净毛利等于净销售收入减净出库成本。",
            "按发货确认收入和成本。退货扣减收入，并按原出库成本冲回。", 12, ReportReaders, HelpKeys.Analysis),
        Note(HelpKeys.RoleOwner, "店主操作帮助", "管理本店单据和账务。",
            "先确认店铺与权限。在已启用的核算页面查看可用操作。", roles: [Owner]),
        Note(HelpKeys.RoleAccountant, "会计操作帮助", "核对账目、未清项、凭证和报表。",
            "功能启用后可处理核销并预检月结，结账与重开请联系店主。", roles: [Accountant]),
        Note(HelpKeys.RoleViewer, "只读查看帮助", "当前角色可查询已授权的数据。",
            "先检查店铺、期间和筛选条件。需要写入时联系有权限的同事。", roles: [Viewer]),
        Note(HelpKeys.RoleCashier, "收银操作帮助", "核对本店收款、付款和可见流水。",
            "按店铺和日期核对交易，遇到差异时把对应单据交给有权限的同事。", roles: [Cashier]),
        Note(HelpKeys.RolePurchaser, "采购操作帮助", "跟进采购订单与到货进度。",
            "核对采购单和数量，并按店铺分工安排复核。", roles: [Purchaser]),
        Note(HelpKeys.RoleWarehouse, "仓管操作帮助", "核对实物库存和货物进出记录。",
            "按实际仓库核对数量和单据，并按店铺分工办理过账。", roles: [Warehouse]),
        Note(HelpKeys.ReadOnly, "当前角色无权执行此操作", "当前角色没有所需权限。",
            "核对所选店铺和角色，需要操作时请联系有权限的同事。"),
        Note(HelpKeys.PosLossApprovalRequired, "需防损审批", "本次操作超过店铺防损阈值，尚未入账。",
            "请让店主或有退款权限的同事打开「待审批事项」。通过后，保留原单和原输入，在申请的五分钟有效期内重试。"),
        Note(HelpKeys.PosLossRejected, "防损审批已拒绝", "本次操作未获批准，尚未入账。",
            "请取消本次操作或与审批人核对原因。确需继续时，修正内容后重新提交。"),
        Note(HelpKeys.FeatureUnavailable, "当前店铺尚未启用功能", "所选店铺暂不支持该操作。",
            "核对店铺是否选对，必要时请店主确认功能启用状态。"),
        Note(HelpKeys.PeriodMissing, "会计期间尚未建立", "所选月份还没有会计期间。",
            "请店主到财务核算的期间页建立月份，再返回查询。", 13, AccountingStaff),
        Note(HelpKeys.OpeningUnbalanced, "期初余额借贷不平", "借方和贷方的期初合计不相等。",
            "核对科目方向和金额，确认借贷合计相等后重新保存。", 13, AccountingStaff),
        Note(HelpKeys.VoucherUnbalanced, "凭证借贷不平", "分录借贷合计不相等，或分录未填完整。",
            "至少录入两行。每行只填借方或贷方，核对两边总额后重试。", 14, AccountingStaff),
        Note(HelpKeys.PeriodClosed, "会计期间已结账", "该操作的入账日期落在已关闭的期间。",
            "核对业务日期。确需修改已关闭期间时，请店主按规定评估重开。", 13, AccountingStaff),
        Note(HelpKeys.PeriodCloseBlocked, "月结检查未通过", "至少一项月结检查仍待处理。",
            "查看失败项，按提示处理未过账凭证、未清项或库存差异后重查。", 15, AccountingStaff),
        Note(HelpKeys.OverAllocation, "核销超过可用金额", "本次核销超过流水或未清项的可用余额。",
            "刷新两个余额，调低核销金额后再提交。", 15, AccountingStaff),
        Note(HelpKeys.RefundReturnRequired, "退款需要关联退货单", "已发货订单的退款需要对应的已过账退货单。",
            "核对退货单是否属于该订单且已过账，再关联退款。", 10, AccountingStaff),
        Note(HelpKeys.MappingInactive, "科目映射未启用", "业务对应的会计科目规则不可用。",
            "请店主核对当前期间和业务来源的映射，再重试原操作。", 13, AccountingStaff),
        Note(HelpKeys.WritePaused, "店铺处于维护模式", "维护期间可以查询，写入暂时停用。",
            "维护结束后刷新店铺状态，先查原操作结果再重试。"),
        Note(HelpKeys.InventoryNotEnabled, "库存功能尚未启用", "店铺还没有完成库存交割。",
            "店主可点击后台或进销存中的继续开店设置，先保存草稿并核对，再确认启用。已完成店铺从进销存查看期初记录。", 0, null, HelpKeys.InventoryOpening),
        Note(HelpKeys.UntrustedRefund, "退款确认校验失败", "系统无法确认退款通知来自可信渠道。",
            "请联系负责平台退款的同事核对通知与处理记录，避免重复登记。", 10, ReportReaders),
        Note(HelpKeys.UntrustedSettlement, "结算通知校验失败", "系统无法确认结算通知来自可信渠道。",
            "请联系负责平台结算的同事核对回单和通知处理记录。", 11, ReportReaders),
        Note(HelpKeys.Untrusted, "通知来源未通过校验", "系统未确认通知的可信来源。",
            "请有权限的同事核对来源与处理记录，避免重复登记。"),
        Note(HelpKeys.Validation, "输入资料需要检查", "有必填项未填，或格式、金额、数量不符合要求。",
            "按字段提示检查输入，修正后再次提交。"),
        Note(HelpKeys.Conflict, "当前状态与操作冲突", "单据可能已经处理，或数据版本已变化。",
            "刷新原单据并检查处理结果，确认仍需提交后再操作。"),
        Note(HelpKeys.Unavailable, "服务暂时不可用", "这次请求未获得确定的处理结果。",
            "先查询原单据。页面仍保留本次操作时，可按原内容重试。"),
        Note(HelpKeys.OverReceipt, "超过采购剩余数量", "本次收货数量超过采购行剩余量。",
            "刷新采购单，核对其他收货记录，按最新剩余量修正本次数量。", 8, Stock),
        Note(HelpKeys.OverReturn, "超过原收货可退数量", "本次退货数量超过原收货行可退量。",
            "刷新原收货单和退货记录，按最新可退数量修正本次退货。", 8, Stock),
        Note(HelpKeys.StocktakeStale, "盘点期间库存已变动", "库存已变化，原盘点草稿不能过账。",
            "刷新库存，重新清点并新建盘点草稿，核对差异后再过账。", 8, Stock),
        Note(HelpKeys.InsufficientStock, "可用库存不足", "本次出库需要的库存超过当前可用量。",
            "核对源仓或原收货仓的可用量和其他出库记录，再按实际数量处理。", 8, Stock),
        Note(HelpKeys.WarehouseInactive, "仓库已停用", "单据引用的仓库当前不可用。",
            "刷新仓库清单，请店主核对仓库状态后再处理原单据。", 8, Stock),
        Note(HelpKeys.TransferMismatch, "调拨库存记录不一致", "调出与调入记录的数量或金额无法对应。",
            "先查询原调拨单和两仓库存变动，交由店主核对处理结果。", 8, Stock),
        .. FinanceTopics()
    ];

    private static readonly IReadOnlyDictionary<string, HelpTopic> ByKey =
        Topics.ToDictionary(topic => topic.Key, StringComparer.Ordinal);

    public static IReadOnlyList<HelpTopic> All { get; } = Array.AsReadOnly(Topics);

    public static HelpTopic? Find(string? key) =>
        key is not null && ByKey.TryGetValue(key, out var topic) ? topic : null;

    private static HelpTopic Page(string key, string title, string summary, int version, string[] roles,
        string[] steps, string[]? related = null) =>
        new(key, title, summary, [new HelpSteps(steps)], [title], roles, version, related ?? []);

    private static HelpTopic Note(string key, string title, string summary, string action,
        int version = 0, string[]? roles = null, params string[] related) =>
        new(key, title, summary, [new HelpParagraph(action)], [title], roles ?? [], version, related);
}
