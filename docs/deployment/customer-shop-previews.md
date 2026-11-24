# 购物车、私信预览与“我的”命名收尾

2026-11-24，操作仓库 `D:\netmaui\eShop`。本次提交包括顶栏预览弹窗、跳转和关闭行为、相关“我的”菜单命名，以及以客户和店铺为中心的设计规范。

购物车预览最多展示三项、金额和件／组数量；私信预览最多展示三个收件会话、摘要、未读标记和数量。右上角灰色透明“…”为完整功能入口，不使用醒目的主按钮。预览不会修改购物车或把私信标记已读；用户打开会话后才复用原有已读流程。

购物车“…”定位到“我的”的购物车分组，有当前店铺时定位到该店的购物车；数据仍按账号和店铺隔离。菜单使用“个人资料、购物车、我的订单、券包”等直接名称，取消重复的“平台／本店”前缀。私信按当前账号显示，不偷偷按店铺筛选。Windows 关闭预览只收起弹窗，不退出客户端。

设计原则见[业务表单与辅助指导布局规范](../clientapp-business-form-guidelines.md)：客户和店铺是主角，服务融入业务流程；问题先自助、与店铺沟通，未解决或主动求助时再展开服务协助。本轮仅落实相关文案和规范，未声称已实现新的客服或争议处理工作流。

## Windows 与本机后端验收

使用缓存登录的本机店主 `shjinfo` 和山海经信息店，保留现有数据。最终补拍图片位于[证据目录](evidence/customer-shop-previews/)。

| 场景 | 实际结果 | 截图 |
| --- | --- | --- |
| 顶栏购物车预览 | 标题为“购物车”，空车及合计 0 正常；灰色“…”位于右上角关闭按钮左侧 | [01](evidence/customer-shop-previews/01-cart-preview.png) |
| 购物车“…” | 弹窗关闭，进入“我的”，购物车分组被选中 | [02](evidence/customer-shop-previews/02-my-cart.png) |
| 顶栏私信预览 | 显示暂无私信、未读 0；没有自动发送或清理消息 | [03](evidence/customer-shop-previews/03-message-preview.png) |
| 私信“…” | 打开完整私信列表，正文没有重复大标题；关闭返回原页面，登录保留 | [04](evidence/customer-shop-previews/04-messages-list.png) |
| 店铺经营后台购物车图标 | 打开“山海经信息 · 购物车”预览 | [05](evidence/customer-shop-previews/05-shop-cart-preview.png) |
| 店铺购物车“…” | 进入当前店铺“我的”并展开购物车；菜单显示“个人资料、购物车、我的订单、券包”，合计及空车文案不重复“本店” | [06](evidence/customer-shop-previews/06-shop-my-cart.png) |
| 店铺上下文私信 | 按当前账号显示私信预览，未要求重新选店 | [07](evidence/customer-shop-previews/07-shop-message-preview.png) |
| Windows 原生 × | 仅收起私信预览，客户端、账号、当前店铺及购物车分组保留 | [08](evidence/customer-shop-previews/08-close-preview-keeps-app.png) |

本机后端健康检查返回 HTTP 200；程序实际从 `E:\Codex\artifacts\cart-layout-windows\bin\ClientApp\debug_net10.0-windows10.0.19041.0_win-x64\ClientApp.exe` 运行。检查时间、健康响应和进程路径见[只读运行记录](evidence/customer-shop-previews/local-backend.json)。

## 构建与测试

主仓库当前工作区 Windows Debug 构建通过，0 警告、0 错误；[构建日志](evidence/customer-shop-previews/windows-build.log)。命令：

```powershell
dotnet build src/ClientApp/ClientApp.csproj --no-restore -f net10.0-windows10.0.19041.0 -c Debug -r win-x64 --artifacts-path E:/Codex/artifacts/cart-layout-windows -p:UseMonoRuntime=false -p:AutoStartLocalBackend=false --nologo
```

相关客户端单测 **31 项通过，0 失败、0 跳过**；[测试日志](evidence/customer-shop-previews/client-tests.log)。命令：

```powershell
dotnet run --project tests/ClientApp.UnitTests/ClientApp.UnitTests.csproj --framework net10.0 --artifacts-path E:/Codex/artifacts/cart-split-tests -p:AutoStartLocalBackend=false -- --filter 'FullyQualifiedName~BasketPreviewTests|FullyQualifiedName~MessagePreviewTests|FullyQualifiedName~PlatformMessagesViewModelTests|FullyQualifiedName~ShopCustomerViewModelTests'
```

新增测试覆盖：购物车前三项与全部金额、组合组数与展开实物件数；游客不查询；切店／切账号拒绝晚到结果；私信按会话去重、摘要截断、未读优先；预览无已读写入；会话跳转绑定原账号且只执行一次。既有店铺客户及私信相关测试同时回归。本轮仅运行相关测试，结果不是全客户端套件结论。

## 范围和限制

- 本轮真实账号为空车且没有私信，非空商品、组合及会话已读变化由单测覆盖；未新增购物车、订单或消息验收数据。商品详情顶栏入口没有单独完成界面复验，Android／真机未验收。
- 本机截图、构建及测试反映主仓库当前工作区；工作区还有既有未提交改动，包括截图中的会员入口和经营后台。提交对混合文件逐段暂存，未把这些既有功能、先前购物车／订单布局调整或其他财务、POS 工作一并纳入。
- 地图、品牌改动保留在工作区，未纳入本提交。华为云 443 继续搁置；未正式启用、改账、付款、核销、发送私信或清理信件。
- [证据文件摘要](evidence/customer-shop-previews/sha256.json)按 Git 中保存的文件字节计算，文本使用 LF 换行，用于核对所附日志、运行记录及截图。
