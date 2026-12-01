# 东为 USB 80E 实物测试

2026-11-23，主仓库 `D:\netmaui\eShop`。用户此前称型号“58B”，Windows USB 自报 `80E`；用户明确要求“先按80E测试”。此次按 80E 测试，不改写用户提供的机身型号记录。

## 队列与测试路径

- 已确认 USB002 的设备描述为 80E，硬件 ID 为 `USB\VID_1D81&PID_5721`；USB 打印驱动问题代码 0。
- 创建本机独立队列 `街商汇-东为80E-USB测试`，绑定 USB002，使用系统已有驱动库中的 `Generic / Text Only`，处理器 winprint、数据类型 RAW，不共享。
- RAW 内容由项目原有 `WindowsPosPrinter`、`EscPosReceiptRenderer`、`PosHardwareOptions`、`PosHardwareTestReceipt` 生成。独立控制台只链接主仓库这四个源文件，用于不依赖营业后端的设备验证，不实现另一套打印协议。
- 测试参数：80mm、GBK，非交易测试单、金额 0，无会员认领、无支付、无钱箱脉冲，只发送一张测试单。
- 测试辅助项目位于主仓库 `artifacts/pos-device-harness`，构建输出在 `E:\Codex\artifacts\donnwei-printer\harness`，避免开发盘空间不足。

## 实测与修复

首次只读检测发现 `GetPrinter` 状态查询返回 Windows 错误 122（缓冲区过小），尚未发送打印任务。改为先查询系统要求的缓冲区大小，再分配并读取；复验状态码为 0。

随后成功向指定队列提交一张 682 字节的非交易小票。用户实物反馈：“出纸正常，中文清晰、无截断”。本次据此确认 USB 走纸、GBK 中文和当前排版可用；自动切纸未获单独确认。不能单凭队列接受任务判断出纸，成功结论包含用户反馈。

Windows 自动管理默认打印机在打印后将默认项切到测试队列，已调用系统接口恢复原来的 Brother DCP-7057，返回值 0，保留测试队列供后续 POS 使用。

Windows 客户端收尾版构建通过，0 警告、0 错误；POS 相关测试 21/21 通过。实际修复位于 `src/ClientApp/Services/Pos/WindowsPosPrinter.cs`。

## 厂家资料

厂家 [80E 产品页](https://www.donnwei.com/?page_id=41087&post_type=products) 标注 80mm 纸张、USB-B 等接口；[驱动与说明书入口](https://www.donnwei.com/?p=41166) 的普通附件请求此前返回 403，但其公开静态文件地址可下载。

已取得并解压官方归档 `80e-official-driver-manual.rar`，内含说明书 PDF 及 `POS Printer Driver Setup V11.2.0.0.exe`。安装器无数字签名，本次未执行该安装器。实际队列使用 Windows 系统通用驱动，直接传输项目生成的 RAW 指令。资料保留在 `E:\Codex\artifacts\donnwei-printer\official-80e`，归档 SHA256 见证据。

说明书为转曲 PDF，使用 PDF 技能渲染两页阅读，确认设备自检、USB 连接、走纸和故障提示等操作。渲染图位于 `E:\Codex\artifacts\donnwei-printer\80e-manual-1.png`、`80e-manual-2.png`。

## 客户端配置与营业数据

本次独立设备打印不经过营业后端，没有生成销售、付款或退款。复查时发现 Docker Linux 引擎未运行，后启动 Docker Desktop，恢复原持久化 PostgreSQL／消息容器并以不重建方式重启原 AppHost。移动 BFF `http://localhost:11632/platform-admin-api/health` 返回 200；营业库只读计数仍为终端 1、班次 1、付款 0、POS 订单 0，见 `non-transaction-state.txt`。

重启主仓库 Windows 收尾版，使用原 shjinfo 会话进入本店终端 1，在设备页选择 `Windows RAW`、`街商汇-东为80E-USB测试`、80mm、GBK，点击“保存本机设置”，页面确认按本店／终端本地保存。随后点击“检测队列”，页面显示“Windows 队列可访问，无异常标记”。没有再从页面发送第二张测试单。

客户端当前已配置真实输出，不再是此前的模拟器配置。Windows 默认打印机仍为 Brother，POS 按自身配置将小票送到 80E。本轮未测试真实销售后的打印或退款打印，自动切纸仍未单独确认。

证据位于 [evidence/pos-80e](evidence/pos-80e/)：队列配置、探测／打印日志、默认打印机恢复、构建与测试结果，及 `client-settings-saved.png`、`client-probe-success.png` 页面截图。无实体小票照片；出纸质量依据用户反馈。未执行收款、日结或正式启用，地图和品牌已有工作保留，华为云 443 继续搁置。
