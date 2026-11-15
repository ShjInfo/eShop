# ClientApp 改动清单（一人顺序 · 20 步）

> 按单人顺序实现：第 N 步做完、通过核验，再做第 N+1 步。每步一张卡、一个 PR。
> 机器可读版本：[`clientapp-backlog.json`](clientapp-backlog.json)（含 `order` / `depends_on_steps` / `cumulative_days`）。

共 **20 步**，顺序执行，估算 **34.5 人日**。

## 一、顺序总表

| 步 | 卡 | 标题 | 人日 | 累计 | 前置 |
|---|---|---|---|---|---|
| 1 | P0-A1 | 扩展店铺目录契约，补地理与经营字段 | 0.5 | 0.5 | — |
| 2 | P0-A4 | 营业状态、配送半径、自提、评分与封面字段 | 1.5 | 2 | 第 1 步 |
| 3 | P0-A2 | 新增附近店铺查询 /api/shops/nearby | 1.5 | 3.5 | 第 1 步、第 2 步 |
| 4 | P0-A3 | 店铺坐标必填与存量回填 | 1 | 4.5 | 第 1 步 |
| 5 | P0-B1 | 地图提为首页，Windows 可见 | 1 | 5.5 | — |
| 6 | P0-B2 | 重写 MapViewModel：附近、半径、排序、选中 | 1.5 | 7 | 第 1 步、第 3 步 |
| 7 | P0-C1 | 多店上下文 IShopContext | 1.5 | 8.5 | 第 1 步 |
| 8 | P0-C2 | StorefrontView 店铺窗口 | 3 | 11.5 | 第 3 步、第 7 步 |
| 9 | P0-B3 | 地图交互：pin → 店铺卡 → 进店 | 2 | 13.5 | 第 6 步 |
| 10 | P1-C5 | 小区长图层、主页与对话 | 2 | 15.5 | 第 8 步、第 9 步 |
| 11 | P0-C3 | 购物车与结算按 shopId 隔离 | 2 | 17.5 | 第 7 步 |
| 12 | P1-C4 | 半径内搜索 | 1 | 18.5 | 第 3 步、第 6 步 |
| 13 | P1-B4 | Pin 聚合与视野加载 | 1 | 19.5 | 第 9 步 |
| 14 | P1-D1a | 公开账本：查询、权限与导出 | 1.5 | 21 | — |
| 15 | P1-D1b | 月结发布与真实 P&L 勾稽 | 2.5 | 23.5 | 第 14 步 |
| 16 | P1-D2a | 商家委员会：提案、表决与规则引擎 | 1.5 | 25 | 第 15 步 |
| 17 | P1-D2b | 商家委员会工作台 UI | 2 | 27 | 第 16 步 |
| 18 | P1-D3a | 小区集采核心链路：簇、角色、活动、分账 | 3 | 30 | 第 2 步 |
| 19 | P1-D3b | 小区集采角色工作台与收件 | 3 | 33 | 第 14 步、第 15 步、第 16 步、第 17 步、第 18 步 |
| 20 | P1-D4 | 数据导出：兑现“数据可带走” | 1.5 | 34.5 | 第 7 步 |

## 二、三个阶段

- **阶段一 · 打地基（第 1–4 步）**：先把“店铺有坐标、能按半径查”这件事做实。这四步不做，后面的地图和附近列表都是假数据。
- **阶段二 · 做产品（第 5–13 步）**：把地图首页、店铺窗口、小区长图层、多店购物车做出来。这是用户能看见、能演示的部分。
- **阶段三 · 补差异（第 14–20 步）**：公开账本、月结勾稽、委员会规则与工作台、集采核心链路、角色工作台、数据导出。

## 三、总原则（每一步都适用）

- 只加可选字段，不改现有必填契约；新增字段必须有默认值。
- 不动 ShopHost 安装/托管、支付与结算核心；集采与治理以新增模块接入。
- 所有跨店查询走 /api 网关，客户端不直连单店数据库。
- 每个 PR 只做一张卡；先补测试，再改实现。
- 坐标、距离、评分必须可空；缺数据时降级，不抛异常。

## 四、逐步任务卡

### 阶段一 · 打地基（第 1–4 步）

#### 第 1 步 · P0-A1 · 扩展店铺目录契约，补地理与经营字段

- **优先级**：P0　**估算**：0.5 人日　**累计**：0.5 人日
- **前置**：无
- **目标**：让店铺目录带上经纬度、评分、营业状态、配送半径、自提，供地图与附近列表使用，且不破坏现有调用点。
- **触点**：src/ClientApp/Services/Shops/IShopWorkspaceService.cs；src/PlatformAdmin.API/HostedShopEndpoints.cs；src/ClientApp/Services/Shops/ShopService.cs

**契约 / 做法**

```
public sealed record ShopDirectoryEntry(
    int Id, string Name, string CategoryName, string Address, bool CanManage,
    double? Latitude = null, double? Longitude = null,
    decimal? Rating = null, bool IsOpen = true,
    int? DeliveryRadiusMeters = null, bool SupportsPickup = false,
    string? CoverImageUrl = null);
```

**范围内**
- 在两端同步修改该 record（客户端 + PlatformAdmin.API）
- 店铺目录与附近查询统一读取平台库 dbo.ShopApplication：按 ShopId 取最新关联申请的 Latitude / Longitude；缺定位时返回 null
- 旧字段名与顺序保持不变。五个展示字段在 A1 仅为契约占位；A4 负责接线（Rating 在 C2 评价聚合前返回 null）

