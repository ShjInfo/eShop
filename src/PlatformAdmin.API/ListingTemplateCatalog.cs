using System.Globalization;
using eShop.StoreCommerce;

namespace eShop.PlatformAdmin.API;

internal static class ListingTemplateCatalog
{
    public static IReadOnlyList<ListingEditTemplate> Templates { get; } = Array.AsReadOnly(new ListingEditTemplate[]
    {
        G("G01","家清纸品","抽纸一提","少发按未交付明细退款", T("spec","规格"),T("unit","销售单位"),M("price","销售单价"),N("stock","计划可售数量",0)),
        G("G02","家具与家居用品","二手办公椅","唯一实物登记后方可售，退货按原实物核对",T("unit_id","唯一实物编号"),T("condition","成色及瑕疵"),M("price","销售单价"),T("handover","交付方式")),
        G("G03","数码设备与小家电","二手手机","核对型号和唯一库存号，退款按原机退回",T("model","型号"),T("serial","设备序列号"),T("condition","成色及瑕疵"),M("price","销售单价")),
        G("G04","办公及包装耗材","快递纸箱","整箱换算、阶梯价及部分退款按成交分摊执行",T("spec","箱件规格"),N("units_per_box","每箱件数"),M("price","每箱基础价"),T("tiers","阶梯数量与单价")),
        G("G05","成品鲜花与礼盒","生日花束","变更品种或规格须经客户确认",T("composition","花材及规格"),M("price","每束单价"),D("delivery_day","可交付日期"),T("region","配送范围")),
        G("G06","标准配件与耗材","空调滤网","滤网和安装独立计价、履约与退款",T("model","适配型号"),T("spec","滤网规格"),M("price","滤网单价"),M("install_fee","安装费")),
        G("G07","宠物清洁与用品","袋装猫砂","锁定袋数、每袋重量和袋价",T("spec","规格"),N("grams","每袋克重"),M("price","每袋单价"),N("stock","计划可售袋数",0)),
        Food("G08", "单点热菜", "番茄炒蛋", "每盘售价",
            T("dish_portion", "每盘份量（克数或参考人数）")),
        Food("G09", "米饭套餐", "卤鸡饭套餐", "每套售价",
            T("meal_contents", "分行填写主菜：、米饭：、配菜：及各项份量"),
            M("meal_main_amount","主菜成交分摊",0.01m),M("meal_rice_amount","米饭成交分摊",0.01m),M("meal_side_amount","配菜成交分摊",0.01m))
            with { Version=2, Rule="三项分摊合计须等于套餐售价。未交付项按成交时的分摊退款。" },
        Food("G10", "面食与粉类", "红烧牛肉面", "每碗售价",
            T("bowl_contents", "每碗面或粉、配料及份量"),
            C("broth", "汤底交付方式", "汤面同装", "汤面分装", "无汤")),
        Food("G11", "小吃与点心", "猪肉白菜水饺", "每份售价",
            N("pieces_per_portion", "每份件数"),
            C("serving", "出餐方式", "热食", "常温", "冷食")),
        Download("D01","表格与记录模板","家庭记账表",T("software","适用软件")),
        Download("D02","讲义与练习资料","烘焙讲义",T("audience","适合人群")),
        Download("D03","可下载设计文件","图标包",T("formats","素材格式")),
        Download("D04","可下载工具","表格转换工具",T("system","支持的系统及版本")),
        S("S01","标准跑腿","同城送文件","取送范围、签收与退件按约定记录", T("region","取送范围"),M("fee","基础跑腿费"),N("distance","基础距离（米）"),T("handover","签收人、改派和退件交接要求")),
        S("S02","标准保洁","两小时上门","校验档期，超时加项经客户确认", N("minutes","套餐分钟数"),M("fee","套餐价格"),T("scope","套餐包含的清洁区域及项目"),M("extra_fee","超时加项单价"),C("extra_unit","加项计量口径","按分钟","按项")),
        S("S03","搬运搬家","小型搬家","件数、楼层与路程锁价，现场加价须确认", M("piece_fee","每件费"),M("floor_fee","每层费"),M("distance_fee","每公里费"),T("scope","搬运范围"),T("floor_basis","起终点楼层、电梯及楼层计费口径")),
        S("S04","上门维修安装","灯具安装","上门、人工和配件分列", M("visit_fee","上门费"),M("labor_fee","每小时人工费"),T("parts","配件名称、规格和分项单价"),T("scope","上门服务范围"),T("acceptance","各工项的试用或验收条件")),
        S("S05","临时装卸","两人仓库卸货","逐人占档、确认工时，超额须客户确认", N("workers","安排人数"),N("max_hours","预付人工时上限"),M("hour_fee","每人工时单价"),T("scope","作业内容及地点")),
        S("S06","短时作业协作","临时分拣","排班与工时逐人记录，缺员按实结算", T("shift","班次安排"),N("workers","安排人数"),M("hour_fee","每人工时单价"),T("scope","岗位及地点")),
        S("S07","标准预约咨询","三十分钟咨询","核对人员准入及档期，按确认时段计算退款", T("qualification","准入资料编号"),N("minutes","预约分钟数"),M("fee","预约费"),T("cancel","取消约定")),
        S("S08","文书与审阅","合同审阅","原材料限权，书面成果逐项验收", M("risk_fee","风险清单费"),M("opinion_fee","书面意见费"),T("delivery","两项成果的文件格式和验收要求"),T("access","材料授权范围"),N("risk_due_days","风险清单交付时限（确认材料后天数）",0),N("opinion_due_days","书面意见交付时限（确认材料后天数）",0)),
        S("S09","翻译与设计","文件翻译","锁定报价、字数或包价及修改次数", T("languages","源语言与目标语言"),C("billing","计价方式","按字数","固定包价"),M("fee","所选方式单价"),N("revisions","含修改次数",0),T("delivery","交付时限及标准")),
        S("S10","经营事务支持","资料整理","目录与摘要独立验收，限制原材料访问", M("index_fee","归档目录费"),M("summary_fee","整理摘要费"),T("access","材料授权范围"),T("delivery","交付时限及标准")),
        S("S11","房源与场地引荐","仓库引荐","授权和正式租赁合同经复核后方可发起佣金支付。意向书不触发收费", M("base_fee","基础引荐费",0.01m),M("result_fee","成交佣金",0.01m),T("scope","引荐标的及服务范围"),T("authorization","引荐授权凭据索引"),T("deadline","基础服务及成交核验期限"),T("proof","正式签约证据要求")),
        S("S12","商务供需撮合","供应对接","按经复核的正式采购合同触发结果费，同一成交不得重复收费", M("base_fee","基础服务费",0.01m),M("result_fee","成交结果费",0.01m),T("scope","供需标的及对接范围"),T("authorization","双方授权凭据索引"),T("proof","正式成交证据要求"),T("deadline","服务及结果核验期限")),
        Event("S13","体验与课程场次","烘焙课","按席位付费、逐席核销和退款",false),
        Event("S14","讲座与公开活动","社区讲座","支持零元登记。场次取消时免费撤销，实收票款原路退",true),
        S("S15","礼仪接待","开业迎宾","人员替换须客户确认，未履约项目按成交明细退款", T("staff","岗位及人数"),T("schedule","人员及上岗时段"),M("fee","分项报价"),T("acceptance","派工验收要求")),
        S("S16","主持与演出","庆典主持和演出","主持和节目分别报价，未经确认的替演不计费", T("program","主持流程和节目清单"),T("schedule","人员及档期"),M("host_fee","主持费"),M("show_fee","演出费"),N("host_minutes","约定主持分钟数"),N("program_count","约定节目数")),
        S("S17","摄影摄像","婚礼跟拍","按拍摄分钟和作品份数分列计价与退款", N("minutes","拍摄分钟数"),M("minute_fee","每分钟费用"),N("pieces","交付作品份数"),M("piece_fee","每份作品费"),T("delivery","交付期限、格式及使用范围")),
        S("S18","花艺与庆典布置","开业花艺布置","分别确认布场、撤场与材料归属，缺项按成交明细退款", T("venue","场地及授权凭据索引"),T("schedule","布场与撤场时段"),M("setup_fee","布场费"),M("removal_fee","撤场费"),M("material_fee","材料费"),T("materials","材料清单及租赁、买断归属")),
        DraftService("S19","专项清洗与养护","油烟机深洗","先核对清洗对象及报价","按台或区域核对交付。超出报价的项目由客户确认，漏做项目按成交明细处理。",
            T("scope","设备、材质及要清洗的部位"),C("billing","计价单位","台","平方米","区域"),N("quantity","预计计费数量"),M("unit_fee","每计价单位费用"),T("acceptance","完工标准及检查方式")),
        DraftService("S20","代办与现场协助","代递交材料","先核对事项、授权及报价","材料交接、正式递交、取回结果按约定分别验收。等候超时须重新确认费用。",
            T("scope","地点、事项及代办范围"),T("authorization","允许代为办理的事项及授权时限"),C("delivery","交付目标","到场协助","递交并取得回执","取回结果并交接"),N("wait_minutes","已含等候分钟数",0),M("base_fee","基础服务费"),M("wait_fee","每额外等候分钟费用")),
        DraftService("S21","宠物日常照护","上门喂猫","先核对照护计划及报价","按次验收，漏访和缩短服务时长按该次约定处理。临时加项由客户确认。",
            T("scope","照护项目、地点和特殊注意事项"),N("pets","照护只数"),N("visits","计划上门次数"),N("minutes","每次服务分钟数"),M("visit_fee","每次费用"),T("handover","联系人、钥匙交接及异常处理")),
        DraftService("S22","数字资料加工","录音转写","先核对材料及报价","锁定输入数量及交付批次，按交付版本逐批验收。返工中的批次保持待验收。",
            T("access","原资料使用范围和归还或删除约定"),C("billing","计价单位","页","音频分钟","条记录"),N("quantity","预计计费数量"),M("unit_fee","每计价单位费用"),N("batches","交付批次数"),T("delivery","交付格式和每批截止时间"),T("acceptance","抽检范围及允许差错标准")),
        DraftService("S23","门店巡检与现场记录","展陈巡检","先核对点位及报价","按本次任务的点位和清单验收，漏检可补交或按点位处理。",
            T("scope","地址、点位清单及逐点检查事项"),T("schedule","巡检日期及时段"),N("points","点位数"),M("point_fee","每点位费用"),T("delivery","逐点照片、报告与异常记录要求")),
        DraftService("S24","连续预约服务","四次上门园艺养护","先核对预约计划及报价","按预约次数确认交付，同一次不得重复核销。退款按成交时的单次分摊金额处理。",
            T("scope","每次服务地点及内容"),N("visits","总次数"),N("minutes","每次服务分钟数"),N("valid_days","约定有效天数"),M("package_fee","套餐总价"),T("allocation","单次分摊规则"),T("cancel","改期、取消和未使用次数的处理方式")),
        DraftService("S25","设备与道具租用","活动音响租用","先核对租期、租金及押金","租金、押金及损坏争议分开处理。按实物编号和交接记录核对归还。",
            T("scope","设备规格、数量和实物编号清单"),N("rental_days","约定租用天数"),M("rental_fee","约定租期租金"),M("deposit","可退押金金额"),T("handover","交付和归还时间、地点及配件清单"),T("acceptance","成色及功能核验、逾期或损坏处理")),
        DraftService("S26","周期巡检与维保","门店设备月度巡检","先核对维保计划及报价","巡检、故障响应、实际维修和配件分别记录。额外维修和配件由客户另行确认。",
            T("scope","设备及巡检项目清单"),N("months","约定服务月数"),N("visits","每月巡检次数"),N("response_hours","故障响应时限（小时）"),M("monthly_fee","每月基础服务费"),T("parts","维修人工及配件追加报价口径"),T("delivery","按次报告和月度验收要求")),
        DraftService("S27","长期托管及复杂代办","宠物寄养、物品托管或多环节代办","先核对范围、分段安排及报价","按接管、中途记录、转交或终止分别确认。只有已核对的服务项目可以结算。",
            T("scope","托管对象或代办事项、数量及责任边界"),T("authorization","接管或代办授权及可转交范围"),N("days","约定服务天数"),M("daily_fee","每个服务日费用"),N("review_days","每隔多少天核对中途记录"),T("handover","初始状态、联系人及最终交回条件"),T("cancel","异常通知、提前终止及费用分摊")),
        DraftService("S28","固定价上门检测","空调上门检测","固定价直接下单","检测费只含约定范围内上门检测与报告。维修和配件须另行报价、确认及付款。",
            T("scope","适用机型与检测范围"), T("region","上门服务区域"), T("schedule","可预约时段"),
            M("visit_fee","每次检测费",0.01m), T("delivery","检测报告内容与交付期限"), T("cancel","改期与取消规则")),
        DraftService("S29","按件洗护","衬衫干洗","按件直接下单","按原件交接与验收，需改价时先经客户确认。",
            T("scope","可收品种及材质"), N("quantity","预约件数"), M("unit_fee","每件费用",0.01m),
            T("handover","取送安排及原状瑕疵记录"), T("delivery","交还期限及逐件验收要求")),
        DraftService("S30","平面设计与排版","店铺菜单设计","先核对需求及报价","按稿件版本及轮次验收。新增设计或修改先确认费用。",
            T("scope","尺寸、版数及设计范围"), M("fee","报价金额",0.01m), N("revisions","含修改轮次",0),
            T("delivery","交付格式、源文件及期限"), T("rights","客户供稿授权和成果使用范围")),
        DraftService("S31","定制团餐","企业午餐","先核对菜单及报价","锁定人数、菜单与分批送达安排，换菜或增减餐须确认。",
            T("scope","菜单、份量及已知过敏原"), N("quantity","预订份数"), N("minimum","最低起订份数"),
            M("unit_fee","每份费用",0.01m), M("prepayment","预付款"), T("delivery","送达地点、批次及时段"),
            T("cancel","取消、减量和退款规则")),
        DraftService("S32","宠物预约洗护","小型犬基础洗护","选规格与档期后直接下单","按约定项目验收，追加除结等服务须经客户确认。",
            T("scope","宠物体型、适用条件及基础项目"), T("schedule","可预约时段"), M("fee","每次费用",0.01m),
            T("handover","交接状态和异常联系人"), T("acceptance","完工验收及异常处理")),
        Info("I01","出租或出售供给","仓库出租",T("subject","标的及地址"),T("authorization","出租或出售授权凭据索引"),T("terms","租售条件")),
        Info("I02","求租求购需求","求租商铺",T("usage","标的用途"),T("budget","参考预算")),
        Info("I03","招聘岗位","装卸工招聘",T("employer","用工主体及授权凭据索引"),T("work","工作地点、时段及内容"),T("compensation","薪酬说明")),
        Info("I04","求职意向","周末场务求职",T("availability","意向岗位和可安排的时间"),T("disclosure","资料披露范围")),
        Info("I05","个人转让及求购","转让二手书桌",C("direction","信息性质","转让","求购"),T("condition","物品描述和状态")),
        Info("I06","回收供需","手机回收信息",C("role","发布人身份","物主","回收方"),T("item","回收物品和状况"),T("authorization","回收方授权凭据索引",false))
    });

