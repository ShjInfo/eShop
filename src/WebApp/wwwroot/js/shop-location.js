document.addEventListener('DOMContentLoaded', () => {
    document.querySelectorAll('[data-location-editor]').forEach(form => {
    const frame = form.querySelector('[data-location-map]');
    if (!frame) return;
    const suggestion = form.querySelector('[data-center-suggestion]');
    let selectionVersion = 0;
    function select(lat, lng, message) {
        if (!Number.isFinite(lat) || !Number.isFinite(lng) || Math.abs(lat) > 90 || Math.abs(lng) > 180 || lat === 0 && lng === 0) return false;
        const latitude = form.elements.namedItem(form.dataset.locationLatitude || 'Latitude');
        const longitude = form.elements.namedItem(form.dataset.locationLongitude || 'Longitude');
        if (!latitude || !longitude) return false;
        latitude.value = String(lat); longitude.value = String(lng);
        selectionVersion++;
        form.querySelector('[data-location-selection]').textContent = message;
        return true;
    }
    suggestion?.addEventListener('click', async () => {
        const version = selectionVersion;
        suggestion.disabled = true;
        try {
            const response = await fetch(suggestion.dataset.centerSuggestion, {headers: {'Accept': 'application/json'}, cache: 'no-store', signal: AbortSignal.timeout(15000)});
            if (!response.ok || response.redirected) throw new Error('建议位置暂不可用，请核对登录及权限后重试。');
            const data = await response.json();
            if (version !== selectionVersion) return;
            if (String(data.version) !== suggestion.dataset.centerVersion) throw new Error('小区资料已更新，请刷新后重新设置中心。');
            if (!data.center) throw new Error(`本小区共${data.totalShops}家店铺，暂无可计算中心的有效位置，请直接在地图上选点。`);
            const {latitude: lat, longitude: lng} = data.center;
            if (!select(lat, lng, `已根据${data.usedShops}/${data.totalShops}家店铺的有效位置建议中心，可在地图微调；核对保存后生效。`)) throw new Error('建议位置无效，请在地图上选点。');
            const url = new URL(frame.src, location.origin);
            url.searchParams.set('lat', String(lat)); url.searchParams.set('lng', String(lng));
            frame.src = url.href;
        } catch (error) {
            if (version === selectionVersion) form.querySelector('[data-location-selection]').textContent = error.message || '建议位置获取失败，请重试。';
        } finally { suggestion.disabled = false; }
    });
    window.addEventListener('message', event => {
        if (event.origin !== location.origin || event.source !== frame.contentWindow || event.data?.type !== 'eshop-location-selected') return;
        const {lat, lng} = event.data;
        if (!Number.isFinite(lat) || !Number.isFinite(lng) || Math.abs(lat) > 90 || Math.abs(lng) > 180 || lat === 0 && lng === 0) return;
        select(lat, lng, suggestion ? '已在地图选择小区中心，核对保存后生效。' : `已选位置：${lat.toFixed(6)}, ${lng.toFixed(6)}（WGS84），保存后生效。`);
    });
    });
});
