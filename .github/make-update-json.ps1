# Writes update.json: what the launcher reads to find a new version (pc-bootstrapper/LauncherUpdater.cs).
param([string]$Version, [string]$Setup, [string]$Exe, [string]$BaseUrl, [string]$Out)
$ErrorActionPreference = 'Stop'
function Describe([string]$path) {
  $f = Get-Item $path
  [ordered]@{ url = "$BaseUrl/$($f.Name)"; sha256 = (Get-FileHash $f -Algorithm SHA256).Hash.ToLower(); size = $f.Length }
}
[string[]]$notes = [IO.File]::ReadAllLines("$PSScriptRoot/../docs/whats-new.txt") | Where-Object { $_.Trim() }
if ($notes.Count -eq 0) { throw 'docs/whats-new.txt is empty' }
$info = [ordered]@{
  version = $Version
  page    = "https://github.com/ProtonSir/sprint-engine/releases/tag/v$Version"
  notes   = $notes
  setup   = Describe $Setup
  exe     = Describe $Exe
}
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
[IO.File]::WriteAllText([IO.Path]::Combine((Get-Location), $Out), ($info | ConvertTo-Json -Depth 4))
