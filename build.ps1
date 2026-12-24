# Compila TaskBar Monitor con el compilador de C# que trae Windows (.NET Framework 4.x). No necesita Visual Studio.
# Uso:  .\build.ps1            → dist\TaskbarMonitor.exe
#       .\build.ps1 -Dev       → cierra la original y abre la versión de desarrollo, con sus propios ajustes
#       .\build.ps1 -Original  → cierra la de desarrollo y vuelve a abrir la instalada
#       .\build.ps1 -Test      → compila y corre las pruebas de tests\ (no abre la app ni toca sus ajustes)
#       .\build.ps1 -Screenshots → rehace docs\screenshots con datos inventados
# Si hay un google-oauth.json en esta carpeta, queda incrustado en el .exe (no se sube al repositorio).
param([switch]$Dev, [switch]$Original, [switch]$Test, [switch]$Screenshots)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw 'No encontré csc.exe de .NET Framework 4.x' }

# Cierra una versión: primero se lo pide (así devuelve las ventanas a su lugar) y, si no responde, la termina.
function Close-App([string]$name) {
    $running = @(Get-Process $name -ErrorAction SilentlyContinue)
    if (-not $running) { return }
    if ($running[0].Path) { & $running[0].Path --exit }
    $running | Wait-Process -Timeout 5 -ErrorAction SilentlyContinue
    $running | Where-Object { -not $_.HasExited } | Stop-Process -Force
}

if ($Original) {
    $installed = Join-Path $env:LOCALAPPDATA 'Programs\TaskbarMonitor\TaskbarMonitor.exe'
    if (-not (Test-Path $installed)) { throw 'La original no está instalada: bájala de https://github.com/NEObmonge/taskbar-monitor/releases/latest' }
    Close-App 'TaskbarMonitorDev'
    Start-Process $installed
    return
}

$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
$exe = Join-Path $dist $(if ($Dev) { 'TaskbarMonitorDev.exe' } else { 'TaskbarMonitor.exe' })
$extra = @()
if ($Dev) { $extra += '/define:DEV' }
$oauth = Join-Path $root 'google-oauth.json'
if (Test-Path $oauth) { $extra += "/resource:$oauth,google-oauth.json"; Write-Host 'Incluye el cliente de Google' }
else { Write-Warning 'Sin google-oauth.json: esta compilación no podrá iniciar sesión de Google' }
$refs = @('System.Web.Extensions.dll', 'System.Security.dll', 'UIAutomationClient.dll', 'UIAutomationTypes.dll', 'WindowsBase.dll') | ForEach-Object { "/r:$_" }
$refs += "/lib:$(Join-Path (Split-Path $csc) 'WPF')"
$code = Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object FullName

if ($Test) {
    $tests = Join-Path $dist 'Tests.exe'
    & $csc /nologo /target:exe /codepage:65001 /main:Tests "/out:$tests" @refs $code (Join-Path $root 'tests\Tests.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Las pruebas no compilan' }
    & $tests
    if ($LASTEXITCODE -ne 0) { throw 'Hay pruebas que fallan' }
    if (-not $Dev) { return }
}

if ($Screenshots) {
    $shots = Join-Path $dist 'Screenshots.exe'
    & $csc /nologo /target:exe /codepage:65001 /main:Screenshots "/out:$shots" @refs $code (Join-Path $root 'tools\screenshots.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Las capturas no compilan' }
    & $shots (Join-Path $root 'docs\screenshots')
    return
}

if ($Dev) { Close-App 'TaskbarMonitorDev' } # libera el archivo
& $csc /nologo /target:winexe /codepage:65001 /optimize /warnaserror+ "/win32icon:$(Join-Path $root 'app.ico')" "/out:$exe" @refs @extra $code
if ($LASTEXITCODE -ne 0) { throw 'La compilación falló' }
Write-Host "Compilado: $exe"

if ($Dev) {
    Close-App 'TaskbarMonitor'
    Start-Process $exe
    Write-Host 'Abierta la versión de desarrollo. Para volver a la original: .\build.ps1 -Original'
}
