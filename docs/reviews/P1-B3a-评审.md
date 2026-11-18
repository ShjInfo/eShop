# P1-B3a 评审记录 · 本地收件存储可写路径

- **结论：代码通过；实机仍写不进去，但原因是受限进程令牌，不是路径/ACL**
- 提交：`c8327a5`（父 `693c9ec`，6 文件）
- 评审时间：2026-11-16

---

## 一、代码与测试

| 项 | 结果 |
|---|---|
| 回退链 | AppData → LocalAppData/eShop → Cache → Temp/eShop |
| 临时目录提示 | 有，提示“系统清理后可能丢失” |
| 全失败 | 降级内存 + 警告 |
| 构建 | Windows 0 错误、0 警告 |
| 单测 | 17/17（路径 3、Store 1、PlatformMessages 13） |

`ILocalMessageStore`、Identity 协议、系统权限均未改。

## 二、实机结果

`test-a` 保存后界面提示：

> 草稿仅保留在本次运行中，关闭应用后会丢失。

`root-selection.log` 显示**四个候选全部**失败：

```
...Data\PrivateMessages        UnauthorizedAccessException -2147024891
...Local\eShop\PrivateMessages UnauthorizedAccessException -2147024891
...Data\Cache\PrivateMessages  UnauthorizedAccessException -2147024891
...Local\Temp\eShop\...        UnauthorizedAccessException -2147024891
```

连 `%TEMP%` 都拒绝，说明不是某个目录的 ACL，而是**进程整体没有写权限**。旧 `mailbox.json` 哈希未变，重开后草稿为空，B3 仍未通过。

## 三、诊断

- 我之前在 **danger-full-access** 下以 Administrator 写 `...\Data\PrivateMessages` 是成功的（`PM_OK`）；
- 编码工具启动的应用进程，四个根（含 Temp）全部 `0x80070005`；
- 这与“沙箱/受限令牌下启动的子进程”一致：子进程继承限制，写哪里都拒。

所以：

1. **B3a 的代码是对的**，内存降级和提示都按预期工作；
2. **实机失败是启动上下文**，不是应用逻辑或 Windows ACL；
3. 需要用**正常桌面/全权限上下文**启动一次，才能判定 B3 是否真的修好。

## 四、下一步

- 用 `.codex/p1-b3a-693c9ec/ui/.../ClientApp.exe`（隔离端点）在**全权限上下文**启动，登录 `test-a`，保存草稿 + 重开；
- 若正常上下文能选中 AppData 并落盘，B3 可关单，B3a 的回退链作为防御保留；
- 若正常上下文仍四路全拒，再查进程令牌/AppContainer，另开卡。

---

## 五、05:17 全权限 shell 复测

从 DSH `danger-full-access` shell 启动 B3a ui 构建（PID 50340），登录 `test-a` 后：

- 私信页可打开，「写信 → 保存草稿」点击后**没有落盘**；
- `test-a-A69A40DCC646/mailbox.json` 无新内容，`LocalAppData\eShop\PrivateMessages` 未创建；
- 应用进程仍可能继承 DSH 运行时的**受限令牌**，因此这不等于“正常桌面启动”。

**最终判定仍需一次 Explorer/Start 菜单的正常启动**；shell 启动只能证明“受限令牌下回退逻辑不崩”。

---

## 六、Explorer 正常启动复测（05:20）

用户从资源管理器双击 `ui` 构建，登录 `test-a`，保存 `B3A-EXPLORER-20261116` 后关闭。

检查结果：

- `test-a-A69A40DCC646/697638.../mailbox.json` 仍是 **2026/11/3 18:51**、1407 字节，无新草稿；
- 四个候选根（Data / eShop / Cache / Temp）均无新文件；
- 没有 “Local mailbox root” 日志可查。

**结论**：不是 DSH 令牌问题；Explorer 正常启动也未落盘，B3 仍是真实失败。B3a 的回退逻辑工作（没有崩、提示内存），但持久化没有达成。

下一步只能抓运行时事实：

1. 进程 token / 是否 AppContainer；
2. `FileSystem.AppDataDirectory` 实际值；
3. `LocalMessageStorePath.Resolve` 实际选中的根（或 null）；
4. 保存时 `LocalMessageStore.Save` 的异常。

这需要一张“运行时诊断”卡，不再靠猜。
