$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$assemblyPath = (Resolve-Path (Join-Path $PSScriptRoot '..\MonitorHop\bin\Release\net10.0-windows\MonitorHop.dll')).Path
$assembly = [System.Reflection.Assembly]::LoadFrom($assemblyPath)
$mover = $assembly.GetType('MonitorHop.MonitorMover', $true)
$method = $mover.GetMethods([System.Reflection.BindingFlags]'Static,NonPublic') |
    Where-Object { $_.Name -eq 'MapWindow' -and $_.GetParameters().Length -eq 4 } |
    Select-Object -First 1
if ($null -eq $method) { throw 'Four-argument window mapping method was not found.' }

function Map-Window($window, $source, $target, $size) {
    [System.Drawing.Rectangle]$method.Invoke($null, @($window, $source, $target, $size))
}

$primary = [System.Drawing.Rectangle]::new(0, 0, 2560, 1392)
$offsetSecondary = [System.Drawing.Rectangle]::new(-1920, 1067, 1920, 1020)
$original = [System.Drawing.Rectangle]::new(1562, 685, 323, 534)

# The destination app can choose a different size after a cross-monitor DPI change.
$changedSize = [System.Drawing.Size]::new(325, 534)
$moved = Map-Window $original $primary $offsetSecondary $changedSize
if (-not $offsetSecondary.Contains($moved) -or $moved.Size -ne $changedSize) {
    throw "The DPI-adjusted window is outside the destination work area: $moved"
}
$returned = Map-Window $moved $offsetSecondary $primary $original.Size
if ([Math]::Abs($returned.X - $original.X) -gt 2 -or
    [Math]::Abs($returned.Y - $original.Y) -gt 2) {
    throw "A round trip changed the window position: $original -> $moved -> $returned"
}

$oversized = [System.Drawing.Rectangle]::new(100, 100, 2300, 1200)
$smallTarget = [System.Drawing.Rectangle]::new(-1200, -300, 800, 600)
$fitted = Map-Window $oversized $primary $smallTarget $oversized.Size
if (-not $smallTarget.Contains($fitted) -or $fitted.Size -ne $smallTarget.Size) {
    throw "An oversized window was not fitted to the destination: $fitted"
}

Write-Output 'Window geometry checks passed.'
