# Gera dist\DdlMonitor.zip: exe completo + configuracao base + scripts + atalhos .cmd.
# Uso (na pasta DdlMonitor): powershell -ExecutionPolicy Bypass -File empacotar.ps1
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

dotnet test | Select-Object -Last 1
if ($LASTEXITCODE -ne 0) { throw 'Testes falharam.' }

$pub = Join-Path $PSScriptRoot 'publish'
dotnet publish src/DdlMonitor -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $pub | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Publish falhou.' }

$dist = Join-Path $PSScriptRoot 'dist'
$pkg  = Join-Path $dist 'DdlMonitor'
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
New-Item -ItemType Directory -Path $pkg | Out-Null
New-Item -ItemType Directory -Path (Join-Path $pkg 'scripts') | Out-Null

Copy-Item (Join-Path $pub 'DdlMonitor.exe') $pkg
Copy-Item scripts\* (Join-Path $pkg 'scripts')
Copy-Item pacote\* $pkg
Copy-Item README.md $pkg

# appsettings.json de teste: a partir do exemplo, sem segredos, janela inicial curta
$cfg = Get-Content appsettings.example.json -Raw | ConvertFrom-Json
$cfg.DefaultLookbackDays = 7
$cfg | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $pkg 'appsettings.json') -Encoding UTF8

$zip = Join-Path $dist 'DdlMonitor.zip'
Compress-Archive -Path $pkg -DestinationPath $zip -CompressionLevel Optimal
Get-ChildItem $pkg -Recurse | Where-Object { -not $_.PSIsContainer } | ForEach-Object { $_.FullName.Substring($pkg.Length + 1) }
"{0}  ({1:N1} MB)" -f $zip, ((Get-Item $zip).Length / 1MB)
(Get-FileHash $zip -Algorithm SHA256).Hash
