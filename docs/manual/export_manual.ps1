param([ValidatePattern('^v\d+\.\d+$')][string]$Version='v1.18',[ValidateSet('Direct','Word')][string]$Engine='Direct',[string]$PythonExecutable='python')
$ErrorActionPreference='Stop'
if($Engine -eq 'Direct'){
    & $PythonExecutable (Join-Path $PSScriptRoot 'build_manual_pdf.py') --version $Version
    if($LASTEXITCODE -ne 0){throw 'PDF生成失败，请检查Python依赖及正文版本。'}
    return
}
$docPath=Join-Path $PSScriptRoot "街商汇-系统用户操作手册-$Version.docx"
$pdfPath=Join-Path $PSScriptRoot "街商汇-系统用户操作手册-$Version.pdf"
if(-not(Test-Path -LiteralPath $docPath)){throw '请先运行 build_manual.py 生成对应版本的 Word 文档。'}
$exportDirectory=Join-Path $PSScriptRoot '.export'
[void][IO.Directory]::CreateDirectory($exportDirectory)
$temporaryPdf=Join-Path $exportDirectory (([guid]::NewGuid().ToString('N'))+'.pdf')
$temporaryDocx=[IO.Path]::ChangeExtension($temporaryPdf,'.docx')
try {
    Copy-Item -LiteralPath $docPath -Destination $temporaryDocx
    # Native Variants avoid PowerShell's by-ref COM argument wrappers.
    & "$env:SystemRoot/System32/cscript.exe" //nologo (Join-Path $PSScriptRoot 'export_manual.vbs') $temporaryDocx $temporaryPdf
    if($LASTEXITCODE -ne 0){throw 'Word导出失败，请保留源文档并检查输出日志。'}
    Copy-Item -LiteralPath $temporaryPdf -Destination $pdfPath -Force
    Copy-Item -LiteralPath $temporaryDocx -Destination $docPath -Force
    Write-Output $pdfPath
} finally {
    if(Test-Path -LiteralPath $temporaryPdf){Remove-Item -LiteralPath $temporaryPdf}
    if(Test-Path -LiteralPath $temporaryDocx){Remove-Item -LiteralPath $temporaryDocx}
}
