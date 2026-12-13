<#
.SYNOPSIS
  Télécharge FFmpeg 8.1 (build LGPL partagée de BtbN) dans tools\ffmpeg, nécessaire pour compiler ZunClip.
  Seule la build LGPL convient : les builds GPL ne doivent pas être distribuées avec ZunClip.
#>
$ErrorActionPreference = 'Stop'
$racine = Split-Path $PSScriptRoot -Parent
$cible = Join-Path $racine 'tools\ffmpeg'
$url = 'https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-n8.1-latest-win64-lgpl-shared-8.1.zip'
$zip = Join-Path $env:TEMP 'zunclip-ffmpeg.zip'
$tmp = Join-Path $env:TEMP 'zunclip-ffmpeg'

Write-Host "Téléchargement de $url"
Invoke-WebRequest $url -OutFile $zip -UseBasicParsing
if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
Expand-Archive $zip $tmp
$dossier = Get-ChildItem $tmp -Directory | Select-Object -First 1
if (Test-Path $cible) { Remove-Item $cible -Recurse -Force }
Move-Item $dossier.FullName $cible
Remove-Item $zip, $tmp -Recurse -Force -ErrorAction SilentlyContinue
& (Join-Path $cible 'bin\ffmpeg.exe') -hide_banner -version | Select-Object -First 1
Write-Host "FFmpeg installé dans $cible" -ForegroundColor Green
