$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '../../../assets/protocol-tests/greenway-m24/Greenway_Matrix_Protocol.dbc'
$messages = [System.Collections.Generic.List[object]]::new()
$lookup = @{}
$current = $null
# Prototype-only extraction of this repository DBC, not a replacement for the production parser.
foreach ($line in Get-Content -LiteralPath $source) {
    if ($line -match '^BO_ (\d+) (\w+): (\d+) (\w+)') {
        $current = [ordered]@{ id = [int]$Matches[1]; hex = ('0x{0:X}' -f [int]$Matches[1]); name = $Matches[2]; bytes = [int]$Matches[3]; node = $Matches[4]; cycle = $null; signals = [System.Collections.Generic.List[object]]::new() }
        $lookup[[string]$current.id] = $current
        $messages.Add($current)
    } elseif ($line -match '^\s+SG_ (\w+)\s*:\s*(\d+)\|(\d+)@(\d)([+-])\s+\(([^,]+),([^\)]+)\)\s+\[([^|]+)\|([^\]]+)\]\s+"([^"]*)"') {
        $current.signals.Add([ordered]@{ key = "$($current.id):$($Matches[1])"; name = $Matches[1]; start = [int]$Matches[2]; length = [int]$Matches[3]; endian = $Matches[4]; signed = ($Matches[5] -eq '-'); factor = $Matches[6]; offset = $Matches[7]; min = $Matches[8]; max = $Matches[9]; unit = $Matches[10]; values = @() })
    } elseif ($line -match '^BA_ "GenMsgCycleTime" BO_ (\d+) (\d+);') {
        $lookup[$Matches[1]].cycle = [int]$Matches[2]
    } elseif ($line -match '^VAL_ (\d+) (\w+) (.*);') {
        $message = $lookup[$Matches[1]]
        $name = $Matches[2]
        $pairs = [regex]::Matches($Matches[3], '(-?\d+) "([^"]*)"')
        $signal = $message.signals | Where-Object { $_.name -eq $name }
        if ($signal) { $signal.values = @($pairs | ForEach-Object { [ordered]@{ raw = $_.Groups[1].Value; text = $_.Groups[2].Value } }) }
    }
}
$data = [ordered]@{ file = 'Greenway_Matrix_Protocol.dbc'; messages = @($messages.ToArray()) }
$folder = Join-Path $PSScriptRoot 'assets'
New-Item -ItemType Directory -Force -Path $folder | Out-Null
$json = ConvertTo-Json -InputObject $data -Depth 15 -Compress
[IO.File]::WriteAllText((Join-Path $folder 'dbc-data.js'), "window.DBC_DATA = $json;", [Text.UTF8Encoding]::new($false))
Write-Output ("Generated {0} messages, {1} signals." -f $messages.Count, ($messages | ForEach-Object { $_.signals.Count } | Measure-Object -Sum).Sum)
