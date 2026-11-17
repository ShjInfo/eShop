# 任务卡：手机 ClientApp 公网可访问（生产化）

> 交给编程工具执行。自包含，不需要额外上下文。
> 仓库：`D:\netmaui\eShop`　基线分支：`main`（**当前有未提交改动，先 stash 或新开分支**）

---

## 1. 背景与现状

平台已经通过 `云服务器 + frp + Nginx + Let's Encrypt` 暴露到公网，Web 端已验证可用。
现在要让 **MAUI 客户端（`src/ClientApp`）** 在手机上通过公网域名访问后端。

**当前已部署并验证过的（服务器侧，不在本次任务范围）：**

| 入口 | 地址 | 后端 |
|---|---|---|
| 平台网关 | `https://jieshanghui.cn` | PlatformGateway :8080 → Identity / PlatformAdmin |
| 移动 BFF | `https://m.jieshanghui.cn` | mobile-bff :11632 → catalog / shop / orders / identity |
| 隧道 | frps :7000，映射 8080、11632 到 `127.0.0.1` | frpc 跑在开发机 |

已验证：`GET https://m.jieshanghui.cn/catalog-api/api/catalog/items?api-version=1.0` 返回 **200 + 101 条数据**；
`https://jieshanghui.cn/identity/.well-known/openid-configuration` 的 `issuer` 正确。

**但有一处临时妥协必须修**：为了让 BFF 能用，AppHost 启动时用了 `AllowedHosts=*`。
原因见第 3 节「关键坑」——这个变量污染了所有子进程。

---

## 2. 目标（全部满足才算完成）

1. 删掉 `AllowedHosts=*` 这个权宜之计，改为**只对网关生效**的正确配置；后端不再被误伤。
2. 客户端**不再依赖用户手填设置页**：Release 构建默认指向公网域名，Debug 保持本机回环。
3. 购物车可用：basket 的 gRPC（:5221）通过公网暴露，客户端能走 HTTPS gRPC。
4. 商品图片能正常显示（图片 URL 由客户端拼接，需与 BFF 路由对齐）。
5. `deploy/` 脚本补上 `m.jieshanghui.cn` 的站点与证书，换机器可复现。

---

## 3. 关键坑（本次踩过，别再踩）

| 现象 | 真因 | 正解 |
|---|---|---|
| BFF 全部路由返回 **400 Invalid Hostname** | AppHost 进程的环境变量 `AllowedHosts` 被**所有子项目继承**，YARP 转发后后端拿转发来的 Host 去比对白名单，全被拒 | 只在 `platform-gateway` 资源上设 `AllowedHosts`（`WithEnvironment`），其它项目不设 |
| 改了 `AllowedHosts` 仍 400 | YARP 默认**不保留原始 Host**，会改写成目标地址 | 排查时先直连后端端口验证，别只测 BFF |
| 本地测 `127.0.0.1:11632` 也 400 | 同上，与 Nginx/frp 无关 | 不要误判成网络问题 |
| 证书签不下来 | `m.` 记录刚加、权威 NS 还没同步（LE 侧 NXDOMAIN） | 等 2–5 分钟重试，先 `dig @ns11.xincache.com` 验证 |
| gRPC 走 Nginx 失败 | gRPC 需要 HTTP/2 + ALPN，普通 `proxy_pass` 不行 | 用 `grpc_pass` 或 `listen 443 http2` 的独立 server 块 |

---

## 4. 任务清单

### T1　修掉 AllowedHosts 污染（优先级最高，先做）

**文件**：`src/eShop.AppHost/AppHost.cs`（约 135–144 行，`platformGateway` 定义处）

- 去掉全局 `AllowedHosts` 的依赖；在 `platformGateway` 资源上显式注入：
  - `AllowedHosts` = `localhost;127.0.0.1;[::1];{PublicUrlHost};{MobileHost}`
  - 值从配置读取，允许环境变量覆盖
- 其它项目（catalog/shop/orders/identity）**不要**设置 `AllowedHosts`，让它们用框架默认。
- 开发体验：本地 `aspire run` 不设任何环境变量也能正常工作。

**验收**：

```bash
# 网关：未知 Host 必须被拒
curl -sk -o /dev/null -w "%{http_code}" -H "Host: evil.example" https://jieshanghui.cn/gateway/health
# 期望 400

# BFF：正常 Host 必须通
curl -sk -o /dev/null -w "%{http_code}" "https://m.jieshanghui.cn/catalog-api/api/catalog/items?api-version=1.0&PageSize=1"
# 期望 200
```

### T2　客户端默认端点按构建配置注入

**文件**：`src/ClientApp/Services/Settings/LocalBackendEndpoints.cs`、`src/ClientApp/ClientApp.csproj`

现状：默认值写死 `localhost` / `10.0.2.2`，真机必须手填设置页。

要求：

- 在 `.csproj` 增加属性（可被 `-p:` 或环境变量覆盖）：
  ```xml
  <EshopApiBase Condition="'$(EshopApiBase)' == ''">https://m.jieshanghui.cn</EshopApiBase>
  <EshopIdentityBase Condition="'$(EshopIdentityBase)' == ''">https://jieshanghui.cn/identity</EshopIdentityBase>
  ```
