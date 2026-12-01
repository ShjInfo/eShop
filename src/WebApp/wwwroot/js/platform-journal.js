(() => {
    const selector = '[data-platform-journal]';
    function sum(form, prefix) {
        return [...form.querySelectorAll(`input[name^="${prefix}"]`)].reduce((total, input) => {
            const value = input.value.trim();
            if (!/^\d+(?:\.\d{1,2})?$/.test(value)) return total;
            const [whole, cents = ''] = value.split('.');
            return total + BigInt(whole) * 100n + BigInt(cents.padEnd(2, '0'));
        }, 0n);
    }
    function format(value) {
        const absolute = value < 0n ? -value : value;
        return `${value < 0n ? '-' : ''}${absolute / 100n}.${String(absolute % 100n).padStart(2, '0')}`;
    }
    function refresh(form) {
        const debit = sum(form, 'Debit');
        const credit = sum(form, 'Credit');
        form.querySelector('[data-journal-debit]').textContent = format(debit);
        form.querySelector('[data-journal-credit]').textContent = format(credit);
        form.querySelector('[data-journal-difference]').textContent = `借贷差额 ${format(debit - credit)} 元`;
    }
    document.addEventListener('input', event => {
        const form = event.target.closest(selector);
        if (form) refresh(form);
    });
    document.addEventListener('click', event => {
        const button = event.target.closest('[data-journal-add]');
        if (!button) return;
        const body = button.closest(selector).querySelector('[data-journal-lines]');
        const index = body.rows.length;
        if (index >= 50) return;
        const row = body.rows[0].cloneNode(true);
        for (const field of row.querySelectorAll('input, select')) {
            field.name = field.name.replace(/\d+$/, index);
            field.setAttribute('aria-label', field.getAttribute('aria-label').replace(/^第\d+行/, `第${index + 1}行`));
            field.value = '';
        }
        body.append(row);
        row.querySelector('input').focus();
        button.disabled = index + 1 >= 50;
    });
    document.querySelectorAll(selector).forEach(refresh);
    Blazor.addEventListener('enhancedload', () => document.querySelectorAll(selector).forEach(refresh));
})();
