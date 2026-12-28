# Writes pc-bootstrapper/wwwroot/tailwind.css with the Tailwind classes that index.html and app.js use.
# Run it after adding a class there. -Check only compares (the GitHub build does that).
# It uses Microsoft Edge, which every Windows PC has, so no Node.js is needed.
param([switch]$Check)
$ErrorActionPreference = 'Stop'
$www = Join-Path $PSScriptRoot '..\pc-bootstrapper\wwwroot'
$out = Join-Path $www 'tailwind.css'
$source = [IO.File]::ReadAllText("$www\index.html") + "`n" + [IO.File]::ReadAllText("$www\app.js")
$words = [regex]::Matches($source, '[^\s"''`<>=;{}\\]+') | ForEach-Object { $_.Value } | Where-Object { $_ -cmatch '^[-!a-z]' -and $_.Length -lt 120 }
$classes = [Net.WebUtility]::HtmlEncode((($words | Sort-Object -Unique -CaseSensitive) -join ' '))

# The names of the colours live in wwwroot/style.css; here they become classes such as bg-ink-2 or text-soft/60.
$config = @'
const c = {};
for (const n of ['ink', 'ink-2', 'ink-3', 'rule', 'edge', 'bone', 'soft', 'sand', 'hot', 'band', 'ok'])
  c[n] = `color-mix(in srgb, var(--${n}) calc(<alpha-value> * 100%), transparent)`;
tailwind.config = { theme: { extend: {
  colors: c,
  fontFamily: { sans: ['Brand Text', 'Segoe UI', 'system-ui', 'sans-serif'], display: ['Brand Display', 'Segoe UI', 'sans-serif'], mono: ['Brand Text', 'Segoe UI', 'sans-serif'] },
  fontSize: { xs: ['.8125rem', '1.15rem'], sm: ['.9375rem', '1.35rem'] },
  borderRadius: { DEFAULT: '.125rem', md: '.125rem', lg: '.25rem', xl: '.25rem', '2xl': '.375rem' }
} } };
'@

$work = Join-Path ([IO.Path]::GetTempPath()) ('sprintengine-css-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
try {
  Copy-Item "$PSScriptRoot\tailwindcss-3.4.17.js" "$work\tailwind.js"
  [IO.File]::WriteAllText("$work\page.html", "<!DOCTYPE html><html class=`"dark`"><head><meta charset=`"utf-8`"><script src=`"tailwind.js`"></script><script>$config</script></head><body><div class=`"$classes`"></div></body></html>")
  $edge = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
  if (-not $edge) { throw 'Microsoft Edge was not found.' }
  $page = ([Uri]"$work\page.html").AbsoluteUri
  Start-Process $edge -ArgumentList '--headless=new', '--disable-gpu', "--user-data-dir=`"$work\profile`"", '--virtual-time-budget=20000', '--dump-dom', $page -RedirectStandardOutput "$work\dom.html" -RedirectStandardError "$work\edge.log" -Wait
  $dom = [IO.File]::ReadAllText("$work\dom.html")
  $m = [regex]::Match($dom, '(?s)<style>(.*?--tw-.*?)</style>')
  if (-not $m.Success) { throw 'Edge returned no Tailwind styles.' }
  $css = $m.Groups[1].Value.Replace("`r", '').Trim() + "`n"
} finally {
  Start-Sleep -Milliseconds 500
  Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
if ($Check) {
  if (-not (Test-Path $out) -or [IO.File]::ReadAllText($out).Replace("`r", '') -cne $css) { throw 'wwwroot/tailwind.css is old. Run tools/build-css.ps1 and commit the file.' }
  'tailwind.css is up to date'
} else {
  [IO.File]::WriteAllText($out, $css)
  "tailwind.css: $($css.Length) characters"
}
