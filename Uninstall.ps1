$ErrorActionPreference = 'Stop'
$root = Join-Path $env:LOCALAPPDATA 'HappDirect'
$key = 'HKCU:\Software\Google\Chrome\NativeMessagingHosts\local.happ_direct'
if ((Test-Path $key) -and (Get-Item $key).GetValue('') -eq "$root\host.json") {
    Remove-Item -LiteralPath $key
}
foreach ($name in 'host.json','target.json','HappDirect.exe','extension\16.png','extension\32.png','extension\48.png','extension\128.png','extension\manifest.json','extension\worker.js') {
    $file = Join-Path $root $name
    if (Test-Path -LiteralPath $file -PathType Leaf) { Remove-Item -LiteralPath $file }
}
foreach ($dir in "$root\extension",$root) {
    if ((Test-Path -LiteralPath $dir) -and !(Get-ChildItem -LiteralPath $dir -Force)) { Remove-Item -LiteralPath $dir }
}
