# 首批 35 类后台自动化隔离验收

2026-12-03 · WK-20261203-21 · [原验收表](WK-20261203-08-local-commerce-acceptance.md)

主仓 `D:\netmaui\eShop`，实现提交 `b192e6c`。独立回环 PostgreSQL、实际托管 HTTP 入口和 MockPay 两组随机复测共通过 70 项分类业务及 6 项迁移。每组覆盖 29 个交易与 6 个信息类目。

交易类验证发布或报价、下单、计价收款、履约、争议和原路退款。信息类验证发布、拒绝下单付款、撤回和撤回后不可查。每行列出两组测试中的代表性订单及退款，或信息发布编号。新增类目的全部样单及凭据见分项记录。

| 类目 | 样单 | 种子 41017 订单 / 退款或信息编号 | 种子 92063 订单 / 退款或信息编号 |
| --- | --- | --- | --- |
| G01 | 抽纸 | `d52a91a2-2b52-4b6f-8eb1-5c92433628b0` / `914ea408-7407-49f3-a790-40159a1b7ed9` | `4b286175-63ff-415f-93d5-31b09dabfbcb` / `3b1bbc9f-84a8-4834-9c7e-cef73f51c7f0` |
| G02 | 二手办公椅 | `3f0129a4-661d-4716-8a1d-7c54a7135e7e` / `5d5ff70d-c9e2-4dac-bb9f-69e5dacad291` | `16f3d3bf-708f-4d14-8e02-799e58e1f216` / `63746a28-4e92-47c0-8ff4-cc0d0f938a6c` |
| G03 | 二手手机 | `b02de1c3-5e45-489e-a232-9111fb445778` / `4cc0922b-ce94-493e-851c-9dc6f2d3f3ed` | `47b49838-97f0-4d5c-9958-49a2a62a2cd2` / `0320a2f5-c438-46d6-96b5-5a0ee175ed08` |
| G04 | 快递纸箱 | `14bf50a3-5f4d-4b05-88df-f496f83d56c5` / `006955ce-a79c-4a1f-9784-3a55cb73bd20` | `54bd8be5-36af-4e37-a8b0-515c4253e809` / `4f13bda6-fed9-42c3-9379-a91eb8566491` |
| G05 | 生日花束 | `292b13c2-a9d6-4dbe-af81-470ba6689ab7` / `e5391f35-6f5c-4563-971c-e8b142676f63` | `35400bca-031c-45a2-ad0a-9e2a163cae2f` / `80f091cd-f9bc-4bd5-bf8b-0c08ee4a32b3` |
| G06 | 空调滤网及安装 | `02bd4785-8974-4db8-9de3-3710a986b485` / `36070e09-c17b-4c25-b781-d80eeafe15e4` | `89a7c992-8f80-4570-83db-1de68c077222` / `e006ecdc-4fd8-4804-a652-6d58c3c3ee42` |
| G07 | 袋装猫砂 | `97e99823-ffb3-4dd2-804a-a7b1c693e21f` / `7dac694c-35ce-484e-9867-682da539fa67` | `f919f9e4-dca7-408e-aceb-760810bd1c85` / `232e665f-06f8-4efa-959a-b186213549db` |
| D01 | 家庭记账表 | `dc5f804a-4708-48ca-80c8-25887dd012cb` / `ae177d0f-517d-4c83-91ea-be8bdd80dffe` | `17767678-8297-4fa6-afaf-2e578d3d84d9` / `e1352bae-3a8b-4d6f-8f15-796beba5ada9` |
| D02 | 烘焙讲义 | `1e774d4e-54f1-4ddb-95f2-07d825c59a5e` / `c83dc6ec-2415-41a3-901e-971e4d8eee64` | `8cf16c60-5cdd-4b9b-9493-268cee8676e4` / `2be3d577-d187-4587-8686-2231a98eb05a` |
| D03 | 图标包 | `9e25772a-4919-4abf-a037-c3bf449cbd60` / `5dd481a1-11ab-4fb0-8c8a-dc75666d8afc` | `99cfc526-7e09-40f7-9b98-2291c5d1eb8a` / `fd71901c-687c-4b47-ae8b-459893b2f39b` |
| D04 | 表格转换工具 | `963a07b0-4bf3-4175-b688-3bc51b36479a` / `8ab6b060-e19e-48bf-81de-e2ff1952d186` | `ee9c2614-e54b-4dbe-84a2-7665e82d884d` / `e9cd5e2d-d806-444c-9833-0ff52bba2699` |
| S01 | 跑腿 | `b6e8a777-369d-45ea-960f-8b5ce00c84bc` / `345501ab-45fc-4d30-9b20-3936a15a10a5` | `573b99de-4fe2-45b9-a328-9ee7bd5345c7` / `0736af48-f24f-4975-8b0c-51f710b91b61` |
| S02 | 上门保洁 | `f4ed940a-c6fe-48ec-91f6-c848ad79bd02` / `371b658c-21be-4804-889e-d43ec252b895` | `8131948c-5636-41af-82fe-bdec8f6ab6e0` / `474b39ab-7f8f-4044-ab34-c53a5095e52b` |
| S03 | 小型搬家 | `d2af6aa0-86fe-4db1-90b7-16e6ced45d21` / `0d33b3a3-093a-473a-9483-2f9d3802fd4e` | `89be6101-bf3a-4c99-816e-30a42967813d` / `70fce84c-c9b1-4b35-8f46-1e53ff7929ef` |
| S04 | 上门安装 | `0102d5b3-ef0f-40ea-b3b0-9affed383ab3` / `a34304c0-f9c6-4e50-bd6d-6dd60d5c8fe4` | `95e7c8a6-2c64-4809-b9e6-646154a5caa2` / `3362acf3-40cf-4e35-adee-4a51336e08d9` |
| S05 | 临时装卸 | `dc229fb8-01c1-46bb-908e-fffcc55903cf` / `edbdbdcb-c09c-4577-9ff2-0e13991769cc` | `7b189e97-6ad3-4fe9-91f0-8c57de51aec5` / `cd7af76f-15b8-4fb3-8350-e27ad7841d9c` |
| S06 | 短时作业协作 | `d180eb43-3be4-4ddd-b552-f94c8c94b2a9` / `f90b4aca-bd6d-40f2-873f-16fbd430c0f3` | `3e330cde-fdb8-4a22-b80c-0f71e64008a8` / `3671f922-cdf7-4629-a784-7434d0208f6b` |
| S07 | 预约咨询 | `7367b764-9ddf-4da8-88c7-f3aa1eabfac3` / `410ba287-dee1-4e84-ae1a-0590365650b5` | `0959a21e-8443-425b-9aa4-60a1ff4ad662` / `4db7eed5-0292-42b4-acfa-839f5a605918` |
| S08 | 合同审阅 | `9b940214-5946-4e4e-bc05-852cf20df7ad` / `2a1644cb-dcd1-4f07-86dd-34718330d2f0` | `b0fc4839-3efe-4d7d-9a16-e097d9573247` / `5894899a-db8b-4774-9ed6-4a7b8b9719c9` |
| S09 | 文件翻译 | `888807c9-ad33-49b8-8d21-d5a6233a867b` / `2cdf33d8-68e3-4703-a195-d56eda138471` | `59617453-67fe-4490-96cb-9acf9cabcf42` / `9bb9b18b-02c4-44d9-9edf-a56a1f945848` |
| S10 | 资料整理 | `4f3cffbc-4479-49d6-8498-ad90301569c6` / `dea21774-1990-4b5a-bc81-6874d75ec99a` | `65ee7e54-4183-4cb8-8caa-9ec7e6c55ad7` / `ceb769e5-f82d-40e4-962d-fab4c030f84e` |
| S11 | 仓库引荐 | `04532a7f-9f6a-493a-9338-e20e5d9a567b` / `9f2089e9-7c63-4966-8e81-d3dfb362c52d` | `61a3173b-78d2-4079-854a-1d2b6dfdadc6` / `4680a588-2839-4b8e-9388-552c0fd4427c` |
| S12 | 商务供需撮合 | `b2e7cb28-cdb5-468b-972f-ad7abbc80d54` / `918ddca8-c970-44e3-9d96-1f11fa6b58ef` | `95b57c81-e151-42c7-b216-4eb226cf2b24` / `70b3e5fd-3ff3-460b-838b-b5b35736c84b` |
| S13 | 体验与课程 | `3eb5c75a-26a1-45db-b199-e0b8c7c1242d` / `5665c22f-8531-4e7a-8744-e8047b2e799c` | `047350f2-d3e7-4987-afa1-24946a6d831e` / `9cfaa9f0-fb39-4892-8b6d-ab27f9c1afab` |
| S14 | 讲座与公开活动 | `febf9491-4f03-4731-b4ab-035ccf0f2176` / `2fcaa6b9-bc5e-457d-a1ae-adfd4308ad5a` | `ed26e2c9-114a-4e9d-be97-0c01bcaa544d` / `6535b0b0-4a14-426b-9253-ce4552907699` |
| S15 | 礼仪接待 | `a5d98ef0-c07c-4b76-b15b-fed49ebc3e8a` / `aa8bf589-dd9c-4c92-ab51-29f14346da28` | `8e2746a4-4d5f-4028-94d3-22853fcfbed4` / `03d1b1de-7f6b-4b38-afb2-976d31ade39d` |
| S16 | 主持与演出 | `ed1ea7b0-6a21-4b6e-a287-da5bd81324bc` / `3b4c210a-ba5b-435f-9e84-0821893f2ec2` | `d9968643-0a7f-4f25-9514-09c175ced76b` / `13bad006-06a9-4b62-b36d-297e95aadeed` |
| S17 | 摄影摄像 | `828f75fd-729f-410e-8a05-08f615218538` / `38e72767-2cff-4743-abe8-04493d890766` | `69f40194-0a72-4759-8eed-faaed1ee1b1c` / `9e54c5a5-d145-492b-95ff-cfb7ce0c47c6` |
| S18 | 花艺与庆典布置 | `f43e01f0-580a-4a13-9537-d37cce9124be` / `52b7fed4-f433-42ac-9e16-3e2716126ad6` | `28500662-66d5-4f05-a439-09512d8131a7` / `5c185dd5-bd20-49ab-b8c4-ab4a533d30c3` |
| I01 | 出租出售供给 | `63c7a48e-b346-460e-83c4-88092b4cc99e` | `347ca225-2c92-411b-a410-ea181d61cc8d` |
| I02 | 求租求购需求 | `9b69c37e-2f53-4a59-97a2-b3c084bbab8e` | `7864e85a-0dfc-4143-bfdf-278c37eff569` |
| I03 | 用工招聘 | `f015965d-f2cf-4c59-b4b3-deb015f84d4a` | `5cd91693-2e72-4bd1-bf5b-89ec14432076` |
| I04 | 个人求职 | `d4e10fa6-3bd7-4944-b3fd-19c0257fc827` | `c1c09dc3-eed7-4244-855c-5fc541d15180` |
| I05 | 闲置转让 | `8c21691a-f81e-46be-a2ed-c15b6ae4dc94` | `6308e8f7-0301-46b8-893c-4d5b9777d1ef` |
| I06 | 回收信息 | `9304bd26-1204-4839-a2ce-f2456d78ed77` | `2f1f870a-9af0-4911-ac01-1cfa8940a783` |

