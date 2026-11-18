# 任务卡：收尾三件（客户端技术债、站点脚本化、守护注册）

> 交给编程工具执行。本卡自包含，不需要额外上下文。
> 仓库：`D:\netmaui\eShop`　服务器：`root@1.94.227.232`（已配公钥）
> 基线分支：`fix/clientapp-release-build`
> 含 2026-11-18 追加条款 T4–T6（旧签名库出库、验收证据落盘、生产发布演练）。
> 现状快照见 `docs/deployment/status.md`；证书与 gRPC 见 `task-card-cert-grpc.md`；
> App 下载页见 `task-card-app-download.md`。**本卡不重复那两张的事。**

---

## 1. 背景

公网部署的主体已经跑通（平台站、登录、移动 BFF 均 200/302），剩下三处收尾，
彼此独立，可以并行：

- 客户端 Release 现在靠 `NoWarn;XC0045` 压着才能过，属于发版前的技术债；
- Nginx 站点是手工配置，`deploy/setup-*.sh` 检测到非托管站点会拒绝执行；
- 开发机的 AppHost 与 frpc 仍是"手工起的进程"，被回收过一次（中断 25 分钟）。

---

## 2. 目标

1. `XC0045` 从 `NoWarn` 撤掉，Release 全量构建仍 0 错误；B5 两处修掉。
2. 三个站点统一由 `conf.d/eshop-*.conf` 管理，`deploy/setup-*.sh` 幂等可重跑。
3. `eShop-AppHost` / `eShopFrpc` 两个计划任务注册到位，重启开发机后 5 分钟内自恢复。
4. （追加）旧签名库出库，仓库里不再跟踪任何 keystore。
5. （追加）验收证据有落盘约定，原始文件可追溯。
6. （追加）生产地址完成一次真实更新演练——**阻塞中**，等华为云工单。

---

## 3. 约束与禁忌

- 不改业务逻辑，不动 `map-mall/` 静态页。
- 服务器改动前备份：`cp -a /etc/nginx /root/nginx-backup-$(date +%F-%H%M)`。
- 不重启整机，只用 `nginx -t && nginx -s reload`。
- 一个任务一个 commit，提交信息中文，附**实际命令输出**。
- 不要动 `artifacts/`、`bin/`、`obj/`；不要用 `NoWarn` 把 `XC0045` 再藏回去。

---

## 4. 任务清单

### T1　客户端技术债（原 T5）

**1) 空串不回退**：`src/ClientApp/Services/Settings/LocalBackendEndpoints.cs`
的 `ReadBuildEndpoint` 用 `??` 只挡 null，构建属性为空串时不会回退。
改为 `string.IsNullOrWhiteSpace` 判断后再回退。

**2) 网关照收移动域名**：`src/eShop.AppHost/AppHost.cs` 的 `gatewayHosts`
里有 `MobileBff:PublicHost` 的注入。移动流量走 BFF，平台网关不该接受移动域名——
删掉这段注入（删代码，不要只注释）。注意该文件还有别的未提交改动，只改这一处。

**3) XC0045 消账**：把 7 个文件里 37 条 `XC0045` 对应的模板绑定逐个补 `x:DataType`，
推荐写在绑定里：

```xml
Command="{Binding DetailsCommand,
                  Source={RelativeSource AncestorType={x:Type vm:ShopWorkspaceViewModel}},
                  x:DataType=vm:ShopWorkspaceViewModel}"
```

改完从 `src/ClientApp/ClientApp.csproj` 的 `NoWarn` 里**删掉 `XC0045`**。

**验收（硬指标，缺一不可）**：

```powershell
dotnet build src\ClientApp\ClientApp.csproj -c Release -f net10.0-windows10.0.19041.0 -t:Rebuild
# 期望 0 错误；且 csproj 的 NoWarn 里没有 XC0045
```

> 陷阱：**增量构建会跳过 XamlC 给出假通过**，判断前必须 `-t:Rebuild`。

### T2　Nginx 站点脚本化（原 T4）

