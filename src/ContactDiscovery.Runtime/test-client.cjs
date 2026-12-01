// Integration test helper; never bundled into server or Android assets.
const PSI=require('@openmined/psi.js');let raw='';process.stdin.setEncoding('utf8');process.stdin.on('data',part=>raw+=part);
process.stdin.on('end',async()=>{try{const input=JSON.parse(raw),psi=await PSI();
 const client=input.key?psi.client.createFromKey(Buffer.from(input.key,'base64'),true):psi.client.createWithNewKey(true);
 try{const output=input.action==='request'?{key:Buffer.from(client.getPrivateKeyBytes()).toString('base64'),request:Buffer.from(client.createRequest(input.phones).serializeBinary()).toString('base64')}:
 {indices:client.getIntersection(psi.serverSetup.deserializeBinary(Buffer.from(input.setup,'base64')),psi.response.deserializeBinary(Buffer.from(input.response,'base64')))};
 process.stdout.write(JSON.stringify(output));}finally{client.delete();}
}catch{process.exitCode=1;}});
