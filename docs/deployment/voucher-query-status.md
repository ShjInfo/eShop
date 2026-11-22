# 会计凭证查询区提示收纳

2026-11-22，在主仓库 `D:\netmaui\eShop` 修改，随[会计凭证主页布局](voucher-home-layout.md)一起提交。本文件记录状态与帮助收纳阶段；当前界面和运行版本以主页布局验收记录为准。

查询按钮下方移除维护状态帮助块和借贷常识帮助块。维护、权限、版本或闭账造成的写入限制合并到筛选条件上方已有的角色状态行，使用12号字，不带问号按钮。借贷常识继续收录在“会计凭证怎么用 → 借方和贷方”帮助正文中，不改其他财务页面的帮助布局。

Windows Debug构建零警告、零错误。用shjinfo及原本机后端打开凭证查询页，确认状态行显示“维护期间可以查询，写入暂时停用”，查询／刷新后直接衔接期间状态及凭证列表，没有两个帮助块。打开页面帮助，再进入“借方和贷方”，原说明仍可查阅。关闭帮助后停在查询页。

运行程序位于 `artifacts/windows-voucher-status/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe`。新版已打开，无需再次重启；旧验收窗口仍可能存在，以当前前台新版为准。本次仅只读浏览，没有提交更正、启用或调用AI，未改后端。地图、品牌等已有修改保留，华为云443继续搁置。

证据：[查询页](evidence/voucher-query-status/01-query-with-status.png)、[帮助正文](evidence/voucher-query-status/02-debit-credit-help.png)、[构建日志](evidence/voucher-query-status/windows-build.txt)、[实际运行路径](evidence/voucher-query-status/running-client.json)。
