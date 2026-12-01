# 网页私信：发送、回复与附件

2026-11-25，直接在主仓库 `D:\netmaui\eShop` 实现；后端沿用现有 PlatformAdmin 私信接口与 Identity 权限核验，未新增交易数据表或修改 MAUI／后端规则。

## 页面与后端

| 网页功能 | 已有后端接口 |
| --- | --- |
| 收件箱、会话 | GET `api/messages`、`api/messages/threads/{thread}` |
| 写私信、联系人提示 | GET `api/messages/contacts`、`api/messages/settings`；POST `api/messages` |
| 回复收件记录 | POST `api/messages/{parent}/replies` |
| 打开并标读 | PUT `api/messages/threads/{thread}/read` |
| 附件原文 | GET `api/messages/attachments/{id}` |

写信入口为 `/messages/compose`，回复入口为 `/messages/reply/{thread}/{parent}`。写信支持多个收件人和多个附件；标题 1–500 字，正文／回复 1–4000 字。收件人按 MAUI 规则接受中文／英文逗号、斜杠及竖线分隔，忽略大小写去重，单个用户名最多 256 字。实际收件人资格和全部统一投递由后端核验，任一收件人无效时不产生部分投递。

附件上限从平台设置读取，平台可配置 1–20 MB。文件名、非空文件、总字节数均在网页和后端检查；网页端本地脚本在上传前提示空文件或超限，保留尚未提交的文字。合法 multipart 文件最多 20 MB，HTTP 请求体最多 24 MB，表单字段最多 16 KiB。合法文件在内存缓冲，不依赖本机系统临时目录的访问权限。

发送前显示收件人、标题、正文和完整附件清单供确认。确认后的载荷不可直接改写，首次提交、网络中断后的重试及双击均沿用原 RequestId 和确切载荷。返回修改会产生新请求编号并使旧草稿失效；移除暂存附件保留当前表单尚未核对的文字。结果不明确时阻止改写请求，不自动生成新编号或自动重试 HTTP。

回复只允许当前账号收到、且后端允许回复的原消息，目标父消息保存在受保护草稿中，不接受客户端替换。集采通知不显示回复入口，直接访问也被拒绝；回复与 MAUI 一样仅支持文字，附件通过新私信发送。

## 账号、草稿与附件隔离

- 发送／回复／编辑／标读全部为带防伪令牌的 POST。Data Protection 凭据绑定当前 subject、操作类型、草稿或目标消息；换号后的旧表单和附件入口拒绝使用。私信不读取浏览店铺作为业务归属。
- 私信、个人中心、个人资料和收货地址页不再显示店铺切换横栏。商城、券包、订单及经营页继续提供所需店铺上下文；选择偏好和既有数据不受隐藏横栏影响。
- 草稿和附件仅暂存在 WebApp 进程内存，自创建起保留 30 分钟，总缓存最多 128 MB；服务重启、过期或缓存回收后页面明确说明失效，不假装仍可安全重试。未确认回执的草稿失效时须先核对会话或联系收件人，再决定是否重新撰写。
- `/messages/sent` 保存本浏览器最近发送的 20 个会话入口，使用账号绑定、加密、HttpOnly 的会话 Cookie，仅含会话 ID；正文始终向后端重新读取并核验。它不冒充服务端全量发件历史，也不把正文或附件存入浏览器 Cookie。
- 收件箱“查看私信”通过防伪 POST 标读并打开会话，与 MAUI 正常打开流程对应。直接 GET 收藏地址保持只读，会话中可以主动标为已读。
- 附件链接绑定账号与附件 ID，每次读取仍请求后端核验归属。PNG、JPEG、GIF、WebP 和 PDF 仅在扩展名与文件签名一致时允许浏览器预览；其他格式按附件下载。HTML／SVG 不在本站源中执行。响应包含 `no-store`、`nosniff`、CSP sandbox 和 no-referrer；下载使用原文件名。

主要实现位于 `Services/Commerce/WebMessageService.cs`、`WebMessageDrafts.cs`、`WebMessageEndpoints.cs`、`WebMessageOutbox.cs` 及 Workspace 页面。传输复用禁用自动重试的 `WebStoreClient`。临时草稿适用于当前单 WebApp 实例；多实例部署须改用共享的受保护草稿存储或可靠的会话路由。

## 验证

主仓库 WebApp 构建零警告、零错误。网页测试 41/41 通过，覆盖真实 Cookie、防伪表单、multipart 上传、准备／确认／发送、回执丢失重试、改写失效、保留编辑内容、附件限额和文件名、跨账号草稿／附件／会话拒绝、集采通知禁回、附件安全响应、标读和个人页隐藏切店栏。测试对设置／联系人接口加入延迟响应，验证表单等待初始化完成后再渲染，避免真实网络中附件配置尚未到达时访问空状态。

现有后端另运行 10 项针对私信的测试，使用单独随机命名的 PostgreSQL 测试库（创建、初始化、测试后清理），覆盖实际数据库的统一投递、请求幂等、附件归属与总大小上限、身份权限撤销及普通注册客户／店主的读写权限。未向实际业务联系人发送验收消息，未往现有业务消息表写入测试会话。

Chrome 390px 合成预览检查写信表单、会话和回复核对摘要，实际打开 PNG 附件并确认图片渲染。临时预览仅使用合成账号／消息和仓库 Logo 图片，验证后已停止。正式环境使用已登录的 shjinfo 确认 `/messages/compose` 正常读取联系人与附件设置、显示用户名／私信／退出、隐藏切店横栏；未填入或发送真实私信。通过 Aspire 仅重建并重启 WebApp，AppHost、Identity 和业务 API 保持运行。

```powershell
dotnet run --project tests/WebApp.UnitTests/WebApp.UnitTests.csproj --artifacts-path .codex/validation/web-commerce/artifacts --no-launch-profile
```

网页测试记录：`.codex/validation/web-commerce/message-tests.log`；独立 PostgreSQL 后端测试记录：`.codex/validation/web-commerce/message-backend-tests.log`。测试专用登录和合成消息只存在于测试宿主，未编入产品 WebApp。
