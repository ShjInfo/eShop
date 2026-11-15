# Windows 构建产物完整性检查

发布 Windows ClientApp 前，必须在最终打包或分发目录上运行以下检查。脚本递归检查目录本身和所有子项。只有退出码为 0 才能继续发布，产物不得带 Low Mandatory Level 标签。

```powershell
powershell.exe -NoProfile -File .\scripts\verify-integrity.ps1 -Path 'D:\artifacts\ClientApp'
```

也可以将 `-Path` 指向单个 `.exe`。只读检查返回 1 时，摘要会列出 Low 项。返回 2 表示检查未能完成，例如目录不可访问或包含重解析点。

确认目标是本次发布的产物目录后，可显式使用 `-Fix` 将目标和子项的完整性标签设为 Medium，并自动复查。该操作会修改所选范围内全部对象的完整性标签，应避免以仓库根目录或用户目录为目标。

```powershell
powershell.exe -NoProfile -File .\scripts\verify-integrity.ps1 -Path 'D:\artifacts\ClientApp' -Fix
```

Low 完整性进程可能无法写入普通用户的 `%LOCALAPPDATA%`，即使目录 ACL 授予用户写权限。现有 MAUI 工作流用于 PR 验证，上述检查在发布产物上执行。
