namespace eShop.LocalDiscovery;

// Plain operational guidance shared by the Web and MAUI merchant editors; not AI output.
public static class LocalDiscoveryMerchantGuidance
{
    public const string Journey="客户先提出本地需求，搜索结果落实到具体店铺，再打开本店卡片查看商品或活动，明确点击“逛这家店”后进入本店消费。查看不代表购买、领券、报名或入会。";
    public const string NewShops="新店尝鲜：依据近30天真实开通记录识别新店。请维护准确的餐饮／经营分类、店名、地址和作息，不能靠广告文案把老店标成新店。";
    public const string DailyDeals="优惠日用：先正确设置日用品、百货、清洁、家居、纸品或洗护等分类／标签，再配置真实、有效的商品优惠和开始结束时间。标价、折扣和适用规格须一致；不能仅用“便宜”“最低价”文字代替优惠。";
    public const string Lottery="购买抽奖：启用前写清购买门槛、参与条件、奖项、数量或概率、活动期限和兑奖方式；需要购买的活动不能宣传为免费抽奖。当前后台不自动开奖或发奖，规则和履约安排须由店铺明确公示并接受监督。";
    public const string Special="新品特色：街图参考近30天新增商品记录及真实的新品、特色、特产、新奇、限量等标签。请维护名称、分类、图片和实际供货信息，不把普通商品随意宣传为新到、独家或稀缺。";
    public const string Exposure="图钉上的“促”由店主明确启用，无需申请或事前审批。平台默认展示3天、结束后间隔超过15天，本区团长可设置规则并查看本区各店活动、监督真实性与合规性；修改商品或开关不会重置排期。需求匹配不等于广告投放或平台担保。";
    public static string ForSection(string section)=>(section switch{
        "shop-lotteries"=>Lottery,
        "shop-offer-previews"=>"活动预告必须使用真实的未来开始时间，尚未生效的优惠不计入当前优惠日用。",
        "shop-full-reductions"=>"满件阶梯价请写明起购数量和适用规格。当前街图“优惠日用”按有效限时优惠匹配，单独阶梯价不自动计入。",
        "shop-trials"=>"尝试活动须写清试用、退回或满意后付款条件，不能代替购买抽奖规则。",
        _=>DailyDeals})+"\n\n"+Journey+"\n\n"+NewShops+"\n\n"+(section=="shop-lotteries"?"":Lottery+"\n\n")+Special+"\n\n"+Exposure;
}
