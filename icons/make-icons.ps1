# Renders the SVG files in this folder into app.ico and the four tray icons:
# for a light and a dark taskbar, each also with gray arrows for while the program is paused.
# Run it after changing an SVG, and then install.ps1.
#
#   .\icons\make-icons.ps1
#
# It reads only what the drawings use: rect, path, g with a translation, and gradients in the units of
# the viewBox. It stops at anything else.

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase

$invariant = [Globalization.CultureInfo]::InvariantCulture

function Get-Number($node, [string]$name, [double]$default = 0) {
    $text = $node.GetAttribute($name)
    if ($text) { [double]::Parse($text, $invariant) } else { $default }
}

function Get-Color([string]$text, [double]$opacity) {
    $color = [Windows.Media.ColorConverter]::ConvertFromString($text)
    $color.A = [byte][Math]::Round(255 * $opacity)
    $color
}

function Get-Brush($node, [string]$name, $gradients) {
    $text = $node.GetAttribute($name)
    if (-not $text -or $text -eq 'none') { return $null }
    if ($text -match '^url\(#(.+)\)$') { return $gradients[$Matches[1]] }
    [Windows.Media.SolidColorBrush]::new((Get-Color $text (Get-Number $node "$name-opacity" 1)))
}

function Read-Gradient($node) {
    if ($node.LocalName -eq 'linearGradient') {
        $brush = [Windows.Media.LinearGradientBrush]::new()
        $brush.StartPoint = [Windows.Point]::new((Get-Number $node x1), (Get-Number $node y1))
        $brush.EndPoint = [Windows.Point]::new((Get-Number $node x2), (Get-Number $node y2))
    } elseif ($node.LocalName -eq 'radialGradient') {
        $brush = [Windows.Media.RadialGradientBrush]::new()
        $brush.Center = $brush.GradientOrigin = [Windows.Point]::new((Get-Number $node cx), (Get-Number $node cy))
        $brush.RadiusX = $brush.RadiusY = Get-Number $node r
    } else { throw "Unknown element in defs: $($node.LocalName)" }
    $brush.MappingMode = 'Absolute'
    foreach ($stop in $node.ChildNodes) {
        $color = Get-Color $stop.GetAttribute('stop-color') (Get-Number $stop 'stop-opacity' 1)
        $brush.GradientStops.Add([Windows.Media.GradientStop]::new($color, (Get-Number $stop offset)))
    }
    $brush
}

function Add-Shapes($parent, $context, $gradients) {
    foreach ($node in $parent.ChildNodes) {
        if ($node.NodeType -ne 'Element' -or $node.LocalName -eq 'title') { continue }
        if ($node.LocalName -eq 'defs') {
            foreach ($gradient in $node.ChildNodes) { $gradients[$gradient.GetAttribute('id')] = Read-Gradient $gradient }
            continue
        }
        $moved = $node.GetAttribute('transform')
        if ($moved) {
            if ($moved -notmatch '^translate\((-?[\d.]+) (-?[\d.]+)\)$') { throw "Unknown transform: $moved" }
            $context.PushTransform([Windows.Media.TranslateTransform]::new([double]$Matches[1], [double]$Matches[2]))
        }
        if ($node.LocalName -eq 'g') {
            Add-Shapes $node $context $gradients
        } else {
            if ($node.LocalName -eq 'rect') {
                $rect = [Windows.Rect]::new((Get-Number $node x), (Get-Number $node y), (Get-Number $node width), (Get-Number $node height))
                $geometry = [Windows.Media.RectangleGeometry]::new($rect, (Get-Number $node rx), (Get-Number $node rx))
            } elseif ($node.LocalName -eq 'path') {
                $rule = if ($node.GetAttribute('fill-rule') -eq 'evenodd') { 'F0 ' } else { 'F1 ' }
                $geometry = [Windows.Media.Geometry]::Parse($rule + $node.GetAttribute('d'))
            } else { throw "Unknown element: $($node.LocalName)" }

            $pen = $null
            $stroke = Get-Brush $node stroke $gradients
            if ($stroke) {
                $pen = [Windows.Media.Pen]::new($stroke, (Get-Number $node 'stroke-width' 1))
                if ($node.GetAttribute('stroke-linecap') -eq 'round') { $pen.StartLineCap = $pen.EndLineCap = 'Round' }
                if ($node.GetAttribute('stroke-linejoin') -eq 'round') { $pen.LineJoin = 'Round' }
            }
            $context.DrawGeometry((Get-Brush $node fill $gradients), $pen, $geometry)
        }
        if ($moved) { $context.Pop() }
    }
}

# The drawing as a PNG file in memory.
function Get-Png([string]$file, [int]$size, [hashtable]$colors) {
    $text = [IO.File]::ReadAllText((Join-Path $PSScriptRoot $file))
    foreach ($color in $colors.Keys) { $text = $text.Replace($color, $colors[$color]) }
    $svg = ([xml]$text).DocumentElement
    $scale = $size / [double]$svg.GetAttribute('viewBox').Split(' ')[2]

    $visual = [Windows.Media.DrawingVisual]::new()
    $context = $visual.RenderOpen()
    $context.PushTransform([Windows.Media.ScaleTransform]::new($scale, $scale))
    Add-Shapes $svg $context @{}
    $context.Close()
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size, $size, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.MemoryStream]::new()
    $encoder.Save($stream)
    , $stream.ToArray()
}

# $drawings: size in pixels -> SVG file
function Write-Icon([string]$name, $drawings, [hashtable]$colors = @{}) {
    $images = foreach ($size in $drawings.Keys) { @{ Size = $size; Png = Get-Png $drawings[$size] $size $colors } }
    $stream = [IO.MemoryStream]::new()
    $writer = [IO.BinaryWriter]::new($stream)
    foreach ($value in 0, 1, $images.Count) { $writer.Write([uint16]$value) }
    $offset = 6 + 16 * $images.Count
    foreach ($image in $images) {
        $side = [byte]($image.Size % 256) # 0 stands for 256.
        foreach ($value in $side, $side, 0, 0) { $writer.Write([byte]$value) }
        foreach ($value in 1, 32) { $writer.Write([uint16]$value) }
        foreach ($value in $image.Png.Length, $offset) { $writer.Write([uint32]$value) }
        $offset += $image.Png.Length
    }
    foreach ($image in $images) { $writer.Write([byte[]]$image.Png) }
    [IO.File]::WriteAllBytes((Join-Path $PSScriptRoot $name), $stream.ToArray())
    Write-Host "$name`: $($drawings.Keys -join ', ') px"
}

$app = [ordered]@{}
foreach ($size in 16, 20) { $app["$size"] = 'app-icon-16.svg' }
foreach ($size in 24, 32, 40, 48) { $app["$size"] = 'app-icon-small.svg' }
foreach ($size in 64, 128, 256) { $app["$size"] = 'app-icon.svg' }
$tray = [ordered]@{}
foreach ($size in 16, 20, 24, 32, 40, 48) { $tray["$size"] = 'tray.svg' }

Write-Icon app.ico $app
Write-Icon tray.ico $tray
Write-Icon tray-paused.ico $tray @{ '#16A34A' = '#949494'; '#1670D0' = '#949494' }
Write-Icon tray-dark.ico $tray @{ '#000000' = '#FFFFFF'; '#16A34A' = '#4ADE80'; '#1670D0' = '#60B5FF' }
Write-Icon tray-dark-paused.ico $tray @{ '#000000' = '#FFFFFF'; '#16A34A' = '#8A8A8A'; '#1670D0' = '#8A8A8A' }
