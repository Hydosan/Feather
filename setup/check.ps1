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

# The window itself, with its real buttons. It opens off the screen.
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
function Find($name) { $script:window.FindFirst('Descendants', [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, $name)) }
function Open-Setup([string[]]$a) {
    $script:shown = Start-Process $Setup -ArgumentList $a -PassThru; $script:window = $null
    for ($i = 0; $i -lt 60 -and -not ($script:window -and (Find 'Yes')); $i++) { Start-Sleep -Milliseconds 150; $script:window = [Windows.Automation.AutomationElement]::RootElement.FindFirst('Children', [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $script:shown.Id)) }
    if (-not $script:window) { Stop-Process -Id $script:shown.Id; throw 'The setup window did not open.' }
}
function Press($name) { (Find $name).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Tick($name) { (Find $name).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle() }
function Ticked($name) { (Find $name).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -eq 'On' }
function Say($name) { (Find $name).Current.Name }
function Type-Folder($folder) { (Find 'To').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($folder); Start-Sleep -Milliseconds 150 }
function Target($link) { (New-Object -ComObject WScript.Shell).CreateShortcut($link).TargetPath }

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
    Open-Setup @("`"/test:$Folder`""); Press 'Yes'; Start-Sleep -Milliseconds 400
    Check "the window asks to close it ($(Say 'Words'))" ((Say 'Head') -eq 'Feather is still open' -and (Say 'Words') -like "*$to*" -and (Say 'Yes') -eq 'Close it and continue' -and (Get-Process -Id $app.ProcessId -ErrorAction SilentlyContinue))
    Press 'Yes'; for ($i = 0; $i -lt 120 -and (Say 'Yes') -ne 'Open Feather'; $i++) { Start-Sleep -Milliseconds 150 }
    Check "then it closes, and setup goes on ($(Say 'Head'))" ((Say 'Yes') -eq 'Open Feather' -and -not (Get-Process -Id $app.ProcessId -ErrorAction SilentlyContinue))
    Press 'No'; [void]$script:shown.WaitForExit(5000)
}

# Something holds a file half way through: everything must be as it was.
$before = Get-ChildItem $to -Recurse -File | ForEach-Object { "$($_.FullName) $($_.Length)" }
$held = [IO.File]::Open("$to\Microsoft.Web.WebView2.Wpf.dll", 'Open', 'Read', 'None')
Check 'an update that fails says so' ((Run $Setup (@('/quiet') + $both)) -eq 1)
$held.Dispose()
Check 'and puts everything back' (-not (Compare-Object $before (Get-ChildItem $to -Recurse -File | Where-Object { $_.FullName -notlike "$to\.old\*" } | ForEach-Object { "$($_.FullName) $($_.Length)" })))

New-Item -ItemType Directory -Force "$Folder\Other" | Out-Null; Set-Content "$Folder\Other\holiday.txt" 'x'
Check 'a folder with other files is refused' ((Run $Setup @('/quiet', "`"/to:$Folder\Other`"", "`"/test:$Folder`"")) -eq 4 -and (Get-ChildItem "$Folder\Other").Count -eq 1)

