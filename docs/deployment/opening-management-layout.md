# 开店与期初管理布局验收

2026-11-24，主仓库 `D:\netmaui\eShop`，Windows Debug、本机后端、shjinfo。

- 页面采用状态卡、办理场景选项和内容面板。四个场景等宽，选中项以细边框和浅色背景强调；选项与内容放在同一面板。
- 分区标题使用 14 号字，说明使用 13 号，脚注 12 号；不再使用多处 18 号粗体标题。通用帮助挂载到经营工具栏。
- 日常核对入口采用两列等宽按钮；首次开店和备份恢复保留明确的办理入口。
- 重开／迁移／交接流程默认折叠，申请结果及复制入口生成后显示；修改原因或日期后同步收起旧预览。后端权限、维护模式和期初启用条件未修改。
- 场景选项按可用宽度分为四列、两列或一列；本轮实际完成 Windows 普通窗口和最大化窗口检查，未声称 Android 或窄屏触屏验收。
- 本次同时提交页面依赖的公共字号组件 `BusinessPageTypography`；其他页面的既有排版、POS、财务、地图及品牌工作未一并纳入。

Windows 构建通过，0 警告、0 错误。[构建日志](evidence/opening-management-layout/windows-build.log)已随本次提交归档；原始日志：`E:\Codex\artifacts\opening-management-layout-build.log`。构建命令：

```powershell
dotnet build src/ClientApp/ClientApp.csproj --no-restore -f net10.0-windows10.0.19041.0 -c Debug -r win-x64 --artifacts-path E:/Codex/artifacts/context-header-windows -p:UseMonoRuntime=false -p:AutoStartLocalBackend=false --nologo
```

实际查看四个场景，检查选中项与内容一致、店铺顶栏保留、协同流程展开正常。输入纯演示文字生成本地说明，确认结果区与复制入口显示；清空原因后两者收起。未复制或提交申请，验收文字已清除。当前后端返回首次期初已完成，首次开店面板因此展示查看记录入口；未修改此状态，也未执行正式启用。

| Windows 检查 | 结果与截图 |
| --- | --- |
| 首次开店 | 已完成状态只提供历史记录入口，[截图](evidence/opening-management-layout/initial.png) |
| 日常核对 | 选中项与内容对应，四个业务入口两列等宽，[截图](evidence/opening-management-layout/daily.png) |
| 重开与交接 | 原因、日期及生成操作顺序清楚，未生成时不显示空结果区，[截图](evidence/opening-management-layout/coordinated.png) |
| 备份恢复 | 保留独立办理入口及恢复条件说明，[截图](evidence/opening-management-layout/backup.png) |
| 申请预览 | 生成后显示说明和复制入口；更改原因后同步收起，[生成结果截图](evidence/opening-management-layout/request-preview.png)；未进行复制或提交 |
| 协同流程 | 默认收起，点击可展开完整流程，[展开截图](evidence/opening-management-layout/process-expanded.png) |

本次为布局调整，采用实际 Windows 构建与界面检查，没有新增或重跑单测，也没有将本轮结果表述为全客户端测试结论。未完成首次期初的店铺、其他角色、Android 和窄屏触屏未在本轮实际验收。

原始截图保留在 `artifacts/opening-management-layout/`。归档文件的[SHA256 摘要](evidence/opening-management-layout/sha256.json)按 Git 保存字节生成，文本使用 LF 换行。构建及截图反映主仓库实际工作区；截图中既有导航等其他未提交功能不属于此次代码交付范围。

验收运行程序来自上述主仓库：`E:\Codex\artifacts\context-header-windows\bin\ClientApp\debug_net10.0-windows10.0.19041.0_win-x64\ClientApp.exe`。上一轮界面验收结束时停在首次开店场景供用户查看。没有改账、启用、营业库切换或安装真机；地图、品牌等其他工作保留，华为云 443 继续搁置。

## Android 模拟器与本机后端（2026-11-24）

主仓库 `e7907da` 及保留的工作区构建 Debug x86_64 包 `cn.jieshanghui.app.emulatordetail`，版本 **1.0.200 / 200**，只安装到 `emulator-5554`。shjinfo 由用户手动登录，随后进入“山海经信息”经营后台。身份地址 `https://10.0.2.2:5243`、网关 `http://10.0.2.2:11632`，使用实际本机后端，未启用模拟业务数据。模拟器沿用 Google 地图分支，正式 ARM/ARM64 手机包仍用高德，本轮不验收底图。

