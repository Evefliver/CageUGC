param(
    [Parameter(Mandatory = $true)][string]$ImagePath,
    [Parameter(Mandatory = $true)][int]$Left,
    [Parameter(Mandatory = $true)][int]$Top,
    [Parameter(Mandatory = $true)][int]$Width,
    [Parameter(Mandatory = $true)][int]$Height,
    [ValidateSet('zh-Hans-CN','en-US')][string]$Language = 'zh-Hans-CN',
    [ValidateRange(0,6)][int]$Scale = 0
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
Add-Type -AssemblyName System.Runtime.WindowsRuntime
Add-Type -AssemblyName System.Drawing

$null = [Windows.Graphics.Imaging.BitmapDecoder, Windows.Graphics.Imaging, ContentType=WindowsRuntime]
$null = [Windows.Graphics.Imaging.SoftwareBitmap, Windows.Graphics.Imaging, ContentType=WindowsRuntime]
$null = [Windows.Media.Ocr.OcrEngine, Windows.Media.Ocr, ContentType=WindowsRuntime]
$null = [Windows.Globalization.Language, Windows.Globalization, ContentType=WindowsRuntime]
$asTaskMethod = [System.WindowsRuntimeSystemExtensions].GetMethods() |
    Where-Object { $_.Name -eq 'AsTask' -and $_.IsGenericMethod -and $_.GetParameters().Count -eq 1 -and
        $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' } |
    Select-Object -First 1

function Wait-WinRt($Operation, [Type]$ResultType) {
    $task = $asTaskMethod.MakeGenericMethod($ResultType).Invoke($null, @($Operation))
    $task.GetAwaiter().GetResult()
}

if ($Width -lt 12 -or $Height -lt 12 -or $Width -gt 1800 -or $Height -gt 1800 -or $Left -lt 0 -or $Top -lt 0) {
    throw 'OCR 取图范围无效。'
}

$png = [IO.MemoryStream]::new()
try {
    $source = [Drawing.Bitmap]::new($ImagePath)
    try {
        if ($Left + $Width -gt $source.Width -or $Top + $Height -gt $source.Height) { throw 'OCR 取图超出原始画面。' }
        if ($Scale -eq 0) { $Scale = if ($Language -eq 'en-US' -and $Width -le 250 -and $Height -le 60) { 4 } else { 2 } }
        $crop = [Drawing.Bitmap]::new($Width * $scale, $Height * $scale)
        try {
            $graphics = [Drawing.Graphics]::FromImage($crop)
            try {
                $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                $destination = [Drawing.Rectangle]::new(0, 0, $crop.Width, $crop.Height)
                $sourceRect = [Drawing.Rectangle]::new($Left, $Top, $Width, $Height)
                $graphics.DrawImage($source, $destination, $sourceRect, [Drawing.GraphicsUnit]::Pixel)
            } finally { $graphics.Dispose() }
            $crop.Save($png, [Drawing.Imaging.ImageFormat]::Png)
        } finally { $crop.Dispose() }
    } finally { $source.Dispose() }

    $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage([Windows.Globalization.Language]::new($Language))
    if ($null -eq $engine) { throw "Windows OCR 识别语言未安装：$Language" }
    $png.Position = 0
    $stream = [IO.WindowsRuntimeStreamExtensions]::AsRandomAccessStream($png)
    try {
        $decoder = Wait-WinRt ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
        $bitmap = Wait-WinRt ($decoder.GetSoftwareBitmapAsync([Windows.Graphics.Imaging.BitmapPixelFormat]::Bgra8,
            [Windows.Graphics.Imaging.BitmapAlphaMode]::Ignore)) ([Windows.Graphics.Imaging.SoftwareBitmap])
        try {
            $result = Wait-WinRt ($engine.RecognizeAsync($bitmap)) ([Windows.Media.Ocr.OcrResult])
            $lines = @($result.Lines | ForEach-Object {
                $words = @($_.Words | ForEach-Object {
                    $rect = $_.BoundingRect
                    [pscustomobject]@{ text=$_.Text; left=$Left + $rect.X / $scale; top=$Top + $rect.Y / $scale;
                        width=$rect.Width / $scale; height=$rect.Height / $scale }
                })
                [pscustomobject]@{ text=$_.Text; words=$words }
            })
            [pscustomobject]@{ text=$result.Text; lines=$lines } | ConvertTo-Json -Depth 6 -Compress
        } finally { $bitmap.Dispose() }
    } finally { $stream.Dispose() }
} finally {
    $png.Dispose()
}
