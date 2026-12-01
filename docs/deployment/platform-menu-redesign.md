# 平台维护导航统一设计

2026-11-21，主仓库 `D:\netmaui\eShop`，尚未提交。

平台维护共用[经营后台导航的新模板](admin-menu-redesign.md)，沿用扁平菜单行、左对齐图标和文字、右侧展开箭头、浅色选中状态、搜索及窄栏简称。本轮将侧栏标题显式绑定平台管理员身份，显示「平台维护」，避免用“不是店主”的反向判断区分平台场景。

平台顶级分组保留「店铺管理、商品模板、客户管理、系统维护」，原有功能入口、路由及权限不变。维护首页 `PlatformLogListView` 和子页面均使用 `AdminNavigationHost`；平台维护路由继续使用平台顶栏，不能显示店铺 Logo、退店或店主开店设置。

Windows 构建 0 警告、0 错误。[构建日志](evidence/platform-menu-redesign/windows-build.txt)。实际程序：`artifacts/windows-platform-menu-final/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe`，PID 56564。[运行路径](evidence/platform-menu-redesign/running-app.json)、[视图源文件哈希](evidence/platform-menu-redesign/view-source-hash.json)。旧经营导航验收窗口已关闭，当前最终版停在平台维护的店铺分类页，无需重启。

## Windows 管理员实际验收

用户手动登录本机平台管理员 Admin 后进入「维护」，使用真实管理员权限和本机后端读取页面，没有修改角色或伪造登录状态。

| 场景 | 结果与证据 |
| --- | --- |
| 维护首页 | [日志页](evidence/platform-menu-redesign/home-logs.jpg)，显示四个同款扁平顶级项，当前系统维护分组高亮；可读取日志，共 3469 条 |
| 店铺管理展开、子页切换 | [店铺分类](evidence/platform-menu-redesign/shop-category.jpg)，父项和当前子项分别高亮；平台分类共 545 个，当时显示 63 个 |
| 平台顶栏 | Logo／名称为街商汇，账号 Admin，保留私信、平台购物车和退出登录；未显示店铺名称、退店或继续开店设置，也没有默认 Shell 返回箭头及重复大标题 |
| 搜索 | [品牌搜索](evidence/platform-menu-redesign/search-brand.jpg)，自动只显示商品模板及商品品牌；清空恢复全部组，当前内容页仍为店铺分类 |
| 窄栏及恢复 | [窄栏](evidence/platform-menu-redesign/compact.jpg)，店铺／模板／系统／客户两字简称完整显示；恢复后店铺分类及其所属组保持高亮 |
| 最终展示 | [最终界面](evidence/platform-menu-redesign/final-category.jpg)，保留展开的店铺管理，供用户直接查看效果 |

搜索验证过程中 Windows 自动化的 SetValue 回报超时，重新读取界面确认值已更新为“品牌”、筛选结果正确，之后从界面清空并确认恢复。没有据超时结果重复输入或修改业务数据。

日志页中可见独立的 OrderProcessor 连接 `[::1]:17282` 告警，包含早于本轮构建的记录。本轮只处理导航外观，未修改该服务连接配置，也未将日志读取成功等同于全部后台服务健康。

本轮仅改平台侧标题触发条件和文案，沿用已通过客户端 599 项及导航专项 17 项验证的共用导航逻辑；没有重复运行未变的单测。平台管理员身份及平台子页在本轮补做了人工界面验收。

登录由用户在本机界面完成，口令未发送到聊天。未操作管理员审批、数据写入、正式启用或营业库切换；真机未安装，地图、品牌既有改动保留，华为云 443 继续搁置。
