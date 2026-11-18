# P1-B6a-地图Key验收 评审

- **结论：通过。Android 与 Windows 都跑在真实高德底图上**
- HEAD：`c7be7c7`（验收未改业务代码）
- 评审时间：2026-11-16

---

## 一、Android

| 项 | 结果 |
|---|---|
| APK | 包名 `com.companyname.eshop`，ABI `arm64-v8a`，签名 SHA-1 `2d1f...8f2b` |
| Key 注入 | 清单值与配置匹配（仅记录布尔） |
| 安装 | 覆盖安装成功（增量被拒后 ADB 流式成功） |
| 底图 | ✅ 真实高德底图，不白屏 |
| 气泡 | ✅ 带箭头，拖动/缩放跟随 |
| 右窗 | ✅ 只主图 + 名称；收起保留气泡；空白关两层 |
| 商品 | ✅「旅行背包」进 CATALOG，`productId=1` 200 |
| 鉴权 | ✅ logcat 无 Key/域名/安全码/签名错误 |

## 二、PlatformAdmin / Windows

| 项 | 结果 |
|---|---|
| 构建 | 当前源码重建，Development + 隔离 PostgreSQL，`127.0.0.1:56731` |
| `/map-config` | ✅ 直连与网关 `56730` 均 200，`key`/`securityJsCode` 非空（32/32），`no-store` |
| Windows 地图 | ✅ WebView2 加载**真实高德 JS 底图**，未触发“待开通”回退 |
| Pin/气泡 | ✅ 店铺 Pin、带箭头 HTML 气泡 |
| 右窗 | ✅ 六项只主图 + 名称；收起/空白行为一致 |
| 商品 | ✅「旅行背包」进 CATALOG，`shopId=21`、`productId=1` 200 |
| 脱敏 | ✅ 证据中未发现 Key/安全码原值 |

Windows 截图可见西湖、龙翔桥、杭州站等真实底图要素，不是列表回退。

## 三、构建

- PlatformAdmin.API：0 错误 0 警告；
- Windows ClientApp：0 错误 0 警告；
- Android ARM64：0 错误，3 条既有 XA4301 重复 JNI 库警告（0 警告未达到，属既有）。

## 四、说明

- Windows 的店铺/商品来自隔离夹具，**地图与 Key 是真实高德**；
- 验收域名是 `127.0.0.1:56730`，说明该 Key 的白名单接受本地域名；上线时要换成正式网关域名；
- 新 PlatformAdmin 实例保留运行（56731），网关 56730；
- 未提交密钥、未 push。

## 五、结论

**B6a 地图部分完成**：Android 气泡 + Windows 真实高德地图 + 右窗 + Catalog 跳转全部通过。

可以关 B6a；下一步 B6b（Catalog 店铺模式：只本店、标头换店、返回平台、商品焦点）。
