# S07 远程视频咨询：外链接入与到会记录设计

版本 1.2 · 2026-12-04 · 待评审 · 仅设计，未实施，未登记工作编号。

用户于 2026-12-04 确认三项范围：接受外链过渡；首版只做到会与离会记录；视频咨询只做线上一对一。同日补充确认：咨询人员提前入会单独开准备中状态；跳转记录保存期与订单一致；允许开场前改链接，包括开场前 60 分钟内；变更通知只走站内，平台只认站内记录。本文件据此确定媒体面外链、业务面自建的边界，供后续实现和验收使用。

## 1. 范围与非目标

覆盖 S07「标准预约咨询」中咨询方式为线上的一对一视频预约：客户在商汇预约、付款，按档期从订单页进入会议，结束后沿用现有确认与结算流程。

首版不做：自研音视频、平台侧录制与回放、多人会议与连麦、语音或文字替代通道（文字继续走现有私信）、按会议实际时长自动结算、同步会议成员列表或参会状态、平台内嵌会议窗口。

## 2. 决策

| 事项 | 决定 | 理由 |
| --- | --- | --- |
| 媒体面 | 外链，不自建 | 全仓无 RTC／SignalR／推流与会议客户端，自建要自担 TURN、弱网、回声消除与三端兼容；咨询场次密度低，无规模效应 |
| 业务层 | 自建 | 门禁、到会记录、证据、结算必须与订单、店铺和角色隔离一致，不能外包给会议供应商 |
| 会议内容 | 平台不接触 | 无录制、转码、存储与 CDN，减少敏感咨询内容的合规面和成本 |
| 到会事实 | 平台只记录「已跳转／已返回」 | 外链打开后平台无法观察会议内状态，不能把跳转当成到会 |
| 准备中 | 单独状态，咨询人员可提前进入 | 咨询人员需要先试设备、等客户，不能与客户的进入窗口混为一个状态 |
| 改链接 | 开场前允许，含最后 60 分钟 | 会议临时换房或链接失效时，不能让客户无处可进；变更须即时通知 |
| 通知 | 只走站内业务通知 | 平台可保存、可举证；短信和外部即时通讯不接入，私下沟通不构成平台认定 |
| 时长 | 沿用 30 分钟与现有确认规则 | 迁移约束已限定 S07 为 30 分钟，不因外链改变资金模型 |
| 留存 | 跳转记录与订单同期 | 争议往往在服务结束后才提出，记录不能早于订单消失 |

## 3. 现有基础与差距

- `CrewQuote.ConsultationMode` 已区分 `remote`／`onSite`，S07 的时长、取消条款由 `0058_ConsultationAppointments.sql` 约束。
- 咨询人员准入已由 `dbo.ConsultationProvider` 复核，覆盖预约时段；失效或未核准不可售。
- 履约已有签到签退：`dbo.CrewAssignment.CheckedInAt`／`CheckedOutAt`（`0059_CrewAttendance.sql`），结算按双方确认分钟，开场前取消全额原路退（`HostedShopCommerce.Consultation.cs`）。
- 差距一：上架表单的「客户在哪里接入」是 120 字自由文本（`src/WebApp/Components/Pages/Workspace/ConsultationPreview.razor:206`），无法做域名校验、按权限下发和点击打点；且 120 字容不下带密码的会议链接。
- 差距二：没有「本单本次会议」的记录，签到签退只说明人员在场时间，不能说明客户是否拿到入口、是否打开过。
- 差距三：全仓无 SignalR／WebSocket，首版一律用 HTTP 打点，不新增长连接。

## 4. 上架字段

原「接入方式说明」保留为客户可见的短说明，迁移为 `AccessNote`；另新增三个结构化字段。四者随商品草稿和已发布版本一起保存：

| 字段 | 约束 | 用途 |
| --- | --- | --- |
| `AccessProvider` | `tencent-meeting`／`feishu`／`dingtalk`／`other` | 决定域名白名单与提示文案 |
| `AccessUrl` | 必填，https，≤500 字，域名须在白名单内，拒绝短链和跳转参数 | 门禁下发、跳转打点 |
| `AccessCode` | ≤40 字，可空 | 会议号或入会密码，与链接同样受控 |
| `AccessNote` | ≤120 字，可空 | 客户可见的补充说明，如设备、提前入会 |

`other` 需在保存时由店主确认域名，平台按店铺记录白名单，不接受未登记域名。

