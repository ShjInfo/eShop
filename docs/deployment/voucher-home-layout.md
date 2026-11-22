# 会计凭证主页布局

2026-11-22，在主仓库 `D:\netmaui\eShop` 修改并使用shjinfo、Windows版与原本机后端验收，按用户要求整理代码和证据提交。

## 布局

- 保留店铺顶栏和经营后台的单一功能标题，正文不再重复显示当前店铺名称。帮助按钮移到“会计凭证”标题旁，支持无显式查询参数的导航入口。
- 正文顶部以一行12号小字显示中文角色及当前写入限制。说明、错误、编辑区和详情为空时不占空间。
- 宽屏将会计月份、凭证状态、来源类型与查询按钮排在同一行。内容宽度不足760时，筛选栏自动换行。
- 列表上方同排显示期间状态与凭证总张数。宽屏表格显示凭证号、日期、来源、摘要、借方金额、贷方金额、状态和查看按钮，整行也可点击。
- 表格内容宽度不足1000时改为分行卡片。摘要没有数据时显示“—”，不伪造原单说明；详情仍显示实际原单资料、问题说明及T型账。
- 页码放在列表底部，翻页按钮靠右；不能翻页时禁用并弱化。此布局仅由凭证页启用，其他财务页面保持原有排列。

## Windows与本机后端验收

运行主仓库 `artifacts/windows-voucher-home-closeout/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe`，进程路径见证据文件。最终构建零警告、零错误，修改文件的`git diff --check`通过。

使用已有shjinfo会话，从经营后台的期初只读问题入口进入凭证页：本店为山海经信息，角色显示店主，期间为2026-11且开放；原凭证VC2026110001，日期2026-11-12，来源手工收款，借贷金额均为100000.0000，状态已过账，共1张凭证。单页的上一页／下一页禁用；本轮没有用多页数据验收翻页。

确认首屏包含状态、完整筛选栏、期间／总数、表格及分页。点击表格行打开原凭证详情，原单说明、时间、附件区和问题说明保留；返回上方点击查询／刷新，详情清除并恢复列表。标题旁帮助可以打开“会计凭证怎么用”，借贷常识仍在帮助内。约620像素宽窗口下筛选栏自动换行，列表变为完整卡片；恢复宽屏后回到表格。最后窗口最大化并停在凭证主页。

操作前后真实店铺快照逐行一致：资金流水与凭证各1条，期初草稿v9，WriteMode=1、InventoryEnabled=false、RowVersion=3，审计记录计数未变。没有提交更正、正式启用、修改原账或调用AI。地图、品牌及其他已有修改保留；华为云443继续搁置。

## 提交核对

本次只收录凭证主页专用布局、状态提示、标题旁帮助，以及此前的[查询区帮助收纳](voucher-query-status.md)记录与截图。导航宿主只收录帮助挂载方法；已有的全局标题隐藏、菜单悬停、费用入口及离开期初确认改动保留未提交。财务基类保留原有默认布局，仅凭证页启用本次紧凑布局。

提交前再次只读核对真实店铺，快照与验收前一致，更正审计记录0条、凭证附件0份。此次整理没有重启客户端或再次执行界面操作；当前业务版仍运行主仓库的已验收收尾版，无需重新启动。本轮为布局调整，使用实际Windows交互验收和构建验证，没有新增镜像式布局单测，也未重跑无关的完整后端套件。

复核快照见 `evidence/voucher-home-layout/commit-shop-readonly.txt`，零业务写入证据见 `commit-no-business-write.txt`，只读SQL见 `shop-snapshot.sql`；文件SHA256清单为 `evidence-sha256.txt`（不包含清单自身）。

## 证据

- [宽屏主页](evidence/voucher-home-layout/01-home-wide.png)
- [点击行打开详情](evidence/voucher-home-layout/02-row-opens-detail.png)
- [标题旁帮助](evidence/voucher-home-layout/03-title-help.png)
- [窄屏换行与卡片](evidence/voucher-home-layout/04-home-narrow.png)
- [最终停留主页](evidence/voucher-home-layout/05-final-home.png)
- [收尾版构建](evidence/voucher-home-layout/windows-closeout-build.txt)、[运行路径](evidence/voucher-home-layout/running-client.json)
- [操作前快照](evidence/voucher-home-layout/shop-before.txt)、[操作后快照](evidence/voucher-home-layout/shop-after.txt)
