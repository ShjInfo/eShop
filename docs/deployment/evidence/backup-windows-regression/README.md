# Windows 备份页面回归证据

2026-11-22，主仓库 `D:\netmaui\eShop`，基于 `05dc26b` 及当时保留的工作区改动。使用 shjinfo 与原本机后端；实际程序路径、PID 和采集时间见 `runtime.json`。该记录描述验收时的运行状态，不保证之后进程仍在线。

| 文件 | 记录内容 |
| --- | --- |
| 01-overview.jpg | 初始概况、四张状态卡、桌面单行顶栏 |
| 02-record-card.jpg | 点击最近本机备份，前两张卡及记录标签高亮 |
| 03-settings-card.jpg | 点击外部副本，后两张卡及设置标签高亮 |
| 04-verified-card.jpg | 点击隔离恢复验证，仅导航到记录 |
| 05-key-card.jpg | 点击恢复密钥，仅导航到设置 |
| 06-storage-options.jpg | 实际下拉框仅显示“仅保存在本机” |
| 07-recovery-neutral.jpg | 恢复标签选中，全部卡片恢复中性背景 |
| 08-records-tab.jpg / 09-settings-tab.jpg | 标签直接切换时反向同步卡片高亮 |
| 10-final-overview.jpg | 最终停留页面，概况选中且卡片无选中背景 |
| build.txt | 实际 Windows 构建成功，0 警告、0 错误 |
| opening-state.txt | 只读查询 InventoryEnabled、WriteMode、RowVersion，结果 f、1、3 |
| runtime.json | 运行路径、检查项、原策略未变化及操作边界 |

只做界面导航和只读核对，未保存策略、手动执行备份或隔离验证、导出密钥、审批、正式启用或切换营业库；自动备份仍按原策略运行。没有接入真实外部存储，没有安装真机。本轮未重复运行单测，上一轮 601/601 日志位于相邻 `backup-android-layout/client-tests-closeout.txt`。地图、品牌及其他工作区改动保留，华为云 443 继续搁置。