| 检查 | 实际结果 |
| --- | --- |
| 四种场景 | [首次开店](evidence/opening-management-android/opening-initial.png)、[日常核对](evidence/opening-management-android/opening-daily.png)、[重开与交接](evidence/opening-management-android/opening-coordinated.png)、[备份恢复](evidence/opening-management-android/opening-backup.png)均可触屏切换，选中样式及内容一致，店铺身份保持不变 |
| 约 411dp 竖屏 | 1080×2400、密度 420；[场景入口两列、日常业务入口单列](evidence/opening-management-android/opening-daily.png)，无横向截断，可纵向滚动 |
| 360dp 竖屏 | 临时密度 480，重开客户端后检查；[场景入口变为单列](evidence/opening-management-android/narrow-360-ready.png)，标题、说明及业务入口可滚动查看；结束后已恢复原密度 420 |
| 本地申请预览 | 输入纯演示原因并生成，预览与复制入口出现；滚动可查看完整说明；切换场景后返回，[当前进程内草稿及预览保留](evidence/opening-management-android/preview-preserved.png) |
| 旧预览失效 | [修改原因后旧结果和复制入口同时收起](evidence/opening-management-android/preview-invalidated.png)；[验收文字已清除](evidence/opening-management-android/draft-cleared.png)，未复制或提交申请 |
| 流程说明 | [触屏可展开六项协同流程](evidence/opening-management-android/process-expanded.png)，文字换行及滚动正常 |

以上使用截图及新取得的无障碍树核对，[证据目录](evidence/opening-management-android/)、[自动核对摘要](evidence/opening-management-android/acceptance-summary.json)。当前店铺本来已完成首次期初，因此首次开店场景只展示“查看期初记录”；未完成期初的店铺及其他角色未在本轮重验。没有点击日常业务入口执行盘点、资金、往来或凭证写入。

Android 构建 **0 错误、3 条既有 XA4301 重复原生库警告**；[构建日志](evidence/opening-management-android/android-build.log)。这轮没有修改客户端业务代码，也没有新增／重跑单测，不作为完整客户端套件结论。当前应用进程日志按 FATAL EXCEPTION、Fatal signal、Unhandled exception 检查，匹配数为 0。模拟器截图时区为 GMT，较北京时间早 8 小时。

本机目录接口起初返回 500，具体为运行目录缺少 `Microsoft.Extensions.Telemetry.Abstractions`。仅停止 Catalog 资源，在主仓库重新还原、构建并启动该资源后，目录请求恢复 200；未修改后端源代码或账务数据。[恢复过程记录](evidence/opening-management-android/catalog-recovery.json)、[目录服务恢复构建日志](evidence/opening-management-android/local-catalog-build.log)、[接口核对](evidence/opening-management-android/backend-health.json)。模拟器旧快照的 ADB 系统查询卡住，通过不清除用户数据的冷启动恢复。

只读 SQL 核对前后完全一致：店铺 `InventoryEnabled=true / WriteMode=0 / RowVersion=7`，资金流水 1 条、凭证 4 条，记录摘要、DocumentAudit 各操作计数及期初草稿修订号 9 均未变化。[验收前](evidence/opening-management-android/readonly-before.txt)、[验收后](evidence/opening-management-android/readonly-after.txt)。这只证明本次所核对的店铺与财务范围未变化，不代表登录审计、服务启动日志或自动后台活动没有记录。

未安装真机，未正式启用、改账、恢复营业库或提交申请；地图和品牌工作保留，华为云 443 继续搁置。没有更改多端登录策略。本次仅提交 Android 验收文档及附件，未将其他工作区代码纳入；[证据文件摘要](evidence/opening-management-android/sha256.json)按 Git 保存字节核对，文本采用 LF 换行，归档构建日志仅去除行尾空格。原始日志仍保留在 `E:\Codex\artifacts\opening-management-android-build.log` 和 `E:\Codex\artifacts\opening-management-local-catalog-build.log`。验收完成时模拟器已恢复原密度，停在本页面；本次归档无需重新安装或重启客户端。
