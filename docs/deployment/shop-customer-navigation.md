# 店铺导航、退出与本店“我的”

2026-11-20，实际修改、构建和验证目录：`D:\netmaui\eShop`，基于 `41c87c1`，本轮未提交。地图、品牌及其他既有改动继续保留，真机未安装，华为云443继续搁置。

## 当前行为

- 店内商品详情关闭后返回所属店铺的 Catalog，保留当前店铺。账号或店铺已经变化时，旧详情只关闭，不恢复旧店，也不清除新店。
- 店铺顶栏在原平台账号操作的位置显示“退出”。点击后清除 `IShopContext`／`CustomerContext.CurrentShop`，返回平台 Catalog；账号登录、按店保存的购物车等数据不因此删除。平台顶栏仍保留原账号登录／退出登录行为。
- 店内详情也提供右侧“退出”；详情内左箭头只关闭详情。店内详情隐藏重复的 Shell 返回按钮。Catalog 原有系统返回仍可离店。
- Catalog 导航使用一次性参数，避免关闭店铺后返回旧页面时重放选店请求。详情收到 Shell 空查询参数时保留已选商品和型号。
- 店铺上下文中进入 TabBar 的“我的”，展示本店名称、客户名、本店角色、本店订单、本店钱包（活动券及任务券）。退出店铺后恢复平台“我的”。角色依据店铺目录上下文，游客不读取私有订单和券包。
- 订单使用现有托管商城 `GetStoreOrdersAsync(shopId)`；本轮未合并平台的已认领线下POS小票列表。钱包使用现有 `GetClaimedCouponsAsync(shopId)`、`GetTaskWalletAsync(shopId)`；按本轮用户确认，储值余额与积分后续接入，不显示虚构余额。
- 本店私有数据在切店、换账号时立即清空，取消旧请求，并核对客户会话版本及店铺ID后才发布结果；旧响应不能覆盖新范围。订单、券包分别显示加载错误和刷新入口。

## 验证

主仓库完整客户端单测 **544/544通过，0失败、0跳过**，见[日志](evidence/shop-customer-navigation/client-tests.txt)。本轮新增详情关闭／退出防串店、保留账号，以及店主、收银员、普通客户角色、店铺订单和券包切换、游客不读取私有数据、迟到响应和账号切换清理等回归。包含本工作区其他尚未提交功能的测试，独立提交检出的数量以实际发现为准。

Windows Debug构建 **0警告、0错误**，见[构建日志](evidence/shop-customer-navigation/windows-build.txt)。实际运行程序为主仓库 `artifacts/promotion-shop-navigation-windows/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe`，进程、启动时间及DLL哈希见[元数据](evidence/shop-customer-navigation/metadata.json)。

使用 computer-use 对独立全优惠模拟店界面验收，接入正式 AppShell，保留 MAP／CATALOG／我的 TabBar。模拟客户身份、订单及券包均只在本进程内，不写真实账号、角色、商品或购物车。界面复用正式的商品详情、ShopCustomerView 和 ShopCustomerViewModel；本轮没有把模拟UI验收记成真实后端端到端通过。

| 操作 | 结果 |
| --- | --- |
| 打开店内详情 | 保留商品、标准款80元、店名，TabBar可见，左侧仅一个详情返回按钮，右侧有“退出”：[截图](evidence/shop-customer-navigation/detail-tabbar-exit.jpg) |
| 关闭商品详情 | 返回全优惠模拟店，当前客户店铺仍为990001：[截图](evidence/shop-customer-navigation/detail-closed-shop-kept.jpg) |
| 打开本店“我的” | 普通客户角色、模拟本店订单DEMO-990001-001、活动券DEMO10及任务券TASK-DEMO5可见：[截图](evidence/shop-customer-navigation/shop-my-role-orders-wallet.jpg) |
| 点击右侧“退出” | 返回平台Catalog，当前客户店铺为“无”，模拟客户身份保留：[截图](evidence/shop-customer-navigation/shop-exit-platform-context-cleared.jpg) |
| 再次打开“我的” | 显示平台“我的”，没有旧店订单或券包：[截图](evidence/shop-customer-navigation/platform-my-no-shop-data.jpg) |

每张截图附同名UI树。最终窗口重新进入本店并停在“我的”，可继续调整布局。普通应用需从主仓库重新构建、启动才使用本次改动；当前模拟验收窗口已经使用新构建。
## 2026-11-20：按平台我的样式组织店铺我的

