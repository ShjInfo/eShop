using eShop.StoreCommerce;

namespace eShop.PlatformAdmin.API;

internal static class ListingServiceAgreementLayout
{
    private const string Account="双方在订单内确认";
    private const string Photo="现场图片，并由双方在订单内确认";
    private const string Signed="双方签字凭证，并由双方在订单内确认";
    private const string PhotoAndSigned="现场图片及双方签字凭证，并由双方在订单内确认";
    private const string Document="交付文件及版本，由商家提交、客户逐项验收";
    private const string Event="实名席位核销记录";

    public static (ListingAgreementCheckpoint[] Checkpoints,ListingEditField[] Fields) For(string code)
    {
        (string Key,string Name,string Measure,string[] Options)[] stages=code switch
        {
            "S01"=>[Work("pickup","取件","按件核对取件清单、外包装状态和交接时间"),Work("receipt","签收或退件","按件核对签收或退件数量、时间、接收人和异常情况")],
            "S02"=>[Work("start","开始服务","记录开始时间和本次包含的区域与项目"),Work("finish","套餐完工验收","逐项核对原套餐的实际完成情况和服务分钟数"),Work("extras","加项验收（有加项时）","核对客户事前确认的加项、实际完成数量或分钟数及单价")],
            "S03"=>[Work("load","装车交接","核对约定的件数、楼层、路线和已确认加项"),Work("unload","卸车交付","按件核对完好、缺少和损坏明细")],
            "S04"=>[Work("start","上门开工","记录到场时间、工项和配件清单"),Work("finish","完工验收","核对实际人工时长、配件数量与分项验收结果")],
            "S05" or "S06"=>[Work("start","逐人开工确认","逐人记录开工时间及在场人员"),Work("finish","逐人完工确认","逐人记录完工时间和扣除休息后的有效分钟数，逐人确认后汇总人工时")],
            "S07"=>[Work("start","咨询开始","核对约定人员和开始时间"),Work("finish","咨询结束","核对实际咨询分钟数")],
            "S08"=>[("risk_list","风险清单验收","核对书面风险清单及对应费用",[Document]),
                ("written_opinion","书面意见验收","核对书面意见文件、版本和对应费用",[Document])],
            "S09"=>[("deliverable","成果验收","核对交付份数、约定字数或包价、交付版本和修改次数",[Document])],
            "S10"=>[("index","归档目录验收","核对目录文件及其覆盖的资料范围",[Document]),
                ("summary","整理摘要验收","核对摘要文件及约定的交付份数",[Document])],
            "S11" or "S12"=>[("introduction","基础服务验收","核对授权主体、对象、有效期及已经完成的对接明细",[Account,Document]),
                ("deal","成交证据核验（有正式成交时）","核对正式合同主体、标的、签约日期和唯一成交记录",["正式签约凭据，经平台独立复核"])],
            "S13" or "S14"=>[("admission","入场核销","每位参与人按本场次核销一席",[Event])],
            "S15"=>[Work("start","人员到岗","逐人核对岗位和到岗时间"),Work("finish","派工验收","逐人核对服务时段及已完成的岗位项目")],
            "S16"=>[Work("host","主持服务验收","核对主持时段和主持流程"),Work("performance","演出验收","逐项核对完成的节目及已确认的替换")],
            "S17"=>[Work("start","开始拍摄","核对实际开始时间和拍摄事项"),Work("finish","结束拍摄","记录拍摄结束时间和确认的拍摄分钟数"),
                ("works","作品验收","逐批核对作品数量、格式和交付版本",[Document])],
            "S18"=>[Work("setup","布场验收","核对布场完成时间和逐项布置结果"),Work("materials","材料交接","按品名和数量分别登记租用、购买及消耗材料"),Work("removal","撤场及归还验收","核对撤场完成时间、应归还和实归还数量及损坏情况")],
            "S19"=>[Work("inspection","作业前核对","按台或区域登记数量、材质和已有瑕疵"),Work("cleaned","逐项验收","对照清洗部位、前后状态和实做数量，另列客户已确认的加项")],
            "S20"=>[Work("arrival","到场及材料交接","核对到场时间、等候开始时间、原件及授权范围"),
                ("submission","递交确认（约定递交时）","核对受理方、递交时间和材料清单",["受理回执，由双方核对"]),
                ("collection","取回交接（约定取回时）","核对取回凭据、原件和结果物是否已交还",["交接回执或双方签字凭据，由双方核对"])],
            "S21"=>[Work("arrival","逐次到访","核对预约日期、到达时间和本次照护对象"),Work("care","逐次照护验收","逐项核对喂食、饮水、清洁等约定事项及实际结束时间，单列异常")],
            "S22"=>[("intake","资料接收","双方核对输入范围、页数、音频时长或记录条数",["双方确认的接收清单"]),
                ("batch","逐批验收","逐批核对计费数量、文件格式、版本和抽检结果",[Document])],
            "S23"=>[Work("point","逐点巡检","按任务核对所在点位、检查时间、项目和异常"),
                ("report","报告验收","核对已覆盖点位、漏项、待补交及其照片或报告版本",[Document])],
            "S24"=>[Work("session","单次履约验收","按预约编号核对本次日期、实际时长、完成内容及单次分摊"),
                ("balance","套餐余量核对","核对已验收、改期、取消及仍可预约的次数",["逐次预约、验收和取消记录"])],
            "S25"=>[("issue","租物交出","核对编号、数量、配件、运转状态和交出时刻",[Photo,Signed,PhotoAndSigned]),
                ("return","租物归还","对照原编号和交出记录，核对归还时间、缺件和状态变化",[Photo,Signed,PhotoAndSigned])],
            "S26"=>[Work("inspection","逐次巡检","按设备编号核对巡检时间、检查项及实际结果"),
                ("repair","维修验收（发生时）","核对响应时间、已确认的维修工项、费用和配件数量",[Document,PhotoAndSigned]),
                ("monthly","月度履约核对","核对本期应巡检、实巡检及未完成项",["逐次巡检报告及维修明细，由双方核对"])],
            "S27"=>[Work("intake","接管或受托交接","核对对象、数量、初始状态和授权时限"),Work("review","中途记录核对","按约定间隔核对服务日期、已办事项、异常及处理经过"),
                ("closure","交回、移交或终止","核对对象的状态、交回数量、确认天数与未完成事项",[Signed,PhotoAndSigned])],
            "S28"=>[Work("arrival","上门检测","核对到场时间、设备型号和逐项检查结果"),
                ("report","检测报告验收","核对故障、检测结果和建议，维修及配件另单确认",[Document])],
            "S29"=>[Work("intake","逐件收取","核对编号、材质、数量及原状瑕疵"),Work("return","逐件交还","按原件编号验收洗护结果及缺漏")],
            "S30"=>[("artwork","设计成果验收","核对尺寸、版数、格式、源文件和修改轮次",[Document])],
            "S31"=>[Work("delivery","分批送餐","核对批次、送达时刻、实收份数和已确认的菜单变更")],
            "S32"=>[Work("intake","宠物交接","核对宠物体型、原状态及基础项目"),Work("return","洗护及交还验收","核对已完成项目、确认过的加项和异常记录")],
            _=>throw new ArgumentOutOfRangeException(nameof(code))
        };

        var checkpoints=stages.Select(s=>new ListingAgreementCheckpoint(s.Key,s.Name,s.Measure)).ToArray();
        var fields=stages.Select(s=>new ListingEditField(ListingAgreementLayout.EvidencePrefix+s.Key,
            s.Name+"凭据","choice",true,Options:s.Options)).ToArray();
        return (checkpoints,fields);
    }

    private static (string Key,string Name,string Measure,string[] Options) Work(string key,string name,string measure)=>
        (key,name,measure,[Account,Photo,Signed,PhotoAndSigned]);
}
