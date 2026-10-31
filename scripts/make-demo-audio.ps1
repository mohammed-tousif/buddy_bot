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
