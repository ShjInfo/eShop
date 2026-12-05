const assert=require('node:assert/strict');
const {spawn}=require('node:child_process');

async function wait(read,ready,message) {
    for(let i=0;i<100;i++) {
        const value=await read();
        if(ready(value))return value;
        await new Promise(resolve=>setTimeout(resolve,150));
    }
    throw Error(message);
}

async function startRentalGateway(gateway,callback) {
    const child=spawn('dotnet',[process.env.ESHOP_TEST_MOCKPAY_DLL],{windowsHide:true,stdio:'ignore',env:{...process.env,
        DOTNET_ENVIRONMENT:'Development',ASPNETCORE_ENVIRONMENT:'Development',MockPay__BaseUrl:gateway,
        MockPay__CallbackOrigin:callback.href,MockPay__Secret:process.env.REPAIR_FIXTURE_RENTAL_KEY,
        MockPay__RequireSignedRefunds:'true',MockPay__RetryCount:'0'}});
    const stop=()=>child.kill();
    try {
        await wait(async()=>{
            if(child.exitCode!==null)throw Error(`Rental MockPay exited ${child.exitCode}`);
            return fetch(new URL('/admin',gateway)).then(response=>response.ok).catch(()=>false);
        },Boolean,'Rental MockPay did not start');
    } catch(error) {stop();throw error;}
    return stop;
}

async function gatewayForm(request,gateway,view,destination,form) {
    const response=await request.get(new URL(view,gateway).href);
    assert.ok(response.ok());
    const token=(await response.text()).match(/name="__RequestVerificationToken"[^>]*value="([^"]+)"/)?.[1];
    assert.ok(token);
    const result=await request.post(new URL(destination,gateway).href,{maxRedirects:0,form:{
        __RequestVerificationToken:token,copies:'1',delay:'0',fault:'',...form}});
    assert.ok(result.ok()||result.status()===302,await result.text());
}

async function readPayment(request,gateway,id) {
    const response=await request.get(new URL(`/api/payments/${id}`,gateway).href);
    assert.ok(response.ok());
    return response.json();
}

async function completeRentalPayment(request,gateway,key,read) {
    const order=await read();
    const paymentId=order.sandboxPayment.paymentId;
    const view=`/pay/${paymentId}`;
    assert.equal(order.sandboxPayment.payUrl,new URL(view,gateway).href);
    await gatewayForm(request,gateway,view,`${view}/confirm`,{outcome:'success',copies:'2'});
    await wait(read,value=>Boolean(value.sandboxPayment.paidAt),'The rental payment callback was not applied');
    const payment=await readPayment(request,gateway,paymentId);
    assert.equal(payment.orderKey,key);
    assert.equal(payment.amount,800);
    assert.equal(payment.currencyCode,'CNY');
    assert.equal(payment.refundedAmount,0);
    return payment;
}

