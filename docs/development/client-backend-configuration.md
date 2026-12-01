# 客户端后台连接配置

服务地址由应用构建配置统一管理，客户无需输入地址。普通设置页不再提供服务地址或模拟服务开关；Debug 仅显示只读连接信息，Release 隐藏该区域。

## 配置入口

| 用途 | 配置文件 | 默认选择 |
| --- | --- | --- |
| 本机开发 | `src/ClientApp/Configuration/backend.Development.json` | Debug |
| 正式发布 | `src/ClientApp/Configuration/backend.Production.json` | Release 及其他非 Debug 配置 |
| 独立验收 | `src/ClientApp/Configuration/backend.Acceptance.json` | 仅显式选择，依赖 11636 转发与 50861 验收 API |

JSON 中的 `Identity`、`Gateway`、`Basket` 分别是身份、商品／店铺／订单网关和购物车服务地址；`UseMocks` 控制模拟服务。配置作为资源嵌入应用，修改后需要重新构建并启动新版程序。文件中不能存放口令或 API 密钥。

默认 Windows Debug 自动使用身份 `https://localhost:5243`、网关 `http://127.0.0.1:11632`、购物车 `http://localhost:5221`。Android 模拟器将占位符替换为 `10.0.2.2`；USB 真机使用本机回环，需要开发人员另行配置 ADB reverse。本次没有安装真机。

开发占位符：`{deviceHost}` 在模拟器上为 `10.0.2.2`，其他设备为 `localhost`；`{loopbackHost}` 在模拟器上为 `10.0.2.2`，其他设备为 `127.0.0.1`。默认配置不会自动探测或切到独立验收数据库。

## 显式选择验收配置

开发人员构建时增加参数：

```powershell
-p:EshopBackendConfigFile=Configuration/backend.Acceptance.json
```

也可指定自己维护的配置文件路径。发布脚本已有的 `EshopIdentityBase`、`EshopApiBase`、`EshopBasketBase` 构建参数仍优先于 JSON，可继续用于独立 HTTPS 发布／自更新验收。正式版拒绝模拟服务、HTTP、本机回环和模拟器宿主地址。需要 USB 本机测试时使用 Debug 包。

旧 `ESHOP_CATALOG_LIVE_GATEWAY` 不再修改客户端设置；若该变量与打包地址不一致，专项验收入口明确报错，要求重新选择构建配置，避免悄悄连接另一套数据。

## 旧版本升级

`SettingsService` 不再读取已保存的 `url_base`、`url_shopping`、`url_orders`、`url_basket` 和 `use_mocks` 作为部署来源；旧 11636／56600 等地址即使残留也不生效。接口保留的旧地址 setter 不再写入偏好或覆盖打包配置。没有清除登录令牌、个人偏好、购物车或店铺资料。更换身份环境后仍由原有身份校验决定是否需要重新登录。

## 2026-11-20 验证

- 主仓库 `D:\netmaui\eShop`：Debug 客户端完整测试 570/570 通过；Release .NET 配置专项测试 13/13 通过，覆盖配置嵌入、平台地址转换、发布参数覆盖、旧运行时赋值失效及正式环境地址校验。
- Windows Debug 构建 0 警告、0 错误，实际启动 `artifacts/windows-guest-map/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe`。
- 没有手工修改客户端地址，旧会话恢复为 `shjinfo`，CATALOG 自动加载真实本机商品；打开商品预览正常。该平台示例商品没有所属店铺信息，因此没有将进店流程记为通过。
- 「我的 → 设置」实际显示只读的 5243／11632／5221 信息，没有地址输入框及模拟服务开关；返回后商品列表仍正常显示。Release 隐藏开发区域由构建条件及配置测试核对，未安装或操作正式发布包。
- 日志、截图和运行元数据见 [验收证据](../deployment/evidence/client-backend-configuration/)。窗口最后停在商品列表。没有恢复或更改独立 50861 服务，没有写后端业务数据；地图与品牌原有修改保留，华为云 443 继续搁置，未提交。
