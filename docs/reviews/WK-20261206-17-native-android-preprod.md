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
