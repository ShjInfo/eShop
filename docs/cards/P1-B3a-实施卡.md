# P1-B3a 实施卡 · 本地收件存储可写路径

- **来源**：`closeout-bc` 的 B3 阻塞项
- **前置**：`79066b3`
- **估算**：0.5–1 人日
- **交付**：一个 commit + Windows 默认目录验证 + 回退用例

> **状态更新（2026-11-16）**：B3b 复验后，真实 `test-a` 会话下 `PrivateMessages` 仍被拒，`mailbox.json` 哈希未变。B3a 由“可选加固”转为 **B3 的必要修复**。

---

## 〇、现状

`MauiProgram.cs:296`：

```csharp
AddSingleton<ILocalMessageStore>(_ =>
    new LocalMessageStore(Path.Combine(FileSystem.AppDataDirectory, "PrivateMessages")));
```

Windows 实测：

- `FileSystem.AppDataDirectory/PrivateMessages` 写入被拒；
- 改 `%LOCALAPPDATA%\eShop\PrivateMessages` 仍被拒；
- 隔离可写目录双进程验证通过（落盘、重开读回、账号隔离、改名恢复）。

也就是说：**存储逻辑没问题，默认路径不可写，且没有回退。**

---

## 一、目标

给本地收件存储选一个**可写的根目录**；首选不可写时按顺序回退；全部失败也不能崩，降级到内存并提示。

---

## 二、方案

新增 `LocalMessageStorePath.Resolve()`：

1. 候选顺序：
   - `FileSystem.AppDataDirectory/PrivateMessages`
   - `%LOCALAPPDATA%/eShop/PrivateMessages`
   - `FileSystem.CacheDirectory/PrivateMessages`
   - `Path.GetTempPath()/eShop/PrivateMessages`
2. 每个候选：`Directory.CreateDirectory` + 写一个探针文件 + 删除；成功即返回。
3. 全失败：返回 `null`，注册降级为内存存储（`LocalMessageStore` 的内存模式或单独的 `InMemoryLocalMessageStore`），并写一条警告日志。
4. 记录实际选中的根目录（写日志，不写敏感内容）。

`MauiProgram` 注册改为使用解析结果；不改变 `ILocalMessageStore` 接口。

---

## 三、不做

- 不做消息加密；
- 不做历史消息迁移；
- 不改服务器、不改 UI 布局；
- 不把临时目录当永久方案而不提示。

---

## 四、验收清单

- [ ] Windows 默认目录可写时，仍用 `AppData/PrivateMessages`。
- [ ] 默认目录被拒时，自动回退到下一个可写候选，不抛异常。
- [ ] 回退后的存储跨重启可读回；账号隔离与改名恢复仍通过。
- [ ] 全部候选失败时，降级内存，界面可用，日志有明确警告。
- [ ] 新增 `LocalMessageStorePath` 的解析与回退测试。
- [ ] 原有收件/本地消息测试全通过。
- [ ] Windows 构建 0 错误、0 警告。

---

## 五、核验方式

- 在 Windows 上分别验证“默认可写”和“默认被拒（用只读目录模拟）”两条路径；
- 截取实际选中根目录的日志；
- 重启后读回消息。
