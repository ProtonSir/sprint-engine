# Writes update.json: what the launcher reads to find a new version (pc-bootstrapper/LauncherUpdater.cs).
param([string]$Version, [string]$Setup, [string]$Exe, [string]$BaseUrl, [string]$Out)
$ErrorActionPreference = 'Stop'
function Describe([string]$path) {
  $f = Get-Item $path
  [ordered]@{ url = "$BaseUrl/$($f.Name)"; sha256 = (Get-FileHash $f -Algorithm SHA256).Hash.ToLower(); size = $f.Length }
}
$info = [ordered]@{
  version = $Version
  setup   = Describe $Setup
  exe     = Describe $Exe
}
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
[IO.File]::WriteAllText([IO.Path]::Combine((Get-Location), $Out), ($info | ConvertTo-Json -Depth 4))
