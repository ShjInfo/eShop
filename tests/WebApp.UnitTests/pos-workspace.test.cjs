const {test}=require('node:test');
const assert=require('node:assert/strict');
const {changeLine,estimate,lineFields}=require('../../src/WebApp/wwwroot/js/pos-workspace.js');
const tea={id:7,name:'青茶',price:2,trackInventory:true,available:5};
test('quantities aggregate by actual product and preserve an explicit override',()=>{
 const cart=new Map();changeLine(cart,tea,2);cart.get(7).overridePrice=1.5;changeLine(cart,tea,3);
 assert.equal(cart.size,1);assert.equal(estimate(cart),4.5);
 assert.deepEqual(lineFields(cart),{'body.lines.__count':'1','body.lines.0.__present':'true','body.lines.0.productId':'7','body.lines.0.quantity':'3','body.lines.0.overridePrice':'1.5'});
 changeLine(cart,tea,0);assert.equal(cart.size,0);
});
test('invalid or excessive quantities do not mutate the bill',()=>{
 const cart=new Map();changeLine(cart,tea,2);
 for(const n of [-1,1.5,NaN,Infinity,100001,6])assert.throws(()=>changeLine(cart,tea,n));
 assert.equal(cart.get(7).quantity,2);
 assert.throws(()=>changeLine(cart,{...tea,id:0},1));
});
test('untracked products allow quantities beyond stock and the server hundred-product bound is retained',()=>{
 const cart=new Map();changeLine(cart,{...tea,trackInventory:false},20);assert.equal(estimate(cart),40);
 for(let id=8;id<107;id++)changeLine(cart,{id,price:1},1);
 assert.equal(cart.size,100);assert.throws(()=>changeLine(cart,{id:200,price:1},1));assert.equal(cart.size,100);
});
