# P1-B6a-设备联调 卡 · 真机后端可达

- **问题**：B6a 的 Android APK 在真机上 CATALOG 一直“正在连接服务器”，因为 `LocalBackendEndpoints` 对所有 Android 都用 `10.0.2.2`（模拟器宿主别名），真机不可达。
- **估算**：0.5 人日
- **目标**：真机通过 `localhost` + `adb reverse` 访问 PC 上的隔离后端，完成 B6a 设备验收。

---

## 一、代码改动

`src/ClientApp/Services/Settings/LocalBackendEndpoints.cs`：

```csharp
private static string PlatformHost =>
    DeviceInfo.Platform == DevicePlatform.Android
        ? (DeviceInfo.DeviceType == DeviceType.Virtual ? "10.0.2.2" : "localhost")
        : "localhost";
```

或增加可覆盖项（二选一）：

- MSBuild 属性 `BackendHost`，Android 真机构建时传 `localhost`；
- 或 `Preferences` 里的 `BackendHost` 调试开关。

推荐第一种，简单、可预期；模拟器仍走 `10.0.2.2`。

## 二、构建与安装

```
dotnet build src/ClientApp/ClientApp.csproj -f net10.0-android -c Debug \
  -p:AndroidPackageFormat=apk -p:RuntimeIdentifier=android-arm64
adb install -r <apk>
adb reverse tcp:5243 tcp:5243
adb reverse tcp:11632 tcp:11632
adb reverse tcp:56600 tcp:56600
adb reverse tcp:56602 tcp:56602
```

## 三、验收

- [ ] 真机 CATALOG 能加载商品（不再是“正在连接服务器”）。
- [ ] 真机可用 `test-a` 登录；会话恢复不阻塞。
- [ ] 地图能拉到附近店铺并显示 Pin。
- [ ] 之后按 `P1-B6a-设备验收-清单.md` 跑 11 步。

## 四、不做

- 不改生产环境端点；
- 不改高德 SDK；
- 不做真机 root/hosts 修改。

## 五、说明

当前手机是 **Xiaomi 2411DRN47C / Android 16 / arm64**，USB 已连，APK 已装，AMap 隐私同意已过，地图能渲染；只差后端可达。
