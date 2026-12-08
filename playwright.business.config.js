const { defineConfig, devices } = require('@playwright/test');

/**
 * 业务 e2e：客户下单、店主 POS、平台财务凭证。
 *
 * 不使用 webServer：三条链路需要已开账的测试账套、店铺/收银台/班次与 MockPay，
 * 由运行者按 docs/development/business-e2e.md 启动专用环境。
 */
module.exports = defineConfig({
  testDir: './e2e-business',
  fullyParallel: false,
  workers: 1,
  timeout: 120000,
  expect: { timeout: 15000 },
  forbidOnly: !!process.env.CI,
  retries: process.env.CI ? 1 : 0,
  reporter: [
    ['list'],
    ['html', { outputFolder: 'playwright-report/business', open: 'never' }],
  ],
  use: {
    baseURL: process.env.ESHOP_E2E_BASE_URL || 'http://localhost:5045',
    ignoreHTTPSErrors: true,
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    video: 'off',
    ...devices['Desktop Chrome'],
  },
});
