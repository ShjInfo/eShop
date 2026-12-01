# 地图次数提示移至「我的」

2026-11-21，在主仓库 `D:\netmaui\eShop` 修改。

「本月剩余次数」不再显示在地图前台。Google、高德原生视图、Windows 降级列表均移除额度标签，Windows Web 地图不再传入额度显示内容；周边范围、定位和必要错误提示保持。

平台「我的」页在用户卡片下增加「地图用量 · 本月剩余 N 次」，单行、11 号次要色小字、右对齐，不使用独立卡片或粗体标题。读取当前账号已有的额度快照，不为显示次数另外发起附近店铺查询；无有效记录或游客身份时隐藏。每次进入平台「我的」刷新，账号变更时清除旧值，异步返回结果再次核对账号，避免展示另一账号的数据。额度控制及用完后的提示保持。

## 验证

- Windows Debug 构建通过，0 警告、0 错误；仅构建，当前运行的旧 Windows 窗口需要重启后生效。
- Android Debug 1.0.18／118 覆盖安装到 `emulator-5554`，包名 `cn.jieshanghui.app.emulatordetail`，本机后端。shjinfo 地图页不再显示次数；点击「我的」后显示「地图服务用量」「附近店铺查询」「本月剩余 9992 次」。模拟器停在「我的」页供查看。
- 客户端 596/596 单测通过。Android 构建 0 错误、3 条已有 XA4301 原生库重复警告。

证据：[地图截图](evidence/map-usage-profile/01-map.png)、[我的截图](evidence/map-usage-profile/02-profile.png)、[地图控件树](evidence/map-usage-profile/01-map.xml)、[我的控件树](evidence/map-usage-profile/02-profile.xml)、[Windows 构建](evidence/map-usage-profile/windows-build.txt)、[Android 构建](evidence/map-usage-profile/android-build.txt)、[单测](evidence/map-usage-profile/client-tests.txt)。

本轮只在模拟器安装，未安装真机、未正式启用店铺。本轮未实测游客、切换账号及高德 ARM 包界面；这些分支按现有身份／额度服务逻辑处理，后续可补验。其余地图和品牌改动保留，华为云 443 继续搁置。

同日按反馈进一步弱化为单行，取消三行用量卡片：模拟器 Debug 1.0.19／119 实测显示右对齐小字「地图用量 · 本月剩余 9990 次」，控件高度 42 像素，未换行。[最终截图](evidence/map-usage-profile/03-profile-compact.png)、[控件树](evidence/map-usage-profile/03-profile-compact.xml)、[构建日志](evidence/map-usage-profile/android-compact-build.txt)。构建 0 错误、3 条已有原生库重复警告；本次纯布局调整没有重复运行单测，上一轮 596 项通过。模拟器停在新版「我的」，真机未安装。
