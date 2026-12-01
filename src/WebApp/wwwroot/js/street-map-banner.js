(() => {
    const root = document.querySelector('[data-street-map]');
    if (!root) return;
    const place = root.querySelector('[data-banner-place]');
    const placeName = root.querySelector('[data-banner-place-name]');
    const detail = root.querySelector('[data-banner-place-detail]');
    const clock = root.querySelector('[data-banner-clock]');
    const festival = root.querySelector('[data-banner-festival]');
    const full = new Intl.DateTimeFormat('zh-CN', {timeZone:'Asia/Shanghai',year:'numeric',month:'2-digit',day:'2-digit',weekday:'short',hour:'2-digit',minute:'2-digit',hourCycle:'h23'});
    const compact = new Intl.DateTimeFormat('zh-CN', {timeZone:'Asia/Shanghai',month:'2-digit',day:'2-digit',hour:'2-digit',minute:'2-digit',hourCycle:'h23'});
    let disposed = false, pending = false, loadedDay = '', locationVersion = 0;
    let refreshedAt=0;
    const dayOf = date => new Date(date.getTime()+8*3600000).toISOString().slice(0,10);
    async function refreshCalendar() {
        if (disposed || pending) return;
        pending = true;
        try {
            const response = await fetch('/map/calendar', {cache:'no-store',signal:AbortSignal.timeout(10000)});
            if (!response.ok) return;
            const value = await response.json();
            if (disposed) return;
            festival.innerHTML=value.html||'节日待更新';
            refreshedAt=Date.now();
            loadedDay = value.today;
            render();
        } catch { /* Existing verified dates remain usable while offline. */ }
        finally { pending = false; }
    }
    function render() {
        if (disposed) return;
        const now = new Date(), today = dayOf(now);
        clock.dateTime = now.toISOString();
        clock.title = '公历 '+full.format(now)+'（北京时间）';
        if ((today !== loadedDay||Date.now()-refreshedAt>=60000) && !document.hidden) refreshCalendar();
    }
    function showPlace(name, description) {
        placeName.textContent = name; place.title = description+'，点击查看附近平台小区'; detail.textContent = description;
        place.setAttribute('aria-label',description+'，点击查看附近平台小区');
    }
    root.addEventListener('street-map-current-location',event=>{
        if(disposed)return;
        const community=event.detail.community;
        if(community){
            const distance=community.distanceMeters>=1000?(community.distanceMeters/1000).toFixed(1)+'公里':community.distanceMeters+'米';
            showPlace(community.name,`最近的平台小区：${community.name}，中心点距当前位置${distance}。`);
            root.dataset.currentCommunity=community.id;
            place.dataset.communityId=community.id;
            window.dispatchEvent(new CustomEvent('street-community-context',{detail:community}));
        }else{
            delete root.dataset.currentCommunity;
            delete place.dataset.communityId;
            window.dispatchEvent(new CustomEvent('street-community-context',{detail:null}));
            showPlace(event.detail.communityError?'平台小区暂不可用':'平台小区待配置',event.detail.communityError?'当前位置已获取，平台小区暂时无法读取。':'暂未找到配置中心点的有效平台小区，当前地图以客户位置为中心。');
        }
    });
    window.addEventListener('street-community-selected',event=>{
        const item=event.detail;
        if(disposed||!item?.id||typeof item.name!=='string'||!Number.isFinite(item.latitude)||!Number.isFinite(item.longitude))return;
        showPlace(item.name,'正在浏览平台小区：'+item.name+'。客户实际定位点保持不变。');
        root.dataset.currentCommunity=item.id;place.dataset.communityId=item.id;
        window.dispatchEvent(new CustomEvent('street-community-context',{detail:item}));
    });
    const timer=setInterval(render,60000);
    document.addEventListener('visibilitychange',()=>{if(!document.hidden)render();});
    window.addEventListener('focus',render);
    window.addEventListener('pagehide',()=>{disposed=true;clearInterval(timer);});
    render();
})();
