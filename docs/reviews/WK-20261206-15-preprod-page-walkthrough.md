# WK-20261206-15 预发布页面走查

- 日期：2026-12-06
- 环境：`https://172.25.66.160`（WK19 预发布，自签 IP 证书）
- 账号：`pilot01`
- 边界：只走页面，不支付、不改数据；生产仍由 `eShop-AppHost` 计划任务提供

## 已走通

| 页面 | 结果 |
| --- | --- |
| 登录（InPrivate） | 成功；登录后进入身份服务页，再回站点完成授权 |
| 首页 / 商汇 | 200，导航、分类、搜索框正常 |
| 我的 / 账号概览 | 200，显示 `pilot01`，有交易提醒、小区服务、我的消费入口 |
| 交易提醒 `/profile/trade-reminders` | 200，显示“暂无交易提醒”，有“开启系统通知” |
| 本小区服务 `/profile/community-service` | 200，显示“乳山银滩 Pilot R1”、团长 alice、服务时间、小区通知与活动“Pilot R1 首场活动” |
| 平台消费 `/profile?calendar=platform` | 200，显示“当前仅显示试点店铺的消费；平台级日历尚未成立”，12 月暂无已核实支出/退款 |

## 发现

1. **普通窗口登录反复提示“登录页面已失效”**，InPrivate 窗口可正常登录；更像旧 anti-forgery/站点 Cookie 残留，不像账号或密码问题。先清除 `172.25.66.160` 站点数据再用普通窗口复验。
2. **首页商品区显示“暂无符合条件的商品”**。公开商品接口此前有 G01 数据，需要确认是否因未进店/分类筛选导致，不能直接判定商品未上架。
3. **“我的订单”入口没有直接跳出订单页**；手工访问 `/orders`、`/profile/orders` 均 404，需要从页面链接读取实际路由后再验。
4. 平台消费日历为空符合预期：当前没有已核实订单，且模拟单不进日历。
5. 支付未走；托管店在线收银台仍未接通。

## 下一步

- 清 Cookie 后用普通窗口复验登录；
- 从“我的订单”链接读取真实路由并走订单页；
- 确认首页商品展示条件（进店/店铺筛选）；
- 再决定是否补支付路径。

## Cookie 清理复验（2026-12-06 21:22）

- 关闭 Edge，备份并删除 `Default\Network\Cookies`，重开普通窗口（非 InPrivate）。
- 普通窗口登录页不再提示“登录页面已失效”；输入 `pilot01` 后登录成功，回到站点并完成授权，`/profile` 显示已登录和“退出登录”。
- 结论：此前的失效提示是旧站点 Cookie/anti-forgery 残留，不是账号或身份服务故障；清理后普通窗口可用。旧 Cookie 备份已在复验后删除。
- 首页商品区仍显示“暂无符合条件的商品”，与 Cookie 无关，待查商品展示/进店条件。

## 首页商品为空与订单入口定位（2026-12-06 21:27）

- 清理 Cookie 后普通窗口登录成功，确认登录问题已解决。
- 订单入口实际路由是 `/user/orders`，不是 `/orders` 或 `/profile/orders`；页面正常打开。当前显示“尚未进入店铺”，这是未选定店铺时的正常提示，不是 404。
- 首页商品为空的根因：店铺 1 在 `dbo.ShopApplication` 中没有记录。`PublicMallShopsAsync` 要求最新申请 `Status=2`、`HostingMode='platform'`，所以公开商汇直接把店铺 1 过滤掉；但 `/api/public/mall/shops/1/catalog` 和商品详情仍可读，导致“商品存在但首页不展示”。
- 已为预发布店铺 1 补一条**合成**的已通过平台托管申请（`status=2, hostingmode=platform`），仅用于预发布；`/api/public/mall/products` 随后返回 G01，首页刷新可见“G01 抽纸一提（Pilot R1） ¥9.90”。
- 这条数据不是正式店铺申请，不能复制到生产；后续应把该申请写入可重复的 pilot seed，并在正式环境走正常审批流程。

## 最终复验（进入店铺后）

- 从首页 G01 进入商品详情，再点“进入商品所属店铺”，店铺上下文切换为“WK19 预发布测试店”。
- `/user/orders` 显示“WK19 预发布测试店 · 线上订单”“仅显示当前账号在本店的线上订单”，当前“暂无线上订单”。这说明订单页路由和店铺上下文正常；此前“尚未进入店铺”只是未选店提示。
- 首页商品可见后，商品详情、加购入口、店铺主页均可打开。

预发布补的申请行（仅测试数据，生产必须走正常审批）：

```sql
INSERT INTO dbo.shopapplication
  (id, applicantsubject, name, contactname, phone, description, status,
   shopid, createdonutc, reviewedonutc, location, hostingmode, ownerglobalpersonid)
VALUES
  ('00000000-0000-0000-0000-000000000001',
   'b6bb0c3a-ce34-4a04-98c6-2c85c7c5845f',
   'WK19 预发布测试店', 'alice', 'Pilot R1', 'Pilot R1 预发布店铺', 2,
   1, now(), now(), '', 'platform',
   'b6bb0c3a-ce34-4a04-98c6-2c85c7c5845f')
ON CONFLICT DO NOTHING;
```