店铺我的改用 XAML，沿用平台 ProfileView 的渐变身份卡（头像占位、本店角色徽标、客户名称、店铺名称）、全局 CardSurfaceStyle／InteractiveRowStyle、统一颜色和字号。订单与钱包按圆角分组入口组织，标题右侧显示笔数／券数及展开箭头；订单明细按编号、金额、状态、时间排版，券包按名称、状态徽标、券码、有效期排版。两组默认展开，可分别收起。刷新入口缩为本店服务右侧的文字操作；空提示仅在有内容时显示。未更改平台我的、数据接口、店铺／账号隔离逻辑。

本轮为可逆布局改动，执行Windows构建及实际界面检查，未重复运行此前544项逻辑测试。构建0警告0错误，已用独立模拟店确认1笔订单、2张券，展开／收起时数量保留、明细正确隐藏和恢复。[构建日志](evidence/shop-profile-style/windows-build.txt)、[运行信息](evidence/shop-profile-style/metadata.json)、[展开效果](evidence/shop-profile-style/expanded-platform-profile-style.jpg)。新版模拟窗口已重新打开，旧窗口仍需重启才使用新布局。

## 2026-11-20：本店订单、券详情与使用历史

> 以下为首次详情实现的验收记录；当前交互已按文末“卡片内风琴展开”调整，不再替换整个我的内容或显示返回按钮。

- 点击订单卡片或“查看商品明细”打开详情，显示订单号、状态、时间、商品名称、已购规格、数量、单价、小计、优惠券抵扣及订单金额。组合商品显示每组成员及成员数量。读取订单原始快照，不使用当前商品价格重算历史订单；未返回商品项时明确提示，返回按钮回到本店订单列表。
- 点击活动券／任务券卡片或“详情与使用历史”打开券详情，显示券名、券码、状态、有效期；历史包括关联订单号、实际抵扣、使用时间及退回时间。无记录显示“暂无可查询的使用记录”。返回按钮回到本店券包。
- 新增已登录客户接口 `GET /api/hosted-shops/{shopId}/commerce/coupons/history`，列出本店本人领取的活动券，含已用、已过期券；现有 `/coupons` 仍只返回可用券，保留结算选择接口语义。任务券 `/tasks/wallet` 增加同样的历史字段。记录来自本店数据库 `ShopCouponGrantUse` 与订单表，按 `PersonId` 和当前实例 `GlobalShopId` 限定，保留退款／取消后的 `RestoredOnUtc`，不伪造核销记录。
- 切店、换账号、刷新或离开页面时关闭详情；仅允许打开当前列表中的实际对象，旧卡片回调不能重新打开其他客户／店铺的记录。店铺顶栏、TabBar和本轮已有布局保留。

Windows演示使用独立模拟数据，订单展示手表2件（单价30、小计60）和出行组合1组（单价30、头盔1＋护具2），抵扣10、订单80；券展示一笔使用后已退回的10元历史，以及无使用记录的任务券。已实际点击订单、券入口并验证返回，见[订单截图](evidence/shop-order-coupon-details/order-items.jpg)、[券历史截图](evidence/shop-order-coupon-details/coupon-use-restored.jpg)、[任务券空记录](evidence/shop-order-coupon-details/task-coupon-empty-history.jpg)。界面演示不写真实后端，也不等同真实账号端到端验收。

主仓库客户端单测 **546/546通过，0失败、0跳过**，新增订单商品项、规格与组合成员、券使用／退回映射、详情返回、切店／切账号清理和旧对象拒绝回归，见[测试日志](evidence/shop-order-coupon-details/client-tests.txt)。后端使用独立临时PostgreSQL数据库验证券核销、整单退款退回、本人和跨店隔离，见[活动券回归](evidence/shop-order-coupon-details/coupon-use-backend-tests.txt)及[任务券回归](evidence/shop-order-coupon-details/task-coupon-backend-tests.txt)。Windows与后端构建日志同目录。

实际修改和验证目录仍为 `D:\netmaui\eShop`。新版Windows演示运行路径为 `artifacts/shop-order-details-windows/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe`。真实本机后端尚未重启加载新接口，需要重启PlatformAdmin.API并运行普通客户端新构建后使用；本次未更改真实数据、未安装真机、未提交。地图、品牌改动保留，华为云443继续搁置。

## 2026-11-20：订单、券卡片内风琴展开（当前交互）

