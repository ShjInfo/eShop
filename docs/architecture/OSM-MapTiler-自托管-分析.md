# OSM / MapTiler 自托管 · 详细分析

- 结论：**技术可行、成本可控；但在中国面向公众的 App 里，合规是决定性门槛，不建议用 OSM 底图替换高德。**
- 分析时间：2026-11-16

---

## 一、先分清三条路线

| 路线 | 是什么 | 是否自托管 | 费用（参考） |
|---|---|---|---|
| MapTiler Cloud | MapTiler 的 SaaS 瓦片/样式服务 | 否 | 免费档；Flex $30/月起，超量另计 |
| MapTiler Server（On-prem） | MapTiler 的私有化部署 | 是 | 非商用免费（≤100 MAU）；Standard **$2500/年**（单内部应用、≤500 MAU、**不含 B2B/B2C**）；面向 B2C 需 Custom 报价 |
| OSS 自建 | OSM 数据 + Planetiler + Martin + MapLibre | 是 | 软件免费；VPS $20–50/月 + 工程与运维 |

关键点：**MapTiler Server 的 Standard 档明确写“internal app only, no B2B or B2C”**。这个应用是面向店主的 B2C/B2B 产品，Standard 不适用，只能走 Custom；价格要谈，通常不便宜。

---

## 二、OSS 自建的技术栈

### 数据

- 从 Geofabrik 下载**省级/市级** `.osm.pbf`（不需要全球数据）；
- 一个省通常几百 MB，一个市更小。

### 瓦片

- **Planetiler**（Java，单机快）：PBF → `.mbtiles`，一个城市几分钟到几十分钟；
- 或 OpenMapTiles（Docker + PostGIS），更重，但生态成熟。

### 服务

- **Martin**（Rust）或 TileServer GL：把 MBTiles 发布为 `/{z}/{x}/{y}` 矢量瓦片；
- 同时提供 **glyphs**（Noto Sans CJK）与 **sprites**（图标）；
- 样式用 MapLibre Style JSON，自己控制配色/中文标注。

### 客户端

- Android：`MapLibreNative.Maui`（NuGet 4.0，MAUI 控件，`StyleUrl` 可直接指向自建样式）；
- Windows：MapLibre GL JS 放进 WebView（或 Mapsui）；
- 需要把店铺坐标统一到 **WGS84**，高德侧继续用 GCJ-02 时做转换。

### 更新

- 按月拉新 PBF，整城重建（比增量简单、可回滚）；
- 瓦片版本号 + 对象存储 + CDN；旧版本保留一段时间。

---

## 三、区域与硬件

以“一个城市/几个区”为范围：

| 项 | 参考 |
|---|---|
| PBF | 100–500 MB（省），市更小 |
| MBTiles | 1–5 GB（z0–z14/15） |
| 构建 | 4–8 GB RAM，5–30 分钟 |
| 服务 | 2 vCPU / 4 GB 起，前面加 CDN |
| 存储 | 对象存储 + CDN，按量 |

不需要全球瓦片，也不需要高并发集群；这是“小区域”方案最大的成本优势。

---

## 四、成本对比

| 项 | OSS 自建 | MapTiler Server | MapTiler Cloud | 继续用高德 |
|---|---|---|---|---|
| 许可费 | 0 | $2500/年（内部）或 Custom | $0–30/月起 | 按调用量 |
| 服务器/CDN | $20–50/月起 | 同左 | 无 | 无 |
| 工程 | 5–10 人日 POC，生产更多 | 3–5 人日 | 1–2 人日 | 0 |
| 运维 | 数据更新、样式、监控 | 厂商支持 | 厂商托管 | 厂商 |
| 数据控制 | 完全 | 完全 | 否 | 否 |
| 中国合规 | **风险高** | **风险高** | **风险高** | 合规 |

“省钱”只在**调用量很大**时成立；小体量下，高德的月配额/商用授权往往更便宜。

---

## 五、决定性因素：中国地图合规

这是比技术、比价格更重要的一条。

