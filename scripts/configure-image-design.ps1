param([switch]$UseExistingQwenKey, [switch]$Status, [string]$WorkspaceEndpoint='https://maas.qianwenaiapi.com')
$ErrorActionPreference='Stop'
$secretPath=Join-Path $env:APPDATA 'Microsoft/UserSecrets/eshop-platform-ai-local/secrets.json'
$settings=@{}
if(Test-Path -LiteralPath $secretPath){
    $existing=Get-Content -LiteralPath $secretPath -Raw | ConvertFrom-Json
    foreach($property in $existing.PSObject.Properties){$settings[$property.Name]=$property.Value}
}
if($Status){
    [pscustomobject]@{Enabled=$settings['AiDesign:Enabled'];KeyConfigured=(-not [string]::IsNullOrWhiteSpace($settings['AiDesign:ApiKey']));Model=$settings['AiDesign:Model'];Endpoint=$settings['AiDesign:Endpoint'];PriceVersion=$settings['AiDesign:PriceVersion']}
    return
}
if($UseExistingQwenKey){
    $key=$settings['AiGuidance:Qwen:ApiKey']
    if([string]::IsNullOrWhiteSpace($key)){throw '本机未配置千问Key，请不带此参数运行并安全输入。'}
}else{
    $secureKey=Read-Host '请输入对应千问平台的 API Key（不回显）' -AsSecureString
    $key=[System.Net.NetworkCredential]::new('', $secureKey).Password
    if([string]::IsNullOrWhiteSpace($key)){throw 'API Key不能为空。'}
}
$settings['AiDesign:ApiKey']=$key
$settings['AiDesign:Enabled']='true'
if([string]::IsNullOrWhiteSpace($WorkspaceEndpoint)){throw '请从百炼控制台复制北京地域工作空间调用地址，并用 -WorkspaceEndpoint 传入。'}
$endpoint=[Uri]($WorkspaceEndpoint.TrimEnd('/')+'/compatible-mode/v1/images/generations')
if($endpoint.Scheme -ne 'https' -or $endpoint.Port -ne 443 -or ($endpoint.Host -ne 'maas.qianwenaiapi.com' -and $endpoint.Host -notmatch '^[a-zA-Z0-9-]+\.cn-beijing\.maas\.aliyuncs\.com$') -or $endpoint.Query -or $endpoint.Fragment -or $endpoint.UserInfo){throw '请使用千问AI平台或北京百炼工作空间的官方HTTPS根地址。'}
$settings['AiDesign:Endpoint']=$endpoint.AbsoluteUri
$settings['AiDesign:Model']='qwen-image-3.0'
$settings['AiDesign:PriceVersion']='qwen-image-standard-2026-11-27'
$settings['AiDesign:PricePerImage']='0.18'
$settings['AiDesign:PricePerInputImage']='0.02'
$settings['AiDesign:DailyBudgetPerShop']='1'
[void][IO.Directory]::CreateDirectory((Split-Path $secretPath))
$settings | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $secretPath -Encoding utf8
Write-Output '已写入本机 PlatformAdmin User Secrets。Key未输出、未写入仓库。重启平台后台服务后生效。'
