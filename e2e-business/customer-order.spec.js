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

  // 商汇：按店铺进入，定位到指定商品；再进入详情加购。
  await page.goto(`/?shop=${shopId}`);
  const card = page.locator(`.mall-product-card a[href*="/product/${productId}"]`).first();
  await expect(card).toBeVisible();
  if (productName) await expect(card).toContainText(productName);
  await card.click();

  await expect(page).toHaveURL(new RegExp(`/store/${shopId}/product/${productId}`));
  await page.getByRole('button', { name: '加入购物车' }).click();

  await page.goto('/cart');
  await expect(page.getByRole('heading', { name: '购物车' })).toBeVisible();
  await page.getByRole('link', { name: '核对并下单' }).click();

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

  const cashierLink = page.getByRole('link', { name: '前往本单收银台' });
  await expect(cashierLink).toBeVisible();
  const [cashier] = await Promise.all([context.waitForEvent('page'), cashierLink.click()]);
  await cashier.waitForLoadState();
  await cashier.getByRole('button', { name: process.env.ESHOP_E2E_MOCKPAY_SUCCESS || 'Success' }).click();
  await expect(cashier.getByText(/\bpaid\b/i)).toBeVisible();

  // 回调是异步的：刷新订单详情，直到后端显示已支付。
  await expect
    .poll(async () => {
      await page.reload();
      return page.getByText('已支付', { exact: false }).count();
    }, { timeout: 30000 })
    .toBeGreaterThan(0);
});
