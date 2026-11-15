#nullable enable
using static eShop.ClientApp.Services.Help.HelpRoles;

namespace eShop.ClientApp.Services.Help;

public static partial class HelpCatalog
{
    private static HelpTopic[] FinanceTopics() =>
    [
        Page(HelpKeys.FirstSetup, "第一次开账", "准备一套能对上期初余额的新账。", 13, [Owner],
            ["在财务核算建立首个会计期间，确认启用月份。",
             "录入完整期初余额，核对各科目与辅助项，保存前确认借贷相等。",
             "检查收货、销售、退款等业务的科目映射。",
             "打开试算平衡，核对期初借贷和旧账交接记录。"]),
        Page(HelpKeys.DailyWork, "日常记账", "业务单据与凭证逐项核对。", 14, AccountingStaff,
            ["确认收货和发货单据已过账。", "核对退货、退款和平台结算是否对应原业务。",
             "按来源筛选自动凭证，核对借贷和金额。", "按实际需要处理未清项和手工凭证。"]),
        new(HelpKeys.MonthEnd, "月结向导", "按顺序检查所选期间。清单勾选只用于自查。",
            [
                new HelpSteps(["处理未过账凭证。", "核对凭证借贷平衡。", "处理期间末负库存。",
                    "核销应付未清项和贷项。", "核销应收未清项和贷项。",
                    "确认试算平衡。", "确认前序期间均已结账。"]),
                new HelpWarning("由店主在月结页重新查询并确认结账。结账后本期只读。")
            ], ["月末", "期末", "结账检查"], AccountingStaff, 15, []),
        Note(HelpKeys.Refunds, "退款对账", "核对订单实际退款及其对应的资金或应收记录。",
            "按内部订单编号查询，已发货订单应核对原退货单。", 10, AccountingStaff, HelpKeys.Cashflow),
        Note(HelpKeys.ReportAuxiliary, "明细账辅助核算", "按辅助项缩小明细账范围。",
            "先选择科目，再按单据中的辅助核算键筛选。", 13, ReportReaders, HelpKeys.Reports),
        Page(HelpKeys.ReportExport, "怎样导出财务报表", "按当前查询条件导出，已结账期间也可导出。", 13, ReportReaders,
            ["先查询报表并核对店铺、期间与筛选条件。", "CSV 适合导入其他系统，Excel 适合继续核对，PDF 适合打印或存档。",
             "单次最多 100,000 行。明细账过大时，可按月份、科目或辅助核算分开导出。",
             "选择格式后点击导出，在保存窗口选择文件夹。"], [HelpKeys.Reports]),
        Note(HelpKeys.ReportExportTooLarge, "报表超过导出行数上限", "单次最多导出 100,000 行。",
            "缩小日期范围或筛选科目及辅助核算，查询后分批导出。", 13, ReportReaders),
        Note(HelpKeys.ReportPeriodNotFound, "会计期间不存在", "服务端找不到所选会计期间。",
            "核对店铺和月份，选择已建立的期间并重新查询。", 13, ReportReaders),
        Note(HelpKeys.ReportInvalidFile, "服务返回的报表文件无效", "下载内容与所选格式不符或文件不完整。",
            "刷新报表后重新导出。若反复失败，请联系店主核对服务版本。", 13, ReportReaders),
        Note(HelpKeys.ReportSaveFailed, "报表未能保存", "客户端无法将报表写入所选位置。",
            "检查文件夹写入权限和剩余空间，再选择可写入的位置保存。", 13, ReportReaders),
        Term(HelpKeys.TermDebit, "借方", "记账方向之一。资产或费用增加通常记借方。", 13, ReportReaders, "借", "借贷"),
        Term(HelpKeys.TermCredit, "贷方", "记账方向之一。负债、权益或收入增加通常记贷方。", 13, ReportReaders, "贷", "借贷"),
        Term(HelpKeys.TermOpening, "期初余额", "开始使用系统或进入新期间时已有的余额。", 13, ReportReaders, "开账", "期初"),
        Term(HelpKeys.TermVoucher, "凭证", "记录业务的科目、借贷和金额。", 14, ReportReaders, "记账", "分录"),
        Term(HelpKeys.TermReversal, "红冲", "用反向凭证抵消原凭证，保留原记录。", 14, ReportReaders, "冲销", "反向"),
        Term(HelpKeys.TermLedger, "总账", "按科目汇总余额与本期借贷发生额。", 13, ReportReaders, "科目余额"),
        Term(HelpKeys.TermDetail, "明细账", "逐笔查看科目涉及的业务和凭证。", 13, ReportReaders, "明细", "流水"),
        Term(HelpKeys.TermTrial, "试算平衡", "核对期初、本期发生额和期末的借贷合计。", 13, ReportReaders, "试算", "平衡"),
        Term(HelpKeys.TermReceivable, "应收账款", "店铺应该收回、尚未结清的款项。", 0, [], "应收", "欠款"),
        Term(HelpKeys.TermPayable, "应付账款", "店铺应该支付、尚未结清的款项。", 0, [], "应付", "暂估应付"),
        Term(HelpKeys.TermAdvance, "预收款", "交货或提供服务前已经收到的款项。", 0, [], "预收", "预付款"),
        Term(HelpKeys.TermAllocation, "核销", "把收付款与对应款项配对，更新未清余额。", 15, ReportReaders, "销账", "对冲"),
        Term(HelpKeys.TermAging, "账龄", "按到期天数划分未结清款项。", 15, ReportReaders, "逾期", "账期"),
        Term(HelpKeys.TermOpenItem, "未清项", "还剩余额没有结清的一笔应收或应付。", 15, ReportReaders, "欠款", "余额"),
        Term(HelpKeys.TermSettlement, "结算", "计算并确认应付或实付金额。", 0, [], "到账", "实结"),
        Term(HelpKeys.TermFee, "佣金", "平台按规则扣取的服务费用。", 0, [], "平台费", "手续费"),
        Term(HelpKeys.TermGrossProfit, "毛利", "销售净收入减去与销售对应的净出库成本。", 0, [], "利润", "成本"),
        Term(HelpKeys.TermPeriod, "会计期间", "将账目按固定日期范围归集，店铺按自然月核算。", 13, ReportReaders, "月份", "会计月"),
        Term(HelpKeys.TermClose, "结账", "检查完一个期间的账后将该期间设为只读。", 15, ReportReaders, "月结", "闭期"),
        Term(HelpKeys.TermReopen, "重开期间", "按流程将已结账月份恢复为可写，并保留审计。", 15, AccountingStaff, "反结账", "重开"),
        Term(HelpKeys.TermCashflow, "现金流量表", "汇总期初、流入、流出和期末现金。", 13, ReportReaders, "资金", "现金流"),
        Term(HelpKeys.TermBalance, "资产负债表", "展示期末的资产、负债和所有者权益。", 13, ReportReaders, "资产", "权益"),
        Term(HelpKeys.TermIncome, "利润表", "汇总收入、成本、费用和净利润。", 13, ReportReaders, "净利润", "损益"),
        Term(HelpKeys.TermAuxiliary, "辅助核算", "在同一科目下按客户、供应商等对象区分账目。", 13, ReportReaders, "客户", "供应商"),
        Term(HelpKeys.TermMapping, "科目映射", "将不同业务动作对应到记账科目。", 13, AccountingStaff, "映射", "自动过账")
    ];

    private static HelpTopic Term(string key, string title, string definition, int version, string[] roles, params string[] keywords) =>
        new(key, title, definition, [new HelpParagraph(definition)], keywords, roles, version, []);
}
