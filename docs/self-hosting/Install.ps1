[CmdletBinding()]
param([string]$DataRoot,[string]$ConfigurationFile)
$ErrorActionPreference='Stop'
[Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
Set-Location -LiteralPath $PSScriptRoot
if(-not $ConfigurationFile){
    Add-Type -AssemblyName System.Windows.Forms
    $picker=New-Object System.Windows.Forms.OpenFileDialog
    $picker.Title='Select the configuration file received for this shop'
    $picker.Filter='Shop configuration (*.json)|*.json'
    if($picker.ShowDialog() -ne [Windows.Forms.DialogResult]::OK){return}
    $ConfigurationFile=$picker.FileName
}
$ConfigurationFile=[IO.Path]::GetFullPath($ConfigurationFile)
$m=Get-Content -LiteralPath $ConfigurationFile -Raw -Encoding UTF8 | ConvertFrom-Json
$common=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'package.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if($m.PackageId -ne $common.Id -or $m.PackageVersion -ne $common.Version){throw 'Configuration does not match this common installer version.'}
if(-not $DataRoot){$DataRoot=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) ('eShop/shops/'+$m.ShopInstanceKey)}
$DataRoot=[IO.Path]::GetFullPath($DataRoot)
$baseUrl=$m.PlatformUrl.TrimEnd('/')+'/api/self-hosting/'+$m.ShopId+'/'+$m.Generation
$headers=@{'X-Shop-Agent-Key'=$m.AgentKey}
function Report([string]$Stage) {
    Invoke-RestMethod -Uri ($baseUrl+'/report') -Method Post -Headers $headers -ContentType 'application/json' -Body (@{Stage=$Stage}|ConvertTo-Json) | Out-Null
}
try {
    if(-not [Environment]::Is64BitOperatingSystem){throw 'Windows x64 is required.'}
    $hashes=Get-Content -LiteralPath 'integrity.json' -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach($entry in $hashes.PSObject.Properties) {
        $full=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot $entry.Name))
        if(-not $full.StartsWith($PSScriptRoot+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Invalid package path.'}
        if((Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash -ne $entry.Value){throw 'Package integrity check failed. Download again.'}
    }
    $vc=Get-ItemProperty 'HKLM:/SOFTWARE/Microsoft/VisualStudio/14.0/VC/Runtimes/x64' -ErrorAction SilentlyContinue
    if(-not $vc -or $vc.Installed -ne 1 -or [int]$vc.Major -lt 14 -or ([int]$vc.Major -eq 14 -and [int]$vc.Minor -lt 44)){
        $redist=Join-Path $PSScriptRoot 'postgres/vc_redist.x64.exe'
        $signature=Get-AuthenticodeSignature -LiteralPath $redist
        if($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'CN=Microsoft Corporation,'){throw 'Microsoft runtime signature is invalid.'}
        $setup=Start-Process -FilePath $redist -ArgumentList '/install','/quiet','/norestart' -Verb RunAs -WindowStyle Hidden -PassThru -Wait
        if($setup.ExitCode -notin @(0,3010,1638)){throw 'Microsoft runtime installation failed.'}
    }
    if(([Uri]$m.PlatformUrl).IsLoopback){Write-Warning 'This package uses localhost and is for testing on the platform computer only.'}
    Report 'Installing'
    New-Item -ItemType Directory -Path $DataRoot -Force | Out-Null
    $account=[Security.Principal.WindowsIdentity]::GetCurrent().Name
    & icacls.exe $DataRoot /inheritance:r /grant:r ($account+':(OI)(CI)F') '*S-1-5-18:(OI)(CI)F' | Out-Null
    if($LASTEXITCODE -ne 0){throw 'Cannot protect shop data and credentials.'}
    $installArgs=@('--install',$ConfigurationFile,$DataRoot)
    & (Join-Path $PSScriptRoot 'agent/ShopHost.Agent.exe') @installArgs
    if($LASTEXITCODE -ne 0){throw 'Initialization or upgrade failed; existing data has been preserved. See the error above.'}
    $localPath=Join-Path $DataRoot 'local.json'
    $local=Get-Content -LiteralPath $localPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $taskName='eShop-Shop-'+$m.ShopId
    $exe=Join-Path (Split-Path $local.RuntimeDirectory -Parent) 'agent/ShopHost.Agent.exe'
    $action=New-ScheduledTaskAction -Execute $exe -Argument ('"'+$localPath+'"') -WorkingDirectory $DataRoot
    $trigger=New-ScheduledTaskTrigger -AtLogOn -User $account
    $settings=New-ScheduledTaskSettingsSet -RestartCount 100 -RestartInterval (New-TimeSpan -Minutes 1) -ExecutionTimeLimit ([TimeSpan]::Zero)
    $principal=New-ScheduledTaskPrincipal -UserId $account -LogonType Interactive -RunLevel Limited
    Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Settings $settings -Principal $principal -Force | Out-Null
    Start-ScheduledTask -TaskName $taskName
    Write-Host 'Installation complete. PostgreSQL data is stored separately from this package. Refresh My applications to view verified deployment status.'
} catch {
    try {Report 'Failed'}catch{}
    Add-Content -LiteralPath (Join-Path $PSScriptRoot 'install-error.log') -Value ((Get-Date -Format o)+' '+$_.Exception.Message) -Encoding UTF8
    throw
}
