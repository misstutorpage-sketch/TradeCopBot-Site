param(
  [Parameter(Mandatory = $true)]
  [string]$BaseUrl
)

$ErrorActionPreference = 'Stop'

$base = $BaseUrl.TrimEnd('/')
if ($base -notmatch '^https://') {
  throw 'BaseUrl must start with https://'
}

$root = Split-Path -Parent $PSScriptRoot
$webRoot = Join-Path $root 'src\TradeCopPortal\wwwroot'
$files = Get-ChildItem -LiteralPath $webRoot -Recurse -File |
  Where-Object { $_.Extension -in '.html', '.xml', '.txt' }

$updated = @()
foreach ($file in $files) {
  $text = [System.IO.File]::ReadAllText($file.FullName)
  if ($text -notlike '*__SITE_BASE_URL__*') {
    continue
  }
  $newText = $text.Replace('__SITE_BASE_URL__', $base)
  [System.IO.File]::WriteAllText($file.FullName, $newText, [System.Text.UTF8Encoding]::new($false))
  $updated += $file.FullName
}

$appSettings = Join-Path $root 'src\TradeCopPortal\appsettings.json'
if (Test-Path -LiteralPath $appSettings) {
  $text = [System.IO.File]::ReadAllText($appSettings)
  if ($text -like '*__SITE_BASE_URL__*') {
    [System.IO.File]::WriteAllText($appSettings, $text.Replace('__SITE_BASE_URL__', $base), [System.Text.UTF8Encoding]::new($false))
    $updated += $appSettings
  }
}

if ($updated.Count -eq 0) {
  Write-Host 'No files contained __SITE_BASE_URL__; nothing to update.'
} else {
  Write-Host "Updated $($updated.Count) file(s) to $base"
  $updated | ForEach-Object { Write-Host "  $_" }
}