按用户要求，每笔订单、每张券直接使用Toolkit Expander在卡片内部向下展开，默认收起。点击订单摘要／“商品明细”显示商品、规格、数量、单价、小计、组合成员和订单金额；点击券摘要／“使用历史”显示实际抵扣及退回记录。展开后文字变为“收起商品明细／收起使用历史”，再次点击收起。身份卡、本店服务、其他订单和券保留在同一滚动页，TabBar及店铺顶栏保留，不再切换详情内容区，也无需返回按钮。各卡片可分别展开。切店、换账号、刷新替换数据集合时，旧卡片及其展开内容一并移除；删除原先独立详情选择状态和事件回调。

Windows模拟店实际验收通过：订单展开后商品项位于订单摘要下方，券包仍在其后；订单可再次收起；券使用历史可下拉显示并再次收起。[订单展开截图](evidence/shop-profile-accordion/order-expanded.jpg)、[券历史展开截图](evidence/shop-profile-accordion/coupon-history-expanded.jpg)、[全部明细收起截图](evidence/shop-profile-accordion/details-collapsed.jpg)。模拟界面未写真实后端；本轮后端接口和核销逻辑未再变更。

主仓库完整客户端单测546/546通过、0失败、0跳过；Windows构建0警告、0错误。[测试](evidence/shop-profile-accordion/client-tests.txt)、[构建](evidence/shop-profile-accordion/windows-build.txt)、[运行路径及哈希](evidence/shop-profile-accordion/metadata.json)。最终运行程序为主仓库 `artifacts/shop-profile-accordion-windows/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe`，停在券历史展开状态供查看；此前旧窗口需重启才会使用本次布局。本轮未提交，真机未安装，地图、品牌改动保留，华为云443继续搁置。

## 2026-11-20：本店我的购物车与订单商品图片

在本店“我的”新增默认展开的“本店购物车”风琴组，与订单、券包共用页面样式，支持加一、减一、删除及本店合计；数量为1时禁用减一，删除使用独立入口。组合按整组编辑并展示每组成员，不拆成单品修改。读取 `GetStoreCartAsync(shopId)`，更新 `ChangeStoreCartAsync(shopId)` 时保留服务端revision、BundleId及AttributeValueIds，价格和合计采用服务端返回值；同步当前客户上下文的本店购物车角标。并发编辑期间禁用操作，更新失败或版本冲突后要求刷新，避免用旧数量反复覆盖。

仅已登录的当前客户读取和修改当前店铺购物车；游客提示登录，不读私有接口。切店／换账号立即清空旧数据，取消请求，校验会话、店铺和加载版本，拒绝旧条目回调及迟到更新。平台我的不增加本店购物车入口。

订单商品项左侧增加72×72缩略图，右侧保留规格、数量、单价、小计。正式店铺图片URL使用订单所属shopId及店内productId；组合使用首个成员商品图。图片来自当前店铺商品主图接口，属于当前图片，并非下单时图片快照；历史价格和商品文字仍来自订单快照。商品下架、删除、无图片或图片加载失败时显示本地noimage占位，不影响订单项。模拟订单使用本地手表、头盔图供视觉检查。

完整客户端单测 **550/550通过，0失败、0跳过**，包含本店加减／删除、规格与组合标识保留、购物车角标、切店／换账号及迟到响应隔离，以及单品／组合图片URL只使用所属店铺路径。[测试日志](evidence/shop-my-cart-images/client-tests.txt)。Windows构建0警告、0错误：[构建日志](evidence/shop-my-cart-images/windows-build.txt)。实际Windows模拟UI验证单品2→3→2、组合1→2及合计90→120→90→120，订单内手表和头盔图片可见：[单品增加](evidence/shop-my-cart-images/single-increased.jpg)、[组合增加](evidence/shop-my-cart-images/bundle-increased.jpg)、[订单图片](evidence/shop-my-cart-images/order-product-images.jpg)。删除与跨店隔离由单测验证，本轮未进行真实账号后端端到端验收。

主仓库仍为 `D:\netmaui\eShop`；运行程序复用并重新构建 `artifacts/shop-profile-accordion-windows/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe`，实际进程及哈希见[元数据](evidence/shop-my-cart-images/metadata.json)，已重新启动并停在订单图片处。未写真实购物车、未安装真机、未提交。地图、品牌改动保留，华为云443继续搁置。

## 2026-11-20：购物车图片、本店订单横栏合计