    // Version 1 definitions come from the original 35-category rollout; shop drafts pin these versions.
    internal static IReadOnlyList<ListingEditTemplate> HistoricalTemplates { get; } = Array.AsReadOnly(new ListingEditTemplate[]
    {
        Food("G09", "米饭套餐", "卤鸡饭套餐", "每套售价", T("meal_contents", "每套所含主菜、米饭、配菜及各项份量")),
        LegacyService("S01","标准跑腿","同城送文件","取送范围、签收与退件按约定记录", T("region","取送范围"),M("fee","基础跑腿费"),N("distance","基础距离（米）"),T("handover","交接要求")),
        LegacyService("S02","标准保洁","两小时上门","校验档期，超时加项经客户确认", N("minutes","套餐分钟数"),M("fee","套餐价格"),T("scope","保洁清单"),M("extra_fee","超时加项单价")),
        LegacyService("S03","搬运搬家","小型搬家","件数、楼层与路程锁价，现场加价须确认", M("piece_fee","每件费"),M("floor_fee","每层费"),M("distance_fee","每公里费"),T("scope","搬运范围")),
        LegacyService("S04","上门维修安装","灯具安装","上门、人工和配件分列", M("visit_fee","上门费"),M("labor_fee","每小时人工费"),T("parts","配件及分项计价"),T("scope","上门服务范围")),
        LegacyService("S05","临时装卸","两人仓库卸货","逐人占档、确认工时，超额须客户确认", N("workers","安排人数"),N("max_hours","预付人工时上限"),M("hour_fee","每人工时单价"),T("scope","作业内容及地点")),
        LegacyService("S06","短时作业协作","临时分拣","排班与工时逐人记录，缺员按实结算", T("shift","班次安排"),N("workers","安排人数"),M("hour_fee","每人工时单价"),T("scope","岗位及地点")),
        LegacyService("S07","标准预约咨询","三十分钟咨询","核对人员准入及档期，按确认时段计算退款", T("qualification","准入资料编号"),N("minutes","预约分钟数"),M("fee","预约费"),T("cancel","取消约定")),
        LegacyService("S08","文书与审阅","合同审阅","原材料限权，书面成果逐项验收", M("risk_fee","风险清单费"),M("opinion_fee","书面意见费"),T("delivery","交付时限及标准"),T("access","材料授权范围")),
        LegacyService("S09","翻译与设计","文件翻译","锁定报价、字数或包价及修改次数", T("languages","源语言与目标语言"),C("billing","计价方式","按字数","固定包价"),M("fee","所选方式单价"),N("revisions","含修改次数",0),T("delivery","交付时限及标准")),
        LegacyService("S10","经营事务支持","资料整理","目录与摘要独立验收，限制原材料访问", M("index_fee","归档目录费"),M("summary_fee","整理摘要费"),T("access","材料授权范围"),T("delivery","交付时限及标准")),
        LegacyService("S11","房源与场地引荐","仓库引荐","授权和正式租赁合同经复核后方可发起佣金支付。意向书不触发收费", M("base_fee","基础引荐费",0.01m),M("result_fee","成交佣金",0.01m),T("scope","引荐标的及服务范围"),T("authorization","引荐授权凭据索引"),T("deadline","基础服务及成交核验期限"),T("proof","正式签约证据要求")),
        LegacyService("S12","商务供需撮合","供应对接","按经复核的正式采购合同触发结果费，同一成交不得重复收费", M("base_fee","基础服务费",0.01m),M("result_fee","成交结果费",0.01m),T("scope","供需标的及对接范围"),T("authorization","双方授权凭据索引"),T("proof","正式成交证据要求"),T("deadline","服务及结果核验期限")),
        LegacyEvent("S13","体验与课程场次","烘焙课","按席位付费、逐席核销和退款",false),
        LegacyEvent("S14","讲座与公开活动","社区讲座","支持零元登记。场次取消时免费撤销，实收票款原路退",true),
        LegacyService("S15","礼仪接待","开业迎宾","人员替换须客户确认，未履约项目按成交明细退款", T("staff","岗位及人数"),T("schedule","人员及上岗时段"),M("fee","分项报价"),T("acceptance","派工验收要求")),
        LegacyService("S16","主持与演出","庆典主持和演出","主持和节目分别报价，未经确认的替演不计费", T("program","主持流程和节目"),T("schedule","人员及档期"),M("host_fee","主持费"),M("show_fee","演出费")),
        LegacyService("S17","摄影摄像","婚礼跟拍","按拍摄分钟和作品份数分列计价与退款", N("minutes","拍摄分钟数"),M("minute_fee","每分钟费用"),N("pieces","交付作品份数"),M("piece_fee","每份作品费"),T("delivery","交付期限、格式及使用范围")),
        LegacyService("S18","花艺与庆典布置","开业花艺布置","分别确认布场、撤场与材料归属，缺项按成交明细退款", T("venue","场地及授权凭据索引"),T("schedule","布场与撤场时段"),M("setup_fee","布场费"),M("removal_fee","撤场费"),M("material_fee","材料费"),T("materials","材料清单及租赁、买断归属")),
    });

