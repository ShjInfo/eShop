# 网页端统一身份、店铺上下文与主导航

本阶段在 `src/WebApp` 现有 Blazor 网站上实现，不另建网站或改变数据库。范围为登录与退出、账号切换、店铺选择、五个业务入口的导航和权限保护。地图、店铺专属商城、平台维护表单、POS 与财务业务页面仍按后续阶段接入。

## 页面与行为

| 入口 | 路径 | 当前行为 |
| --- | --- | --- |
| 街图 | `/map` | 进入店铺选择；明确告知地图与定位待接入 |
| 商汇 | `/`、`/catalog` | 读取当前浏览店铺的真实商品、规格与组合；参见网页商城阶段说明 |
| 我的 | `/profile` | 登录、退出、切换账号、订单和购物车入口、查看工作权限 |
| 维护 | `/maintenance` | 按后端返回的平台管理员／小区团长权限显示导航与工作台 |
| 经营 | `/operations` | 先选择获授权店铺，再读取本店角色、开店进度与经营模式 |
| 店铺选择 | `/shops?kind=browse` 或 `kind=operations` | 浏览与经营分别选择，互不覆盖 |

游客显示街图、商汇、我的；维护、经营只在后端核验通过后显示。直接输入受保护地址仍须登录并核验权限。桌面使用顶部导航，窄屏使用底部导航，安全区域留白适配移动浏览器。

## 身份与权限

- 沿用 Identity 的 `webapp` OIDC 授权码登录，启用 PKCE；申请 `roles`、`shops`、`platform-admin` 及原交易权限。允许申请 scope 不代表获得管理员或店铺角色，实际权限由现有身份服务过滤并重新核验。
- 每个携带登录 Cookie 的动态请求通过 `api/identity/auth/context` 验证账号状态、人员锚点和当前权限；不使用过时 Cookie 角色决定导航。
- 登录过期或撤销会清除网页登录和店铺选择；身份服务暂不可用返回 503，保留登录 Cookie 供恢复后重试，阻止使用旧权限。当前不自动续期 access token，过期后重新登录。
- 退出和店铺选择只接受带有效防伪令牌的 POST。登录返回地址只接受站内路径。
- 本阶段采用静态 SSR 和完整页面导航。上下文服务为请求级 DI scope，结果只在本请求复用；切换账号或店铺后重新建页，不复用旧交互状态。新增交互式业务组件时须另行实现与当前账号／本店绑定的异步失效机制。

## 店铺上下文

- 浏览目录读取 `api/shops/directory`，经营目录读取同一接口的 `operations=true`；列表、角色和可访问店铺始终来自后端。
- 两种选择分别保存为加密且 HttpOnly 的会话 Cookie，绑定账号 subject；每次读取重新与当前目录核对。Cookie 仅为选择偏好，不是授权凭据。
- 经营选择额外请求 `api/hosted-shops/{id}/api/shop/capabilities` 核验店铺角色；经营首页重新读取权限与开店状态。选择店铺不启用库存、不开始交易、不修改账务。
- 不根据定位或目录第一条自动选店。当前目录接口主要覆盖平台托管店铺，自托管直连选择按后续业务阶段接入。
- 商城第二阶段已将网页商品、购物车、结算和线上订单改接 `api/hosted-shops/{id}` 的本店接口，使用浏览店铺上下文。经营上下文保持独立，具体规则与验证见 [web-store-commerce.md](web-store-commerce.md)。历史订单选择包含历史店铺；历史店铺不能继续购物。

## 运行配置与验证

`IdentityUrl` 为身份服务基址，包含部署所需的 `/identity` 前缀；`CallBackUrl` 保留原网站地址。新增可选 `PlatformApiUrl` 为平台 API 基址，默认 `https+http://platform-admin-api/`。主 AppHost 已补充 WebApp 对平台服务的服务发现引用。独立运行网站时需显式配置平台基址及原网站所需的交易服务、消息总线等配置。

修改涉及 WebApp、Identity 的 webapp 客户端 scope 配置和 AppHost 服务引用。初次实现时未重启实例；随后于 2026-11-25 按用户明确要求，在主仓库重建并通过 Aspire 重启 AppHost、Identity 和 WebApp，重新登录验证实际运行程序。

测试位于 `tests/WebApp.UnitTests`，已加入 `eShop.slnx` 与 `eShop.Web.slnf`。运行：

```powershell
dotnet run --project tests/WebApp.UnitTests/WebApp.UnitTests.csproj --artifacts-path .codex/validation/web-foundation/artifacts --no-launch-profile
```

该测试宿主使用合成账号、店铺和 HTTP 后端，验证真实 Cookie／防伪令牌／SSR 页面链路，不连接业务数据库；测试专用登录端点仅存在于测试程序集，产品程序未包含这些端点。正式 OIDC 密码登录、真实权限数据、反向代理回调及公网 HTTPS 仍需在实际部署实例更新后联调，不能以测试宿主通过替代。

2026-11-25 本次验证：WebApp、Identity.API、eShop.AppHost 均构建通过；上述测试 21/21 通过。Chrome 桌面与 400px 响应式预览已检查个人中心、经营入口、授权店铺选择及选择后的本店状态显示。验证输出位于主仓库 `.codex/validation/web-foundation/`；临时示例宿主已停止，原有 AppHost、Identity 与 WebApp 进程保持运行。

## 真实实例联调（2026-11-25）

真实登录联调补齐了两项协议适配：网页授权请求通过 `WebDeviceIdentity` 提供浏览器专属随机 `machine_id`（加密、HttpOnly Cookie，不使用硬件指纹）；Identity 的浏览器授权显式读取 `IdentityConstants.ApplicationScheme` 登录 Cookie，同时保留 API 的 Bearer 默认认证。三个项目实际运行输出均在主仓库 `artifacts/bin/`，构建零警告、零错误，网页测试仍为 21/21 通过。

用户在 Chrome 真实登录 `shjinfo` 后，本轮直接通过产品页面验证：

| 检查 | 实际结果 |
| --- | --- |
| 当前账号 | “我的”页面显示 `shjinfo` |
| 经营目录 | 仅列出“山海经信息”，身份为店主；浏览目录中的其他店铺未混入经营列表 |
| 选择经营店铺 | 顶栏与经营正文一致显示“山海经信息”；正常经营、开店设置已完成、进销存已启用 |
| 浏览与经营隔离 | 选择浏览“详情加购本机验收店 20261119045645”后，“我的工作”仍指向“山海经信息” |
| 维护权限 | 导航未显示维护入口；直接访问 `/maintenance` 显示“当前账号没有维护权限。” |
| 清除经营选择 | 返回 `/operations` 后显示“尚未选择／先确定本店”，未继续展示旧店经营状态 |
| 重新选择及刷新 | 重新选择“山海经信息”成功；刷新经营页后，本店名称、店主身份及经营状态保持一致 |

`shjinfo` 当前只有一家可经营店铺。因此本轮不把两家获授权经营店铺之间的 A→B 切换记为已验证，也未为验收修改店铺归属或账号权限。地图展示、POS 和财务业务办理仍属于后续阶段，公网回调／公网 HTTPS 不在本机浏览器验证结论之内。

本轮仅更新验证记录，未修改业务代码或重启服务；Chrome 最终保留在 `https://localhost:7298/operations` 的“山海经信息”经营页供用户查看。选择操作只改变当前浏览器的上下文偏好，未办理销售、支付或账务业务。