《地图管理条例》（国务院令第 664 号）：

- 第七条：从事地图编制，应取得**测绘资质**；
- 第十五条：向社会公开的地图，应报送审核；
- 第二十一条/二十二条：审核通过后核发**审图号**，并在地图显著位置标注；
- 第三十三条：互联网地图服务单位应依法取得相应测绘资质。

2024 年自然资源部办公厅、工信部办公厅《关于规范移动互联网应用程序中登载使用地图行为的通知》（自然资办函〔2024〕972号）进一步要求：

- APP 登载地图应履行**地图审核**、ICP 备案；
- 准确反映领土范围、行政区域界线、重要岛屿，并**标示审图号**；
- 使用未经审核的“问题地图”会被监管。

OSM 的现实问题：

- 数据由全球志愿者贡献，**未经我国测绘主管部门审校**；
- 国界、行政区划、敏感设施等可能存在错绘/漏绘；
- WGS84 与国内 GCJ-02 存在偏移，直接叠加会错位；
- **OSM 不是“审图号”底图**，MapTiler 的数据同样源自 OSM。

因此：

- **面向中国公众的 App，用 OSM/MapTiler 自托管底图，合规风险很高**；
- 合法路径通常是：使用有审图号的合规底图（天地图/高德/百度/腾讯等），或取得测绘资质并送审；
- 自建 OSM 更适合**内网、科研、POC、海外**，不适合直接面向国内公众发布。

---

## 六、MapTiler 两条路的具体判断

### MapTiler Cloud

- 优点：接上就能用、样式/字体/全球数据都有、无需运维；
- 缺点：SaaS，数据出境/合规问题仍在；按流量计费，量大不便宜；
- 适合：海外项目、POC、内部工具。

### MapTiler Server（On-prem）

- 优点：私有化、可离线/内网、MapTiler 提供样式与支持；
- 缺点：Standard **仅限内部应用**，B2C 要 Custom；仍是 OSM 数据，中国合规问题不解决；
- 适合：内网/离线/对支持有要求的企业内部系统。

---

## 七、如果仍要做，建议的 POC

**范围**：一个城市/几个区，内部或非公开环境。

1. 下载该市 PBF；
2. Planetiler 生成 MBTiles；
3. Martin 服务瓦片 + glyphs + sprites；
4. MapLibre Style JSON，中文标注；
5. Android 用 `MapLibreNative.Maui`，Windows 用 WebView + MapLibre GL JS；
6. 叠加自家店铺 pin（WGS84），验证点击/聚合/附近列表；
7. 测首屏、拖动、离线、包体与流量；
8. **合规评审**：确认是否公开、是否需要审图号/资质；不通过就不进入生产。

预计 1–2 周 POC；生产化再加数据更新、监控、CDN、样式维护。

---

## 八、最终建议

1. **国内面向公众的版本：继续用高德**，优先用官方离线地图/商用授权，不做 OSM 底图替换；
2. **内部/海外/POC：可以自建 OSS 栈**，成本低、可控；
3. **MapTiler Server 只适合内部**（Standard 不含 B2C）；面向公众要走 Custom，先拿报价再比高德；
4. 无论哪条路，**先把合规评审放在 POC 之前**，否则技术做完也不能上线。

---

## 九、参考

- [MapTiler On-prem 定价](https://www.maptiler.com/data/pricing/)
- [MapTiler Cloud 定价](https://www.maptiler.com/cloud/pricing/)
- [Martin 自建底图教程](https://maplibre.org/martin/recipe-basemap-selfhosted/)
- [MapLibreNative.Maui 4.0](https://www.nuget.org/packages/MapLibreNative.Maui/4.0.0)
- [地图管理条例（国务院令第664号）](https://www.gov.cn/zhengce/2015-12/14/content_5023591.htm)
- [自然资源部/工信部 APP 地图通知（2024）](https://www.openstreetmap.org/user/booktiger/diary/404101)
- [GCJ-02 与 WGS84 差异](https://www.showapi.com/guides/coord-convert-concepts-1252)
