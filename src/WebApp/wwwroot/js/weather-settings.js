(()=>{'use strict';
const form=document.querySelector('[data-weather-settings]');if(!form)return;
const result=form.querySelector('[data-weather-settings-result]');let busy=false;
const line=(text,tag='p')=>{const el=document.createElement(tag);el.textContent=text;result.append(el);};
function show(message,error=false){result.replaceChildren();result.hidden=false;result.dataset.error=String(error);line(message,'strong');}
form.addEventListener('submit',async event=>{
    event.preventDefault();if(busy)return;
    const command=event.submitter?.value==='test'?'test':'save',body=new FormData(form),file=body.get('PrivateKeyFile');
    if(file&&file.size>16384){show('私钥文件不能超过16KB。',true);return;}
    if(command==='test'&&!body.get('CommunityId')){show('请选择用于测试的平台小区。',true);return;}
    busy=true;const fieldsets=[...form.querySelectorAll('fieldset')];fieldsets.forEach(f=>f.disabled=true);form.setAttribute('aria-busy','true');show(command==='test'?'正在测试JWT连接…':'正在保存配置…');
    try{
        const reply=await fetch('/maintenance/weather/'+command,{method:'POST',body,credentials:'same-origin',headers:{Accept:'application/json'}});
        const content=reply.headers.get('content-type')||'';const value=content.includes('json')?await reply.json():null;
        if(!reply.ok){show(value?.detail||value?.title||(reply.status===400?'配置或文件无效，请核对后重试。':'请求未完成，请重新读取配置后核对。'),true);return;}
        if(!value){show('服务返回结果无法读取，请重新读取配置核对。',true);return;}
        if(command==='save'){
            form.elements.Revision.value=String(value.revision);form.elements.PrivateKeyFile.value='';
            document.querySelector('[data-weather-configuration-state]').textContent='和风天气 · JWT · '+(value.enabled?'已启用':'已停用')+' · 来源：维护后台';
            document.querySelector('[data-weather-key-state]').textContent=value.hasPrivateKey?'私钥已配置':'尚未配置私钥';
            document.querySelector('[data-weather-key-fingerprint]').textContent=value.keyFingerprint?'公钥DER的SHA-256指纹：'+value.keyFingerprint:'';
            show(value.enabled?'配置已保存并启用，街图后续查询使用新配置。':'配置已保存，街图天气已停用。');
        }else{
            show(value.message,!value.success);line('测试小区：'+value.communityName+' · '+new Intl.DateTimeFormat('zh-CN',{timeZone:'Asia/Shanghai',hour:'2-digit',minute:'2-digit',second:'2-digit',hourCycle:'h23'}).format(new Date(value.testedAt)));
            if(value.weather?.available){const w=value.weather;line(w.text+' · '+w.temperature+'℃ · 体感 '+w.feelsLike+'℃ · '+w.wind+' · 湿度 '+w.humidity+'%');if(w.observedAt)line('观测时间：'+new Intl.DateTimeFormat('zh-CN',{timeZone:'Asia/Shanghai',month:'2-digit',day:'2-digit',hour:'2-digit',minute:'2-digit',hourCycle:'h23'}).format(new Date(w.observedAt)));for(const source of w.attribution||['和风天气'])line(source==='和风天气'?'天气数据：和风天气':source);}
        }
    }catch{show(command==='save'?'保存结果未确认，请先重新读取配置核对，不要重复提交。':'连接测试未完成，请检查网络后重试。',true);}
    finally{busy=false;fieldsets.forEach(f=>f.disabled=false);form.removeAttribute('aria-busy');}
});
})();