**不做**
- 不改数据库结构（A4 再做）
- 不改 /api/shops 的鉴权与分页

**验收标准**
- [ ] ClientApp 与 PlatformAdmin.API 均可编译，旧调用点零改动
- [ ] 已定位店铺返回经纬度；未定位返回 null，不抛异常
- [ ] JSON 序列化往返测试通过，新增字段可缺省

**核验方式**
- dotnet build 两端
- 契约快照对比
- 单测：序列化/反序列化

#### 第 2 步 · P0-A4 · 营业状态、配送半径、自提、评分与封面字段

- **优先级**：P0　**估算**：1.5 人日　**累计**：2 人日
- **前置**：第 1 步（P0-A1）
- **目标**：店铺页与附近卡片能显示“营业中/打烊”“3km 配送”“可自提”，并带上评分与封面；目录一次返回，nearby 复用。
- **触点**：src/Shop.API/ShopData.cs；src/Shop.API/Migrations/；src/PlatformAdmin.API/Schema.sql；src/PlatformAdmin.API/ShopManagement.cs；src/PlatformAdmin.API/HostedShopEndpoints.cs；src/ClientApp/Services/Shops/IShopWorkspaceService.cs

**契约 / 做法**

```
平台库 dbo.Shop 新增：
  bool IsOpen（默认 true）
  int DeliveryRadiusMeters（默认 3000）
  bool SupportsPickup（默认 false）
  numeric(3,2) Rating（可空；C2 评价聚合前为 null）
  text CoverImageUrl（可空；A4 从申请门头图回填）
每店库 shops 只加前三个营业字段（迁移），不加 Rating / CoverImageUrl。
目录查询以平台库 dbo.Shop 为准；每店库同名字段不参与目录查询。
```

**范围内**
- 平台库 Schema.sql 用 ADD COLUMN IF NOT EXISTS 幂等加列，启动时自动执行
- Shop.API 迁移加三个营业字段：Up 带默认，Down 对称删除
- 目录查询以平台库 dbo.Shop 为准；每店库同名字段不参与目录查询
- CoverImageUrl 从 dbo.ShopApplication 门头图回填一次；无图为 null
- Rating 建列并在目录返回；聚合写入归 C2（店铺窗口），A4 阶段为 null
- 评分/封面为空的店照常返回，不抛异常
- 回填只针对 Status=2 的已启用申请，与取图条件一致；status=1 不提前写 cover（A4 收尾）
- Status=1 保留门头图；进入 Status=2 时与状态切换同事务写封面地址；启动回填单独验证

**不做**
- 不做评分聚合（C2 评价聚合）
- 不做店铺装修 / 封面上传（后续卡）
- 不做按小时自动开关店（用 IsOpen 手动）

**验收标准**
- [ ] 迁移 up 后旧数据取默认 true / 3000 / false
- [ ] 迁移 down 行不丢；设置回默认（发布说明注明）
- [ ] GET /api/shops/directory 返回 isOpen、deliveryRadiusMeters、supportsPickup、rating、coverImageUrl
- [ ] rating 在 C2 前为 null，coverImageUrl 无图为 null，均不报错
- [ ] 回填过滤为 Status=2，status=1 的店不会提前写入 cover
- [ ] 按 Status=1 → 2 验证封面从 null 变为相对网关地址；另验 Status=2 启动回填

**核验方式**
- 迁移 up/down 演练
- 接口字段断言

#### 第 3 步 · P0-A2 · 新增附近店铺查询 /api/shops/nearby

- **优先级**：P0　**估算**：1.5 人日　**累计**：3.5 人日
- **前置**：第 1 步（P0-A1）、第 2 步（P0-A4）
- **目标**：一次请求拿到半径内的店铺、距离、排序与分页，供地图首页和附近列表使用。
- **触点**：src/PlatformAdmin.API/（新增 NearbyShopEndpoints.cs）；src/PlatformAdmin.API/Program.cs（注册）

**契约 / 做法**

```
GET /api/shops/nearby?lat=30.25&lng=120.16&radiusMeters=3000&categoryId=&sort=distance|rating&take=20&skip=0

200 {
  "total": 12,
  "items": [{
    "id": 1, "name": "盒马鲜生·西湖店", "categoryName": "生鲜",
    "address": "上城区湖滨路 18 号 B1",
    "latitude": 30.2502, "longitude": 120.1629,
    "distanceMeters": 242, "rating": 4.7, "isOpen": true,
    "deliveryRadiusMeters": 3000, "supportsPickup": true,
    "coverImageUrl": "/platform-admin-api/api/shops/1/cover"
  }]
}

coverImageUrl 为相对网关路径：客户端用 Gateway 基址拼接；
直连 PlatformAdmin.API 时去掉 /platform-admin-api 前缀。

400 参数缺失 / lat、lng 越界 / radius 不在白名单
```

**范围内**
- haversine 距离计算（数据量小时内存算，大于 1 万店再上 PostGIS）
- 按距离升序；rating 排序时再按距离次序稳定
- 沿用 A1 的平台申请坐标来源，目录和附近查询采用同一条最新关联申请；只返回经纬度均有值且非 (0,0) 的店铺，无有效坐标的店铺不计入 total
- nearby 仅返回平台派生的相对封面路径 /platform-admin-api/api/shops/{id}/cover；其他封面值返回 null，客户端用 Gateway 基址解析
- radiusMeters 省略时默认 3000；take 上限 100，默认 20

**不做**
- 不做全文搜索（C4 再做）
- 不做店铺详情聚合（C2 再做）

