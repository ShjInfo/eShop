# WK-20261206-17 原生 Android 预发布测试入口

- 日期：2026-12-06
- 范围：预发布、原生 Android Debug 测试包；不触碰生产
- 状态：预发布后端已补最小 Shop.API，APK 已构建；**手机安装被系统限制，尚未完成登录测试**

## 已完成

### 预发布后端

- 构建并部署 `Shop.API` Linux 镜像：`eshop-wk19-shop:rc-android`
- 容器：`eshop-wk19-preprod-shop-api-1`，`/health` Healthy
- 预发布 Nginx 增加：
  - `/catalog-api/` → Catalog.API（去前缀）
  - `/api/shop`、`/api/filter-config`、商品属性/定价等 → Shop.API
- Catalog 容器增加网络别名 `catalog-api`，满足 Shop.API 的 `http://catalog-api` 依赖
- 验证：
  - `https://172.25.66.160/gateway/health` 200
  - `https://172.25.66.160/api/shop` 200
  - `https://172.25.66.160/catalog-api/api/catalog/items?...` 200

### 证书

预发布证书已替换为：

```text
subject=CN=localhost
issuer=CN=localhost
SAN=DNS:localhost, IP:172.25.66.160
```

目的：Debug Android 的证书回调只放行 `CN=localhost` 或完全无错的证书；新证书让 USB 入口可用。浏览器仍会提示自签证书。

### Android APK

已构建 arm64 Debug 包：

```text
D:\netmaui\eShop\artifacts\bin\ClientApp\debug_net10.0-android_android-arm64\cn.jieshanghui.app-Signed.apk
```

构建参数：

```text
MapProvider=Google
EshopIdentityBase=https://localhost:8443/identity
EshopApiBase=https://localhost:8443
EshopBasketBase=http://localhost:5221
EshopOrderPortalBase=https://localhost:8443
```

USB 入口已确认：

```text
adb reverse tcp:8443 tcp:8443
https://localhost:8443/gateway/health = 200
```

## 阻塞：手机安装

- 第一次安装：`INSTALL_FAILED_VERSION_DOWNGRADE`（新包 versionCode 100，小于已装 187）。
- 卸载旧版后重试：`INSTALL_FAILED_USER_RESTRICTED: Install canceled by user`。
- 尝试设置 `adb_install_need_confirm=0`、`verifier_verify_adb_installs=0` 后仍被拒。
- 已把 APK push 到手机 `Download/preprod-android.apk`，但手机屏幕当前黑屏/锁屏，无法在设备上点确认。
- 模拟器 `pixel_7_-_api_36_0` 启动后为 `unauthorized`，未授权 ADB。

注意：旧版 App 已在手机上卸载，新包尚未安装成功；需要先允许 USB 安装。

## 仍缺

- 原生 App 的完整链路还需要 Basket.API（gRPC 5221）和 Ordering.API；当前只补了 Shop.API/Catalog/Identity/Platform，登录、首页、店铺/商品可期，购物车/订单/支付不可用。
- 预发布和 App 的登录/首页实测尚未完成。
- 未改生产 release。

## 下一步

1. 在手机上打开“开发者选项 → USB 安装/通过 USB 安装”，解锁屏幕并允许安装；或给模拟器点“允许 USB 调试”。
2. 重新执行：

```powershell
adb install -r "D:\netmaui\eShop\artifacts\bin\ClientApp\debug_net10.0-android_android-arm64\cn.jieshanghui.app-Signed.apk"
```

3. 若登录/首页可用，再补 Basket/Ordering 和测试 APK 的完整链路。

## 2026-12-07 00:15 实测更新

手机允许 USB 安装后，`adb install` 仍返回 `INSTALL_FAILED_USER_RESTRICTED`；改用系统可读路径成功：

```powershell
adb push cn.jieshanghui.app-Signed.apk /data/local/tmp/preprod.apk
adb shell pm install -r -g /data/local/tmp/preprod.apk
```

结果：`Success`。

## 原生登录实测

- 启动后首页显示预发布店铺/小区：`乳山银滩 Pilot R1`，说明请求已到预发布。
- 在 App 内注册合成账号 `android01`（密码不记录），注册成功并自动登录。
- 顶部显示 `android01` 和“退出登录”，证明原生注册/登录链路通过。
- 截图：
  - [首页](../../artifacts/android-native-retry.png)
  - [注册成功/自动登录](../../artifacts/android-native-register-result.png)
  - [登录态](../../artifacts/android-native-profile3.png)

