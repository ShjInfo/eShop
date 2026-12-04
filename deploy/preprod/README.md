# WK-20261204-19 本机预发布

Docker Compose 只在 Hyper-V 来宾 `eshop-preprod-wk19` 上运行。交换机使用 Hyper-V Default Switch。Windows 与 Android 验收应用在来宾外运行。本地 HTTPS 使用来宾 IP 与独立测试证书，按该证书验证请求。每次来宾重启后重新确定 IPv4 地址。

## 部署输入

从同一 Git 提交发布下面的 Release 组件，按表中名称整理到 `publish/`。MockPay 为测试工具，其发布需显式指定 `-p:IsPublishable=true -p:IsTransformWebConfigDisabled=true`。使用全新的外部目录收集发布产物和验收凭据。

| 目录 | 项目 |
| --- | --- |
| `platform` | `src/PlatformAdmin.API/PlatformAdmin.API.csproj` |
| `identity` | `src/Identity.API/Identity.API.csproj` |
| `gateway` | `src/PlatformGateway/PlatformGateway.csproj` |
| `web` | `src/WebApp/WebApp.csproj` |
| `mockpay` | `tools/MockPay/MockPay.csproj` |
| `catalog` | `src/Catalog.API/Catalog.API.csproj` |

把本目录、`publish/` 和 [租赁沙箱数据库结构](../../docs/database/rental-sandbox.sql)传到来宾同一目录。在该目录运行 `bash start.sh rc-<提交短号> <来宾IPv4>`。脚本生成本环境的凭据、HTTPS 证书和实验性附件证书，初始化租赁测试数据库，检查身份、Web 和平台端点就绪后记录发布版本。保管来宾 `.env`、`attachment-store/` 和 `tls/server.key`。日志保留镜像 ID、版本和访问结果。

音响租用客户演示启用前，由测试店主经已授权的草稿和协议接口导出一份合成样例，保存为 `rental-sample/sample.json`，格式为 `{ "shopId": 1, "draft": {...}, "agreement": {...} }`。将 `RENTAL_SAMPLE_PATH` 设为容器内的 `/wk19-sample/sample.json`，并核对 `RENTAL_DRAFT`、`RENTAL_SHOP_ID` 与实际导出内容。预发布 Web 以只读方式挂载这个样例目录，客户仍须以配置绑定的测试账号登录。

## 恢复核验

运行 `bash recover-template-baseline.sh` 检验平台数据库备份能恢复到新的隔离数据库。脚本核对类目、模板版本和示例图记录数，记录备份摘要和恢复库名。确认旧版平台应用兼容当前预发布库后，可用 `bash rehearse-platform-rollback.sh baseline-<提交短号>` 核对真实旧镜像启动和候选镜像恢复。完整恢复演练还需配套数据库、附件和证书恢复点，以及草稿、附件权限和订单凭据的复核。
