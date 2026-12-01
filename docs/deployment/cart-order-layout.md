# 购物车与店铺订单布局调整

日期：2026-11-24。操作仓库：`D:\netmaui\eShop`。

## 调整

- 普通购物车：导航区域使用 16 号常规标题，删除正文重复标题和装饰行；商品区域与金额区域分开，数量、合计、金额明细和结算按钮不再重叠。空车时结算按钮禁用。
- 店铺购物车与订单：删除正文大标题，使用紧凑店铺选择栏；购物车和订单记录分区切换。购物车宽窗口左右分栏，窄窗口上下排列；组合、优惠券及店主工具按需展开。
- 订单商品明细改为可展开区域，保留原有付款、自提码、取消和电子小票操作条件。
- 未修改 ViewModel、后端金额计算、权限及店铺锁定规则。

## 验证记录

- 主仓库 Windows Debug 构建通过，0 警告、0 错误。命令：`dotnet build src/ClientApp/ClientApp.csproj --no-restore -f net10.0-windows10.0.19041.0 -c Debug -r win-x64 --artifacts-path E:/Codex/artifacts/cart-layout-windows -p:UseMonoRuntime=false -p:AutoStartLocalBackend=false`。新输出目录首次构建先执行了包还原。
- 本机后端 `http://localhost:50858/health` 返回 200。
- 已用缓存登录的 shjinfo 打开普通购物车：标题无大字重复，空车文案、数量 0、合计 CNY ¥0.00、金额明细及结算按钮分区正常；自动化确认空车结算按钮为 disabled。
- 首次打开店铺页发现运行时 XAML 错误：FlexLayout 不支持 Spacing 属性。已删除该属性并重新构建通过。
- 修复后重启客户端，Windows 自动化连续返回 `foreground window did not report a process id`。已请用户将客户端切回前台；店铺页修复后的实际显示、订单明细展开及窄窗口布局仍待复验，不能据此认定通过。
- 本轮未新增订单、付款、核销或正式启用；华为云 443 继续搁置。

## 本机产物

- 构建日志：`E:\Codex\artifacts\cart-layout-windows-build.log`
- 程序：`E:\Codex\artifacts\cart-layout-windows\bin\ClientApp\debug_net10.0-windows10.0.19041.0_win-x64\ClientApp.exe`
- 普通购物车截图：`D:\netmaui\eShop\artifacts\cart-layout\basket.png`（本机证据，未纳入版本控制）

## Windows 关闭行为修复

2026-11-24，用户反馈购物车页点击右上角关闭按钮会退出整个程序。原因是购物车与订单使用主窗口导航，Windows 原生关闭事件此前只在登录／注册页面拦截。

- `App.xaml.cs` 对 `BasketView`、`StoreCheckoutView` 取消原生窗口关闭，返回导航栈上一页；无上一页时回到地图。没有调用清空购物车或退出登录。登录／注册原有返回浏览行为保留。
- 主仓库 Windows Debug 重新构建通过，0 警告、0 错误；日志 `E:\Codex\artifacts\cart-close-windows-build.log`。
- shjinfo 实际界面验收：地图 → 购物车 → 点击原生 × → 地图，窗口及登录保留；购物车 → 店铺订单 → 点击原生 × → 原购物车，窗口保留。购物车为空，本轮未验证非空购物车数量，但关闭分支不执行购物车写操作。
- 本机截图：`artifacts/cart-layout/close-basket-return-map.png`、`artifacts/cart-layout/close-orders-return-basket.png`。未新增订单、付款、核销或正式启用。
- 此次已确认修复后的店铺页能够打开并显示店铺选择区域；上节订单明细及窄窗口的完整布局复验仍未完成。

## 取消购物车与订单合并入口

2026-11-24，按用户要求改为从“我的”分别进入购物车和订单。

