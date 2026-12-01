# 店铺与小区服务卡片

2026-11-25，主仓库 `D:\netmaui\eShop`。

## 微软规范与项目实现

网页参考微软 [Fluent 2 Card](https://fluent2.microsoft.design/components/web/react/core/card/usage/)：标题区、资料区和操作区明确分开；单张卡片围绕一家店铺或一个服务点；有多个操作时，分别提供链接／按钮，不把整张卡片做成嵌套按钮。标题16号常规字，业务正文14号，辅助文字12号；保留平台品牌色、手机换行、原生语义和键盘焦点。

[Adaptive Cards](https://learn.microsoft.com/en-us/adaptive-cards/) 是JSON卡片交换与宿主渲染规范，适用于Teams、Outlook等集成。本次采用原生Razor／HTML实现网页，不宣称实现Adaptive Cards JSON协议，也不新增React运行时。

## 联系与私信

- 店铺与团长服务卡片均有“私信留言 · 平台推荐”，作为主要联系入口。店铺公开电话和微信仍按原公开开关展示；团长其他对外联系方式可选填。
- 店铺入口 `/messages/contact/shop/{id}`；小区入口 `/messages/contact/community/{id}`。游客先登录，恢复同一入口后由后端解析店主或在任团长。链接不包含私人用户名，点击只创建／恢复草稿，不发送。
- 草稿持久保存店铺／小区标识和已核对的负责人身份；收件方不可通过表单修改。核对时和发送事务内再次验证，负责人变化后拒绝误投，保留旧草稿。
- 发送绑定当前账号；发送前仍须客户核对。草稿隔离、附件校验、发送幂等与不确定结果按原私信机制处理。普通“写私信”不自动恢复卡片联系草稿。
- 小区投递使用平台人员标识 `ToPersonGuid`，只在小区有效、团长在任且人员有效时可投递；回复和会话沿用既有私信规则。店铺投递保留原ShopId通道的兼容性。

## 可抓取的公开资料

- `/shops/{id}` 服务端输出店名、分类、地址、介绍、营业状态和公开联系方式；`/community/{id}` 输出团长服务点资料。停用或未公开目标返回404，不返回私有经营数据。
- `/discover` 为可分页的公开目录，原生 `<a href>` 链接到店铺详情；街图原始HTML有目录入口。`/sitemap.xml` 发布目录各页地址，爬虫由目录继续发现店铺；`/robots.txt` 声明站点地图并避开私有业务路径。robots不能替代后端鉴权。
- 店铺页包含独立标题、描述、规范链接和与可见资料一致的Schema.org `LocalBusiness` JSON-LD；只使用真实公开字段，不生成评分、价格或图片事实。默认JSON编码转义脚本敏感字符。
- 配置 `PublicSite:BaseUrl` 为正式网站根URL；开发环境无配置时采用当前站点地址。配置域名后仍应通过正式部署、搜索引擎站长工具检查抓取；本机localhost不对公网爬虫开放，不能据此宣称已收录或保证排名。

参考：[Google JavaScript SEO](https://developers.google.com/search/docs/crawling-indexing/javascript/javascript-seo-basics)、[可抓取链接](https://developers.google.com/search/docs/crawling-indexing/links-crawlable)、[LocalBusiness结构化数据](https://developers.google.com/search/docs/appearance/structured-data/local-business)。

促销详情仍在卡片“促销活动”中按客户展开显示；图片在展开后请求，且后端再次检查有效期限与团长监督状态。
