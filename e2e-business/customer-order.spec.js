const { test, expect } = require('@playwright/test');
const { requireEnv, login, fillIfEmpty } = require('./support');

test('客户：登录 → 商汇 → 下单 → MockPay 已支付', async ({ page, context }) => {
  requireEnv(
    'ESHOP_E2E_CUSTOMER_USER',
    'ESHOP_E2E_CUSTOMER_PASSWORD',
    'ESHOP_E2E_SHOP_ID',
    'ESHOP_E2E_PRODUCT_ID',
  );

  const shopId = process.env.ESHOP_E2E_SHOP_ID;
  const productId = process.env.ESHOP_E2E_PRODUCT_ID;
  const productName = process.env.ESHOP_E2E_PRODUCT_NAME || '';

  await login(page, process.env.ESHOP_E2E_CUSTOMER_USER, process.env.ESHOP_E2E_CUSTOMER_PASSWORD);

  // 商汇：登录后先确认首页可打开，再进入指定店铺商品。
  // 8444 release lane 的 /?shop=1 当前返回 500（MallCategoryPanel 公开资料读取失败），
  // 因此本用例走商品详情入口；该 500 作为环境缺陷单独记录，不在测试里掩盖。
  await page.goto('/');
  await expect(page).toHaveTitle(/街商汇/);
  await page.goto(`/store/${shopId}/product/${productId}`);

  await expect(page).toHaveURL(new RegExp(`/store/${shopId}/product/${productId}`));
  if (productName) await expect(page.getByRole('heading', { name: productName })).toBeVisible();

  // 直接打开详情时是“商品所属店铺”预览，需先进店建立本店消费上下文。
  const enterShop = page.getByRole('button', { name: '进入商品所属店铺' });
  if (await enterShop.count()) {
    await enterShop.click();
    await page.waitForLoadState();
    // “进店”会回到本店商汇列表；再次打开商品详情，此时已有本店消费上下文。
    await page.goto(`/store/${shopId}/product/${productId}`);
  }
  await page.getByRole('button', { name: '加入购物车' }).click();

  await page.goto('/cart');
  await expect(page.getByRole('heading', { name: '购物车' })).toBeVisible();
  await page.getByRole('link', { name: /核对并下单|结算本店/ }).first().click();

  await expect(page.getByRole('heading', { name: '收货信息' })).toBeVisible();
  await fillIfEmpty(page.getByLabel('收件人'), process.env.ESHOP_E2E_CUSTOMER_RECIPIENT || '业务E2E客户');
  await fillIfEmpty(page.getByLabel('联系电话'), process.env.ESHOP_E2E_CUSTOMER_PHONE || '13800000000');
  await fillIfEmpty(
    page.getByLabel('完整收货地址'),
    process.env.ESHOP_E2E_CUSTOMER_ADDRESS || '业务E2E测试地址 1 号',
  );
  await page.getByRole('button', { name: '核对下单信息' }).click();

  await expect(page.getByRole('button', { name: '确认生成待付款订单' })).toBeVisible();
  await page.getByRole('button', { name: '确认生成待付款订单' }).click();
  await expect(page).toHaveURL(/\/user\/orders\/\d+\/[0-9a-f-]{36}$/);

  const orderUrl = page.url();
  const cashierLink = page.getByRole('link', { name: '前往本单收银台' });
  if (!(await cashierLink.count())) {
    const retryCashier = page.getByRole('button', { name: '重新获取收银台' });
    if (await retryCashier.count()) {
      await retryCashier.click();
      await page.waitForLoadState();
    }
  }
  await expect(cashierLink).toBeVisible();
  const [cashier] = await Promise.all([context.waitForEvent('page'), cashierLink.click()]);
  await cashier.waitForLoadState();
  await cashier.getByRole('button', { name: process.env.ESHOP_E2E_MOCKPAY_SUCCESS || 'Success' }).click();
  await expect(cashier.getByText(/\bpaid\b/i)).toBeVisible();

  // 回调是异步的：回到下单时的订单详情 URL，直到后端显示已支付。
  await expect
    .poll(async () => {
      await page.goto(orderUrl, { waitUntil: 'domcontentloaded' });
      return page.getByText('已支付', { exact: false }).count();
    }, { timeout: 30000, intervals: [1000] })
    .toBeGreaterThan(0);
});
