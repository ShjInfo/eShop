const { test, expect } = require('@playwright/test');
const { requireEnv, login } = require('./support');

test('平台财务：凭证录入 → 过账', async ({ page }) => {
  requireEnv(
    'ESHOP_E2E_ADMIN_USER',
    'ESHOP_E2E_ADMIN_PASSWORD',
    'ESHOP_E2E_FINANCE_MONTH',
    'ESHOP_E2E_FINANCE_DEBIT_ACCOUNT',
    'ESHOP_E2E_FINANCE_CREDIT_ACCOUNT',
    'ESHOP_E2E_FINANCE_AMOUNT',
  );
  test.slow();

  const month = process.env.ESHOP_E2E_FINANCE_MONTH;
  const amount = String(process.env.ESHOP_E2E_FINANCE_AMOUNT);

  await login(page, process.env.ESHOP_E2E_ADMIN_USER, process.env.ESHOP_E2E_ADMIN_PASSWORD);
  await page.goto(`/maintenance/platform-finance/journal?month=${month}`);

  // 只有平台管理员、已开账且未关账的期间才会出现填制表单。
  if (!(await page.locator('#new-voucher form[data-voucher-form]').count())) {
    test.skip(true, '平台账套未开账/期间已关账，或当前账号不是平台管理员。');
  }

  await page.getByRole('link', { name: '通用凭证' }).click();
  const form = page.locator('#new-voucher form[data-voucher-form]');
  await expect(form).toBeVisible();

  await form.locator('input[name="Account0"]').fill(process.env.ESHOP_E2E_FINANCE_DEBIT_ACCOUNT);
  await form.locator('input[name="Account1"]').fill(process.env.ESHOP_E2E_FINANCE_CREDIT_ACCOUNT);
  await form.locator('input[name="Debit0"]').fill(amount);
  await form.locator('input[name="Credit1"]').fill(amount);
  await form
    .locator('input[name="Summary"]')
    .fill(process.env.ESHOP_E2E_FINANCE_SUMMARY || '业务E2E测试凭证');
  await form
    .locator('input[name="SourceReference"]')
    .fill(process.env.ESHOP_E2E_FINANCE_REFERENCE || 'E2E-BANK-20261209-001');

  const bank = form.locator('select[name="Bank0"]');
  if ((await bank.count()) && (await bank.locator('option').count()) > 1) {
    await bank.selectOption({ index: 1 });
  }

  await form.getByRole('button', { name: '过账' }).click();

  const alert = page.locator('[role="alert"]');
  if (await alert.count()) {
    const text = await alert.first().innerText();
    if (text.trim()) throw new Error(`过账失败：${text.trim()}`);
  }
  await expect(page.getByText('已过账', { exact: false }).first()).toBeVisible({ timeout: 30000 });
});
