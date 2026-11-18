# P1-B7a 评审 · POS 相机扫码

- **结论：通过（Android 真机）；Windows 按设计隐藏，物理楔形枪未验**
- 提交：`f95e4d4`（父 `49d4733`），2 个文件
- 评审时间：2026-11-16

---

## 一、通过

| 项 | 结果 | 证据 |
|---|---|---|
| 构建 | ✅ Windows 0/0；Android 0 错误 + 3 条既有 XA4301 | `windows.log`、`android.log` |
| POS 回归 | ✅ 11/11 | `unit-tests.log` |
| Android 相机 | ✅ 后摄识别现场 QR、EAN-13、Code128 `128007` | `android-camera-*.png`、`b7a-code128.png` |
| 重复扫 | ✅ 同一商品行累加 ×4；取消后手动/键盘到 ×5 | `android-camera-repeat.png`、`android-keyboard-regression.png` |
| 未知码 | ✅ 自动返回、条码框恢复焦点、提示未找到 | `android-camera-missing.png` |
| 取消 | ✅ 返回 POS，购物车与手输保持 | `android-camera-cancel.png` |
| 权限拒绝 | ✅ 提示设置/手输；继续输入后回车仍可加购 | `android-camera-denied*.png` |
| 相册 | ✅ EAN-13 5901234123457 → ×2；未知码也查询 | `android-gallery-ean13.png` |
| Windows | ✅ 按设计不显示“扫一扫”；键盘回车 ×2 | `windows-camera-hidden.png`、`windows-wedge-repeat.png` |

## 二、待补

1. **物理 USB/蓝牙楔形枪**仍未接真机；本轮用键盘事件模拟；
2. **Windows 相机**未做（按卡范围隐藏，不是缺陷）；
3. **iOS** 未验（当前项目主目标 Windows/Android）；
4. 未录屏；只有截图与查询日志；
5. Windows 验收夹具曾触发 WinUI `0xc000027b`，换临时目录后正常——是环境/低完整性标记问题，不是代码。

## 三、风险

- 相机预览的生命周期：切后台要停，避免占用/耗电；
- 同一码连续帧防抖已由组件处理，但不同码快速连扫的节奏要店员适应；
- 弱光/反光/曲面条码识别率依赖设备；
- 权限被永久拒绝后只能引导设置。

## 四、结论

**B7a 通过**：手机自带相机已能当扫码枪用，覆盖 QR/EAN-13/Code128、重复扫、未知码、取消、权限拒绝、相册和键盘回归。

下一步建议 **F1 店员权限分级**（收银/退款/改价/日结分开），要开吗？
