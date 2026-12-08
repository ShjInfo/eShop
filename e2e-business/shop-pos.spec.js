const { test, expect } = require('@playwright/test');
const { requireEnv, login } = require('./support');

test('店主：工作台 → POS → 收款登记', async ({ page }) => {
  requireEnv('ESHOP_E2E_OWNER_USER', 'ESHOP_E2E_OWNER_PASSWORD');

  await login(page, process.env.ESHOP_E2E_OWNER_USER, process.env.ESHOP_E2E_OWNER_PASSWORD);
  await page.goto('/operations/work/pos');

  const workspace = page.locator('[data-pos-workspace]');
  await expect(workspace).toBeVisible();
  test.skip(
    (await workspace.getAttribute('data-can-sell')) !== 'true' ||
      !(await workspace.getAttribute('data-shift-id')),
    'POS 前置条件不满足：需要已配置收银台、已开班、处于可销售状态。',
  );

  const products = page.locator('[data-pos-product]');
  test.skip((await products.count()) === 0, 'POS 没有可售商品；请先准备测试店铺商品与库存。');

  await products.first().click();
  await expect(page.locator('[data-pos-pay]')).toBeEnabled();
  await page.locator('[data-pos-pay]').click();
  await expect(page.locator('[data-pos-payment]')).toBeVisible();

  const estimate = (await page.locator('[data-pos-estimate]').innerText()).replace(/[^\d.]/g, '');
  await page.locator('select[name="body.tender.method"]').selectOption('BankCard');
  await page
    .locator('input[name="body.tender.received"]')
    .fill(process.env.ESHOP_E2E_POS_RECEIVED || estimate || '1');
  await page.locator('input[name="body.tender.reference"]').fill('E2E-BANKCARD-001');

  await page.locator('[data-pos-quote-button]').click();
  await page.locator('[data-pos-confirmed]').check();
  await expect(page.locator('[data-pos-confirm]')).toBeEnabled({ timeout: 30000 });
  await page.locator('[data-pos-confirm]').click();

  await expect(page.locator('[data-pos-message]')).toContainText('本单已登记销售', { timeout: 30000 });
  await expect(page.locator('[data-pos-last-receipt]')).toContainText(/小票|下载/);
});
