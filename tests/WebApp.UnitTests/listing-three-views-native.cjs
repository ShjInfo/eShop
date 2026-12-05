const assert = require('node:assert/strict');
const { spawn, spawnSync } = require('node:child_process');
const fs = require('node:fs/promises');
const path = require('node:path');

const artifacts = process.env.ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS;
const adb = process.env.ESHOP_TEST_LISTING_ADB;
const device = process.env.ESHOP_TEST_LISTING_DEVICE;
const packageId = 'cn.jieshanghui.app.listingacceptance';
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));

function adbCommand(args, options) {
    return spawnSync(adb, ['-s', device, ...args], { encoding: 'utf8', windowsHide: true, timeout: 60000, ...options });
}

function runAdb(args, options) {
    const result = adbCommand(args, options);
    assert.equal(result.status, 0, result.stderr || result.error?.message);
    return result.stdout.trim();
}

async function waitFor(result, time, platform) {
    const end = Date.now() + time;
    while (Date.now() < end) {
        const state = await result();
        if (state === 'PASS') return;
        if (state) throw new Error(`${platform}: ${state}`);
        await delay(900);
    }
    throw new Error(`${platform} acceptance did not produce a final receipt`);
}

async function run() {
    const cases = JSON.parse(await fs.readFile(path.join(artifacts, 'web-receipts.json'), 'utf8'));
    const selected = new Set((process.env.ESHOP_TEST_LISTING_PLATFORMS ?? 'windows,android').split(','));
    const endpoint = new URL(process.env.LISTING_FIXTURE_API);
    assert.equal(endpoint.hostname, '127.0.0.1');
    function fixtureData(platform) {
        if (process.env.LISTING_FIXTURE_INFORMATION_NATIVE) {
            const [visitor, key, grants] = process.env.LISTING_FIXTURE_INFORMATION_NATIVE.split('|');
            const region = platform === 'windows' ? '440305' : '370202';
            return [endpoint.href, process.env.LISTING_FIXTURE_TOKEN, ['information', visitor, key, region, grants].join('|')].join('\n');
        }
        const drafts = cases.map(item => item.fulfillment
            ? ['fulfillment',item.code,item.fulfillment.normal,item.fulfillment.missing,process.env.LISTING_FIXTURE_CUSTOMER,item.fulfillment.photo,
                item.fulfillment.timed ? Buffer.from(JSON.stringify(item.fulfillment.timed)).toString('base64') : ''].join('|')
            : item.trial
            ? [item.code,item.draftKey,item.templateVersion,item.second,'trial',item.trial[platform] || '',process.env.LISTING_FIXTURE_CUSTOMER,item.quantity ?? 1].join('|')
            : Number.isInteger(item.templateVersion)
                ? [item.code, item.draftKey, item.templateVersion, item.second, ...(item.agreementLabel ? [item.agreementLabel] : [])].join('|')
                : `${item.code}|${item.draftKey}`);
        return [endpoint.href, process.env.LISTING_FIXTURE_TOKEN, ...drafts].join('\n');
    }
    const config = path.join(await fs.mkdtemp(path.join(process.env.TEMP, 'eshop-listing-')), 'fixture.txt');
    await fs.writeFile(config, fixtureData('windows'));
    try {
        const windows = path.join(artifacts, 'windows');
        if (selected.has('windows')) {
        await fs.mkdir(windows, { recursive: true });
        const exe = process.env.ESHOP_TEST_LISTING_WINDOWS_EXE;
        const app = spawn(exe, [], { cwd: path.dirname(exe), windowsHide: false, stdio: 'ignore',
            env: { ...process.env, ESHOP_LISTING_NATIVE_CONFIG: config, ESHOP_LISTING_NATIVE_OUTPUT: windows } });
        try {
            await waitFor(async () => {
                for (const file of ['error.txt', 'done.txt']) {
                    const content = await fs.readFile(path.join(windows, file), 'utf8').catch(() => '');
                    if (content) return content.trim();
                }
                if (app.exitCode !== null) return `application exited (${app.exitCode})`;
                return '';
            }, 480000, 'Windows');
        } finally { app.kill(); }
        }

        const android = path.join(artifacts, 'android');
        if (selected.has('android')) {
        await fs.mkdir(android, { recursive: true });
        const port = 'tcp:' + endpoint.port;
        const cashierOrigin=cases.find(item=>item.fulfillment?.timed?.transcriptPurchase)?.fulfillment.timed.gateway;
        const cashierPort=cashierOrigin ? 'tcp:'+new URL(cashierOrigin).port : null;
        const installOptions = process.env.LISTING_FIXTURE_INFORMATION_NATIVE ? ['--no-streaming', '-r'] : ['-r'];
        runAdb(['install', ...installOptions, process.env.ESHOP_TEST_LISTING_ANDROID_APK], { timeout: 240000 });
        runAdb(['shell', 'pm', 'clear', packageId]);
        runAdb(['reverse', port, port]);
        let cashierForwarded=false;
        try {
            if(cashierPort){
                runAdb(['reverse',cashierPort,cashierPort]);
                cashierForwarded=true;
            }
            runAdb(['shell', `run-as ${packageId} sh -c 'mkdir -p files && cat > files/listing-fixture.txt'`], { input: fixtureData('android') });
            const activity = runAdb(['shell', 'cmd', 'package', 'resolve-activity', '--brief',
                '-a', 'android.intent.action.MAIN', '-c', 'android.intent.category.LAUNCHER', packageId]).split(/\r?\n/).at(-1);
            assert.ok(activity.startsWith(packageId + '/'));
            runAdb(['shell', 'am', 'start', '-W', '-n', activity]);
            let androidStarted = Date.now();
            let restarted = false;
            await waitFor(async () => {
                for (const file of ['error.txt', 'done.txt']) {
                    const remoteFile = 'files/listing-evidence/' + file;
                    if (adbCommand(['shell', 'run-as', packageId, 'test', '-f', remoteFile]).status === 0) {
                        const content = runAdb(['exec-out', 'run-as', packageId, 'cat', remoteFile]);
                        if (content) return content;
                    }
                }
                if (Date.now() - androidStarted > 16000 &&
                    !adbCommand(['shell', 'pidof', packageId]).stdout?.trim()) {
                    if (!restarted) {
                        restarted = true;
                        runAdb(['shell', 'am', 'start', '-W', '-n', activity]);
                        androidStarted = Date.now();
                        return '';
                    }
                    const log = runAdb(['logcat', '-d', '-t', '500', '-s', 'AndroidRuntime', 'ActivityManager']);
                    await fs.writeFile(path.join(android, 'startup.log'), log);
                    return '验收应用提前退出，详见 startup.log';
                }
                return '';
            }, 480000, 'Android');
        } finally {
            if (adbCommand(['shell', 'run-as', packageId, 'test', '-d', 'files/listing-evidence']).status === 0) {
                const archive = adbCommand(['exec-out', 'run-as', packageId, 'tar', '-C', 'files/listing-evidence', '-cf', '-', '.'],
                    { encoding: null, maxBuffer: 250 * 1024 * 1024 });
                assert.equal(archive.status, 0, archive.stderr?.toString());
                const extracted = spawnSync('tar', ['-xf', '-', '-C', android], { input: archive.stdout, windowsHide: true });
                assert.equal(extracted.status, 0, extracted.stderr?.toString());
            }
            runAdb(['reverse', '--remove', port]);
            if(cashierForwarded) runAdb(['reverse','--remove',cashierPort]);
            runAdb(['shell', 'am', 'force-stop', packageId]);
            runAdb(['shell', 'pm', 'clear', packageId]);
        }
        }
        for (const [platform, folder] of [['Windows', windows], ['Android', android]]) {
            if (!selected.has(platform.toLowerCase())) continue;
            if (process.env.LISTING_FIXTURE_INFORMATION_NATIVE) {
                for (const item of cases) {
                    const evidence = path.join(folder, item.code);
                    const receipt = JSON.parse(await fs.readFile(path.join(evidence, 'receipt.json'), 'utf8'));
                    assert.equal(receipt.code, item.code);
                    assert.equal(receipt.unauthorizedWithdraw, 404);
                    assert.equal(receipt.checkout, 404);
                    assert.equal(receipt.payment, 404);
                    assert.equal(receipt.expiredContact, 404);
                    assert.equal((await fs.readdir(evidence)).filter(file => file.endsWith('.png')).length, 7);
                }
                continue;
            }
            const rows = (await fs.readFile(path.join(folder, 'receipts.tsv'), 'utf8')).trim().split(/\r?\n/);
            assert.deepEqual(rows.map(row => row.split('\t')[0]), cases.map(item => item.code));
            for (const item of cases) {
                if (Number.isInteger(item.templateVersion)) {
                    const saved = rows.find(row => row.startsWith(`${item.code}\t`)).split('\t');
                    assert.deepEqual(saved.slice(1, 4), [item.draftKey, String(item.templateVersion), item.second]);
                    if (item.agreementLabel) assert.equal(saved[5], item.agreementLabel);
                }
                if (item.fulfillment) {
                    const saved = rows.find(row => row.startsWith(`${item.code}\t`)).split('\t');
                    assert.deepEqual(saved.slice(1), [item.fulfillment.normal, item.fulfillment.missing]);
                }
                const termination = item.fulfillment?.timed?.gardenTermination === true;
                const maintenance = item.fulfillment?.timed?.maintenanceMonths === true;
                const purchase = item.fulfillment?.timed?.transcriptPurchase === true;
                const shots = purchase ? ['01-format-rejected.png','02-quote.png','03-approved.png','04-awaiting-payment.png',
                    '05-mock-cashier.png','06-refund-and-expiry.png','07-retained-transcript.png'] : maintenance ? ['00-order-entry.png','01-prior-fault.png','02-renewal-approved.png','03-renewal-unpaid.png',
                    '04-prior-refund.png','05-merchant-response.png','06-response-and-overdue.png'] : termination ? ['00-order-entry.png','01-merchant-proposal.png','02-customer-confirmation.png','03-refund.png']
                    : item.fulfillment?.timed?.afterSale && ['G08','G09','G10','G11','S19','S20','S22','S23','S24','S26','S28','S29','S30','S31','S32'].includes(item.code) ? ['04-missing.png'] : item.fulfillment
                    ? (item.fulfillment.timed ? ['01-customer.png','02-worker.png','03-accept.png','04-missing.png']
                        : ['01-customer.png','02-worker.png','03-accept.png','04-missing.png','05-settled.png'])
                    : ['01-editor.png', '02-square-card.png', '03-detail.png'];
                if (item.fulfillment?.timed?.afterSale && !termination && !maintenance) {
                    shots.push('05-frozen.png','06-buyer-evidence.png','07-merchant-evidence.png','09-buyer-refunded.png');
                    if(['G08','G09','G10','G11','S19','S20','S21','S22','S23','S24','S26','S28','S29','S30','S31','S32'].includes(item.code)) shots.push('00-order-entry.png','08-reviewer-held.png','08b-reviewer-eligible.png');
                    else shots.push('08-reviewer-photos.png');
                    if(['G08','G09','S19','S22','S24','S26','S29','S30','S31','S32'].includes(item.code)) shots.push('08a-expired-frozen.png');
                }
                if (item.trial) shots.push('04-order.png');
                if (item.agreementLabel) shots.push('04-agreement.png');
                for (const shot of shots) {
                    const image = await fs.readFile(path.join(folder, item.code, shot));
                    assert.equal(image.subarray(1, 4).toString(), 'PNG');
                    assert.ok(image.length > 5000, `${platform} ${item.code} ${shot}`);
                }
                if (item.trial) {
                    const detail = await fs.readFile(path.join(folder, item.code, '03-detail.png'));
                    const order = await fs.readFile(path.join(folder, item.code, '04-order.png'));
                    assert.ok(!order.equals(detail), `${platform} ${item.code} 下单截图仍为详情帧`);
                }
            }
            console.log(platform, 'PASS', rows.length);
        }
    } finally {
        await fs.unlink(config);
        await fs.rmdir(path.dirname(config));
    }
}

run().catch(error => { console.error(error); process.exitCode = 1; });
