# Generates the spoken test phrases used by tools/Buddy.LiveCheck with the built-in Windows speech synthesizer.
# Output: 16 kHz, 16-bit mono WAV files in demo-audio/. Run with Windows PowerShell 5.1 (System.Speech is .NET Framework).
param([string]$OutDir = (Join-Path $PSScriptRoot "..\demo-audio"))

Add-Type -AssemblyName System.Speech
New-Item -ItemType Directory -Force $OutDir | Out-Null
$phrases = [ordered]@{
    "01-my-name-is-tousif"  = "My name is Tousif."
    "02-what-is-my-name"    = "What is my name?"
    "03-call-me-mohammed"   = "Actually, call me Mohammed from now on."
    "04-forget-my-name"     = "Please forget my name."
    "05-what-is-on-my-screen" = "What word is written on my screen?"
}
$format = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, [System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen, [System.Speech.AudioFormat.AudioChannel]::Mono)
foreach ($name in $phrases.Keys) {
    $synth = New-Object System.Speech.Synthesis.SpeechSynthesizer
    $synth.Rate = -1
    $path = Join-Path $OutDir "$name.wav"
    $synth.SetOutputToWaveFile($path, $format)
    $synth.Speak($phrases[$name])
    $synth.Dispose()
    Write-Host "wrote $path"
}

# A fake "screen" with a known word, for the vision checks.
Add-Type -AssemblyName System.Drawing
$bmp = New-Object System.Drawing.Bitmap 1280, 720
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.Clear([System.Drawing.Color]::FromArgb(245, 247, 250))
$g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
$g.FillRectangle([System.Drawing.Brushes]::SteelBlue, 0, 0, 1280, 48)
$g.DrawString("Notes - Notepad", (New-Object System.Drawing.Font("Segoe UI", 16)), [System.Drawing.Brushes]::White, 16, 10)
$g.DrawString("Shopping list", (New-Object System.Drawing.Font("Segoe UI", 28, [System.Drawing.FontStyle]::Bold)), [System.Drawing.Brushes]::Black, 60, 110)
$g.DrawString("The secret word is PINEAPPLE", (New-Object System.Drawing.Font("Segoe UI", 40)), [System.Drawing.Brushes]::DarkRed, 60, 260)
$g.DrawString("Order number 4471", (New-Object System.Drawing.Font("Segoe UI", 24)), [System.Drawing.Brushes]::DimGray, 60, 400)
$g.Dispose()
$jpg = Join-Path $OutDir "screen-pineapple.jpg"
$bmp.Save($jpg, [System.Drawing.Imaging.ImageFormat]::Jpeg)
$bmp.Dispose()
Write-Host "wrote $jpg"
