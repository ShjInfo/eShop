const assert = require('node:assert/strict');
const { createHash } = require('node:crypto');
const fs = require('node:fs/promises');
const path = require('node:path');
const { spawn, spawnSync } = require('node:child_process');
const { chromium } = require(process.env.ESHOP_TEST_REPAIR_PLAYWRIGHT);
const base = new URL(process.env.REPAIR_FIXTURE_WEB);
const key = process.env.REPAIR_FIXTURE_BOOTSTRAP;
const client = process.argv[2] ?? 'web';
const evidence = path.join(process.env.ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS, client);
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
const fixture = async (url, method = 'GET') => {
    const response = await fetch(new URL(url, base), { method, headers: { 'X-Rental-Fixture': key } });
    assert.equal(response.status, 200, await response.clone().text());
    return response.json();
};

async function run(page) {
    const seeded = await fixture('/fixture/rental-orders', 'POST');
    const orderPath = '/demo/rental-orders/' + seeded.key;
    const read = () => fixture('/fixture/rental-orders/' + seeded.key);
    const button = (name) => page.locator(`button[name="Action"][value="${name}"]`);
    let role, view;
    const tokens = new Map();
    async function open(account, mode = '') {
        if (role !== account) {
            const url = new URL(`/fixture/rental-login/${seeded.key}/${account}`, base);
            url.searchParams.set('key', key);
            await page.goto(url.href, { waitUntil: 'domcontentloaded' });
        } else await page.goto(new URL(orderPath, base).href, { waitUntil: 'domcontentloaded' });
        if (mode === 'chat') {
            await page.locator(`a[href="${orderPath}/chat"]`).click();
            await page.waitForURL(url => url.pathname === orderPath + '/chat', { waitUntil: 'domcontentloaded' });
        }
        role = account;
        view = mode;
        const first = page.locator('input[name="__RequestVerificationToken"]').first();
        if (await first.count()) tokens.set(role, await first.inputValue());
    }
    async function act(account, action, options = {}) {
        if (role !== account || view !== (options.view ?? '')) await open(account, options.view);
        const control = button(action);
        const form = control.locator('..');
        if (options.reason) await form.locator('textarea[name=Reason]').fill(options.reason);
        if (options.file && client === 'android') {
            const result = await control.evaluate(async (submit, name) => {
                const fields = new FormData(submit.form);
                fields.set(submit.name, submit.value);
                fields.set('Evidence', new File(['隔离音响验收凭据 · ' + name], name + '.txt', { type: 'text/plain' }));
                const response = await fetch(submit.form.action, { method: 'POST', body: fields });
                return { status: response.status, redirected: response.redirected };
            }, options.file);
            assert.deepEqual(result, { status: 200, redirected: true });
            await open(account);
            return;
        }
        if (options.file) await form.locator('input[type=file]').evaluate((input, name) => {
            const transfer = new DataTransfer();
            transfer.items.add(new File(['隔离音响验收凭据 · ' + name], name + '.txt', { type: 'text/plain' }));
            input.files = transfer.files;
            input.dispatchEvent(new Event('change', { bubbles: true }));
        }, options.file);
        const [response] = await Promise.all([
            page.waitForResponse(reply => new URL(reply.url()).pathname === orderPath + '/actions'),
            client === 'android' ? control.evaluate(submit => {
                document.activeElement?.blur();
                submit.form.requestSubmit(submit);
            }) : control.click()
        ]);
        assert.equal(response.status(), 302, await response.text().catch(() => ''));
        await page.waitForURL(url => url.pathname === orderPath, { waitUntil: 'domcontentloaded' });
        view = '';
    }
    async function reject(account, action, target, reason, status) {
        await open(account);
        const order = await read();
        const response = await page.request.post(new URL(orderPath + '/actions', base).href, {
            maxRedirects: 0,
            form: { Action: action, Revision: String(order.receipts.length), Checklist: target ?? '',
                Reason: reason ?? '', __RequestVerificationToken: tokens.get(account) }
        });
        assert.equal(response.status(), status, await response.text());
    }
    async function shot(file, caption) {
        if (caption) await page.getByText(caption, { exact: false }).first().scrollIntoViewIfNeeded();
        if (client === 'android') {
            assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1),
                file + ' exceeds the Android viewport');
        }
        await page.screenshot({ path: path.join(evidence, file), fullPage: client !== 'android', animations: 'disabled' });
    }
    function frozen(order) {
        assert.equal(order.stage, 4);
        assert.equal(order.agreement.depositCents, 50000);
        assert.equal(order.sandboxRefund, null);
        assert.equal(order.receipts.filter(receipt => /退款申请|退款到账/.test(receipt.type)).length, 0);
    }
    await open('customer');
    await shot('01-signed-order.png');
    await act('customer', 'Pay');
    await act('merchant', 'OpenHandover');
    await act('merchant', 'UploadEvidence', { file: '商家交出' });
    await act('customer', 'UploadEvidence', { file: '客户接收' });
    await act('customer', 'ConfirmChecklist');
    await act('merchant', 'ConfirmChecklist');
    await act('merchant', 'OpenIssueReturn');
    await act('merchant', 'UploadEvidence', { file: '商家归还查验' });
    await act('customer', 'UploadEvidence', { file: '客户归还查验' });
    await act('customer', 'RaiseDispute', { reason: '对押金扣减有异议，请团长独立复核。' });
    await act('merchant', 'UploadRepairEvidence', { file: '维修金额120' });
    await open('reviewer');
    frozen(await read());
    await shot('02-frozen.png', '押金已冻结');
    await act('merchant', 'OpenCancellationWitness', { view: 'chat' });
    let order = await read();
    const witness = order.cancellation.witnessId;
    const witnessHash = order.cancellation.witnessSha256;
    await reject('customer', 'ConfirmCancellationWitness', witness, '0'.repeat(64), 409);
    await act('merchant', 'ConfirmCancellationWitness', { view: 'chat' });
    order = await read();
    frozen(order);
    assert.deepEqual(order.cancellation.witnessConfirmedBy, ['merchant']);
    assert.equal(order.cancellation.evidence, null);
    await open('customer', 'chat');
    await shot('03-one-witness.png', '片段确认 1 / 2');
    await act('customer', 'ConfirmCancellationWitness', { view: 'chat' });
    await act('merchant', 'PrepareCancellationAgreement');
    order = await read();
    assert.equal(order.cancellation.evidence.sha256, witnessHash);
    const version = order.cancellation.agreementId;
    const termsHash = order.cancellation.agreementSha256;
    await reject('customer', 'ConfirmCancellationAgreement', witness, termsHash, 409);
    await reject('customer', 'ConfirmCancellationAgreement', version, '0'.repeat(64), 409);
    await act('merchant', 'ConfirmCancellationAgreement');
    await reject('reviewer', 'ResolveWitnessedReturn', version, '尚未双方确认，尝试提前复核', 409);
    frozen(await read());
    await open('customer');
    await shot('04-one-agreement.png', '确认 1 / 2');
    await act('customer', 'ConfirmCancellationAgreement');
    await reject('merchant', 'ResolveWitnessedReturn', version, '参与者不能代复核', 403);
    await reject('reviewer', 'ResolveReview', order.returnChecklist.id, '不能绕过补充协议复核', 409);
    order = await read();
    frozen(order);
    assert.deepEqual(order.cancellation.agreementConfirmedBy, ['merchant', 'customer']);
    await open('reviewer');
    await shot('05-reviewer.png', '归还争议退款补充协议');
    const attachment = await page.request.get(new URL(orderPath + '/evidence/' + witness, base).href);
    assert.equal(attachment.status(), 200);
    const witnessed = await attachment.body();
    assert.equal(require('node:crypto').createHash('sha256').update(witnessed).digest('hex').toUpperCase(), witnessHash);
    await act('reviewer', 'ResolveWitnessedReturn', { reason: '独立核对归还清单与维修凭据，逾期30元、维修120元，按双方确认版本退350元。' });
    const settled = await read();
    const refund = settled.sandboxRefund;
    assert.equal(refund.amountCents, 35000);
    assert.equal(refund.paymentId, settled.sandboxPayment.paymentId);
    assert.equal(settled.receipts.filter(receipt => receipt.type === '原路退款到账').length, 1);
    await act('reviewer', 'RetrySandbox');
    await act('reviewer', 'RetrySandbox');
    await reject('reviewer', 'ResolveWitnessedReturn', version, '再次提交同一复核', 409);
    const replayed = await read();
    assert.deepEqual(replayed.sandboxRefund, refund);
    assert.equal(replayed.receipts.filter(receipt => receipt.type === '原路退款申请').length, 1);
    assert.equal(replayed.receipts.filter(receipt => receipt.type === '原路退款到账').length, 1);
    assert.equal(replayed.agreement.text, order.agreement.text);
    await open('customer');
    await shot('06-original-channel-refund.png', '押金已原路退回');
    await fs.writeFile(path.join(evidence, 'witness.txt'), witnessed);
    await fs.writeFile(path.join(evidence, 'receipt.json'), JSON.stringify(replayed, null, 2));
    console.log(client, seeded.number, witness, version, refund.refundId);
}

