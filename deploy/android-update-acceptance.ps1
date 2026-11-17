# Run in PowerShell 7. The server listens on Windows loopback and is exposed to the phone over ADB.
[CmdletBinding()]
param(
    [ValidateRange(1024,65535)][int]$Port = 18443,
    [string]$Adb = 'C:\Program Files (x86)\Android\android-sdk\platform-tools\adb.exe'
)
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -lt 7) { throw '请使用 PowerShell 7（pwsh）。' }
$repo = Split-Path -Parent $PSScriptRoot
$root = Join-Path $repo 'dist\selfupdate-android-test'
$tls = Join-Path $repo 'artifacts\selfupdate-android-https'
$null = [IO.Directory]::CreateDirectory($root)
$null = [IO.Directory]::CreateDirectory($tls)
$certPath = Join-Path $tls 'localhost.pem'
$keyPath = Join-Path $tls 'localhost-key.pem'

if (![IO.File]::Exists($certPath) -or ![IO.File]::Exists($keyPath)) {
    $rsa = [Security.Cryptography.RSA]::Create(2048)
    try {
        $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=localhost', $rsa,
            [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
        $san = [Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
        $san.AddDnsName('localhost')
        $request.CertificateExtensions.Add($san.Build())
        $cert = $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-5), [DateTimeOffset]::UtcNow.AddDays(14))
        try {
            [IO.File]::WriteAllText($certPath, $cert.ExportCertificatePem())
            [IO.File]::WriteAllText($keyPath, $rsa.ExportPkcs8PrivateKeyPem())
        } finally { $cert.Dispose() }
    } finally { $rsa.Dispose() }
}
$cert = [Security.Cryptography.X509Certificates.X509Certificate2]::CreateFromPemFile($certPath, $keyPath)
try {
    if ($cert.NotAfter -le [DateTime]::Now) { throw '本地 HTTPS 证书已过期，请移走这对 PEM 文件并重新运行。已有验收包需要用新指纹重建。' }
    $pin = $cert.GetCertHashString([Security.Cryptography.HashAlgorithmName]::SHA256)
} finally { $cert.Dispose() }

& $Adb reverse "tcp:$Port" "tcp:$Port"
if ($LASTEXITCODE -ne 0) { throw 'ADB 转发失败，请检查 USB 调试连接。' }
Write-Host "测试地址 https://localhost:$Port/"
Write-Host "签名构建参数 -AndroidTestCertificateSha256 $pin"
try {
    $server = @'
#:sdk Microsoft.NET.Sdk.Web
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

var root = Path.GetFullPath(args[0]);
using var pem = X509Certificate2.CreateFromPemFile(args[1], args[2]);
using var certificate = X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pfx), null);
var port = int.Parse(args[3]);
var builder = WebApplication.CreateBuilder(Array.Empty<string>());
builder.WebHost.ConfigureKestrel(server =>
    server.Listen(IPAddress.Loopback, port, listener => listener.UseHttps(certificate)));
var app = builder.Build();
app.MapGet("/health", () => Results.Text("android-update-acceptance"));
app.MapGet("/{name}", (string name, HttpContext context) =>
{
    if (name != "version-android.json" && !Regex.IsMatch(name, @"\Aclientapp-\d+\.\d+\.\d+\.apk\z"))
        return Results.NotFound();

    var path = Path.Combine(root, name);
    if (!File.Exists(path)) return Results.NotFound();
    context.Response.Headers.CacheControl = "no-store";
    return Results.File(path, name.EndsWith(".apk") ? "application/vnd.android.package-archive" : "application/json",
        enableRangeProcessing: true);
});
app.Run();
'@
    $serverPath = Join-Path $tls 'UpdateAcceptanceServer.cs'
    [IO.File]::WriteAllText($serverPath, $server)
    & dotnet run --file $serverPath -- $root $certPath $keyPath $Port
    if ($LASTEXITCODE -ne 0) { throw "HTTPS 测试服务退出，代码 $LASTEXITCODE。" }
} finally {
    & $Adb reverse --remove "tcp:$Port"
}
