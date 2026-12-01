# 店铺图像服务本机配置与验收

服务运行于 PlatformAdmin.API，网页和 ClientApp 共用后端。开发环境读取 UserSecretsId `eshop-platform-ai-local`，不会把密钥传给浏览器。AppHost启动的Development子进程同样读取该项目的User Secrets，无需把Key写入AppHost或appsettings。

当前接入用户使用的千问AI平台，根地址为 https://maas.qianwenaiapi.com；不需要百炼工作空间ID。使用百炼时才传入对应工作空间地址，Key不可混用。当前官方图像OpenAI兼容接口为 `/compatible-mode/v1/images/generations`，模型 `qwen-image-3.0`，同步返回Base64。Key与工作空间必须在同一地域。

在仓库根目录运行：

```powershell
# 使用已存的同地域千问Key，不会输出Key
./scripts/configure-image-design.ps1 -UseExistingQwenKey
# 或不带 -UseExistingQwenKey，在本机隐藏输入专用Key
./scripts/configure-image-design.ps1
# 只显示非敏感状态
./scripts/configure-image-design.ps1 -Status
```

脚本保留其他User Secrets，配置每店每日1元预算。2026-11-27千问AI平台官方参考价：输出0.18元/张，参考输入0.02元/张；每次一张，参考费用不是自动店铺扣费。更改价格须同时更新价格版本；旧排队任务不使用新计价直接执行。正式部署通过平台后台进程环境变量或密钥管理注入相同的 `AiDesign__*` 配置。

重启PlatformAdmin后，以shjinfo进入经营、店铺装修、Logo与宣传图片，点击Logo旁AI。确认发送范围后生成一张草稿；核对Ready、图片可查看、刷新后仍在、同请求不重复调用及实际输入输出数量。生成验收不自动发布Logo；正式使用仍需店主另行确认。商品图必须有真实主图，不能拿生成图替代真实商品依据。

## 本轮记录

2026-11-27原通用域名图像路径实测HTTP404，没有返回图片。已发现本机存在千问文本Key，未输出。用户提供千问AI平台后，更正为maas.qianwenaiapi.com，原有本机Key真实请求HTTP200，返回1024×1024 PNG，输出1张输入0张，保存在artifacts/image-design-validation。图像开关已开启。

官方依据：[图像接口](https://platform.qianwenai.com/docs/api-reference/image-generation/qwen-text-to-image-openai)、[模型价格](https://platform.qianwenai.com/docs/developer-guides/getting-started/model-prices)。

后端已在主仓库默认构建输出成功，0警告0错误，通过Aspire仅停止、重建、启动platform-admin-api；新进程路径为D:\netmaui\eShop\artifacts\bin\PlatformAdmin.API\debug\PlatformAdmin.API.exe。2项配置与预算测试通过（直接运行测试可执行文件，绕开dotnet test的本机IPC拒绝访问）。

真实网页验收：shjinfo在店铺Logo场景提交一次，草稿2cafda33-4957-4718-9cca-afc202bce256返回Ready（网页显示待确认），参考费用0.18元。刷新后仍为同一草稿；确认使用复选框未勾选，未发布。注意：该首张业务草稿夹带了规则标题及虚构商品装饰，图像内容不符合可发布Logo标准，不能据此声称设计质量已通过；本轮验证的是模型接通、队列、图片存储与读取。直接接口探测图保存为logo-provider-smoke.png；网页实拍为owner-draft-ready.jpg。

规则升级2026-11-27.1，限制只绘制Logo、禁止将规则/JSON绘制在图中。新草稿310b9a99-e443-44ba-b08b-63991c175c1e真实生成成功，但仍夹带规则文字，设计质量未通过，不可直接采用；保存owner-draft-v2-review.jpg作为问题证据。共进行1次直连探测与2次网页生成，不再追加付费尝试，所有草稿均未发布。两项测试在最终规则下重新构建运行通过。

2026-11-27修复规则文字入画：版本2026-11-27.2增加每场景绘画约束与negativePrompt；ShopDesignImagePrompt只将适用规则投影为简洁画面描述，不发送原规则编号、内部JSON、技术ID及无关商品资料。业务授权、快照、版本指纹、预算、独立发布校验保持后端执行。4项配置与绘画规则测试通过，默认目录重建0警告0错误，运行进程47276来自主仓库artifacts。通过shjinfo实际网页新增草稿72894526-2e90-4e70-8700-e25ae6a281eb，1024×1024，单张0.18元；原图目视只有绿色圆形小店和准确店名，无规则/JSON/商品装饰，已打开原图。新图未确认使用。页面进入时原310b9a99草稿已显示当前使用，此为本轮开始前状态，未覆盖。
