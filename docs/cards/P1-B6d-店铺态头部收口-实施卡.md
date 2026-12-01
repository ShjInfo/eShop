# P1-B6d 实施卡 · 店铺态头部收口（顶栏做招牌，店铺头去重）

- **来源**：2026-11-18 产品口径——普通顾客进店 = CATALOG 只显示该店商品，顶栏换成该店招牌。店招已在顶栏，内容区那条店铺头里的店 logo/店名成为重复信息。
- **前置**：P1-B6b（CATALOG 复用为店铺主页）、P1-B6c（店铺联系方式）
- **估算**：0.3 人日
- **交付**：一个提交（或工作区可核验 diff）+ 平台态/店态截图 + Windows Release 构建日志尾部

---

## 〇、现状（基线，不要回退）

当前工作区有三组**未提交**改动，视为本卡基线：

1. **顶栏已按模式切换**（`src/ClientApp/Views/CatalogView.xaml` 第 22–125 行）：
   - 平台态：街商汇 logo + 名称；
   - 店态：店 logo（无 logo 用 `ShopInitial` 首字色块，底色 `StorefrontAccent`）+ 店名，店名 `TailTruncation`（第 35–65 行）。
2. **店铺搜索与地图「进店」已接好**（`CatalogViewModel.TrySearchShopsAsync` / `OpenShopResultAsync`、`MapViewModel.OpenSelectedShopAsync`）。
3. **店态内容区顶部还有一条店铺头**（同文件第 144–183 行）：封面、48px 店 logo、店名、「返回平台主页」、公告、营业状态/焦点提示、店主按钮组（前台收银/装修）、推荐商品。

本卡只动第 3 项；第 1、2 项只核验，不重写。任何 `git checkout/reset/stash` 清理工作区的做法都视为不合格。

## 一、范围内

### 目标形态

店铺头改为单列、自上而下：

| 顺序 | 内容 | 说明 |
|---|---|---|
| 1 | 封面 72 高、全宽 | 背景仍为 `StorefrontAccent`；无封面时只显示色块，不出破图、不留白 |
| 1a | 「返回平台主页」 | 叠在封面右上角，小号、半透明黑底白字；店态可见可点 |
| 2 | 公告 | 仍受 `HasShopAnnouncement` 控制，最多 3 行 |
| 3 | 营业状态 / 焦点提示 + 店主按钮组 | `ShopStatus`、`FocusMessage`、「前台收银」`CanOpenPos`、「装修」`CanEditStorefront` 逻辑与 `AutomationId` 不变 |
| 4 | 推荐商品 | `HasFeaturedProducts`，交互不变 |

### 明确删除

- 店铺头里的 48px 店 logo 块（`ShopInitial` / `StorefrontLogo`）；
- 店铺头里的店名 `Label`（`ShopName`）；
- 因此不再需要 `ColumnDefinitions="56,*,Auto"` 三列结构，改为单列。

### 顶栏（只核验，不改）

- 店名保持 `LineBreakMode="TailTruncation"`，不换行，不把右侧顾客名/购物车/铃铛/账号挤出屏幕；
- 平台态与店态互斥显示，空店名不闪。

## 二、不做

- 不改进店/回平台逻辑、`ShopContext`、购物车按店隔离；
- 不新增页面、路由、Tab；
- 不动 `MapShopPreview`、店铺搜索结果卡、`/api/shops/directory`；
- 不动平台态顶栏与内容；
- 不删「返回平台主页」；
- 不调店铺装修编辑入口（F10）；
- 不引入新包、不升版本、不改工程文件。

## 三、验收（架构师逐条核验）

**代码**

- [ ] `git diff` 只含 `CatalogView.xaml`（确需时可加 `CatalogViewModel` 只读属性），不夹带其他改动。
- [ ] 店铺头区域不再出现 `ShopName` / `StorefrontLogo` / `ShopInitial`。
- [ ] `AutomationId="CatalogShopPos"`、`AutomationId="CatalogStorefrontEdit"` 保留。
- [ ] 顶栏 `IsPlatformMode` / `IsShopMode` 两组绑定原样保留。

**构建**

- [ ] Windows Release 全量重建 0 错误。
- [ ] 警告数不超过基线 24（仅 XC0022/XC0023）。

**界面（截图逐张看）**

- [ ] 平台态：顶栏街商汇，内容区无店铺元素，与改动前一致。
- [ ] 店态有封面：封面全宽，返回按钮在右上角，不压公告。
- [ ] 店态无封面：整块为店铺主题色，无白块、无破图。
- [ ] 打烊店：状态文案正常，头部不塌。
- [ ] 店主/店员：收银、装修按钮仍在；普通顾客看不到。
- [ ] 长店名：顶栏截断，不换行、不挤图标。

**交互（录屏或逐步截图）**

- [ ] 地图「进店」→ 头部形态正确。
- [ ] 搜索范围「店铺」→ 结果卡「进店」→ 头部形态正确。
- [ ] 深链 `//Main/Catalog?shopId=` → 头部形态正确。
- [ ] A 店 → 返回平台 → B 店：无旧店名/旧封面残留。

## 四、边界与风险

- **安全区**：返回按钮距封面右/上各留 6–8，避免贴边。
- **对比度**：半透明黑底（如 `#B3000000`）+ 白字，浅色封面也看得清。
- **布局塌陷**：删掉 48px 行后要重排 `Grid.Row`，公告/状态/按钮组/推荐商品不能留空行。
- **绑定通知**：店态切换时 `ShopName`/`StorefrontLogo` 的刷新逻辑不动，避免顶栏闪旧店。
- **代码风格**：只改必要行，不整文件格式化。

## 五、命令与交付

构建（本机 `artifacts` 无写权限，必须输出到 TEMP）：

```
dotnet build src\ClientApp\ClientApp.csproj -c Release -f net10.0-windows10.0.19041.0 -t:Rebuild ^
  -p:ArtifactsPath=%TEMP%\eshop-build-b6d --ignore-failed-sources ^
  -p:NuGetAudit=false -p:WarningsNotAsErrors=NU1801
```

交付：

- 结果写 `.codex/inbox/b6d-catalog-head.md`：改动文件、构建结果尾部、截图路径、三种入口与 A→B 切换的走查记录；
- 不 push；不回退工作区未提交改动。
