param([string]$ProfileName)
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:LOCALAPPDATA 'HappDirect'
$key = 'HKCU:\Software\Google\Chrome\NativeMessagingHosts\local.happ_direct'
$manifest = Join-Path $root 'host.json'
if ((Test-Path $key) -and (Get-Item $key).GetValue('') -ne $manifest) {
    throw 'Another host already uses local.happ_direct.'
}
$routing = Get-Content -Raw -Encoding UTF8 -LiteralPath "$env:LOCALAPPDATA\Happ\routing.json" | ConvertFrom-Json
if ($routing.version -ne 2) { throw 'Unsupported Happ routing file. Expected version 2.' }
$selected = @($routing.subConfigs | Where-Object {
    $_.enabled -and $_.selectedProfile -and (!$ProfileName -or $_.selectedProfile -ceq $ProfileName)
})
if ($selected.Count -ne 1) {
    throw 'Select one enabled routing profile in Happ or use -ProfileName with a unique enabled profile name.'
}
$ProfileName = $selected[0].selectedProfile
$target = @($routing.routings | Where-Object { $_.name -ceq $ProfileName -and $_.subscriptionId -eq $selected[0].subscriptionId })
if ($target.Count -ne 1) {
    throw "Select one enabled Happ profile named '$ProfileName' before installing."
}
New-Item -ItemType Directory -Force -Path $root | Out-Null
$exe = Join-Path $root 'HappDirect.exe'
$compiler = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $compiler /nologo /codepage:65001 /platform:x64 /optimize+ /r:System.Management.dll /r:System.Web.Extensions.dll "/out:$exe" "$PSScriptRoot\native\Host.cs" "$PSScriptRoot\native\Happ.cs"
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
$utf8 = New-Object Text.UTF8Encoding($false)
$binding = @{name=$target[0].name;subscriptionId=$target[0].subscriptionId}
[IO.File]::WriteAllText("$root\target.json", ($binding | ConvertTo-Json), $utf8)
$native = @{
    name='local.happ_direct'
    description='Happ Direct'
    type='stdio'
    path=$exe
    allowed_origins=@('chrome-extension://nddcahopgalmgomplbdlommpjfolhfno/')
}
[IO.File]::WriteAllText($manifest, ($native | ConvertTo-Json), $utf8)
New-Item -Path "$root\extension" -ItemType Directory -Force | Out-Null
Copy-Item -Path "$PSScriptRoot\extension\*" -Destination "$root\extension" -Force
if (!(Test-Path $key)) { New-Item -Path $key -Force | Out-Null }
Set-Item -Path $key -Value $manifest
if ((Get-Item $key).GetValue('') -ne $manifest) { throw 'Registration failed' }
Write-Host "Chrome > chrome://extensions > Load unpacked > $root\extension"