**链接变更。** 开场前均可改，包括开场前 60 分钟内；开场后不可改。变更生成新版本（`AccessVersion` 加一，记录 `AccessChangedAt`），旧版本立即停止下发。会议内已经发出的旧链接平台无法作废，页面同时提示店主更换会议密码。改链接必须通知客户，规则见第 7 节。

**通知。** 变更后向买家账号投递站内业务通知，正文只写「本次咨询的会议入口已更新，请回到订单页查看」，不写链接、会议号或密码。订单页顶部同步显示变更提示和当前时间，客户在 `Open` 之后重新进入即可取到新链接。

站内业务通知按接收账号在平台保存和读取，替代短信和外部即时通讯作为唯一通知渠道。双方在电话、微信等平台的沟通不采集、不入库，也不作为平台认定「客户已知悉」的依据。通知进入客户的站内消息中心，订单页可回看同一条记录；投递失败自动重试并留痕，未送达时订单页标记「通知未送达」，该次改版不能主张客户已知悉。

不写入一对一加密私聊：普通私聊由双方设备保存、平台只转发密文，既读不到也写不进，因此不承担这条通知义务。

## 5. 数据模型

建议新增两张表，不改 `ShopOrder` 与 `CrewOrder` 的状态机，避免影响既有订单、退款和总账。

```sql
CREATE TABLE dbo.ConsultationSession (
    SessionId uuid PRIMARY KEY,
    OrderId uuid NOT NULL UNIQUE REFERENCES dbo.CrewOrder(OrderId),
    ShopId int NOT NULL,
    CustomerPersonId uuid NOT NULL,
    ProviderPersonId uuid NOT NULL,
    AccessVersion int NOT NULL,
    Provider text NOT NULL,
    AccessUrl text NOT NULL,
    AccessCode text,
    AccessNote text,
    PreparesAt timestamptz NOT NULL,
    OpensAt timestamptz NOT NULL,
    ClosesAt timestamptz NOT NULL,
    Status text NOT NULL,
    AccessChangedAt timestamptz,
    CreatedAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    CHECK (ClosesAt > OpensAt)
);

CREATE TABLE dbo.ConsultationHandoff (
    Id bigserial PRIMARY KEY,
    SessionId uuid NOT NULL REFERENCES dbo.ConsultationSession(SessionId),
    PersonId uuid NOT NULL,
    Role text NOT NULL,
    Direction text NOT NULL,
    ClientEventId uuid NOT NULL,
    OccurredAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    ClientReportedAt timestamptz,
    Client text NOT NULL,
    UNIQUE (SessionId, PersonId, ClientEventId)
);
```

- `Direction` 仅 `open`／`return`；`Role` 仅 `customer`／`provider`。
- 表为追加式，不更新历史行；更正通过新事件表达。
- `Client` 记 `web`／`windows`／`android`，用于排查，不作为计费依据。
- 不存会议成员、不存音视频、不存录制地址。`AccessUrl`／`AccessCode` 按本单参与者受限读取，至少不得出现在日志、列表页和通知正文；是否列级加密在实施时按现有加密附件能力评估。

`Status`：`Prepared`（付款确认后生成）→ `Preparing`（到达 `PreparesAt`，客户尚不可用）→ `Open`（到达 `OpensAt`，客户可用）→ `Closed`（超过 `ClosesAt` 或双方签退）；订单取消或退款成功时为 `Cancelled`。会话状态与订单状态分开，仅用于展示和门禁。

时间窗：`PreparesAt = StartsAt - 15 分钟`，`OpensAt = StartsAt - 10 分钟`，`ClosesAt = StartsAt + 60 分钟`（30 分钟服务时长，结束后再留 30 分钟收尾）。

「准备中」的可见性：咨询人员在 `Preparing` 和 `Open` 都能取到链接并进入，客户只在 `Open` 之后取到。客户侧看到的是「即将开始」，不显示链接。准备中允许咨询人员单独进入会议室，不要求客户同时在线，也不因此开始计时。

## 6. 到会记录的语义

这是本设计最容易被误用的地方，必须把三类事实分开：