现状：`/etc/nginx/sites-enabled/{gateway,mobile}` 是手工配置，
`deploy/setup-mobile.sh` 检测到"非托管站点"会拒绝执行。

1. 备份后把两个站点迁到 `/etc/nginx/conf.d/eshop-gateway-public.conf`、`eshop-mobile-public.conf`，
   删除 `sites-enabled` 里的同名软链；
2. 脚本改为：目标文件是脚本生成的就跳过，是人工配置的就**提示迁移并退出**（不要静默覆盖）；
3. 脚本执行前自动备份到 `/root/nginx-backup-<时间戳>`；
4. 命名与 `task-card-cert-grpc.md` 里新建的 `eshop-grpc-public.conf` 保持一致。

**验收**：连跑两次 `bash deploy/setup-cloud.sh && bash deploy/setup-mobile.sh`，
第二次零改动（`nginx -T` 前后 diff 为空），服务不中断。

> **不要等 cert-grpc 卡**（那张卡因华为云工单已搁置）：本次只迁 `gateway` / `mobile` 两个站点，
> 按同一命名约定为将来的 `conf.d/eshop-grpc-public.conf` 预留位置与 include 方式即可。

### T3　守护注册（原 T6）

脚本已入库（`deploy/start-platform.ps1`、`deploy/install-autostart.ps1`、`deploy/frpc-loop.cmd`），
本项只做执行与验证。

1. 管理员终端：
   ```powershell
   cd D:\netmaui\eShop
   powershell -NoProfile -ExecutionPolicy Bypass -File .\deploy\install-autostart.ps1
   ```
2. 按脚本输出停掉旧实例，用 `.\deploy\start-platform.cmd` 重新拉起；
3. **重启开发机**，等 5 分钟。

**验收**：`.\deploy\health-check.cmd` 全绿，重点两条——
`eShop-AppHost` 的入口文件是 `deploy\start-platform.ps1`（不是 `C:\Windows\Temp\*.cmd`）、
两个任务状态为 `Running`。

---

### T4　旧签名库出库（追加条款，2026-11-18）

`git ls-files -- '*.keystore' '*.jks'` 仍命中 `eshop-release.keystore`——那是**重建前的旧钥匙**，
按 `task-card-app-download.md` T0 的决策已作废，但文件还在仓库里被跟踪。

1. `git rm --cached eshop-release.keystore`（保留工作区文件，本地确认备份后再删）；
2. `.gitignore` 追加 `*.keystore`、`*.jks`；
3. 新建 `docs/deployment/android-signing.md` 记一笔：旧库已作废、新库在仓库外、别名与 SHA-256 指纹
   （**不记密码**）；
4. **不要**改写 git 历史。旧钥匙已作废，历史残留不构成"能签出可升级的包"的风险，
   但必须在文档里说清楚，避免后来者以为它还能用。

**验收**：`git ls-files '*.keystore' '*.jks'` 为空；`git status` 干净；`android-signing.md` 有说明。

### T5　验收证据落盘约定（追加条款）

自更新那次验收的 12 条输出只以**摘录**进了 `app-self-update.md`；原始 `apply.log` 与安装目录在验收后
已被清理，**无法二次复核**（评审时已确认磁盘上不存在）。

1. 新增 `docs/deployment/evidence/README.md`，约定命名 `<日期>-<任务>/`，每次验收把原始文件
   （`apply.log`、`dumpsys` 输出、`aapt` 输出、截图）**复制**进来；
2. 在 `app-self-update.md` 的验收记录开头补一句「原始文件位置 / 或已清理」；
3. 本次已完成的验收只标注"原始文件已清理，仅存文档摘录"，**不要补造**证据。

**验收**：`evidence/README.md` 存在且写清保留策略；下次验收按此执行。

### T6　生产发布演练（追加条款，**阻塞中**）

自更新与下载页至今只用 `localhost` 测试目录 + 独立包名跑过，真实链路一次没走：

