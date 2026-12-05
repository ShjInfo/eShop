const assert=require('node:assert/strict');
const fs=require('node:fs/promises');
const path=require('node:path');
const {gatewayForm}=require('./rental-ledger-gateway.cjs');

const prefix='/api/hosted-shops/1/api/shop/accounting';

async function readBook(api,order,payment) {
    const lookup=new URLSearchParams({sourceType:'RepairReceipt',keyword:order});
    const list=await api('merchant',`${prefix}/vouchers?${lookup}`);
    assert.equal(list.total,1);
    const receipt=list.items[0];
    assert.equal(receipt.sourceId,payment.paymentId);
    assert.equal(receipt.status,1);
    const posting=await api('merchant',`${prefix}/vouchers/${receipt.voucherKey}`);
    const auxiliary=posting.lines[0].auxiliaryKey;
    assert.match(auxiliary,/^order:\d+$/);
    const query=new URLSearchParams({auxiliary,from:receipt.voucherDate,to:new Date().toISOString().slice(0,10)});
    return api('merchant',`${prefix}/ledger?${query}`);
}

function checkReceipt(book,payment,amount) {
    const rows=book.items.filter(row=>row.sourceType==='RepairReceipt');
    assert.ok(rows.every(row=>row.sourceId===payment.paymentId));
    assert.deepEqual(rows.map(row=>[row.accountCode,row.debit,row.credit]),[['1012',amount,0],['2203',0,amount]]);
}

function checkFinalBook(book,payment,paid,refund,refundKey) {
    checkReceipt(book,payment,paid);
    assert.equal(book.debit,book.credit);
    assert.equal(book.closing,0);
    const amounts=(rows,account)=>rows.filter(row=>row.accountCode===account).reduce((sum,row)=>sum+row.debit-row.credit,0);
    const delivery=book.items.filter(row=>row.sourceType==='SalesDelivery');
    const refunds=book.items.filter(row=>row.sourceType==='Refund');
    const expectedTypes=['RepairReceipt',refund?'Refund':'SalesDelivery'];
    assert.deepEqual([...new Set(book.items.map(row=>row.sourceType))].sort(),expectedTypes.sort());
    if(refund) {
        assert.equal(delivery.length,0);
        assert.ok(refunds.every(row=>row.sourceId===refundKey));
        assert.deepEqual(refunds.map(row=>[row.accountCode,row.debit,row.credit]),[['2203',refund,0],['1012',0,refund]]);
    } else {
        assert.equal(refunds.length,0);
        assert.equal(amounts(delivery,'2203'),paid);
        assert.equal(amounts(delivery,'6001'),-paid);
    }
    assert.equal(amounts(book.items,'2203'),0);
}

async function verifyRefundReplay(request,gateway,extraOrder) {
    const admin=new URL('/admin',gateway).href;
    async function row() {
        const response=await request.get(admin);
        assert.ok(response.ok());
        return (await response.text()).match(/<tr>[^]*?<\/tr>/g)
            .find(value=>value.includes('refund.succeeded')&&value.includes(`>${extraOrder}</a>`));
    }
    const original=await row();
    const id=original?.match(/<code>([a-f0-9-]+)<\/code>/)?.[1];
    assert.ok(id,'Missing MockPay refund event for the extra order');
    await gatewayForm(request,gateway,'/admin',`/admin/events/${id}/replay`,{copies:'2'});
    await gatewayForm(request,gateway,'/admin',`/admin/events/${id}/replay`,{fault:'signature'});
    for(let i=0;i<65;i++) {
        const deliveries=(await row()).match(/HTTP \d{3}/g)||[];
        if(deliveries.length>=4) {
            assert.equal(deliveries.filter(value=>value==='HTTP 200').length,3);
            assert.equal(deliveries.filter(value=>value==='HTTP 401').length,1);
            return {id,deliveries};
        }
        await new Promise(resolve=>setTimeout(resolve,200));
    }
    throw Error('MockPay refund replay attempts were not recorded');
}

async function exportBook(api,platform,token,out,label,book) {
    await fs.writeFile(path.join(out,label+'-ledger.json'),JSON.stringify(book,null,2));
    for(const key of new Set(book.items.map(row=>row.voucherKey))) {
        const route=`${prefix}/vouchers/${key}`;
        const detail=await api('merchant',route);
        const booked=book.items.filter(row=>row.voucherKey===key);
        assert.equal(detail.header.status,1);
        assert.equal(detail.header.voucherNumber,booked[0].voucherNumber);
        assert.deepEqual(detail.lines.map(row=>[row.accountCode,row.debit,row.credit]),booked.map(row=>[row.accountCode,row.debit,row.credit]));
        const name=path.join(out,`${label}-${detail.header.sourceType}`);
        await fs.writeFile(name+'.json',JSON.stringify(detail,null,2));
        const pdf=await fetch(new URL(route+'/print.pdf',platform),{headers:{Authorization:`Bearer ${token}`}});
        assert.ok(pdf.ok,`Voucher print HTTP ${pdf.status}`);
        const bytes=Buffer.from(await pdf.arrayBuffer());
        assert.equal(bytes.subarray(0,5).toString(),'%PDF-');
        await fs.writeFile(name+'.pdf',bytes);
    }
}

module.exports={readBook,checkReceipt,checkFinalBook,verifyRefundReplay,exportBook};
