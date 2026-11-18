# Android 发布签名

重建前的旧签名库 `eshop-release.keystore` 已停用。Git 索引已移除该文件，本机工作副本仍保留。历史提交未改写，历史中的副本仅供追溯。

现行发布签名库放在 `D:\netmaui\eShop` 之外。发版记录约定的别名为 `jieshanghui`。从正式签名的 Android 1.0.4 验收 APK 读取的证书指纹：

```text
Signer #1 certificate SHA-256 digest: a61c30318fcb310ad6fce74e8ef6ea3f8329b9ef2cea6fca2b8ffb0f14667529
```

后续 APK 必须继续使用同一发布签名，已装正式包才能通过系统签名检查并覆盖更新。
