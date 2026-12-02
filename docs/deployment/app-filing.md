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
| 主体名称 | 街商汇信息技术（威海）有限公司 | 营业执照为公司。用户确认域名实名和网站 ICP 主体均为张桃山（个人）。公司与个人主体不一致。提交 App 备案前，先向华为云备案支持确认此组合下的主体和域名办理要求。 |

验收包名为 `cn.jieshanghui.app.updateacceptance`，只用于本机 USB 联调。Android 将旧包和新包视为独立应用。验收确认完毕后，可按需卸载旧正式包 `com.companyname.eshop` 及旧验收包 `com.companyname.eshop.updateacceptance`，再使用新包。旧包的本地数据不会迁移，卸载前请保留所需数据。高德绑定已在新正式包通过真机验收后清理，复验结果见下文。

隐私政策页面已生成内审稿。发布前须补齐 [政策源稿](../隐私政策.md) 中的生效和更新日期、主体联系渠道、账户注销路径及其他待确认条款，核对实际功能和 SDK，重新导出网页并移除内审提示。该页面无需登录。上线后从 App 内打开并检查公网访问。

## 接入冻结核对

2026-11-18 通过 Google Public DNS 的 JSON 查询接口复核 A 记录，与部署台账一致：

| 主机 | A 记录 |
|---|---|
| `jieshanghui.cn` | `1.94.227.232` |
| `www.jieshanghui.cn` | `1.94.227.232` |
| `m.jieshanghui.cn` | `1.94.227.232` |
| `grpc.jieshanghui.cn` | `1.94.227.232` |

服务器为华为云北京四 `hcss-ecs-59a4`。用户核对控制台后确认到期日为 **2027-11-17**，截至 2026-11-18 剩余时间超过三个月。审批期间仅做只读核对和回环验收。

## 本机 APK 核验

正式签名包生成于 `dist/filing-android-release/clientapp-1.0.0.apk`。新旧正式 APK 的 `aapt dump badging` 摘录：

~~~text
package: name='com.companyname.eshop' versionCode='100' versionName='1.0.0'
package: name='cn.jieshanghui.app' versionCode='100' versionName='1.0.0'
~~~

## Android 本地验收

新验收基线的 `aapt dump badging` 摘录：

~~~text
package: name='cn.jieshanghui.app.updateacceptance' versionCode='100' versionName='1.0.0'
package: name='cn.jieshanghui.app.updateacceptance' versionCode='101' versionName='1.0.1'
~~~

本地 HTTPS 只在 `127.0.0.1:18443` 监听，通过 USB 转发。用 `dev-update.ps1` 生成新验收基线的发布耗时为 159.8 秒。设备拦截了首次 USB 直装，用户随后从手机「下载」目录安装验收版 100。ADB 已确认手机同时安装新正式包 1.0.0 与新验收包 1.0.0。随后用户安装旧正式包，ADB 确认两个正式包在同一台手机共存：

| 正式包 | 版本 | Android 包管理器记录的最后更新时间（北京时间） |
|---|---|---|
| 旧包 `com.companyname.eshop` | 1.0.0（versionCode 100） | 2026-11-18 19:08:08 |
| 新包 `cn.jieshanghui.app` | 1.0.0（versionCode 100） | 2026-11-18 18:48:59 |

2026-11-18，用户在高德开放平台从原 Android Key 移除旧包名 `com.companyname.eshop` 的绑定，保留新包名 `cn.jieshanghui.app` 的发布版和调试版 SHA1，Key 字符串保持不变。用户重启新正式包后确认高德底图正常，复验通过。

本机已发布同包名的 101，构建和生成清单实耗 153.7 秒。通过本地证书验证了 101 清单和 APK 的区间读取。真机 100 已读到 101 清单，服务端记录 APK 下载 HTTP 200、95,537,762 字节、33.6 秒。手机缓存中的 APK SHA-256 与清单一致。初次核对时手机仍为 100，验收包没有未知应用安装授权记录。用户授予该应用的安装权限并确认系统安装后，Android 包管理器记录 **2026-11-18 18:58:48（北京时间）** 已安装 **1.0.1（versionCode 101）**。冷启动后，101 读取到同版本清单，更新提示未再出现。上述耗时为发布耗时。新正式包、新验收基线及旧验收 106 的签名证书一致。用于共存对照的旧正式包为归档 APK，签名证书与当前正式包不同。客户端单测 450 项全部通过。

## 放行后按此顺序恢复

1. 按备案回执在站点页脚展示网站 ICP 备案号，同时上线经确认的 `/privacy/`，检查无需登录即可访问。
2. 发布 `/download/`。先上传安装包和下载页，验证文件可访问，再上传版本清单。
3. 按 [证书与 gRPC 任务卡](task-card-cert-grpc.md) 完成泛域名证书的 DNS-01 签发及站点证书配置。
4. 按同一任务卡恢复 gRPC 站点。
5. 按 [部署收尾任务卡](task-card-closeout.md) T6 演练生产发布和回滚。
6. 核对备案主体、正式包和公网隐私政策链接后，提交 Android App 备案。
7. 验收平台站、移动 BFF、gRPC、下载页和客户端自更新。

以上为恢复计划。当前仅执行本机准备。
