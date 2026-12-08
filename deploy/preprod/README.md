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

## WK20 同步演练

在同一来宾内准备经核对的模拟发布包。包包含 `release`、`previous`、`migration`、九个应用服务各自的 `images` 镜像 ID（WK-20261208-13 起 shop/basket/ordering 不再固定 `rc-android` 旧镜像，统一随 RELEASE 构建并纳入核验；旧六服务包会被拒绝，需按新清单重新生成），以及 `templates` 中的定义、审核状态和有序图集。图片包含稳定 UUID、名称、MIME 类型、Base64 内容和 SHA-256。包校验值单独保管。测试更新镜像的 HTTPS `/wk20-release.json` 返回当前模拟发布标识。

将 `sync-release.py` 和 `apply-release.sql` 放在来宾部署目录。使用 `python3 sync-release.py PACK SHA256` 应用已经核对的包。工具核对前置版本、镜像和应用入口，备份平台库，在一个事务内应用本轮支持的增量迁移和模板图集。测试侧草稿、图集、订单和租赁附件指纹在切换前后分别记录。相同发布包可重跑，冲突或 `--inject-failure` 用于验证事务回滚和上一版应用恢复。演练覆盖模板定义和素材的模拟正式发布增量，正式发布源接入待联验。

## WK20 测试模板送审与导入

在本机来宾的独立数据库 `wk20_formal_promotion` 建立模板库结构和 `template-promotion.sql` 中的审批、导入台账。测试侧用平台后台接口把番茄炒蛋（G08）或音响租用（S25）送审并冻结版本。将 `template-promotion.py` 和 `import-reviewed-template.sql` 与 `sync-release.py` 放在来宾部署目录。

```bash
python3 template-promotion.py export 2 g08-reviewed.json
python3 template-promotion.py approve g08-reviewed.json --reason '同意导入为待发布版本'
python3 template-promotion.py import g08-reviewed.json
python3 template-promotion.py export 3 s25-reviewed.json --code S25
```

包只装入模板定义、有序示例图及送审审计引用。模拟审批单独登记审批人、说明、包摘要和目标库当前版本。导入在事务内再次校验审批与目标版本，把模板保存为 `Draft`。重复提交同一包返回原导入记录，另一审批包占用同一前置版本时返回冲突。来宾运维账号承担本轮模拟审批，正式审核身份、审批接入和发布流程待联验。

## WK20 指定店铺回同步和停用

把 `return-scoped-template.py` 和 `return-scoped-template.sql` 放在来宾部署目录。工具处理模拟正式库已审批导入的 G08 和 S25，并核对 WK19 测试店的稳定实例标识。默认来源为 G08 v22，演练 S25 时每一步传入 `--code S25 --version 3`。`publish` 将模拟正式版本开放给 1 号测试店并写出发布包。`apply` 遇到预发布同编号版本即报冲突，显式传入 `--map-next` 后为来源版本分配新的预发布编号并登记映射。重复应用同一版本保留映射。`retire` 写出停用包，再用 `apply` 将映射版本停用，原待审版本和草稿引用各自保留。S25 回同步包含结构化协议字段及对应图集，历史草稿和已签协议分别按原引用和原订单快照读取。

```bash
python3 return-scoped-template.py publish g08-v22-open.json
python3 return-scoped-template.py apply g08-v22-open.json
python3 return-scoped-template.py apply g08-v22-open.json --map-next
python3 return-scoped-template.py retire g08-v22-retired.json
python3 return-scoped-template.py apply g08-v22-retired.json
```
