# P1-B3b 评审记录 · 会话持久化与 CATALOG 恢复

- **结论：会话持久化 + CATALOG 通过；B3 草稿写入仍被拒，B3 仍未关单**
- 提交：`a3238c7`（10 文件）、`d50e01f`（3 文件）
- 评审时间：2026-11-16

---

## 一、通过的部分

| 项 | 结果 | 证据 |
|---|---|---|
| 登录跨进程恢复 | ✅ | test-a 登录 → 关闭 → 新进程仍为 test-a / 店主 / ShopAdministrator |
| 经营入口 | ✅ | 重开后「经营」直接出现，工作台侧栏可打开 |
| CATALOG | ✅ | 重开后直接进 CATALOG，显示隔离商品 ¥12.50 与「消息通知」 |
| 注册子页残留 | ✅ | 登录成功仅移除 CATALOG 的 RegistrationView；同进程与重开均通过 |
| 构建 | ✅ | Windows 0 错误、0 警告 |
| 定向测试 | ✅ | 48 项通过（IdentitySession 16 + Catalog 32） |

### 根因与修法

重启后掉 Guest 的根因不是 token 过期，而是：

```
SettingsService.get_MachineId → RegistryKey.CreateSubKey
→ UnauthorizedAccessException 0x80070005
```

发生在登录请求发出之前。修法：

- MachineId 与会话存储迁到 **Windows Credential Vault**，写入前仍用 DPAPI CurrentUser 保护；
- 旧注册表只读迁移；拒绝访问时继续检查旧设置；
- 退出标记防止恢复已退出的旧令牌；无明文回退。

6000 字节跨进程加密读写探针通过，真实 Windows 登录/重开也通过。

## 二、仍未通过：B3 草稿

- 在接入 `LocalMessageStore` 的 vault-ui 构建里，`test-a` 新建 `B3-DISK-RECHECK-20261115`，点「保存草稿」→ **PrivateMessages 访问被拒**；
- `mailbox.json` 前后时间戳、长度、SHA256 完全一致：
  - `2026-11-03T18:51:04`，1407 字节，`D975268C...A665ACB`；
- 目标账号的 mailbox 不存在，未进行读回。

另一版 catalog-ui 构建（无 B3 磁盘 DI，使用 MemoryLocalMessageStore）显示“草稿已保存到当前账号的本地信箱”，但只证明**内存**保存，不是落盘。

## 三、结论

- **B3b 的核心目标（会话 + CATALOG）通过**；
- **B3 的落盘仍失败**，且不是 `appentryverify01` 独有：真实 `test-a` 会话下同样被拒；
- 之前“OS 路径可写、账号特定”的结论需要修正为：**应用运行身份下的 `FileSystem.AppDataDirectory/PrivateMessages` 不可写**；
- **B3a 的可写路径回退不再是可选加固，而是 B3 的必要修复**。

## 四、备注

- 验收时在隔离 PostgreSQL 上创建了 Identity 副本 `b3b_vault_accept`，只在该副本重设 test-a 密码；原 `d3_identity` 未动；
- B3b 之后还有 10 个测试提交（HEAD `693c9ec`），属 C 类回归测试，需单独评审，不计入 B3b。
