# 街商汇矢量标识

本目录是“定位门头”标识的印刷/设计源文件。中文品牌名与副标均已转为轮廓路径，不依赖字体，不会出现换机缺字。

## 文件说明

| 文件 | 用途 |
| --- | --- |
| `街商汇-logo-horizontal.svg` | 横版标准组合，透明底，适用于 Web / 设计稿 |
| `街商汇-logo-horizontal-light.svg` | 横版反白组合，透明底，适用于深色背景 |
| `街商汇-logo-mark.svg` | 方形标识（圆角绿色方章），适用于头像、角标 |
| `街商汇-app-icon.svg` | 满版 App 图标，绿色底 + 定位门头 |
| `街商汇-logo-vector.pdf` | 4 页矢量文件：横版 / 方标 / App 图标 / 深色底反白预览 |
| `街商汇-logo-horizontal.eps` | 横版 EPS，透明底 |
| `街商汇-logo-horizontal-light.eps` | 横版反白 EPS，透明底 |
| `街商汇-logo-mark.eps` | 方标 EPS |
| `街商汇-app-icon.eps` | App 图标 EPS |

## 颜色

| 名称 | 色值 | 用途 |
| --- | --- | --- |
| 深绿 | `#14532D` | 主色、方章底色、标准字 |
| 陶红 | `#C84032` | 门头遮阳篷、强调点 |
| 米白 | `#FFF8ED` | 定位针、门面、浅色底 |
| 浅灰 | `#4B5563` | 品牌副标 |

## 使用建议

- **Illustrator**：直接打开 `街商汇-logo-vector.pdf`，4 页对应 4 个画板；或打开对应 `.eps`。所有内容均为路径，可直接改色、缩放、加出血。
- **Figma / Sketch / Web**：使用 SVG。
- **印刷 / 喷绘**：优先 EPS；最小使用宽度建议不小于 20 mm（横版），方标不小于 8 mm。
- 反白版是透明底，请放在深色背景上使用；PDF 第 4 页的深色底仅用于预览。
- 标识四周保留至少一个“门头高度”的留白，不要拉伸、描边或改比例。

## 重新生成

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\extract-outlines.ps1
python scripts\make-vector-logo.py
```

`extract-outlines.ps1` 从本机“微软雅黑”提取品牌名与副标轮廓，输出到 `docs/brand/outline-*.json`；`make-vector-logo.py` 再生成 SVG/PDF/EPS。更换字体或品牌色时，改这两个脚本后重跑即可。
