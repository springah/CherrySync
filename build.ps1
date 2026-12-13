# Builds CherrySync: the art, the PC app, the Switch app, and a release zip in .\release
#
#   .\build.ps1                 everything (the Switch app needs devkitPro with switch-dev installed)
#   .\build.ps1 -SkipSwitch     PC app only
#   .\build.ps1 -SkipRelease    build, but leave the release folder and zip alone
#
# Uses the C# compiler that ships with Windows (.NET Framework 4), so Visual Studio is not needed.
param([switch]$SkipSwitch, [switch]$SkipRelease)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$version = (Select-String -Path "$root\switch\Makefile" -Pattern '^APP_VERSION\s*:=\s*(\S+)').Matches[0].Groups[1].Value
$fw32 = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe"
$fw64 = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

function Invoke-Step($name, [scriptblock]$body) {
    Write-Host "== $name" -ForegroundColor Cyan
    & $body
    if ($LASTEXITCODE) { throw "$name failed (exit code $LASTEXITCODE)" }
}

Invoke-Step "Art (logo, icons, backgrounds, font sheets)" {
    & $fw64 -nologo -optimize "-out:$root\art\make_art.exe" -r:System.Drawing.dll -r:System.Core.dll "$root\art\make_art.cs"
    if (-not $LASTEXITCODE) { & "$root\art\make_art.exe" $root }
    Copy-Item "$root\art\areas.txt", "$root\art\areas_hk.txt" "$root\switch\romfs\" -Force
}

Invoke-Step "PC app" {
    Push-Location "$root\pc"
    try {
        & $fw32 -nologo -target:winexe -platform:x86 -optimize -out:CherrySync.exe -win32icon:CherrySync.ico `
            -resource:wordmark.png,wordmark.png -resource:bg.png,bg.png -resource:ico_mask.png,ico_mask.png -resource:ico_rosary.png,ico_rosary.png -resource:ico_shard.png,ico_shard.png -resource:ico_geo.png,ico_geo.png -resource:ico_essence.png,ico_essence.png "-resource:$root\art\areas.txt,areas.txt" "-resource:$root\art\areas_hk.txt,areas_hk.txt" `
            "-resource:$root\assets\fonts\NotoSans-SemiBold.ttf,NotoSans-SemiBold.ttf" `
            -r:SAM.API.dll -r:System.Windows.Forms.dll -r:System.Drawing.dll -r:System.Core.dll -r:Microsoft.VisualBasic.dll CherrySync.cs
    } finally { Pop-Location }
}

if (-not $SkipSwitch) {
    Invoke-Step "Switch app" {
        $dkp = if ($env:DEVKITPRO -and (Test-Path $env:DEVKITPRO)) { $env:DEVKITPRO } else { 'C:\devkitPro' }
        $bash = Join-Path $dkp 'msys2\usr\bin\bash.exe'
        if (-not (Test-Path $bash)) { throw "devkitPro not found at $dkp. Install it (with switch-dev), or run with -SkipSwitch." }
        if ($root -match ' ') { throw "devkitPro's make cannot build inside a folder whose path has spaces: move the repository (e.g. to C:\src\CherrySync)." }
        # make does not notice changed romfs/icon files, so drop the packed outputs to repack them every time
        Remove-Item "$root\switch\CherrySync.nro", "$root\switch\CherrySync.nacp" -ErrorAction SilentlyContinue
        $unix = '/' + $root.Substring(0, 1).ToLower() + $root.Substring(2).Replace('\', '/')
        & $bash -lc "export DEVKITPRO=/opt/devkitpro; cd '$unix/switch' && make"
    }
}

if ($SkipRelease) { Write-Host "Release zip skipped" -ForegroundColor Yellow; return }

Invoke-Step "Release zip" {
    $name = "CherrySync-$version"
    $stage = "$root\release\$name"
    # The staging folder is wiped on every build. If CherrySync was run from it, it holds real save backups: never delete those.
    if (Test-Path "$stage\PC\backups") { throw "$stage\PC\backups holds save backups (CherrySync was run from the release folder). Move the PC folder somewhere permanent, then build again." }
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
    New-Item -ItemType Directory "$stage\PC" | Out-Null
    Copy-Item "$root\pc\CherrySync.exe", "$root\pc\SAM.API.dll" "$stage\PC\"
    if (-not $SkipSwitch) {
        New-Item -ItemType Directory "$stage\Switch SD card\switch\CherrySync" | Out-Null
        Copy-Item "$root\switch\CherrySync.nro" "$stage\Switch SD card\switch\CherrySync\"
    }
    Copy-Item "$root\LICENSE" "$stage\LICENSE.txt"
    Copy-Item "$root\THIRD-PARTY-NOTICES.md" "$stage\THIRD-PARTY-NOTICES.txt"
    Copy-Item "$root\docs\QUICKSTART.txt" "$stage\README.txt"
    $zip = "$root\release\$name.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    # zip with forward slashes so it extracts correctly everywhere (Compress-Archive on Windows PowerShell writes backslashes)
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $z = [IO.Compression.ZipFile]::Open($zip, 'Create')
    try {
        foreach ($f in Get-ChildItem $stage -Recurse -File) {
            $entry = "$name/" + $f.FullName.Substring($stage.Length + 1).Replace('\', '/')
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z, $f.FullName, $entry, 'Optimal') | Out-Null
        }
    } finally { $z.Dispose() }
    Write-Host "Release: $zip" -ForegroundColor Green
}
