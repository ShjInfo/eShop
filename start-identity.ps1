$env:ConnectionStrings__identitydb = "Host=localhost;Port=17282;Database=identitydb;Username=postgres;Password=mPnZ!0{k5SKQpGn21exXVX"
$env:Identity__Url = "https://localhost:5243"
$env:ASPNETCORE_ENVIRONMENT = "Development"
Start-Process -FilePath "D:\netmaui\eShop\artifacts\bin\Identity.API\debug\Identity.API.exe" -ArgumentList "--urls","https://localhost:5243" -WorkingDirectory "D:\netmaui\eShop\src\Identity.API"