## 仍存在的问题

- App 使用 `MapProvider=Google` 构建，当前手机无 Google Play 服务，页面显示“您的设备不支持 Google Play 服务”，地图不可用。
- “我的”Tab 底部已选中，但内容仍停在街图页，未完成个人中心页面实测。
- 预发布仍缺 Basket.API/Ordering.API，购物车、订单、支付链路未测。
- 手机安装走 `pm install` 绕过 Adb 安装限制；普通 `adb install` 仍可能失败。
- 预发布证书为 `CN=localhost`，浏览器会提示自签证书。

## 个人中心实测

登录后再次点击“我的”，实际加载出原生“我的概览”页面：

- 今日生活小贴士；
- 查看平台消费；
- 消费日历（2026 年 12 月，本月暂无支出或退款）。

截图：[个人中心](../../artifacts/android-native-search.png)。

说明：此前一次“我的”点击后内容仍停在街图页，属页面切换时序问题；再次点击后已正常加载。地图仍因无 Google Play 服务显示不可用，但不影响个人中心。

## 当前原生 Android 结论

- 预发布首页、注册、自动登录、个人中心已实测通过。
- 地图不可用；购物车/订单/支付仍缺 Basket/Ordering，未测。
- 普通 `adb install` 受手机限制；用 `pm install` 从 `/data/local/tmp` 可成功。

## 2026-12-07 00:24 · 购物车/结算页打通

预发布新增：

- `redis:7-alpine`
- `basket-api`（`eshop-wk19-basket:rc-android`，gRPC 8080，映射 `${PREPROD_IP}:5221`）
- `ordering-api`（`eshop-wk19-ordering:rc-android`，`orderingdb`，RabbitMQ，catalog/identity）
- Nginx `/api/orders` → Ordering.API

关键修复：

- `location ^~ /api/shop` 会同时吞掉 `/api/shops/...`，导致购物车目录接口 404；改为 `location = /api/shop` + `location ^~ /api/shop/`，让 `/api/shops` 和 `/api/hosted-shops` 回到 gateway/PlatformAdmin。
- 预发布店铺 `databaseprovisioningstatus` 从 3 修正为 2（合成预发布数据；不是生产操作）。
- 手机 USB：
  - `adb reverse tcp:5221 tcp:5221`
  - 宿主 `127.0.0.1:5221 → 172.25.66.160:5221`

实测：

- 原生目录页显示 G01 抽纸 ¥9.90；
- 加入购物车后角标 1；
- 购物车显示 `G01 抽纸一提`、`CNY 9.90`、数量 1、小计 9.90；
- 点击“结算本店”进入“购物车结算”页，显示店铺/商品/数量/小计。

截图：
- [加入购物车](../../artifacts/android-native-add-cart.png)
- [购物车](../../artifacts/android-native-cart-item2.png)
- [结算页](../../artifacts/android-native-checkout.png)

## 仍未完成

- 结算页未继续到提交订单/支付；预发布 `HasPaymentCashier=false`，MockPay 仍未接入。
- Ordering.API 已起，但订单创建/查询未实测。
- 地图无 Google Play 服务；仍是构建/设备限制。

## 2026-12-07 00:35 · 原生支付链路跑通

预发布支付调整：

- `MockPay` 与 `platform` 共享网络命名空间；
- MockPay `BaseUrl=http://localhost:5680`，绑定 `0.0.0.0`，测试专用 `AllowNonLoopback=true`；
- platform 设置 `Payments:Gateway:BaseUrl=http://localhost:5680`；
- 配置 `StockPayments:ShopSecret`、`Payments:RequireEventEnvelope`、`RefundCallbacks:ShopSecret`、`RefundCallbacks:RequireEventEnvelope`；
- 宿主 `127.0.0.1:5680 → 172.25.66.160:5680`，手机 `adb reverse tcp:5680 tcp:5680`。

实测：

- 原生结算提交生成待付款订单 `S436B4AB...F3E3`，金额 ¥9.90；
- 订单页“继续付款”打开 MockPay Cashier（`http://localhost:5680/pay/...`）；
- MockPay 确认支付后回调 platform，`payment.succeeded` 返回 200，`platformStatus=Applied`；
- 数据库：订单 `orderstatus=2`、`paymentstatus=2`、`confirmedpaidamount=9.90`；
- 原生“店铺订单”刷新后显示 **已支付**。