    private static ListingEditTemplate LegacyService(string code,string name,string example,string rule,params ListingEditField[] fields)=>
        New(code,name,"服务商品",code is "S01" or "S02" or "S07"?"选服务或档期":"先核对需求及报价",example,rule,fields);

    private static ListingEditTemplate LegacyEvent(string code,string name,string example,string rule,bool freeAllowed)=>
        New(code,name,"场次报名","按场次报名",example,rule,
            [D("date","活动日期"),T("hours","开始及结束时间"),T("venue","地址"),N("capacity","名额"),M("seat_price","每席票价",freeAllowed?0:0.01m),T("cancel","取消说明")]);

    public static object MaintenanceView(ListingEditTemplate template,bool details=false)=>new
    {
        template.Code,template.Name,ListingVersion=template.Version,ListingGroup=template.Group,
        ListingMode=template.Mode,ListingExample=template.Example,ListingRule=template.Rule,
        ListingServiceFamily=template.ServiceFamily,ListingAvailability=template.DraftOnly?"仅提案及草稿":"可用模板",
        ListingFields=details?template.Fields:null, ListingAgreement=details?template.Agreement:null
    };

    public static Dictionary<string,string> Normalize(ListingEditTemplate template, Dictionary<string,string>? values)
    {
        var result=new Dictionary<string,string>(StringComparer.Ordinal);
        if(values is null || values.Count>template.Fields.Length)
            throw Invalid("请使用所选模板的字段。");
        var fields=template.Fields.ToDictionary(f=>f.Key,StringComparer.Ordinal);
        foreach(var (key,raw) in values)
        {
            if(!fields.TryGetValue(key,out var field))throw Invalid("草稿包含所选模板以外的字段。");
            if(string.IsNullOrWhiteSpace(raw))continue;
            var value=raw.Trim().Replace("\r\n","\n");
            if(value.Length>800||value.Any(c=>char.IsControl(c)&&c!='\n'))throw Invalid($"{field.Label}内容无效。");
            result[key]=field.Kind switch
            {
                "money" when decimal.TryParse(value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var amount)
                    && amount>=field.Minimum&&amount<=1000000000m&&decimal.Round(amount,2)==amount=>amount.ToString("0.00",CultureInfo.InvariantCulture),
                "integer" when int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out var number)
                    && number>=field.Minimum=>number.ToString(CultureInfo.InvariantCulture),
                "date" when DateOnly.TryParseExact(value,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _)=>value,
                "choice" when field.Options!.Contains(value,StringComparer.Ordinal)=>value,
                "text"=>value,
                _=>throw Invalid($"{field.Label}不符合模板要求。")
            };
        }
        foreach(var field in template.Fields.Where(IsFixedEvidence))
            result.TryAdd(field.Key,field.Options![0]);
        return result;
    }

    public static string[] Missing(ListingEditTemplate template,IReadOnlyDictionary<string,string> fields)
    {
        var missing=template.Fields.Where(x=>x.Required&&!IsFixedEvidence(x)&&!fields.ContainsKey(x.Key)).Select(x=>x.Label).ToList();
        if(template.Code=="I06"&&fields.GetValueOrDefault("role")=="回收方"&&!fields.ContainsKey("authorization"))
            missing.Add("回收方授权凭据索引");
        return missing.ToArray();
    }

    private static ListingEditTemplate G(string code,string name,string example,string rule,params ListingEditField[] fields)=>
        New(code,name,"实物销售","按商品下单",example,rule,fields);
    private static ListingEditTemplate Food(string code, string name, string example, string priceLabel, params ListingEditField[] details) =>
        New(code, name, "餐饮菜品", "固定份量，按所选交付方式出餐", example,
            "记录售价、份量和交付方式。缺货或需换菜时先征得顾客同意。",
            [
                M("price", priceLabel, 0.01m),
                ..details,
                T("ingredients", "主要食材"),
                T("allergens", "已知过敏原及共用设备提示"),
                C("fulfillment", "售卖方式", "堂食", "到店自取", "配送", "堂食及到店自取", "到店自取及配送", "堂食及配送", "堂食、到店自取及配送"),
                T("availability", "供应日期及时段"),
                T("options", "口味或餐具备注（如免辣、不加葱）", false)
            ]) with { DraftOnly = true };
    private static ListingEditTemplate S(string code,string name,string example,string rule,params ListingEditField[] fields)=>
        Service(New(code,name,"服务商品",code is "S01" or "S02" or "S07"?"选服务或档期":"先核对需求及报价",example,rule,fields));
    private static ListingEditTemplate DraftService(string code,string name,string example,string mode,string rule,params ListingEditField[] fields)=>
        Service(New(code,name,"服务商品",mode,example,rule,fields) with {DraftOnly=true});
    private static ListingEditTemplate Download(string code,string name,string example,ListingEditField specific)=>
        New(code,name,"数字下载","付款后下载",example,"按成交文件版本发放访问权，退款后撤销后续下载权",
            [T("version","交付文件版本"),T("license","使用许可"),M("price","下载价格",0.01m),N("access_days","下载有效天数"),specific]);
    private static ListingEditTemplate Event(string code,string name,string example,string rule,bool freeAllowed)=>
        Service(New(code,name,"场次报名","按场次报名",example,rule,
            [D("date","活动日期"),T("hours","开始及结束时间"),T("venue","地址"),N("capacity","名额"),M("seat_price","每席票价",freeAllowed?0:0.01m),T("cancel","取消说明")]));

    private static ListingEditTemplate Service(ListingEditTemplate template)
    {
        var (checkpoints,evidence)=ListingServiceAgreementLayout.For(template.Code);
        var scope=new List<string>();
        var pricing=new List<string>();
        var delivery=new List<string>();
        foreach(var field in template.Fields)
        {
            if(field.Key is "handover" or "delivery" or "proof" or "acceptance" or "materials" or "cancel" or "risk_due_days" or "opinion_due_days")delivery.Add(field.Key);
            else if(field.Kind is "money" or "integer"||field.Key is "billing" or "extra_unit" or "floor_basis" or "parts" or "allocation")pricing.Add(field.Key);
            else scope.Add(field.Key);
        }
        var family=template.Code switch
        {
            "S01" or "S03" or "S20"=>"跑腿、搬运与代办",
            "S02" or "S04" or "S19" or "S26" or "S28" or "S29"=>"清洗、安装与维保",
            "S05" or "S06"=>"临时用工",
            "S07" or "S08" or "S09" or "S10" or "S22" or "S23"=>"咨询、文书与经营支持",
            "S11" or "S12"=>"引荐与撮合",
            "S15" or "S16" or "S17" or "S18" or "S25"=>"礼艺、影像与设备租用",
            "S21" or "S24" or "S27"=>"日常照护、连续预约与托管",
            _=>null
        };
        return template with {Version=2,ServiceFamily=family,Fields=[..template.Fields,..evidence],
            Agreement=new(scope.ToArray(),pricing.ToArray(),delivery.ToArray(),checkpoints)};
    }

    private static bool IsFixedEvidence(ListingEditField field)=>
        field.Key.StartsWith(ListingAgreementLayout.EvidencePrefix,StringComparison.Ordinal)&&field.Options is {Length:1};
    private static ListingEditTemplate Info(string code,string name,string example,params ListingEditField[] details)=>
        New(code,name,"信息发布","发布信息",example,"仅发布、联系和撤回，不创建交易订单或支付",
            [T("region","所在区域"),D("expires","有效截止日期"),T("contact","联系安排"),..details]);
    private static ListingEditTemplate New(string code,string name,string group,string mode,string example,string rule,ListingEditField[] fields)=>
        new(code,1,name,group,mode,example,rule,[T("description","商品或服务说明"),..fields]);
    private static ListingEditField T(string key,string label,bool required=true)=>new(key,label,"text",required);
    private static ListingEditField M(string key,string label,decimal min=0)=>new(key,label,"money",true,min);
    private static ListingEditField N(string key,string label,int min=1)=>new(key,label,"integer",true,min);
    private static ListingEditField D(string key,string label)=>new(key,label,"date",true);
    private static ListingEditField C(string key,string label,params string[] options)=>new(key,label,"choice",true,Options:options);
    private static ShopRegistrationException Invalid(string message)=>new(message,400);
}