- 通过 `AssemblyMetadata` 或生成常量注入，`LocalBackendEndpoints` 读取：
  - `Release` → 公网域名
  - `Debug` → 保持现有 `localhost` / `10.0.2.2` 行为（模拟器联调不回退）
- 设置页仍可覆盖（保留现有逻辑），只是**不再是必填**。
- 不得把域名硬编码在 `.cs` 文件里，只能来自构建属性。

**验收**：Release 包安装后不填设置页，商品列表能直接加载。

### T3　暴露 basket（gRPC :5221）

- 服务器：frpc 增加 `basket` 代理（`remotePort = 5221`）；Nginx 增加 gRPC server 块：
  ```nginx
  server {
      listen 443 ssl http2;
      server_name grpc.jieshanghui.cn;   # 或 m.jieshanghui.cn 下独立端口
      ssl_certificate     ...;
      ssl_certificate_key ...;
      location / {
          grpc_pass grpc://127.0.0.1:5221;
          grpc_read_timeout 120s;
      }
  }
  ```
- 客户端：`BasketService.cs:167` 的 `GrpcChannel.ForAddress(...)` 需支持 `https://`；
  确认 `Grpc.Net.Client` 能走 TLS（默认支持，但需 HTTPS 端口与证书匹配）。
- **注意**：gRPC 不能和现有 `m.jieshanghui.cn` 的 HTTP 站点共用同一个 443 server 块，
  需要独立子域名或独立端口，二者选一并在文档里写清楚。

**验收**：App 里加购、改数量、删除购物车条目全部成功，抓包无 `Unavailable`。

### T4　图片 URL 对齐

**文件**：`src/ClientApp/Services/FixUri/FixUriService.cs:32`

- 现在拼的是 `{GatewayBase}/api/catalog/items/{id}/pic`。
- 确认 BFF 的 `/api/catalog/{*any}` 通配路由能命中（当前 `Extensions.cs:147` 有该路由），
  并验证返回的是图片而非 JSON。
- 若不通，改为走 `/catalog-api/api/catalog/items/{id}/pic`（BFF 显式路由）。

**验收**：列表页与详情页图片全部加载，无 404/401。

### T5　部署脚本补齐

`deploy/` 新增（可复用现有手工配置）：

- `nginx-mobile.conf.template`：`m.jieshanghui.cn` → 11632，含 `X-Forwarded-Proto`、长超时
- `nginx-grpc.conf.template`：basket 的 gRPC 站点
- `frpc.toml.template`：三条代理（8080 / 11632 / 5221）
- `setup-mobile.sh`：幂等，检测站点是否已存在再写

**验收**：在干净机器上执行脚本后，`curl https://m.jieshanghui.cn/...` 返回 200。

### T6　文档

`docs/self-hosting/public-deployment.md` 增加「移动端接入」一节：
入口对照表、客户端端点配置方式、gRPC 注意事项、常见 400/502 排查顺序。

---

## 5. 验收标准（整体）

| # | 检查 | 期望 |
|---|---|---|
| 1 | 不设环境变量启动 AppHost | 网关 8080 起来，日志 PublicUrl 正确 |
| 2 | 未知 Host 访问网关 | 400 |
| 3 | `m.jieshanghui.cn` 商品接口 | 200，含数据 |
| 4 | 商品图片 | 200，`Content-Type: image/*` |
| 5 | App 登录（系统浏览器） | 登录成功并跳回 App |
| 6 | App 购物车增删改 | 全部成功 |
| 7 | `dotnet test --solution eShop.Web.slnf` | 全绿 |

---

## 6. 涉及文件

```
src/eShop.AppHost/AppHost.cs                          # T1
src/ClientApp/Services/Settings/LocalBackendEndpoints.cs  # T2
src/ClientApp/ClientApp.csproj                        # T2（构建属性）
src/ClientApp/Services/Basket/BasketService.cs        # T3
src/ClientApp/Services/FixUri/FixUriService.cs        # T4
src/Identity.API/Configuration/Config.cs              # 只读，确认 MauiCallback
deploy/                                               # T5（新增）
docs/self-hosting/public-deployment.md                # T6
```

---

## 7. 约束与禁区

- **不要**把 `jieshanghui.cn` / `m.jieshanghui.cn` / `1.94.227.232` 硬编码进 `.cs`。
- **不要**放宽 `GatewayExtensions.cs` 里 PublicUrl 必须 HTTPS 的校验。
- **不要**为了省事再全局设置 `AllowedHosts=*`。
- **不要**提交任何证书、token、数据库密码。
- 每次改动独立 commit，提交信息中文，附验收命令输出。

---

## 8. 交付

1. 分支 `feat/mobile-public-access`，按 T1–T6 分 commit。
2. PR 描述附第 5 节 7 条的实际输出。
3. 明确列出「需要人工在服务器/手机上执行」的步骤。
