const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { createHash } = require('node:crypto');
const { chromium } = require(process.env.ESHOP_TEST_REPAIR_PLAYWRIGHT || 'playwright');

const web = process.env.REPAIR_FIXTURE_WEB;
const folder = process.env.ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS;
const key = process.env.LAUNDRY_DRAFT;

async function run() {
    const browser = await chromium.launch({ executablePath: process.env.ESHOP_TEST_REPAIR_CHROME });
    try {
        const merchant = await session('merchant');
        await merchant.goto(new URL('/operations/listing-templates?draft=' + key,web).href);
        await merchant.getByRole('link',{ name:'预览方卡和详情' }).click();
        await merchant.getByRole('link',{ name:'商品详情',exact:true }).click();
        const primary = await photo(merchant, '.draft-preview-detail img');
        const customer = await session('customer');
        await customer.goto(new URL('/demo/piece-laundry/' + key,web).href);
        assert.equal(await photo(customer,'main img'),primary);
        await customer.getByText('¥28.50／件',{exact:true}).waitFor();
        await customer.screenshot({path:path.join(folder,'01-laundry-checkout.png'),fullPage:true});
        await customer.getByLabel('洗护件数').fill('2');
        await customer.getByLabel('交接地点').fill('城北洗护店柜台');
        await customer.getByRole('button',{name:'确认按件下单'}).click();
        await customer.getByText('¥57.00',{exact:true}).waitFor();
        const orderKey=await customer.locator('#laundry-order').innerText();
        assert.match(orderKey,/^[0-9a-f-]{36}$/);
        await customer.getByRole('link',{name:'打开模拟收银台'}).waitFor();
        await customer.screenshot({path:path.join(folder,'02-laundry-unpaid.png'),fullPage:true});
        await fs.writeFile(path.join(folder,'laundry-web-order.json'),JSON.stringify({draft:key,orderKey,primary,units:2,price:28.50,total:57},null,2));
    } finally {
        await browser.close();
    }

    async function session(role) {
        const context=await browser.newContext({viewport:{width:1180,height:850}});
        const login=await context.request.post(new URL('/fixture/session',web).href,{
            data:{role,key:process.env.REPAIR_FIXTURE_BOOTSTRAP}
        });
        assert.equal(login.status(),204);
        return context.newPage();
    }
}

async function photo(page,selector) {
    const image=page.locator(selector);
    assert.ok(await image.evaluate(async node=>{await node.decode();return node.naturalWidth>0}));
    const response=await page.request.get(new URL(await image.getAttribute('src'),page.url()).href);
    assert.equal(response.status(),200);
    return createHash('sha256').update(await response.body()).digest('hex');
}

run().catch(error=>{console.error(error.stack);process.exitCode=1;});