**验收标准**
- [ ] 1km 半径不包含 1.2km 的店；边界值确定
- [ ] 总数为过滤后的总数，不是当前页条数
- [ ] 分页 skip/take 正确，无重复/漏项
- [ ] coverImageUrl 为相对路径或 null，JSON 里不出现域名
- [ ] 5,000 家店本地基准 < 200ms
- [ ] 参数非法返回 400，不返回 500

**核验方式**
- 集成测试：种子 3 家不同距离店铺
- curl 边界用例
- 基准脚本

#### 第 4 步 · P0-A3 · 店铺坐标必填与存量回填

- **优先级**：P0　**估算**：1 人日　**累计**：4.5 人日
- **前置**：第 1 步（P0-A1）
- **目标**：新注册店必须有坐标；存量无坐标店可识别、可补录。
- **触点**：src/ClientApp/ViewModels/ShopRegistrationViewModel.cs；src/ClientApp/ViewModels/ShopApplication*.cs；src/PlatformAdmin.API/（审核端点）；docs/（回填脚本）

**契约 / 做法**

```
POST /api/shops/application 请求体新增必填 latitude、longitude；审核通过时校验非 (0,0)。
```

**范围内**
- 审批保留与店铺关联的申请坐标；存量地理补录写回同一来源。没有可关联申请的存量店标记待补，A3 需明确其补录入口与记录关联后再回填，避免另建第二套坐标
- 表单校验：缺坐标不允许提交
- 审核：坐标为 0/0 或空则拒绝并给出原因
- 存量审计脚本：输出 shopId、name、address、hasGeo

**不做**
- 不做自动地理编码（先人工补录）

**验收标准**
- [ ] 坐标缺失时提交被阻止，提示明确
- [ ] 坐标为 (0,0) 的申请审核不通过
- [ ] 存量脚本 dry-run 输出数量与明细，可重复执行

**核验方式**
- 表单走查
- 接口 400 用例
- 脚本 dry-run

### 阶段二 · 做产品（第 5–13 步）

#### 第 5 步 · P0-B1 · 地图提为首页，Windows 可见

- **优先级**：P0　**估算**：1 人日　**累计**：5.5 人日
- **前置**：无
- **目标**：打开 App 第一屏是地图/附近；Windows 也能看到地图（WebView 兜底）。
- **触点**：src/ClientApp/AppShell.xaml；src/ClientApp/Views/MapView.xaml(.cs)；src/Amap.Maui/

**契约 / 做法**

```
TabBar 顺序：MAP → CATALOG → 我的；移除 MAP 的 OnPlatform 隐藏。
```

**范围内**
- MAP 为第一个 Tab
- Windows 用 WebView + 高德 JS API 或“附近列表 + 静态地图”降级
- 无 API Key 时不崩溃

**不做**
- 不改 Android 原生 Amap 绑定
- 不做 3D/路况图层

**验收标准**
- [ ] 三平台均可编译
- [ ] Windows 启动进入地图页，无 Key 时显示降级视图
- [ ] Android 地图行为不回退

**核验方式**
- 三平台 build
- Windows 手工冒烟
- Android 冒烟

#### 第 6 步 · P0-B2 · 重写 MapViewModel：附近、半径、排序、选中

- **优先级**：P0　**估算**：1.5 人日　**累计**：7 人日
- **前置**：第 1 步（P0-A1）、第 3 步（P0-A2）
- **目标**：地图页有完整的数据与交互状态，不再只是几个静态 pin。
- **触点**：src/ClientApp/ViewModels/MapViewModel.cs；src/ClientApp/Services/Shops/INearbyShopService.cs（新增）；src/ClientApp/MauiProgram.cs（DI）；src/ClientApp/Services/Shops/ShopRegistrationService.cs（实现）；src/ClientApp/Services/EShopJsonSerializerContext.cs（序列化注册）

**契约 / 做法**

```
public interface INearbyShopService {
  Task<NearbyShopPage> GetNearbyAsync(
    double lat, double lng, int radiusMeters,
    string? category, NearbySort sort, int take, int skip, CancellationToken ct);
}
public enum NearbySort { Distance, Rating }
```

**范围内**
- 属性：NearbyShops、RadiusMeters(1000/2000/3000/5000)、SortMode、SelectedShop、IsLoading、Error
- 命令：LoadNearby、SetRadius、SetSort、SelectShop、Locate
- 定位失败回退 RegionPickerPage 手选区域

**不做**
- 不做 pin 聚合（B4）

**验收标准**
- [ ] 切半径触发重新请求
- [ ] 切排序立即重排，不重复请求全量
- [ ] 接口失败展示错误态并可重试
- [ ] 定位拒绝授权时可手选区域

**核验方式**
- VM 单测（状态机）
- 手工交互

#### 第 7 步 · P0-C1 · 多店上下文 IShopContext

- **优先级**：P0　**估算**：1.5 人日　**累计**：8.5 人日
- **前置**：第 1 步（P0-A1）
- **目标**：从“单 current shop”变成“可切换的多店”，购物车与目录跟随店铺。
- **触点**：src/ClientApp/Services/Shops/IShopService.cs；src/ClientApp/Services/Shops/IShopContext.cs（新增）；src/ClientApp/Services/Shops/ShopService.cs；src/ClientApp/ViewModels/ShopWorkspaceViewModel.cs（沿用顾客选店入口）；src/ClientApp/MauiProgram.cs；src/ClientApp/ViewModels/CatalogViewModel.cs；src/ClientApp/ViewModels/BasketViewModel.cs；src/ClientApp/Views/CatalogView.xaml（切店入口）

**契约 / 做法**

