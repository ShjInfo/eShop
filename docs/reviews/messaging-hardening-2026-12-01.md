# 私信工程评审首批整改与验收

日期：2026-12-01。实际修改、构建及测试目录：`D:\netmaui\eShop`。

## 本轮完成

1. PlatformAdmin.API 的消息写请求使用账号与会话两层滑动窗口限制。普通发信、联系人申请、见证发起、核对、密文包和地址识别分别计量；接收、领取和回执保持可用，权限核验不放宽。
2. 返回 429 和 Retry-After；共享的三端私聊调度退避后重试，不清空本机待发、不换消息编号、不降级到普通信件。告警按类别每分钟采样，避免恶意请求放大为逐条日志写入。
3. POS 内部身份查询增加真实连接地址及实例总预算；保留服务凭据校验。支持明确到期的旧密钥过渡，不改动现有凭据，也不把未设期限的旧密钥永久保留。
4. 历史店铺咨询摘要改为单次查询，兼容旧线程映射、单侧删除、未读和排序；线程附件批量读取，取消重复 COUNT。新增收件人、person 通知、发送历史及旧线程映射索引，初始化可重复执行。
5. 聊天片段见证的仓储方法增加参与方与已同意联系人校验，不只依赖外层接口。仍然只在另一方核对同一段后保存正文；版本不一致、同人确认、越权和关系撤销均拒绝。
6. PSI 构建清单绑定源码、依赖锁文件和产物摘要，发布前校验；身份服务探测 Node 20+ 和产物一致性。缺失、损坏或不可读时明确说明能力不可用，名片／邀请链接仍可使用。日志不记录号码、原始 stderr 或匹配秘密。
7. 首次设备核对提示本机记录丢失风险；三端见证说明明确平台可读取双方自愿交存的内容。新增架构说明与操作手册中的频率保护和本机记录说明。

## 验证结果

| 范围 | 结果 | 证据 |
| --- | --- | --- |
| PlatformAdmin 相关集成／限流测试 | 22 项通过 | `.codex/validation/messaging-hardening-platform-final.log` |
| 限流并发与告警采样复验 | 上述 2 项重复通过 | `.codex/validation/messaging-hardening-traffic-tests.log` |
| Identity 消息、发现与 POS 回归 | 22 项通过 | `.codex/validation/messaging-hardening-identity-final.log` |
| 运行环境与密钥轮换复验 | 4 项通过，其中 3 项与上述重叠，1 项新增损坏产物测试 | `.codex/validation/messaging-hardening-runtime-tests.log` |
| WebApp 消息／统一会话／联系人／见证 | 43 项通过 | `.codex/validation/messaging-hardening-web-final.log` |
| ClientApp 消息／聊天／联系人／见证 | 46 项通过 | `.codex/validation/messaging-hardening-native-final.log` |
| 重试调度与 PSI SDK | 两组 Node 测试各 1 项通过 | `messaging-hardening-retry-tests.log`、`messaging-hardening-psi-tests.log` |
| 构建产物校验 | 原产物通过，隔离副本的源文件篡改被拒绝 | `messaging-hardening-build-integrity-summary.log` |

合计 134 项不同的 .NET 测试通过，不把重复执行计入总数。测试使用独立 PostgreSQL 数据库；初次环境恢复和数据库清理曾超时，在服务稳定后重跑通过。网页旧测试对脚本缓存版本的固定断言也已改为核对统一会话模块引用及实际行为。

真实 WebApp、Identity 和 PlatformAdmin 使用两个既有专用测试账号 `unified1130a200522`、`unified1130b200522` 完成：

- 对真实会话的一次发送注入 429，确认本机原消息编号保留，随后自动加密补送、刷新无重复。
- 已核对设备双向收发，并以接收设备回执判断已送达。
- 实际切断发送端浏览器网络，恢复后补送同一条本机消息，刷新仍只有一条。
- 对真实后端反复提交无效名片请求，最终返回 429 和 Retry-After，没有创建联系人。

结果和截图：`.codex/validation/messaging-hardening-live/acceptance.json`、`sender.png`、`receiver.png`。没有重置 shjinfo／Admin 的设备核对，未使用真实交易或现有待核实清单做测试。

## 构建、部署与边界

WebApp、Identity、PlatformAdmin 都由主仓库构建并通过 Aspire 重启，末次网页及身份健康检查均为 200。Windows 1.0.80.180 构建零警告、零错误。Android 高德版 1.0.80（180）构建零错误、211 项绑定／原生库警告；已核对手机原签名并覆盖安装成功，没有卸载、清除本地数据或重新配对。

Windows 和 Android 包内的 `retry-gate.mjs`、`session.mjs`、`chat.mjs`、`excerpt.mjs` 与网页源文件逐字节哈希一致。运行位置、版本、签名和详细证据见 `.codex/validation/messaging-hardening-runtime-summary.json`。本轮没有把原生两端安装后的逐屏视觉与登录复验计为已完成，也没有重新生成 PDF。

## 未纳入本批的独立阶段

见证存储的独立密钥加密及旧数据迁移、密钥备份、保管期限和到期处理、加密设备迁移、多实例中继和统一限流、PSI 常驻资源及大目录分片、列表虚拟化仍需独立实施与验收。没有把这些工作宣传为已交付，没有自行给已完成的双方见证增加自动删除或单方删除规则，也没有加入可能延迟禁用生效的鉴权缓存。

完整业务与运行边界见 `docs/messaging-architecture.md`。

后续进展：见证正文及附件的独立存储加密、旧数据迁移与密钥备份已在同日下一阶段实施，验收另见 [见证存储加密](witness-storage-encryption-2026-12-01.md)。上面的首批范围与结果保持原记录。
