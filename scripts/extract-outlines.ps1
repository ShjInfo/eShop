# Extract glyph outlines from the installed Microsoft YaHei font.
# Outputs JSON command lists used by scripts/make-vector-logo.py.
Add-Type -AssemblyName System.Drawing

$outDir = Join-Path $PSScriptRoot '..\docs\brand'
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

function Export-Outline {
    param(
        [string]$Text,
        [System.Drawing.FontStyle]$Style,
        [string]$FileName
    )

    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $family = New-Object System.Drawing.FontFamily('Microsoft YaHei')
    $path.AddString($Text, $family, $Style, 1000, (New-Object System.Drawing.PointF(0, 0)), [System.Drawing.StringFormat]::GenericDefault)

    $points = $path.PathPoints
    $types = $path.PathTypes
    $commands = New-Object System.Collections.ArrayList
    $i = 0
    while ($i -lt $points.Count) {
        $type = [int]$types[$i]
        $kind = $type -band 7
        if ($kind -eq 0) {
            [void]$commands.Add(@('M', [double]$points[$i].X, [double]$points[$i].Y))
        }
        elseif ($kind -eq 1) {
            [void]$commands.Add(@('L', [double]$points[$i].X, [double]$points[$i].Y))
        }
        elseif ($kind -eq 3) {
            if ($i + 2 -lt $points.Count) {
                [void]$commands.Add(@(
                    'C',
                    [double]$points[$i].X, [double]$points[$i].Y,
                    [double]$points[$i + 1].X, [double]$points[$i + 1].Y,
                    [double]$points[$i + 2].X, [double]$points[$i + 2].Y
                ))
                $i += 2
            }
        }
        if (($type -band 128) -ne 0) {
            [void]$commands.Add(@('Z'))
        }
        $i++
    }

    $bounds = $path.GetBounds()
    $payload = [ordered]@{
        text     = $Text
        minX     = [double]$bounds.X
        minY     = [double]$bounds.Y
        width    = [double]$bounds.Width
        height   = [double]$bounds.Height
        commands = $commands
    }
    $payload | ConvertTo-Json -Depth 8 -Compress | Set-Content -Encoding UTF8 (Join-Path $outDir $FileName)
    Write-Output "$Text -> $FileName ($($commands.Count) commands)"
}

$cnText = [string]::Concat([char]0x8857, [char]0x5546, [char]0x6C47)
Export-Outline -Text $cnText -Style ([System.Drawing.FontStyle]::Bold) -FileName 'outline-cn.json'
Export-Outline -Text 'JIESHANGHUI  LOCAL MARKET' -Style ([System.Drawing.FontStyle]::Regular) -FileName 'outline-en.json'

$tagline = [string]::Concat(
    [char]0x6377, [char]0x5C1A, [char]0x6167, [char]0x20, [char]0x00B7, [char]0x20,
    [char]0x5FEB, [char]0x6377, [char]0x20, [char]0x65F6, [char]0x5C1A, [char]0x20,
    [char]0x667A, [char]0x6167
)
Export-Outline -Text $tagline -Style ([System.Drawing.FontStyle]::Regular) -FileName 'outline-tagline.json'