购物车项左侧增加72×72商品缩略图，单品使用本店商品主图，组合使用首个成员图片；底层有本地noimage占位。初次读取和数量更新返回的购物车统一补齐所属店铺图片地址，保持规格、组合和数量编辑逻辑。Windows模拟界面确认手表与头盔图片可见，单品2→3后两项图片完成加载后仍显示，购物车合计90→120。

“本店订单”横栏右侧显示笔数及当前已加载订单金额合计，订单分组收起后仍保留。统计的是接口返回订单（当前最多50笔），包含所有状态，不代表全历史成交额或已支付收入；不同源币种分组后使用既有显示币种格式化，不直接相加不同源币种。空列表显示合计0；切店、换账号及刷新时先清空旧合计，成功加载后重新计算。

本轮完整客户端单测 **553/553通过，0失败、0跳过**，补充读取／更新购物车图片所属店铺及组合成员映射、订单合计与账号切换清理测试。Windows构建0警告、0错误；实际模拟UI验证购物车图片、更新后图片保留，以及订单分组收起后合计仍为80。[界面](evidence/shop-cart-pictures-total/cart-images-orders-total.jpg)、[修改数量后](evidence/shop-cart-pictures-total/quantity-change-images-kept.jpg)、[订单收起仍显示合计](evidence/shop-cart-pictures-total/orders-collapsed-total-visible.jpg)、[测试](evidence/shop-cart-pictures-total/client-tests.txt)、[构建](evidence/shop-cart-pictures-total/windows-build.txt)、[运行信息](evidence/shop-cart-pictures-total/metadata.json)。

主仓库 `D:\netmaui\eShop`；Windows模拟程序已重建并重启，停在购物车图片与订单横栏处。旧窗口需重启后使用新布局。本轮未写真实购物车、未做真实账号后端端到端验收、未安装真机、未提交；地图、品牌改动保留，华为云443继续搁置。

## 2026-11-20：购物车横栏显示本店总金额

“本店购物车”横栏增加现有CartTotal绑定，右侧与条目数、展开箭头并列显示本店合计；折叠仅隐藏购物车内容，不隐藏横栏金额。直接复用当前店铺服务端购物车总金额与既有数量修改、删除、切店／换账号清理逻辑，底部金额保留。购物车展开箭头也改为随展开状态旋转，与订单栏一致。

仅改XAML显示绑定，本轮未重复运行上一轮553项逻辑单测；Windows构建0警告、0错误，见 `artifacts/shop-cart-header-total-build.txt`。主仓库已重建并重新启动模拟程序；UI自动化滚动连续报告 `foreground window did not report a process id`，本轮未完成购物车折叠及修改数量的实际UI复验，不计为UI验收通过。未提交、未安装真机、未写真实数据，华为云443继续搁置。

## 2026-11-20：店铺顶栏用户名、私信入口

店铺通用CustomerHeaderView保留CustomerContext同步的当前客户名，长名称截断并支持悬停查看；将店铺状态的消息图标明确显示为“私信”文字按钮，继续使用现有未读角标和Notifications私信页路由。平台状态保留原消息图标；游客禁用店铺私信按钮。地图、Catalog和本店我的复用该顶栏。

店内商品详情也增加“私信”及未读角标，用户名和私信权限独立于购物车可编辑性。绑定打开详情时的客户会话和店铺上下文：切店、换账号时旧详情隐藏用户名、清零未读数并禁用私信，原店Logo与店名保留；同一会话未读数变化即时更新。私信收件箱属于当前登录账号，未新增按店隔离的信箱，也未自动发送消息。

独立演示窗口的Catalog与我的顶栏同步补齐用户名和私信角标，商品详情接入演示CustomerContext。演示设置3封模拟未读私信，点击仅显示模拟提示，不读写真实消息。

主仓库完整客户端单测 **554/554通过，0失败、0跳过**，新增当前用户名称／未读变化、购物车不可编辑时仍可打开私信、切店和换账号后旧详情不能导航私信的回归；正式导航目标验证为Notifications。[测试](evidence/shop-header-session/client-tests.txt)。Windows构建0警告、0错误：[构建](evidence/shop-header-session/windows-build.txt)。Windows实际模拟UI确认店内详情与本店我的顶栏显示“模拟客户”“私信”和3封未读角标，点击私信显示模拟提示：[详情顶栏](evidence/shop-header-session/detail-username-private-messages.jpg)、[入口响应](evidence/shop-header-session/private-messages-demo-response.jpg)、[我的顶栏](evidence/shop-header-session/shop-my-username-private-messages.jpg)。本店我的截图也确认购物车横栏合计90元与订单横栏合计80元可见，当前未再测试折叠与金额变化。

