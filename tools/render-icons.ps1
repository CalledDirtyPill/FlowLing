[CmdletBinding()]
param(
    [string]$OutputDirectory
)

# Renders FlowLing.ico (app, installer, shortcuts) and Tray.ico from the floating ball's vector logo, so all
# three always match. The logo is centred on its rotation centre, the same point the ball spins around:
# the three-petal shape is 3-fold symmetric, so that point is its visual centre. Centring the bounding box
# instead made the icon look low (the lower lobes reach further out), and the previous hand-made icon had
# its lower lobes cut flat.

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest
Add-Type -AssemblyName PresentationCore, WindowsBase

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
if (!$OutputDirectory) { $OutputDirectory = Join-Path $repoRoot "src\FlowLing.App\Assets\Icons" }
$xaml = Get-Content -Raw (Join-Path $repoRoot "src\FlowLing.App\Windows\BallWindow.xaml")
$match = [regex]::Match($xaml, '<Geometry x:Key="IdleBallPetal">([^<]+)</Geometry>')
if (!$match.Success) { throw "IdleBallPetal geometry not found in BallWindow.xaml." }

# Same composition as BallWindow.xaml: petals at 0/120/240 degrees, then the swirl matrix into the
# 1024 canvas, whose centre (512, 512) is the rotation centre.
$logo = New-Object System.Windows.Media.GeometryGroup
foreach ($angle in 0, 120, 240) {
    $petal = [System.Windows.Media.Geometry]::Parse($match.Groups[1].Value).Clone()
    $transform = New-Object System.Windows.Media.TransformGroup
    $transform.Children.Add((New-Object System.Windows.Media.RotateTransform $angle, 469.483, 406.536))
    $transform.Children.Add((New-Object System.Windows.Media.MatrixTransform 1.073375, 0, 0, 1.073375, 8.0686, 75.6343))
    $petal.Transform = $transform
    $logo.Children.Add($petal)
}
$logo.Freeze()

$bounds = $logo.Bounds
$center = 512.0
$reach = [Math]::Max([Math]::Max($center - $bounds.Left, $bounds.Right - $center),
                     [Math]::Max($center - $bounds.Top, $bounds.Bottom - $center))
$brush = New-Object System.Windows.Media.SolidColorBrush ([System.Windows.Media.Color]::FromRgb(0x67, 0x67, 0x72))
$brush.Freeze()

function Render-Png([int]$size) {
    # Margin keeps the shape off the edge; small sizes use nearly the whole square to stay legible.
    $margin = [Math]::Max(0.5, $size * 0.05)
    $scale = ($size / 2.0 - $margin) / $reach
    $offset = $size / 2.0 - $center * $scale

    $visual = New-Object System.Windows.Media.DrawingVisual
    $context = $visual.RenderOpen()
    $context.PushTransform((New-Object System.Windows.Media.MatrixTransform $scale, 0, 0, $scale, $offset, $offset))
    $context.DrawGeometry($brush, $null, $logo)
    $context.Pop()
    $context.Close()

    $bitmap = New-Object System.Windows.Media.Imaging.RenderTargetBitmap $size, $size, 96, 96, ([System.Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = New-Object System.IO.MemoryStream
    $encoder.Save($stream)
    return ,$stream.ToArray()
}

function Write-Ico([string]$path, [int[]]$sizes) {
    $frames = foreach ($size in $sizes) { ,(Render-Png $size) }
    $stream = [IO.File]::Create($path)
    $writer = New-Object IO.BinaryWriter $stream
    try {
        $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
        $offset = 6 + 16 * $sizes.Count
        for ($i = 0; $i -lt $sizes.Count; $i++) {
            $dimension = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
            $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
            $writer.Write([byte]0); $writer.Write([byte]0)
            $writer.Write([uint16]1); $writer.Write([uint16]32)
            $writer.Write([uint32]$frames[$i].Length); $writer.Write([uint32]$offset)
            $offset += $frames[$i].Length
        }
        foreach ($frame in $frames) { $writer.Write($frame) }
    }
    finally {
        $writer.Dispose()
    }
    Write-Host "$path ($($sizes -join ', ') px)"
}

New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
# 20/40 and 30/36 cover 125%/150%/250% scaling for small and medium icons.
Write-Ico (Join-Path $OutputDirectory "FlowLing.ico") @(16, 20, 24, 30, 32, 36, 40, 48, 64, 72, 96, 128, 256)
Write-Ico (Join-Path $OutputDirectory "Tray.ico") @(16, 20, 24, 32, 40, 48, 64)
