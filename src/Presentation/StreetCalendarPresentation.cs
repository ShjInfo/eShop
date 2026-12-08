namespace eShop.Festivals;

// The browser and the Windows map WebView use the same compact calendar and community popovers.
public static class StreetCalendarPresentation
{
    public const string Css = """
        [data-street-calendar],[data-community-picker],[data-community-weather]{font:inherit;color:inherit;background:transparent;border:0;padding:0;margin:0;min-height:0;line-height:inherit;cursor:pointer;white-space:nowrap}
        [data-community-weather]{font-size:11px}[data-community-weather][hidden]{display:none}.street-map-place-weather{display:flex;align-items:center;gap:5px;min-width:0}.street-map-place-weather [data-community-picker]{min-width:0;overflow:hidden;text-overflow:ellipsis}.street-map-place-weather [data-community-weather]{flex:none}
        [data-street-calendar]:focus-visible,[data-community-picker]:focus-visible{outline:2px solid #24754c;outline-offset:3px;border-radius:3px}
        .street-popover{position:fixed;inset:auto;box-sizing:border-box;width:350px;max-width:calc(100vw - 16px);max-height:calc(100dvh - 24px);margin:0;padding:12px;border:1px solid #c8d9ce;border-radius:14px;background:#fff;color:#263f32;box-shadow:0 12px 40px #173b2630;font:13px/1.5 system-ui;overflow:auto;overscroll-behavior:contain}
        .street-popover::backdrop{background:#163b251c}.street-popover button{font:inherit;color:inherit;cursor:pointer;border:1px solid #d6e2da;border-radius:7px;background:#fff;min-height:34px;padding:4px 8px}
        .street-popover button:focus-visible{outline:2px solid #24754c;outline-offset:1px}.street-popover button:disabled{opacity:.4;cursor:default}
        .street-popover-heading,.street-calendar-tools{display:flex;gap:6px;align-items:center;justify-content:space-between;margin-bottom:9px}.street-popover-heading strong{font-size:14px;font-weight:600}.street-popover .street-popover-close{border:0;font-size:22px;line-height:1;min-width:34px;padding:0}
        .street-calendar-tools span{font-weight:600}.street-calendar-mode{display:flex;gap:5px}.street-popover [aria-pressed=true]{background:#e9f3ec;border-color:#498766;color:#14532d}
        .street-calendar-grid{display:grid;grid-template-columns:repeat(7,minmax(0,1fr));gap:3px}.street-calendar-weekday{text-align:center;color:#718075;font-size:11px;padding:4px 0}
        .street-popover .street-calendar-day{display:flex;min-width:0;min-height:44px;flex-direction:column;align-items:center;justify-content:center;padding:3px 1px;gap:0;border-color:transparent;font-variant-numeric:tabular-nums}
        .street-calendar-day small{display:block;max-width:100%;font-size:10px;line-height:14px;white-space:nowrap;text-overflow:ellipsis;overflow:hidden}.street-calendar-day.is-outside{color:#9ba69f}.street-calendar-day.is-today{box-shadow:inset 0 0 0 1px #42805b}.street-calendar-day.has-festival small{color:#ab5638;font-weight:600}
        .street-calendar-detail{margin-top:10px;padding-top:10px;border-top:1px solid #e3ebe6;white-space:normal}.street-calendar-detail p{margin:5px 0;font-size:12px}.street-calendar-note{color:#738077;font-size:11px;margin:8px 0 0}.street-calendar-status{font-size:12px;color:#687c6e;white-space:normal}
        .street-almanac{margin-top:9px;padding:8px 10px;border:1px solid #e3dfd2;border-radius:9px;background:#fcfaf5}.street-almanac summary{cursor:pointer;font-weight:600;color:#715337}.street-almanac .almanac-yi{color:#2c6844}.street-almanac .almanac-ji{color:#92523d}.street-almanac p{overflow-wrap:anywhere}.street-almanac .street-calendar-note{font-size:11px}
        .street-community-list{display:grid;gap:7px}.street-popover .street-community-choice{display:flex;align-items:center;justify-content:space-between;gap:8px;text-align:left;white-space:normal;min-height:44px}.street-community-choice small{font-size:11px;white-space:nowrap;color:#738077}.street-community-choice span{overflow-wrap:anywhere}
        @media(prefers-reduced-motion:no-preference){.street-popover[open]{animation:street-popover-in .12s ease-out}@keyframes street-popover-in{from{opacity:0;transform:translateY(-4px)}to{opacity:1;transform:none}}}
        """;

