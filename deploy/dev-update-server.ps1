function Get-UpdateServerSettings {
    param([string]$Platform, [int]$Port, [string]$Root)
    $repo = Split-Path -Parent $PSScriptRoot
    $tls = Join-Path $repo "artifacts\selfupdate-$Platform-https"
    $null = [IO.Directory]::CreateDirectory($tls)
    $certificatePath = Join-Path $tls 'localhost.pem'
    $keyPath = Join-Path $tls 'localhost-key.pem'
    $pin = $null
    $thumbprint = ''
    if ($Platform -eq 'android') {
        $lock = [IO.File]::Open((Join-Path $tls '.cert.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
        try {
            if ([IO.File]::Exists($certificatePath) -and [IO.File]::Exists($keyPath)) {
                $cert = [Security.Cryptography.X509Certificates.X509Certificate2]::CreateFromPemFile($certificatePath, $keyPath)
                try {
                    if ($cert.NotAfter -gt [DateTime]::Now) {
                        $pin = $cert.GetCertHashString([Security.Cryptography.HashAlgorithmName]::SHA256)
                    }
                } finally { $cert.Dispose() }
                if (!$pin) { Write-Warning 'Android 测试证书已过期。已有验收包需用新指纹重建并重新安装。' }
            }
            if (!$pin) {
                $rsa = [Security.Cryptography.RSA]::Create(2048)
                try {
                    $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=localhost', $rsa,
                        [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
                    $san = [Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
                    $san.AddDnsName('localhost')
                    $request.CertificateExtensions.Add($san.Build())
                    $cert = $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-5), [DateTimeOffset]::UtcNow.AddDays(14))
                    try {
                        [IO.File]::WriteAllText($keyPath, $rsa.ExportPkcs8PrivateKeyPem())
                        [IO.File]::WriteAllText($certificatePath, $cert.ExportCertificatePem())
                        $pin = $cert.GetCertHashString([Security.Cryptography.HashAlgorithmName]::SHA256)
                    } finally { $cert.Dispose() }
                } finally { $rsa.Dispose() }
            }
        } finally { $lock.Dispose() }
    } else {
        $now = Get-Date
        $cert = Get-ChildItem Cert:\CurrentUser\My | Where-Object {
            $_.Subject -eq 'CN=localhost' -and $_.NotBefore -le $now -and $_.NotAfter -gt $now -and
            $_.HasPrivateKey -and (Test-Path -LiteralPath "Cert:\CurrentUser\Root\$($_.Thumbprint)") -and
            ($_.Extensions | Where-Object { $_.Oid.Value -eq '1.3.6.1.4.1.311.84.1.1' })
        } | Sort-Object NotBefore -Descending | Where-Object {
            try {
                $key = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($_)
                if (!$key) { return $false }
                $key.Dispose()
                return $true
            } catch { return $false }
        } | Select-Object -First 1
        if (!$cert) { throw '请先运行 dotnet dev-certs https --trust 并确认 Windows 提示。' }
        $thumbprint = $cert.Thumbprint
    }
    $identity = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
        [Text.Encoding]::UTF8.GetBytes("$Platform|$Root|$pin")))
    # File-based apps share an SDK cache by source path. Use a different source path
    # per channel and revision so Windows can run both without a DLL lock.
    $source = Join-Path $PSScriptRoot 'dev-update-server.cs'
    $sourceHash = (Get-FileHash -LiteralPath $source).Hash.Substring(0, 16)
    $serverPath = Join-Path $tls "server-$sourceHash.cs"
    [IO.File]::Copy($source, $serverPath, $true)
    @{
        Base = "https://localhost:$Port/"
        Pin = $pin
        Certificate = $certificatePath
        Identity = $identity
        Log = Join-Path $tls 'server.log'
        ErrorLog = Join-Path $tls 'server-error.log'
        Arguments = @('run', '--file', $serverPath,
            '--', $Root, $Platform, "$Port", $identity, $certificatePath, $keyPath, $thumbprint)
    }
}

function Test-UpdateServer($Settings) {
    try {
        $curlArguments = @('--silent', '--fail', '--noproxy', '*', '--max-time', '2')
        if ($Settings.Pin) { $curlArguments += @('--cacert', $Settings.Certificate) }
        $response = & curl.exe @curlArguments "$($Settings.Base)health"
        return $LASTEXITCODE -eq 0 -and $response -ceq $Settings.Identity
    } catch { return $false }
}

function Start-UpdateServer($Settings, [int]$Port) {
    if (Test-UpdateServer $Settings) { return }
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, $Port)
    try { $listener.Start() }
    catch { throw "端口 $Port 已被占用，且服务身份或 TLS 验证失败。请检查占用进程。" }
    finally { $listener.Stop() }

    $arguments = ($Settings.Arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
    $start = @{
        FilePath = (Get-Command dotnet.exe).Source
        ArgumentList = $arguments
        WorkingDirectory = Split-Path -Parent $PSScriptRoot
        WindowStyle = 'Hidden'
        PassThru = $true
        RedirectStandardOutput = $Settings.Log
        RedirectStandardError = $Settings.ErrorLog
    }
    $process = Start-Process @start
    $timeout = [DateTime]::UtcNow.AddSeconds(60)
    do {
        if (Test-UpdateServer $Settings) { return }
        if ($process.HasExited) { break }
        Start-Sleep -Milliseconds 300
    } while ([DateTime]::UtcNow -lt $timeout)
    throw "HTTPS 服务启动失败。请检查 $($Settings.Log) 和 $($Settings.ErrorLog)。"
}
