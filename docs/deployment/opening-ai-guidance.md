# 期初向导 AI 指导与店铺用量验收

## 范围与运行目录

2026-11-22，北京时间。实际修改、构建和运行均在主仓库 `D:\netmaui\eShop`。
千问为默认提供方，DeepSeek 为可配置切换项；AI 只提供建议和追问，没有写账、审核、过账、正式启用或扣款工具。
本轮没有正式启用、营业库切换或真机安装；地图、品牌既有修改保留，华为云 443 继续搁置。本次提交仅包含 AI 指导及相应验收证据。

Windows 实际运行：`artifacts/windows-opening-ai/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe`。
本机后端通过 Aspire 对 `platform-admin-api` 执行 rebuild 并重启，实际运行 `artifacts/bin/PlatformAdmin.API/debug/PlatformAdmin.API.exe`。

## 先读规则，再结合本店数据

- 发布规则版本：`opening-rules-2026-11-22.1`，定义在 `src/PlatformAdmin.API/AiGuidanceRules.cs`。
- 按字段选择期初日期、库存、订单、资金、往来、净资产和前账更正规则；每次请求附带版本、规则正文及来源。
- 后端先核实本店 Owner／Accountant 身份，再读取本店已保存草稿汇总及必要的资金、凭证分录信息。客户端不能指定另一店的上下文内容或价格。
- 未保存字段明确标为用户陈述，不能覆盖服务器快照；不自动发送照片、往来方、原单据编号、账号或凭据。用户自行输入的问题仍会发送给所选提供方。
- 模型输出必须引用本次给定规则中的有效 ID。格式或引用不合格时改为显示平台规则帮助，实际已返回的 Token 仍计量。
- 规则引用校验不是事实正确性的保证。首轮真实回答曾把同一凭证的两行分录称为“两笔凭证”，因此增加 `voucher_id` 和明确的分录说明；复验回答按借贷分录描述正确。保留首轮截图和记录以便追溯。
- 当前已有当期流水或已过账业务后的首次期初仍受现有后台限制；不能通过现金填零、删流水、改日期绕过。AI 不代替后台校验或人工会计复核。
- 自托管店铺的 AI 授权代理尚未接入，客户端明确提示，不宣称支持真实模型指导。
- 前账科目更正为当前主仓库另一批未提交工作，本提交不包含该流程的实现；规则引用用于说明人工审核边界，不提供自动更正入口。部署前应单独集成并验收该流程。
- AI 弹窗使用独立 `OpeningAiDialog` 控件，不依赖尚未提交的原单据照片功能；提交整理后重新构建 Windows 客户端。

## Windows + 本机后端真实千问验收

Windows 会话自动恢复为 `shjinfo`，进入店铺 1「山海经信息」经营后台，打开「AI 指导与本店用量」。这两次均为真实 `qwen-flash` 调用，非模拟返回。

| 请求 | 北京时间（请求预留记录时间） | 输入 Token | 缓存输入 | 输出 Token | 标价预估 CNY | 状态 |
| --- | --- | ---: | ---: | ---: | ---: | --- |
| 整体核对 | 2026-11-22 12:25:49.666522 | 5,326 | 0 | 231 | 0.001145400000 | Completed |
| 期初后投入资金及前账更正 | 2026-11-22 12:28:09.328902 | 5,917 | 0 | 253 | 0.001267050000 | Completed |
| 合计 | 2026-11 | 11,243 | 0 | 484 | 0.002412450000 | 两条完成记录 |

第一条请求 `d5caf813-9372-4856-868b-cca0b961c6a5`。原问题重复点击后，页面显示「同一请求重放，未重复调用或计量」，数据库仍只有一条记录及原用量。

第二条请求 `70c13ead-e2fd-41c3-838a-7c7f6880dbc9`。问题明确给出 11 月 1 日期初、11 月 12 日投入 100000 元，询问是否能现金填零直接启用。
回答识别当前凭证为库存现金借方 100000、应收账款贷方 100000，明确不能直接填零启用，应核对历史衔接并走前账科目更正。引用 `DATE`、`FUNDS`、`EQUITY`、`CORRECTION`，页面显示相应正文和代码来源。

点击刷新月度预览后，Windows 显示与数据库一致的输入 11243、输出 484；界面按六位小数显示 ¥0.002412。数据库保留十二位精度。
待核实预算占用为 0，默认本店月度预算 ¥1，**店铺扣费为 ¥0**。

