# Pilot R1 种子数据

这些脚本只用于预发布/隔离测试，不用于生产。执行前确认目标数据库：

- `identitydb`：01
- `platformdb`：02、04
- 店铺库（预发布为 `wk19_shop_0000000001`）：03

顺序：

```bash
psql -U wk19 -d identitydb -f 01-identity.sql
psql -U wk19 -d platformdb -f 02-persons.sql
psql -U wk19 -d platformdb -f 04-shop-application.sql
psql -U wk19 -d wk19_shop_0000000001 -f 03-product.sql
```

说明：

- 01 复用现有 `bob` 账号的密码哈希；不写入明文密码，但要求目标环境已有 `bob`。
- 03 依赖店铺库已有默认仓库 `warehouse id=1`。
- 04 是预发布专用的合成“已通过平台托管申请”，让店铺出现在公开商汇；生产必须走正常审批。
- 重置：预发布用 Hyper-V 检查点回滚；不要在生产库执行删除/重置。
- `ShopApplication` 的固定 ID 仅用于合成数据，重复执行不会插入第二条。