```
public interface IShopContext {
  int? CurrentShopId { get; }
  ShopDirectoryEntry? CurrentShop { get; }
  event EventHandler? ShopChanged;
  Task SetShopAsync(int shopId);
}
```

**范围内**
- GetCurrentShopAsync 保留，内部走 context 兼容旧代码
- 深链 ?shopId= 可设置上下文
- 切店广播 ShopChanged，Catalog/Basket 监听重载

**不做**
- 不改 ShopHost 安装/托管机制

**验收标准**
- [ ] 切店后目录与购物车重载
- [ ] 两家店购物车互不影响
- [ ] 旧调用点不编译报错

**核验方式**
- 单测：切店事件
- 手工切店
- 回归旧流程

#### 第 8 步 · P0-C2 · StorefrontView 店铺窗口

- **优先级**：P0　**估算**：3 人日　**累计**：11.5 人日
- **前置**：第 3 步（P0-A2）、第 7 步（P0-C1）
- **目标**：顾客能看一家店的完整主页，这是“店铺为本”的界面落点。
- **触点**：src/ClientApp/Views/StorefrontView.xaml(.cs)；src/ClientApp/ViewModels/StorefrontViewModel.cs；src/ClientApp/AppShell.xaml.cs（路由）；src/PlatformAdmin.API/HostedShopCommerce.Reviews.cs

**契约 / 做法**

```
路由 Storefront?shopId={id}；数据来自 /api/shops/{id} 与 /api/shops/{id}/products。
```

**范围内**
- 封面、名称、评分、营业时间、地址、距离
- 配送/自提标识、导航按钮
- 分类、商品列表、评价摘要、关注/收藏
- 评价聚合（服务端配套）：评价新增/修改/删除后，在店铺库重算评分均值（两位小数），写回平台库 dbo.Shop.Rating；无评价为 null

**不做**
- 不做店铺装修编辑器（后续）

**验收标准**
- [ ] 页面能加载任一店铺并展示上述字段
- [ ] “导航”打开地图并定位到店铺
- [ ] “自提”展示自提信息
- [ ] 加购进入该店购物车
- [ ] 提交或删除评价后，目录的 rating 反映新均值

**核验方式**
- UI 走查
- 接口断言
- 加购回归

#### 第 9 步 · P0-B3 · 地图交互：pin → 店铺卡 → 进店

- **优先级**：P0　**估算**：2 人日　**累计**：13.5 人日
- **前置**：第 6 步（P0-B2）
- **目标**：点 pin 不再跳外部地图，而是选中店铺、弹出卡片、可进店。
- **触点**：src/ClientApp/Views/MapView.xaml(.cs)；src/ClientApp/ViewModels/MapViewModel.cs

**契约 / 做法**

```
Pin 点击 → SelectShop(id)；底部卡片按钮跳转 Storefront?shopId={id}。
```

**范围内**
- pin 高亮 + 底部卡片（名称、距离、评分、营业、标签）
- “进店”导航到 Storefront
- 底部附近列表与 pin 选中联动

**不做**
- 不做路线导航（复用现有 Amap 外部/内置导航）

**验收标准**
- [ ] 点 pin 弹出对应店铺卡片，不跳外部地图
- [ ] 点“进店”进入正确 shopId 的店铺页
- [ ] 列表滚动选中与地图 pin 同步

**核验方式**
- UI 冒烟
- 导航参数断言

#### 第 10 步 · P1-C5 · 小区长图层、主页与对话

- **优先级**：P1　**估算**：2 人日　**累计**：15.5 人日
- **前置**：第 8 步（P0-C2）、第 9 步（P0-B3）
- **目标**：在地图上显著标出小区长/自提点，点开可看主页并直接对话，让“有人管我”落到地图上。
- **触点**：src/ClientApp/Views/MapView.xaml(.cs)（第二图层与头像标记）；src/ClientApp/ViewModels/MapViewModel.cs（图层开关、选中小区长）；src/ClientApp/Views/CaptainView.xaml(.cs)（新增）；src/ClientApp/ViewModels/CaptainViewModel.cs（新增）；src/ClientApp/Services/Shops/ICaptainService.cs（新增）；src/ClientApp/Services/Messages/（复用站内消息）

**契约 / 做法**

```
GET /api/captains/nearby?lat=&lng=&radius=   → 头像、小区、距离、服务时间、认证
GET /api/captains/{id}                        → 主页、今日到货、在售
GET /api/captains/{id}/pickup?userId=         → 待取件
POST /api/messages/threads                    → 复用现有消息

地图层：type=shop|captain 分图层渲染；低缩放按小区聚合。
```

**范围内**
- 地图第二图层：圆形头像 + 小房子角标，暖色，与店铺 pin 区分
- 图层开关“自提点/小区长”，默认关；有待取件时自动打开
- 点击标记弹底部卡片：头像、姓名、小区、距离、服务时间、待取件、三个按钮
- 小区长主页：头部、今日到货、在售、自提说明、评价
- 对话：复用站内消息，支持文本 + 订单卡片 + 自提提醒；首次自动问候
- 隐私：未下单只显示小区/楼栋；下单后显示取货点；不暴露手机号
- 认证角标：平台认证的小区长才显示

**不做**
- 不做实时语音/视频
- 不做群聊/打赏
- 不做小区长排行榜

**验收标准**
- [ ] 标记与店铺可区分，图层可开关
- [ ] 点标记进主页，能看到今日到货与在售
- [ ] 能发起对话并收到自动问候
- [ ] 未下单不暴露门牌；下单后显示取货点
- [ ] 认证角标显示；低缩放聚合，不糊地图