`publish-app.ps1 -Platform both` → 上传到服务器 `download/` → 生产清单 → **装过正式包的老版本**自查更新。

- **依赖**：华为云工单结束、服务器可达（见 `task-card-cert-grpc.md` 的搁置说明）；
- 演练内容：Android 正式包 100→101 一次、Windows 正式包一次，两者都要落在生产 URL 上；
- 验收：从**生产地址**完成一次更新，`dumpsys`/`FileVersion` 与清单一致；
- 工单结束前不要开始；完成前，自更新保持"实现完成、生产未演练"的状态。

---

## 5. 验收总表

| # | 检查 | 期望 |
|---|---|---|
| 1 | Release `-t:Rebuild` | 0 错误 |
| 2 | `ClientApp.csproj` 的 `NoWarn` | 不含 `XC0045` |
| 3 | `LocalBackendEndpoints` | 空串能回退到默认端点 |
| 4 | `AppHost.gatewayHosts` | 不含移动域名 |
| 5 | 两次 setup 脚本 | 第二次零改动 |
| 6 | 重启后 `health-check` | 11 项全绿 |
| 7 | 两个计划任务 | `Running`，入口指向仓库内脚本 |
| 8 | `git ls-files '*.keystore' '*.jks'` | 为空（旧库已出库） |
| 9 | `docs/deployment/evidence/README.md` | 存在，命名与保留策略写清 |
| 10 | 生产地址完成一次更新 | Android 与 Windows 各一次，版本与清单一致 |

---

## 6. 已知坑

| 现象 | 原因 | 处理 |
|---|---|---|
| Release "构建成功"但改动没生效 | 增量构建跳过 XamlC | 一律 `-t:Rebuild` |
| 站点迁移后 502 | `sites-enabled` 旧软链还在，两个块同时生效 | 迁移时先删软链再 `nginx -t` |
| 脚本第二次执行报错 | 脚本不是幂等的（写文件前没判存在） | 按 T2 第 2 点改造 |
| 计划任务一次都没起来 | 入口仍是 `C:\Windows\Temp\*.cmd`（会被清理） | 重新注册，核对 `Actions.Arguments` |
| `health-check` 报"入口文件存在 FAIL" | 任务指向了不存在的路径 | 同上 |
| 重启后 8080 起来但 BFF 没起 | Aspire 依赖 Docker；Docker Desktop 未启动 | 先确认 Docker 在跑 |

---

## 7. 涉及文件

```
src/ClientApp/Services/Settings/LocalBackendEndpoints.cs   # T1-1
src/eShop.AppHost/AppHost.cs                               # T1-2（只改 gatewayHosts）
src/ClientApp/Views/*.xaml                                 # T1-3（7 个文件、37 条）
src/ClientApp/ClientApp.csproj                             # T1-3 撤 NoWarn
docs/deployment/scripts/setup-cloud.sh                     # T2
docs/deployment/scripts/setup-mobile.sh                    # T2
deploy/install-autostart.ps1                               # T3（执行）
.gitignore                                                 # T4（*.keystore / *.jks）
docs/deployment/android-signing.md                         # T4 新增（旧库作废说明 + 指纹）
docs/deployment/evidence/README.md                         # T5 新增（证据落盘约定）
服务器：/etc/nginx/conf.d/eshop-{gateway,mobile}-public.conf
```

---

## 8. 交付

1. 按 T1–T6 分 commit；T2/T3 的服务器与机器操作、T6 的演练过程记进 PR 描述。
2. PR 描述附第 5 节 10 条的**实际输出**。
3. 回滚：Nginx 从 `/root/nginx-backup-*` 还原；计划任务 `install-autostart.ps1 -Unregister`。

---

## 9. 不要做

- 不要用 `NoWarn` 把 `XC0045` 再藏回去。
- 不要在 T2 里顺手改站点内容或反向代理参数。
- 不要把 `install-autostart.ps1` 改成"每分钟重复触发 + 已在运行不重启"之外的第二套守护方案。
- 不要动 `map-mall/` 与证书相关配置（属另外两张卡）。