async function main(journey=run) {
    assert.equal(base.hostname, '127.0.0.1');
    await fs.mkdir(evidence, { recursive: true });
    if (client === 'web') {
        if (process.env.ESHOP_ORDER_WITNESS_REAL_DEVICES==='1') {
            const context=await chromium.launchPersistentContext(path.join(evidence,'paired-customer'),{
                executablePath:process.env.ESHOP_TEST_REPAIR_CHROME,headless:true,viewport:{width:1120,height:900}
            });
            try { await journey(context.pages()[0],client,evidence); }
            finally { await context.close(); }
            return;
        }
        const browser = await chromium.launch({ executablePath: process.env.ESHOP_TEST_REPAIR_CHROME, headless: true });
        try { await journey(await browser.newPage({ viewport: { width: 1120, height: 900 }, reducedMotion: 'reduce' }),client,evidence); }
        finally { await browser.close(); }
        return;
    }
    const port = client === 'windows' ? 42687 : 42688;
    const androidBrowser = client==='android'&&process.env.ESHOP_ORDER_WITNESS_ANDROID_BROWSER==='1';
    const config = [base.href, 'rental-fixture', 'rental-witness'].join('\n');
    const packageId = 'cn.jieshanghui.app.listingacceptance';
    const adbRun = (args, extra) => spawnSync(process.env.ESHOP_TEST_LISTING_ADB,
        ['-s', process.env.ESHOP_TEST_LISTING_DEVICE, ...args],
        { encoding: 'utf8', windowsHide: true, timeout: 240000, ...extra });
    const adb = (args, extra) => {
        const res = adbRun(args, extra);
        assert.equal(res.status, 0, res.stderr || res.error?.message || res.stdout || args.join(' '));
        return res.stdout.trim();
    };
    let app;
    try {
        if (client === 'windows') {
            const configPath = path.join(evidence, 'fixture.txt');
            await fs.writeFile(configPath, config);
            const exe = process.env.ESHOP_TEST_LISTING_WINDOWS_EXE;
            app = spawn(exe, [], { cwd: path.dirname(exe), env: { ...process.env,
                ESHOP_LISTING_NATIVE_CONFIG: configPath, ESHOP_LISTING_NATIVE_OUTPUT: evidence,
                ESHOP_RENTAL_WEBVIEW_DEBUG_PORT: String(port) } });
        } else if(androidBrowser) {
            adb(['reverse','tcp:'+base.port,'tcp:'+base.port]);
            adb(['shell','input','keyevent','KEYCODE_WAKEUP']);
            adb(['shell','wm','dismiss-keyguard']);
            adb(['shell','am','start','-a','android.intent.action.VIEW','-d',new URL('/fixture/ready',base).href,'com.android.chrome']);
            adb(['forward','tcp:'+port,'localabstract:chrome_devtools_remote']);
        } else {
            const apk=process.env.ESHOP_TEST_LISTING_ANDROID_APK;
            const installed=adbRun(['shell','pm','path',packageId],{timeout:5000}).stdout?.trim().split(/\r?\n/)[0];
            const actual=installed?.startsWith('package:')
                ? adbRun(['shell','sha256sum',installed.slice(8)],{timeout:15000}).stdout?.trim().split(' ')[0]
                : null;
            const expected=createHash('sha256').update(await fs.readFile(apk)).digest('hex');
            if(actual!==expected)adb(['install','--no-streaming','-r',apk]);
            if(process.env.ESHOP_ORDER_WITNESS_REAL_DEVICES!=='1' || process.env.OW_SCENARIO==='S25')
                adb(['shell', 'pm', 'clear', packageId]);
            adb(['reverse', 'tcp:' + base.port, 'tcp:' + base.port]);
            adb(['shell', `run-as ${packageId} sh -c 'mkdir -p files && cat > files/listing-fixture.txt'`], { input: config });
            const activity = adb(['shell','cmd','package','resolve-activity','--brief','-a','android.intent.action.MAIN',
                '-c','android.intent.category.LAUNCHER',packageId]).split(/\r?\n/).at(-1);
            adb(['shell', 'input', 'keyevent', 'KEYCODE_WAKEUP']);
            adb(['shell', 'wm', 'dismiss-keyguard']);
            let pid;
            for(let attempt=0;attempt<90;attempt++) {
                pid=adbRun(['shell','pidof',packageId],{timeout:4000}).stdout?.trim().split(' ')[0];
                if(pid) {
                    const sockets=adbRun(['shell','cat','/proc/net/unix'],{timeout:4000}).stdout ?? '';
                    if(sockets.includes('webview_devtools_remote_'+pid))break;
                }
                else if(attempt%20===0)adb(['shell','am','start','-n',activity]);
                await wait(800);
            }
            pid ??= '';
            assert.match(pid, /^\d+$/);
            adb(['forward', 'tcp:' + port, 'localabstract:webview_devtools_remote_' + pid]);
        }
        let browser;
        for (let attempt = 0; attempt < 12 && !browser; attempt++) {
            try { browser = await chromium.connectOverCDP(`http://127.0.0.1:${port}`, { timeout: 5000 }); }
            catch { await wait(700); }
        }
        assert.ok(browser, client + ' WebView did not start: ' +
            await fs.readFile(path.join(evidence, 'webview-startup.txt'), 'utf8').catch(() => ''));
        const context=browser.contexts()[0];
        let page=context.pages()[0];
        if(androidBrowser) {
            for(let attempt=0;attempt<50;attempt++) {
                page=context.pages().find(item=>item.url().startsWith(base.origin));
                if(page)break;
                await wait(800);
            }
        }
        assert.ok(page);
        if(client==='android')page.setDefaultTimeout(60000);
        await page.waitForURL(new URL('/fixture/ready', base).href, { waitUntil:'commit', timeout:45000 });
        await journey(page,client,evidence);
        if(androidBrowser)await page.close();
        await browser.close();
    } finally {
        if (app) app.kill();
        if (client === 'android') {
            const commands=[['forward','--remove','tcp:' + port], ['reverse','--remove','tcp:' + base.port]];
            if(!androidBrowser)commands.push(['shell','am','force-stop',packageId]);
            if(!androidBrowser&&(process.env.ESHOP_ORDER_WITNESS_REAL_DEVICES!=='1' || process.env.OW_SCENARIO==='S04'))
                commands.push(['shell','pm','clear',packageId]);
            for (const command of commands) {
                try { adb(command); } catch { }
            }
        }
    }
}
if(require.main===module)main().catch(error => { console.error(error); process.exitCode = 1; });
module.exports = { main };
