# 部署现状（living doc）

> 最后更新：2026-11-18 14:05
> 这是**事实快照**，不是任务清单。待办见 `task-card-*.md`。改动部署后请顺手更新本页。

---

## 一、线上入口

网站 ICP 备案审批期间冻结对外发布。表内 HTTP 结果为冻结前验收记录。Android 正式包名已定为 `cn.jieshanghui.app`，本机验收包名为 `cn.jieshanghui.app.updateacceptance`。

| 入口 | 地址 | 后端 | 状态 |
|---|---|---|---|
| 平台站 / 登录 | `https://jieshanghui.cn` | PlatformGateway:8080 → Identity / PlatformAdmin | ✅ 200；`authorize` 302 到登录页 |
| 移动 BFF | `https://m.jieshanghui.cn` | mobile-bff:11632 | ✅ 200，商品接口 101 条 |
| 购物车 gRPC | `https://grpc.jieshanghui.cn` | basket:5221 | ❌ 有解析、无站点（待 cert-grpc 卡 T4） |
| App 下载页 | `https://jieshanghui.cn/download/` | 静态文件 | ❌ 页面已备（`332f967`），未上传（待 app-download 卡） |

链路：`公网 → 云服务器 Nginx(443) → frps(127.0.0.1) → frpc(开发机) → Aspire 进程`

## 二、基础设施

| 项 | 值 |
|---|---|
| 云服务器 | 华为云北京四，`1.94.227.232`，Ubuntu 24.04，Nginx 1.24.0，frps 0.61.1（systemd），宝塔 8888 |
| DNS | **Cloudflare**，NS `doug.ns.cloudflare.com` / `zainab.ns.cloudflare.com`（2026-11-17 迁入） |
| DNS 记录 | `@` / `www` / `m` / `grpc` → `1.94.227.232`，**全部 DNS only（灰云）** |
| 证书 | Let's Encrypt，`jieshanghui.cn`（仅主域）与 `m.jieshanghui.cn` 各一张，**2027-02-15 到期** |
| 续期 | `certbot --nginx` + HTTP-01，`certbot.timer` 每日 07:34 —— **⚠️ 见第四节风险 1** |
| frp 隧道 | 8080 / 11632 / 5221 三条，`proxyBindAddr=127.0.0.1`（不对外暴露） |
| 开发机 | `D:\netmaui\eShop`，.NET 10.0.402，Aspire 编排 Postgres/Redis/RabbitMQ 容器 |

## 三、已完成（按时间倒序）

| 日期 | 事项 | 证据 |
|---|---|---|
| 11-17 | DNS 迁 Cloudflare，四条记录改灰云，补 `grpc` 记录 | 直问 CF 权威四条均为 `1.94.227.232` |
| 11-17 | 生成 Cloudflare API Token（Zone.DNS:Edit，限定该 zone） | `/user/tokens/verify` → `active`，zone 查询成功 |
| 11-18 | 旧 Token 已 Roll 作废（该 Token 曾在会话上下文中出现），新 Token 由用户保管 | 恢复证书卡时先验 `verify` 为 `active` |
| 11-18 | Android 签名钥匙按方案 B 重建完成（用户执行） | 新 keystore 在仓库外，密码由用户保管 |
| 11-18 | closeout T1：`XC0045` 逐个补 `x:DataType` 后从 `NoWarn` 撤除；B5 两处修正 | `f9c558a`；全量 Rebuild 0 错误（架构侧复跑确认） |
| 11-18 | closeout T2：Nginx 网关/移动站点迁到 `conf.d`，`setup-nginx-public-site.sh` 统一管理 | `e25ebe3`；线上 `/gateway/health` 与 `/` 均 200 |
| 11-18 | closeout T3：两个计划任务注册并处于 `Running`，入口指向仓库内脚本 | 任务状态实测；进程回收后可自恢复 |
| 11-18 | closeout T4：旧签名库 `git rm --cached` + 忽略规则 + `android-signing.md` | `32370e2`、`615f6a9`；未改写历史 |
| 11-18 | closeout T5：验收证据落盘约定 `docs/deployment/evidence/` | `8f6f0be` |
| 11-18 | 开发期发布便利化：凭据 DPAPI、版本自动递增、一条命令发版、节流调试开关、按版本清理 | `485649c`；Android 160.2s / Windows 27.6s，Release 对照 1/0 次请求 |
| 11-18 | 仓库清理：忽略 `.codex/`，遗留未提交改动归档（HEAD 缺它们无法构建） | `6adc995`、`679d88f`；`git status` 归零 |
| 11-17 | 修复登录 500：补 Duende 7 的 `LoginUrl` / `LoginReturnUrlParameter` | `d1b6676`、`391964c`；`authorize` → 302 |
| 11-17 | 修复 ClientApp Release 构建（2 处 XamlC 硬错误 + 模板类型标注 + XC0045 暂压） | `1583cf3`，全量 Rebuild 0 错误 |
| 11-17 | 启动入口与开机自启固化进仓库，补 basket 5221 隧道 | `0f6d2ab`、`d4907f7`、`391964c` |
| 11-17 | App 下载页 + 打包脚本 + 首页入口 | `332f967`；本地预览版本信息渲染正常 |
| 11-17 | 移动公网接入 T1–T6（Host 白名单、客户端端点、gRPC 模板、图片路由） | `fc1c86d..2d4f4bb` |

