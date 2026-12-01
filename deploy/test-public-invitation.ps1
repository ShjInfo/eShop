<#
.SYNOPSIS
    校验公网 HTTPS、网关及一张限时名片；不修改 DNS、代理或证书。
.EXAMPLE
    ./deploy/test-public-invitation.ps1 -InvitationId '<有效名片 GUID>'
.EXAMPLE
    ./deploy/test-public-invitation.ps1 -OriginIp '1.94.227.232'
.NOTES
    使用 GET（网关健康接口不接受 HEAD），始终校验 TLS 证书与域名。
    OriginIp 仅固定连接地址，仍保留原域名的 SNI 和证书校验。
    本机 / 云服务器回环通过，不代表其他网络也通过。
#>
[CmdletBinding()]
param(
    [string]$PublicUrl,
    [Guid]$InvitationId = [Guid]::Empty,
    [string]$OriginIp,
    [string]$ProxyUrl,
    [ValidateRange(1, 60)][int]$TimeoutSeconds = 15
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($PublicUrl)) {
    $settings = Get-Content (Join-Path $PSScriptRoot '../src/eShop.AppHost/appsettings.json') -Raw | ConvertFrom-Json
    $PublicUrl = $settings.PlatformGateway.PublicUrl
}
$origin = $null
if (-not [Uri]::TryCreate($PublicUrl, [UriKind]::Absolute, [ref]$origin) -or
    $origin.Scheme -ne 'https' -or $origin.AbsolutePath -ne '/' -or
    $origin.UserInfo -or $origin.Query -or $origin.Fragment) {
    throw 'PublicUrl 必须是无路径的 HTTPS 站点地址。'
}
if ($OriginIp -and $ProxyUrl) { throw '固定源站与代理检查请分开运行，避免混淆网络路径。' }
if ($OriginIp) {
    $address = $null
    if (-not [Net.IPAddress]::TryParse($OriginIp, [ref]$address)) { throw 'OriginIp 必须是 IP 地址。' }
    if ($address.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetworkV6) { $OriginIp = "[$OriginIp]" }
}
if ($ProxyUrl) {
    $proxy = [Uri]$ProxyUrl
    if (-not $proxy.IsAbsoluteUri -or $proxy.Scheme -notin @('http','https','socks5','socks5h') -or
        $proxy.UserInfo -or $proxy.Query -or $proxy.Fragment -or $proxy.AbsolutePath -ne '/') {
        throw 'ProxyUrl 只接受不含凭据、查询参数的代理地址。'
    }
}
$curlCommand = Get-Command curl.exe, curl -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $curlCommand) { throw '需要 curl；未找到可执行文件。' }
$results = [Collections.Generic.List[object]]::new()
$originText = $origin.GetLeftPart([UriPartial]::Authority)
Write-Host "检查站点：$originText（GET；TLS 与域名校验已开启）"
try {
    $addresses = @([Net.Dns]::GetHostAddresses($origin.DnsSafeHost) | ForEach-Object { $_.ToString() })
    Write-Host ('本机 DNS：' + ($addresses -join ', '))
    if ($addresses | Where-Object { $_ -match '^198\.(18|19)\.' }) {
        Write-Warning '检测到 198.18/15 测试地址，可能处于代理 fake-IP 模式；须与独立网络交叉检查。'
    }
} catch { Write-Warning '本机 DNS 查询失败；下面继续记录实际连接结果。' }

function Test-Endpoint([string]$Name, [string]$Path, [int]$ExpectedStatus, [string]$ExpectedText) {
    $bodyPath = [IO.Path]::GetTempFileName()
    $errorPath = [IO.Path]::GetTempFileName()
    try {
        $arguments = @('--silent', '--show-error', '--connect-timeout', "$TimeoutSeconds",
            '--max-time', "$TimeoutSeconds", '--proto', '=https', '--request', 'GET',
            '--output', $bodyPath, '--write-out', '%{http_code}')
        if ($ProxyUrl) { $arguments += @('--noproxy', '', '--proxy', $ProxyUrl) }
        else { $arguments += @('--noproxy', '*') }
        if ($OriginIp) { $arguments += @('--resolve', "$($origin.DnsSafeHost):$($origin.Port):$OriginIp") }
        $status = & $curlCommand.Source @arguments ($originText + $Path) 2> $errorPath
        $exitCode = $LASTEXITCODE
        $body = [IO.File]::ReadAllText($bodyPath)
        $ok = $exitCode -eq 0 -and "$status" -eq "$ExpectedStatus" -and
            (-not $ExpectedText -or $body.Contains($ExpectedText))
        $detail = if ($exitCode -ne 0) {
            switch ($exitCode) {
                35 { 'TLS 握手中断；检查网络路径、SNI 与源站监听。不能据此认定证书过期。' }
                60 { '证书或域名校验失败；检查证书链、有效期和客户端时间。' }
                6 { '域名解析失败。' }
                default { "curl 退出码 $exitCode。" }
            }
        } elseif (-not $ok) { "HTTP $status；预期 $ExpectedStatus 及相应页面内容。" }
        else { "HTTP $status，内容符合预期。" }
        $results.Add([pscustomobject]@{检查=$Name;结果=$(if($ok){'OK'}else{'FAIL'});说明=$detail})
    } finally {
        # Only remove files returned by GetTempFileName for this probe.
        Remove-Item -LiteralPath $bodyPath, $errorPath -ErrorAction SilentlyContinue
    }
}
Test-Endpoint '公网网关' '/gateway/health' 200 'platform-gateway'
Test-Endpoint '失效名片' '/api/public/contact-invites/00000000-0000-0000-0000-000000000001/page' 404 '名片已过期或暂不可用'
if ($InvitationId -ne [Guid]::Empty) {
    Test-Endpoint '有效名片' "/api/public/contact-invites/$($InvitationId.ToString('D'))/page" 200 '邀请你添加为街商汇联系人'
}
$results | Format-Table -AutoSize | Out-String -Width 180 | Write-Host
if (@($results | Where-Object 结果 -eq FAIL).Count) {
    Write-Warning '公网检查未通过。请在独立网络复测；云端回环或去掉 SNI 的诊断不能作为外网分享验收。'
    exit 1
}
Write-Host '本次网络路径的检查通过；浏览器仍需核对倒计时、复制与申请流程。'