$shell = New-Object -ComObject WScript.Shell
$fly = $shell.CreateShortcut("$Folder\Desktop\Fly Airliners.lnk"); $fly.TargetPath = "$to\Feather.exe"; $fly.Arguments = '--fly 7'; $fly.Save()
$other = $shell.CreateShortcut("$Folder\Desktop\Notes.lnk"); $other.TargetPath = "$env:WINDIR\notepad.exe"; $other.Save()
Open-Setup @("`"/test:$Folder`"")
Check 'the window shows how things are now' ((Find 'To').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -eq $to -and (Ticked 'Menu') -and (Ticked 'Desk') -and -not (Ticked 'Startup') -and (Say 'Yes') -eq 'Apply')
$wrong = foreach ($place in 'Feather', 'C:\', "$env:ProgramFiles\Feather", "$Folder\Other", 'C:\a|b', '\\server\share') { Type-Folder $place; if ((Find 'Yes').Current.IsEnabled -or (Say 'Room') -like 'Needs*') { $place } }
Check "a folder that can't work is explained, and can't be chosen$(if ($wrong) { ": $wrong" })" (-not $wrong)
$new = "$Folder\Second place\Feather"; Type-Folder $new
Check 'another folder offers to move it' ((Say 'Yes') -eq 'Move' -and (Find 'Yes').Current.IsEnabled)
Tick 'Menu'; Tick 'Startup'; Press 'Yes'
for ($i = 0; $i -lt 80 -and (Say 'Yes') -ne 'Open Feather'; $i++) { Start-Sleep -Milliseconds 150 }
Check "it moves ($(Say 'Head'))" ((Say 'Yes') -eq 'Open Feather' -and (Test-Path "$new\Feather.exe") -and (Get-ItemProperty "$keys\Uninstall\Feather").InstallLocation -eq $new)
Check 'and leaves only what the person added behind' ((Get-ChildItem $to -Recurse -File).Name -eq 'my notes.txt')
Check 'the ticks are followed' (-not (Test-Path "$Folder\Start menu\Feather.lnk") -and (Target "$Folder\Desktop\Feather.lnk") -eq "$new\Feather.exe" -and (Get-ItemProperty "$keys\Run").Feather -eq "`"$new\Feather.exe`" --background")
Check "a preset on the desktop moves along, and nothing else does" ((Target "$Folder\Desktop\Fly Airliners.lnk") -eq "$new\Feather.exe" -and $shell.CreateShortcut("$Folder\Desktop\Fly Airliners.lnk").Arguments -eq '--fly 7' -and (Target "$Folder\Desktop\Notes.lnk") -like '*notepad.exe')
Press 'No'; [void]$script:shown.WaitForExit(5000)
Check 'the next install keeps those choices' ((Run $Setup @('/quiet', "`"/test:$Folder`"")) -eq 0 -and (Test-Path "$new\Feather.exe") -and -not (Test-Path "$Folder\Start menu\Feather.lnk") -and (Test-Path "$Folder\Desktop\Feather.lnk") -and (Get-ItemProperty "$keys\Run").Feather)
$far = "$Folder\$([char]0x822A)$([char]0x7A7A) \u00e9".Replace('\u00e9', [string][char]0xE9)
Check 'a folder can have any letters in its name' ((Run $Setup @('/quiet', "`"/to:$far`"", "`"/test:$Folder`"")) -eq 0 -and (Test-Path "$far\Feather.exe") -and -not (Test-Path $new) -and (New-Object -ComObject Shell.Application).Namespace("$Folder\Desktop").ParseName('Feather.lnk').GetLink.Path -eq "$far\Feather.exe")
Check "a folder with the person's own file in it is refused" ((Run $Setup (@('/quiet') + $both)) -eq 4 -and (Test-Path "$far\Feather.exe"))
Move-Item "$to\my notes.txt" $Folder
Check 'and back again once it is empty' ((Run $Setup (@('/quiet') + $both)) -eq 0 -and (Test-Path "$to\Feather.exe") -and -not (Test-Path $far))
Move-Item "$Folder\my notes.txt" $to

New-Item -Force "$keys\Run" | Out-Null; Set-ItemProperty "$keys\Run" Feather "`"$to\Feather.exe`" --background"
[void](Run "$to\Uninstall.exe" (@('/uninstall', '/quiet') + $both))
for ($i = 0; $i -lt 40 -and (Test-Path "$keys\Uninstall\Feather"); $i++) { Start-Sleep -Milliseconds 250 }
Start-Sleep -Milliseconds 500
Check 'uninstalling leaves only what the person added' ((Get-ChildItem $to -Recurse -File).Name -eq 'my notes.txt')
Check 'and no shortcuts, list entry or start with Windows' (-not (Test-Path "$Folder\Start menu\Feather.lnk") -and -not (Test-Path "$Folder\Desktop\Feather.lnk") -and -not (Test-Path "$keys\Uninstall\Feather") -and -not (Get-ItemProperty "$keys\Run" -ErrorAction SilentlyContinue).Feather)
[void](Run $Setup @("`"/picture:$Folder\setup.png`"", '"/to:C:\Games\Feather"', "`"/test:$Folder`""))
Check 'the window opens' (Test-Path "$Folder\setup.png")
# With something left in the usual folder, a fresh install goes beside it.
New-Item -ItemType Directory -Force "$Folder\Programs\Feather" | Out-Null; Set-Content "$Folder\Programs\Feather\left.txt" 'x'
Open-Setup @("`"/test:$Folder`"")
Check 'a first install suggests a free folder and its usual choices' ((Find 'To').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -eq "$Folder\Programs\Feather app" -and (Ticked 'Menu') -and -not (Ticked 'Desk') -and -not (Ticked 'Startup') -and (Say 'Yes') -eq 'Install')
Press 'No'; [void]$script:shown.WaitForExit(5000)
Remove-Item $keys -Recurse -Force
"$script:bad failed"; exit $script:bad
