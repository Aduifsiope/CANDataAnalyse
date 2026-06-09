param(
    [string]$OutputDirectory = (
        Join-Path $PSScriptRoot '..\assets\chart-samples'
    )
)

$outputPath = [System.IO.Path]::GetFullPath($OutputDirectory)
[System.IO.Directory]::CreateDirectory($outputPath) | Out-Null
$utf8 = [System.Text.UTF8Encoding]::new($false)

$dbc = @'
VERSION ""
NS_ :
BS_:
BU_: ECU
VAL_TABLE_ DriveState 0 "Off" 1 "Ready" 2 "Fault";
BO_ 291 ValidationMessage: 8 ECU
 SG_ VehicleSpeed : 0|16@1+ (0.1,0) [0|6553.5] "km/h" ECU
 SG_ CoolantTemperature : 16|8@1+ (1,-40) [-40|215] "degC" ECU
 SG_ DriveState : 24|8@1+ (1,0) [0|2] "" ECU
'@

$asc = @'
date Sun Jun 08 10:00:00 AM 2026
base hex timestamps absolute
Begin Triggerblock
 10.000000 1 123 Rx d 8 00 00 3C 00 00 00 00 00
 10.500000 1 123 Rx d 8 7B 00 3D 01 00 00 00 00
 11.000000 1 123 Rx d 8 FF 00 3E 01 00 00 00 00
 14.000000 1 123 Rx d 8 90 01 46 02 00 00 00 00
 15.000000 1 123 Rx d 8 C8 00 41 00 00 00 00 00
End TriggerBlock
'@

$csv = @'
Timestamp,Channel,Id,Direction,Format,Kind,Dlc,Data
10.000000,1,123,Rx,Standard,Data,8,00 00 3C 00 00 00 00 00
10.500000,1,123,Rx,Standard,Data,8,7B 00 3D 01 00 00 00 00
11.000000,1,123,Rx,Standard,Data,8,FF 00 3E 01 00 00 00 00
14.000000,1,123,Rx,Standard,Data,8,90 01 46 02 00 00 00 00
15.000000,1,123,Rx,Standard,Data,8,C8 00 41 00 00 00 00 00
'@

$template = @'
{
  "Name": "Chart validation sample",
  "Encoding": "Utf8",
  "Delimiter": ",",
  "HeaderRowCount": 1,
  "Columns": {
    "Timestamp": 1,
    "CanId": 3,
    "Dlc": 7,
    "Data": 8,
    "DataColumns": null,
    "Channel": 2,
    "Direction": 4,
    "FrameFormat": 5,
    "FrameKind": 6
  },
  "TimestampFormat": "RelativeNumber",
  "CanIdFormat": "Hexadecimal",
  "DlcFormat": "DecimalOrHexadecimal",
  "DataFormat": "SingleColumnHexBytes",
  "TimeUnit": "Seconds",
  "TimestampPattern": null
}
'@

$expected = @'
{
  "relativeTimesSeconds": [0, 0.5, 1, 4, 5],
  "signals": {
    "VehicleSpeed": {
      "unit": "km/h",
      "values": [0, 12.3, 25.5, 40, 20]
    },
    "CoolantTemperature": {
      "unit": "degC",
      "values": [20, 21, 22, 30, 25]
    },
    "DriveState": {
      "unit": "",
      "values": [0, 1, 1, 2, 0],
      "valueTable": {
        "0": "Off",
        "1": "Ready",
        "2": "Fault"
      }
    }
  }
}
'@

$files = @{
    'chart-sample.dbc' = $dbc
    'chart-sample.asc' = $asc
    'chart-sample.csv' = $csv
    'chart-sample.cantemplate.json' = $template
    'chart-sample.expected.json' = $expected
}

foreach ($entry in $files.GetEnumerator()) {
    $path = Join-Path $outputPath $entry.Key
    $content = $entry.Value.TrimStart().Replace("`r`n", "`n").Replace("`r", "`n") + "`n"
    [System.IO.File]::WriteAllText(
        $path,
        $content,
        $utf8)
    Write-Host "Generated $path"
}
