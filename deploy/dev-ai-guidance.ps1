param([ValidateSet('Qwen','DeepSeek')][string]$Provider='Qwen')
$ErrorActionPreference='Stop'
$project=Join-Path (Split-Path $PSScriptRoot -Parent) 'src\PlatformAdmin.API\PlatformAdmin.API.csproj'
$secret=Read-Host "$Provider API Key (local input only; do not send it in chat)" -AsSecureString
$pointer=[Runtime.InteropServices.Marshal]::SecureStringToBSTR($secret)
try {
    $plain=[Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer)
    if([string]::IsNullOrWhiteSpace($plain)){throw 'No API key entered; configuration unchanged.'}
    $values=@{'AiGuidance:Enabled'='true';'AiGuidance:Provider'=$Provider}
    $values["AiGuidance:$($Provider):ApiKey"]=$plain
    $values | ConvertTo-Json -Compress | dotnet user-secrets set --project $project | Out-Null
    if($LASTEXITCODE -ne 0){throw 'Failed to save local configuration.'}
    Write-Host 'Saved to local development settings, outside the repository. Reply in chat when done; the assistant will restart the local backend.'
} finally {
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer)
    $plain=$null;$values=$null;$secret=$null
}
