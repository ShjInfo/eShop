# 街商汇 Logo 设计

## 最终方案

采用 **A · 定位门头**：一枚地图定位针，内部是一家带三扇遮阳篷的门头；三颗店铺节点通过街道连线汇聚到针心，背景是若隐若现的街道网格。

完整方案图：[街商汇-logo方案.png](../街商汇-logo方案.png)

矢量源文件（SVG / PDF / EPS）：[img/logo-vector](../logo-vector/README.md)

## 设计释义

| 图形 | 表意 |
| --- | --- |
| 定位针 | 地理优先：附近店铺是第一入口，平台按街道/社区组织 |
| 门头 + 门 | 店铺为本：店是平台的客户，有独立主页、商品与结算 |
| 三节点汇聚 | 多店共享共建，汇成一条街（“汇”） |
| 街道网格 | 街道是运营单元，也是店铺的数字门牌 |
| 圆角方章 | 平台窗口 / 数字店铺门牌 |
| 深绿 · 陶红 · 米白 | 社区与生长 / 门头与人情 / 街墙与烟火气 |

## 文件

- 方案 A（最终）：`A-定位门头.png`
- 方案 B（备选，未采用）：`B-街角店铺.png`
- 生产资源：由 `scripts/make-brand-assets.py` 生成
  - Web / Identity / Hybrid：`logo-header.png`、`logo-footer.png`、`favicon.png`
  - 客户端：`appiconfg.png`、`jieshanghui_catalog.png`
  - 启动图：由 `scripts/make-splash-poster.py` 生成 `splash_android.png`、`splash_windows.png`

## 启动海报

- 竖版 `../街商汇-splash海报.png`：Android / iOS 启动图，同时作为品牌海报。
- 横版 `../街商汇-splash横版.png`：Windows 启动图，避免竖版在横向 splash 画布中被缩小。
- 文案：LOGO 主字“街商汇”，副标“捷尚慧 · 快捷 时尚 智慧”；主标题“街商汇——地图上的身边好店”，副标题“地图找店、周边优惠、线上下单、到店导航”。
- 生成：`python scripts/make-splash-poster.py`，会同步写入 ClientApp / HybridApp 的 `splash_android.png` 与 `splash_windows.png`。

## 重新生成

```powershell
python scripts/make-brand-assets.py
python scripts/make-splash-poster.py
```

脚本使用 Windows 微软雅黑字体绘制，输出 4 倍超采样后缩放，保证边缘干净；如更换品牌色，改脚本顶部 `GREEN` / `TERRA` / `CREAM` 常量即可。
