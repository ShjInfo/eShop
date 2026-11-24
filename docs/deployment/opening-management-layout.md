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