    public const string Script = """
        (()=>{'use strict';
        const zone='Asia/Shanghai', key='jsh.street-calendar.mode';
        const dayKey=date=>new Date(date.getTime()+8*3600000).toISOString().slice(0,10);
        const node=(tag,text,css)=>{const el=document.createElement(tag);if(text!==undefined)el.textContent=text;if(css)el.className=css;return el;};
        const button=(text,label,action)=>{const el=node('button',text);el.type='button';el.setAttribute('aria-label',label);el.onclick=action;return el;};
        function popover(trigger,title){
            const dialog=node('dialog',undefined,'street-popover');dialog.setAttribute('aria-label',title);document.body.append(dialog);
            const heading=node('div',undefined,'street-popover-heading');heading.append(node('strong',title),button('×','关闭'+title,()=>dialog.close()));heading.lastChild.className='street-popover-close';dialog.append(heading);
            trigger.setAttribute('aria-haspopup','dialog');trigger.setAttribute('aria-expanded','false');
            dialog.addEventListener('click',e=>{if(e.target===dialog){const r=dialog.getBoundingClientRect();if(e.clientX<r.left||e.clientX>r.right||e.clientY<r.top||e.clientY>r.bottom)dialog.close();}});
            dialog.addEventListener('close',()=>{trigger.setAttribute('aria-expanded','false');trigger.focus({preventScroll:true});});
            function position(){const r=trigger.getBoundingClientRect();dialog.style.left=Math.max(8,Math.min(r.right-350,innerWidth-dialog.offsetWidth-8))+'px';dialog.style.top=Math.max(8,Math.min(r.bottom+8,innerHeight-dialog.offsetHeight-8))+'px';}
            function open(){document.querySelectorAll('.street-popover[open]').forEach(d=>d.close());dialog.showModal();trigger.setAttribute('aria-expanded','true');position();}
            window.addEventListener('resize',()=>{if(dialog.open)position();});
            return {dialog,open,position};
        }
        document.querySelectorAll('[data-street-calendar]').forEach(trigger=>{
            if(trigger.dataset.calendarMounted)return;trigger.dataset.calendarMounted='true';
            let mode='solar';try{if(localStorage.getItem(key)==='lunar')mode='lunar';}catch{}
            let today=dayKey(new Date()), year=Number(today.slice(0,4)),month=Number(today.slice(5,7)),selected=today,version=0,data=null,todayLunar='',controller;
            const {dialog,open,position}=popover(trigger,'节日日历');
            const almanac=node('div',undefined,'street-almanac-top');dialog.append(almanac);
            const modes=node('div',undefined,'street-calendar-mode');const solar=button('公历','顶部显示公历',()=>setMode('solar')),lunar=button('农历','顶部显示农历',()=>setMode('lunar'));modes.append(solar,lunar);dialog.append(modes);
            const tools=node('div',undefined,'street-calendar-tools'),label=node('span');
            const prev=button('‹','上个月',()=>changeMonth(-1)),next=button('›','下个月',()=>changeMonth(1)),back=button('今天','回到今天',()=>{today=dayKey(new Date());year=Number(today.slice(0,4));month=Number(today.slice(5,7));selected=today;load();});tools.append(prev,label,next,back);dialog.append(tools);
            const status=node('p','','street-calendar-status');status.setAttribute('role','status');dialog.append(status);
            const retry=button('重试','重新读取节日日历',()=>load());retry.hidden=true;dialog.append(retry);
            const grid=node('div',undefined,'street-calendar-grid');grid.setAttribute('role','group');grid.setAttribute('aria-label','公历和农历日期');dialog.append(grid);
            const detail=node('div',undefined,'street-calendar-detail');detail.setAttribute('aria-live','polite');dialog.append(detail,node('p','节日以平台已发布日历为准 · 北京时间','street-calendar-note'));
            function setMode(value){mode=value;try{localStorage.setItem(key,mode);}catch{}paintClock();if(mode==='lunar'&&!todayLunar)loadToday();}
            function paintClock(){
                const now=new Date(),short=new Intl.DateTimeFormat('zh-CN',{timeZone:zone,month:'2-digit',day:'2-digit',hour:'2-digit',minute:'2-digit',hourCycle:'h23'}).format(now);
                const full=new Intl.DateTimeFormat('zh-CN',{timeZone:zone,year:'numeric',month:'2-digit',day:'2-digit',weekday:'short',hour:'2-digit',minute:'2-digit',hourCycle:'h23'}).format(now);
                const time=new Intl.DateTimeFormat('zh-CN',{timeZone:zone,hour:'2-digit',minute:'2-digit',hourCycle:'h23'}).format(now),weekday=new Intl.DateTimeFormat('zh-CN',{timeZone:zone,weekday:'short'}).format(now);
                const fullTarget=trigger.querySelector('[data-banner-time-full]'),compact=trigger.querySelector('[data-banner-time-compact]');
                if(fullTarget)fullTarget.textContent=mode==='lunar'&&todayLunar?'农历 '+todayLunar+' '+weekday+' '+time:'公历 '+full;
                if(compact)compact.textContent=mode==='lunar'&&todayLunar?'农历 '+todayLunar+' '+time:'公历 '+short;
                if(!fullTarget&&!compact)trigger.textContent=mode==='lunar'&&todayLunar?'农历 '+todayLunar+' '+time:'公历 '+short;
                trigger.title=(mode==='lunar'&&todayLunar?'农历 '+todayLunar+'；公历 '+full:'公历 '+full)+'（北京时间），点击打开节日日历';trigger.setAttribute('aria-label',trigger.title);solar.setAttribute('aria-pressed',String(mode==='solar'));lunar.setAttribute('aria-pressed',String(mode==='lunar'));
                const nextDay=dayKey(now);if(nextDay!==today){today=nextDay;todayLunar='';loadToday();}
            }
            async function fetchMonth(y,m,signal){const url=new URL(trigger.dataset.calendarEndpoint,location.href);url.searchParams.set('year',y);url.searchParams.set('month',m);const reply=await fetch(url,{cache:'no-store',signal});if(!reply.ok)throw Error('calendar');return reply.json();}
            async function loadToday(){const requested=today;try{const d=await fetchMonth(Number(requested.slice(0,4)),Number(requested.slice(5,7)),AbortSignal.timeout(10000));if(requested===today){todayLunar=d.days.find(x=>x.date===today)?.lunarFull||'';paintClock();}}catch{}}
            let almanacExpanded=false;
            function paintDetail(day){
                detail.replaceChildren(node('strong',day.date+' · 农历'+day.lunarFull));
                if(day.festivals.length){for(const f of day.festivals){detail.append(node('p',f.name+(f.lunarText?' · '+f.lunarText:'')),node('p',f.description));}}
                else detail.append(node('p','当天暂无平台已发布节日。'));
                almanac.replaceChildren();const a=day.almanac;if(!a)return;
                const panel=node('details',undefined,'street-almanac');panel.open=almanacExpanded;
                const summary=node('summary',a.yearGanZhi+'年 · '+a.monthGanZhi+'月 · '+a.dayGanZhi+'日 · 生肖'+a.zodiac);
                summary.setAttribute('aria-label',day.date+'，农历'+day.lunarFull+'，点击展开或收起黄历详情');
                panel.append(summary,node('p',day.date+' · 农历'+day.lunarFull));
                if(a.solarTerm)panel.append(node('p','节气：'+a.solarTerm));
                panel.append(node('p','宜：'+a.yi.join('、'),'almanac-yi'),node('p','忌：'+a.ji.join('、'),'almanac-ji'),node('p',a.chongSha+' · 值神：'+a.daySpirit),node('p','传统民俗参考，各地历书可能有差异。','street-calendar-note'),node('p','历法资料：'+a.source,'street-calendar-note'));
                panel.addEventListener('toggle',()=>{almanacExpanded=panel.open;position();});almanac.append(panel);
            }
            function paint(){
                grid.replaceChildren();for(const d of ['日','一','二','三','四','五','六'])grid.append(node('span',d,'street-calendar-weekday'));
                for(const day of data.days){const b=button('',day.date+'，农历'+day.lunarFull+(day.festivals.length?'，'+day.festivals.map(x=>x.name).join('、'):''),()=>{selected=day.date;paint();});b.className='street-calendar-day'+(day.inMonth?'':' is-outside')+(day.date===today?' is-today':'')+(day.festivals.length?' has-festival':'');b.setAttribute('aria-pressed',String(selected===day.date));if(day.date===today)b.setAttribute('aria-current','date');b.append(node('span',String(Number(day.date.slice(-2)))),node('small',day.festivals.length?day.festivals[0].name+(day.festivals.length>1?' +'+(day.festivals.length-1):''):day.lunar));grid.append(b);}
                paintDetail(data.days.find(x=>x.date===selected)||data.days.find(x=>x.inMonth));position();
            }
            async function load(){
                controller?.abort();const active=new AbortController();controller=active;const request=++version;grid.replaceChildren();detail.replaceChildren();almanac.replaceChildren();status.textContent='正在读取节日日历…';retry.hidden=true;label.textContent=year+'年'+month+'月';prev.disabled=year===2020&&month===1;next.disabled=year===2100&&month===12;
                const timeout=setTimeout(()=>active.abort(),10000);
                try{const value=await fetchMonth(year,month,active.signal);if(request!==version||!dialog.open)return;data=value;const found=data.days.find(x=>x.date===today);if(found)todayLunar=found.lunarFull;status.textContent='';paintClock();paint();}
                catch(e){if(request===version&&dialog.open){status.textContent='节日日历暂不可用，请重试。';retry.hidden=false;}}
                finally{clearTimeout(timeout);}
            }
            function changeMonth(step){const d=new Date(Date.UTC(year,month-1+step,1));if(d.getUTCFullYear()<2020||d.getUTCFullYear()>2100)return;year=d.getUTCFullYear();month=d.getUTCMonth()+1;selected='';load();}
            trigger.addEventListener('click',()=>{today=dayKey(new Date());year=Number(today.slice(0,4));month=Number(today.slice(5,7));selected=today;almanacExpanded=false;dialog.scrollTop=0;open();load();});dialog.addEventListener('close',()=>{version++;controller?.abort();});
            const timer=setInterval(()=>{if(!document.hidden)paintClock();},30000);window.addEventListener('pagehide',()=>{clearInterval(timer);controller?.abort();});document.addEventListener('visibilitychange',()=>{if(!document.hidden)paintClock();});paintClock();if(mode==='lunar')loadToday();
        });
        document.querySelectorAll('[data-community-picker]').forEach(trigger=>{
            if(trigger.dataset.communityMounted)return;trigger.dataset.communityMounted='true';
            const {dialog,open,position}=popover(trigger,'附近平台小区'),list=node('div',undefined,'street-community-list'),status=node('p','','street-calendar-status');status.setAttribute('role','status');dialog.append(node('p','按距当前地图中心的距离排列，最多20个。','street-calendar-note'),status,list);
            let version=0;const retry=button('重试','重新读取附近平台小区',()=>load());retry.hidden=true;dialog.append(retry);
            async function load(){const request=++version;list.replaceChildren();status.textContent='正在读取附近平台小区…';retry.hidden=true;
                try{const lat=Number(trigger.dataset.latitude),lng=Number(trigger.dataset.longitude);if(!Number.isFinite(lat)||!Number.isFinite(lng)||!trigger.dataset.latitude)throw Error('location');const url=new URL(trigger.dataset.communityEndpoint,location.href);url.searchParams.set('lat',lat);url.searchParams.set('lng',lng);const reply=await fetch(url,{cache:'no-store',signal:AbortSignal.timeout(10000)});if(!reply.ok)throw Error('community');const items=await reply.json();if(request!==version||!dialog.open)return;status.textContent=items.length?'':'暂无已配置中心点的有效平台小区。';
                    for(const item of items){const row=button('','浏览'+item.name,()=>{window.dispatchEvent(new CustomEvent('street-community-selected',{detail:item}));dialog.close();});row.className='street-community-choice';row.append(node('span',item.name),node('small',item.distanceMeters>=1000?(item.distanceMeters/1000).toFixed(1)+'公里':item.distanceMeters+'米'));row.setAttribute('aria-pressed',String(trigger.dataset.communityId===item.id));list.append(row);}position();
                }catch{if(request===version&&dialog.open){status.textContent='附近平台小区暂不可用，请等待地图加载后重试。';retry.hidden=false;}}
            }
            trigger.addEventListener('click',()=>{open();load();});dialog.addEventListener('close',()=>version++);
        });
        document.querySelectorAll('[data-community-weather]').forEach(trigger=>{
            const {dialog,open,position}=popover(trigger,'小区天气'),body=node('div',undefined,'street-calendar-detail');dialog.append(body);
            let current=null,value=null,version=0,refreshed=0,pending=false;
            const glyph=code=>code==='100'||code==='150'?'☀':code.startsWith('3')?'☂':code.startsWith('4')?'❄':code.startsWith('5')?'≋':'☁';
            function paint(){body.replaceChildren(node('strong',current?.name||'小区天气'));if(!value?.available){body.append(node('p',value?.message||'天气暂不可用。'));return;}body.append(node('p',value.text+' · '+value.temperature+'℃'),node('p','体感 '+value.feelsLike+'℃ · '+value.wind+' · 湿度 '+value.humidity+'%'));if(value.observedAt)body.append(node('p','观测时间：'+new Intl.DateTimeFormat('zh-CN',{timeZone:zone,month:'2-digit',day:'2-digit',hour:'2-digit',minute:'2-digit',hourCycle:'h23'}).format(new Date(value.observedAt))+(value.cached?'（缓存）':'')));for(const text of value.attribution||['和风天气'])body.append(node('p',text==='和风天气'?'天气数据：和风天气':text,'street-calendar-note'));position();}
            async function refresh(){if(!current?.id||pending||Date.now()-refreshed<300000)return;const request=version,id=current.id;pending=true;try{const reply=await fetch(trigger.dataset.weatherEndpoint.replace('{id}',encodeURIComponent(id)),{cache:'no-store',signal:AbortSignal.timeout(10000)});if(!reply.ok)throw Error('weather');const data=await reply.json();if(request!==version)return;value=data;refreshed=Date.now();trigger.hidden=!data.available;if(data.available){trigger.textContent=glyph(data.icon)+' '+data.temperature+'° · '+data.text;trigger.title=current.name+' · '+data.text+'，点击查看天气';}if(dialog.open)paint();}catch{if(request===version){value=null;trigger.hidden=true;refreshed=Date.now()-240000;}}finally{pending=false;if(request!==version)refresh();}}
            window.addEventListener('street-community-context',event=>{const next=event.detail;if(next?.id!==current?.id){version++;value=null;refreshed=0;trigger.hidden=true;if(dialog.open)dialog.close();}current=next;refresh();});
            trigger.addEventListener('click',()=>{open();paint();});const timer=setInterval(()=>{if(!document.hidden)refresh();},60000);window.addEventListener('pagehide',()=>clearInterval(timer));
        });
        })();
        """;
}
