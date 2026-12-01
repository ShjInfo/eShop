# 经营后台顶级菜单重新设计

2026-11-21，在主仓库 `D:\netmaui\eShop` 修改，尚未提交。

## 视觉与交互

- 顶级项改为无描边的扁平导航行，图标与名称左对齐，展开箭头移至右侧，统一 44px 最小点击高度。
- 使用现有 FontAwesome 字体，分别表示店铺、商品、订单、财务、客户、促销和平台事务，不新增图像资源。
- 当前页面所属分组用浅绿底提示，子项用独立浅底和文字加粗提示；展开区域保留细导引线和缩进。
- 鼠标进入时显示轻微底色，移出后保持当前页面的选中状态。
- 搜索文案改为「搜索功能」，保留自动展开匹配分组；收窄后显示两字简称，恢复后保持分组状态。
- 共用 `AdminNavigationHost` 的导航模板采用统一外观；没有改动嵌入业务页面依赖的隐式 Button／Label 样式，已与 HEAD 核对一致。

## Windows 验收

使用本机后端和已有 shjinfo 会话，未修改任何开店数据或执行正式启用。

| 场景 | 结果与证据 |
| --- | --- |
| 改前 | [原菜单](evidence/admin-menu-redesign/before.jpg) |
| 经营首页 | [最终效果](evidence/admin-menu-redesign/final-home.jpg)，七个顶级项、展开的平台事务两项均可显示 |
| 分组展开 | [展开效果](evidence/admin-menu-redesign/final-expanded.jpg)，整行点击可展开／收起 |
| 子页与选中状态 | [平台账本](evidence/admin-menu-redesign/final-selected.jpg)，本店顶栏保留；鼠标移出后分组及当前页高亮不丢失 |
| 本机后端读取 | 查询返回“该月平台账本尚未发布”，没有发布、导出或修改账本 |
| 窄栏及恢复 | [窄栏](evidence/admin-menu-redesign/final-compact.jpg)，装修、商品、订单、财务、客户、促销、平台简称完整显示；恢复后选中状态保留 |
| 搜索 | [搜索议事](evidence/admin-menu-redesign/final-search.jpg)，自动只显示平台事务及商家议事会；清空后恢复全部项 |

最终 Windows 构建 0 警告、0 错误；客户端 599/599 单测通过。随后补齐共用分组的窄栏标识，导航专项 17/17 再次通过，并重新构建、启动最终 Windows 程序。[构建](evidence/admin-menu-redesign/windows-build.txt)、[客户端单测](evidence/admin-menu-redesign/client-tests.txt)、[导航专项](evidence/admin-menu-redesign/navigation-tests.txt)。

实际运行程序：`artifacts/windows-admin-menu-final/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe`，PID 65244。两扇旧验收窗口已关闭，当前最终版停在经营首页，无需重启。[进程记录](evidence/admin-menu-redesign/running-app.json)。

本轮人工验收为 Windows 店主身份；未重新安装 Android，未人工复验平台管理员身份或深色模式。没有修改地图和品牌文件，保留此前相关未提交工作；正式启用、营业库切换、真机安装未执行，华为云 443 继续搁置。
