# 客户及店铺上下文验收证据

验收日期：2026-11-19。主仓库：`D:\netmaui\eShop`。后端为本机服务，店铺数据使用独立复制的验收数据库，不修改原店铺数据。

| 证据 | 内容 |
| --- | --- |
| [Windows 运行日志](windows-run.log) | 普通客户 A/B/A 数量 2/5/2；店主两店 Owner POS；收银员仅 A 店 Cashier POS，B 店普通商品页 |
| [Android 模拟器运行日志](android-run.log) | 同上，API 36 x86_64，独立 Debug 109；检查运行中页面和后端 sale scope |
| [客户端单测](client-unit-tests.log) | 主仓库 463 通过、0 失败、0 跳过 |
| [暂存快照单测](staged-unit-tests.log) | 拟提交内容独立构建后同样 463 通过、0 失败、0 跳过 |
| [A 店购物车](1-customer-1.png)、[B 店购物车](2-customer-2.png) | 仅对应店铺商品，数量分别为 2 和 5 |
| [店主 POS](4-owner-1.png)、[收银员 POS](6-cashier-1.png) | 正确店铺和「门店 POS」页头 |
| [地图顶栏](map-header.png)、[Catalog 顶栏](catalog-header.png) | 独立 Debug 111，两页共用顶栏；游客品牌和三个操作入口的位置一致 |

原始运行日志保留各进程自身时钟，Windows 与模拟器时间未统一，不能按时间前缀计算跨设备耗时。运行日志未包含密码或令牌。Windows 截图捕获返回黑屏，其功能验收依据运行时页面、页面模型和后端返回值；Android 截图经过人工复核。顶栏截图中 Google 底图未显示瓦片，本次没有把它记作底图验收通过。

POS 未执行实际收款；验收后退出测试身份并移除临时自动验收配置。真机未安装，华为云 443 未处理。
