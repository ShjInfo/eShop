for (const root of document.querySelectorAll("[data-order-witness-panel]")) {
    const find = key => root.querySelector("[data-witness-" + key + "]");
    const contact = find("contact");
    const chat = find("chat");
    const contract = find("contract");
    const suffix = chat.dataset.query;
    const guid = /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i;
    function updateLinks() {
        if (!guid.test(contact.value)) {
            chat.removeAttribute("href");
            contract.removeAttribute("href");
            return;
        }
        chat.href = "/messages/contacts/" + contact.value + "/private" + suffix;
        contract.href = "/messages/contacts/" + contact.value + "/witness" + suffix;
        for (const link of [chat, contract]) { link.target = "_blank"; link.rel = "noopener"; }
    }
    contact.addEventListener("change", updateLinks);
    updateLinks();
    find("download").addEventListener("click", () => {
        const id = find("excerpt").value.trim(), hash = find("hash").value.trim().toUpperCase();
        const feedback = find("feedback");
        if (!guid.test(id) || !/^[0-9A-F]{64}$/.test(hash)) {
            feedback.textContent = "请填写已完成的片段见证编号及指纹。";
            return;
        }
        const text = find("template").value.replace("{EXCERPT-ID}", id.toLowerCase()).replace("{EXCERPT-HASH}", hash);
        const url = URL.createObjectURL(new Blob([text], { type: "text/plain;charset=utf-8" }));
        const link = document.createElement("a");
        link.href = url;
        link.download = "订单补充协议.txt";
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 30000);
        feedback.textContent = "请核对协议，然后在合约见证中上传同一份文件。";
    });
}
