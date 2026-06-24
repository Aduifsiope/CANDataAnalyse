param(
    [string]$OutputPath = "$PSScriptRoot\..\..\output\follow-sample.csv",
    [int]$DelayMilliseconds = 1000,
    [int]$TotalRows = 300,
    [double]$TimestampStepSeconds = 1
)

$directory = Split-Path -Parent $OutputPath
if (-not (Test-Path $directory)) {
    New-Item -ItemType Directory -Path $directory | Out-Null
}

$resolvedOutputPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
Write-Host "Writing CSV follow sample to: $resolvedOutputPath"

$encoding = New-Object System.Text.UTF8Encoding($false)
$stream = [System.IO.File]::Open(
    $OutputPath,
    [System.IO.FileMode]::Create,
    [System.IO.FileAccess]::Write,
    [System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete)
$writer = New-Object System.IO.StreamWriter($stream, $encoding)

try {
    $writer.WriteLine("Index,Direction,Timestamp,ID,FrameFormat,FrameKind,DLC,Data")
    $baseTime = [TimeSpan]::Parse("13:01:27")
    $firstTime = $baseTime
    $secondTime = $baseTime.Add([TimeSpan]::FromSeconds($TimestampStepSeconds))
    $writer.WriteLine("1,Rx,$($firstTime.ToString('hh\:mm\:ss\.fff')).0,0x00000100,Standard,Data,0x01,00")
    $writer.WriteLine("2,Rx,$($secondTime.ToString('hh\:mm\:ss\.fff')).0,0x00000100,Standard,Data,0x01,0A")
    $writer.Flush()

    for ($index = 3; $index -lt $TotalRows; $index++) {
        $timestamp = $baseTime.Add([TimeSpan]::FromSeconds(($index - 1) * $TimestampStepSeconds))
        $timestampText = $timestamp.ToString("hh\:mm\:ss\.fff")
        $value = "{0:X2}" -f ($index % 256)
        if ($index -eq 20) {
            $writer.Write("$index,Rx,$timestampText.0,0x00000100,Standard,Data,0x01")
            $writer.Flush()
            Start-Sleep -Milliseconds $DelayMilliseconds
            $writer.WriteLine(",$value")
        }
        else {
            $writer.WriteLine("$index,Rx,$timestampText.0,0x00000100,Standard,Data,0x01,$value")
        }

        $writer.Flush()
        if (($index % 10) -eq 0) {
            Write-Host "CSV rows written: $index"
        }

        Start-Sleep -Milliseconds $DelayMilliseconds
    }

    Write-Host "CSV follow sample complete: $resolvedOutputPath"
}
finally {
    $writer.Dispose()
    $stream.Dispose()
}
