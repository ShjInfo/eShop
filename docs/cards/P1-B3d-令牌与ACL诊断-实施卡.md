# P1-B3d 实施卡 · 令牌与 ACL 诊断

- **来源**：B3c 只排除了“MSIX 打包”，未区分令牌/ACL/安全软件
- **前置**：`662057f`
- **估算**：0.5 人日（仍只加诊断）
- **交付**：一次正常启动的 `b3-token.log` + 结论

---

## 〇、要区分的三件事

1. **令牌被限制**：AppContainer / 低完整性 / 受限 SID / 降权 token；
2. **父目录 ACL 拒绝**：`%LOCALAPPDATA%`、`%TEMP%` 本身不允许该用户写；
3. **安全软件拦截**：Defender CFA、AppLocker/WDAC、第三方杀软对未签名 exe 的写入拦截。

B3c 的 `appContainer=False` 来自包状态，不是 token；必须直接查 token。

---

## 一、应用内诊断

### 1. Token

用 `GetTokenInformation`：

- `TokenIsAppContainer`（类 29）；
- `TokenIntegrityLevel`（类 25）：输出完整性 SID（`S-1-16-...`）；
- `TokenRestrictedSids`（类 11）：数量与 SID 列表；
- `TokenElevationType`（类 18）；
- `TokenUser` 的 SID（不只名字）。

### 2. 父目录

对 `%LOCALAPPDATA%`、`%TEMP%`、`AppContext.BaseDirectory` 分别记录：

- `Directory.Exists`、`Attributes`；
- `DirectoryInfo.GetAccessControl()` 的规则（Identity、Rights、Allow/Deny、IsInherited）；
- **父目录直接写探针**：写 `b3-probe-<guid>.txt` 并删除，记录成功/异常；
- **子目录探针**：`PrivateMessages` 下同样的写探针，单独记录。

父目录能写而子目录不能写，说明是子目录 ACL；父目录也不能写，说明是 token/策略。

### 3. 日志

- 写 `AppContext.BaseDirectory/b3-token.log`，失败退 `%TEMP%`；
- 同时 `Debug.WriteLine`；
- 开关 `ESHOP_B3_DIAG=1`，默认关闭；
- 不写消息内容。

### 4. 外部检查（同一次运行记录）

- `Get-MpPreference` 的 `EnableControlledFolderAccess`；
- `Get-AppLockerPolicy -Effective`（若可用）；
- 最近的 WDAC/AppLocker/安全软件拦截事件（应用日志或 Defender 事件）。

---

## 二、不做

- 不改路径、权限、Identity 协议；
- 不做自动修复；
- 不默认开启；
- 不把诊断混进业务提交。

---

## 三、验收清单

- [ ] 构建 0 错误、0 警告。
- [ ] Explorer 正常启动，登录 test-a，触发一次保存。
- [ ] `b3-token.log` 包含：AppContainer 标志、完整性 SID、受限 SID、父/子目录写探针结果、ACL 规则。
- [ ] 能明确回答：是 token 限制、父目录 ACL，还是安全软件拦截。
- [ ] 现有保存/回退行为不变。

---

## 四、核验方式

- 附 `b3-token.log` 关键片段（脱敏）；
- 附父目录/子目录写探针结果对照；
- 给出结论与下一步修复方向。
