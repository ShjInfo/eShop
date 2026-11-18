# 街商汇 Android App 备案材料

网站 ICP 备案已提交华为云。审批期间冻结对外发布，保留服务器、公网 IP 和 DNS 指向。App 备案材料先在本机准备，待站点及隐私政策可以正常从公网访问后再提交。

## 表单字段

| 字段 | 填写值 | 核对来源 |
|---|---|---|
| App 名称 | 街商汇 | `ClientApp.csproj` 的 `ApplicationTitle` |
| Android 包名 | `cn.jieshanghui.app` | 2026-11-18 确认的唯一正式包名 |
| 版本 | `1.0.0`（versionCode `100`） | 本次拟提交的正式签名 APK |
| 功能描述 | 街商汇是一款本地生活电商应用。用户可以查看附近店铺，浏览商品并下单，按订单信息到店自提。 | Android 客户端地图、目录和订单功能 |
| 业务域名 | `jieshanghui.cn`、`m.jieshanghui.cn`、`grpc.jieshanghui.cn` | 平台站及登录、商品与订单网关、购物车 gRPC |
| 隐私政策 | `https://jieshanghui.cn/privacy/` | [静态内审稿](../../map-mall/privacy/index.html)，应用内「设置 → 关于 → 隐私政策」 |
| 图标 | 512 × 512 PNG | [备案图标](app-filing-icon.png)，由正式品牌图标源文件生成 |
| 主体名称 | 兴城市山海经信息技术有限公司 | 客户端与站点显示名称。提交前用营业执照、域名实名及网站 ICP 回执核对主体全称及证件信息。 |

验收包名为 `cn.jieshanghui.app.updateacceptance`，只用于本机 USB 联调。Android 将旧包和新包视为独立应用。验收确认完毕后，可按需卸载旧正式包 `com.companyname.eshop` 及旧验收包 `com.companyname.eshop.updateacceptance`，再使用新包。旧包的本地数据不会迁移，卸载前请保留所需数据。原高德 Key 的旧包登记先保留，正式新包地图通过真机验收后再安排清理。

隐私政策页面已生成内审稿。发布前须补齐 [政策源稿](../隐私政策.md) 中的生效和更新日期、主体联系渠道、账户注销路径及其他待确认条款，核对实际功能和 SDK，重新导出网页并移除内审提示。该页面无需登录。上线后从 App 内打开并检查公网访问。

## 接入冻结核对

2026-11-18 通过 Google Public DNS 的 JSON 查询接口复核 A 记录，与部署台账一致：

| 主机 | A 记录 |
|---|---|
| `jieshanghui.cn` | `1.94.227.232` |
| `www.jieshanghui.cn` | `1.94.227.232` |
| `m.jieshanghui.cn` | `1.94.227.232` |
| `grpc.jieshanghui.cn` | `1.94.227.232` |

服务器为华为云北京四 `hcss-ecs-59a4`。须在控制台核对实际到期日与剩余时长是否至少三个月。审批期间仅做只读核对和回环验收。

## 本机 APK 核验

正式签名包生成于 `dist/filing-android-release/clientapp-1.0.0.apk`。新旧正式 APK 的 `aapt dump badging` 摘录：

~~~text
package: name='com.companyname.eshop' versionCode='100' versionName='1.0.0'
package: name='cn.jieshanghui.app' versionCode='100' versionName='1.0.0'
~~~

## 放行后按此顺序恢复

1. 按备案回执在站点页脚展示网站 ICP 备案号，同时上线经确认的 `/privacy/`，检查无需登录即可访问。
2. 发布 `/download/`。先上传安装包和下载页，验证文件可访问，再上传版本清单。
3. 按 [证书与 gRPC 任务卡](task-card-cert-grpc.md) 完成泛域名证书的 DNS-01 签发及站点证书配置。
4. 按同一任务卡恢复 gRPC 站点。
5. 按 [部署收尾任务卡](task-card-closeout.md) T6 演练生产发布和回滚。
6. 核对备案主体、正式包和公网隐私政策链接后，提交 Android App 备案。
7. 验收平台站、移动 BFF、gRPC、下载页和客户端自更新。

以上为恢复计划。当前仅执行本机准备。