报告保存在 `C:\Users\Administrator\AppData\Local\Temp\eshop-wk18-acceptance\results`。既有交易两组分别见 `wk21-previous-41017.trx` 和 `wk21-previous-retry-92063.trx`，各通过 21 项。种子 92063 首次复测中隔离数据库断开，旧实例重启无法读取检查点，旧报告 `wk21-previous-92063.trx` 保留，完整复跑使用新建隔离数据库。S11–S18 见 `wk21-final-41017.trx` 和 `wk21-final-92063.trx`，信息类见 `wk21-info-41017.trx` 和 `wk21-info-92063.trx`。

- [S11–S12 引荐验收](WK-20261203-21-referral-verification.md)
- [S13–S18 活动与礼艺验收](WK-20261203-21-event-and-occasion-verification.md)
- [G01–G07、D01–D04、I01–I06 初次随机验收](WK-20261203-15-random-commerce-acceptance.md)
- [S01 跑腿](WK-20261203-16-courier-random-acceptance.md) · [S02 保洁](WK-20261203-17-cleaning-random-acceptance.md) · [S02–S04 退款与履约](WK-20261203-18-split-refunds-moving-verification.md) · [S05–S07](WK-20261203-19-crew-verification.md) · [S08–S10](WK-20261203-20-document-service-verification.md)

正式入口保持关闭。网页和移动端仍缺引荐、报名及礼艺等专项操作入口，正式支付渠道和摄影文件交接尚待走单。

复跑的隔离实例已核对临时测试库为零并停止。原实例保持停止，保留中断报告和启动错误日志。
