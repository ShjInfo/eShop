namespace eShop.PlatformAdmin.API;

internal static class GroupBuyingPages
{
    internal static IResult Workspace() => Results.Content("""
        <!doctype html><html lang="zh-CN"><meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1"><title>小区集采</title>
        <style>body{font:16px system-ui;max-width:72rem;margin:2rem auto;padding:0 1rem}
        nav,form{display:flex;gap:.7rem;flex-wrap:wrap;margin:1rem 0}label{display:grid;gap:.2rem}
        button,input,select{font:inherit;padding:.4rem}pre{overflow:auto;background:#eee;padding:1rem}</style>
        <main><h1>小区集采</h1><a href="/group-buying/ledger">月度公示</a>
        <form id="session"><label>账号 <input name="userName" required autocomplete="username"></label><label>密码 <input name="password" type="password" required autocomplete="current-password"></label><button>登录</button></form>
        <label>簇编号 <input id="cluster" type="number" min="1"></label>
        <label>活动编号 <input id="campaign" type="number" min="1"></label>
        <nav id="operations" aria-label="集采操作"></nav>
        <h2 id="title"></h2><form id="action"></form><p id="status" role="status"></p><pre id="result"></pre></main>
        <script>
        const root='/api/group-buying', $=id=>document.getElementById(id);
        let token='';
        const operations=[
          ['簇管理','POST','/clusters','name:簇名称,hubType:中转点类型(shop/captain),hubShopId#:中转店铺编号,captain:小区长账号标识,latitude#:纬度,longitude#:经度'],
          ['配置成员','PUT','/clusters/{cluster}/members','subject:账号标识,shopId#:店铺编号,role:角色(member/leader/captain)'],
          ['活动编辑','POST','/clusters/{cluster}/campaigns','category:品类,supplierId#:供应商编号,openAt:开放时间(ISO),cutoffAt:截单时间(ISO),deliveryAt:到货时间(ISO),referencePrice#:参考单价,feeRate#:服务费率,tiers!:阶梯价 JSON'],
          ['集采大厅','GET','/clusters/{cluster}/campaigns',''],
          ['报价登记','quote','qty#:报价,validUntil:有效期(ISO)'],
          ['报价审议记录','GET','/campaigns/{campaign}/quotes',''],
          ['报价审议','review','quoteId#:报价编号,reference:结论(approve/reject),note:意见'],
          ['发布活动','open',''],['报名或改量','commit','qty#:承诺量'],['截单','close',''],['发货','ship',''],
          ['中转点收货','receive','shopId#:店铺编号,qty#:实收量,loss#:损耗量'],['确认到货','arrive',''],
          ['店铺确认收货','confirm',''],['登记收款','payment','shopId#:店铺编号,qty#:金额,reference:流水号'],
          ['分账','settle',''],['发布账本','publish',''],['回退状态','rollback','note:原因'],
          ['集采对账','GET','/campaigns/{campaign}/reconciliation','']
        ];
        $('session').onsubmit=async event=>{
          event.preventDefault();
          token='';
          const form=event.target;
          const body=Object.fromEntries(new FormData(form));
          body.machineId=sessionStorage.getItem('group-buying-device') || crypto.randomUUID();
          sessionStorage.setItem('group-buying-device',body.machineId);
          form.reset();
          try{
            const response=await fetch('/identity/api/identity/auth/login',{method:'POST',
              headers:{'Content-Type':'application/json'},body:JSON.stringify(body)});
            if(!response.ok)throw Error('登录失败（HTTP '+response.status+'）');
            token=(await response.json()).access_token;
            $('status').textContent='已登录';
          }catch(error){$('status').textContent=error.message;}
        };
        for(const entry of operations){
          const button=document.createElement('button');button.textContent=entry[0];
          button.onclick=()=>show(entry);$('operations').append(button);
        }
        function show([name,method,path,fields]){
          if(fields===undefined){fields=path;path='/campaigns/{campaign}/actions';}
          $('title').textContent=name;
          const form=$('action');form.replaceChildren();
          for(const field of fields.split(',').filter(Boolean)){
            const [spec,title]=field.split(':');const key=spec.replace(/[#!]$/,'');
            const label=document.createElement('label');label.textContent=title;
            const input=document.createElement('input');input.name=key;input.dataset.format=spec.slice(-1);
            if(spec.endsWith('#')){input.type='number';input.step='any';}
            label.append(input);form.append(label);
          }
          const submit=document.createElement('button');submit.textContent=method==='GET'?'查询':'提交';form.append(submit);
          form.onsubmit=async event=>{
            event.preventDefault();$('result').textContent='';
            try{
              if(!token)throw Error('请先登录。');
              const url=root+path.replace(/\{(cluster|campaign)\}/g,(_,key)=>{
                if(!/^[1-9][0-9]*$/.test($(key).value))throw Error('请填写'+key+'编号。');
                return $(key).value;
              });
              const established=['GET','PUT','POST'].includes(method);
              const body=established?{}:{action:method};
              for(const input of form.querySelectorAll('input')){
                if(!input.value)continue;
                body[input.name]=input.dataset.format==='#'?Number(input.value):
                  input.dataset.format==='!'?JSON.parse(input.value):input.value;
              }
              $('status').textContent='处理中';
              const response=await fetch(url,{method:established?method:'POST',headers:{
                Authorization:'Bearer '+token,'Content-Type':'application/json'},
                body:method==='GET'?undefined:JSON.stringify(body)});
              $('status').textContent=response.ok?'操作完成':'请求失败（HTTP '+response.status+'）';
              const value=await response.text();$('result').textContent=value?JSON.stringify(JSON.parse(value),null,2):'';
            }catch(error){$('status').textContent=error.message;}
          };
        }
        show(operations[3]);
        </script></html>
        """, "text/html; charset=utf-8");
}
