$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$assemblyPath = (Resolve-Path (Join-Path $PSScriptRoot '..\MonitorHop\bin\Release\net10.0-windows\MonitorHop.dll')).Path
$assembly = [System.Reflection.Assembly]::LoadFrom($assemblyPath)
$mover = $assembly.GetType('MonitorHop.MonitorMover', $true)
$method = $mover.GetMethods([System.Reflection.BindingFlags]'Static,NonPublic') |
    Where-Object { $_.Name -eq 'MapWindow' -and $_.GetParameters().Length -eq 4 } |
    Select-Object -First 1
if ($null -eq $method) { throw 'Four-argument window mapping method was not found.' }
$scaleForDpi = $mover.GetMethod('ScaleForDpi', [System.Reflection.BindingFlags]'Static,NonPublic')
$matchesPrevious = $mover.GetMethod('MatchesPreviousPosition', [System.Reflection.BindingFlags]'Static,NonPublic')
$fitToWorkArea = $mover.GetMethod('FitToWorkArea', [System.Reflection.BindingFlags]'Static,NonPublic')
if ($null -eq $scaleForDpi -or $null -eq $matchesPrevious -or $null -eq $fitToWorkArea) {
    throw 'DPI scaling or return-trip geometry method was not found.'
}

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

# A high-DPI laptop needs more physical pixels to keep the window readable.
$laptopArea = [System.Drawing.Size]::new(1920, 1040)
$desktopWindow = [System.Drawing.Size]::new(1000, 600)
$laptopSize = [System.Drawing.Size]$scaleForDpi.Invoke($null, @($desktopWindow, [uint32]96, [uint32]144, $laptopArea))
if ($laptopSize -ne [System.Drawing.Size]::new(1500, 900)) {
    throw "The window was not enlarged for the laptop display scale: $laptopSize"
}
$wideWindow = [System.Drawing.Size]::new(2200, 1100)
$fillingSize = [System.Drawing.Size]$scaleForDpi.Invoke($null, @($wideWindow, [uint32]96, [uint32]144, $laptopArea))
if ($fillingSize -ne $laptopArea) {
    throw "A wide window did not fill the laptop work area: $fillingSize"
}
$normalSize = [System.Drawing.Size]$scaleForDpi.Invoke($null, @($desktopWindow, [uint32]96, [uint32]96, $laptopArea))
if ($normalSize -ne $desktopWindow) { throw 'An unchanged DPI altered the window size.' }

$nearby = [System.Drawing.Rectangle]::new($moved.X + 3, $moved.Y - 2, $moved.Width, $moved.Height)
$userResized = [System.Drawing.Rectangle]::new($moved.X, $moved.Y, $moved.Width + 40, $moved.Height)
if (-not $matchesPrevious.Invoke($null, @($nearby, $moved)) -or
    $matchesPrevious.Invoke($null, @($userResized, $moved))) {
    throw 'A user-resized window would incorrectly restore an old size.'
}
$oldDesktopRect = [System.Drawing.Rectangle]::new(200, 100, 1500, 900)
$resizedDesktop = [System.Drawing.Rectangle]::new(0, 0, 1280, 720)
$restored = [System.Drawing.Rectangle]$fitToWorkArea.Invoke($null, @($oldDesktopRect, $primary))
$clamped = [System.Drawing.Rectangle]$fitToWorkArea.Invoke($null, @($oldDesktopRect, $resizedDesktop))
if ($restored -ne $oldDesktopRect -or -not $resizedDesktop.Contains($clamped)) {
    throw 'The return trip did not restore or safely fit the original window.'
}

Write-Output 'Window geometry checks passed.'
