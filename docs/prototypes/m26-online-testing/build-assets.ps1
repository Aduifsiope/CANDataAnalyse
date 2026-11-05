$ErrorActionPreference = 'Stop'
$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$assets = Join-Path $PSScriptRoot 'assets'
New-Item -ItemType Directory -Force -Path $assets | Out-Null
[xml]$xml = Get-Content -LiteralPath (Join-Path $root 'code/src/CanDataAnalyse.App/Resources/LucideIcons.xaml') -Raw
$icons = [ordered]@{}
foreach ($group in $xml.DocumentElement.ChildNodes) {
    if ($group.LocalName -ne 'GeometryGroup') { continue }
    $key = $group.GetAttribute('Key', 'http://schemas.microsoft.com/winfx/2006/xaml')
    $parts = foreach ($shape in $group.ChildNodes) {
        switch ($shape.LocalName) {
            'PathGeometry' { '<path d="' + [System.Security.SecurityElement]::Escape($shape.GetAttribute('Figures')) + '"/>' }
            'EllipseGeometry' {
                $point = $shape.GetAttribute('Center').Split(',')
                '<ellipse cx="' + $point[0] + '" cy="' + $point[1] + '" rx="' + $shape.GetAttribute('RadiusX') + '" ry="' + $shape.GetAttribute('RadiusY') + '"/>'
            }
            'RectangleGeometry' {
                $rect = $shape.GetAttribute('Rect').Split(',')
                '<rect x="' + $rect[0] + '" y="' + $rect[1] + '" width="' + $rect[2] + '" height="' + $rect[3] + '" rx="' + $shape.GetAttribute('RadiusX') + '"/>'
            }
        }
    }
    $icons[$key] = $parts -join ''
}
$json = $icons | ConvertTo-Json -Depth 4 -Compress
[System.IO.File]::WriteAllText((Join-Path $assets 'lucide-icons.js'), "// Generated from the project's Lucide geometry resource; see Lucide-LICENSE.txt.`nwindow.LUCIDE = $json;`n", [System.Text.UTF8Encoding]::new($false))
Copy-Item -LiteralPath (Join-Path $root 'code/src/CanDataAnalyse.App/Resources/Lucide-LICENSE.txt') -Destination (Join-Path $assets 'Lucide-LICENSE.txt')
Copy-Item -LiteralPath (Join-Path $root 'source/can-analyzer.ico') -Destination (Join-Path $assets 'can-analyzer.ico')
Write-Output "Generated $($icons.Count) existing Lucide icons."
