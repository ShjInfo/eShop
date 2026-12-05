const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs/promises');
const path = require('node:path');
const { execFileSync, spawn } = require('node:child_process');
const { main } = require('./rental-witness-three-clients.cjs');
const env = process.env;
const origin = new URL(env.REPAIR_FIXTURE_WEB);
const platform = new URL(env.OW_PLATFORM);
const contact = env.OW_CONTACT;
const bootstrap = env.REPAIR_FIXTURE_BOOTSTRAP;
const realDevices = env.ESHOP_ORDER_WITNESS_REAL_DEVICES==='1';
const ledgerGateway = env.REPAIR_FIXTURE_RENTAL_GATEWAY;
const accounting = env.REPAIR_FIXTURE_RENTAL_ACCOUNTING==='1';
const repairAccounting = env.ESHOP_TEST_REPAIR_ACCOUNTING==='1';
const headers = { 'X-Rental-Fixture': bootstrap };
const tokens = {customer:env.OW_CUSTOMER_TOKEN,merchant:env.OW_MERCHANT_TOKEN,other:env.OW_OTHER_TOKEN,reviewer:env.OW_REVIEWER_TOKEN};
const sha = data => crypto.createHash('sha256').update(data).digest('hex').toUpperCase();
const uuid = () => crypto.randomUUID();
const b64 = text => Buffer.from(text).toString('base64');
const pause = ms => new Promise(resolve => setTimeout(resolve,ms));
const root = '/api/hosted-shops/1';
const identities = {customer:'ORDER_BUYER',merchant:'ORDER_MERCHANT'};
const witnessPath = '/api/messages/chats/contacts/' + contact;

async function api(role, url, input, status = 200) {
    const response = await fetch(new URL(url, platform), {
        method: input === undefined ? 'GET' : 'POST',
        headers: { Authorization:'Bearer '+tokens[role], 'Content-Type':'application/json' },
        body: input === undefined ? undefined : JSON.stringify(input)
    });
    const body = await response.text();
    assert.equal(response.status,status,`${url}: ${body}`);
    return body ? JSON.parse(body) : null;
}

async function fixture(url, method = 'GET') {
    const response = await fetch(new URL(url,origin),{method,headers});
    assert.equal(response.status,200,await response.clone().text());
    return response.json();
}

