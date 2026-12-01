const {test}=require('node:test'),assert=require('node:assert/strict');
const {run,normalize}=require('./server.cjs');
test('E164 normalization, exact PSI, disabled entries, duplicate phones and malformed ciphertext',async()=>{
 assert.equal(normalize('138 0013-8000'),'+8613800138000');assert.equal(normalize('0012025550101'),'+12025550101');assert.equal(normalize('123'),null);
 const psi=await require('@openmined/psi.js')(),client=psi.client.createWithNewKey(true);
 try{
  const data=await run({action:'setup',count:3,rows:[{phone:'+12025550101',allowed:true},{phone:'+12025550102',allowed:false},{phone:'+12025550103',allowed:true},{phone:'0012025550103',allowed:true}]});
  assert.equal(data.entries.length,1);
  const request=client.createRequest(['+12025550101','+12025550102','+12025550103']);
  const evaluated=await run({action:'evaluate',count:3,key:data.key,request:Buffer.from(request.serializeBinary()).toString('base64')});
  const matches=client.getIntersection(psi.serverSetup.deserializeBinary(Buffer.from(data.setup,'base64')),psi.response.deserializeBinary(Buffer.from(evaluated.response,'base64')));
  assert.deepEqual(matches,[0]);
  const empty=await run({action:'setup',count:3,rows:[]});
  const emptyReply=await run({action:'evaluate',count:3,key:empty.key,request:Buffer.from(request.serializeBinary()).toString('base64')});
  assert.deepEqual(client.getIntersection(psi.serverSetup.deserializeBinary(Buffer.from(empty.setup,'base64')),psi.response.deserializeBinary(Buffer.from(emptyReply.response,'base64'))),[]);
  await assert.rejects(run({action:'evaluate',count:2,key:data.key,request:Buffer.from(request.serializeBinary()).toString('base64')}));
  await assert.rejects(run({action:'evaluate',count:1,key:data.key,request:Buffer.from('malformed').toString('base64')}));
 }finally{client.delete();}
});
