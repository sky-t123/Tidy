<#
  Builds Tidy as one standalone, precompiled (ReadyToRun) exe (no .NET install needed) into .\dist:
    dist\Tidy.exe            the app
    dist\appsettings.json    Ollama URL and model (kept if you've already edited it)
  Run it again after pulling changes; a running copy from dist is stopped first.
  Then start dist\Tidy.exe and tick "Start with Windows" in its tray menu if you want it at sign-in.
#>
param([string]$Out = (Join-Path $PSScriptRoot '..\dist'))
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$staging = Join-Path ([IO.Path]::GetTempPath()) "tidy-publish-$([Guid]::NewGuid().ToString('N'))"

# The exe is locked while it runs.
Get-Process Tidy -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$Out*" } | Stop-Process -Force
Start-Sleep -Milliseconds 500

dotnet publish (Join-Path $root 'Tidy.App\Tidy.App.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:PublishReadyToRun=true -p:DebugType=none -o $staging
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

Copy-Item (Join-Path $staging 'Tidy.App.exe') (Join-Path $Out 'Tidy.exe') -Force
$settings = Join-Path $Out 'appsettings.json'
if (-not (Test-Path $settings)) { Copy-Item (Join-Path $staging 'appsettings.json') $settings }
Remove-Item -Recurse -Force $staging

$size = [math]::Round((Get-Item (Join-Path $Out 'Tidy.exe')).Length / 1MB, 1)
Write-Host "Published $Out\Tidy.exe ($size MB)"