- 平台“我的”增加独立“购物车”导航，取消“店内结账”合并入口。普通购物车移除“店铺订单”按钮。
- 本店“我的”原有购物车编辑、订单及券包风琴明细保留；购物车提供“去结算”，订单提供“查看订单与付款”，均锁定当前店铺。
- 原页面内部复用结算和订单实现，但不再提供混合标签页；结算入口只显示购物车结算，订单入口只显示订单。订单模式不读取购物车，付款、提货码与小票操作保留原条件。
- 补齐原有 `MyOrders` 路由缺失；平台订单认证或网络读取失败显示页内提示，清除旧订单数据，避免刷新异常退出。独立“我的订单”也遵循关闭只返回的行为。

### 验证

- 主仓库 Windows Debug 构建成功，0 警告、0 错误，日志 `E:\Codex\artifacts\cart-split-windows-build.log`。
- 定向客户端单测 29 项通过、0 失败，覆盖 StoreCheckoutTests、ShopCustomerViewModelTests、MyOrdersAvailabilityTests；日志 `E:\Codex\artifacts\cart-split-tests.log`。新增验证订单模式不读购物车、切店后导航锁定当前店铺、离店不导航，以及平台订单认证／网络异常清除旧数据并提示。
- Windows shjinfo：平台“我的 → 购物车”正常打开独立购物车，不再显示订单按钮；点击 × 返回“我的”。
- “我的 → 订单与服务 → 我的订单 → 查看店铺订单 → 山海经信息”可打开独立店铺订单。已完成订单金额 CNY ¥199.99，展开显示演示运动手表、数量 1、小计 CNY ¥199.99，未出现购物车或结算控件。
- 当前本机平台订单接口仍返回认证失败，已实际确认显示页内提示且程序保持运行；店铺订单正常读取。本轮没有修复该接口的认证根因，也未宣称平台订单数据加载通过。
- 截图：`artifacts/cart-layout/cart-only.png`、`my-orders-only.png`、`store-orders-only.png`。未新增订单、付款、核销或正式启用；未安装真机；地图、品牌修改保留，华为云 443 继续搁置。

## 顶栏购物车简略预览

2026-11-24，顶栏购物车改为弹窗，完整购物车集中到“我的”。

- 弹窗最多展示三项，包含缩略图、商品名称、件／组数量及金额；合计覆盖全部商品，另显示单品件数、组合组数和展开实物件数。空车、游客、读取失败及超时有对应提示。
- “…”按钮有“查看完整购物车”悬停提示及无障碍名称：关闭弹窗后定位平台／本店“我的”的购物车分组。窄屏补充滚动定位。
- 平台／客户通用顶栏、经营后台店铺顶栏及商品详情顶栏使用同一预览。商品详情原有账号、店铺失效时禁用购物车的限制继续保留。
- 预览只读取；结果绑定账号及店铺，切换后关闭并拒绝旧请求结果。最多等待 15 秒。弹窗 ×、背景点击可关闭；Windows 原生 × 也只关闭预览。

### 验证

- 主仓库 Windows Debug 构建通过，0 警告、0 错误；日志 `E:\Codex\artifacts\cart-preview-windows-build.log`。
- 相关 31 项单测通过，日志 `E:\Codex\artifacts\cart-preview-tests.log`。新增 BasketPreviewTests 验证四项只显示三项而合计包含全部、游客不读取、组合两组展开六件再加单品一件、离店后晚到请求取消。
- Windows shjinfo／本机后端：平台顶栏弹出空车预览，点击“…”进入平台我的并选中购物车；经营后台顶栏弹出“山海经信息 · 购物车”，点击“…”进入本店我的并选中本店购物车；本店我的再打开预览，点击 Windows 原生 × 只收起弹窗，客户端及本店上下文保留。
- 真实后端的预览本轮为空车，非空商品及组合计数由上述单测覆盖；未向购物车加入验收数据。未声称完成商品详情入口的单独界面复验或 Android 设备验收。
- 本机截图：`artifacts/cart-layout/header-cart-preview.png`、`header-preview-to-platform-cart.png`、`header-shop-cart-preview.png`、`header-preview-to-shop-cart.png`。本轮没有加购、订单、付款、正式启用或真机安装，华为云 443 继续搁置。
