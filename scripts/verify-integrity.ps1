#Requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateNotNullOrEmpty()]
    [string]$Path,

    [switch]$Fix
)

$ErrorActionPreference = 'Stop'
$icacls = Join-Path $env:SystemRoot 'System32\icacls.exe'
# Windows can localize mandatory label names. Keep this script ASCII for Windows PowerShell.
$levelWords = '(?:\s|\u5b8c\u6574\u6027|\u7ea7\u522b|\u7d1a\u5225)*'
$chineseLowLabel = '\u4f4e' + $levelWords + '(?:\u5f3a\u5236|\u5f37\u5236)' + $levelWords
$lowLabel = '(?:Low Mandatory Level|\bS-1-16-4096\b|' + $chineseLowLabel + ')(?=\s*:)'

function Get-IntegrityReport([System.IO.FileSystemInfo]$Root) {
    $pending = New-Object 'System.Collections.Generic.Stack[System.IO.FileSystemInfo]'
    $low = New-Object 'System.Collections.Generic.List[string]'
    $checked = 0
    $pending.Push($Root)
    while ($pending.Count -gt 0) {
        $item = $pending.Pop()
        if ($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) {
            throw "Cannot check a reparse point safely: $($item.FullName)"
        }

        $lines = @(& $icacls $item.FullName)
        if ($LASTEXITCODE -ne 0 -or $lines.Count -eq 0) {
            throw "icacls could not read: $($item.FullName)"
        }

        # Ignore a label-like string in the file name at the start of the first line.
        $lines[0] = $lines[0] -replace ('^' + [regex]::Escape($item.FullName) + '\s+'), ''
        if ($lines -match $lowLabel) {
            $low.Add($item.FullName)
        }
        $checked++

        if ($item.PSIsContainer) {
            foreach ($child in Get-ChildItem -LiteralPath $item.FullName -Force) {
                $pending.Push($child)
            }
        }
    }

    [pscustomobject]@{ Checked = $checked; Low = $low }
}

try {
    $item = Get-Item -LiteralPath $Path -Force
    if ($item -isnot [System.IO.FileSystemInfo] -or (!$item.PSIsContainer -and $item.Extension -ine '.exe')) {
        throw 'Path must be an existing directory or .exe file.'
    }
    $before = Get-IntegrityReport $item
    foreach ($entry in $before.Low) {
        Write-Output "Low: $entry"
    }

    $after = $before
    $fixed = 0
    $fixExit = 0
    if ($Fix -and $before.Low.Count -gt 0) {
        & $icacls $item.FullName /setintegritylevel Medium /T | Out-Host
        $fixExit = $LASTEXITCODE
        $after = Get-IntegrityReport $item
        foreach ($entry in $before.Low) {
            if ($entry -notin $after.Low) { $fixed++ }
        }
        foreach ($entry in $after.Low) {
            Write-Output "Remaining Low: $entry"
        }
    }

    $passed = $fixExit -eq 0 -and $after.Low.Count -eq 0
    $result = if ($passed) { 'PASS' } else { 'FAIL' }
    Write-Output "Checked=$($after.Checked) Low=$($before.Low.Count) Fixed=$fixed RemainingLow=$($after.Low.Count) Result=$result"
    if (!$passed) { exit 1 }
    exit 0
}
catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    Write-Output 'Result=ERROR'
    exit 2
}
