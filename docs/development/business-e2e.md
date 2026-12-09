# 业务 E2E：三条主链路

本目录是业务级 Playwright 套件，覆盖评审材料 P1 要求的三个场景：

| 文件 | 场景 | 关键断言 |
| --- | --- | --- |
| `customer-order.spec.js` | 登录 → 商汇 → 商品详情 → 购物车 → 下单 → MockPay | 订单详情出现“已支付” |
| `shop-pos.spec.js` | 店主工作台 → POS → 加购 → 核对金额 → 确认到账 | POS 提示“本单已登记销售”，出现小票链接 |
| `platform-finance.spec.js` | 平台财务 → 记账凭证 → 录入 → 过账 | 页面出现“已过账” |

## 适用环境

三条链路都会**真实写入**订单、收款和会计凭证，只能指向一次性或专用测试环境，禁止指向正式生产。

推荐目标：

- 预发布 release lane（与生产同版本镜像）；
- 或 CI 临时起的隔离栈（独立库、独立卷、独立 MockPay）。

套件不启动应用、不播种数据：测试数据由环境准备，测试只做业务操作。

## 本项目预发布入口

| 通道 | URL | 说明 |
| --- | --- | --- |
| release lane | `https://172.25.66.160:8444` | 与 `prod-2026.12.06` 同版本镜像；3 家店；MockPay 5681 |
| pilot lane | `https://172.25.66.160` | pilot 数据；1 家店；MockPay 5680 |

两套都是自签 IP 证书（Nginx `server_name _`、证书 SAN 只有 IP），没有域名；`ignoreHTTPSErrors` 已开启。
本地账号配置写在 `e2e-business/.env`（被 `.gitignore` 忽略），配置加载由 `playwright.business.config.js` 的 dotenv 完成。

## 2026-12-09 首轮实跑阻塞（8444）

- 客户：`/?shop=1` 返回 500（`MallCategoryPanel` 公开资料读取失败）；商品详情点“进店”POST `/context/shop` 返回 403（`browseShops` 不含该店）。
- 店主：`pilot01` 只有 `Registered`，没有 `ShopAdministrator`；POS 页面提示“当前账号没有本店经营权限”，且没有班次。
- 财务：`admin` 登录成功，但记账凭证页没有 `#new-voucher` 表单（账套未开账/关账）。
- 443 pilot lane：新上下文登录报“登录页面已失效”，待单独排查。

在这些前置修复前，三条用例会失败或跳过；`--list` 通过不代表业务通过。

## 环境变量

| 变量 | 必填 | 说明 |
| --- | --- | --- |
| `ESHOP_E2E_BASE_URL` | 否 | 入口，默认 `http://localhost:5045`；预发布填对应 URL |
| `ESHOP_E2E_CUSTOMER_USER` / `_PASSWORD` | 客户链路 | 普通客户账号，已有可用收货信息或允许手工填写 |
| `ESHOP_E2E_SHOP_ID` | 客户链路 | 消费店铺 ID |
| `ESHOP_E2E_PRODUCT_ID` | 客户链路 | 已上架、有库存、可在线收银的商品 ID |
| `ESHOP_E2E_PRODUCT_NAME` | 否 | 只用于页面文案断言 |
| `ESHOP_E2E_CUSTOMER_RECIPIENT` / `_PHONE` / `_ADDRESS` | 否 | 账号没有默认地址时的回填值 |
| `ESHOP_E2E_OWNER_USER` / `_PASSWORD` | POS 链路 | 店主账号，登录后默认进入本店经营上下文 |
| `ESHOP_E2E_POS_RECEIVED` | 否 | POS 实收金额；缺省取页面预估额 |
| `ESHOP_E2E_ADMIN_USER` / `_PASSWORD` | 财务链路 | 平台管理员账号 |
| `ESHOP_E2E_FINANCE_MONTH` | 财务链路 | 已开账、未关账的会计期间，如 `2026-12` |
| `ESHOP_E2E_FINANCE_DEBIT_ACCOUNT` / `_CREDIT_ACCOUNT` | 财务链路 | 有效科目编码，如 `1002` / `4001` |
| `ESHOP_E2E_FINANCE_AMOUNT` | 财务链路 | 借贷金额，正数 |
| `ESHOP_E2E_FINANCE_SUMMARY` | 否 | 凭证摘要，默认“业务E2E测试凭证” |
| `ESHOP_E2E_MOCKPAY_SUCCESS` | 否 | MockPay 成功按钮文案，默认 `Success` |
| `ESHOP_E2E_REQUIRE` | 否 | 设为 `1` 时缺变量直接失败；默认缺变量跳过 |

