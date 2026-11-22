# 凭证更正 AI 弹窗与按需帮助

2026-11-22，在主仓库 `D:\netmaui\eShop` 修改并用 shjinfo、Windows 客户端及原本机后端验收，按用户要求整理代码与证据提交。不提交业务更正、不正式启用。

## 提交范围与前置依赖

本次一并收录尚未提交、且弹窗不能脱离的凭证更正基础：更正表单与契约、只读 AI 凭证上下文、规则引用、结构化草稿校验、原单说明与附件读取、所需宿主编译链接及回归测试。地图、品牌、商品展示、开店向导分页等其他修改不纳入。

更正申请、另一名本店店主或会计独立复核、店主确认入账是三个独立步骤。系统保留原凭证与资金流水，只允许有依据的非资金科目差额重分类；关联核销／订单／红冲、资金科目、闭账、只读状态、过期版本和自行复核均有服务端保护。本店实际验收没有执行这三个业务写入步骤。原单附件表使用0039迁移，文件类型限PNG、JPEG、PDF，每份最多2 MB，每张凭证最多5份；模型不自动读取这些附件。

## 页面与交互

更正表单标题右侧只保留小型 AI 图标，点击打开“AI 辅助填写”弹窗。自然语言描述、分层建议、待填草稿、规则依据均在弹窗内；生成和填入按钮固定在底部，用量只占底端一行小字。关闭再打开保留本次描述与结果，不因打开弹窗再次调用模型。离开店铺时关闭弹窗；关闭分析视图会取消客户端等待，不把已发生的服务端用量视为撤销。

主业务页仅保留简短用途提示。业务说明、凭证问题依据与处理建议、各字段填写帮助按需展开；普通凭证详情仍保留完整问题说明。日期、原因、依据、科目、借贷金额、辅助项和摘要都有相应帮助。

点击“预览并填入表单”先提示替换范围。确认后仅更新当前表单，自动关闭弹窗并滚到更新字段，日期、原因、依据及分录区域浅黄色高亮约10秒，保留“尚未提交”提示。取消替换则保留原输入和弹窗。原凭证新鲜度、可用科目、开放期间等校验不变。

验收发现模型自由文字步骤可能把借贷方向写反，而结构化草稿正确。收尾版有有效草稿时，分录操作说明直接由已校验草稿生成，保证说明与可填字段一致；模型原始结果仍保留在平台用量记录，不改写后端历史。

## Windows 和本机后端验收

- 以原凭证 `VC2026110001` 的“投入本金”场景生成演示建议，没有点击提交独立复核、确认入账或正式启用。
- AI 图标打开、关闭、再次打开保留输入和结果；业务说明与日期帮助可展开；内容滚动时底部操作与用量保持可见。
- 收尾版确认填入后弹窗关闭，更新区域高亮，日期为2026-11-12，更正原因和依据已填入；两条分录为1122应收账款借100000、3101实收资本贷100000。
- 首次请求 `0f24f064-8fec-49f9-9b93-edac58099896`，2176输入＋335输出＝2511 Token，标价预估¥0.0008289。
- 收尾版请求 `0700aa75-b096-488b-8a19-f92347ff94e3`，2176输入＋357输出＝2533 Token，标价预估¥0.0008619。
- 两次均为Qwen／qwen-flash，规则版本 `opening-rules-2026-11-22.4`，店铺扣费均为0。打开／关闭弹窗没有额外计量：本店该字段用量记录10→12。
- Windows 两次构建均零警告、零错误；tracked 文件 `git diff --check` 通过。本轮为客户端布局和交互改动，未改后端，使用真实 Windows 操作及账库前后快照验证，没有重跑此前已通过的完整后端套件。

最终运行程序来自 `artifacts/windows-voucher-ai-modal-closeout/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe`，本轮核对进程PID45840。此前验收窗口可能仍存在，以当前前台收尾版为准，不需要再次重启。

## 业务只读证据

填入前后店铺业务快照逐行一致：WriteMode=1、InventoryEnabled=false、RowVersion=3；资金流水1条、凭证1张，原记录哈希均未变化；期初草稿v9，DocumentAudit各类计数一致，没有新增更正申请。资金流水哈希 `8dd3ae78aa2a20b940b1d375ab5785e6`，凭证哈希 `05c76a01e67fa284df4904b6813fc446`。

## 提交前复核

2026-11-22提交整理时补跑15项专项测试，全部通过，无失败、无跳过：AI指导10项；凭证更正、原单资料和来源信息3项；闭账／只读／审计失败回滚1项；客户端类型化原凭证指纹1项。后端使用自动创建并清理的隔离测试数据库，AI单测使用模拟提供方，不请求真实千问，不操作shjinfo营业库。测试编译日志保留既有分析器与可空性警告，Windows业务版构建仍为零警告、零错误。

再次只读核对shjinfo：业务快照与验收前逐行相同，更正审计记录0条，凭证附件0份。当前PID45840仍运行主仓库的收尾版；提交代码无需重启该窗口。提交整理过程中没有再次调用真实模型或修改业务表单。

证据目录追加 `modal-commit-ai-tests.txt`、`modal-commit-voucher-tests.txt`、`modal-commit-audit-tests.txt`、`modal-commit-client-tests.txt`、`modal-commit-runtime-build.txt`；只读证明为 `commit-shop-readonly.txt`、`commit-no-business-write.txt`、`shop-snapshot.sql`；运行路径见 `commit-running-client.json`。`evidence-sha256.txt`记录本目录证据文件哈希（不包含清单自身）。

截图与日志位于 [证据目录](evidence/voucher-ai-modal/)：

- [精简表单](evidence/voucher-ai-modal/01-compact-form.png)、[按需帮助](evidence/voucher-ai-modal/02-expanded-help.png)、[关闭重开保留描述](evidence/voucher-ai-modal/03-reopened-input.png)。
- [首次填入确认](evidence/voucher-ai-modal/04-fill-confirmation.png)、[首次高亮](evidence/voucher-ai-modal/05-filled-highlight.png)、[实际分录](evidence/voucher-ai-modal/06-filled-entries.png)、[缓存草稿与固定操作栏](evidence/voucher-ai-modal/07-cached-draft-footer.png)。
- [收尾版借贷说明一致](evidence/voucher-ai-modal/08-final-consistent-steps.png)、[收尾版自动关闭与高亮](evidence/voucher-ai-modal/09-final-auto-close-highlight.png)、[最终停留页面](evidence/voucher-ai-modal/10-final-form.png)。
- 构建日志：`windows-ai-modal-build.txt`、`windows-ai-modal-closeout-build.txt`；账库快照：`ai-modal-shop-before.txt`、`ai-modal-shop-after.txt`；计量快照：`ai-modal-meter-before.txt`、`ai-modal-meter-after.txt`。

地图、品牌及其他已有修改保留；华为云443继续搁置。无自动扣费、无改账、无正式启用。
