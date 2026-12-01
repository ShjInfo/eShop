function initializeVoucherEntry() {
    const form = document.querySelector('[data-voucher-form]');
    if (!form || form.dataset.voucherInitialized) return;

    const tbody = form.querySelector('[data-voucher-lines]');
    const countInput = form.querySelector('[data-voucher-line-count]');
    const errorBox = form.querySelector('[data-voucher-error]');
    const balance = form.querySelector('[data-voucher-balance]');
    const words = form.querySelector('[data-voucher-words]');
    const totalDebit = form.querySelector('[data-voucher-total-debit]');
    const totalCredit = form.querySelector('[data-voucher-total-credit]');
    const visibleCount = form.querySelector('[data-voucher-count]');
    const floatBox = form.parentElement.querySelector('[data-voucher-suggest-float]');
    if (!tbody || !countInput || !errorBox || !floatBox) return;
    form.dataset.voucherInitialized = 'true';
    const platform = form.hasAttribute('data-platform-voucher');

    const accounts = (() => {
        try { return JSON.parse(form.dataset.voucherAccounts || '[]'); }
        catch { return []; }
    })();
    const byCode = new Map(accounts.map(account => [String(account.code), account]));
    const rows = () => Array.from(tbody.querySelectorAll('[data-voucher-line]'));
    const seed = rows()[0]?.cloneNode(true) ?? null;
    let nextIndex = rows().reduce((max, row) => Math.max(max, Number(row.dataset.index) || 0), -1) + 1;
    let suggestInput = null;
    countInput.value = String(nextIndex);
    document.querySelector('body > [data-voucher-suggest-float]')?.remove();
    document.body.appendChild(floatBox);

    const digits = ['零', '壹', '贰', '叁', '肆', '伍', '陆', '柒', '捌', '玖'];
    const units = ['', '拾', '佰', '仟'];
    const groups = ['', '万', '亿'];
    const auxiliaryNames = {
        Customer: '客户', Supplier: '供应商', Product: '商品', Warehouse: '仓库',
        FundAccount: '资金账户', Platform: '平台', PlatformOrBank: '平台／银行',
        Employee: '员工', EmployeeOrCounterparty: '员工／往来方', Asset: '资产',
        Department: '部门', Tax: '税项', Order: '订单'
    };

    const money = cents => `${cents / 100n}.${String(cents % 100n).padStart(2, '0')}`;
    const difference = (debit, credit) => debit > credit ? debit - credit : credit - debit;

    function parseCents(text) {
        const value = (text || '').trim();
        if (!value) return 0n;
        if (!/^\d+(\.\d{0,2})?$/.test(value)) return null;
        const [whole, fraction = ''] = value.split('.');
        const cents = BigInt(whole) * 100n + BigInt(fraction.padEnd(2, '0'));
        return cents < (platform ? 10n ** 22n : 10n ** 14n) ? cents : null;
    }

    function groupText(value) {
        let text = '';
        let zero = false;
        for (let index = 0, unit = 1000; index < 4; index++, unit /= 10) {
            const digit = Math.floor(value / unit) % 10;
            if (digit === 0) {
                if (text) zero = true;
                continue;
            }
            if (zero) {
                if (!text.endsWith('零')) text += '零';
                zero = false;
            }
            text += digits[digit] + units[3 - index];
        }
        return text;
    }

    function rmb(totalCents) {
        if (totalCents < 0n || totalCents >= 100_000_000_000_000n) return '—';
        const cents = Number(totalCents);
        if (cents === 0) return '零元整';
        let yuan = Math.floor(cents / 100);
        const fen = cents % 100;
        let text = '';
        if (yuan > 0) {
            const parts = [];
            while (yuan > 0) {
                parts.push(yuan % 10000);
                yuan = Math.floor(yuan / 10000);
            }
            for (let index = parts.length - 1; index >= 0; index--) {
                const group = parts[index];
                if (group === 0) {
                    if (text && !text.endsWith('零')) text += '零';
                    continue;
                }
                if (text && group < 1000 && !text.endsWith('零')) text += '零';
                text += groupText(group) + groups[index];
            }
            text = text.replace(/零+$/, '') + '元';
        }
        if (fen === 0) return text + '整';
        const jiao = Math.floor(fen / 10);
        const rest = fen % 10;
        if (jiao === 0 && rest > 0 && text) text += '零';
        if (jiao > 0) text += digits[jiao] + '角';
        if (rest > 0) text += digits[rest] + '分';
        return text;
    }

    function auxiliaryName(value) {
        if (!value) return '';
        return value.split('/').filter(Boolean).map(part => auxiliaryNames[part] || part).join('／');
    }

    function syncAccount(input) {
        const row = input.closest('[data-voucher-line]');
        const code = input.value.trim();
        const account = byCode.get(code);
        const name = row.querySelector('[data-voucher-account-name]');
        const hint = row.querySelector('[data-voucher-account-hint]');
        if (account) {
            name.textContent = account.name || '';
            const auxiliary = auxiliaryName(account.auxiliary);
            hint.textContent = auxiliary ? `辅助：${auxiliary}（可选）` : '';
            input.setAttribute('aria-invalid', 'false');
        } else {
            name.textContent = code ? '未匹配科目' : '';
            hint.textContent = '';
            input.setAttribute('aria-invalid', code ? 'true' : 'false');
        }
    }

    function hideSuggest() {
        floatBox.hidden = true;
        floatBox.textContent = '';
        suggestInput = null;
    }

    function showSuggest(input) {
        const term = input.value.trim().toLowerCase();
        const matches = accounts.filter(account =>
            !term
            || String(account.code).toLowerCase().startsWith(term)
            || String(account.name).toLowerCase().includes(term)).slice(0, 20);
        floatBox.textContent = '';
        suggestInput = input;
        if (matches.length === 0) {
            hideSuggest();
            return;
        }
        for (const account of matches) {
            const button = document.createElement('button');
            button.type = 'button';
            button.dataset.code = account.code;
            const code = document.createElement('span');
            code.className = 'voucher-code';
            code.textContent = account.code;
            const name = document.createElement('span');
            name.textContent = account.name || '';
            button.append(code, name);
            floatBox.appendChild(button);
        }
        const rect = input.getBoundingClientRect();
        const width = Math.max(rect.width, 280);
        const left = Math.min(rect.left + window.scrollX, window.scrollX + document.documentElement.clientWidth - width - 8);
        floatBox.style.left = `${Math.max(8, left)}px`;
        floatBox.style.top = `${rect.bottom + window.scrollY}px`;
        floatBox.style.width = `${width}px`;
        floatBox.hidden = false;
    }

    function choose(input, code) {
        const account = byCode.get(code);
        if (!account) return;
        input.value = account.code;
        syncAccount(input);
        hideSuggest();
        const row = input.closest('[data-voucher-line]');
        focusAfterAccount(row);
    }

    function focusAfterAccount(row) {
        const bank = row?.querySelector('[data-voucher-bank]');
        const account = byCode.get(row?.querySelector('[data-voucher-account]')?.value.trim());
        (bank && account?.requiresBank && !bank.value ? bank : row?.querySelector('[data-voucher-debit]'))?.focus();
    }

    floatBox.addEventListener('mousedown', event => event.preventDefault());
    floatBox.addEventListener('click', event => {
        const option = event.target.closest('[data-code]');
        if (option && suggestInput) choose(suggestInput, option.dataset.code);
    });

    function addRow(summary) {
        if (!seed || (platform && nextIndex >= 50)) return null;
        const row = seed.cloneNode(true);
        row.dataset.index = String(nextIndex);
        row.querySelectorAll('[name]').forEach(element => {
            element.name = platform ? element.name.replace(/\d+$/, nextIndex)
                : element.name.replace(/(\.lines\.)\d+(\.)/, (_, before, after) => `${before}${nextIndex}${after}`);
            if (platform && element.hasAttribute('aria-label'))
                element.setAttribute('aria-label', element.getAttribute('aria-label').replace(/^第\d+行/, `第${nextIndex + 1}行`));
        });
        row.querySelectorAll('input:not([type="hidden"]), select').forEach(element => { element.value = ''; });
        if (platform) {
            row.querySelector('[data-evidence-key]').value = '';
            row.querySelector('[data-evidence-saved]')?.remove();
            row.querySelector('[data-evidence-scope]').value = 'line';
        }
        row.querySelectorAll('[data-voucher-account-name], [data-voucher-account-hint]').forEach(element => { element.textContent = ''; });
        row.querySelectorAll('[aria-invalid]').forEach(element => element.setAttribute('aria-invalid', 'false'));
        const present = row.querySelector('input[name$=".__present"]');
        if (present) present.value = 'true';
        if (summary && !platform) {
            const summaryInput = row.querySelector('[data-voucher-summary]');
            if (summaryInput) summaryInput.value = summary;
        }
        tbody.appendChild(row);
        nextIndex++;
        countInput.value = String(nextIndex);
        refresh();
        return row;
    }

    function removeRow(row) {
        if (rows().length <= 1) return;
        row.remove();
        if (platform) {
            const remaining = rows();
            remaining.forEach((item, index) => {
                item.dataset.index = String(index);
                for (const field of item.querySelectorAll('[name]')) {
                    field.name = field.name.replace(/\d+$/, index);
                    if (field.hasAttribute('aria-label'))
                        field.setAttribute('aria-label', field.getAttribute('aria-label').replace(/^第\d+行/, `第${index + 1}行`));
                }
            });
            nextIndex = remaining.length;
            countInput.value = String(nextIndex);
            appendBlankLine();
        }
        refresh();
    }

    function appendBlankLine() {
        if (!platform) return;
        const last = rows().at(-1);
        if (!last) return;
        const debit = parseCents(last.querySelector('[data-voucher-debit]').value);
        const credit = parseCents(last.querySelector('[data-voucher-credit]').value);
        if ((debit > 0n && credit === 0n) || (credit > 0n && debit === 0n)) addRow();
    }

    function moveNext(row) {
        const next = row.nextElementSibling;
        if (next && next.matches('[data-voucher-line]')) {
            next.querySelector('[data-voucher-summary], [data-voucher-account]')?.focus();
            return;
        }
        const added = addRow(row.querySelector('[data-voucher-summary]')?.value ?? '');
        added?.querySelector('[data-voucher-summary], [data-voucher-account]')?.focus();
    }

    function refresh() {
        let debit = 0n;
        let credit = 0n;
        let valid = 0;
        for (const row of rows()) {
            const debitValue = parseCents(row.querySelector('[data-voucher-debit]')?.value);
            const creditValue = parseCents(row.querySelector('[data-voucher-credit]')?.value);
            if (debitValue) debit += debitValue;
            if (creditValue) credit += creditValue;
            const hasContent = (row.querySelector('[data-voucher-account]')?.value || '').trim()
                || (row.querySelector('[data-voucher-summary]')?.value || '').trim()
                || (row.querySelector('[data-voucher-aux]')?.value || '').trim()
                || (row.querySelector('[data-voucher-debit]')?.value || '').trim()
                || (row.querySelector('[data-voucher-credit]')?.value || '').trim();
            if (hasContent) valid++;
        }
        totalDebit.textContent = money(debit);
        totalCredit.textContent = money(credit);
        if (debit === 0n && credit === 0n) {
            balance.textContent = '尚未录入金额';
            balance.className = 'voucher-balance-pill';
            words.textContent = '合计人民币（大写）：—';
        } else if (debit === credit) {
            balance.textContent = '借贷平衡';
            balance.className = 'voucher-balance-pill is-balanced';
            words.textContent = `合计人民币（大写）：${rmb(debit)}`;
        } else {
            balance.textContent = platform
                ? `借贷不平衡：${debit > credit ? '借方' : '贷方'}多 ${money(difference(debit, credit))} 元`
                : `借贷差额 ${money(difference(debit, credit))}`;
            balance.className = 'voucher-balance-pill is-different';
            words.textContent = `合计人民币（大写）：${rmb(debit)}`;
        }
        if (visibleCount) visibleCount.textContent = `共 ${valid} 条有效分录`;
    }

    function showError(message) {
        errorBox.textContent = message;
        errorBox.hidden = false;
        errorBox.scrollIntoView({ block: 'center', behavior: 'smooth' });
        const invalid = form.querySelector('[aria-invalid="true"]');
        invalid?.focus({ preventScroll: true });
    }

    function validate(allowUnbalanced) {
        if (!form.reportValidity()) return false;
        let debit = 0n;
        let credit = 0n;
        let valid = 0;
        let problem = '';
        for (const row of rows()) {
            const account = row.querySelector('[data-voucher-account]');
            const summary = row.querySelector('[data-voucher-summary]');
            const auxiliary = row.querySelector('[data-voucher-aux]');
            const debitInput = row.querySelector('[data-voucher-debit]');
            const creditInput = row.querySelector('[data-voucher-credit]');
            const present = row.querySelector('input[name$=".__present"]');
            const debitValue = parseCents(debitInput?.value);
            const creditValue = parseCents(creditInput?.value);
            const blank = !(account?.value || '').trim()
                && !(summary?.value || '').trim()
                && !(auxiliary?.value || '').trim()
                && !(debitInput?.value || '').trim()
                && !(creditInput?.value || '').trim();
            if (blank) {
                if (present) present.value = 'false';
                continue;
            }
            if (present) present.value = 'true';
            valid++;
            if (!byCode.has((account?.value || '').trim()))
                problem ||= `第 ${valid} 条分录请选择有效的启用明细科目。`;
            if (debitValue === null || creditValue === null) {
                problem ||= `第 ${valid} 条分录金额需精确到分（最多两位小数）。`;
                continue;
            }
            if ((debitValue === 0n) === (creditValue === 0n))
                problem ||= `第 ${valid} 条分录只能填写借方或贷方其中一个金额。`;
            debit += debitValue;
            credit += creditValue;
        }
        if (!problem && valid < 2)
            problem = '凭证至少需要两条有效分录。';
        if (!problem && !allowUnbalanced && debit !== credit)
            problem = `借贷不平：借方 ${money(debit)}，贷方 ${money(credit)}，相差 ${money(difference(debit, credit))}。`;
        if (problem) {
            showError(problem);
            return false;
        }
        countInput.value = String(nextIndex);
        return true;
    }

    form.addEventListener('input', event => {
        const target = event.target;
        if (!(target instanceof HTMLElement)) return;
        if (!errorBox.hidden) errorBox.hidden = true;
        if (target.matches('[data-voucher-account]')) {
            syncAccount(target);
            showSuggest(target);
        } else if (target.matches('[data-voucher-amount]')) {
            const row = target.closest('[data-voucher-line]');
            const other = row?.querySelector(target.matches('[data-voucher-debit]') ? '[data-voucher-credit]' : '[data-voucher-debit]');
            if (target.value.trim() && other?.value.trim()) other.value = '';
            appendBlankLine();
            refresh();
        }
    });

    form.addEventListener('focusin', event => {
        const target = event.target;
        if (target instanceof HTMLElement && target.matches('[data-voucher-account]')) showSuggest(target);
    });

    form.addEventListener('focusout', event => {
        const target = event.target;
        if (!(target instanceof HTMLElement)) return;
        if (target.matches('[data-voucher-account]')) {
            setTimeout(() => { if (suggestInput === target) hideSuggest(); }, 140);
            syncAccount(target);
        } else if (target.matches('[data-voucher-amount]')) {
            const value = parseCents(target.value);
            if (value !== null) target.value = value === 0n ? '' : money(value);
            refresh();
        }
    });

    form.addEventListener('keydown', event => {
        const target = event.target;
        if (!(target instanceof HTMLElement)) return;
        if (target.matches('[data-voucher-summary]') && event.key === 'Enter') {
            event.preventDefault();
            const row = target.closest('[data-voucher-line]');
            const account = row?.querySelector('[data-voucher-account]');
            account?.focus();
            if (account) showSuggest(account);
            return;
        }
        if (target.matches('[data-voucher-account]') && event.key === 'Enter') {
            event.preventDefault();
            const option = suggestInput === target ? floatBox.querySelector('button[data-code]') : null;
            if (option) choose(target, option.dataset.code);
            else focusAfterAccount(target.closest('[data-voucher-line]'));
            return;
        }
        if (target.matches('[data-voucher-amount]') && event.key === 'Enter') {
            event.preventDefault();
            moveNext(target.closest('[data-voucher-line]'));
            return;
        }
        if (event.key === 'Escape') hideSuggest();
    });

    form.addEventListener('click', event => {
        const target = event.target;
        if (!(target instanceof HTMLElement)) return;
        if (target.closest('[data-voucher-add]')) {
            const lastSummary = rows().at(-1)?.querySelector('[data-voucher-summary]')?.value ?? '';
            const added = addRow(lastSummary);
            added?.querySelector('[data-voucher-summary], [data-voucher-account]')?.focus();
            return;
        }
        const remove = target.closest('[data-voucher-remove]');
        if (remove) {
            const row = remove.closest('[data-voucher-line]');
            if (row) removeRow(row);
        }
    });

    form.addEventListener('submit', event => {
        if (!validate(platform && event.submitter?.value === 'draft')) event.preventDefault();
    });

    if (platform) {
        form.addEventListener('change', event => {
            const input = event.target;
            if (!input.matches('[data-evidence-file]')) return;
            const panel = input.closest('[data-evidence-panel]');
            const image = panel.querySelector('[data-evidence-thumbnail]');
            if (image.getAttribute('src')) URL.revokeObjectURL(image.getAttribute('src'));
            image.removeAttribute('src');
            image.hidden = true;
            panel.querySelector('[data-evidence-text]').hidden = true;
            panel.querySelector('[data-evidence-accept]').hidden = true;
            const file = input.files[0];
            if (file?.size > 2097152) {
                input.value = '';
                panel.querySelector('[data-evidence-status]').textContent = '每份凭据不得超过 2 MB。';
                return;
            }
            if (file && ['image/png', 'image/jpeg'].includes(file.type)) {
                image.src = URL.createObjectURL(file);
                image.hidden = false;
            }
            panel.querySelector('[data-evidence-status]').textContent = file ? file.name : '';
        });
        form.addEventListener('click', async event => {
            const button = event.target.closest('[data-evidence-recognize], [data-evidence-accept]');
            if (!button) return;
            const panel = button.closest('[data-evidence-panel]');
            const result = panel.querySelector('[data-evidence-text]');
            const status = panel.querySelector('[data-evidence-status]');
            if (button.matches('[data-evidence-accept]')) {
                const note = panel.closest('[data-voucher-line]').querySelector('[data-voucher-summary]');
                const text = result.value.trim().replace(/\s+/g, ' ');
                if (!text || text.length > note.maxLength) {
                    status.textContent = '请先将识别结果整理为 200 字以内的备注。';
                    return;
                }
                note.value = text;
                note.dispatchEvent(new Event('input', { bubbles: true }));
                status.textContent = '已采用为本分录备注。';
                return;
            }
            const input = panel.querySelector('[data-evidence-file]');
            const file = input.files[0];
            if (!file || !['image/png', 'image/jpeg'].includes(file.type)) {
                status.textContent = '请先选择 PNG 或 JPEG 图片。';
                return;
            }
            const payload = new FormData();
            payload.append('Image', file);
            payload.append('__RequestVerificationToken', form.elements.__RequestVerificationToken.value);
            button.disabled = true;
            status.textContent = '正在识别图片…';
            result.hidden = true;
            panel.querySelector('[data-evidence-accept]').hidden = true;
            try {
                const response = await fetch('/maintenance/platform-finance/journal/recognize', { method: 'POST', body: payload });
                const data = await response.json();
                if (input.files[0] !== file || !panel.isConnected) return;
                if (!response.ok || !data.text) {
                    status.textContent = data.detail || '未识别出清晰文字，可手工填写。';
                    return;
                }
                result.value = data.text;
                result.hidden = false;
                panel.querySelector('[data-evidence-accept]').hidden = false;
                status.textContent = '请核对并编辑识别结果，再选择是否采用。';
            } catch {
                if (input.files[0] === file) status.textContent = '识别暂不可用，可手工填写。';
            } finally {
                button.disabled = false;
            }
        });
    }

    window.addEventListener('scroll', hideSuggest, { passive: true });
    window.addEventListener('resize', hideSuggest, { passive: true });
    rows().forEach(row => syncAccount(row.querySelector('[data-voucher-account]')));
    appendBlankLine();
    refresh();
}
initializeVoucherEntry();
if (!window.voucherEntryEnhanced) {
    window.voucherEntryEnhanced = true;
    window.Blazor?.addEventListener('enhancedload', initializeVoucherEntry);
}