实际修改、构建和验证目录 `D:\netmaui\eShop`。程序路径复用 `artifacts/shop-profile-accordion-windows/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe`，已重新启动并停在本店我的供查看；[进程与哈希](evidence/shop-header-session/metadata.json)。本轮未做真实账号私信端到端验收、未发送消息、未提交、未安装真机，地图和品牌改动保留，华为云443继续搁置。

2026-11-20 后续：按用户要求，将店铺通用顶栏、商品详情和独立演示顶栏中的“私信”文字按钮统一换为FontAwesome-Regular信封图标（f0e0，22号，40×40点击区域），保留未读角标、原命令、账号／店铺范围防护，悬停提示“私信”，辅助功能名称“当前账号私信”。Windows构建0警告、0错误，已重启模拟窗口并确认本店我的顶栏显示信封及3封模拟未读角标，停留供查看：[截图](evidence/shop-private-message-icon/shop-my-envelope.jpg)、[构建](evidence/shop-private-message-icon/windows-build.txt)。本轮只改图标呈现，未重复运行上一轮554项逻辑单测；未发送真实消息、未提交。

## 2026-11-20：从无当前店铺的地图选店进入正式Catalog

本轮使用普通AppShell、MapView和CatalogView构建，不启用PromotionDemo／独立商品演示入口。保留本机现有登录账号shjinfo及已有后端测试配置；冷启动时顶栏显示平台“街商汇”、退出登录，未预设当前店铺。原地图默认中心位于杭州，当地3公里公开查询没有店铺；仅为Debug Windows进程增加可选环境变量 `ESHOP_MAP_ACCEPTANCE_CENTER=纬度,经度`，启动时设置内存CustomerContext位置和MapViewModel地图中心。设置36.849406,121.737592后地图显示真实店铺标记，不写保存的定位设置、不改后端店铺坐标，也不直接设置CurrentShop。

实际Windows点击顺序和结果：

1. [平台地图](evidence/map-to-shop-catalog/01-platform-map-no-current-shop.jpg)：平台顶栏，无当前店铺，店铺标记可见。
2. 点击地图标记，[店铺气泡](evidence/map-to-shop-catalog/02-map-selected-shop.jpg)显示当前后台测试装修名称“验收 B 店”；顶栏同步变为B标志、验收B店、当前用户名、购物车、信封私信及“退出”。
3. 点击CATALOG标签，[正式店铺Catalog](evidence/map-to-shop-catalog/03-shop-catalog-from-map.jpg)保留所选店，展示店铺装修区、关闭店铺、商品搜索／筛选和本店商品。
4. 放大窗口后[最终页面](evidence/map-to-shop-catalog/04-shop-catalog-maximized.jpg)完整显示“B店验收商品”、CNY199.99、券标签、无评价星级、暂无活动和加购按钮；本轮没有加购或收款，当前页面未进入POS。窗口保持在该页供查看。

地图气泡当前提供主营产品／关闭；本轮使用点击地图标记选店后切换Catalog标签的现有流程，没有把未实现的气泡“进店”按钮记为已验证。店主／收银POS并非本轮验收目标，未据原平台库Owner记录推断当前测试配置的店铺角色。

主仓库 `D:\netmaui\eShop` Windows构建0警告、0错误：[日志](evidence/map-to-shop-catalog/windows-build.txt)。实际运行 `artifacts/windows-guest-map/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe`，[进程及哈希](evidence/map-to-shop-catalog/metadata.json)。本轮新增的定位设置仅在DEBUG WINDOWS且显式指定环境变量时生效，未修改地图／Catalog业务流程；未重复运行上一轮554项单测。未改账号、角色、商品或购物车数据，未安装真机、未提交，地图和品牌原有工作保留，华为云443继续搁置。

## 2026-11-20：店铺主页介绍、客服、留言和特色商品轮播

主页层次调整为：共用店铺顶栏和TabBar → 搜索本店商品 → 介绍／客服／留言 → 本店特色轮播 → 筛选与商品列表。介绍默认两行，截断时提供展开，切店重置展开状态；公告使用较小的辅助文字。客服与留言位于介绍区右上角，客服复用本店已配置的电话、微信和二维码，不宣称在线客服。无特色商品时整个轮播区隐藏；有配置时展示后台特色商品，图片优先复用已加载商品，未加载时使用缺图占位，不为轮播预先下载全部商品。支持每5秒切换、前后切换、播放／暂停；悬停、手动交互和页面离开时暂停。点击特色商品打开对应预览，保持当前店铺。

