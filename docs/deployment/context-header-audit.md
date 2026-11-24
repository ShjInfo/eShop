# 统一上下文顶栏与 POS 视图切换验收

日期：2026-11-24。修改、构建与测试均在主仓库 `D:\netmaui\eShop` 完成。

## 交付行为

- `PageContextHeader` 统一维护正常业务页顶栏。身份来自客户／店铺上下文：有店铺时显示店铺 Logo、店名，没有店铺时显示街商汇品牌，并保留客户、购物车、私信等服务操作。页面只负责挂载，不从上一页的标题或控件推断业务归属。
- 经营工作区明确提供经营店铺；数据导出、任务券管理等业务页明确提供所属店铺标识。商品详情保留原商品店铺身份，将关闭详情操作移到正文底部。私信移除功能标题式顶栏，“我的”移除独有的顶栏设置按钮，正文入口保留。
- 普通 Shell 页面使用共享身份栏，全屏业务弹层插入一行身份栏并保留原业务承载对象。简略预览、临时选择器、开发入口排除；登录、注册保持原样。主动收起的工作区不会被默认顶栏重新展开。
- POS 右上角使用 18 号展开／收拢图标、40×40 点击区域和浅色细边框。悬停提示及无障碍名称分别为“全视图／恢复视图”。点击切换顶栏、TabBar 和侧栏；顶栏三角、店名舌签及恢复路径通过实际状态事件同步图标，不依赖按钮文字。
- 图标逻辑独立在 `ShopPosView.ViewMode.cs`。标准终端行在加载班次后挂载，刷新时同步状态；当前紧凑 POS 布局复用同一组件。收起后即使班次不可用，恢复入口仍可使用。

详细规则见[业务表单与辅助指导布局规范](../clientapp-business-form-guidelines.md)。

## Windows 与本机后端验收

账号 shjinfo，店铺“山海经信息”，使用已有终端及已有班次，只做查看和视图切换。

| 场景 | 结果 | 截图 |
| --- | --- | --- |
| 完整购物车、私信 | 显示身份顶栏，未使用功能大标题和返回箭头 | [购物车](evidence/context-header-pos/01-cart.png)、[私信](evidence/context-header-pos/02-messages.png) |
| 顶栏三角收起、店名舌签恢复 | 顶栏、TabBar、侧栏共同隐藏和恢复 | [收起](evidence/context-header-pos/03-pos-collapsed.png)、[恢复](evidence/context-header-pos/04-pos-restored.png) |
| 店铺入口码全屏业务弹层 | 顶栏及正文均为“山海经信息”，关闭返回 POS | [弹层](evidence/context-header-pos/05-shop-entry.png)、[返回](evidence/context-header-pos/06-pos-after-entry.png) |
| POS 图标切换 | 展开后显示收拢图标，恢复后显示展开图标；工具区同步变化 | [展开图标](evidence/context-header-pos/07-pos-expand-icon.png)、[收拢图标](evidence/context-header-pos/08-pos-restore-icon.png) |

入口码仅标识公开店铺，不含客户、金额或支付凭据，不代表支付授权。截图来自本机当前工作区；店铺入口码、会员及完整 POS 布局等既有工作尚未在本次提交中整体交付。

## 构建和测试

Windows Debug 构建通过，**0 警告、0 错误**；[收尾构建日志](evidence/context-header-pos/closeout-build.log)。

```powershell
dotnet build src/ClientApp/ClientApp.csproj --no-restore -f net10.0-windows10.0.19041.0 -c Debug -r win-x64 --artifacts-path E:/Codex/artifacts/context-header-windows -p:UseMonoRuntime=false -p:AutoStartLocalBackend=false --nologo
```

收尾相关单测 **38 项通过，0 失败、0 跳过**；[测试日志](evidence/context-header-pos/closeout-tests.log)。

```powershell
dotnet run --project tests/ClientApp.UnitTests/ClientApp.UnitTests.csproj --framework net10.0 --artifacts-path E:/Codex/artifacts/cart-split-tests -p:AutoStartLocalBackend=false -- --filter 'FullyQualifiedName~PosFocusControllerTests|FullyQualifiedName~PageContextHeaderTests|FullyQualifiedName~Preview'
```

新增测试覆盖：身份栏替换功能标题、重复显示不重建、全屏弹层保留原业务承载对象、固定店铺不被覆盖、主动收起不被展开、登录注册排除；真实收起／恢复通知、重复操作不重复通知、业务控件与录入内容保留。同时回归预览相关测试。此前[顶栏 22 项测试](evidence/context-header-pos/header-tests.log)、[状态 5 项测试](evidence/context-header-pos/state-tests.log)、[图标版构建](evidence/context-header-pos/icon-build.log)日志一并保留。测试项目编译期间有既有分析器警告；此处未声称全客户端套件通过。

运行程序：`E:\Codex\artifacts\context-header-windows\bin\ClientApp\debug_net10.0-windows10.0.19041.0_win-x64\ClientApp.exe`，构建源为上述主仓库。

## 范围与保留工作

- [静态页面清单](evidence/context-header-pos/page-inventory.json)来自当前工作区：80 个页面类，26 个默认身份顶栏、38 个工作区顶栏、2 个固定商品店铺顶栏、4 个临时弹窗、8 个开发页面、2 个登录注册页面。此数包含既有未提交页面，仅为配置清查；不是全部路由逐页视觉验收。附[生成脚本](evidence/context-header-pos/audit-context-headers.py)。Android、真机及所有业务操作未在本轮逐项验收。
- 混合文件按具体改动暂存。本次交付公共顶栏、POS 独立视图组件及相关挂载和状态事件，不包含既有购物车／订单整页重排、完整 POS 布局、扫码会员、提货、财务、AI 等未提交工作。新增业务弹层中对原承载对象的适配随其所属功能保留在工作区。
- 地图与品牌改动保留，未纳入提交；登录注册未修改。未正式启用、改账、付款、核销、开关班或安装真机；华为云 443 继续搁置。
- [证据摘要](evidence/context-header-pos/sha256.json)按 Git 保存字节计算；文本采用 LF 换行。
