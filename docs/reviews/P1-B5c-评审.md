# P1-B5c 评审记录 · 完整管理导航宿主

- **结论：编译 0 错误 0 警告，但提交版本不是走查版本；12 个运行时修复未提交，B5c 不关单**
- HEAD：`7e0582b`
- 评审时间：2026-11-15

---

## 一、提交

| 分组 | SHA | 文件数 |
|---|---|---:|
| 管理导航宿主与入口 | `7ede8c6` | 9 |
| 平台管理页面 | `31607f6` | 39 |
| 店铺工作台与帮助资源 | `7e0582b` | 68 |

合计 116 个文件。分组边界清楚：宿主、平台页、店铺/帮助各自成组，没有混入 AppHost/Catalog。

## 二、构建

`7e0582b` 干净 worktree：**0 错误、0 警告**。原 `AdminNavigationHost` 的 CS0103 消失，`AdminNavigationStyleTests` 2 条通过。

**编译目标达成。**

## 三、但提交版本不是走查版本

手工走查的记录很长，结论要拆开看：

- 用**未提交修复**的构建，完成了：管理员 18 个页面进入/返回、店铺 `?manage=true` 侧栏、窄屏 overlay、分组收起/展开；
- 提交版本 `7e0582b` 本身在走查中出现：
  - 登录页 XAML 闪退（缺 `BrandLockupView`、`OnUserNameCompleted`）；
  - 分组收起时 `Microsoft.UI.Xaml.dll / 0xc000027b` 闪退；
  - `preferences.dat` 访问被拒绝；
  - 管理员/店主角色标签不刷新，`?manage=true` 进不去。

也就是说：**能跑的是工作区，不是 HEAD。**

## 四、未提交的运行时修复（12 个）

已修改：

- `ViewModels/AdminNavigationViewModel.cs`
- `ViewModels/CatalogViewModel.cs`
- `ViewModels/LoginViewModel.cs`
- `ViewModels/ProfileViewModel.cs`
- `Views/AdminNavigationHost.xaml(.cs)`
- `Views/LoginView.xaml(.cs)`
- `tests/ClientApp.UnitTests/ViewModels/CatalogViewModelTests.cs`

未跟踪：

- `Views/BrandLockupView.xaml(.cs)`
- `tests/ClientApp.UnitTests/ViewModels/AdminNavigationViewModelTests.cs`

这些正是让登录、分组、角色、偏好存储不崩的修复。

## 五、结论与下一步

**B5c 编译通过，但不能关单。** 先提交这 12 个运行时修复，再重建、重走关键路径：

1. commit `P1-B5c 修复登录页与导航运行时`（或拆登录、导航、角色三个）；
2. 干净 worktree 重建，确认仍 0 错误 0 警告；
3. 重走：登录→维护→分组收起/展开→店铺分类→返回；店主 `?manage=true` 侧栏；窄屏 overlay；
4. 截图附在新 SHA 上，旧截图不能当提交版本证据。

116 个文件的大提交本身可以接受，但**“走查的是工作区”这件事必须修掉**，否则关单证据不成立。

---

## 六、运行时修复与最终关单（`bae760a`）

### 补提交

| commit | 内容 | 文件数 |
|---|---|---:|
| `04e3e6d` | 登录页与品牌控件 | 5 |
| `4554d4a` | 导航状态、角色刷新与测试 | 7 |
| `bae760a` | 申请状态视图模型与 DI | 2 |

- `4554d4a` 构建仍有 **2 个错误**：`ProfileViewModel` 引用未跟踪的 `ShopApplicationStatusViewModel`，`MauiProgram` 缺 DI 注册；
- `bae760a` 补齐这 2 个文件后，干净检出 **0 错误、0 警告**。

### 新 SHA 手工走查

- 管理员：登录 → 维护 → 分组收起/展开 → 店铺分类 → 返回；702px 窄屏 overlay 打开/关闭；进程保持运行；
- 店主：`test-a` → 「经营」→ `ShopWorkspace?manage=true` → 侧栏、菜单高亮、店铺 #21 加载；进程保持运行；
- 截图均为新 SHA，不是之前的候选构建。

### 结论

**B5c 通过，可关单。** B5c 合计 6 个 commit、约 130 个文件；三次范围漏项（ContactRecovery、序列化注册、ShopApplicationStatusViewModel/DI）都是构建逼出来的必要闭包，最终完整。

Windows ClientApp 从最初的 **112 个错误**降到 **0 错误、0 警告**。
