param([Parameter(Mandatory)][string] $Product)

$ErrorActionPreference = 'Stop'
$utf8 = New-Object System.Text.UTF8Encoding($false)
[Console]::InputEncoding = $utf8
[Console]::OutputEncoding = $utf8

$assemblies = @('System','System.Core','System.Drawing','System.Windows.Forms','WindowsBase',
                'UIAutomationClient','UIAutomationTypes','System.Web','System.Web.Extensions')
$references = foreach ($name in $assemblies) {
    Add-Type -AssemblyName $name
    [AppDomain]::CurrentDomain.GetAssemblies() |
        Where-Object { $_.GetName().Name -eq $name } |
        Select-Object -First 1 -ExpandProperty Location
}
Add-Type -Path @((Join-Path $PSScriptRoot 'Windows.cs'), (Join-Path $PSScriptRoot 'Takeover.cs'),
                 (Join-Path $PSScriptRoot 'Desktop.cs')) -ReferencedAssemblies $references
Add-Type -AssemblyName System.Runtime.WindowsRuntime

function Wait-Result($operation, [Type] $resultType) {
    if (!$script:AsTask) {
        $script:AsTask = [System.WindowsRuntimeSystemExtensions].GetMethods() |
            Where-Object {
                $_.Name -eq 'AsTask' -and $_.IsGenericMethodDefinition -and
                $_.GetParameters().Length -eq 1 -and
                $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'
            } | Select-Object -First 1
    }
    $task = $script:AsTask.MakeGenericMethod($resultType).Invoke($null, @($operation))
    $task.GetAwaiter().GetResult()
}

function Get-WindowTextFromImage($snapshot, $settings) {
    $null = [Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType = WindowsRuntime]
    $null = [Windows.Media.Ocr.OcrResult, Windows.Foundation, ContentType = WindowsRuntime]
    $null = [Windows.Storage.Streams.InMemoryRandomAccessStream, Windows.Storage.Streams, ContentType = WindowsRuntime]
    $null = [Windows.Storage.Streams.DataWriter, Windows.Storage.Streams, ContentType = WindowsRuntime]
    $null = [Windows.Graphics.Imaging.BitmapDecoder, Windows.Graphics.Imaging, ContentType = WindowsRuntime]
    $null = [Windows.Graphics.Imaging.SoftwareBitmap, Windows.Graphics.Imaging, ContentType = WindowsRuntime]
    $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
    if ($settings.language) {
        $null = [Windows.Globalization.Language, Windows.Globalization, ContentType = WindowsRuntime]
        $language = New-Object Windows.Globalization.Language($settings.language)
        $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage($language)
    }
    if (!$engine) { throw 'OCR_LANGUAGE_UNAVAILABLE' }
    $image = $snapshot.screenshot
    $pixelsToScreenX = $image.bounds.width / $image.width
    $pixelsToScreenY = $image.bounds.height / $image.height
    $stream = New-Object Windows.Storage.Streams.InMemoryRandomAccessStream
    try {
        $writer = New-Object Windows.Storage.Streams.DataWriter($stream)
        try {
            $writer.WriteBytes([Convert]::FromBase64String($image.base64))
            $null = Wait-Result ($writer.StoreAsync()) ([uint32])
            $null = $writer.DetachStream()
        } finally { $writer.Dispose() }
        $stream.Seek(0)
        $decoder = Wait-Result ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
        $pixels = Wait-Result ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
        try { $read = Wait-Result ($engine.RecognizeAsync($pixels)) ([Windows.Media.Ocr.OcrResult]) }
        finally { $pixels.Dispose() }
    } finally { $stream.Dispose() }

    $lines = @(
        foreach ($line in $read.Lines) {
            $words = @(
                foreach ($word in $line.Words) {
                    $rect = $word.BoundingRect
                    [pscustomobject]@{
                        text = $word.Text
                        x = [int][Math]::Round($image.bounds.x + ($rect.X + $rect.Width / 2) * $pixelsToScreenX)
                        y = [int][Math]::Round($image.bounds.y + ($rect.Y + $rect.Height / 2) * $pixelsToScreenY)
                        bounds = @{
                            x = [int][Math]::Round($image.bounds.x + $rect.X * $pixelsToScreenX)
                            y = [int][Math]::Round($image.bounds.y + $rect.Y * $pixelsToScreenY)
                            width = [int][Math]::Round($rect.Width * $pixelsToScreenX)
                            height = [int][Math]::Round($rect.Height * $pixelsToScreenY)
                        }
                    }
                }
            )
            [pscustomobject]@{ text = $line.Text; words = $words }
        }
    )
    $matched = @($lines | Where-Object { !$settings.query -or $_.text.IndexOf($settings.query, [StringComparison]::OrdinalIgnoreCase) -ge 0 })
    $result = @{ ok = $true; window = $snapshot.window; text = $read.Text; lines = $lines; matched = $matched }
    if ($settings.includeScreenshot) { $result.screenshot = $image }
    return $result
}

try {
    while ($null -ne ($line = [Console]::ReadLine())) {
        try {
            $request = ConvertFrom-Json -InputObject $line
            $arguments = ConvertTo-Json -InputObject $request.args -Depth 28 -Compress
            $payload = [DesktopBridge.Desktop]::Execute($request.action, $arguments, $Product)
            if ($request.action -eq 'ocr') {
                $snapshot = ConvertFrom-Json -InputObject $payload
                if ($snapshot.ok) {
                    $recognized = Get-WindowTextFromImage $snapshot $request.args
                    $payload = ConvertTo-Json -InputObject $recognized -Depth 24 -Compress
                }
            }
            [Console]::WriteLine($payload)
        } catch {
            $failure = ConvertTo-Json -InputObject @{ ok = $false; error = $_.Exception.Message } -Compress
            [Console]::WriteLine($failure)
        }
    }
} finally {
    [DesktopBridge.Desktop]::Close()
}
