# P1-B6a Android 设备验收清单

- 目的：补 B6a 的真机验收（Pin/卡片/小窗/手势/Tab/429）
- 设备要求：**ARM64 真机**（Android 7+），USB 调试
- 说明：高德 AAR 只含 `arm64-v8a` / `armeabi-v7a`，**x86_64 模拟器跑不了**

---

## 一、准备

1. 手机开启开发者选项 + USB 调试，连电脑；
2. `adb devices` 能看到设备；
3. 安装 APK：

```
adb install -r .codex/p1-b6a/android/bin/ClientApp/debug_net10.0-android_android-arm64/com.companyname.eshop-Signed.apk
```

4. 确认隔离网关/Identity 可达，登录测试账号；
5. 授予定位权限（附近店铺需要）。

## 二、验收步骤

| # | 步骤 | 通过标准 |
|---|---|---|
| 1 | 打开地图 | 地图正常渲染，Pin 可见 |
| 2 | 点 Pin | 选中并居中，卡片出现；不拉起外部地图 |
| 3 | 卡片内容 | 封面、店名、距离、评分、营业状态正确 |
| 4 | 点“主营产品” | 侧滑小窗出现，最多 6 个商品，图/名/价正确 |
| 5 | 点商品 | 进入店铺主页，`shopId`/`productId` 正确 |
| 6 | 点地图空白 | 卡片/小窗收起 |
| 7 | 拖动/缩放 | 不卡顿；拖动时卡片收起，不误触 |
| 8 | 离开/返回地图 10 次 | 不重复创建地图实例、不崩、Pin 正常 |
| 9 | MAP ↔ CATALOG 往返 | 返回地图正常，不重复初始化 |
| 10 | 配额 429 | 不再自动请求 nearby，只显示升级提示 |
| 11 | z-order | 卡片/小窗不被原生地图盖住；若为固定行布局，确认可接受 |

## 三、证据

- 截图：卡片、六项商品、点商品进店、空推荐、429、地图返回；
- `adb logcat` 过滤 `mono|AMAP|eShop`，记录崩溃/异常；
- 录屏（可选）：Pin → 卡片 → 小窗 → 进店 → 返回；
- 结果写 `.codex/inbox/b6a-device.md`：设备型号/Android 版本/APK SHA、每步结果、截图路径。

## 四、如果暂时没有 ARM 真机

- B6a 保持“Windows/API/VM 通过、Android 真机待验”；
- 可先做 B6b，但店铺主页入口的 Android 真机验证同样要等设备；
- 不建议用 x86_64 模拟器硬跑（AMap 无 x86_64 so，会崩/黑屏）。
