(() => {
    const root = document.querySelector('[data-contacts]');
    if (!root?.dataset.token) return;
    const find = selector => root.querySelector(selector);
    const status = find('[data-contact-status]');
    const form = find('[data-contact-preview]');
    const input = form.elements.code;
    const requestButton = find('[data-contact-request]');
    const video = find('[data-contact-video]');
    const stopButton = find('[data-contact-stop]');
    const canvas = document.createElement('canvas');
    const context = canvas.getContext('2d', { willReadFrequently: true });
    let stream, timer, candidate, myCard, lastRequest, scanGeneration = 0, previewGeneration = 0, source='名片码', stopped=false, refreshing=false;
    const abort=new AbortController(), dialog=find('[data-contact-dialog]');

    async function command(action, value = {}) {
        const response = await fetch('/messages/contact-command/' + action, {
            method: 'POST', credentials: 'same-origin', cache: 'no-store', redirect: 'manual',
            headers: {
                'Content-Type': 'application/json',
                'RequestVerificationToken': find('input[name="__RequestVerificationToken"]').value,
                'X-Chat-Token': root.dataset.token
            },
            signal:abort.signal, body: JSON.stringify(value)
        });
        if (!response.ok) {
            let error;
            try { error = await response.json(); } catch { }
            if(response.type==='opaqueredirect'||response.status===401||response.status===403||(response.status===409&&/账号|登录|页面/.test(error?.detail||''))){
                stopped=true;stop();clearPreview();myCard=null;find('[data-card-view]').hidden=true;
                document.querySelectorAll('[data-contact-request-rows],.message-contacts').forEach(node=>node.replaceChildren());
                root.querySelectorAll('input:not([type=hidden])').forEach(node=>node.value='');
                find('[data-card-qr]').removeAttribute('src');find('[data-card-name]').textContent='';find('[data-contact-chat]').hidden=true;
                dialog.querySelectorAll('button,input').forEach(node=>node.disabled=true);
                find('[data-contact-close]').disabled=false;
            }
            throw new Error(error?.detail || '操作未完成，请刷新通讯录后重试。');
        }
        return response.json();
    }
    async function run(button, action) {
        button.disabled = true;
        status.textContent = '';
        try { await action(); } catch (error) { status.textContent = error.message; }
        finally { if(!stopped)button.disabled = false; expiry(); }
    }
    function clearPreview() {
        previewGeneration++;
        candidate = null;
        requestButton.hidden = true;
        find('[data-contact-name]').textContent = '';
        find('[data-contact-candidate]').hidden=true;
    }
    async function preview(code) {
        clearPreview();
        const generation = previewGeneration;
        const card = await command('preview', { code });
        if (generation !== previewGeneration) return;
        candidate = card;
        find('[data-contact-name]').textContent = card.name;
        find('[data-contact-avatar]').textContent=Array.from(card.name)[0]||'人';
        find('[data-contact-source]').textContent=source;
        find('[data-contact-candidate]').hidden=false;
        requestButton.hidden = false;
    }
    function stop() {
        scanGeneration++;
        clearTimeout(timer);
        stream?.getTracks().forEach(track => track.stop());
        stream = null;
        video.srcObject = null;
        video.hidden = stopButton.hidden = true;
    }
    function decode(source, width, height) {
        const ratio = Math.min(1, 1280 / Math.max(width, height));
        canvas.width = width * ratio;
        canvas.height = height * ratio;
        context.drawImage(source, 0, 0, canvas.width, canvas.height);
        const pixels = context.getImageData(0, 0, canvas.width, canvas.height);
        return window.jsQR(pixels.data, pixels.width, pixels.height)?.data;
    }
    async function acceptScan(code) {
        stop();
        input.value = code;
        await preview(code);
    }
    input.oninput = ()=>{source='名片码';clearPreview();};
    form.onsubmit = event => {
        event.preventDefault();
        run(event.submitter, () => preview(input.value.trim()));
    };
    requestButton.onclick = () => run(requestButton, async () => {
        if (!candidate) return;
        if(new Date(candidate.expiresOnUtc)<=new Date())throw Error('名片已过期，请对方获取有效名片后重试。');
        const result=await command('request', { code: candidate.code });
        lastRequest=result.id;clearPreview();input.value='';status.textContent=resultText(result);await refresh();
    });
    find('[data-card]').onclick = event => run(event.currentTarget, async () => {
        const card = await command('card');
        myCard=card;find('[data-card-name]').textContent = card.name;
        find('[data-card-qr]').src = card.qr;
        find('[data-card-code]').value = card.code;
        find('[data-card-link]').value=card.inviteUrl;find('[data-card-open]').href=card.previewUrl||card.inviteUrl;
        find('[data-card-save]').href=card.qr;
        find('[data-card-expiry]').textContent = '有效至 ' + new Date(card.expiresOnUtc).toLocaleTimeString();
        find('[data-card-view]').hidden = false;
    });
    find('[data-card-share]').onsubmit = event => {
        event.preventDefault();
        run(event.submitter, async () => {
            const row=await command('share', { userName: event.currentTarget?.elements.userName.value ?? find('[name=userName]').value });
            lastRequest=row.id;find('[name=userName]').value='';status.textContent=resultText(row);await refresh();
        });
    };
    find('[data-contact-photo]').onchange = async event => {
        const file = event.currentTarget.files[0];source='二维码图片';event.currentTarget.value='';
        if (!file) return;
        stop();
        const generation=scanGeneration;
        try {
            if (file.size > 10 * 1024 * 1024) throw new Error('请选择小于 10 MB 的二维码图片。');
            const bitmap = await createImageBitmap(file, { resizeWidth: 1200, resizeQuality: 'high' });
            try {
                const code = decode(bitmap, bitmap.width, bitmap.height);
                if(stopped||generation!==scanGeneration)return;
                if (!code) throw new Error('图片中未识别到二维码。');
                await acceptScan(code);
            } finally { bitmap.close(); }
        } catch (error) { status.textContent = error.message; }
    };
    find('[data-contact-camera]').onclick = event => run(event.currentTarget, async () => {
        stop();source='相机扫码';
        const generation = scanGeneration;
        if (!navigator.mediaDevices?.getUserMedia) throw new Error('当前环境无法打开相机，可选择图片或使用扫码枪。');
        const media = await navigator.mediaDevices.getUserMedia({ video: { facingMode: { ideal: 'environment' } }, audio: false });
        if (generation !== scanGeneration) { media.getTracks().forEach(track => track.stop()); return; }
        stream = media;
        video.srcObject = stream;
        video.hidden = stopButton.hidden = false;
        try { await video.play(); } catch (error) { stop(); throw error; }
        async function scan() {
            if (generation !== scanGeneration) return;
            try {
                const code = video.videoWidth && decode(video, video.videoWidth, video.videoHeight);
                if (code) { await acceptScan(code); return; }
                timer = setTimeout(scan, 250);
            } catch (error) { stop(); status.textContent = error.message; }
        }
        scan();
    });
    stopButton.onclick = stop;
    window.addEventListener('pagehide', () => { stopped=true;abort.abort();stop();clearPreview();clearInterval(poll);clearInterval(clock); });
    function resultText(row) {
        return row.state==='Accepted'?'已添加，可打开私聊核对本机设备。':row.state==='Declined'?'该申请已被拒绝，暂不能重复申请。':'申请已发送，等待对方同意。可以关闭浮窗继续工作。';
    }
    function expiry() {
        if(candidate){const seconds=Math.max(0,Math.ceil((new Date(candidate.expiresOnUtc)-Date.now())/1000));
            find('[data-contact-expiry]').textContent=seconds?`名片有效期剩余 ${Math.floor(seconds/60)}:${String(seconds%60).padStart(2,'0')}`:'名片已过期，请对方获取有效名片。';
            requestButton.disabled=seconds===0;}
        if(myCard){const seconds=Math.max(0,Math.ceil((new Date(myCard.expiresOnUtc)-Date.now())/1000));find('[data-card-expiry]').textContent=seconds?`有效期剩余 ${Math.floor(seconds/60)}:${String(seconds%60).padStart(2,'0')}（获取时可能继续使用原有效码）`:'名片已过期，请获取有效名片。';find('[data-card-save]').hidden=seconds===0;}
    }
    function add(parent,tag,text){const node=document.createElement(tag);if(text)node.textContent=text;parent.append(node);return node;}
    function render(rows){
        const chat=find('[data-contact-chat]');const accepted=rows.find(row=>row.id===lastRequest&&row.state==='Accepted');
        chat.hidden=!accepted;if(accepted){chat.href='/messages/contacts/'+accepted.id+'/private';status.textContent='对方已同意添加，请在私聊中核对本机设备。';}
        for(const area of document.querySelectorAll('[data-contact-request-rows]')){area.replaceChildren();
            const requests=rows.filter(row=>row.state!=='Accepted');
            area.parentElement.querySelector('[data-contact-request-count]').textContent=String(rows.filter(row=>row.state==='Pending').length);
            if(!requests.length)add(area,'p','暂无待处理申请。');
            for(const row of requests){const item=add(area,'section');add(item,'strong',row.name);
                add(item,'small',row.state==='Declined'?'已拒绝':row.incoming?'收到添加申请':'等待对方同意');
                if(row.updatedOnUtc)add(item,'time',new Date(row.updatedOnUtc).toLocaleString());
                if(row.state==='Pending'&&row.incoming)for(const [text,accept] of [['同意添加',true],['拒绝',false]]){
                    const button=add(item,'button',text);button.type='button';button.onclick=()=>run(button,async()=>{
                        await command('decision',{id:row.id,accept});await refresh();});}
            }
        }
        for(const nav of document.querySelectorAll('.message-contacts'))for(const row of rows.filter(row=>row.state==='Accepted')){
            nav.querySelectorAll('p.workspace-muted').forEach(node=>{if(node.textContent==='暂无联系人。')node.remove();});
            const href='/messages/contacts/'+row.id+'/private';
            if(!nav.querySelector(`a[href="${href}"]`)){let list=nav.querySelector('ul');if(!list)list=add(nav,'ul');const link=add(add(list,'li'),'a',row.name);link.href=href;link.className='message-directory-entry';}
        }
        document.dispatchEvent(new CustomEvent('jsh-contacts-changed',{detail:rows}));
    }
    async function refresh(){
        if(stopped||refreshing||document.hidden)return;
        refreshing=true;try{render(await command('list'));}catch(issue){if(dialog.open)status.textContent=issue.message;}finally{refreshing=false;}
    }
    function tab(name){stop();root.querySelectorAll('[data-contact-panel]').forEach(panel=>panel.hidden=panel.dataset.contactPanel!==name);root.querySelectorAll('[data-contact-tab]').forEach(button=>button.setAttribute('aria-pressed',String(button.dataset.contactTab===name)));}
    let discovery;
    const allowDiscovery=find('[data-discovery-allow]'),discoveryHint=find('[data-discovery-hint]');
    async function loadDiscovery(){if(!allowDiscovery)return;try{discovery=await command('discovery-settings');allowDiscovery.checked=discovery.allowPhoneDiscovery;allowDiscovery.disabled=!discovery.phoneVerified;discoveryHint.textContent=discovery.phoneVerified?'默认关闭，可随时关闭；原有联系人保留。':'请先在账号安全中验证手机号，才能开启被找到。';}catch{allowDiscovery.disabled=true;discoveryHint.textContent='发现设置暂不可用，仍可使用名片或邀请链接添加。';}}
    if(allowDiscovery)allowDiscovery.onchange=async()=>{allowDiscovery.disabled=true;try{discovery=await command('discovery-save',{discoverContacts:discovery.discoverContacts,allowPhoneDiscovery:allowDiscovery.checked,consentVersion:1});discoveryHint.textContent='设置已保存。';}catch(error){status.textContent=error.message;}finally{await loadDiscovery();}};
    function open(name='add'){tab(name);if(!dialog.open)dialog.showModal();expiry();void loadDiscovery();}
    document.querySelectorAll('[data-contact-open]').forEach(button=>button.addEventListener('click',event=>{event.preventDefault();open(button.dataset.contactOpen==='card'?'card':'add');}));
    root.querySelectorAll('[data-contact-tab]').forEach(button=>button.onclick=()=>tab(button.dataset.contactTab));
    find('[data-contact-close]').onclick=()=>dialog.close();dialog.addEventListener('close',()=>{stop();clearPreview();});
    find('[data-card-copy]').onclick=event=>run(event.currentTarget,async()=>{if(!myCard||new Date(myCard.expiresOnUtc)<=new Date())throw Error('请先获取有效名片。');await navigator.clipboard.writeText(myCard.code);status.textContent='名片码已复制。';});
    find('[data-card-link-copy]').onclick=event=>run(event.currentTarget,async()=>{if(!myCard||new Date(myCard.expiresOnUtc)<=new Date())throw Error('请先获取有效名片。');await navigator.clipboard.writeText(myCard.inviteUrl);status.textContent='邀请链接已复制，打开后先核对名片。';});
    find('[data-card-link-share]').onclick=event=>run(event.currentTarget,async()=>{if(!myCard||new Date(myCard.expiresOnUtc)<=new Date())throw Error('请先获取有效名片。');if(navigator.share){try{await navigator.share({title:'街商汇联系人邀请',url:myCard.inviteUrl});}catch(error){if(error.name!=='AbortError')throw error;}}else{await navigator.clipboard.writeText(myCard.inviteUrl);status.textContent='已复制邀请链接，可粘贴分享。';}});
    try{render(JSON.parse(find('[data-contact-initial]').content.textContent));}catch{}
    const poll=setInterval(refresh,12000),clock=setInterval(expiry,1000);
    document.addEventListener('visibilitychange',()=>{if(document.hidden)stop();else void refresh();});
    document.addEventListener('jsh-device-verification',event=>{
        const id=event.detail?.id;if(!id||!document.querySelector('.message-contacts'))return;
        for(const link of document.querySelectorAll(`.message-contacts a[href="/messages/contacts/${id}/private"]`)){
        let label=link.querySelector('[data-device-verification]');if(!label){label=add(link,'small');label.dataset.deviceVerification='';}
        label.textContent=event.detail.ready?'本机已核对':'本机待核对';
        }
    });
    window.jshContactManager={command,refresh,open};
    if(root.dataset.autoOpen==='true')open();
    if(root.dataset.invite){source='邀请链接';input.value='jsh-contact:'+root.dataset.invite;void run(form.querySelector('button'),()=>preview(input.value));}
})();