## 前置数据

1. **客户链路**：店铺已配置在线收银台，MockPay 可从测试机访问；客户账号已登录过至少一次；商品有库存且无需必选规格（或默认已选）。
2. **POS 链路**：店主已绑定店铺；已配置收银台；**已开班**；店铺处于可销售状态；至少一件可售商品。
3. **财务链路**：平台账套已开账；目标期间未关账；至少一个银行账户；科目编码有效；管理员具备 `PlatformAdministrators` 角色。

缺少任一前置时，对应测试会带原因跳过，不会伪装通过。

## 运行

```powershell
npm ci
npx playwright install chromium

# 指向专用测试环境；不要把生产地址写进脚本
$env:ESHOP_E2E_BASE_URL = 'https://<test-host>'
$env:ESHOP_E2E_CUSTOMER_USER = '<customer>'
$env:ESHOP_E2E_CUSTOMER_PASSWORD = '<password>'
$env:ESHOP_E2E_SHOP_ID = '1'
$env:ESHOP_E2E_PRODUCT_ID = '1'
# ... 其余变量见上表

npm run test:e2e:business
```

单独跑一条：

```powershell
npx playwright test --config=playwright.business.config.js customer-order
```

夜间门禁建议设置 `ESHOP_E2E_REQUIRE=1`，缺数据直接失败，避免“全部跳过”造成假绿。

## CI 门禁

独立 workflow：

```text
.github/workflows/business-e2e.yml
```

只支持 `workflow_dispatch`，默认指向：

```text
https://172.25.66.160:8444
```

运行时选分支 `fix/clientapp-release-build`，不要在 `main` 上跑旧代码。

### 必配 Repository secrets

```text
ESHOP_E2E_CUSTOMER_USER / ESHOP_E2E_CUSTOMER_PASSWORD
ESHOP_E2E_SHOP_ID / ESHOP_E2E_PRODUCT_ID
ESHOP_E2E_PRODUCT_NAME（可选）
ESHOP_E2E_CUSTOMER_RECIPIENT / PHONE / ADDRESS（可选）
ESHOP_E2E_OWNER_USER / ESHOP_E2E_OWNER_PASSWORD
ESHOP_E2E_POS_RECEIVED（可选）
ESHOP_E2E_ADMIN_USER / ESHOP_E2E_ADMIN_PASSWORD
ESHOP_E2E_FINANCE_MONTH
ESHOP_E2E_FINANCE_DEBIT_ACCOUNT / CREDIT_ACCOUNT
ESHOP_E2E_FINANCE_AMOUNT
ESHOP_E2E_FINANCE_SUMMARY（可选）
ESHOP_E2E_MOCKPAY_BASE
ESHOP_E2E_MOCKPAY_SUCCESS（可选）
ESHOP_E2E_CHANNEL（可选）
```

workflow 强制：

```text
ESHOP_E2E_REQUIRE=1
```

缺变量或前置数据会直接失败，不会“全部跳过”假绿。

### 前置

- stage 已部署同一 release；
- 店铺可购买、POS 已开班、财务期间未关账；
- MockPay 可从 GitHub Runner 访问；
- **不要把 base_url 指向生产**；三条用例会真实写入订单、销售和凭证。

报告失败时上传 `business-e2e-report`（Playwright HTML + trace/screenshot），保留 14 天。

## 与现有 e2e 的关系

- `playwright.config.ts` 仍只跑上游浏览/购物车/结账三条，不包含本目录；
- 本套件使用独立配置 `playwright.business.config.js` 与 `e2e-business/`，避免改变现有 PR 行为；
- 报告输出到 `playwright-report/business`（已在 `.gitignore` 的 `playwright-report/` 下）。

## 限制

- 不做数据清理：测试产生的订单/销售/凭证应随一次性环境销毁；若在共享测试环境运行，需另行约定清理窗口。
- 财务链路依赖账套状态；如果测试环境没有开账，只会跳过，不代表过账逻辑已验证。
- POS 链路依赖“已开班”；套件不代替真实收银硬件、扫码枪或小票打印验收。
- MockPay 成功回调是异步的，客户链路用轮询刷新订单详情，最长等待 30 秒。
