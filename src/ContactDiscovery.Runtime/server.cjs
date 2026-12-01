// PSI is performed by the unmodified OpenMined SDK. No contact names or client
// plaintext phone numbers are accepted by the evaluation operation.
const PSI=require('@openmined/psi.js');
const {parsePhoneNumberFromString}=require('libphonenumber-js/max');
const {createHash}=require('node:crypto');
function normalize(value){
 if(typeof value!=='string'||value.length>64)return null;
 const number=parsePhoneNumberFromString(value.replace(/^00/,'+'),'CN');
 return number?.isValid()&&!number.ext?number.number:null;
}
function lookup(phone){return createHash('sha256').update('jsh-contact-discovery-v1:'+phone).digest('hex');}
async function run(input){
 const psi=await PSI();
 if(input.action==='setup'){
  if(!Number.isInteger(input.count)||input.count<1||input.count>256||!Array.isArray(input.rows)||input.rows.length>50000)throw Error('Invalid batch');
  // Exclude all duplicate verified numbers, including differently formatted ones.
  const groups=new Map();
  input.rows.forEach((row,index)=>{const phone=normalize(row.phone);if(phone){const group=groups.get(phone)||[];group.push({row,index});groups.set(phone,group);}});
  const entries=[...groups.entries()].filter(([,rows])=>rows.length===1&&rows[0].row.allowed).map(([phone,rows])=>({phone,index:rows[0].index,lookup:lookup(phone)}));
  const server=psi.server.createWithNewKey(true);
  try{return {key:Buffer.from(server.getPrivateKeyBytes()).toString('base64'),
   setup:Buffer.from(server.createSetupMessage(1e-12,input.count,entries.map(e=>e.phone),psi.dataStructure.Raw).serializeBinary()).toString('base64'),
   entries:entries.map(({index,lookup})=>({index,lookup}))};}
  finally{server.delete();}
 }
 if(input.action==='evaluate'){
  const request=psi.request.deserializeBinary(Buffer.from(input.request,'base64'));
  const elements=request.getEncryptedElementsList();
  if(elements.length!==input.count||elements.length<1||elements.length>256||!request.getRevealIntersection())throw Error('Invalid batch');
  const server=psi.server.createFromKey(Buffer.from(input.key,'base64'),true);
  try{return {response:Buffer.from(server.processRequest(request).serializeBinary()).toString('base64')};}
  finally{server.delete();}
 }
 throw Error('Unknown operation');
}
module.exports={run,normalize,lookup};
if(require.main===module){
 let text='';process.stdin.setEncoding('utf8');
 process.stdin.on('data',part=>{text+=part;if(text.length>12*1024*1024)process.exit(1);});
 process.stdin.on('end',()=>run(JSON.parse(text)).then(value=>process.stdout.write(JSON.stringify(value))).catch(()=>{process.stderr.write('PSI operation failed');process.exitCode=1;}));
}
