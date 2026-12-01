# 本地收货信息图片识别语言数据

来源：Tesseract 官方 [tessdata_fast](https://github.com/tesseract-ocr/tessdata_fast)，固定提交 `87416418657359cb625c412a48b6e1d6d41c29bd`，Apache-2.0，许可证见同目录 `LICENSE`。

| 文件 | SHA-256 |
| --- | --- |
| chi_sim.traineddata | a5fcb6f0db1e1d6d8522f39db4e848f05984669172e584e8d76b6b3141e1f730 |
| eng.traineddata | 7d4322bd2a7749724879683fc3912cb542f19906c83bcc1a52132556427170b2 |

随 PlatformAdmin.API 构建与发布复制。中文模型包含数字和拉丁字符；收货信息使用中文模型按单块文字识别，避免短中文标签被英文模型误判。禁止在部署中自动从不固定的第三方地址下载模型。

本机 Windows 服务使用 NuGet Tesseract 5.2.0 提供的 x64 原生依赖。其他服务器操作系统需另行安装并验收与该包装器兼容的 Tesseract / Leptonica 原生库；缺失时接口返回服务不可用，不把用户图片转发给第三方。图片限 PNG/JPEG、5MB、2000万像素，解析前验证尺寸，识别并发上限2。