## 四、风险与到期项

1. **证书续期通道已废（最高，当前搁置）**：HTTP-01 依赖 80，而 80 被云厂商按未备案拦截（返回 `403` + `Server: ADM/2.1.1`）。两张证书 **2027-02-15** 到期，期间任何一次续期失败都**不会有告警**，到期即全站 HTTPS 失效。修复卡因华为云侧阻塞暂时搁置（2026-11-18 起，工单处理中），**建议不晚于 2027-01-15 恢复**。
2. **开发机单点**：后端全在本机 Aspire 进程里，断电/断网/休眠 = 全站不可用。守护已就位（两个计划任务 `Running`，进程回收后自恢复），但"单点"本身未解决——上服务器才根治。
3. **22 端口对 `0.0.0.0/0` 开放且 root 密码可登录**：建议只留密钥、或安全组限制来源。
4. **购物车公网不可用**：5221 隧道已通，但 `grpc.jieshanghui.cn` 没有 443 站点，App 加购会失败。
5. **未备案（当前首要阻塞）**：网站 ICP 备案已于 2026-11-18 提交华为云，审批 7–20 个工作日；域名对外被阻断（浏览器访问命中灰色阻断页），**所有对外发布冻结**。App 备案需在 ICP 通过后另行提交（包名必须先定型）。

## 五、待办卡

| 卡 | 覆盖 | 前置 | 状态 |
|---|---|---|---|
| `task-card-cert-grpc.md` | 泛域名证书（DNS-01）、三站点换证书、gRPC 入口 | Token 已就绪 | **⏸ 搁置**：华为云侧阻塞，工单处理中 |
| `task-card-app-download.md` | 打 APK、上传下载页（T0 钥匙已完成） | keystore 密码由用户保管 | 可做（上传依赖服务器） |
| `task-card-closeout.md` | 客户端收尾、站点脚本化、守护注册、旧签名库出库、证据落盘、生产发布演练 | 无 | **T1–T5 已完成**，T6 阻塞（等工单） |
| `task-card-app-selfupdate.md` | App 自我更新（Android + Windows 自查/下载/校验/安装） | 签名钥匙（已完成） | 已实现并验收，生产未演练 |
| `task-card-app-selfupdate-followup.md` | Windows 端验收、12 条证据、仓库卫生复核 | 自更新实现 | 已完成（b02ad57） |
| `task-card-dev-update-loop.md` | 开发期发布更新的便利化（凭据保管、自动递增、一条命令、清理） | 自更新已验收 | **已完成**（T6 未实现，等工单） |
| `task-card-filing-waiting.md` | 包名定型、隐私政策页、App 备案素材、备案期间冻结与恢复顺序 | 网站 ICP 备案已提交 | 新旧正式包共存和验收包 100 → 101 已通过真机验收。高德旧包绑定已移除，新包的发布与调试 SHA1 和原 Key 均保留，正式包重启后底图复验通过。服务器到期日已核对，备案主体差异待确认办理方式，隐私政策内审稿待补齐。见 [备案材料](app-filing.md) |

## 六、常用命令（本机）

```powershell
.\deploy\health-check.cmd     # 11 项自检
.\deploy\start-platform.cmd   # 启动编排（Release，日志 artifacts\logs）
.\deploy\publish-app.ps1 -Version x.y.z   # 打 Android 包（需签名环境变量）
```

## 七、历史任务卡（已完成，仅存档）

`task-card-deploy.md`（平台侧配置固化）、`task-card-mobile.md`（手机公网接入 T1–T6）。