| 事实 | 来源 | 能证明什么 |
| --- | --- | --- |
| 平台跳转记录 | `ConsultationHandoff`，客户或咨询人员点击进入／返回 | 该账号在这段时间从平台拿到入口并打开过；不能证明会议内实际在场 |
| 人员签到签退 | `CrewAssignment.CheckedInAt`／`CheckedOutAt` | 咨询人员自述的服务时段 |
| 客户确认分钟 | 现有确认流程 | 客户对本次服务的核对结果 |

因此界面和接口不使用「已入会」这类措辞，统一写「已打开会议入口」「已返回平台」。争议页三类记录并列展示，任何一类都不单独构成判责依据，也不自动加减结算金额。

## 7. 接口

| 方法 | 路径 | 角色 | 说明 |
| --- | --- | --- | --- |
| GET | `/shop/orders/{orderId}/consultation` | 客户、咨询人员、店主 | 返回时段、状态、可进入与否；咨询人员在 `Preparing`／`Open`、客户在 `Open` 且有权时携带链接与会议号，店主本店随时可取 |
| POST | `/shop/orders/{orderId}/consultation/handoff` | 客户、咨询人员 | 记录 open／return；`ClientEventId` 幂等 |
| POST | `/shop/orders/{orderId}/consultation/close` | 咨询人员 | 提前结束，写入返回事件并置 `Closed` |
| PUT | `/shop/orders/{orderId}/consultation/access` | 店主 | 开场前改链接，生成新版本并通知买家；开场后拒绝 |

规则：

1. 客户仅限本单买家，咨询人员仅限本单 `CrewAssignment.Worker`，店主按本店权限；其余返回 404，不区分「无此单」与「无权限」。
2. 链接只在下发响应中出现，不写入商品详情、列表、搜索和通知正文。
3. 打点失败不阻塞进入：客户端本地排队补传，服务端按 `ClientEventId` 去重。
4. 服务端时间为主，`ClientReportedAt` 仅作参考；偏差超过 5 分钟记异常事件，不拒绝请求。
5. 订单取消、退款成功或人员准入失效后，`GET` 不再返回链接，已发出的会话置 `Cancelled`。
6. 改链接只允许店主（或本店被授权角色），须复核对当前 `AccessVersion`，并发改版按客户端提交的版本拒绝，避免互相覆盖。
7. 改链接成功后立即投递站内业务通知，并在订单页写入变更记录；通知失败不回滚改版，但须重试并留痕，未送达时如实显示，不得标记为已通知。
8. 开场后改链接的请求一律拒绝，提示改为在订单内约定改期或另开会话。
9. 通知只走站内业务通知；不调用短信、邮件或外部即时通讯，不把双方私下沟通记为送达证据。

## 8. 三端实现

三端都用系统浏览器打开外链，不内嵌 WebView：会议站点对摄像头、麦克风、屏幕共享和供应商脚本的要求各不相同，WebView 内兼容性和权限问题会长期消耗维护成本。

- **WebApp**：订单页显示时段卡片与倒计时；进入前核对店名、咨询人员、时段和外链域名；点击后新标签打开，回写 open；`visibilitychange` 回写 return。客户在 `Open` 前、咨询人员在 `Preparing` 前的按钮置灰并说明原因。
- **Windows／Android（MAUI）**：用 `Launcher.OpenAsync` 打开默认浏览器，返回 App 时（页面重新可见）回写 return。无法感知浏览器内真正离开，因此 return 只表示「回到平台」，最终以咨询人员签退和客户确认为准。
- **共同**：进入前的确认框是三端唯一提示链接归属的地方；客户切换账号或店铺后立即清除会话与链接；改链接后订单页显示变更提示，重新进入即取到新链接。

## 9. 隐私与合规

1. 会议链接本身是访问凭证，等同密码，按本单参与者受限读取。
2. 法务、健康等咨询可能涉及敏感个人信息；平台不录制、不截屏、不读会议成员，录制能力不在首版。
3. 记录仅含账号、角色、方向与时间，保存期与订单一致，订单关闭后仍在同一留存期内可查；客户可查看自己的记录，店主仅限本店。
4. 平台工作人员只在争议或审计需要时按现有留痕流程访问，不批量导出。

## 10. 异常与降级

| 情况 | 处理 |
| --- | --- |
| 链接失效或会议未开 | 双方在订单内留证，按成交条款改期或退款；平台不自动判责 |
| 客户未到 | 咨询人员签到后按约等待并记录，走原有爽约规则，跳转记录作为辅助证据 |
| 咨询人员未到 | 客户可在订单内申报，按爽约全退，跳转记录作为辅助证据 |
| 网络或设备不支持 | 提示改用手机或电脑浏览器；首版不提供语音降级 |
| 重复点击、弱网重试 | 幂等返回原结果，不产生重复记录 |