**核验方式**
- 地图图层 UI 冒烟
- 对话收发集成测试
- 隐私用例：未下单/下单两种

#### 第 11 步 · P0-C3 · 购物车与结算按 shopId 隔离

- **优先级**：P0　**估算**：2 人日　**累计**：17.5 人日
- **前置**：第 7 步（P0-C1）
- **目标**：多店购物车不串，结算只结当前店。
- **触点**：src/ClientApp/Services/Basket/BasketService.cs；src/ClientApp/ViewModels/CheckoutViewModel.cs；src/ClientApp/ViewModels/StoreCheckoutViewModel.cs

**契约 / 做法**

```
购物车 key = (userId, shopId)；结算请求必须带 shopId。
```

**范围内**
- 加购/改量/删除都按 shopId 定位
- 订单历史按店过滤

**不做**
- 不做跨店合并结算

**验收标准**
- [ ] A 店加购不影响 B 店
- [ ] 结算金额只含当前店商品
- [ ] 订单历史切换店铺后正确过滤

**核验方式**
- 集成测试
- 手工双店加购

#### 第 12 步 · P1-C4 · 半径内搜索

- **优先级**：P1　**估算**：1 人日　**累计**：18.5 人日
- **前置**：第 3 步（P0-A2）、第 6 步（P0-B2）
- **目标**：搜索结果限定在当前配送圈，而不是全库。
- **触点**：src/ClientApp/ViewModels/CatalogViewModel.cs；src/PlatformAdmin.API/（nearby 增加 q 参数）

**契约 / 做法**

```
GET /api/shops/nearby?...&q=盒马 → 只返回半径内名称/分类命中的店。
```

**范围内**
- 关键词匹配店名与分类
- 无结果提示“扩大半径”

**不做**
- 不做拼音/模糊纠错

**验收标准**
- [ ] 搜“盒马”只返回半径内店铺
- [ ] 无结果时可一键扩大半径

**核验方式**
- 接口用例
- UI 冒烟

#### 第 13 步 · P1-B4 · Pin 聚合与视野加载

- **优先级**：P1　**估算**：1 人日　**累计**：19.5 人日
- **前置**：第 9 步（P0-B3）
- **目标**：店铺多时地图不卡、请求不重复。
- **触点**：src/ClientApp/Views/MapView.xaml.cs；src/ClientApp/ViewModels/MapViewModel.cs

**契约 / 做法**

```
区域变化防抖 300ms；缩放低于阈值时聚合。
```

**范围内**
- 聚合显示数量
- 按视野增量加载
- 去重与取消旧请求

**不做**
- 不做离线瓦片

**验收标准**
- [ ] 500 个 pin 首屏渲染 < 1s
- [ ] 拖动停止后只发一次请求
- [ ] 快速缩放不产生竞态（旧请求取消）

**核验方式**
- 性能脚本
- 手工快速拖动

### 阶段三 · 补差异（第 14–20 步）

#### 第 14 步 · P1-D1a · 公开账本：查询、权限与导出

- **优先级**：P1　**估算**：1.5 人日　**累计**：21 人日
- **状态**：已完成（待平台基线提交后单独提交）
- **提交依赖**：依赖平台底座；底座提交后单独提交 D1a，并在干净检出复跑查询/导出。
- **前置**：无
- **目标**：店主能按月查看平台收支、覆盖率与费率，并导出 PDF/CSV。
- **触点**：src/PlatformAdmin.API/GovernanceLedgerEndpoints.cs；src/ClientApp/Services/Shops/IGovernanceService.cs；src/ClientApp/Views/Governance/LedgerView.xaml(.cs)；src/ClientApp/Views/ProfileView.xaml（入口）；src/ClientApp/ViewModels/ProfileViewModel.cs

**契约 / 做法**

```
GET /api/governance/ledger?month=2026-11
GET /api/governance/ledger/export?month=2026-11&format=csv|pdf

返回：month、revenue、cost、netIncome、coverageRate、coveredShops、
eligibleShops、serviceFeeRate、feeCap（0.03）、generatedAt
```

**范围内**
- 只读 GET；写入 405；匿名/访客 401；Registered 200
- 按月查询；非法月份 400；未发布月份 404
- 覆盖率 = covered/eligible，除零返回 null
- PDF/CSV 含月份、生成时间、全部数字
- MAUI「我的」入口 + LedgerView 月份选择、查询、保存
- 3% 费率上限随响应与导出输出

**不做**
- 不做月结发布（D1b）
- 不做真实 P&L 勾稽（D1b）
- 不做记账（复用财务）

**验收标准**
- [ ] 10/11 月查询 200；非法月份 400；未发布月份 404
- [ ] 店主 GET 200、PUT 405；匿名/访客 401
- [ ] PDF/CSV 含月份、生成时间、数字；PDF 中文渲染正常
- [ ] 覆盖率、服务费率、3% 上限正确

**核验方式**
- 按月查询用例
- 权限矩阵（匿名/访客/店主/写入）
- PDF/CSV 读回

#### 第 15 步 · P1-D1b · 月结发布与真实 P&L 勾稽

- **优先级**：P1　**估算**：2.5 人日　**累计**：23.5 人日
- **状态**：机制与 MAUI 保存已验证；待首个真实财务批次导入并勾稽后关单。
- **前置**：第 14 步（P1-D1a）
- **目标**：让 platform_pnl_monthly 有真实来源：月度汇总/发布动作，与账套逐月勾稽，并补 MAUI 保存点验。
- **触点**：src/PlatformAdmin.API/GovernanceLedgerEndpoints.cs（来源展示）；src/PlatformAdmin.API/（月结任务或发布端点）；src/PlatformAdmin.API/Schema.sql（source_reference 使用）；src/ClientApp/Views/Governance/LedgerView.xaml(.cs)（来源展示、保存点验）

