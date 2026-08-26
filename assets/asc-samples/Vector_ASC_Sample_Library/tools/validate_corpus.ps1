param(
    [string]$Root = (Split-Path -Parent $PSScriptRoot)
)

$ErrorActionPreference = 'Stop'
$failures = [System.Collections.Generic.List[string]]::new()

function Add-Failure([string]$Message) {
    $script:failures.Add($Message)
}

function Assert-Contains([string]$Path, [string]$Pattern, [string]$Label) {
    $text = [System.IO.File]::ReadAllText($Path) -replace "`r`n", "`n"
    if ($text -notmatch "(?m)$Pattern") {
        Add-Failure "$Label missing in $Path"
    }
}

function Assert-NotContains([string]$Path, [string]$Pattern, [string]$Label) {
    $text = [System.IO.File]::ReadAllText($Path) -replace "`r`n", "`n"
    if ($text -match "(?m)$Pattern") {
        Add-Failure "$Label unexpectedly present in $Path"
    }
}

function Test-Crlf([string]$Path) {
    $bytes = [System.IO.File]::ReadAllBytes($Path)
    for ($i = 0; $i -lt $bytes.Length; $i++) {
        if ($bytes[$i] -eq 10 -and ($i -eq 0 -or $bytes[$i - 1] -ne 13)) {
            Add-Failure "Lone LF found; ASC should use CRLF: $Path"
            return
        }
    }
}

function Test-SyntheticCanFdDataLength([string]$Path) {
    foreach ($line in [System.IO.File]::ReadAllLines($Path)) {
        if ($line -notmatch '^\s*\d+(?:\.\d+)?\s+CANFD\s+') { continue }
        if ($line -match '\sErrorFrame\s') { continue }
        $tokens = @($line.Trim() -split '\s+')
        if ($tokens.Count -lt 17) {
            Add-Failure "CAN FD line too short: $Path :: $line"
            continue
        }
        $dataLength = 0
        if (-not [int]::TryParse($tokens[8], [ref]$dataLength)) {
            Add-Failure "Cannot parse CAN FD DataLength token: $Path :: $line"
            continue
        }
        # 9 leading tokens through DataLength + payload + 8 fixed trailing fields.
        $expected = 9 + $dataLength + 8
        if ($tokens.Count -ne $expected) {
            Add-Failure "CAN FD token count mismatch (got $($tokens.Count), expected $expected): $Path"
        }
    }
}

$ascFiles = @(Get-ChildItem -LiteralPath $Root -Recurse -File -Filter '*.asc')
if ($ascFiles.Count -lt 22) {
    Add-Failure "Expected at least 22 ASC files; found $($ascFiles.Count)"
}

foreach ($file in $ascFiles) {
    $lines = [System.IO.File]::ReadAllLines($file.FullName)
    if ($lines.Count -lt 3) {
        Add-Failure "Too few lines: $($file.FullName)"
        continue
    }
    if ($lines[0] -notmatch '^date\s+') { Add-Failure "Missing date header: $($file.FullName)" }
    if ($lines[1] -notmatch '^base\s+(hex|dec)\s+timestamps\s+(absolute|relative)') {
        Add-Failure "Invalid base/timestamp header: $($file.FullName)"
    }
    if ($lines[2] -notmatch '^(no\s+)?internal events logged') {
        Add-Failure "Invalid internal-events header: $($file.FullName)"
    }
    Test-Crlf $file.FullName
}

$syntheticRoot = Join-Path $Root 'synthetic'
$syntheticFiles = @(Get-ChildItem -LiteralPath $syntheticRoot -Recurse -File -Filter '*.asc')
foreach ($file in $syntheticFiles) {
    Assert-Contains $file.FullName 'SYNTHETIC:' 'synthetic marker'
    Test-SyntheticCanFdDataLength $file.FullName
}

$pre7 = Join-Path $Root 'synthetic/by_version/pre-7.0/pre_7_0_classic_trigger.asc'
$v70 = Join-Path $Root 'synthetic/by_version/7.0/v7_0_version_header.asc'
$v71 = Join-Path $Root 'synthetic/by_version/7.1/v7_1_split_relative.asc'
$v72 = Join-Path $Root 'synthetic/by_version/7.2/v7_2_decimal_relative.asc'
$v75 = Join-Path $Root 'synthetic/by_version/7.5/v7_5_length_bitcount.asc'
$v80 = Join-Path $Root 'synthetic/by_version/8.0/v8_0_numeric_id.asc'
$v81 = Join-Path $Root 'synthetic/by_version/8.1/v8_1_canfd_brs.asc'
$v82 = Join-Path $Root 'synthetic/by_version/8.2/v8_2_millisecond_header.asc'
$v85 = Join-Path $Root 'synthetic/by_version/8.5/v8_5_iso_canfd_ext_timing_rtr.asc'
$v100 = Join-Path $Root 'synthetic/by_version/10.0/v10_0_trigger_condition.asc'

Assert-NotContains $pre7 '^// version ' 'version header'
Assert-Contains $v70 '^// version 7\.0\.0$' '7.0 version'
Assert-Contains $v71 '^// 60\.0000 previous log file:' 'split link'
Assert-Contains $v72 '^base dec timestamps relative$' 'decimal relative header'
Assert-Contains $v75 'Length = \d+ BitCount = \d+' '7.5 timing fields'
Assert-NotContains $v75 ' ID = ' '8.0 numeric-ID tail'
Assert-Contains $v80 ' ID = \d+' '8.0 numeric-ID tail'
Assert-Contains $v81 '\sCANFD\s+' '8.1 CAN FD record'
Assert-Contains $v81 '\sCANFD\s+\d+\s+Tx\s+\S+\s+1\s+0\s+' 'BRS=1 record'
Assert-Contains $v82 '^date .*\d{2}:\d{2}:\d{2}\.\d{3}\s' 'millisecond header time'
Assert-Contains $v85 '\sF\s+64\s+' '64-byte CAN FD record'
Assert-Contains $v85 '20011736 20010205' 'extended timing fields'
Assert-Contains $v85 '\sTx\s+r\s+8\s+Length' '8.5 RTR DLC'
Assert-Contains $v100 'TriggerEvent: TriggerBlock\[' 'trigger condition event'
Assert-NotContains $v100 '\slog trigger event' 'deprecated log trigger event'

$manifestPath = Join-Path $Root 'MANIFEST.csv'
if (-not (Test-Path -LiteralPath $manifestPath)) {
    Add-Failure 'MANIFEST.csv is missing'
} else {
    $manifest = @(Import-Csv -LiteralPath $manifestPath)
    if ($manifest.Count -ne $ascFiles.Count) {
        Add-Failure "Manifest rows ($($manifest.Count)) do not match ASC files ($($ascFiles.Count))"
    }
    foreach ($row in $manifest) {
        $listed = Join-Path $Root ($row.path -replace '/', [System.IO.Path]::DirectorySeparatorChar)
        if (-not (Test-Path -LiteralPath $listed)) {
            Add-Failure "Manifest path missing: $($row.path)"
        }
    }
}

if ($failures.Count -gt 0) {
    Write-Host "FAILED: $($failures.Count) problem(s)" -ForegroundColor Red
    $failures | ForEach-Object { Write-Host " - $_" }
    exit 1
}

Write-Host "PASS: $($ascFiles.Count) ASC files; $($syntheticFiles.Count) synthetic fixtures; manifest complete; CRLF verified." -ForegroundColor Green
