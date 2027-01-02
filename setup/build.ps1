# Builds Feather and packs it into one setup program: dist\Feather-Setup.exe.
# The project named here is where Feather looks for newer versions of itself.
# With -Notes it also writes dist\feather.json, which goes into the release beside the setup program.
param([string]$Repo = 'Hydosan/Feather', [string]$Notes)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$dotnet = if ($env:DOTNET_ROOT) { Join-Path $env:DOTNET_ROOT 'dotnet.exe' } else { 'dotnet' }
# A folder of its own, so a Feather that's open doesn't get in the way.
$work = Join-Path ([IO.Path]::GetTempPath()) "feather-setup-$PID"
$out = Join-Path $work 'app'
New-Item -ItemType Directory -Force $out, (Join-Path $root 'dist') | Out-Null
try {
    & $dotnet publish (Join-Path $root 'src\Feather') -c Release -o $out "-p:FeatherRepo=$Repo" -v q -clp:NoSummary
    if ($LASTEXITCODE) { throw 'Feather did not build.' }
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::Open("$work\payload.zip", 'Create')
    Get-ChildItem $out -Recurse -File | Where-Object { $_.Extension -notin '.pdb', '.xml' } | ForEach-Object {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $_.FullName, $_.FullName.Substring($out.Length + 1).Replace('\', '/'), 'Optimal')
    }
    $zip.Dispose()

    $theme = [IO.File]::ReadAllText((Join-Path $root 'src\Feather\Theme\Controls.xaml'))
    [IO.File]::WriteAllText("$work\feather.txt", [regex]::Match($theme, '<Geometry x:Key="Feather">([^<]+)</Geometry>').Groups[1].Value)
    $version = [regex]::Match([IO.File]::ReadAllText((Join-Path $root 'src\Feather\Feather.csproj')), '<Version>([\d.]+)</Version>').Groups[1].Value
    [IO.File]::WriteAllText("$work\Version.cs", "[assembly: System.Reflection.AssemblyVersion(`"$version.0`")]`n[assembly: System.Reflection.AssemblyFileVersion(`"$version.0`")]`n[assembly: System.Reflection.AssemblyTitle(`"Feather Setup`")]`n[assembly: System.Reflection.AssemblyProduct(`"Feather`")]`n")

    $net = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $setup = Join-Path $root 'dist\Feather-Setup.exe'
    & "$net\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /warnaserror+ "/out:$setup" "/win32icon:$root\src\Feather\Icons\Feather.ico" "/win32manifest:$PSScriptRoot\setup.manifest" `
        "/resource:$work\payload.zip,payload" "/resource:$PSScriptRoot\Setup.xaml,window" "/resource:$work\feather.txt,feather" `
        "/r:$net\WPF\PresentationFramework.dll" "/r:$net\WPF\PresentationCore.dll" "/r:$net\WPF\WindowsBase.dll" "/r:$net\System.Xaml.dll" "/r:$net\System.IO.Compression.dll" "/r:$net\System.IO.Compression.FileSystem.dll" "/r:$net\Microsoft.CSharp.dll" `
        "$PSScriptRoot\Setup.cs" "$root\src\Feather\OtherCopy.cs" "$work\Version.cs"
    if ($LASTEXITCODE) { throw 'The setup program did not build.' }
    "{0}  {1:N1} MB  {2}" -f $version, ((Get-Item $setup).Length / 1MB), $setup
    $info = Join-Path $root 'dist\feather.json'
    if (Test-Path $info) { Remove-Item $info }
    if ($Notes) {
        $about = [ordered]@{ version = $version; published = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ'); size = (Get-Item $setup).Length; sha256 = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant(); news = [IO.File]::ReadAllText((Resolve-Path $Notes)) }
        [IO.File]::WriteAllText($info, (ConvertTo-Json $about))
        $info
    }
}
finally { Remove-Item $work -Recurse -Force }
