# WK-20261205-50 本小区服务首轮入口

## 试点范围与启用

- Windows、Android 和 WebApp 平台侧「我的」提供「本小区服务」。顾客查看团长与办公时间，提交咨询或投诉，再查看本人事项进度。团长沿用已有工作台受理。
- PlatformAdmin 使用 `CommunityService__PilotDistrictId` 配置一个小区的 GUID。缺少或无效配置时顾客服务关闭。配置后，由后台确认顾客归属，并要求小区启用且已有团长任命。店铺归属不能替代顾客归属。既有店铺服务仍沿用原接口。
- 正式开放前核对试点小区名单、团长、办公地点、受理时间及试点开关。真实交易试点仍按[留存评审中的开放条件](../design/retention-review.md#四首轮试点范围与前置条件)执行。
- 交易提醒、按上次清单选购和第二轮留在后续工作。

## 隔离验收方式

- 平台 PostgreSQL 用例验证配置缺失时关闭、试点内外与店铺身份隔离、成员只读本人事项、团长受理更新、归属变更后拒绝旧小区操作，以及既有小区服务回归。
- WebApp 用实际 SSR 页面和隔离身份/API 响应验证个人菜单、表单提交和重新载入、进度、跨小区表单拦截、切换账号和无归属提示。
- 原生端以实际 MAUI「我的」页面、按钮、导航、表单和刷新动作测试隔离响应，检查切换账号后丢弃进行中的旧响应。Windows 和 Android 使用同一套验收步骤。实际授权和持久化由平台 PostgreSQL 用例验证。
- 本机凭据目录为主仓 `artifacts/acceptance/WK-20261205-50`。

## 验收结果

| 环境 | 验收结果 | 凭据 |
| --- | --- | --- |
| Windows 原生隔离包 | 从「我的」打开页面，显示团长与办公时间，提交事项后从「待受理」刷新为「办理中」。确认切换账号、迟到响应及无归属提示。 | `windows-final/03-progress.png`、`windows-final/04-account-changed.png`、`windows-final/community-passed.txt` |
| Android x86_64 模拟器 | 从「我的」走同一套原生用例，办理中、切换账号和无归属页面已查验。冷启动首次进程附着超时，重启隔离包后走完流程。 | `android-emulator/03-progress.png`、`android-emulator/04-account-changed.png`、`android-emulator/community-passed.txt` |
| WebApp | 实际 SSR 路由隔离专项通过，包含按当前账号和小区提交、进度及无归属。全量 183 项通过。 | `webapp-pilot.trx` |
| 平台 API / PostgreSQL | 新增试点专项 1 项及团长服务相关回归 15 项通过。真实隔离数据库验证团长状态更新和客户归属切换。 | `platform-pilot.trx`、`platform-regression.trx` |

实施提交 `c0d5a547`，主仓 `D:\netmaui\eShop`。三端隔离验收完成，正式环境未部署，无需重启现有服务。