## 计量、费用和配置

平台 `billing.ai_usage` 按 `(shop_id, request_id)` 唯一计量，保存提供方、模型、规则版本、单价版本、实际输入／缓存输入／输出 Token 和费用估算。
缓存输入已包含在总输入中，计算时扣除后分别计价，避免重复计算。没有返回可靠用量时不编造 Token，标记待对账并保留预留预算，阻止相同请求自动重试。
平台与店铺预算在同一数据库事务锁内检查；默认平台月度预算 ¥10、单次预留上限 ¥0.10、每店每分钟最多 10 次。
`shop_charge` 的数据库约束固定为零，没有自动扣费路径。

本次计价版本 `qwen-flash-beijing-le128k-2026-11-22`：每百万输入 ¥0.15，缓存输入 ¥0.03，输出 ¥1.50。
这是未抵扣赠送额度及优惠的标价预估，不是提供方最终账单；赠送额度不按店铺独立保证。单次上下文有大小上限。
来源：[千问 Flash](https://help.aliyun.com/zh/model-studio/qwen-flash)、[免费额度说明](https://help.aliyun.com/zh/model-studio/new-free-quota)。
DeepSeek 默认采用保守高峰价格快照；模型变更时必须同时指定已核实的版本与三项单价。本轮未使用真实 DeepSeek 凭据或产生 DeepSeek 调用，仅隔离测试验证配置、请求格式、用量和计价。

本机密钥通过 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File D:\netmaui\eShop\deploy\dev-ai-guidance.ps1` 隐藏输入，存入 PlatformAdmin.API 的开发 user-secrets，不在仓库或命令参数中保存密钥。
脚本已改用 ASCII 提示，通过 Windows PowerShell 5 语法检查。使用 `-Provider DeepSeek` 可配置另一提供方；重启后端后生效。

## 测试与只读业务状态

- Windows 和 PlatformAdmin.API 构建成功，各 0 警告、0 错误。
- AI 专项 7/7 通过：重复请求及不同问题冲突、店铺汇总隔离、无效规则引用、缺失用量待对账、授权拒绝和停用不调用模型、共享预算并发、DeepSeek 配置及缓存计价、上海时区月界等场景。
- 专项测试用独立临时 PostgreSQL 数据库和模拟 HTTP 提供方，不使用真实凭据；所有临时 `eshop_ai_test_*` 数据库已清理。授权测试使用受控上下文读者，不能替代全部真实账号权限验收。
- 客户端单测 606/606 通过、0 跳过。构建单测时存在原有分析器建议，不影响通过结果。
- 真实业务库 `eshop_shop_0000000001`：`WriteMode=1`、`InventoryEnabled=false`、`RowVersion=3`，草稿仍为 v8。
- 真实调用前后资金流水 1 条，行 JSON 聚合 MD5 均为 `8dd3ae78aa2a20b940b1d375ab5785e6`；凭证 1 条，MD5 均为 `05c76a01e67fa284df4904b6813fc446`。DocumentAudit 各动作计数保持不变，未保存新草稿、未提交或过账更正。

## 证据

目录：`docs/deployment/evidence/opening-ai-guidance/`。

- `01-real-qwen-answer.png`：首轮真实回答和单次费用。
- `02-rules-and-monthly-usage.png`：规则引用和首轮月度记录。
- `03-idempotent-replay.png`：同一请求重放提示。
- `04-funds-and-voucher-review.png`：补充分录说明后的资金问题复验。
- `05-two-call-monthly-summary.png`：两次调用的规则和月度汇总。
- `real-responses-and-pricing.json.txt`、`final-metering.txt`：实际回答、规则引用、计价快照和汇总。
- `replay-count.txt`、`shop-after.txt`、`running-processes.json`：幂等、业务未启用和实际程序路径。
- `backend-tests.txt`、`client-tests.txt`、`windows-build.txt`、`local-backend-rebuild.txt`：测试及构建日志。
- `windows-closeout-build.txt`：独立 AI 弹窗抽取后的主仓库收尾构建，0 警告、0 错误；输出位于 `artifacts/windows-opening-ai-closeout/`。截图对应上轮实际运行的 `windows-opening-ai` 构建，当前窗口需要下次重启才会使用此次控件抽取版本。
