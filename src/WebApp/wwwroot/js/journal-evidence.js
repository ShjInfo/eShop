function initializeJournalEvidence(form, tbody) {
    const dialog = form.querySelector('[data-evidence-dialog]');
    if (!dialog) return;
    const shop = form.hasAttribute('data-shop-voucher-evidence');
    const voucherOpener = form.querySelector('[data-evidence-voucher-open]');
    const summaryLabel = shop ? '摘要' : '款项备注';
    const get = name => dialog.querySelector(`[data-evidence-${name}]`);
    const common = '00000000-0000-0000-0000-000000000000';
    const maxSize = 2 * 1024 * 1024;
    const rowKey = row => row.querySelector('[data-evidence-key]');
    const files = new Map(Array.from(form.querySelectorAll('[data-evidence-stored]'), node => [
        node.dataset.evidenceStored,
        { id: node.dataset.evidenceStored, scope: node.dataset.scope, name: node.dataset.name,
            mime: node.dataset.mime || (node.dataset.name.match(/\.png$/i) ? 'image/png' :
                node.dataset.name.match(/\.jpe?g$/i) ? 'image/jpeg' : 'application/pdf'),
            url: node.dataset.url, saved: true }
    ]));
    const removed = new Set();
    const status = get('status');
    const source = get('file');
    const review = get('review');
    const video = dialog.querySelector('video');
    let activeRow, selected, replace, stream, cameraRequest = 0, recognition, edition;

    function id() {
        const bytes = crypto.getRandomValues(new Uint8Array(16));
        bytes[6] = (bytes[6] & 15) | 64;
        bytes[8] = (bytes[8] & 63) | 128;
        const hex = Array.from(bytes, byte => byte.toString(16).padStart(2, '0')).join('');
        return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
    }

    function clearUrl(item) {
        if (item.file) URL.revokeObjectURL(item.url);
    }

    function visibleFiles(row) {
        const scope = row ? rowKey(row).value : common;
        if (shop) return Array.from(files.values()).filter(item => item.scope === scope);
        return Array.from(files.values()).filter(item => item.scope === common || item.scope === scope);
    }

    function updateBadges() {
        const rows = Array.from(tbody.rows);
        const keys = new Set(rows.map(row => rowKey(row).value));
        for (const item of files.values()) {
            if (item.scope === common || keys.has(item.scope)) continue;
            clearUrl(item);
            files.delete(item.id);
        }
        rows.forEach((row, index) => {
            const button = row.querySelector('[data-evidence-open]');
            const badge = row.querySelector('[data-evidence-count]');
            const count = visibleFiles(row).length;
            badge.textContent = count;
            badge.hidden = count === 0;
            button.setAttribute('aria-label', `第${index + 1}行凭据，${count}份`);
        });
        if (voucherOpener) {
            const count = visibleFiles(null).length;
            const badge = voucherOpener.querySelector('[data-evidence-count]');
            badge.textContent = count;
            badge.hidden = count === 0;
            voucherOpener.setAttribute('aria-label', `整张凭证附件，${count}份`);
        }
    }

    function render() {
        const entries = visibleFiles(activeRow);
        selected = entries.find(item => item.id === selected?.id) ?? entries[0];
        const list = get('list');
        list.replaceChildren();
        for (const item of entries) {
            const button = document.createElement('button');
            button.type = 'button';
            button.dataset.evidenceSelect = item.id;
            button.setAttribute('aria-pressed', String(item === selected));
            const name = document.createElement('span');
            name.textContent = item.name;
            const scope = document.createElement('small');
            scope.textContent = item.scope === common ? '整张凭证' : '本分录';
            button.append(name, scope);
            list.append(button);
        }
        const image = get('thumbnail');
        const original = get('original');
        const isImage = selected?.mime.startsWith('image/');
        image.hidden = !isImage;
        image.removeAttribute('src');
        if (isImage) image.src = selected.file ? selected.url : `${selected.url}?preview=true`;
        original.hidden = !selected;
        if (selected) original.href = selected.url;
        get('empty').hidden = Boolean(selected);
        get('actions').hidden = !selected;
        get('recognize').hidden = !isImage;
        review.hidden = !selected?.text;
        get('accept').hidden = !activeRow;
        get('text').value = selected?.text || '';
        get('editor').hidden = true;
    }

    function addFiles(chosen) {
        const isReplacement = Boolean(replace);
        if (chosen.length === 0) return;
        const total = files.size - Number(files.has('legacy'));
        const selectedCount = total - Number(isReplacement && replace.id !== 'legacy') + chosen.length;
        if (selectedCount > 5 || chosen.some(file => file.size === 0 || file.size > maxSize ||
            !/\.(pdf|png|jpe?g)$/i.test(file.name))) {
            status.textContent = '最多保存 5 份凭据，新文件须为 2 MB 以内的 PDF、PNG 或 JPEG。';
            replace = null;
            return;
        }
        const scope = replace?.scope ?? newScope(get('scope').value === 'voucher');
        if (replace) clearUrl(replace);
        if (replace?.id === 'legacy') {
            removed.add('legacy');
            files.delete('legacy');
            replace = null;
        }
        for (const file of chosen) {
            const item = { id: replace?.id || id(), scope, name: file.name, file, url: URL.createObjectURL(file),
                mime: /\.pdf$/i.test(file.name) ? 'application/pdf' : /\.png$/i.test(file.name) ? 'image/png' : 'image/jpeg',
                saved: replace?.saved };
            files.set(item.id, item);
            selected = item;
        }
        replace = null;
        status.textContent = '';
        updateBadges();
        render();
        listSelection()?.focus();
    }

    const listSelection = () => get('list').querySelector('[aria-pressed="true"]');

    function newScope(wholeVoucher) {
        if (wholeVoucher) return common;
        const key = rowKey(activeRow);
        return key.value || (key.value = id());
    }

    function clearUnusedKey(row) {
        if (!row) return;
        const key = rowKey(row);
        if (!Array.from(files.values()).some(item => item.scope === key.value)) key.value = '';
    }

    async function applyEdit() {
        const item = selected;
        const field = get('name');
        const base = field.value.trim();
        if (!base || /[\\/:*?"<>|\x00-\x1f]/.test(base)) {
            status.textContent = '请输入有效的文件名。';
            field.focus();
            return;
        }
        const wholeVoucher = shop ? !activeRow : get('edit-scope').value === 'voucher';
        const name = base + (item.name.match(/\.[^.]+$/)?.[0] || '');
        if (name === item.name && item.scope === (wholeVoucher ? common : rowKey(activeRow).value)) {
            get('editor').hidden = true;
            get('edit').focus();
            return;
        }
        if (item.id === 'legacy' && files.size > 5) {
            status.textContent = '请先移除一份凭据，再编辑旧附件。';
            return;
        }
        edition?.abort();
        const controller = new AbortController();
        edition = controller;
        const apply = get('apply');
        apply.disabled = true;
        try {
            let content = item.file;
            if (!content) {
                const response = await fetch(item.url, { signal: controller.signal });
                if (!response.ok) throw new Error();
                content = await response.blob();
            }
            if (!dialog.open || selected !== item || controller.signal.aborted) return;
            clearUrl(item);
            const file = new File([content], name, { type: content.type });
            const scope = newScope(wholeVoucher);
            if (item.id === 'legacy') {
                files.delete(item.id);
                removed.add('legacy');
            }
            selected = { ...item, id: item.id === 'legacy' ? id() : item.id, scope,
                name, file, url: URL.createObjectURL(file), saved: item.saved && item.id !== 'legacy' };
            files.set(selected.id, selected);
            clearUnusedKey(activeRow);
            updateBadges();
            render();
            get('edit').focus();
            status.textContent = '修改已应用，保存凭证后生效。';
        } catch {
            if (!controller.signal.aborted) status.textContent = '暂时无法读取原件，请重试。';
        } finally {
            if (edition === controller) apply.disabled = false;
        }
    }

    function stopCamera() {
        cameraRequest++;
        stream?.getTracks().forEach(track => track.stop());
        stream = null;
        video.srcObject = null;
        get('live').hidden = true;
    }

    async function startCamera() {
        replace = null;
        status.textContent = '';
        if (matchMedia('(pointer: coarse)').matches) {
            get('capture').click();
            return;
        }
        if (!navigator.mediaDevices?.getUserMedia) {
            status.textContent = '相机需要 HTTPS 或本机地址，也可选择已拍好的照片。';
            return;
        }
        stopCamera();
        const request = cameraRequest;
        try {
            const acquired = await navigator.mediaDevices.getUserMedia({ video: { facingMode: { ideal: 'environment' } }, audio: false });
            if (!dialog.open || request !== cameraRequest) {
                acquired.getTracks().forEach(track => track.stop());
                return;
            }
            stream = acquired;
            video.srcObject = stream;
            get('live').hidden = false;
        } catch {
            if (request === cameraRequest && dialog.open) status.textContent = '无法打开相机，请检查设备或权限，也可选择照片。';
        }
    }

    function photoBlob(image, width, height) {
        const canvas = document.createElement('canvas');
        const scale = Math.min(1, 1600 / Math.max(width, height));
        canvas.width = Math.max(1, Math.round(width * scale));
        canvas.height = Math.max(1, Math.round(height * scale));
        canvas.getContext('2d').drawImage(image, 0, 0, canvas.width, canvas.height);
        return new Promise(resolve => canvas.toBlob(resolve, 'image/jpeg', 0.85));
    }

    function addPhoto(blob, request) {
        if (!dialog.open || request !== cameraRequest) return;
        if (!blob) {
            status.textContent = '照片无法处理，请重新拍摄或选择 JPG、PNG 图片。';
            return;
        }
        addFiles([new File([blob], `拍照-${Date.now()}.jpg`, { type: 'image/jpeg' })]);
    }

    async function snapshot() {
        if (!video.videoWidth || !stream) return;
        const pending = photoBlob(video, video.videoWidth, video.videoHeight);
        stopCamera();
        const request = cameraRequest;
        addPhoto(await pending, request);
    }

    async function recognize() {
        const item = selected;
        const button = get('recognize');
        const controller = new AbortController();
        recognition?.abort();
        recognition = controller;
        button.disabled = true;
        status.textContent = '正在识别…';
        try {
            let file = item.file;
            if (!file) {
                const response = await fetch(item.url, { signal: controller.signal });
                if (!response.ok) throw new Error();
                file = await response.blob();
            }
            const payload = new FormData();
            payload.append('Image', file, item.name);
            payload.append('__RequestVerificationToken', form.elements.__RequestVerificationToken.value);
            if (shop) payload.append('Token', form.elements.Token.value);
            const response = await fetch(shop ? '/operations/work/vouchers/recognize' : '/maintenance/platform-finance/journal/recognize',
                { method: 'POST', body: payload, signal: controller.signal });
            const result = await response.json();
            if (selected !== item || recognition !== controller || !dialog.open) return;
            if (!response.ok || !result.text) {
                status.textContent = result.detail || '未识别到文字，可手工填写备注。';
                return;
            }
            item.text = result.text;
            render();
            status.textContent = activeRow ? `核对识别结果后，可采用为本行${summaryLabel}。` : '请对照原图核对识别结果。';
        } catch {
            if (!controller.signal.aborted && selected === item) status.textContent = '识别暂不可用，可手工填写。';
        } finally {
            if (recognition === controller) button.disabled = false;
        }
    }

    form.addEventListener('click', event => {
        const opener = event.target.closest('[data-evidence-open]');
        if (!opener) return;
        activeRow = opener.closest('[data-voucher-line]');
        selected = null;
        replace = null;
        get('scope').value = activeRow ? 'line' : 'voucher';
        get('context').textContent = activeRow
            ? `第 ${Array.from(tbody.rows).indexOf(activeRow) + 1} 行 · ${shop ? '本分录' : '本分录与整张凭证'}`
            : '整张凭证';
        status.textContent = '';
        render();
        dialog.showModal();
    });
    dialog.querySelectorAll('[data-evidence-close]').forEach(button => button.addEventListener('click', () => dialog.close()));
    dialog.addEventListener('close', () => {
        stopCamera();
        recognition?.abort();
        edition?.abort();
        get('recognize').disabled = false;
        (activeRow?.querySelector('[data-evidence-open]') ?? voucherOpener)?.focus({ preventScroll: true });
    });
    form.addEventListener('submit', event => {
        if (dialog.open) event.preventDefault();
    }, { capture: true });
    get('browse').addEventListener('click', () => { replace = null; source.multiple = true; source.click(); });
    get('replace').addEventListener('click', () => { replace = selected; source.multiple = false; source.click(); });
    source.addEventListener('change', () => { addFiles(Array.from(source.files)); source.value = ''; });
    get('capture').addEventListener('change', async event => {
        const file = event.target.files[0];
        event.target.value = '';
        if (!file) return;
        const request = ++cameraRequest;
        const url = URL.createObjectURL(file);
        try {
            const image = new Image();
            image.src = url;
            await image.decode();
            addPhoto(await photoBlob(image, image.naturalWidth, image.naturalHeight), request);
        } catch {
            addPhoto(null, request);
        } finally {
            URL.revokeObjectURL(url);
        }
    });
    get('camera').addEventListener('click', startCamera);
    get('stop').addEventListener('click', stopCamera);
    get('snapshot').addEventListener('click', snapshot);
    get('list').addEventListener('click', event => {
        const button = event.target.closest('[data-evidence-select]');
        if (!button) return;
        recognition?.abort();
        edition?.abort();
        selected = files.get(button.dataset.evidenceSelect);
        status.textContent = '';
        render();
        listSelection()?.focus();
    });
    get('edit').addEventListener('click', () => {
        recognition?.abort();
        status.textContent = '';
        get('name').value = selected.name.replace(/\.[^.]+$/, '');
        get('edit-scope').value = selected.scope === common ? 'voucher' : 'line';
        get('editor').hidden = false;
        get('name').focus();
    });
    get('name').addEventListener('keydown', event => {
        if (event.key !== 'Enter' || event.isComposing) return;
        event.preventDefault();
        if (!get('apply').disabled) applyEdit();
    });
    get('apply').addEventListener('click', applyEdit);
    get('cancel').addEventListener('click', () => {
        edition?.abort();
        get('editor').hidden = true;
        get('edit').focus();
    });
    get('delete').addEventListener('click', () => {
        if (selected.saved) removed.add(selected.id);
        clearUrl(selected);
        files.delete(selected.id);
        clearUnusedKey(activeRow);
        status.textContent = '已移除，保存凭证后生效。';
        render();
        updateBadges();
        (listSelection() || get('browse')).focus();
    });
    get('recognize').addEventListener('click', recognize);
    get('text').addEventListener('input', event => { selected.text = event.target.value; });
    get('accept').addEventListener('click', () => {
        if (!activeRow) return;
        const note = activeRow.querySelector('[data-voucher-summary]');
        const value = get('text').value.trim().replace(/\s+/g, ' ');
        if (!value || value.length > note.maxLength) {
            status.textContent = `请将识别结果整理为 ${note.maxLength} 字以内的${summaryLabel}。`;
            return;
        }
        note.value = value;
        note.dispatchEvent(new Event('input', { bubbles: true }));
        status.textContent = `已采用为本行${summaryLabel}。`;
    });
    form.addEventListener('formdata', event => {
        updateBadges();
        const lineNumbers = shop ? new Map(Array.from(tbody.rows, (row, index) => [rowKey(row).value, index + 1])) : null;
        for (const item of files.values()) {
            if (!item.file) continue;
            const scope = lineNumbers && item.scope !== common ? lineNumbers.get(item.scope) : item.scope;
            event.formData.append('EvidenceUpload', `${item.id}:${scope}`);
            event.formData.append(`EvidenceUpload-${item.id}`, item.file);
        }
        for (const key of removed) {
            if (key === 'legacy') event.formData.set('RemoveLegacyAttachment', 'true');
            else event.formData.append('EvidenceRemove', key);
        }
    });
    new MutationObserver(updateBadges).observe(tbody, { childList: true });
    updateBadges();
}
