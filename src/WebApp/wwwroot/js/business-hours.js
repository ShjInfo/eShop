// Native time/date inputs edit the existing server-owned schedule. No browser storage.
document.addEventListener('DOMContentLoaded', function () {
    const form = document.querySelector('[data-hours-editor]');
    if (!form) return;
    const exceptions = form.querySelector('[data-hours-exceptions]');
    const error = form.querySelector('[data-hours-editor-error]');
    let nextException = Math.max(-1, ...Array.from(exceptions.querySelectorAll('input[name="ExceptionRows"]'), input => Number(input.value))) + 1;
    const notice = text => { error.textContent = text; error.hidden = !text; };

    function clone(template, values) {
        const fragment = template.content.cloneNode(true);
        for (const element of fragment.querySelectorAll('*')) {
            for (const attribute of Array.from(element.attributes)) {
                let value = attribute.value;
                for (const [key, replacement] of Object.entries(values)) value = value.replaceAll(key, replacement);
                if (value !== attribute.value) element.setAttribute(attribute.name, value);
            }
        }
        return fragment;
    }
    function updatePeriod(row) {
        const start = row.querySelector('[data-hours-start]');
        const end = row.querySelector('[data-hours-end]');
        end.setCustomValidity(start.value && start.value === end.value && end.value !== '00:00'
            ? '开始和结束时间不能相同，请调整时段或选择全天营业。' : '');
        row.querySelector('[data-hours-next-day]').textContent = !start.value || !end.value ? ''
            : end.value === '00:00' ? '至次日零点' : end.value < start.value ? '次日结束' : '';
    }
    function addPeriod(day, focus) {
        const rows = day.querySelector('[data-hours-rows]');
        if (rows.children.length >= 8) { notice('每天最多添加八个营业时段。'); return; }
        rows.append(clone(form.querySelector('[data-hours-period-template]'), { '__PREFIX__': day.dataset.prefix }));
        const row = rows.lastElementChild;
        if (rows.children.length > 1) row.querySelectorAll('input[type="time"]').forEach(input => { input.value = ''; });
        updatePeriod(row);
        if (focus) row.querySelector('[data-hours-start]').focus();
    }
    function syncDay(day) {
        const active = day.querySelector('[data-hours-mode]').value === 'periods';
        const section = day.querySelector('[data-hours-periods]');
        if (active && !day.querySelector('[data-hours-period]')) addPeriod(day, false);
        section.hidden = !active;
        section.querySelectorAll('input').forEach(input => { input.disabled = !active; });
        section.querySelectorAll('[data-hours-period]').forEach(updatePeriod);
    }
    function validateDates() {
        const inputs = Array.from(exceptions.querySelectorAll('input[type="date"]'));
        for (const input of inputs) input.setCustomValidity(input.value && inputs.some(other => other !== input && other.value === input.value)
            ? '这个日期已配置，请修改现有的日期例外。' : '');
    }
    form.addEventListener('click', event => {
        const button = event.target.closest('button');
        if (!button || !form.contains(button)) return;
        const day = button.closest('[data-hours-day]');
        notice('');
        if (button.hasAttribute('data-add-period')) { addPeriod(day, true); syncDay(day); }
        if (button.hasAttribute('data-remove-period')) {
            const mode = day.querySelector('[data-hours-mode]');
            button.closest('[data-hours-period]').remove();
            if (!day.querySelector('[data-hours-period]')) mode.value = 'closed';
            syncDay(day); mode.focus();
        }
        if (button.hasAttribute('data-add-exception')) {
            if (exceptions.children.length >= 366) { notice('最多添加 366 个日期例外。'); return; }
            exceptions.append(clone(form.querySelector('[data-hours-exception-template]'), { '__EXCEPTION__': String(nextException++) }));
            syncDay(exceptions.lastElementChild);
            exceptions.lastElementChild.querySelector('input[type="date"]').focus();
        }
        if (button.hasAttribute('data-remove-exception')) { day.remove(); validateDates(); form.querySelector('[data-add-exception]').focus(); }
    });
    form.addEventListener('change', event => {
        if (event.target.matches('[data-hours-mode]')) syncDay(event.target.closest('[data-hours-day]'));
        if (event.target.matches('input[type="date"]')) validateDates();
    });
    form.addEventListener('input', event => {
        if (event.target.matches('input[type="time"]')) updatePeriod(event.target.closest('[data-hours-period]'));
        if (event.target.matches('input[type="date"]')) validateDates();
    });
    form.querySelectorAll('[data-hours-day]').forEach(syncDay);
    validateDates();
    form.querySelector('[data-hours-save]').disabled = false;
});