async function journey(page, client, output, native, rentalCase) {
    page.on('dialog', dialog=>dialog.accept());
    const scenario=env.OW_SCENARIO;
    const out=path.join(env.ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS,scenario,client,rentalCase||'');
    await fs.mkdir(out,{recursive:true});
    let role, url;
    async function open(who,route) {
        if (role!==who) {
            const session=await page.request.post(new URL('/fixture/session',origin).href,{data:{Key:bootstrap,Role:who}});
            assert.equal(session.status(),204);
            role=who;
        }
        url=route;
        await page.goto(new URL(route,origin).href,{waitUntil:client==='android'?'commit':'domcontentloaded'});
    }
    async function shot(name, selector) {
        if(selector)await selector.scrollIntoViewIfNeeded();
        const target=path.join(out,name);
        if(client==='android'&&!native) {
            await page.evaluate(()=>new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve))));
            const image=execFileSync(env.ESHOP_TEST_LISTING_ADB,['-s',env.ESHOP_TEST_LISTING_DEVICE,'exec-out','screencap','-p'],
                {windowsHide:true,timeout:20000,maxBuffer:24*1024*1024});
            assert.equal(image.subarray(1,4).toString(),'PNG');
            await fs.writeFile(target,image);
        } else {
            await page.screenshot({path:target,fullPage:client==='web',animations:'disabled'});
        }
    }
    async function submit(value,fields={},rentalUpload=null) {
        const control=page.locator(`button[value="${value}"]`);
        const form=control.locator('xpath=ancestor::form[1]');
        await control.waitFor();
        for(const [name,val] of Object.entries(fields))
            await form.locator(`[name="${name}"]`).evaluate((field,text)=>{
                if(field.type==='checkbox')field.checked=text==='true';
                else field.value=text;
                field.dispatchEvent(new Event('change',{bubbles:true}));
            },String(val));
        if(rentalUpload) {
            const response=await control.evaluate(async (button,name)=>{
                const formData=new FormData(button.form);
                formData.set(button.name,button.value);
                formData.set('Evidence',new File(['隔离归还凭据 '+name],name+'.txt',{type:'text/plain'}));
                const result=await fetch(button.form.action,{method:'POST',body:formData});
                return result.redirected&&result.ok;
            },rentalUpload);
            assert.ok(response);
            await open(role,url);
            return;
        }
        await Promise.all([
            page.waitForNavigation({waitUntil:client==='android'?'commit':'domcontentloaded'}),
            control.evaluate(button=>{document.activeElement?.blur();button.form.requestSubmit(button);})
        ]);
        url=new URL(page.url()).pathname+new URL(page.url()).search;
    }
    async function officialWitness(destination) {
        const panel=page.locator('[data-order-witness-panel]');
        const scope=JSON.parse(await panel.getAttribute('data-order-scope'));
        await panel.locator('[data-witness-contact]').selectOption(contact);
        const links={};
        for(const [key,action] of [['chat','private'],['contract','witness']]) {
            const link=new URL(await panel.locator(`[data-witness-${key}]`).getAttribute('href'),origin);
            assert.equal(link.pathname,`/messages/contacts/${contact}/${action}`);
            assert.equal(link.searchParams.get('witnessOrder'),scope.orderId);
            assert.equal(link.searchParams.get('witnessVersion'),scope.version);
            links[key]=link.href;
        }
        const template=await panel.locator('[data-witness-template]').inputValue();
        if(realDevices) {
            const {witnessOnTwoNativeDevices}=require('./dual-native-order-witness.cjs');
            const {witnessOnDevices}=require('./order-witness-device.cjs');
            const witness=native?.devices?witnessOnTwoNativeDevices:witnessOnDevices;
            const linked=await witness({page,out,origin,bootstrap,scope,contact,template,api,witnessPath,shot,native,...links});
            await open('customer',linked.portal||destination);
            if(native)for(const [field,key] of [['contact','contactId'],['excerpt','excerptId'],['contract-id','contractId']])
                assert.equal(await panel.locator(`[data-witness-${field}]`).inputValue(),linked[key]);
            return linked;
        }
        const excerptId=uuid();
        const lines=[
            {id:uuid(),fromInitiator:true,text:'本单现场情况与处理方案已核对，请确认本单补充约定。'},
            {id:uuid(),fromInitiator:false,text:'我已核对，同意按本单补充约定办理。'}
        ];
        const digest=sha('jsh-chat-excerpt-v1\n'+contact+'\n'+excerptId+'\n'+lines.map(line=>
            `${line.id}:${line.fromInitiator?1:0}:${b64(line.text)}\n`).join(''));
        const olm=(actor,action,input,status=200)=>api(actor,witnessPath+'/olm/excerpt-'+action,
            {device:identities[actor],peer:identities[actor==='customer'?'merchant':'customer'],...input},status);
        const proof=(actor,order,contractId,status=200)=>api(actor,witnessPath+'/witness/order-proof',
            {order,excerptId,contractId},status);
        let created=await olm('merchant','start',{id:excerptId,digest,count:lines.length,order:scope});
        assert.equal(created.state,'Pending');
        assert.deepEqual(created.order,scope);
        await proof('customer',scope,null,409);
        await olm('customer','confirm',{id:excerptId,lines:[{...lines[0],text:'不同版本'},lines[1]]},409);
        await olm('customer','confirm',{id:excerptId,lines});
        await proof('customer',{...scope,orderId:uuid()},null,409);
        await proof('customer',{...scope,version:uuid()},null,409);
        const doc=template.replace('{EXCERPT-ID}',excerptId).replace('{EXCERPT-HASH}',digest);
        const documentDigest=sha('jsh-witness-v1\n'+b64('订单补充协议.txt')+':'+sha(doc)+'\n');
        created=await api('merchant',witnessPath+'/witness/start',{digest:documentDigest,order:scope});
        assert.equal(created.state,'Pending');
        await proof('customer',scope,created.id,409);
        const contract=created.id;
        await api('customer',witnessPath+'/witness/decision',{id:contract,action:'confirm',
            files:[{name:'订单补充协议.txt',content:b64(doc+'改动')}]},409);
        await api('customer',witnessPath+'/witness/decision',{id:contract,action:'confirm',
            files:[{name:'订单补充协议.txt',content:b64(doc)}]});
        await proof('other',scope,contract,404);
        const result=await proof('customer',scope,contract);
        assert.equal(result.contractDigest,documentDigest);
        assert.equal(result.excerptDigest,digest);
        const actual=await olm('customer','receipt',{id:excerptId});
        assert.deepEqual(actual.lines,lines);
        await fs.writeFile(path.join(out,'witness.json'),JSON.stringify({proof:result,excerpt:actual,document:doc},null,2));
        await open('customer',destination);
        return {contactId:contact,excerptId,contractId:contract};
    }
    if (scenario==='S25') {
        const seed=await fixture('/fixture/rental-orders','POST');
        const orderPath=realDevices?`/user/orders/1/${seed.key}/rental`:'/demo/rental-orders/'+seed.key;
        const read=()=>fixture('/fixture/rental-orders/'+seed.key);
        const readVouchers=()=>fixture('/fixture/rental-vouchers/'+seed.key);
        let receiptVouchers;
        if(realDevices) {
            await open('customer','/user/orders');
            const search=page.locator('form[action="/user/orders/find-rental"]');
            await search.locator('[name=order]').fill(seed.key);
            await search.getByRole('button',{name:'租赁订单与见证'}).click();
            await page.waitForURL(new URL(orderPath,origin).href);
            url=orderPath;
        } else await open('customer',orderPath);
        await submit('Pay');
        let funding;
        if(ledgerGateway) {
            const {completeRentalPayment}=require('./rental-ledger-gateway.cjs');
            funding=await completeRentalPayment(page.request,ledgerGateway,seed.key,read);
            if(accounting) {
                receiptVouchers=await readVouchers();
                assert.deepEqual(receiptVouchers.map(row=>row.source),['RentalReceipt']);
                await fs.writeFile(path.join(out,'vouchers-paid.json'),JSON.stringify(receiptVouchers,null,2));
            }
            await open('customer',orderPath);
        }
        await open('merchant',orderPath);
        await submit('OpenHandover');
        await submit('UploadEvidence',{},'商家交接');
        await open('customer',orderPath);
        await submit('UploadEvidence',{},'客户交接');
        await submit('ConfirmChecklist');
        await open('merchant',orderPath);
        await submit('ConfirmChecklist');
        await submit(rentalCase==='normal'?'OpenReturn':'OpenIssueReturn');
        await submit('UploadEvidence',{},'商家归还');
        await open('customer',orderPath);
        await submit('UploadEvidence',{},'客户归还');
        if(rentalCase==='normal') {
            await submit('ConfirmChecklist');
            assert.equal((await read()).sandboxRefund,null);
            await open('merchant',orderPath);
            await submit('ConfirmChecklist');
            await completeLedgerRental(50000);
            return;
        }
        await submit('RaiseDispute',{Reason:'对押金扣减有异议，申请团长复核。'});
        await open('merchant',orderPath);
        await submit('UploadRepairEvidence',{},'维修费120元');
        await shot('01-frozen.png',page.getByText('押金已冻结',{exact:false}).first());
        const held=await read();
        assert.equal(held.stage,4);
        assert.equal(held.sandboxRefund,null);
        if(ledgerGateway) {
            const frozen=await fixture('/fixture/rental-ledger/'+seed.key);
            assert.deepEqual(frozen.entries.map(row=>row.kind).sort(),['deposit_frozen','deposit_received','rent_received']);
            assert.equal(frozen.entries.find(row=>row.kind==='deposit_frozen').amount_cents,50000);
            const payment=await page.request.get(new URL('/api/payments/'+funding.paymentId,ledgerGateway).href);
            assert.equal((await payment.json()).refundedAmount,0);
            await fs.writeFile(path.join(out,'ledger-frozen.json'),JSON.stringify(frozen,null,2));
            if(accounting) {
                const vouchers=await readVouchers();
                assert.deepEqual(vouchers,receiptVouchers);
                await fs.writeFile(path.join(out,'vouchers-frozen.json'),JSON.stringify(vouchers,null,2));
            }
        }
        await open('reviewer',orderPath);
        const preflight=await page.request.get(new URL('/fixture/order-witness-token',origin).href,{headers});
        const {token}=await preflight.json();
        const bypass=await page.request.post(new URL(orderPath+'/actions',origin).href,{maxRedirects:0,form:{
            Action:'ResolveReview',Checklist:held.returnChecklist.id,Revision:String(held.receipts.length),
            Reason:'尝试绕过正式见证',__RequestVerificationToken:token
        }});
        assert.equal(bypass.status(),409);
        await open('customer',orderPath);
        const linked=await officialWitness(orderPath);
        await submit('UseOrderWitness',{WitnessContact:linked.contactId,WitnessExcerpt:linked.excerptId,WitnessContract:linked.contractId});
        const pending=await read();
        assert.equal(pending.stage,4);
        assert.equal(pending.sandboxRefund,null);
        if(ledgerGateway) {
            const pendingLedger=await fixture('/fixture/rental-ledger/'+seed.key);
            assert.deepEqual(pendingLedger.entries.map(row=>row.kind).sort(),['deposit_frozen','deposit_received','rent_received','witness_confirmed']);
            await fs.writeFile(path.join(out,'ledger-witnessed.json'),JSON.stringify(pendingLedger,null,2));
            if(accounting)assert.deepEqual(await readVouchers(),receiptVouchers);
        }
        await shot('02-both-witnessed.png',page.getByText('归还争议退款补充协议').first());
        await open('reviewer',orderPath);
        await submit('ResolveWitnessedReturn',{Reason:'本辖区团长核对归还凭据、见证及双方签署版本，确认按约退回。'});
        if(ledgerGateway) {
            await completeLedgerRental(35000);
            return;
        }
        await submit('RetrySandbox');
        await submit('RetrySandbox');
        await open('customer',orderPath);
        const settled=await read();
        assert.equal(settled.sandboxRefund.amountCents,35000);
        assert.equal(settled.sandboxRefund.paymentId,settled.sandboxPayment.paymentId);
        assert.equal(settled.receipts.filter(row=>row.type==='原路退款到账').length,1);
        await shot('03-original-refund.png',page.getByText('押金已原路退回').first());
        await fs.writeFile(path.join(out,'receipt.json'),JSON.stringify(settled,null,2));
        console.log(scenario,client,seed.number,settled.sandboxRefund.refundId);
        return;

        async function completeLedgerRental(cents) {
            const {reconcileRentalLedger}=require('./rental-ledger-gateway.cjs');
            const evidence=await reconcileRentalLedger(page.request,ledgerGateway,seed.key,read,
                ()=>fixture('/fixture/rental-ledger/'+seed.key),funding,cents,rentalCase==='disputed',accounting?readVouchers:null);
            await open('customer',orderPath);
            await shot('03-original-refund.png',page.getByText('押金已原路退回').first());
            await fs.writeFile(path.join(out,'receipt.json'),JSON.stringify(evidence.order,null,2));
            await fs.writeFile(path.join(out,'reconciliation.json'),JSON.stringify(evidence,null,2));
            if(accounting) {
                const prefix=root+'/api/shop/accounting';
                const vouchers=evidence.vouchers;
                await fs.writeFile(path.join(out,'vouchers.json'),JSON.stringify(vouchers,null,2));
                for(const voucher of vouchers) {
                    const voucherPath=`${prefix}/vouchers/${voucher.key}`;
                    const official=await api('merchant',voucherPath);
                    assert.equal(official.header.voucherNumber,voucher.number);
                    assert.equal(official.header.sourceId,voucher.sourceId);
                    assert.equal(official.header.totalDebit,voucher.debit);
                    assert.deepEqual(official.lines.map(line=>[line.accountCode,line.debit,line.credit,line.summary]),
                        voucher.lines.map(line=>[line.account,line.debit,line.credit,line.summary]));
                    await fs.writeFile(path.join(out,voucher.source+'.json'),JSON.stringify(official,null,2));
                    const print=await fetch(new URL(voucherPath+'/print.pdf',platform),{headers:{Authorization:'Bearer '+tokens.merchant}});
                    assert.ok(print.ok,`凭证打印返回 HTTP ${print.status}`);
                    const pdf=Buffer.from(await print.arrayBuffer());
                    assert.equal(pdf.subarray(0,5).toString(),'%PDF-');
                    await fs.writeFile(path.join(out,voucher.source+'.pdf'),pdf);
                }
                const query=new URLSearchParams({from:vouchers[0].date,to:vouchers.at(-1).date,auxiliary:`rental:${seed.key}`});
                const book=await api('merchant',`${prefix}/ledger?${query}`);
                assert.equal(book.total,vouchers.reduce((count,voucher)=>count+voucher.lines.length,0));
                assert.equal(book.debit,book.credit);
                assert.equal(book.closing,0);
                await fs.writeFile(path.join(out,'general-ledger.json'),JSON.stringify(book,null,2));
            }
            console.log('S25',rentalCase,seed.number,evidence.order.sandboxRefund.refundId);
        }
    }
    const quote=env['OW_QUOTE_'+(repairAccounting?rentalCase:client).toUpperCase()];
    const repair='/demo/appliance-repair/transaction';
    await open('customer',repair+'?quote='+quote);
    await submit('checkout');
    const key=(await page.locator('#repair-order-key').textContent()).trim();
    const formalRepair=realDevices||repairAccounting;
    const order=desk=>formalRepair?`/user/orders/1/${key}/repair/${desk}`:repair+'?order='+key+'&desk='+desk;
    const buyer=root+'/commerce/repair-orders/'+key;
    const seller=root+'/api/repair/orders/'+key;
    async function pay(action,expected) {
        await submit(action);
        const href=await page.getByRole('link',{name:formalRepair?'打开收银台':'打开模拟收银台'}).getAttribute('href');
        assert.equal(new URL(href).origin,new URL(env.OW_GATEWAY).origin);
        const cashier=await page.request.get(href);
        const html=await cashier.text();
        const csrf=html.match(/name="__RequestVerificationToken"[^>]*value="([^"]+)"/)?.[1];
        assert.ok(csrf);
        const outcome=await page.request.post(href+'/confirm',{form:{outcome:'success',delay:'0',copies:repairAccounting?'2':'1',fault:'',__RequestVerificationToken:csrf}});
        assert.ok(outcome.ok(),await outcome.text());
        for(let i=0;i<40;i++){
            const state=await api('customer',buyer);
            if(expected(state)) {
                const paymentUrl=new URL('/api/payments/'+new URL(href).pathname.split('/').at(-1),env.OW_GATEWAY);
                const payment=await fetch(paymentUrl);
                assert.equal(payment.status,200);
                const receipt=await payment.json();
                assert.equal(receipt.status,'paid');
                return receipt;
            }
            await pause(200);
        }
        assert.fail('MockPay callback did not reach the repair order');
    }
    if(repairAccounting) {
        await open('customer',order('customer'));
    } else if(realDevices) {
        await open('customer',`/user/orders/1/${key}`);
        await page.getByRole('link',{name:'维修订单与见证'}).click();
        await page.waitForURL(new URL(order('customer'),origin).href);
        url=order('customer');
    }
    const mainPayment=await pay('pay-main',state=>state.main.paid===200);
    await open('merchant',order('merchant'));
    await submit('start');
    await submit('propose',{'Input.AddedParts':1,'Input.ChangeNote':'现场增加一件同规格配件'});
    await api('merchant',seller+'/start-repair',{},409);
    const offered=await api('customer',buyer);
    await api('customer',buyer+'/change-checkout',{requestId:uuid(),changeId:offered.change.changeId,
        expectedTotal:offered.change.total},409);
    if(!repairAccounting) {
        const rental=JSON.parse(await fs.readFile(path.join(env.ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS,'S25',client,'witness.json'),'utf8')).proof;
        await api('customer',buyer+'/change-checkout',{requestId:uuid(),changeId:offered.change.changeId,
            expectedTotal:offered.change.total,witness:{contactId:rental.contactId,excerptId:rental.excerptId,contractId:rental.contractId}},409);
    }
    await open('customer',order('customer'));
    await shot('01-before-witness.png',page.locator('[data-order-witness-panel]'));
    const linked=await officialWitness(order('customer'));
    await submit('confirm-extra',{'Input.WitnessContact':linked.contactId,'Input.WitnessExcerpt':linked.excerptId,
        'Input.WitnessContract':linked.contractId});
    const pending=await api('customer',buyer);
    assert.equal(pending.extra.paid,0);
    await api('merchant',seller+'/start-repair',{},409);
    await shot('02-confirmed-unpaid.png',page.getByText('客户已确认，待付款。',{exact:false}).first());
    const extraPayment=await pay('pay-extra',state=>state.extra.paid===80);
    await open('merchant',order('merchant'));
    await submit('start-repair');
    const started=await api('customer',buyer);
    assert.equal(started.repairStarted,true);
    await shot('03-paid-work.png',page.getByText('维修已登记开工。').first());
    assert.equal(mainPayment.orderKey,key);
    assert.equal(extraPayment.orderKey,started.extra.orderKey);
    if(repairAccounting) {
        const {readBook,checkReceipt,checkFinalBook,verifyRefundReplay,exportBook}=require('./repair-accounting.cjs');
        const extra=started.extra.orderKey;
        const books=()=>Promise.all([readBook(api,key,mainPayment),readBook(api,extra,extraPayment)]);
        const paidBooks=await books();
        checkReceipt(paidBooks[0],mainPayment,200);
        checkReceipt(paidBooks[1],extraPayment,80);
        assert.ok(paidBooks.every(book=>book.total===2),'Service income requires acceptance or review');
        const quantities={'Input.VisitDone':true,'Input.LaborMinutes':30,'Input.PartsUsed':1,'Input.ExtraPartsUsed':1};
        await submit('report',{...quantities,'Input.Statement':'主单检修与试机完成，申报加项配件一件。'});
        await open('customer',order('customer'));
        let replay;
        const disputed=rentalCase==='disputed';
        if(!disputed)await submit('accept');
        else {
            await submit('dispute',{'Input.Statement':'主单全部验收，加项配件没有交付，要求退回加项实付。'});
            await shot('06-frozen.png',page.getByText('结算冻结 ¥280.00',{exact:true}));
            assert.deepEqual(await books(),paidBooks);
            await fs.writeFile(path.join(out,'frozen-vouchers.json'),JSON.stringify(paidBooks,null,2));
            await submit('evidence',{'Input.Statement':'确认原报价的上门、人工和原有配件，额外配件未收到。'});
            await open('merchant',order('merchant'));
            await submit('evidence',{'Input.Statement':'核对领用记录，额外配件未交付，主单交付完成。'});
            await open('reviewer',order('reviewer'));
            await submit('review',{...quantities,'Input.ExtraPartsUsed':0,'Input.Statement':'核对双方凭据，主单全部验收，额外配件未交付。'});
            for(let i=0;i<50&&(await api('customer',buyer)).extra.refunded!==80;i++)await pause(200);
            const refunded=await api('customer',buyer);
            assert.equal(refunded.main.refunded,0);
            assert.equal(refunded.extra.refunded,80);
            await open('reviewer',order('reviewer'));
            await submit('close');
            const stable=await api('customer',buyer);
            const posted=await books();
            replay=await verifyRefundReplay(page.request,env.OW_GATEWAY,extra);
            assert.deepEqual(await api('customer',buyer),stable);
            assert.deepEqual(await books(),posted);
        }
        const final=await api('customer',buyer);
        assert.equal(final.state,disputed?'Refunded':'Finished');
        if(disputed)assert.equal(final.dispute.state,'closed');
        assert.equal(final.main.refunded,0);
        assert.equal(final.extra.refunded,disputed?80:0);
        const [mainBook,extraBook]=await books();
        checkFinalBook(mainBook,mainPayment,200,0);
        checkFinalBook(extraBook,extraPayment,80,disputed?80:0,final.extra.refundKey);
        const funds=await api('merchant',root+'/api/shop/funds/transactions?sourceType=RepairReceipt&channel=Platform');
        const orderReceipts=[mainPayment,extraPayment].map(payment=>funds.items.find(row=>row.transactionKey===payment.paymentId));
        assert.deepEqual(orderReceipts.map(row=>[row.sourceId,row.direction,row.amount]),[[key,1,200],[extra,1,80]]);
        const gatewayPayments=[];
        for(const [payment,expected] of [[mainPayment,0],[extraPayment,disputed?80:0]]) {
            const response=await fetch(new URL('/api/payments/'+payment.paymentId,env.OW_GATEWAY));
            assert.ok(response.ok);
            const value=await response.json();
            assert.equal(value.refundedAmount,expected);
            assert.equal(value.orderKey,payment.orderKey);
            gatewayPayments.push(value);
        }
        await open('customer',order('customer'));
        await shot('07-accounting-outcome.png');
        await exportBook(api,platform,tokens.merchant,out,'main',mainBook);
        await exportBook(api,platform,tokens.merchant,out,'extra',extraBook);
        await fs.writeFile(path.join(out,'receipt.json'),JSON.stringify({main:key,extra,mainPayment,extraPayment,linked,
            started,final,replay,gatewayPayments,orderReceipts},null,2));
        return;
    }
    await fs.writeFile(path.join(out,'receipt.json'),JSON.stringify({main:key,extra:started.extra.orderKey,mainPayment,extraPayment,linked,started},null,2));
    console.log(scenario,client,key,started.extra.orderKey);
}

