# Android 备份页面验收证据

2026-11-22，主仓库 `D:\netmaui\eShop`，模拟器 `emulator-5554`，shjinfo／原本机后端。最终包 1.0.23 / 123，SHA256、环境、检查项及未执行操作见 `runtime.json`。该 JSON 中 `sourceChangesUncommitted=true` 记录的是截图时状态，提交后不改写历史证据。

## 截图索引

- `01`～`03`：初始版本及触屏问题记录，不代表修复后效果。
- `04`：最终概况与手机功能栏；`05`～`08`：逐张点击四张状态卡后的高亮。
- `09`：设置表单纵向布局；`10`：最终存储选项，仅有“仅保存在本机”。
- `11`～`12`：安全说明和云接入表单展开，凭据字段留空，未执行接入。
- `13`～`16`：设置、记录、恢复与调整、概况四个标签及内容。

## 日志与边界

`build-initial.txt` 和 `build-final.txt` 对应初始、最终 Android 构建，均为 0 错误、3 条 XA4301 警告。`installed-package.txt` 核对模拟器实际版本；`settings.xml` 记录未选择目标时 `BackupSavePolicy enabled=false`。`runtime-errors.txt` 仅检查本次应用进程的致命错误，不是完整系统日志。`client-tests-closeout.txt` 是提交收口时在主工作区重跑的客户端测试日志，不等同于独立干净检出的测试结果。

`opening-state.txt` 的三列依次为 InventoryEnabled、WriteMode、RowVersion，结果 `f|1|3`。后台策略未自动改写，未保存策略、执行手动备份／验证、导出密钥、正式启用或切换营业库。没有真实外部存储接入验收，也没有安装真机。模拟器时区 GMT；运行记录使用北京时间，截图时间相差 8 小时。Google 地图仅为既有模拟器配置，正式手机包仍用高德。
