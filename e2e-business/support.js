const { expect, test } = require('@playwright/test');

const required = (...names) => names.filter(name => !String(process.env[name] || '').trim());

/**
 * 三条业务 e2e 都会写入订单/收款/凭证，只能指向一次性或专用测试环境。
 * 缺变量时默认 skip；设置 ESHOP_E2E_REQUIRE=1 时改为失败，供夜间门禁使用。
 */
function requireEnv(...names) {
  const missing = required(...names);
  if (!missing.length) return;
  const message = `缺少业务 e2e 环境变量：${missing.join('、')}`;
  if (process.env.ESHOP_E2E_REQUIRE === '1') throw new Error(message);
  test.skip(true, message);
}

async function login(page, username, password) {
  await page.goto('/');
  const signIn = page.getByRole('link', { name: '登录' }).first();
  if (await signIn.count()) {
    await signIn.click();
  } else {
    await page.goto('/user/login?returnUrl=%2F');
  }
  await page.getByLabel('用户名').fill(username);
  await page.getByLabel('密码').fill(password);
  await page.getByRole('button', { name: '登录' }).click();
  await page.waitForURL(url => !url.pathname.startsWith('/identity'), { timeout: 30000 });
  await expect(page.getByRole('button', { name: '退出登录' })).toBeVisible({ timeout: 30000 });
}

async function fillIfEmpty(locator, value) {
  if (!value) return;
  if (!(await locator.inputValue())) await locator.fill(value);
}

module.exports = { requireEnv, login, fillIfEmpty };
