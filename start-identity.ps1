$env:ConnectionStrings__identitydb = "Host=localhost;Port=17282;Database=identitydb;Username=postgres;Password=mPnZ!0{k5SKQpGn21exXVX"
$env:Identity__Url = "https://localhost:5243"
$env:ASPNETCORE_ENVIRONMENT = "Development"
# 开发便利显式开关（WK-20261208-06）：本脚本为开发入口，显式开启。
$env:ESHOP_ENABLE_DEV_ENDPOINTS = "true"
Start-Process -FilePath "D:\netmaui\eShop\artifacts\bin\Identity.API\debug\Identity.API.exe" -ArgumentList "--urls","https://localhost:5243" -WorkingDirectory "D:\netmaui\eShop\src\Identity.API"
