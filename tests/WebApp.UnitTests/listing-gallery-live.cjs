const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.env.ESHOP_TEST_REPAIR_PLAYWRIGHT || 'playwright');

const web = process.env.REPAIR_FIXTURE_WEB;
const artifacts = process.env.ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS;
const title = '成人手机摄影小班（隔离验收草稿）';

async function run() {
    const browser = await chromium.launch({ executablePath: process.env.ESHOP_TEST_REPAIR_CHROME || undefined });
    try {
        const context = await browser.newContext({ viewport: { width: 1260, height: 930 }, reducedMotion: 'reduce' });
        const login = await context.request.post(new URL('/fixture/session', web).href, {
            data: { role: 'merchant', key: process.env.REPAIR_FIXTURE_BOOTSTRAP }
        });
        assert.equal(login.status(), 204);
        const page = await context.newPage();
        const galleryForm = page.locator('form[action$="/save/gallery"]');
        const pictures = galleryForm.getByRole('radio', { name: '主图' });
        const primary = galleryForm.locator('input[name="Primary"]:checked');
        const templatePage = new URL('/operations/listing-templates', web).href;
        await page.goto(templatePage);
        await page.getByLabel('商品类目').selectOption('S13');
        await page.getByRole('button', { name: '选用模板' }).click();
        await page.getByRole('link', { name: '编辑本店模板图集' }).click();
        await page.getByRole('heading', { name: '模板示例图' }).waitFor();
        assert.equal(await pictures.count(), 0);

        // A distinct stock photo plays the role of the isolated shop's existing cover.
        await page.locator('input[type=file][name=Image]').setInputFiles(path.resolve('src/WebApp/wwwroot/images/demo-consultation-online.png'));
        await page.getByRole('button', { name: '上传图片' }).click();
        await pictures.first().waitFor();
        const originalKey = await primary.inputValue();
        await shot('01-original-primary');

        await page.getByRole('button', { name: '添加到图集' }).click();
        await page.getByText('已添加', { exact: true }).waitFor();
        assert.equal(await pictures.count(), 2);
        assert.equal(await primary.inputValue(), originalKey);
        const sampleKey = await pictures.nth(1).inputValue();
        assert.notEqual(sampleKey, originalKey);
        await shot('02-sample-added-primary-kept');

        await pictures.nth(1).check();
        await page.getByRole('button', { name: '保存图集' }).click();
        await page.getByRole('status').getByText('已保存。').waitFor();
        await page.reload();
        assert.equal(await primary.inputValue(), sampleKey);
        await shot('03-saved-manual-primary');

        await page.getByRole('link', { name: '返回上架编辑' }).click();
        await page.getByLabel('上架名称').fill(title);
        await page.locator('[name="Field.date"]').fill('2026-12-12');
        await page.locator('[name="Field.hours"]').fill('14:00–16:00');
        await page.locator('[name="Field.venue"]').fill('隔离成人技能教室');
        await page.locator('[name="Field.capacity"]').fill('8');
        await page.locator('[name="Field.seat_price"]').fill('128');
        await page.locator('[name="Field.cancel"]').fill('未成班或取消，由原付款渠道退回已收席位费。');
        await page.getByRole('button', { name: '保存服务约定草稿' }).click();
        await page.getByRole('status').getByText('本店草稿已保存。').waitFor();
        const draftKey = new URL(page.url()).searchParams.get('draft');
        assert.ok(draftKey);
        await page.getByRole('link', { name: '编辑草稿图集' }).click();
        await pictures.nth(1).waitFor();
        assert.equal(await pictures.count(), 2);
        assert.equal(await pictures.first().inputValue(), originalKey);
        assert.equal(await pictures.nth(1).inputValue(), sampleKey);
        assert.equal(await primary.inputValue(), sampleKey);
        await shot('04-new-draft-gallery');
        const inherited = await galleryForm.locator('img').evaluateAll(images => images.every(image => image.complete && image.naturalWidth > 0));
        assert.ok(inherited, 'Both inherited images should load through the draft gallery');
        const receipt = { draftKey, originalKey, sampleKey, addedKeptOriginal: true, savedPrimary: sampleKey, inheritedImageOrder: [originalKey, sampleKey] };
        await fs.writeFile(path.join(artifacts, 'listing-gallery-browser.json'), JSON.stringify(receipt, null, 2));
        console.log('PASS initial cover retained, manual cover saved, two images inherited in the same order');

        async function shot(name) {
            await page.locator('.shop-gallery img').evaluateAll(images => Promise.all(images.map(async image => {
                image.loading = 'eager';
                await image.decode();
            })));
            await page.screenshot({ path: path.join(artifacts, `${name}.png`), fullPage: true, animations: 'disabled' });
        }
    } finally {
        await browser.close();
    }
}

run().catch(error => { console.error(error); process.exitCode = 1; });
