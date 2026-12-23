$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

# Any .NET 10 SDK is accepted (global.json rolls forward within 10.0.x).
$sdk = (& dotnet --version).Trim()
if (-not $sdk.StartsWith('10.')) { throw "Requires a .NET 10 SDK (found $sdk)." }

$csproj = '.\src\SyncBridge\SyncBridge.csproj'
[xml]$proj = Get-Content $csproj
$version = ($proj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw "Version not found in $csproj" }

@('publish', 'src\SyncBridge\bin', 'src\SyncBridge\obj', 'src\SyncBridge.Core\bin', 'src\SyncBridge.Core\obj') |
  ForEach-Object { $p = Join-Path $root $_; if (Test-Path $p) { Remove-Item $p -Recurse -Force } }

# Run the engine tests first: a sync tool that loses files is worse than no sync tool.
dotnet test .\tests\SyncBridge.Core.Tests -c Release; if ($LASTEXITCODE) { throw 'tests failed - installer not built' }

dotnet publish $csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o .\publish
if ($LASTEXITCODE) { throw 'publish failed' }
if (!(Test-Path .\publish\wwwroot\app.css)) { throw 'The interface files (wwwroot) are missing from the publish output' }
if (!(Test-Path .\publish\WebView2Loader.dll)) { throw 'WebView2Loader.dll is missing from the publish output' }
Get-ChildItem .\publish -Filter *.xml | Remove-Item -Force   # API docs, not needed at runtime

$paths = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe")
$iscc = $paths | Where-Object { Test-Path $_ } | Select-Object -First 1
if (!$iscc) { $c = Get-Command ISCC.exe -ErrorAction SilentlyContinue; if ($c) { $iscc = $c.Source } }
if (!$iscc) { throw 'ISCC.exe not found. Install Inno Setup 6.3 or newer.' }

$ver = $null
foreach ($exe in @((Join-Path (Split-Path $iscc) 'Compil32.exe'), $iscc)) {
  if (Test-Path $exe) {
    $vi = (Get-Item $exe).VersionInfo
    if ($vi.FileMajorPart -gt 0) { $ver = [version]"$($vi.FileMajorPart).$($vi.FileMinorPart)"; break }
  }
}
if ($ver -and $ver -lt [version]'6.3') { throw "Inno Setup 6.3 or newer is required (found $ver)." }

& $iscc "/DMyAppVersion=$version" .\installer\SyncBridge.iss
if ($LASTEXITCODE) { throw 'installer build failed' }
Write-Host "Built installer for version $version -> installer\output\SyncBridge-Setup-$version.exe"
