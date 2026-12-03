document.addEventListener('click', async event => {
    const button = event.target.closest?.('[data-agreement-copy], [data-agreement-print]');
    const page = button?.closest('[data-service-agreement-preview]');
    if (!page) return;

    if (button.hasAttribute('data-agreement-print')) {
        window.print();
        return;
    }

    const status = page.querySelector('[data-agreement-feedback]');
    const source = page.querySelector('[data-agreement-text]');
    if (!source || !status) return;

    try {
        await navigator.clipboard.writeText(source.textContent);
        status.textContent = '已复制当前版本的服务约定。';
    } catch {
        const exportPanel = page.querySelector('[data-agreement-export]');
        const textField = exportPanel.querySelector('textarea');
        exportPanel.open = true;
        textField.focus();
        textField.select();
        status.textContent = '自动复制未成功，请复制已选中的文本。';
    }
});