留言为私信，不是公开评论：已登录客户填写正文后发送给本店店主，回复沿用顶部私信。服务端根据ShopId解析本店店主，忽略客户端自填收件人，保存ShopId并把店铺纳入幂等校验；停用店铺或无有效接收人时拒绝发送。客户端保留打开留言时的店铺和客户作用域，发送前复核；请求携带预期发送账号，后台拒绝发送瞬间账号变化。没有新增“尝、奖”等履约流程。

主仓库 `D:\netmaui\eShop` 客户端完整测试557/557通过，新增覆盖介绍折叠重置、旧店铺／旧客户作用域失效及特色商品预览。[客户端记录](evidence/shop-home-layout/client-tests.txt)。后台独立临时数据库专项测试2/2通过，覆盖本店收件人解析、重复发送、异文冲突、停用店铺、无效店铺、账号变化和回复，并复验原普通私信功能：[后台记录](evidence/shop-home-layout/backend-tests.txt)。Windows Debug构建0警告、0错误：[构建日志](evidence/shop-home-layout/windows-build.txt)。本轮未做Windows交互或Android模拟器界面验收，未将构建／单测记为界面通过；此前50861验收API尚未恢复，本轮没有重试其受阻的启动操作。新版需启动或重启后才能查看。未安装真机、未提交，地图／品牌原有改动保留，华为云443继续搁置。

## 2026-11-20：搜索栏下显示申请时的店铺介绍

店铺 Catalog 的搜索栏下新增介绍文字区，内容从该店已审核通过的申请 `Description` 经目录接口 `Introduction` 返回，自动换行完整显示；未填写时隐藏。切换店铺同步替换，退出店铺后清空，不使用装修公告替代。目录新增字段为可选字段，兼容旧响应。保留单一店铺顶栏及原筛选功能。

主仓库 `D:\netmaui\eShop` 的[客户端完整测试](evidence/shop-introduction/client-tests.txt) 555/555 通过，覆盖介绍切店、退出清空和目录字段兼容；[后台专项测试](evidence/shop-introduction/backend-tests.txt) 1/1 通过，在独立临时数据库中确认目录介绍等于申请说明。[Windows 构建](evidence/shop-introduction/windows-build.txt)及[后台构建](evidence/shop-introduction/backend-build.txt)均为0警告、0错误。

实际界面复验尚未完成：更新本机验收 API 50861 时，首次旧构建目录的无恢复构建缺少 gRPC 生成文件；常规恢复后构建已成功，但重新启动服务的命令被自动审批以 `blocked by policy` 拦截。原 50861 进程已停止，目前需恢复服务后再打开新版 Windows 客户端核对；不能将构建或单测通过记为在线界面通过。未写店铺或购物车数据，未安装真机、未提交，地图和品牌原有工作保留，华为云443继续搁置。

## 2026-11-20：店铺Catalog只保留一个顶栏

移除Catalog内容区重复的店铺Logo、店名、“关闭店铺”按钮及72高的封面／主题色条。店铺身份、用户名、购物车、私信和退出统一保留在Shell顶栏；TabBar保留。公告、营业／加载提示、推荐商品、前台收银和装修入口仍按原内容／权限条件显示，空提示不再占空行；没有这些内容时，搜索栏紧接TabBar，商品列表随之上移。此改动不删除店铺后台保存的封面或主题色配置。

主仓库Windows构建0警告、0错误：[日志](evidence/catalog-single-shop-header/windows-build.txt)。重新启动普通AppShell后，从无当前店铺的地图点击店铺标记选中验收B店，再切换Catalog，实际确认只有一个店铺顶栏、没有彩条或重复店名行，搜索和完整商品卡片可见（B店验收商品，199.99元）：[修正后截图](evidence/catalog-single-shop-header/shop-catalog-single-header.jpg)、[运行信息](evidence/catalog-single-shop-header/metadata.json)。普通客户页面无多余留白；有权限管理入口的UI分支本轮未登录切换复验，仅保留原绑定。

本轮只修改CatalogView.xaml的可逆布局，未重复运行此前554项逻辑单测。实际修改／构建目录 `D:\netmaui\eShop`，运行 `artifacts/windows-guest-map/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe`，已重启并停在修正后的店铺Catalog。未写后端数据、未安装真机、未提交，地图和品牌原有改动保留，华为云443继续搁置。
