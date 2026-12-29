# Builds Majlis and takes screenshots of its screens through the app's own --capture mode.
param(
    [string]$OutDir = "$env:TEMP\majlis-shots",
    [string]$DataDir = "$env:TEMP\majlis-test",
    [string[]]$Only = @(),
    [switch]$NoBuild
)
$root = Split-Path $PSScriptRoot -Parent
$proj = Join-Path $root 'src\Majlis\Majlis.csproj'
if (-not $NoBuild) {
    $out = dotnet build $proj -c Debug -nologo -v q 2>&1
    if ($LASTEXITCODE -ne 0) { $out | Select-String 'error' | ForEach-Object { $_.Line }; exit 1 }
}
$exe = Join-Path $root 'src\Majlis\bin\Debug\net10.0-windows\Majlis.exe'
New-Item -ItemType Directory -Force $OutDir | Out-Null
$env:MAJLIS_DATA_DIR = $DataDir

$shots = [ordered]@{
    'all'          = @{ js = '' }
    'steam'        = @{ view = 'steam'; js = 'setTimeout(() => majlisTest.accounts(), 500); true'; wait = 2200 }
    'riot'         = @{ view = 'riot' }
    'epic-empty'   = @{ view = 'epic' }
    'menu'         = @{ view = 'steam'; js = 'setTimeout(() => majlisTest.menu(1), 400); true'; wait = 1500 }
    'settings'     = @{ js = "majlisTest.settings('general')" }
    'settings-launchers' = @{ js = "majlisTest.settings('launchers')" }
    'editor'       = @{ js = 'majlisTest.editor(majlisTest.state().launchers.find(l => l[0].startsWith("c-"))[0])' }
    'search'       = @{ js = "majlisTest.search('star')" }
    'english'      = @{ view = 'steam'; js = "majlisTest.lang('en').then(() => setTimeout(() => majlisTest.accounts(), 300)); true"; wait = 2200 }
    'english-settings' = @{ js = "majlisTest.settings('general'); true" }
    'steam-logos'  = @{ view = 'steam'; js = "majlisTest.logoArt('steam', 5)" }
    'xbox'         = @{ view = 'xbox' }
    'drives'       = @{ view = 'drives' }
    'themes-picker' = @{ js = "majlisTest.settings('display')" }
    'theme-sand'   = @{ view = 'steam'; js = "majlisTest.theme('sand')" }
    'theme-sand-settings' = @{ js = "majlisTest.settings('display')" }
    'theme-night'  = @{ view = 'steam'; js = "majlisTest.theme('night')" }
    'theme-oasis'  = @{ view = 'drives'; js = "majlisTest.theme('oasis')" }
    'theme-black'  = @{ view = 'steam'; js = "majlisTest.theme('black')" }
    'theme-reset'  = @{ js = "majlisTest.theme('majlis')" }
    'steam-missing' = @{ view = 'steam'; js = "majlisTest.inst('missing')"; wait = 2500 }
    'steam-missing-menu' = @{ view = 'steam'; js = "majlisTest.inst('missing'); setTimeout(() => majlisTest.menu(2), 300); true"; wait = 2000 }
    'steam-download' = @{ view = 'steam'; js = "majlisTest.inst('installed'); majlisTest.fakeDownload(1, 37)"; wait = 1500 }
    'steam-installed-menu' = @{ view = 'steam'; js = "setTimeout(() => majlisTest.menu(0), 300); true"; wait = 1500 }
    'back-to-ar'   = @{ js = "majlisTest.lang('ar'); true"; wait = 600 }
}
foreach ($name in $shots.Keys) {
    if ($Only.Count -and $Only -notcontains $name) { continue }
    $s = $shots[$name]
    $png = Join-Path $OutDir "$name.png"
    $args = @('--capture', "`"$png`"", '--wait', "$(if ($s.wait) { $s.wait } else { 1600 })")
    if ($s.view) { $args += @('--view', $s.view) }
    if ($s.js) {
        $jsFile = Join-Path $OutDir "$name.js"
        Set-Content -LiteralPath $jsFile -Value $s.js -Encoding utf8
        $args += @('--js', "`"$jsFile`"")
    }
    $p = Start-Process $exe -ArgumentList $args -PassThru
    if (-not $p.WaitForExit(45000)) { $p.Kill(); "$name : timeout"; continue }
    "$name : exit $($p.ExitCode) -> $png"
}
