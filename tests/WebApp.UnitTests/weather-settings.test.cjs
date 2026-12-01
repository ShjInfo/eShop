const test=require('node:test'),assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm'),path=require('node:path');
const script=fs.readFileSync(path.join(__dirname,'../../src/WebApp/wwwroot/js/weather-settings.js'),'utf8');
function setup(reply,options={}){
    const element=()=>({textContent:'',children:[],hidden:true,dataset:{},append(x){this.children.push(x);},replaceChildren(){this.children=[];}});
    const result=element(),state=element(),key=element(),fingerprint=element(),fields=[{disabled:false},{disabled:false}],requests=[];
    let submit;const form={elements:{Revision:{value:'7'},PrivateKeyFile:{value:'key.pem'}},querySelector:()=>result,querySelectorAll:()=>fields,addEventListener:(_,f)=>submit=f,setAttribute(){},removeAttribute(){}};
    const document={querySelector:s=>s==='[data-weather-settings]'?form:s.includes('configuration-state')?state:s.includes('fingerprint')?fingerprint:key,createElement:element};
    class Data{constructor(){this.data=new Map([['CommunityId',options.community??'community'],['PrivateKeyFile',{size:options.size??100}]]);}get(k){return this.data.get(k);}}
    vm.runInNewContext(script,{document,FormData:Data,Intl,Date,fetch:async(url,request)=>{requests.push({url,request});if(options.fail)throw Error('network');return {ok:true,headers:{get:()=> 'application/json'},json:async()=>reply};}});
    return {form,result,fields,state,requests,async run(command){await submit({preventDefault(){},submitter:{value:command}});}};
}
test('connection test preserves draft key and revision and uses only the test endpoint',async()=>{
    const x=setup({success:true,message:'连接通过，未保存',communityName:'测试小区',testedAt:new Date().toISOString()});await x.run('test');
    assert.equal(x.requests[0].url,'/maintenance/weather/test');assert.equal(x.form.elements.Revision.value,'7');assert.equal(x.form.elements.PrivateKeyFile.value,'key.pem');assert(x.fields.every(x=>!x.disabled));
});
test('save refreshes revision, clears uploaded key and reports only masked state',async()=>{
    const x=setup({revision:8,enabled:true,hasPrivateKey:true,keyFingerprint:'public-fingerprint'});await x.run('save');
    assert.equal(x.form.elements.Revision.value,'8');assert.equal(x.form.elements.PrivateKeyFile.value,'');assert(x.state.textContent.includes('已启用'));assert(x.fields.every(x=>!x.disabled));
});
test('oversized private key and missing test community never issue requests',async()=>{
    for(const options of [{size:16385},{community:''}]){const x=setup({},options);await x.run('test');assert.equal(x.requests.length,0);assert.equal(x.result.dataset.error,'true');}
});
test('unconfirmed save retains draft and instructs re-reading instead of automatic retry',async()=>{
    const x=setup({}, {fail:true});await x.run('save');assert.equal(x.requests.length,1);assert.equal(x.form.elements.PrivateKeyFile.value,'key.pem');assert(x.result.children[0].textContent.includes('重新读取'));assert(x.fields.every(x=>!x.disabled));
});
