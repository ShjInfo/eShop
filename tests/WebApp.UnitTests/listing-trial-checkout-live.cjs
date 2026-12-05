const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { createHash } = require('node:crypto');
const { chromium } = require(process.env.ESHOP_TEST_REPAIR_PLAYWRIGHT || 'playwright');

const web = process.env.REPAIR_FIXTURE_WEB;
const output = path.join(process.env.ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS,'web');
const trial = JSON.parse(process.env.LISTING_TRIAL_CASE);

async function run() {
    const browser = await chromium.launch({ executablePath: process.env.ESHOP_TEST_REPAIR_CHROME });
    await fs.mkdir(output,{recursive:true});
    let page;
    try {
        const merchant = await session('merchant');
        await merchant.goto(new URL('/operations/listing-templates?draft=' + trial.draftKey,web).href);
        await merchant.getByRole('link',{name:'预览方卡和详情'}).waitFor();
        await merchant.screenshot({path:path.join(output,'01-editor.png'),fullPage:true});
        await merchant.getByRole('link',{name:'预览方卡和详情'}).click();
        const saved = await digest(merchant,'.draft-preview-card img');
        assert.equal(saved,trial.cover);
        page = await session('customer');
        const entry = new URL(`/demo/listing-trial/${trial.code}/${trial.draftKey}`,web);
        if(trial.quote) entry.searchParams.set('quote',trial.quote);
        await page.goto(entry.href);
        const warning=await page.getByRole("alert").allTextContents();
        assert.equal(warning.length,0,`${entry.pathname}${entry.search}: ${warning.join(" / ")}`);
        assert.equal(await digest(page,'.trial-card img'),saved);
        await page.screenshot({path:path.join(output,'02-square-card.png'),fullPage:true});
        await page.getByRole('link',{name:/查看商品详情/}).click();
        assert.equal(await digest(page,'.trial-main'),saved);
        if(trial.expectedTerms?.length) {
            const terms=await page.locator('.trial-terms').innerText();
            for(const expected of trial.expectedTerms) assert.ok(terms.includes(expected),expected);
        }
        if(trial.code==='G10') await page.getByText('汤底交付：汤面分装',{exact:false}).waitFor();
        if(trial.code==='S21') {
            const terms=await page.locator('.trial-terms').innerText();
            for(const expected of ['第 1 次上门照护','第 2 次上门照护','到访（北京时间）','每次 ¥45.00','逐次验收'])
                assert.ok(terms.includes(expected),expected);
            assert.ok(!terms.includes('测试路'));
        }
        if(trial.code==='S22') {
            const terms=await page.locator('.trial-terms').innerText();
            for(const expected of ['00:00–01:00','01:00–03:00','1 分钟 × ¥12.50','2 分钟 × ¥12.50','逐批验收'])
                assert.ok(terms.includes(expected),expected);
        }
        if(trial.code==='S23') {
            const terms=await page.locator('.trial-terms').innerText();
            for(const expected of ['A01 入口灯箱','A02 收银展示架','¥60.00 × 1','逐点验收'])
                assert.ok(terms.includes(expected),expected);
        }
        if(trial.code==='S24') {
            const terms=await page.locator('.trial-terms').innerText();
            for(const expected of ['第 1 次园艺养护','第 4 次园艺养护','分摊 ¥99.99','分摊 ¥100.02','尾差计入原第四次','逐次验收'])
                assert.ok(terms.includes(expected),expected);
        }
        if(trial.code==='S26') {
            const terms=await page.locator('.trial-terms').innerText();
            for(const expected of ['月度基础费 ¥180.00','本月第 1 次','本月第 2 次','基础费分摊 ¥90.00','客户确认并支付后施工'])
                assert.ok(terms.includes(expected),expected);
        }
        if(trial.code==='S27') {
            const terms=await page.locator('.trial-terms').innerText();
            for(const expected of ['连续 4 天','日价 ¥80.01','第 1 个寄养日','第 4 个寄养日','代接须由客户提前授权','原成交分摊'])
                assert.ok(terms.includes(expected),expected);
        }
        if(trial.code==='G11') {
            await page.getByText('每份件数：12 个',{exact:false}).waitFor();
            await page.getByText('出餐方式：热食',{exact:false}).waitFor();
            await page.getByText('前 11 个各 ¥1.66，第 12 个 ¥1.73',{exact:false}).waitFor();
        }
        if(trial.quantity>1) {
            await page.getByLabel(trial.code==='S29'?'购买件数':'购买盘数').fill(String(trial.quantity));
            await page.getByRole('button',{name:'核对数量和总价'}).click();
            await page.getByText(`购买 ${trial.quantity} ${trial.code==='S29'?'件':'盘'} · 应付 ¥${trial.total.toFixed(2)}`,{exact:true}).waitFor();
            assert.equal(await digest(page,'.trial-main'),saved);
        }
        await page.screenshot({path:path.join(output,'03-detail.png'),fullPage:true});
        if(trial.quote) await page.getByRole('button',{name:trial.code==='S21'?'确认报价并授权照护':'确认本单报价',exact:true}).click();
        await page.getByRole('button',{name:trial.quote?'按报价下单':trial.code==='S29'?'确认洗护下单':trial.code==='S32'?'确认档期并下单':'确认自取下单',exact:true}).click();
        const orderKey=await page.locator('#trial-order').innerText({timeout:12000});
        assert.match(orderKey,/^[0-9a-f-]{36}$/);
        await page.getByRole('link',{name:'打开模拟收银台'}).waitFor();
        assert.equal(await digest(page,'.trial-main'),saved);
        await page.screenshot({path:path.join(output,'04-order.png'),fullPage:true});
        await fs.writeFile(path.join(output,'order.json'),JSON.stringify({draftKey:trial.draftKey,orderKey,expectedRevision:trial.revision,total:trial.total,cover:saved},null,2));
    } catch(error) {
        if(page) {
            await page.screenshot({path:path.join(output,'failure.png'),fullPage:true}).catch(()=>{});
            await fs.writeFile(path.join(output,'failure.txt'),await page.locator('body').innerText().catch(()=>''));
        }
        throw error;
    } finally {
        await browser.close();
    }

    async function session(role) {
        const context=await browser.newContext({viewport:{width:1080,height:900},reducedMotion:'reduce'});
        const login=await context.request.post(new URL('/fixture/session',web).href,{data:{role,key:process.env.REPAIR_FIXTURE_BOOTSTRAP}});
        assert.equal(login.status(),204);
        return context.newPage();
    }
}

async function digest(page,selector) {
    const image=page.locator(selector);
    assert.ok(await image.evaluate(async node=>{await node.decode();return node.naturalWidth>0 && node.naturalHeight>0}));
    const result=await page.request.get(new URL(await image.getAttribute('src'),page.url()).href);
    assert.equal(result.status(),200);
    return createHash('sha256').update(await result.body()).digest('hex');
}

run().catch(error=>{console.error(error.stack);process.exitCode=1;});