**契约 / 做法**

```
POST /api/governance/ledger/publish { month, sourceReference }   （平台管理员）
或 后台月结任务：按 P&L 明细汇总写入 dbo.platform_pnl_monthly

GET /api/governance/ledger 增加 sourceReference 字段
```

**范围内**
- 月结汇总：从真实 P&L 明细计算 revenue/cost/covered/eligible/fee
- 写入 platform_pnl_monthly；source_reference 记录账套批次/凭证号
- 发布动作：管理员确认后 published_at；重复发布幂等
- 响应与导出展示数据来源
- 与真实账套逐月勾稽
- Windows MAUI 手工保存 PDF/CSV 点验

**不做**
- 不做记账（复用财务）
- 不做实时 P&L
- 不改 D1a 的查询/权限契约

**验收标准**
- [ ] 真实月份账本与财务月结一致
- [ ] 发布幂等；未发布仍是 404
- [ ] 响应/导出含 sourceReference
- [ ] MAUI 保存的 PDF/CSV 落盘且能打开

**核验方式**
- 真实账套勾稽
- 发布幂等
- MAUI 保存点验

#### 第 16 步 · P1-D2a · 商家委员会：提案、表决与规则引擎

- **优先级**：P1　**估算**：1.5 人日　**累计**：25 人日
- **状态**：API、状态机、权限、审计与投票端 UI 通过；工作台 UI 由 D2b 承接。
- **提交依赖**：依赖平台底座；底座提交后单独提交 D2a。
- **前置**：第 15 步（P1-D1b）
- **目标**：把委员会的规则引擎跑通：委员任期、提案状态机、一人一票、法定人数与阈值、正式账本门槛、审计与投票端 UI。
- **触点**：src/PlatformAdmin.API/CommitteeEndpoints.cs；src/PlatformAdmin.API/Schema.sql（committee 表）；src/ClientApp/Services/Shops/IGovernanceService.cs；src/ClientApp/Views/Governance/CommitteeView.xaml(.cs)；src/ClientApp/Views/ProfileView.xaml（入口）

**契约 / 做法**

```
GET  /api/governance/committee/proposals?status=
POST /api/governance/committee/proposals
POST /api/governance/committee/proposals/{id}/open | second | start-voting | vote | close | publish
GET  /api/governance/committee/proposals/{id}
```

**范围内**
- 委员任期：starts_on/ends_on，过期委员不能投票
- 角色：管理员建/开/关/公示；委员创建/附议/投票；店主只读；匿名 401、非委员 403
- 状态机：draft → open → voting → closed → published；跳步 409
- 附议：作者不能附议；至少 1 名有效委员附议才能开投票
- 一人一票：vote 唯一约束，重复投票 409；elector 快照
- 法定人数：participating*3 >= eligible*2（2/3）
- 通过阈值：yes > no；平票判否
- 正式账本门槛：预算/费率类必须引用已发布且经财务核验的批次；fixture/test 被拒
- 审计：create/open/second/start-voting/vote/close/publish 全写
- 投票匿名：时间线隐藏 vote 的 actor
- MAUI 投票端：列表、详情、时间线、三个投票按钮；店主只读

**不做**
- 不做工作台 UI（D2b）
- 不做线上签章
- 不做提案编辑/撤回

**验收标准**
- [ ] 创建→附议→开投票→投票→关闭→公示闭环
- [ ] 一人一票、重复投票 409、非委员 403、匿名 401
- [ ] 法定人数 2/3 生效；平票判否
- [ ] 三种结果：3/3 通过、1/3 无人数被否、2/3 平票被否
- [ ] 预算/费率类引用 fixture 被拒，正式批次放行
- [ ] 审计可查，投票人隐藏
- [ ] MAUI 投票端可查看、可投票；店主只读

**核验方式**
- 流程测试（三种结果）
- 权限矩阵（401/403）
- 投票端 UI 冒烟

#### 第 17 步 · P1-D2b · 商家委员会工作台 UI

- **优先级**：P1　**估算**：2 人日　**累计**：27 人日
- **状态**：已完成（待平台底座提交）
- **前置**：第 16 步（P1-D2a）
- **目标**：让委员和管理员在 MAUI 里完成创建、附议、开启、投票、关闭、公示，不再依赖 API 手调。
- **触点**：src/ClientApp/Views/Governance/CommitteeView.xaml(.cs)；src/ClientApp/Services/Shops/IGovernanceService.cs

**契约 / 做法**

```
UI 动作映射到 D2a 已有接口：
创建（标题/正文/类别/账本月份）、附议、open、start-voting、close、publish；
按 canManage / canVote / elector 控制可见性。
```

**范围内**
- 创建提案表单：标题、正文、类别（rule/budget/fee）；预算/费率需选账本月份
- 附议按钮：委员可见，作者不可附议
- 管理员动作：open/start-voting/close/publish，按 canManage 显示
- 投票后禁用/隐藏按钮；刷新后自动重载当前提案
- 409/403 转成可读提示，不只显示状态码
- 角色可见性：非委员无创建/附议；店主只读

**不做**
- 不做线上签章
- 不做提案编辑/撤回
- 不改 D2a 的接口契约

