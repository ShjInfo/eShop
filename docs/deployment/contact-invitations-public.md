# 邀请分享与公网 TLS 验收

本机主仓库：`D:\netmaui\eShop`。邀请链接沿用联系人申请同意、设备配对与加密规则；打开落地页不写入联系人或聊天。

## 分享地址

- 正式 WebApp 可设置 `PublicSite:BaseUrl`，使用其 `/invite/contact/{id}` 页面。
- 本机 WebApp 未配置正式网页入口时，复制、二维码、系统分享优先使用后端提供的同一张名片的公网邀请地址；「预览名片」使用当前网页入口。
- 客户端使用 `ContactInvites:PublicBaseUrl` 提供的 `/api/public/contact-invites/{id}/page`。此入口可独立显示最小名片和客户端添加说明，无需网页登录。
- 只有确实部署了正式 WebApp 才设置 `ContactInvites:WebAppUrl`。不能将网关首页冒充 WebApp 登录页。
- 测试不要持久记录仍有效的邀请令牌；名片为 15 分钟时效。

## 分层验证

1. 本机浏览器：核对本人名片、有效期、二维码和分享链接；预览最小名片、倒计时及复制。有效链接打开不等于申请添加。
2. 云端源站：`nginx -t`；核对证书 SAN、有效期、续期计时器；使用 `curl --resolve jieshanghui.cn:443:127.0.0.1 https://jieshanghui.cn/gateway/health`。这一步是源站检查。
3. 客户端公网：运行 `./deploy/test-public-invitation.ps1 -InvitationId '<有效名片 GUID>'`，用 GET 检查健康接口（200）、有效名片（200）和无效名片（404）。名片到期后应重新获取，不能将过期 404 当作 TLS 故障。
4. 独立外网：用 Chrome 打开复制的实际 HTTPS 地址，核对证书、显示名称、倒计时、复制，以及实际可用的添加说明／网页登录入口。独立网络通过后才可认定对外分享可用。

`-OriginIp` 固定连接地址但保留 SNI 和域名校验；`-ProxyUrl` 可指定一条代理路径对比，二者不能混用。脚本不修改 DNS、VPN 或证书，不输出完整名片正文，不自动申请联系人。去掉 SNI、跳过 TLS 校验、服务器回环成功均不能代替外网验收。

## 2026-11-30 排查结果

- Chrome 本机名片与落地页：已验证分享复制的是后端公网地址、本机预览分开、匿名 390px 无横向溢出、倒计时、CSP 脚本与复制；点击申请先进入登录页，失效名片没有申请入口。使用专用测试账号，不重置原有 shjinfo–Admin 配对。
- WebApp 已从主仓库构建并重启；名片链接选择、邀请权限与联系人申请相关的 6 项测试通过。公网检查脚本已校验语法、拒绝非 HTTPS 站点，并实际记录公网 TLS 握手失败。
- 云端 `nginx`、`frps`、证书续期计时器正常。证书包含 `jieshanghui.cn` 与 `*.jieshanghui.cn`，有效期为 2026-11-17 15:50:20 UTC 至 2027-02-15 15:50:19 UTC。
- 云端使用完整域名访问健康接口及真实有效名片返回 200；公开名片保留 `no-store`、`no-referrer`、禁止索引与 CSP。
- 本机 Chrome 公网访问报 `ERR_CONNECTION_CLOSED`。本机 DNS 存在 `198.18/15` fake-IP，但固定真实源站地址、物理网卡临时路由与限定域名代理对比也未稳定恢复。临时测试路由已删除，代理运行配置已恢复原值。
- 独立 SSL Labs 检测返回 `Failed to communicate with the secure server`，不是只有本机失败。
- 公网 HTTP 返回 `403 Forbidden`、`Server: ADM/2.1.1`，阻断页指向云厂商的「该网站暂时无法访问」提示，列出未备案、备案信息不符、同步延迟及其他限制。不能由通用提示页判断具体是哪一项，须核对域名在当前接入商的状态或提交工单。
- 尚未通过外网分享验收。没有通过关闭 TLS 校验、关闭 SNI、修改 DNS 为 CDN 或重签证书来掩盖阻断，也没有更改账号、配对或聊天数据。

华为云的 [域名无法访问排查](https://support.huaweicloud.com/domain_faq/domain_faq_040112.html) 与 [备案通过后仍被阻断的处理](https://support.huaweicloud.com/icp_faq/icp_05_0125.html) 可用于控制台核查。Cloudflare 当前令牌只有 DNS 权限，读取 SSL 设置返回 403；本次未变更 DNS 记录或 SSL 模式。

## 接入核查／工单资料

可将下面内容交给云服务器所属账号的维护人员；无需附带 API Token、服务器私钥或联系人邀请令牌：

> 域名 jieshanghui.cn，源站公网 IP 1.94.227.232。2026-11-30 外部 Chrome 使用正常 SNI 与证书校验时连接被关闭；固定真实 IP 也未稳定恢复。独立 SSL Labs 检测无法与安全服务器通信。HTTP 返回 403，Server 为 ADM/2.1.1，提示页为「该网站暂时无法访问」。云服务器内用完整域名访问 HTTPS 网关及公开名片均返回 200，Nginx 配置检查通过，证书链有效且包含该域名。请核对本域名的备案、华为云接入及同步状态，并确认是否存在接入层阻断及具体解除条件。

控制台核查完成后，重新运行公网脚本，再用 Chrome 从实际分享链接走到名片核对；只有独立外网也通过，才将此项状态改为已验收。