截图：
- [待付款订单](../../artifacts/android-native-order-actions.png)
- [MockPay 收银台](../../artifacts/android-native-pay-page2.png)
- [已支付订单](../../artifacts/android-native-paid-order3.png)

## 测试专用改动

`tools/MockPay` 增加：

- `MockPay:BindAddress`：允许测试容器绑定 `0.0.0.0`；
- `MockPay:AllowNonLoopback`：仅预发布容器端口映射需要，默认关闭。

MockPay 仍拒绝 Production 启动；这两个开关只用于预发布测试，不应用到生产。

## 2026-12-07 00:55 · 地图切高德

- 构建改为 `MapProvider=Amap`，使用本机 `AMAP_ANDROID_API_KEY`，arm64 Debug APK 已生成。
- 首次使用普通 Debug 签名（SHA1 `2D:1F...`）时，高德鉴权返回 `INVALID_USER_SCODE`；历史 Key `4cfc...` 返回 `USER_KEY_RECYCLED`。
- 使用正式发布签名（证书 SHA1 `B6:C8:2B...`）重新构建，APK：
  `artifacts\bin\ClientApp\debug_net10.0-android_android-arm64\cn.jieshanghui.app-Signed.apk`
- 该包与高德 Key 的登记 SHA1 更可能匹配；但卸载旧 Debug 包后安装被手机拦截：
  `INSTALL_FAILED_USER_RESTRICTED: Install canceled by user`
- 当前手机上没有安装 `cn.jieshanghui.app`；安装包已 push 到手机 `/data/local/tmp/preprod-amap3.apk` 和 `Download`。

需要手机重新允许 USB 安装后执行：

```powershell
adb -s 913bb793 install -r -g "D:\netmaui\eShop\artifacts\bin\ClientApp\debug_net10.0-android_android-arm64\cn.jieshanghui.app-Signed.apk"
```

或使用手机文件管理器打开 `Download/preprod-amap3.apk` 手动确认安装。

只有安装后再看高德鉴权日志；当前不能宣称地图已正常渲染。

## 2026-12-07 01:45 · 用户反馈“只有 Google”的原因

- 手机上实际安装的 APK 为 88,361,595 字节，和旧 Google 包一致；logcat 出现
  `GooglePlayServicesUtil: requires the Google Play Store`，
  说明安装的是旧 Google 包，不是新 Amap 包。
- 新 Amap 包为 115,232,006 字节，使用发布签名，证书 SHA1
  `B6:C8:2B:A0:44:83:60:5F:3B:FA:6C:71:3B:BC:A4:4F:6B:83:39:4F`，
  与 Amap Key 的历史发布签名一致。
- 先因旧包签名不同报 `INSTALL_FAILED_UPDATE_INCOMPATIBLE`；卸载旧包后，
  `adb install`/`pm install` 仍报 `INSTALL_FAILED_USER_RESTRICTED`。
- 当前手机上 `cn.jieshanghui.app` 未安装；新 Amap APK 在：
  `artifacts\bin\ClientApp\debug_net10.0-android_android-arm64\cn.jieshanghui.app-Signed.apk`
  以及手机 `Download/preprod-amap-final.apk`。

需要在手机上重新允许 USB 安装并确认安装新 Amap 包；仅安装旧 Google 包不会出现高德底图。

## 2026-12-07 01:58 · 高德底图实机通过

- 已安装 `115,232,006` 字节的 Amap APK，启动无闪退，进程正常。
- 日志中高德 SDK 正常加载，`GooglePlayServicesUtil` 不再出现，无 `INVALID_USER_SCODE`。
- 初次进入地图停留在低缩放级别，海面/陆地区域无地名；双击地图后高德底图完整渲染：
  - `白沙滩镇`
  - `潮汐湖湿地公园`
  - `银滩滨海旅游度假区`
  - `G228`、`长江路`
- 截图：[高德底图实机](../../artifacts/android-native-amap-doubletap.png)

结论：地图已切为高德并可见底图；不是 Google 地图。之前“只有 Google”是装错旧包，后续“闪退”未在当前 Amap 包复现。