**验收标准**
- [ ] UI 走完 创建→open→附议→start-voting→vote→close→publish，全程不调 API
- [ ] 刷新后详情保留，不出现空白
- [ ] 投票后按钮禁用，重复提交不再发生
- [ ] 非委员/店主看不到管理入口
- [ ] 预算/费率提案必须选账本月份，fixture 被拒
- [ ] 409/403 有可读文案

**核验方式**
- 工作台 UI 走查
- 角色可见性矩阵
- 与 API 结果对账

#### 第 18 步 · P1-D3a · 小区集采核心链路：簇、角色、活动、分账

- **优先级**：P1　**估算**：3 人日　**累计**：30 人日
- **状态**：已完成（待平台基线提交后单独提交）
- **提交依赖**：依赖 PostgreSQL 平台基线、站内消息表与网关项目进入 Git 后单独提交；不等待 D1/D2。
- **前置**：第 2 步（P0-A4）
- **目标**：把集采的核心链路跑通：簇与角色、活动与阶梯价、收货与分账、通知与提醒、状态机与审计。
- **触点**：src/PlatformAdmin.API/GroupBuyingEndpoints.cs；src/PlatformAdmin.API/GroupBuyingReminder.cs；src/Shared/ShopProcurementContracts.cs；src/Shared/ShopProcurementReceiptContracts.cs；src/PlatformGateway/GatewayExtensions.cs（网关入口）；src/PlatformAdmin.API/Program.cs（注册）

**契约 / 做法**

```
簇与角色
GET  /api/group-buying/clusters?shopId=
POST /api/group-buying/clusters
PUT  /api/group-buying/clusters/{id}/members  { subject, shopId, role }

活动与报名
GET  /api/group-buying/clusters/{id}/campaigns
POST /api/group-buying/clusters/{id}/campaigns
POST /api/group-buying/campaigns/{id}/actions { action, ... }

收货与分账
GET  /api/group-buying/campaigns/{id}/reconciliation
GET  /api/group-buying/public/ledger?clusterId=&month=

提醒（后台任务）
截单前 24h 只发未报名成员，ON CONFLICT 不重复
```

**范围内**
- 六角色 API 权限：admin / buyer / finance / leader / member / captain，越权 403
- 簇 20–30 店、3 公里内、一个中转点
- 活动状态机 Draft→Open→Closed→Shipped→Received→Settled→Published；跳步 409
- 报名与承诺量；达量阶梯价
- 中转点按店收货，实收 + 损耗 = 承诺量
- 分账：order − loss − paid、savings、fee，可逐笔对账
- 四节点通知写入 notice + PlatformPrivateMessage
- 24h 截单提醒只发未报名成员，不重复
- 回退仅 1–3，需原因，写前后状态审计
- 公示查询：采购额、节省额、平台服务费
- 不做多级分销字段或下线入口

**不做**
- 不做按角色的页面（D3b）
- 不做财务收件与客户端收件箱（D3b）
- 不做 D1 账本复用（D3b）
- 不做生鲜、跨城物流、多级分销

**验收标准**
- [ ] 六角色越权请求均返回 403
- [ ] 20 店、200 件、阶梯 10→8，截单→发货→到货→分账→公示全链路
- [ ] 20 行逐笔对账：80−8−20=52，合计 1,040，服务费 28.80
- [ ] 报名、截单、到货、分账四个节点通知逐条匹配
- [ ] 19 家未报名收到提醒，已报名未收到
- [ ] 公示返回采购 1,440、节省 720、服务费 28.80
- [ ] 跳步 409；回退留下原因与前后状态
- [ ] 无多级分销字段或发展下线入口

**核验方式**
- 20 店端到端日志
- 六角色 403 矩阵
- 逐笔对账 CSV
- 通知与提醒计数

#### 第 19 步 · P1-D3b · 小区集采角色工作台与收件

- **优先级**：P1　**估算**：3 人日　**累计**：33 人日
- **状态**：已完成（待平台底座提交）
- **前置**：第 14 步（P1-D1a）、第 15 步（P1-D1b）、第 16 步（P1-D2a）、第 17 步（P1-D2b）、第 18 步（P1-D3a）
- **目标**：把统一工作台拆成按角色的页面，补齐财务收件、客户端收件箱与 D1 月度账本复用。
- **触点**：src/PlatformAdmin.API/GroupBuyingPages.cs（按角色拆路由）；src/PlatformAdmin.API/GroupBuyingEndpoints.cs（财务收件）；src/ClientApp/Views/NotificationsView.xaml（收件箱）；src/ClientApp/Views/Governance/LedgerView.xaml（D1 复用）

**契约 / 做法**

```
页面路由（按角色）
平台：/group-buying/admin/clusters | campaigns | quotes | settlement
店铺：/group-buying/shop/hall | orders | reconciliation
小区长：/group-buying/captain/receive | distribution
委员会：/group-buying/committee/quotes | ledger

收件
分账完成 → 成员 + 财务
客户端 GET /api/messages 展示 group-buying 平台消息
```

**范围内**
- 平台 4 页：簇管理、活动编辑、报价审议、分账结算
- 店铺 3 页：集采大厅、我的集采、集采对账
- 小区长 2 页：中转点收货、分货清单
- 委员会 2 页：报价审议记录、月度账本（只读）
- 页面按角色隐藏无权限操作，不再只靠 403 兜底
- 分账完成通知加财务收件人
- 客户端收件箱展示集采消息、线程与未读
- D1 完成后用 LedgerView 替换 /group-buying/ledger
- 所有页面经网关可访问
- 本轮做服务端按角色路由页面；MAUI 原生采购页另开卡（P1-D3c）