async function reconcileRentalLedger(request,gateway,key,read,readLedger,funding,cents,disputed,readVouchers) {
    const order=await wait(read,value=>Boolean(value.sandboxRefund?.eventId),'The rental refund callback was not applied');
    const ledger=await readLedger();
    const callback=order.sandboxRefund;
    const gatewayPayment=await readPayment(request,gateway,funding.paymentId);
    assert.equal(order.persistenceVersion,ledger.version);
    assert.equal(callback.amountCents,cents);
    assert.equal(callback.paymentId,funding.paymentId);
    assert.equal(gatewayPayment.orderKey,key);
    assert.equal(gatewayPayment.refundedAmount,cents/100);
    assert.equal(order.receipts.filter(row=>row.type==='原路退款到账').length,1);
    const kinds=Object.fromEntries(ledger.entries.map(row=>[row.kind,row]));
    assert.equal(ledger.entries.length,disputed?7:4);
    for(const row of ledger.entries) {
        const receipt=order.receipts.find(receipt=>receipt.number===row.receipt_number);
        assert.ok(receipt);
        assert.equal(row.order_id,key);
        assert.equal(row.shop_id,order.shopId);
        assert.equal(row.payment_id,funding.paymentId);
        assert.equal(row.related_receipt,receipt.relatedReceipt);
        assert.equal(row.amount_cents,receipt.amountCents);
    }
    assert.equal(kinds.rent_received.amount_cents,30000);
    assert.equal(kinds.deposit_received.amount_cents,50000);
    assert.equal(kinds.deposit_received.event_id,order.sandboxPayment.eventId);
    assert.equal(kinds.refund_authorized.deposit_applied_cents,50000-cents);
    assert.equal(kinds.refund_authorized.refund_id,callback.refundId);
    assert.equal(kinds.refund_received.refund_id,callback.refundId);
    assert.equal(kinds.refund_received.event_id,callback.eventId);
    assert.equal(kinds.refund_received.event_digest,callback.eventDigest);
    assert.equal(kinds.refund_received.related_receipt,kinds.deposit_received.receipt_number);
    if(disputed) {
        const agreement=order.cancellation.agreementId;
        assert.equal(kinds.witness_confirmed.agreement_id,agreement);
        assert.equal(kinds.captain_reviewed.agreement_id,agreement);
        assert.equal(kinds.captain_reviewed.actor,order.participants.reviewer);
        assert.equal(kinds.witness_confirmed.amount_cents,null);
        assert.equal(kinds.captain_reviewed.amount_cents,15000);
        assert.equal(kinds.refund_received.agreement_id,agreement);
    }
    const vouchers=readVouchers?await readVouchers():undefined;
    if(vouchers) {
        assert.deepEqual(vouchers.map(row=>row.source),['RentalReceipt','RentalSettlement','RentalRefund']);
        assert.deepEqual(vouchers.map(row=>row.sourceId),[funding.paymentId,key,callback.refundId]);
        for(const row of vouchers) {
            assert.equal(row.status,1);
            assert.match(row.number,/^VC/);
            assert.equal(row.debit,row.credit);
            assert.ok(row.lines.every(line=>line.source===`rental:${key}`));
        }
        const lines=row=>row.lines.map(line=>[line.account,line.debit,line.credit]);
        assert.deepEqual(lines(vouchers[0]),[['1012',300,0],['2203',0,300],['1012',500,0],['2241',0,500]]);
        assert.deepEqual(lines(vouchers[1]),[['2203',300,0],['6051',0,300],...(disputed?
            [['2241',30,0],['6051',0,30],['2241',120,0],['6301',0,120]]:[])]);
        assert.deepEqual(lines(vouchers[2]),[['2241',cents/100,0],['1012',0,cents/100]]);
        if(disputed)assert.deepEqual(vouchers[1].lines.filter(row=>row.credit>0).map(row=>row.summary),
            ['结转租赁收入','复核确认的逾期费','复核确认的维修赔偿']);
        const all=vouchers.flatMap(row=>row.lines);
        for(const account of ['2241','2203'])assert.equal(all.filter(row=>row.account===account).reduce((sum,row)=>sum+row.debit-row.credit,0),0);
    }

    async function attempts(eventId) {
        const admin=await request.get(new URL('/admin',gateway).href);
        assert.ok(admin.ok());
        const row=(await admin.text()).match(/<tr>[^]*?<\/tr>/g).find(value=>value.includes(`<code>${eventId}</code>`));
        return [...(row||'').replace(/&#183;|&middot;/g,'·').matchAll(/(\d\d:\d\d:\d\d attempt \d+ · HTTP \d{3})(?: ([a-zA-Z]+))?/g)]
            .map(match=>match[1]+(match[2]?' '+match[2]:''));
    }
    const path=`/admin/events/${callback.eventId}/replay`;
    await gatewayForm(request,gateway,'/admin',path,{copies:'2'});
    await gatewayForm(request,gateway,'/admin',path,{fault:'signature'});
    const refundAttempts=await wait(()=>attempts(callback.eventId),list=>list.length>=4,'Refund replay attempts missing');
    assert.equal(refundAttempts.filter(entry=>entry.endsWith('HTTP 200')).length,3);
    assert.equal(refundAttempts.filter(entry=>entry.endsWith('HTTP 401')).length,1);
    const paymentAttempts=await wait(()=>attempts(order.sandboxPayment.eventId),list=>list.length>=2,'Duplicate payment callback missing');
    assert.ok(paymentAttempts.every(entry=>entry.endsWith('HTTP 200 Applied')));
    assert.deepEqual(await read(),order);
    assert.deepEqual(await readLedger(),ledger);
    if(readVouchers)assert.deepEqual(await readVouchers(),vouchers);
    assert.deepEqual(await readPayment(request,gateway,funding.paymentId),gatewayPayment);
    return {order,ledger,gatewayPayment,paymentAttempts,refundAttempts,vouchers};
}

module.exports={startRentalGateway,completeRentalPayment,reconcileRentalLedger,gatewayForm};
