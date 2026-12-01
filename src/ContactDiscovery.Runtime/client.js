import PSI from '@openmined/psi.js/psi_wasm_web.js';
import {parsePhoneNumberFromString} from 'libphonenumber-js/max';
const encode=bytes=>btoa(String.fromCharCode(...bytes));
const decode=value=>Uint8Array.from(atob(value),ch=>ch.charCodeAt(0));
function normalize(value){
 if(typeof value!=='string'||value.length>64)return null;
 const n=parsePhoneNumberFromString(value.replace(/^00/,'+'),'CN');
 return n?.isValid()&&!n.ext?n.number:null;
}
let psi,client,phones;
async function hash(value){const bytes=await crypto.subtle.digest('SHA-256',new TextEncoder().encode('jsh-contact-discovery-v1:'+value));return [...new Uint8Array(bytes)].map(b=>b.toString(16).padStart(2,'0')).join('');}
window.jshContactPsi={normalize,
 async blind(values){this.clear();phones=values;psi??=await PSI();client=psi.client.createWithNewKey(true);return encode(client.createRequest(values).serializeBinary());},
 async finish(setup,response){
  if(!client)throw Error('匹配会话已关闭。');
  try{const indexes=client.getIntersection(psi.serverSetup.deserializeBinary(decode(setup)),psi.response.deserializeBinary(decode(response)));
   return Promise.all(indexes.map(async index=>({index,lookup:await hash(phones[index])})));}
  finally{this.clear();}
 },
 clear(){client?.delete();client=null;phones=null;}
};
