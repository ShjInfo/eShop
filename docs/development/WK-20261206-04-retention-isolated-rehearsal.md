# WK-20261206-04 首轮 G01 隔离验证任务书

本轮使用独立测试数据验证首轮 G01 家清纸品固定价实物。测试环境与正式生产隔离。WK19 保留原预发布用途；本轮优先在新建临时 PostgreSQL 和 WebApp 测试宿主中运行，使用合成店铺、顾客、商品和订单。

## 纳入范围

| 工作 | 验收口径 |
| --- | --- |
| G01 交易及库存 | 定向回归库存预占、并发占用和取消释放。库存失效时，标准下单不得留下半成品订单或部分预占。 |
| 按上次清单选购 | 覆盖本人历史订单、涨价、缺货、下架、规格及时段变化。顾客重新确认后才合并可购项，再进入正常下单。 |
| WebApp 串联 | 用试点纸巾样单核对小区服务进度、首单可自提提醒、历史清单恢复与明确提交第二单。换账号后不能读取前一账号的事项、提醒或订单。 |

## 执行结果

2026-12-06（北京时间），按主仓当前构建回归，**5 项通过，0 项跳过**。

- 平台 PostgreSQL 3 项通过。覆盖 50 位合成买家并发预占、取消释放、库存失效时原子拒绝，以及复购清单变更、本人校验和重新确认。临时数据库仅监听回环，测试后已移除容器。
- WebApp 2 项通过。合成纸巾样单覆盖事项处理进度、站内可自提提醒、只读预览、下架商品过滤、确认后合并、明确提交第二单及换号隔离。
- 本机证据保存在 `artifacts/wk-20261206-04-retention-rehearsal`。平台回执为 `wk04-platform.trx`，WebApp 回执为 `wk04-web.trx`。WK19 仅核对既有预发布环境标识，本轮回归在独立测试宿主执行。

### 原生端补验（WK-20261206-05）

2026-12-06（北京时间），Windows 和 Android 各用一笔独立 G01 样单，三项均通过。两端以主仓 Debug 隔离包运行实际 MAUI 订单、复购和购物车页面，账号、店铺、订单、价格和库存由进程内测试接口提供。Android 使用独立的 API 36 x86_64 模拟器和专用应用包。库存及确认结果以页面断言和测试接口请求计数共同核对。

| 验收项 | Windows | Android x86_64 模拟器 |
| --- | --- | --- |
| 缺货拦截 | 通过 | 通过 |
| 复购前重新确认 | 通过 | 通过 |
| 账号隔离 | 通过 | 通过 |

- 全部缺货时加购入口隐藏且禁用。混合清单仅将有货的常规装加入本店购物车。两端分别留存[Windows 全部缺货截图](../../artifacts/acceptance/WK-20261206-05/windows/03-all-sold-out.png)及[Android 全部缺货截图](../../artifacts/acceptance/WK-20261206-05/android-emulator/03-all-sold-out.png)。
- 预览后单价从 ¥15 涨至 ¥16，首次确认被拦截，重新核对未加购。再次确认后购物车仅有一提 ¥16 的常规装。两端各记录两次确认请求、一次加购、零次下单。[Windows 重确认](../../artifacts/acceptance/WK-20261206-05/windows/04-reconfirmation-required.png) · [Windows 购物车](../../artifacts/acceptance/WK-20261206-05/windows/05-cart.png) · [Android 重确认](../../artifacts/acceptance/WK-20261206-05/android-emulator/04-reconfirmation-required.png) · [Android 购物车](../../artifacts/acceptance/WK-20261206-05/android-emulator/05-cart.png)
- 换号后清除旧清单及加购入口，在旧页点击重新核对未发出复购读写请求。[Windows 换号](../../artifacts/acceptance/WK-20261206-05/windows/06-account-switch.png) · [Android 换号](../../artifacts/acceptance/WK-20261206-05/android-emulator/06-account-switch.png)

本机凭据包括两端各六张截图、通过回执、构建日志和运行实例记录。Android 首次在既有模拟器启动未产出回执，最终凭据来自独立模拟器重新安装后的完整运行。[Windows 通过回执](../../artifacts/acceptance/WK-20261206-05/windows/repeat-purchase-passed.txt) · [Windows 构建](../../artifacts/acceptance/WK-20261206-05/windows-build.log) · [Android 通过回执](../../artifacts/acceptance/WK-20261206-05/android-emulator/repeat-purchase-passed.txt) · [Android 构建](../../artifacts/acceptance/WK-20261206-05/android-build.log)

## 排除范围

- 正式环境访问与核对、正式名单和配置填报、任何运行环境的试点开关变更、部署及向真实顾客开放。
- 真实支付、原路退款联验、渠道对账及财务签核。回归所需的付款和履约状态由测试夹具模拟。
- G08 餐饮及其档期、容量和改期场景。
- 第二轮消费日历、券包和签到。

正式开放条件另见[开放验收清单](WK-20261205-55-retention-pilot-opening-checklist.md)。本次测试结果作为隔离回归凭据。
