(() => {
    "use strict";
    const root = document.querySelector("[data-inventory-verify]");
    if (!root) return;
    const form = root.querySelector("[data-verify-form]");
    const code = form.elements.namedItem("Code");
    const result = root.querySelector("[data-verify-result]");
    const fileInput = root.querySelector("[data-verify-file]");
    const dialog = root.querySelector("[data-verify-dialog]");
    const video = root.querySelector("[data-verify-video]");
    const cameraState = root.querySelector("[data-verify-camera-state]");
    const canvas = document.createElement("canvas");
    const context = canvas.getContext("2d", { willReadFrequently: true });
    let generation = 0, stream = null, timer = null, request = null;

    function stopCapture() {
        clearTimeout(timer);
        timer = null;
        stream?.getTracks().forEach(track => track.stop());
        stream = null;
        video.srcObject = null;
        if (dialog.open) dialog.close();
    }

    function begin() {
        ++generation;
        stopCapture();
        request?.abort();
        request = null;
        return generation;
    }

    function show(message, failed = false, focus = false) {
        result.textContent = message;
        result.classList.toggle("verify-failed", failed);
        if (focus) {
            result.scrollIntoView({ block: "nearest", behavior: "smooth" });
            result.focus({ preventScroll: true });
        }
    }

    function scanImage(image, width, height, maxSize) {
        if (!context || typeof window.jsQR !== "function")
            throw new Error("二维码识读组件未加载，请刷新页面后重试。");
        const ratio = Math.min(1, maxSize / Math.max(width, height));
        canvas.width = Math.max(1, Math.round(width * ratio));
        canvas.height = Math.max(1, Math.round(height * ratio));
        context.drawImage(image, 0, 0, canvas.width, canvas.height);
        const pixels = context.getImageData(0, 0, canvas.width, canvas.height);
        return window.jsQR(pixels.data, pixels.width, pixels.height, { inversionAttempts: "attemptBoth" })?.data;
    }

    async function verify(value, source, current) {
        if (current !== generation) return;
        stopCapture();
        code.value = value;
        if (!value || value.length > 256) {
            show("核对未通过：请提供256字以内的进销存识别码。\n未改变库存或账务。", true, true);
            return;
        }
        show(`正在核对本店原单 · ${source}…`);
        const abort = request = new AbortController();
        const timeout = setTimeout(() => abort.abort(), 20000);
        try {
            const fields = new FormData(form);
            fields.set("Code", value);
            const response = await fetch(form.action, {
                method: "POST", body: new URLSearchParams(fields), credentials: "same-origin",
                headers: { "Accept": "application/json" }, cache: "no-store", signal: abort.signal
            });
            if (current !== generation) return;
            if (response.redirected || !response.headers.get("content-type")?.includes("json"))
                throw new Error("登录或页面已变化，请重新打开本店单据。");
            const data = await response.json();
            if (current !== generation) return;
            if (!response.ok) throw new Error(data.detail || data.title || "暂时无法核验本店原单，请稍后重试。");
            show(`核对通过 · ${source}\n${data.shopName} · ${data.number}\n${data.description}\n${data.code}\n${data.notice}`, false, true);
        } catch (error) {
            if (current === generation)
                show(`核对未通过 · ${source}\n${error.name === "AbortError" ? "核对超时，请稍后重试。" : error.message}\n未改变库存或账务。`, true, true);
        } finally {
            clearTimeout(timeout);
            if (request === abort) request = null;
        }
    }

    form.addEventListener("submit", event => {
        event.preventDefault();
        void verify(code.value, "扫码枪／输入核对", begin());
    });
    code.addEventListener("input", () => { begin(); show("识别码已变化，请重新核对。"); });

    root.querySelector("[data-verify-camera]").addEventListener("click", async () => {
        const current = begin();
        if (!window.isSecureContext || !navigator.mediaDevices?.getUserMedia) {
            show("相机需要HTTPS或本机localhost地址及浏览器授权，可改用照片核对。", true, true);
            return;
        }
        try {
            dialog.showModal();
            cameraState.textContent = "等待相机授权。将一张纸的完整二维码对准相机，识读后自动关闭。";
            const acquired = await navigator.mediaDevices.getUserMedia({
                video: { facingMode: { ideal: "environment" }, width: { ideal: 1280 }, height: { ideal: 720 } }, audio: false
            });
            if (current !== generation) { acquired.getTracks().forEach(track => track.stop()); return; }
            stream = acquired;
            video.srcObject = stream;
            await video.play();
            if (current !== generation) return;
            cameraState.textContent = "将一张已打印纸张的完整二维码对准相机，识读后自动关闭。";
            const tick = () => {
                if (current !== generation) return;
                try {
                    const value = video.readyState >= 2 && video.videoWidth > 0
                        ? scanImage(video, video.videoWidth, video.videoHeight, 1280) : null;
                    if (value) { void verify(value, "相机识读", current); return; }
                    timer = setTimeout(tick, 250);
                } catch (error) {
                    stopCapture();
                    show(error.message, true, true);
                }
            };
            tick();
        } catch (error) {
            if (current !== generation) return;
            stopCapture();
            const messages = {
                NotAllowedError: "未获得相机授权，请在浏览器站点设置中允许相机，或使用照片核对。",
                NotFoundError: "没有找到相机，可使用照片核对或扫码枪。",
                NotReadableError: "相机被占用或无法启动，请关闭其他相机应用后重试。"
            };
            show(messages[error.name] || "相机无法启动，可改用照片核对。", true, true);
        }
    });

    root.querySelector("[data-verify-photo]").addEventListener("click", () => {
        begin();
        show("请选择一张实物标签照片。");
        fileInput.value = "";
        fileInput.click();
    });
    fileInput.addEventListener("change", async () => {
        const current = begin();
        const file = fileInput.files?.[0];
        if (!file) return;
        if (!file.type.startsWith("image/") || file.size > 12 * 1024 * 1024) {
            show("请选择12MB以内的实物标签图片。", true, true);
            fileInput.value = "";
            return;
        }
        show("正在本机识读照片…");
        const url = URL.createObjectURL(file);
        const image = new Image();
        try {
            image.src = url;
            await image.decode();
            if (current !== generation) return;
            if (!image.naturalWidth || !image.naturalHeight || image.naturalWidth * image.naturalHeight > 64 * 1024 * 1024)
                throw new Error("照片尺寸过大或无效，请选择只包含一张标签的清晰照片。");
            let value = scanImage(image, image.naturalWidth, image.naturalHeight, 2048);
            if (!value && Math.max(image.naturalWidth, image.naturalHeight) > 2048)
                value = scanImage(image, image.naturalWidth, image.naturalHeight, 4096);
            if (!value) throw new Error("照片中未识别到二维码，请拍清完整码面和四周留白；HEIC等格式可先另存为JPEG或PNG。");
            await verify(value, "照片识读", current);
        } catch (error) {
            if (current === generation)
                show(`照片核对未通过\n${error.message || "浏览器无法读取此图片，请使用JPEG或PNG。"}\n未改变库存或账务。`, true, true);
        } finally {
            URL.revokeObjectURL(url);
            if (current === generation) fileInput.value = "";
        }
    });

    root.querySelector("[data-verify-close]").addEventListener("click", () => {
        begin();
        show("已关闭相机，未改变库存或账务。");
    });
    dialog.addEventListener("cancel", event => { event.preventDefault(); begin(); show("已关闭相机。"); });
    root.addEventListener("toggle", () => { if (!root.open) begin(); });
    window.addEventListener("pagehide", begin);
    document.addEventListener("visibilitychange", () => {
        if (document.hidden) { begin(); show("已暂停核对，返回后可重新操作。"); }
    });
})();
