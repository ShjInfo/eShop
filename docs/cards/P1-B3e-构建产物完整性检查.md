# P1-B3e 实施卡 · 构建产物完整性检查

- **来源**：B3 根因——构建产物带 Low 完整性，Low 进程写不了 `%LOCALAPPDATA%`
- **估算**：0.25–0.5 人日（只加脚本/文档，不改应用代码）
- **交付**：一个校验脚本 + 两条验证结果

---

## 〇、要防什么

`icacls <exe>` 出现 `Low Mandatory Level` 时：

- exe 启动的进程是 Low 完整性；
- 写 `%LOCALAPPDATA%`/`%TEMP%` 会 `0x80070005`，报错和 ACL 问题一模一样；
- B3 就是这么被卡住的。

---

## 一、脚本

新增 `scripts/verify-integrity.ps1`（或 `tools/`）：

```powershell
param(
  [Parameter(Mandatory=$true)][string]$Path,
  [switch]$Fix
)
```

行为：

1. `Path` 可以是 exe 或目录；目录递归检查；
2. 运行 `icacls`，查找 `Low Mandatory Level`；
3. 发现 Low：
   - 默认返回非 0，并列出文件；
   - `-Fix` 时执行 `icacls <path> /setintegritylevel Medium /T`，然后复查；
4. 输出摘要：检查数、Low 数、修复数、最终是否通过。

---

## 二、集成

- 在 `docs/` 或构建说明里加一条：**发布前必须运行**，不得有 Low；
- 若 CI 可用，把脚本作为发布前一步；没有 CI 就先文档化。

---

## 三、验收清单

- [ ] 当前 B3a 构建目录（已改 Medium）运行脚本 → 通过，0 个 Low。
- [ ] 复制一份并标 Low 的测试副本运行脚本 → 失败，非 0，列出文件。
- [ ] 对失败副本运行 `-Fix` → 复查通过。
- [ ] 脚本不修改应用代码、不默认改任何目录（只有 `-Fix` 才改）。
- [ ] 文档写明发布前检查。
- [ ] 提交只含脚本与文档。

---

## 四、不做

- 不改应用代码、不改构建产物内容；
- 不默认自动修复（必须显式 `-Fix`）；
- 不动 Identity、B3 存储路径。
