<#
.SYNOPSIS
  Structure budget guard (ADR-0035): line budgets, concentration cap, async void
  shape and the MVVM layering boundary. Exit 0 pass, 1 fail, 2 cannot run.
.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts/check-structure.ps1
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts/check-structure.ps1 -SelfTest
#>
param([switch]$SelfTest)
$ErrorActionPreference = 'Stop'

$script:failures = 0
function Report([string]$name, [bool]$ok, [string]$detail) {
  if ($ok) { Write-Host ("PASS  " + $name) }
  else { Write-Host ("FAIL  " + $name + "  " + $detail); $script:failures++ }
}

# Runs a detector that is EXPECTED to fail; verifies it did, then restores the
# failure counter so only unexpected failures count at the end.
function Test-ExpectedRed([string]$name, [scriptblock]$detector) {
  $before = $script:failures
  & $detector
  $wentRed = ($script:failures -gt $before)
  $script:failures = $before
  Report $name $wentRed 'detector must report FAIL on the synthetic violation'
}

function Count-Lines([string]$path) {
  return ([System.IO.File]::ReadAllLines($path)).Count
}

function Test-IsExcluded([System.IO.FileInfo]$file, [string[]]$dirNames, [string[]]$patterns) {
  $norm = $file.FullName -replace '/', '\'
  foreach ($d in $dirNames) {
    if ($norm -like ('*\' + $d + '\*')) { return $true }
  }
  foreach ($p in $patterns) { if ($file.Name -like $p) { return $true } }
  return $false
}

function Get-CountedFiles([string]$root, [string[]]$tops, [string[]]$extensions, [string[]]$dirNames, [string[]]$patterns) {
  $all = @()
  foreach ($t in $tops) {
    $dir = Join-Path $root $t
    if (-not (Test-Path -LiteralPath $dir)) { continue }
    $all += Get-ChildItem -LiteralPath $dir -Recurse -File -ErrorAction SilentlyContinue
  }
  $result = @()
  foreach ($f in $all) {
    $ext = $f.Extension.ToLowerInvariant()
    if ($extensions -notcontains $ext) { continue }
    if (Test-IsExcluded $f $dirNames $patterns) { continue }
    $result += $f
  }
  return $result
}

function Test-LineBudget([string]$name, [int]$lines, [int]$max) {
  Report $name ($lines -le $max) ("lines=" + $lines + " cap=" + $max)
}

function Test-Concentration([int]$maxLines, [int]$totalLines, [double]$capPercent, [string]$largestName) {
  $pct = 0
  if ($totalLines -gt 0) { $pct = [math]::Round(100.0 * $maxLines / $totalLines, 2) }
  Report ('concentration ' + $pct + '% <= ' + $capPercent + '%') ($pct -le $capPercent) ('largest=' + $largestName + ' ' + $maxLines + ' / total=' + $totalLines)
}

function Test-AsyncVoid([string[]]$files, [int]$max, [string]$handlerPattern, [string[]]$allowlist) {
  $total = 0
  $bad = @()
  foreach ($f in $files) {
    if (-not $f.ToLowerInvariant().EndsWith('.cs')) { continue }
    $lines = [System.IO.File]::ReadAllLines($f)
    for ($i = 0; $i -lt $lines.Count; $i++) {
      if ($lines[$i] -match 'async\s+void\s+(\w+)\s*\(') {
        $total++
        $mname = $Matches[1]
        $isHandler = ($mname -match $handlerPattern)
        $isAllowed = ($allowlist -contains $mname)
        if (-not ($isHandler -or $isAllowed)) {
          $bad += ($f + ':' + ($i + 1) + ' ' + $mname)
        }
      }
    }
  }
  $detail = 'count=' + $total + ' cap=' + $max
  if ($bad.Count -gt 0) { $detail = $detail + '; non-handler: ' + ($bad -join ', ') }
  Report 'async void within budget and handler-shaped' ($total -le $max -and $bad.Count -eq 0) $detail
}

function Test-ViewModelBoundary([string]$vmDir, [string[]]$forbiddenUsings, [string[]]$forbiddenTokens) {
  $csproj = Get-ChildItem -LiteralPath $vmDir -Filter '*.csproj' -ErrorAction SilentlyContinue | Select-Object -First 1
  if ($null -eq $csproj) { Report 'viewmodels boundary' $false ('no csproj under ' + $vmDir); return }
  $ok = $true
  $detail = ''
  $text = [System.IO.File]::ReadAllText($csproj.FullName)
  foreach ($t in $forbiddenTokens) {
    if ($text.Contains($t)) { $ok = $false; $detail = $detail + 'csproj token ' + $t + '; ' }
  }
  $sources = Get-ChildItem -LiteralPath $vmDir -Recurse -File -Filter '*.cs'
  foreach ($f in $sources) {
    $lines = [System.IO.File]::ReadAllLines($f.FullName)
    foreach ($line in $lines) {
      foreach ($u in $forbiddenUsings) {
        if ($line.TrimStart().StartsWith($u)) {
          $ok = $false
          $detail = $detail + $f.Name + ' uses "' + $u + '"; '
        }
      }
    }
  }
  if ($detail.Length -gt 200) { $detail = $detail.Substring(0, 200) }
  Report 'viewmodels boundary (no WinUI/WinRT/Windows SDK)' $ok $detail
}

# ---- main mode ----
if (-not $SelfTest) {
  $budgetPath = Join-Path $PSScriptRoot 'structure-budget.json'
  if (-not (Test-Path -LiteralPath $budgetPath)) {
    Write-Host 'TOOL_MISSING: structure-budget.json next to check-structure.ps1'
    exit 2
  }
  $b = Get-Content -LiteralPath $budgetPath -Raw | ConvertFrom-Json
  $repoRoot = Split-Path -Parent $PSScriptRoot

  $counted = Get-CountedFiles $repoRoot $b.countedRoots @('.cs', '.rs') $b.excludedDirNames $b.excludedFilePatterns
  $linesByFile = @{}
  $total = 0
  foreach ($f in $counted) {
    $n = Count-Lines $f.FullName
    $linesByFile[$f.FullName] = $n
    $total += $n
  }

  # 1. main file budget
  $mainPath = Join-Path $repoRoot ($b.mainFile.path -replace '/', '\')
  if (Test-Path -LiteralPath $mainPath) {
    Test-LineBudget ('main file ' + $b.mainFile.path) (Count-Lines $mainPath) $b.mainFile.maxLines
  } else {
    Report ('main file ' + $b.mainFile.path) $false 'missing'
  }

  # 2. production C# single-file budget (main file excluded, it has its own)
  $appsDir = Join-Path $repoRoot 'apps\windows'
  $worst = 0; $worstName = ''
  $allow = @()
  if ($b.production.allowlist) { $allow = @($b.production.allowlist | ForEach-Object { (Join-Path $repoRoot ($_ -replace '/', '\')) }) }
  foreach ($f in $counted) {
    if ($f.Extension -ne '.cs') { continue }
    if (-not $f.FullName.StartsWith($appsDir, [System.StringComparison]::OrdinalIgnoreCase)) { continue }
    if ($b.production.excludeMainFile -and $f.FullName -eq $mainPath) { continue }
    if ($allow -contains $f.FullName) { continue }
    $n = $linesByFile[$f.FullName]
    if ($n -ge $b.production.minLines -and $n -gt $worst) { $worst = $n; $worstName = $f.Name }
  }
  Report ('production C# single file (>= ' + $b.production.minLines + ' lines) within ' + $b.production.csharpMaxLines) ($worst -le $b.production.csharpMaxLines) ('worst=' + $worstName + ' ' + $worst)

  # 3. production Rust single-file budget (src trees only)
  $worst = 0; $worstName = ''
  foreach ($r in $b.production.rustSourceRoots) {
    $dir = Join-Path $repoRoot ($r -replace '/', '\')
    if (-not (Test-Path -LiteralPath $dir)) { continue }
    Get-ChildItem -LiteralPath $dir -Recurse -File -Filter '*.rs' -ErrorAction SilentlyContinue | ForEach-Object {
      $n = Count-Lines $_.FullName
      if ($n -ge $b.production.minLines -and $n -gt $worst) { $worst = $n; $worstName = $_.Name }
    }
  }
  Report ('production Rust single file (>= ' + $b.production.minLines + ' lines) within ' + $b.production.rustMaxLines) ($worst -le $b.production.rustMaxLines) ('worst=' + $worstName + ' ' + $worst)

  # 4. concentration: largest single file over the whole handwritten tree
  $max = 0; $maxName = ''
  foreach ($k in $linesByFile.Keys) {
    if ($linesByFile[$k] -gt $max) { $max = $linesByFile[$k]; $maxName = (Split-Path -Leaf $k) }
  }
  Test-Concentration $max $total $b.maxConcentrationPercent $maxName

  # 5. async void
  $csAll = @($counted | Where-Object { $_.Extension -eq '.cs' } | ForEach-Object { $_.FullName })
  Test-AsyncVoid $csAll $b.asyncVoid.max $b.asyncVoid.handlerPattern $b.asyncVoid.allowlist

  # 6. viewmodels boundary
  $vmDir = Join-Path $repoRoot ($b.viewModels.projectDir -replace '/', '\')
  Test-ViewModelBoundary $vmDir $b.viewModels.forbiddenUsings $b.viewModels.forbiddenPackageTokens

  if ($script:failures -gt 0) { Write-Host ('STRUCTURE BUDGET FAIL (' + $script:failures + ')'); exit 1 }
  Write-Host 'STRUCTURE BUDGET PASS'
  exit 0
}

# ---- self-test mode: every detector must go red on a synthetic violation ----
$tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('structure-selftest-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp | Out-Null
try {
  $tenLines = New-Object 'System.Collections.Generic.List[string]'
  1..10 | ForEach-Object { $tenLines.Add('// line') }
  $big = Join-Path $tmp 'big.cs'
  [System.IO.File]::WriteAllLines($big, $tenLines)

  Test-ExpectedRed 'selftest: line budget detects overrun (10 vs 5)' { Test-LineBudget 'selftest: inner (expect FAIL)' 10 5 }
  Test-LineBudget 'selftest: line budget accepts 10 vs 50' 10 50

  $badHandler = Join-Path $tmp 'bad.cs'
  [System.IO.File]::WriteAllLines($badHandler, [string[]]@('private async void Bad() { }'))
  Test-ExpectedRed 'selftest: non-handler async void detected' { Test-AsyncVoid @($badHandler) 5 '^[A-Za-z][A-Za-z0-9]*_\w+$' @() }

  $goodHandler = Join-Path $tmp 'good.cs'
  [System.IO.File]::WriteAllLines($goodHandler, [string[]]@('private async void Ok_Click() { }'))
  Test-AsyncVoid @($goodHandler) 5 '^[A-Za-z][A-Za-z0-9]*_\w+$' @()

  $vm = Join-Path $tmp 'vm'
  New-Item -ItemType Directory -Path $vm | Out-Null
  [System.IO.File]::WriteAllLines((Join-Path $vm 'bad.cs'), [string[]]@('using Microsoft.UI.Xaml;'))
  [System.IO.File]::WriteAllText((Join-Path $vm 'V.csproj'), '<Project Sdk="Microsoft.NET.Sdk" />')
  Test-ExpectedRed 'selftest: viewmodels boundary detects WinUI using' { Test-ViewModelBoundary $vm @('using Microsoft.UI', 'using Windows.', 'using WinRT') @('WindowsAppSDK') }

  Test-ExpectedRed 'selftest: concentration 20% vs cap 16%' { Test-Concentration 20 100 16 'synthetic.cs' }
  Test-Concentration 5 100 16 'synthetic.cs'
} finally {
  Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
}

if ($script:failures -gt 0) { Write-Host ('SELF-TEST FAIL (' + $script:failures + ')'); exit 1 }
Write-Host 'SELF-TEST PASS'
exit 0
