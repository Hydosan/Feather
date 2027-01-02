# Tries the setup program in a folder of its own. Shortcuts and registry entries go to test places too.
param([Parameter(Mandatory)][string]$Folder, [string]$Setup)
if (-not $Setup) { $Setup = Join-Path (Split-Path $PSScriptRoot) 'dist\Feather-Setup.exe' }
$Folder = [IO.Path]::GetFullPath($Folder)
$script:bad = 0
function Check($what, $ok) { if ($ok) { "ok    $what" } else { "FAIL  $what"; $script:bad++ } }
function Run($file, [string[]]$a) { $p = Start-Process $file -ArgumentList $a -PassThru; if (-not $p.WaitForExit(40000)) { Stop-Process -Id $p.Id; return -1 }; $p.ExitCode }
if (Test-Path $Folder) { if (-not (Test-Path "$Folder\setup-check.txt")) { throw "$Folder isn't from an earlier check." }; Remove-Item $Folder -Recurse -Force }
New-Item -ItemType Directory -Force $Folder | Out-Null; Set-Content "$Folder\setup-check.txt" 'made by setup\check.ps1'
$to = "$Folder\App"; $both = @("`"/to:$to`"", "`"/test:$Folder`""); $keys = 'HKCU:\Software\FeatherSetupTest'
Remove-Item $keys -Recurse -Force -ErrorAction SilentlyContinue

Check 'a quiet install ends well' ((Run $Setup (@('/quiet', '/desktop') + $both)) -eq 0)
Check 'the app and its remover are there' ((Test-Path "$to\Feather.exe") -and (Test-Path "$to\Uninstall.exe") -and (Test-Path "$to\installed.txt"))
Check 'nothing half done is left' (-not (Test-Path "$to\.new") -and -not (Test-Path "$to\.old"))
Check 'both shortcuts open it' ((Test-Path "$Folder\Start menu\Feather.lnk") -and ((New-Object -ComObject WScript.Shell).CreateShortcut("$Folder\Desktop\Feather.lnk").TargetPath -eq "$to\Feather.exe"))
$entry = Get-ItemProperty "$keys\Uninstall\Feather"
Check "Windows lists it ($($entry.DisplayName) $($entry.DisplayVersion), $($entry.EstimatedSize) KB)" ($entry.InstallLocation -eq $to -and $entry.EstimatedSize -gt 1000)

# An update over an older copy, with a file from that copy that's gone now and one the person added.
Set-Content "$to\left-over.dll" 'old'; Add-Content "$to\installed.txt" 'left-over.dll'; Set-Content "$to\my notes.txt" 'mine'; Set-Content "$to\Feather.deps.json" 'old'
$waiting = Start-Process powershell.exe -ArgumentList '-NoProfile', '-Command', 'Start-Sleep 3' -WindowStyle Hidden -PassThru
$clock = [Diagnostics.Stopwatch]::StartNew()
Check 'an update ends well' ((Run $Setup (@('/update', "/wait:$($waiting.Id)") + $both)) -eq 0)
Check 'it waited for Feather to close' ($clock.Elapsed.TotalSeconds -gt 2)
Check 'old files are replaced or gone' ((Get-Item "$to\Feather.deps.json").Length -gt 100 -and -not (Test-Path "$to\left-over.dll"))
Check "the person's own file is still there" ((Get-Content "$to\my notes.txt") -eq 'mine')
$app = $null; for ($i = 0; $i -lt 40 -and -not $app; $i++) { Start-Sleep -Milliseconds 250; $app = Get-CimInstance Win32_Process -Filter "Name='Feather.exe'" | Where-Object { $_.ExecutablePath -eq "$to\Feather.exe" } }
Check 'Feather opens again after it' ([bool]$app)
if ($app) {
    Check 'an open Feather is never replaced' ((Run $Setup (@('/quiet') + $both)) -eq 3)
    Stop-Process -Id $app.ProcessId; (Get-Process -Id $app.ProcessId -ErrorAction SilentlyContinue) | Wait-Process -Timeout 10
}

# Something holds a file half way through: everything must be as it was.
$before = Get-ChildItem $to -Recurse -File | ForEach-Object { "$($_.FullName) $($_.Length)" }
$held = [IO.File]::Open("$to\Microsoft.Web.WebView2.Wpf.dll", 'Open', 'Read', 'None')
Check 'an update that fails says so' ((Run $Setup (@('/quiet') + $both)) -eq 1)
$held.Dispose()
Check 'and puts everything back' (-not (Compare-Object $before (Get-ChildItem $to -Recurse -File | Where-Object { $_.FullName -notlike "$to\.old\*" } | ForEach-Object { "$($_.FullName) $($_.Length)" })))

New-Item -ItemType Directory -Force "$Folder\Other" | Out-Null; Set-Content "$Folder\Other\holiday.txt" 'x'
Check 'a folder with other files is refused' ((Run $Setup @('/quiet', "`"/to:$Folder\Other`"", "`"/test:$Folder`"")) -eq 4 -and (Get-ChildItem "$Folder\Other").Count -eq 1)

New-Item -Force "$keys\Run" | Out-Null; Set-ItemProperty "$keys\Run" Feather "`"$to\Feather.exe`" --background"
[void](Run "$to\Uninstall.exe" (@('/uninstall', '/quiet') + $both))
for ($i = 0; $i -lt 40 -and (Test-Path "$keys\Uninstall\Feather"); $i++) { Start-Sleep -Milliseconds 250 }
Start-Sleep -Milliseconds 500
Check 'uninstalling leaves only what the person added' ((Get-ChildItem $to -Recurse -File).Name -eq 'my notes.txt')
Check 'and no shortcuts, list entry or start with Windows' (-not (Test-Path "$Folder\Start menu\Feather.lnk") -and -not (Test-Path "$Folder\Desktop\Feather.lnk") -and -not (Test-Path "$keys\Uninstall\Feather") -and -not (Get-ItemProperty "$keys\Run" -ErrorAction SilentlyContinue).Feather)
[void](Run $Setup (@("`"/picture:$Folder\setup.png`"") + $both))
Check 'the window opens' (Test-Path "$Folder\setup.png")
Remove-Item $keys -Recurse -Force
"$script:bad failed"; exit $script:bad
