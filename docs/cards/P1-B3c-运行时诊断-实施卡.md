# P1-B3c 实施卡 · B3 运行时诊断

- **来源**：B3a 在 Explorer 正常启动下仍未落盘，需要运行时事实
- **前置**：`c8327a5`
- **估算**：0.5 人日（只加诊断，不改行为）
- **交付**：一次正常启动的 `b3-runtime.log` + 结论

---

## 〇、要回答的问题

B3 的草稿保存，四个候选根（AppData / eShop / Cache / Temp）全部 `0x80070005`，连 Explorer 正常启动也一样。现在不再猜，抓四件事：

1. 进程是谁：Windows 身份、是否 SYSTEM、是否 AppContainer、是否 MSIX 打包；
2. `FileSystem.AppDataDirectory` 实际是什么；
3. `LocalMessageStorePath.Resolve` 每个候选的真实异常与最终选择；
4. `LocalMessageStore.Save` 的真实异常与路径。

---

## 一、范围内

新增 `B3RuntimeDiagnostics`（`src/ClientApp/Services/Shops/` 或 `Services/Diagnostics/`），只在诊断开关打开时写日志：

### 1. 进程与环境

- `WindowsIdentity.GetCurrent().Name`、`IsSystem`、`SessionId`、`Environment.UserName`；
- 是否打包：`GetCurrentPackageFullName`（`APPMODEL_ERROR_NO_PACKAGE=15700` 表示未打包）；
- `AppContext.BaseDirectory`、`Environment.CurrentDirectory`；
- `FileSystem.AppDataDirectory`、`FileSystem.CacheDirectory`、`Environment.GetFolderPath(LocalApplicationData)`、`Path.GetTempPath()`。

### 2. 路径解析

- 在每个候选上记录：候选路径、`Directory.Exists`、`Attributes`、`CreateDirectory`/探针的异常类型与 `HResult`；
- 最终选中的根，或 `null`（内存降级）。

### 3. 保存异常

- `LocalMessageStore.Save` 捕获异常时记录：完整类型、`HResult`、目标路径、`Directory.Exists`、`File.Exists`；
- 再做一次独立的 `File.WriteAllText` 探针，记录结果。

### 4. 日志落点

- 首选 `Path.Combine(AppContext.BaseDirectory, "b3-runtime.log")`（构建目录，工作区内可写）；
- 失败则 `Path.Combine(Path.GetTempPath(), "b3-runtime.log")`；
- 同时 `Debug.WriteLine` 一份。

### 5. 开关

- 用环境变量 `ESHOP_B3_DIAG=1` 或 `AppContext` 开关控制，默认关闭；
- 诊断代码不改变保存/回退行为。

---

## 二、不做

- 不改路径策略、不改权限、不改 Identity 协议；
- 不做自动修复；
- 不把诊断日志写进用户消息内容；
- 不在生产默认开启。

---

## 三、验收清单

- [ ] 干净 worktree 构建 Windows **0 错误、0 警告**。
- [ ] 从 Explorer 正常启动，登录 `test-a`，保存一封草稿。
- [ ] 生成 `b3-runtime.log`，包含：身份、打包状态、四个路径、每个候选异常、最终根/null、保存异常。
- [ ] 日志能明确回答：是打包/AppContainer 限制，还是路径/ACL，还是代码没走到磁盘。
- [ ] 不改变现有保存/回退行为；不丢用户数据。
- [ ] 提交只含诊断代码与开关，不混入修复。

---

## 四、核验方式

- 附 `b3-runtime.log` 的关键片段（脱敏）；
- 附保存失败时的界面截图；
- 给出结论：下一步是“路径策略修复”还是“打包/权限修复”。
