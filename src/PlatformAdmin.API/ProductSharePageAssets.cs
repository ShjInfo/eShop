using System.Globalization;
using System.Text.Encodings.Web;
using eShop.ProductDisplay;

namespace eShop.PlatformAdmin.API;

internal static class ProductSharePageAssets
{
    internal static string Render(ProductShareDocument product)
    {
        static string E(string? value) => HtmlEncoder.Default.Encode(value ?? "");
        static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);
        var now = DateTimeOffset.UtcNow;
        var input = product.Display ?? new(product.Price);
        var state = ProductDisplayPresenter.Present(input, now);
        var image = product.HasImage ? $"<img class=photo src='?image=1' alt='{E(product.Name)}'>" : "<div class=placeholder>暂无商品图片</div>";
        var original = state.HasActiveOffer ? $"<del class=original>{Money(input.Price)}</del>" : "";
        var badges = string.Concat(state.Badges.Select(tag => $"<span class=badge title='{E(tag.Description)}'>{E(tag.Label)}</span>"));
        var stars = $"<span class=stars title='{E(state.RatingDescription)}' aria-label='{E(state.RatingDescription)}'><span class=lit>{new string('★', state.RatingStars)}</span><span class=dim>{new string('★', 5 - state.RatingStars)}</span></span>";
        var countdown = "";
        if (state.CountdownTarget is { } target)
        {
            var remaining = TimeSpan.FromSeconds(Math.Max(0, Math.Ceiling((target - now).TotalSeconds)));
            var caption = state.Upcoming ? "距活动开始" : "距活动结束";
            countdown = $"<span class=countdown data-target='{target.ToUnixTimeMilliseconds()}' data-now='{now.ToUnixTimeMilliseconds()}' data-label='{caption}' title='{caption}，天：时：分：秒' role=timer><span class=clock-icon>◷</span><span data-days>{remaining.Days}天</span><span class=clock data-clock>{remaining:hh\\:mm\\:ss}</span></span>";
        }
        var parts = product.Components.Length == 0 ? "" : "<h2>组合内容</h2><ul>" + string.Concat(product.Components.Select(part => $"<li>{E(part)}</li>")) + "</ul>";
        var preview = product.IsPreview ? "<span class=preview>模拟数据 · 仅用于显示验收</span>" : "";
        var symbol = product.Currency switch { "CNY" => "¥", "USD" => "$", "EUR" => "€", _ => "" };
        var fixture = product.Target?.PreviewDay is { } day
            ? CatalogPreviewData.Create(day).SingleOrDefault(row => row.Id == product.Target.Id) : null;
        var lines = fixture is null ? [] : fixture.Components.Length > 0 ? fixture.Components : [new PreviewComponent(fixture.Id, fixture.Name, 1)];
        var previewLines = E(System.Text.Json.JsonSerializer.Serialize(lines, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
        return $"""
            <div class=shop>{E(product.ShopName)}{preview}</div>{image}<h1>{E(product.Name)}</h1>
            <div class=price><span class=symbol>{E(symbol)}</span><strong>{Money(state.Price)}</strong>{original}<small class=caption>{E(state.PriceCaption)}</small><small>{E(product.Currency)}</small></div>
            <div class=benefits><div class=badges>{badges}</div>{stars}</div>
            <div class=activity><span>{E(state.Note)}</span>{countdown}</div>
            <div class=description>{E(product.Description)}</div>{parts}
            <p class=note>规格商品请在街商汇 App 中选择规格；价格、优惠及库存以结算为准。</p>
            <div id=cart-status class=cart-status role=status aria-live=polite></div>
            <button id=cart-add class=cart-add title=加入购物车 aria-label=加入购物车 data-preview='{product.IsPreview.ToString().ToLowerInvariant()}' data-lines='{previewLines}' data-day='{product.Target?.PreviewDay:yyyy-MM-dd}'>
              <svg viewBox='0 0 14 14' aria-hidden=true><path d='M7 2v10M2 7h10' fill=none stroke=currentColor stroke-width=2 stroke-linecap=round /></svg>
            </button>
            <dialog id=cart-login><form id=cart-login-form><h2>登录街商汇后加购</h2>
              <label>用户名<input name=userName autocomplete=username required maxlength=256></label>
              <label>密码<input name=password type=password autocomplete=current-password required></label>
              <p id=cart-login-error role=alert></p><button type=submit>登录并加入购物车</button><button type=button id=cart-login-cancel>取消</button>
            </form></dialog>
            <script src='?script=1' defer></script>
            """;
    }

    internal const string Style = """
        .photo{max-height:360px}.price{display:flex;gap:8px;align-items:baseline;flex-wrap:wrap}.price strong{font-size:30px}.price .symbol{font-size:18px;margin-right:-6px}
        .original{font-size:13px;color:#999;font-weight:400}.price .caption{color:#e1251b}.benefits{display:flex;align-items:center;justify-content:space-between;gap:12px;margin-top:14px}
        .badges{display:flex;flex-wrap:wrap;gap:6px}.badge{background:#fff0f2;color:#d92b43;border-radius:4px;padding:2px 7px;font-size:12px;cursor:help}
        .stars{white-space:nowrap;font-size:19px;letter-spacing:1px;cursor:help}.lit{color:#d99a1a}.dim{color:#d1d5db}
        .activity{display:flex;align-items:center;flex-wrap:wrap;gap:10px;color:#777;font-size:12px;margin:10px 0}.countdown{display:inline-flex;align-items:center;gap:4px;font-size:11px}
        .clock-icon{color:#29965a;font-size:16px}.clock{display:inline-flex;align-items:center;justify-content:center;width:74px;height:18px;background:#10241b;color:#79ffad;border-radius:3px;font:12px monospace}
        .clock svg{width:70px;height:16px}.segment-lit{fill:#79ffad;filter:drop-shadow(0 0 .45px #79ffad)}.segment-dim{fill:#203d2d}
        .preview{display:inline-block;font-size:11px;background:#fff6df;color:#8b651c;border-radius:4px;padding:2px 8px;margin-left:12px}
        main{position:relative}.cart-add{position:absolute;right:24px;bottom:24px;z-index:1000;width:26px;height:26px;display:flex;align-items:center;justify-content:center;padding:0;border:0;border-radius:50%;background:#27804d;color:white;opacity:.72;cursor:pointer;box-shadow:0 2px 8px #0003;transition:transform .15s,background .15s,opacity .15s}
        .cart-add svg{width:14px;height:14px;display:block}.cart-add:hover,.cart-add:focus-visible{background:#e1251b;opacity:.9;transform:scale(1.18)}.cart-add:disabled{cursor:wait;opacity:.4}
        .cart-status{position:absolute;right:64px;bottom:22px;z-index:999;max-width:min(560px,calc(100vw - 92px));padding:5px 10px;border-radius:8px;background:#fffef0f0;color:#247847;font-size:12px;box-shadow:0 2px 8px #0002;white-space:pre-line}.cart-status:empty{display:none}
        dialog{border:0;border-radius:12px;max-width:360px;padding:24px}dialog::backdrop{background:#0006}dialog label{display:block;margin:12px 0}dialog input{display:block;padding:8px;width:100%}dialog button{padding:7px 10px;margin-right:8px}#cart-login-error{color:#c62828;font-size:13px}
        """;

    internal const string Script = """
        (()=>{'use strict';
        const masks=[63,6,91,79,102,109,125,7,127,111];
        const bars=[[1,0,6,1.5],[6.5,1,1.5,6],[6.5,8,1.5,6],[1,14,6,1.5],[0,8,1.5,6],[0,1,1.5,6],[1,7,6,1.5]];
        const ns='http://www.w3.org/2000/svg';
        function shape(name,attrs){const n=document.createElementNS(ns,name);for(const[k,v]of Object.entries(attrs))n.setAttribute(k,String(v));return n;}
        function draw(text,node){const svg=shape('svg',{viewBox:'0 0 68 16','aria-hidden':'true'});let x=0;
          for(const ch of text){const g=shape('g',{transform:`translate(${x},0)`});if(ch===':'){
            for(const y of [5,11])g.append(shape('circle',{cx:1,cy:y,r:.8,class:'segment-lit'}));x+=4;
          }else{const mask=masks[Number(ch)];bars.forEach((b,i)=>g.append(shape('rect',{x:b[0],y:b[1],width:b[2],height:b[3],rx:.45,class:mask&(1<<i)?'segment-lit':'segment-dim'})));x+=10;}
          svg.append(g);}node.replaceChildren(svg);}
        for(const el of document.querySelectorAll('.countdown')){
          const target=Number(el.dataset.target),serverNow=Number(el.dataset.now),started=performance.now();let reloading=false;
          function tick(){const seconds=Math.max(0,Math.ceil((target-serverNow-(performance.now()-started))/1000));
            const days=Math.floor(seconds/86400),hours=Math.floor(seconds%86400/3600),minutes=Math.floor(seconds%3600/60),secs=seconds%60;
            const text=[hours,minutes,secs].map(n=>String(n).padStart(2,'0')).join(':');
            el.querySelector('[data-days]').textContent=days+'天';draw(text,el.querySelector('[data-clock]'));
            el.setAttribute('aria-label',`${el.dataset.label}：${days}天 ${text}`);
            if(seconds===0&&!reloading){reloading=true;setTimeout(()=>location.reload(),300);}}
          tick();setInterval(tick,1000);
        }
        const add=document.getElementById('cart-add'),status=document.getElementById('cart-status'),dialog=document.getElementById('cart-login'),form=document.getElementById('cart-login-form');
        if(!add)return;
        const path=location.pathname.replace(/\/$/,''),share=path.slice(0,path.indexOf('/share/'))+'/share',prefix=share.endsWith('/platform-admin-api/share')?share.replace(/\/platform-admin-api\/share$/,''):'';
        const headers={'Content-Type':'application/json','X-Product-Cart':'1'};
        async function command(url,body={},extra={}){return fetch(url,{method:'POST',credentials:'same-origin',headers:{...headers,...extra},body:JSON.stringify(body)});}
        async function message(response){try{const data=await response.json();return data.detail||data.message||'暂时无法加入购物车，请稍后重试。';}catch{return '暂时无法加入购物车，请稍后重试。';}}
        function summary(singles,groups,physical){return '当前购物车：单品 '+singles+' 件、组合 '+groups+' 组，实物共 '+physical+' 件。';}
        function previewAdd(){const key='eshop-preview-cart-v2:'+add.dataset.day,parts=JSON.parse(add.dataset.lines);
          const cart=JSON.parse(sessionStorage.getItem(key)||'{"singles":[],"bundles":[]}');if(!Array.isArray(cart.singles)||!Array.isArray(cart.bundles)||!parts.length)throw Error('模拟购物车数据不可用。');
          for(const part of parts)if(!Number.isSafeInteger(part.quantity)||part.quantity<1)throw Error('组合数量无效。');
          if(parts.length>1){const id=path.split('/').pop(),row=cart.bundles.find(row=>row.id===id);if(row)row.quantity++;else cart.bundles.push({id,quantity:1,components:parts});}
          else{const part=parts[0],row=cart.singles.find(row=>row.productId===part.productId);if(row)row.quantity+=part.quantity;else cart.singles.push({...part});}
          const singles=cart.singles.reduce((sum,row)=>sum+row.quantity,0),groups=cart.bundles.reduce((sum,row)=>sum+row.quantity,0);
          const physical=singles+cart.bundles.reduce((sum,row)=>sum+row.quantity*row.components.reduce((units,part)=>units+part.quantity,0),0);
          sessionStorage.setItem(key,JSON.stringify(cart));status.textContent=(parts.length>1?'整组已加入':'已加入一件')+' · 模拟数据 · '+summary(singles,groups,physical);}
        async function addItem(){add.disabled=true;try{if(add.dataset.preview==='true'){previewAdd();return;}
          const response=await command(path+'/cart');if(response.status===401){status.textContent='请登录后加入购物车。';dialog.showModal();return;}
          if(!response.ok)throw Error(await message(response));const result=await response.json();status.textContent=result.message+' '+summary(result.singleItemCount,result.bundleGroupCount,result.physicalItemCount);
        }catch(error){status.textContent=error.message||'网络连接失败，请稍后重试。';}finally{add.disabled=false;}}
        add.addEventListener('click',addItem);document.getElementById('cart-login-cancel').addEventListener('click',()=>dialog.close());
        form.addEventListener('submit',async event=>{event.preventDefault();const submit=form.querySelector('[type=submit]'),error=document.getElementById('cart-login-error');submit.disabled=true;error.textContent='';
          try{let machineId=sessionStorage.getItem('eshop-product-cart-device');if(!machineId){machineId=crypto.randomUUID();sessionStorage.setItem('eshop-product-cart-device',machineId);}
            const response=await fetch(prefix+'/identity/api/identity/auth/login',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({userName:form.elements.userName.value,password:form.elements.password.value,machineId})});
            if(!response.ok)throw Error('登录失败，请检查账号和密码。');const token=await response.json();if(!token.access_token)throw Error('登录未返回有效会话。');
            const session=await command(share+'/session',{}, {Authorization:'Bearer '+token.access_token});if(!session.ok)throw Error('账号会话不可用，请重新登录。');
            dialog.close();await addItem();
          }catch(reason){error.textContent=reason.message||'登录服务暂不可用。';}finally{form.elements.password.value='';submit.disabled=false;}});
        })();
        """;
}