async function run() {
    if(repairAccounting) {
        const {chromium}=require(env.ESHOP_TEST_REPAIR_PLAYWRIGHT);
        const browser=await chromium.launch({executablePath:env.ESHOP_TEST_REPAIR_CHROME,headless:true});
        try {
            const context=await browser.newContext({viewport:{width:1120,height:900}});
            env.OW_SCENARIO='S04';
            for(const repairCase of ['normal','disputed']) {
                const page=await context.newPage();
                try { await journey(page,'web',null,null,repairCase); }
                finally { await page.close(); }
            }
        } finally { await browser.close(); }
        return;
    }
    if(ledgerGateway) {
        const {chromium}=require(env.ESHOP_TEST_REPAIR_PLAYWRIGHT);
        const {startRentalGateway}=require('./rental-ledger-gateway.cjs');
        const stop=await startRentalGateway(ledgerGateway,origin);
        let browser;
        try {
            browser=await chromium.launch({executablePath:env.ESHOP_TEST_REPAIR_CHROME,headless:true});
            env.OW_SCENARIO='S25';
            for(const rentalCase of ['normal','disputed']) {
                const page=await browser.newPage({viewport:{width:1120,height:900}});
                try { await journey(page,'web',null,null,rentalCase); }
                finally { await page.close(); }
            }
        } finally {
            if(browser)await browser.close();
            stop();
        }
        return;
    }
    if(env.ESHOP_ORDER_WITNESS_NATIVE==='1') {
        const client=env.ESHOP_ORDER_WITNESS_CLIENTS;
        assert.ok(['windows','android'].includes(client));
        const {chromium}=require(env.ESHOP_TEST_REPAIR_PLAYWRIGHT);
        const {startNativeOrderWitness}=require('./native-order-witness-driver.cjs');
        const participants=[];
        let browser;
        try {
            const dual=env.ESHOP_ORDER_WITNESS_DUAL_NATIVE==='1';
            if(dual)assert.equal(client,'windows');
            participants.push(await startNativeOrderWitness(client));
            if(dual)participants.push(await startNativeOrderWitness('android','merchant'));
            const native=dual?await require('./dual-native-order-witness.cjs').pairNativeOrderDevices(
                participants,api,contact,env.ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS):participants[0];
            browser=await chromium.launch({executablePath:env.ESHOP_TEST_REPAIR_CHROME,headless:true});
            for(const scenario of ['S25','S04']) {
                env.OW_SCENARIO=scenario;
                const page=await browser.newPage({viewport:{width:1120,height:900}});
                try { await journey(page,client,null,native); }
                finally { await page.close(); }
            }
        } finally {
            if(browser)await browser.close();
            await Promise.all(participants.map(device=>device.close()));
        }
        return;
    }
    if(env.OW_SCENARIO) return main(journey);
    for(const scenario of ['S25','S04']) {
        for(const client of (env.ESHOP_ORDER_WITNESS_CLIENTS||'web,windows,android').split(',')) {
            const processResult=await new Promise((resolve,reject)=>{
                const child=spawn(process.execPath,[__filename,client],{stdio:'inherit',env:{...env,OW_SCENARIO:scenario}});
                child.on('error',reject);
                child.on('exit',resolve);
            });
            assert.equal(processResult,0,`${scenario} ${client}`);
        }
    }
}
run().catch(error=>{console.error(error);process.exitCode=1;});
