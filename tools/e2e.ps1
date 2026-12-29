# End-to-end checks against the built app, in a throwaway data folder.
param([string]$Work = "$env:TEMP\majlis-e2e")
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root 'src\Majlis\bin\Debug\net10.0-windows\Majlis.exe'
Remove-Item -Recurse -Force $Work -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $Work | Out-Null
$env:MAJLIS_DATA_DIR = Join-Path $Work 'data'
$results = @()
function Check($name, $ok, $detail = '') { $script:results += [pscustomobject]@{ Test = $name; Result = $(if ($ok) { 'PASS' } else { 'FAIL' }); Detail = $detail } }

$marker = Join-Path $Work 'marker.txt'
$ps = "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe"
$gameArgs = "-NoProfile -WindowStyle Hidden -Command `"Add-Content -LiteralPath '$marker' -Value ran`""

Add-Type -AssemblyName System.Drawing
$pic = Join-Path $Work 'cover.png'; $bmp = New-Object System.Drawing.Bitmap 60, 90; $gr=[System.Drawing.Graphics]::FromImage($bmp); $gr.Clear([System.Drawing.Color]::FromArgb(233,162,59)); $gr.Dispose(); $bmp.Save($pic); $bmp.Dispose()
# 1) bridge: create a launcher with a manual game, favourite it, launch it, read state back
$js = @"
(async () => {
  try {
    const st = await majlisTest.call('saveCustomLauncher', { launcher: { id: '', name: 'اختبار', color: '#4C7BB8', exePath: null, folders: [], recursive: false,
      games: [{ id: '', name: 'Marker game', target: $(ConvertTo-Json $ps), args: $(ConvertTo-Json $gameArgs) }] } });
    const g = st.state.launchers.find(x => x.id === st.id).games[0];
    await majlisTest.call('setMeta', { id: g.id, favorite: true });
    await majlisTest.call('setMeta', { id: g.id, name: 'لعبة الاختبار' });
    await majlisTest.call('setCover', { id: g.id, path: $(ConvertTo-Json $pic) });
    await majlisTest.call('setLauncherLogo', { id: st.id, path: $(ConvertTo-Json $pic) });
    await majlisTest.call('launchGame', { id: g.id });
    const s2 = await majlisTest.call('getState');
    const g2 = s2.launchers.find(x => x.id === st.id).games[0];
    const l2 = s2.launchers.find(x => x.id === st.id);
    majlisTest.view(st.id);
    await new Promise(r => setTimeout(r, 600));
    const shown = !!document.querySelector('.card img.cover[src*="images"]') && !!document.querySelector('.hero-logo img[src*="images"]');
    await majlisTest.call('log', { message: 'E2E ' + JSON.stringify({ id: g.id, lid: st.id, fav: g2.favorite, name: g2.name, plays: g2.playCount, last: g2.lastPlayed > 0, cover: g2.customCover, logo: l2.customLogo, shown }) });
    majlisTest.view(st.id);
  } catch (e) { await majlisTest.call('log', { message: 'E2E-ERR ' + e.message }); }
})(); true
"@
$jsFile = Join-Path $Work 'e2e.js'; Set-Content -LiteralPath $jsFile -Value $js -Encoding utf8
$p = Start-Process $exe -ArgumentList @('--capture', "`"$Work\e2e.png`"", '--wait', '3000', '--js', "`"$jsFile`"") -PassThru
$p.WaitForExit(45000) | Out-Null
$line = Get-Content "$env:MAJLIS_DATA_DIR\log.txt" -Encoding utf8 | Where-Object { $_ -match 'js: E2E' } | Select-Object -Last 1
$r = if ($line -match 'E2E (\{.*\})') { $Matches[1] | ConvertFrom-Json } else { $null }
Check 'bridge round trip' ($null -ne $r) $line
Check 'favourite saved' ($r.fav -eq $true)
Check 'rename saved' ($r.name -eq 'لعبة الاختبار') $r.name
Check 'picked cover and logo saved and shown' ($r.cover -and $r.logo -and $r.shown) "cover=$($r.cover) logo=$($r.logo) shown=$($r.shown)"
Check 'play count and last played' ($r.plays -eq 1 -and $r.last) "plays=$($r.plays)"
Start-Sleep -Seconds 2
Check 'game process started' ((Test-Path $marker) -and @(Get-Content $marker).Count -eq 1)
$gameId = $r.id

# 2) CLI: --launch with "after launch: close" starts the game and quits on its own
$dataFile = "$env:MAJLIS_DATA_DIR\data.json"
$d = Get-Content $dataFile -Raw -Encoding utf8 | ConvertFrom-Json
$d.settings.afterLaunch = 'close'
$d | ConvertTo-Json -Depth 20 | Set-Content $dataFile -Encoding utf8
$p = Start-Process $exe -ArgumentList @('--launch', "`"$gameId`"") -PassThru
$quit = $p.WaitForExit(20000)
if (-not $quit) { $p.Kill() }
Start-Sleep -Seconds 2
Check 'CLI --launch runs the game' (@(Get-Content $marker).Count -eq 2)
Check 'after-launch "close" quits Majlis' $quit

# 3) single instance: a second start hands the launch to the running window
$d = Get-Content $dataFile -Raw -Encoding utf8 | ConvertFrom-Json
$d.settings.afterLaunch = 'tray'; $d.settings.startHidden = $true
$d | ConvertTo-Json -Depth 20 | Set-Content $dataFile -Encoding utf8
$first = Start-Process $exe -ArgumentList '--startup' -PassThru
Start-Sleep -Seconds 4
$second = Start-Process $exe -ArgumentList @('--launch', "`"$gameId`"") -PassThru
$secondQuit = $second.WaitForExit(10000)
Start-Sleep -Seconds 3
Check 'second instance hands off and exits' $secondQuit
Check 'running instance launched the game' (@(Get-Content $marker).Count -eq 3)
Check 'running instance stays in the tray' (-not $first.HasExited)
$visible = (Get-Process -Id $first.Id).MainWindowHandle -ne 0
Check 'started hidden (no window)' (-not $visible)
Stop-Process -Id $first.Id -Force

$plays = (Get-Content $dataFile -Raw -Encoding utf8 | ConvertFrom-Json).games.$gameId.playCount
Check 'play count persisted across runs' ($plays -eq 3) "playCount=$plays"

$results | Format-Table -AutoSize | Out-String -Width 200
"screenshot: $Work\e2e.png"
