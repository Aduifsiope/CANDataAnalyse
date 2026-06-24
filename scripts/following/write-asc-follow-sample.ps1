param(
    [string]$OutputPath = "$PSScriptRoot\..\..\output\follow-sample.asc",
    [int]$DelayMilliseconds = 1000,
    [int]$TotalRows = 300,
    [double]$TimestampStepSeconds = 1
)

$directory = Split-Path -Parent $OutputPath
if (-not (Test-Path $directory)) {
    New-Item -ItemType Directory -Path $directory | Out-Null
}

$resolvedOutputPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
Write-Host "Writing ASC follow sample to: $resolvedOutputPath"

$encoding = New-Object System.Text.UTF8Encoding($false)
$stream = [System.IO.File]::Open(
    $OutputPath,
    [System.IO.FileMode]::Create,
    [System.IO.FileAccess]::Write,
    [System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete)
$writer = New-Object System.IO.StreamWriter($stream, $encoding)

try {
    $writer.WriteLine("date Mon Aug 18 05:37:40 PM 2025")
    $writer.WriteLine("base hex timestamps absolute")
    $writer.WriteLine("0.000000 1 100 Rx d 1 00")
    $writer.WriteLine(("{0:0.000000} 1 100 Rx d 1 0A" -f $TimestampStepSeconds))
    $writer.Flush()

    for ($index = 2; $index -lt $TotalRows; $index++) {
        $timestamp = "{0:0.000000}" -f ($index * $TimestampStepSeconds)
        $value = "{0:X2}" -f ($index % 256)
        $writer.WriteLine("$timestamp 1 100 Rx d 1 $value")
        $writer.Flush()
        if (($index % 10) -eq 0) {
            Write-Host "ASC rows written: $($index + 1)"
        }

        Start-Sleep -Milliseconds $DelayMilliseconds
    }

    Write-Host "ASC follow sample complete: $resolvedOutputPath"
}
finally {
    $writer.Dispose()
    $stream.Dispose()
}
