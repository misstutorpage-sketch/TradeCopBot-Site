$ErrorActionPreference = 'Stop'
$privateRepo = 'C:\Users\hp\Documents\Default Project\TradeCopBot'
$project = Join-Path $privateRepo 'src\App\tradecop001.LicenseTool\tradecop001.LicenseTool.csproj'
$out = Join-Path $PSScriptRoot 'LicenseTool-linux-x64'

if (-not (Test-Path -LiteralPath $project)) { throw "LicenseTool project not found: $project" }

dotnet publish $project -c Release -r linux-x64 --self-contained true -o $out
Write-Output "Published Linux LicenseTool to: $out"
Write-Output 'Copy this folder and the private key to /opt/tradecop/private on the VPS. Do not commit it.'