## 11. 与现有实现的衔接

| 项 | 位置 | 说明 |
| --- | --- | --- |
| 迁移 | `src/Shared/ShopSchema/0086_ConsultationVideo.sql`（实施时以 `ShopSchemaMigrator.LatestVersion` 为准） | 只新增表与字段，必须可重复执行 |
| 服务端 | `HostedShopCommerce.Consultation.cs` | 新增会话生成、门禁和打点；不改结算方法 |
| 端点 | `HostedCrewEndpoints.cs` | 挂载上述四个接口，沿用现有角色校验 |
| 宿主 | `PlatformAdmin.API.csproj`、`ShopAdmin.API.csproj`、`ShopHost.Runtime.csproj` | 新增源文件需同时链接，漏一个即构建失败 |
| 上架 | `ConsultationPreview.razor` 及正式模板 | 结构化字段替换自由文本；草稿与已发布版本分别保存 |
| 订单页 | 客户、咨询人员、店主三视角 | 时段卡片、进入按钮、记录时间轴 |

自托管店铺的媒体流量不经过 Agent 代理，链接与打点仍走现有业务接口。

## 12. 验收清单

| 项 | 必须得到的结果 |
| --- | --- |
| 未付款 | 任何角色都拿不到链接与会议号 |
| 准备中 | 开场前 15 分钟咨询人员可取到链接并记为 `Preparing`；同一时刻客户看不到链接，仍显示「即将开始」 |
| 窗口外 | 按钮不可用，接口返回不可进入原因；窗口内才下发 |
| 越权 | 他人订单、他店店主、非本单咨询人员一律 404，且不泄露订单是否存在 |
| 幂等 | 同一 `ClientEventId` 重复提交只留一条；不同事件正常追加 |
| 取消与退款 | 取消或退款成功后不再下发链接，会话为 `Cancelled` |
| 改链接 | 开场前（含最后 60 分钟）可改，版本递增，旧版本停止下发；买家收到不含链接的站内业务通知；页面提示更换会议密码 |
| 通知未送达 | 订单页显示「通知未送达」并持续重试；改版仍生效，但不记为客户已知悉，争议中按未完成通知处理 |
| 外部渠道 | 短信、邮件、微信等均无发送记录；平台不采集双方私下沟通，也不作为送达证据 |
| 开场后改链接 | 请求被拒绝，原会话、链接和通知记录不变 |
| 并发改版 | 两个店主同时提交时只有版本一致的请求生效，另一条被拒绝并提示刷新 |
| 字段校验 | 非 https、非白名单域名、短链、超长链接均拒绝保存 |
| 隐私 | 日志、通知、列表和搜索结果中无链接明文 |
| 留存 | 订单关闭后记录仍在同一留存期内可查；不因咨询类目提前删除 |
| 结算 | 有、无跳转记录两种情况下，确认分钟与退款金额完全一致 |
| 争议 | 三类记录并列展示，任一方都不能单独关闭争议或据此改金额 |
| 三端 | Chrome、Windows、Android 均能打开外链并回写事件；返回 App 后记录可见 |
| 隔离 | 店主看不到别店会话；客户只能查看自己的记录 |

## 13. 升级路径

接口按 `IVideoConsultProvider` 抽象，`ConsultationSession` 保留 `Provider` 与 `AccessVersion`。将来接云 RTC 时，在同一张表上把「跳转」事件替换为供应商回调的「入会／离会」事件，订单、结算、退款和争议页面不变；是否需要平台侧录制再单独评审，不随这次外链方案一起放开。

## 14. 已确认事项

2026-12-04 用户确认，本设计不再有业务待定项：

1. 咨询人员提前入会单独开「准备中」状态，提前 15 分钟可见，客户仍在开场前 10 分钟才可取到链接。
2. 跳转记录的保存期与订单一致，不按咨询类目单独缩短。
3. 允许店主在开场前改链接，包括开场前 60 分钟内；变更须即时通知买家，通知不携带链接。
4. 通知只做站内。平台只认站内业务通知的投递记录，双方在电话、微信等渠道的沟通不作为平台认定依据；不接入短信和外部即时通讯。