**不做**
- 不新建聊天系统
- 不做生鲜、多级分销
- 不保留统一工作台作为对外交付页面（可留作内部工具）
- 本轮不做 MAUI 原生采购页（另开 P1-D3c）

**验收标准**
- [ ] 每个角色只看到自己的页面与操作
- [ ] 财务收到分账完成通知
- [ ] 客户端收件箱能显示集采消息并点开
- [ ] 公示走 D1 的 LedgerView，不再用独立 HTML 页
- [ ] 九个角色页面 + 两个委员会只读页均可经网关访问

**核验方式**
- 角色页面走查
- 财务收件用例
- 客户端收件箱集成测试
- D1 复用核对

#### 第 20 步 · P1-D4 · 数据导出：兑现“数据可带走”

- **优先级**：P1　**估算**：1.5 人日　**累计**：34.5 人日
- **状态**：已完成（待平台底座提交）
- **前置**：第 7 步（P0-C1）
- **目标**：店可导出自己的客户与订单，退出不设障碍。
- **触点**：src/ClientApp/Views/Shop/DataExportView.xaml(.cs)；src/PlatformAdmin.API/（导出端点）

**契约 / 做法**

```
POST /api/shops/{id}/export { type: customers|orders } → 异步任务 + 24h 下载链接。
```

**范围内**
- 异步导出
- 审计日志
- 链接过期

**不做**
- 不做实时流式导出

**验收标准**
- [ ] 导出只含本店数据，越权返回 403
- [ ] 任务状态可查
- [ ] 链接 24h 后失效

**核验方式**
- 越权测试
- 内容抽样比对

## 五、核验矩阵（核验方执行）

| 步 | 卡 | 核验手段 |
|---|---|---|
| 1 | P0-A1 | 编译 + 契约快照 + 序列化单测 |
| 2 | P0-A4 | 迁移 up/down + 字段断言 + 目录接口断言 |
| 3 | P0-A2 | 集成测试（3 家不同距离）+ 边界 curl + 基准 |
| 4 | P0-A3 | 表单走查 + 400 用例 + 回填脚本 dry-run |
| 5 | P0-B1 | 三平台 build + Windows/Android 冒烟 |
| 6 | P0-B2 | VM 状态机单测 + 手工切半径/排序 |
| 7 | P0-C1 | 切店事件单测 + 旧流程回归 |
| 8 | P0-C2 | UI 走查 + 接口断言 + 评分聚合回归 + 加购回归 |
| 9 | P0-B3 | UI 冒烟 + 导航参数断言 |
| 10 | P1-C5 | 图层 UI 冒烟 + 对话收发集成测试 + 隐私用例 |
| 11 | P0-C3 | 双店加购集成测试 |
| 12 | P1-C4 | 接口用例 + UI 冒烟 |
| 13 | P1-B4 | 性能脚本（500 pin）+ 快速拖动 |
| 14 | P1-D1a | 按月查询 + 401/405 + PDF/CSV 读回 |
| 15 | P1-D1b | 真实月结勾稽 + 发布幂等 + MAUI 保存点验 |
| 16 | P1-D2a | 提案闭环 + 权限矩阵 + 投票端 UI 冒烟 |
| 17 | P1-D2b | 工作台 UI 走查 + 角色可见性 + 与 API 对账 |
| 18 | P1-D3a | 20 店端到端 + 六角色 403 + 对账 + 提醒 |
| 19 | P1-D3b | 角色页面走查 + 财务收件 + 收件箱用例 + D1 复用 |
| 20 | P1-D4 | 越权测试 + 内容抽样 |

## 六、完成定义（DoD）

- 代码可编译（ClientApp + 涉及的后端项目）。
- 新增/修改的公开契约有单测或契约快照。
- 接口有集成测试；页面有至少一条冒烟路径。
- 没有新增必填字段导致旧客户端失败。
- PR 描述里写明对应卡片 ID 与验收项勾选。

## 七、提交约定

- 分支名：`feat/{卡片ID}-{短描述}`，例：`feat/P1-D2b-committee-workbench`。
- 一个 PR 只做一步；第 N 步的 PR 里写明“前置第 x 步已合入”。
- PR 描述模板：卡片 ID、验收项勾选、测试命令、截图（涉及 UI 时）。
- 不改与本步无关的格式化；不做顺手重构。
- 每步完成后打 tag：`step-{NN}-{卡片ID}`，便于回滚与核验。

## 八、为什么是这个顺序

1. **先契约，再实现**：A1 改的是两端共享的 record，先合入，后面所有卡都基于同一份契约。
2. **先数据，再接口**：A4 把营业状态、半径、自提、评分与封面落到平台库，A2 的 nearby 才有字段。
3. **先接口，再界面**：A2 通了，B2/B3 的地图和列表才有真实数据。
4. **先地图，再多店**：B1–B3 让地图先跑起来，再动 C1 的多店上下文。
5. **先窗口，再购物车**：C2 定了“一家店长什么样”，C3 才知道按什么隔离。
6. **先窗口与 pin，再让小区长上地图**：C2 给主页、B3 给选中，C5 才有落点。
7. **先账本查询，再月结发布**：D1a 把页面和导出做出来，D1b 接真实账套；避免公开一份没有来源的账。
8. **先规则引擎，再工作台**：D2a 把状态机、票权、账本门槛跑通；D2b 再把创建/附议/管理动作搬进界面。
9. **先核心链路，再角色页面**：D3a 把簇、活动、分账、通知跑通；D3b 在 D1/D2 之后补齐角色页面与收件。
10. **导出放最后**：D4 是退出机制，依赖 C1 的店上下文。
