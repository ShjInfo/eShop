# P1-B3c 评审记录 · B3 运行时诊断

- **结论：诊断跑通了，但没有定论；已排除“MSIX 打包”，仍不能区分令牌/ACL/安全软件**
- 提交：`662057f`（3 文件，父 `c6eb55d`）
- 评审时间：2026-11-16

---

## 一、日志事实

```
windows identity=<本机交互用户> isSystem=False sessionId=1
appContainer=False packaged=false packageStatus=15700
path current=C:\Windows\system32
path appData=%USERPROFILE%\AppData\Local\<MAUI目录>\Data
path cache=%USERPROFILE%\AppData\Local\<MAUI目录>\Cache
path temp=%USERPROFILE%\AppData\Local\Temp\
candidate=1 exists=True  → failed UnauthorizedAccessException 0x80070005
candidate=2 exists=False → failed UnauthorizedAccessException 0x80070005
candidate=3 exists=False → failed UnauthorizedAccessException 0x80070005
candidate=4 exists=False → failed UnauthorizedAccessException 0x80070005
resolved root=<null> store=memory
```

- 进程是交互用户、非 SYSTEM、Session 1；
- `packageStatus=15700` 表示**未打包**；
- 四个候选（含 `%TEMP%`）全部在写探针阶段被拒；
- 应用基目录（工作区）日志可写。

## 二、这张诊断没回答什么

1. `appContainer=False` 来自包状态，不是 `TokenIsAppContainer`——**没有真正检查 AppContainer**；
2. 没有记录**完整性级别**（Low/Medium/High）与**受限 SID**；
3. 没有检查 `%LOCALAPPDATA%` / `%TEMP%` 父目录的 ACL 与有效访问；
4. 没有在父目录直接写文件（只写了 `PrivateMessages` 子目录）；
5. 没有查安全软件（Defender CFA、AppLocker/WDAC、第三方杀软）的拦截事件。

## 三、当前判断

- 可以排除“MSIX 打包导致路径重定向”；
- 不能排除：**受限令牌/低完整性**、**父目录 ACL 拒绝**、**安全软件拦截未签名 exe 写入用户目录**；
- B3 仍待验，D1b 不变。

## 四、下一步

出一张 `P1-B3d`：在应用内记录 token 的 AppContainer/完整性/受限 SID、父目录 ACL 与直接写探针，并配合外部安全软件检查，才能定位。
