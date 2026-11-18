# P1-B6a-气泡与Windows 评审

- **结论：Android 气泡通过；Windows 管线通过，真实高德底图因缺 Web Key/域名授权未验**
- 提交：`c7be7c7`（父 `ccdff91`），13 个文件
- 评审时间：2026-11-16

---

## 一、Android：通过

| 项 | 结果 | 证据 |
|---|---|---|
| 原生气泡 | ✅ 带箭头，箭头指向选中 Pin | `android-verified-bubble.png` |
| 内容 | ✅ 封面、店名、320 米、评分 4.8、营业中、主营产品、关闭 | 同上 |
| 跟随 | ✅ 拖动/缩放，气泡随所选 Pin 变化 | `android-verified-pan/zoom.png` |
| 主营产品 | ✅ 留在地图页，右窗只主图 + 名称 | `android-verified-drawer.png` |
| 收起/关闭/空白 | ✅ 收起保留气泡；关闭可用；空白两层一起关 | `fold/close/clear.png` |
| 点商品 | ✅ CATALOG「旅行背包」，`productId=1` 200 | `android-verified-catalog.png` |

边缘 Pin 会平移让气泡完整可见，这个处理是对的。

## 二、Windows：管线通过，真实地图待验

| 项 | 结果 | 说明 |
|---|---|---|
| 缺 Key 回退 | ✅ | `map.html` 200、`map-config` 404，显示“Windows 地图待开通”+ 附近列表 |
| 离线高德夹具 | ✅ | WebView2 选中、HTML 气泡、右侧六项图/名、收起、空白、点商品进 Catalog |
| 真实高德底图 | ❌ 待验 | 本机没有高德 Web Key；截图明确标注“离线、无高德底图” |

### 需要配置

- `AmapWeb__Key`
- `AmapWeb__BrowserSecurityCode`
- 在高德侧授权实际加载 `map.html` 的网关域名

### 一个更正

现有 `shop-location.html` 用的是 **Leaflet**，不是高德 JS。所以“已有先例”只能证明 WebView + 地图页 + 双向通信的管线，**不能证明高德 JS 的 key/域名已通**。Windows 真实高德地图仍需单独开通。

## 三、构建与测试

- Windows ClientApp / PlatformAdmin：0 错误 0 警告；
- Android：0 错误，3 条既有 XA4301 警告（0 警告未达到）；
- 地图 MSTest 15/15；HTML 测试覆盖无配置、加载地址、气泡锚点、DOM 只图名、商品参数、收起、空白关闭（AMap 为替身）。

## 四、结论

**Android 部分完成**：气泡、箭头、跟随、右窗、Catalog 跳转都通过真机。

**Windows 部分未完成**：管线与回退可用，但真实高德底图需要 Web Key、安全密钥和域名授权；没有这三项，不能宣称 Windows 地图可用。

下一步：拿到 Web Key 后配到隔离 PlatformAdmin，复验 `map.html` 真实底图；在此之前 Windows 保持列表回退。
