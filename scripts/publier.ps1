<#
.SYNOPSIS
  Construit ZunClip et crée l'installateur. Avec -Envoyer, publie la version sur GitHub :
  tous ceux qui ont installé ZunClip reçoivent alors la notification « Faire la mise à jour ».

.EXAMPLE
  .\scripts\publier.ps1 -Version 1.0.1                      # installateur en local seulement (dossier releases)
  .\scripts\publier.ps1 -Version 1.0.1 -Envoyer -Notes "Corrections du son"

.NOTES
  Prérequis : Node.js, le SDK .NET 10, l'outil vpk (dotnet tool install -g vpk),
  FFmpeg LGPL dans tools\ffmpeg\bin, et pour -Envoyer : GitHub CLI connecté (gh auth login).
  Le dépôt GitHub est lu dans scripts\depot.txt (ex. https://github.com/compte/ZunClip).
#>
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Depot = "",
    [string]$Notes = "",
    [switch]$Envoyer
)

$ErrorActionPreference = 'Stop'
$racine = Split-Path $PSScriptRoot -Parent
if (-not $Depot -and (Test-Path "$PSScriptRoot\depot.txt")) { $Depot = (Get-Content "$PSScriptRoot\depot.txt" -Raw).Trim() }
if ($Envoyer -and -not $Depot) { throw "Indiquez le dépôt GitHub dans scripts\depot.txt ou avec -Depot." }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version attendue au format 1.2.3." }

$app = Join-Path $racine 'publish\release'
$paquets = Join-Path $racine 'releases'
$icone = Join-Path $racine 'src\ZunClip.App\Assets\app.ico'
New-Item -ItemType Directory -Force $paquets | Out-Null

function Invoke-Etape([string]$Titre, [scriptblock]$Action) {
    Write-Host ""
    Write-Host "== $Titre" -ForegroundColor Cyan
    # Les outils écrivent leurs avertissements sur stderr : seul leur code de sortie compte.
    $global:LASTEXITCODE = 0
    $avant = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $Action } finally { $ErrorActionPreference = $avant }
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { throw "Échec : $Titre (code $LASTEXITCODE)" }
}

$jeton = $null
if ($Envoyer) {
    $jeton = $env:GITHUB_TOKEN
    if (-not $jeton -and (Get-Command gh -ErrorAction SilentlyContinue)) { $jeton = (gh auth token) }
    if (-not $jeton) { throw "Connectez GitHub CLI d'abord : gh auth login" }
}

Invoke-Etape "Interface" {
    Push-Location (Join-Path $racine 'ui')
    try { npm run build } finally { Pop-Location }
}

Invoke-Etape "Application $Version" {
    if (Test-Path $app) { Remove-Item $app -Recurse -Force }
    dotnet publish (Join-Path $racine 'src\ZunClip.App') -c Release -r win-x64 --self-contained true -o $app `
        "-p:Version=$Version" "-p:RepositoryUrl=$Depot"
}

if ($Envoyer) {
    # Version précédente : permet de créer une mise à jour « delta » (quelques Mo au lieu de tout l'installateur)
    # Pas de version précédente pour la toute première publication : ce n'est pas une erreur.
    Invoke-Etape "Version précédente" {
        vpk download github --repoUrl $Depot --token $jeton -o $paquets
        if ($LASTEXITCODE) { Write-Host "Aucune version précédente : installateur complet seulement."; $global:LASTEXITCODE = 0 }
    }
}

Invoke-Etape "Installateur" {
    $options = @('pack', '--packId', 'ZunClipApp', '--packVersion', $Version, '--packDir', $app, '--mainExe', 'ZunClip.exe',
        '--runtime', 'win-x64', '--packTitle', 'ZunClip', '--packAuthors', 'ZunClip', '--icon', $icone, '--outputDir', $paquets, '--noPortable')
    if ($Notes) {
        $fichierNotes = Join-Path $env:TEMP 'zunclip-notes.md'
        Set-Content -Path $fichierNotes -Value $Notes -Encoding UTF8
        $options += @('--releaseNotes', $fichierNotes)
    }
    vpk @options
}

# Nom simple et stable pour le lien de téléchargement : .../releases/latest/download/ZunClip-Setup.exe
$setup = Join-Path $paquets 'ZunClip-Setup.exe'
Copy-Item (Join-Path $paquets 'ZunClipApp-win-Setup.exe') $setup -Force

if ($Envoyer) {
    Invoke-Etape "Publication sur GitHub" {
        vpk upload github --repoUrl $Depot --token $jeton -o $paquets --publish --releaseName "ZunClip $Version" --tag "v$Version"
    }
    # Nom simple et stable pour le lien de téléchargement : on renomme l'installateur déjà envoyé (pas de second envoi)
    Invoke-Etape "Lien de téléchargement" {
        $repo = ($Depot -replace '^https://github.com/', '').TrimEnd('/')
        $asset = gh api "repos/$repo/releases/tags/v$Version" --jq '.assets[] | select(.name == \"ZunClipApp-win-Setup.exe\") | .id'
        if ($asset) { gh api -X PATCH "repos/$repo/releases/assets/$asset" -f name=ZunClip-Setup.exe | Out-Null }
        else { gh release upload "v$Version" $setup --repo $Depot --clobber }
    }
    Write-Host ""
    Write-Host "Version $Version publiée. Lien à partager : $Depot/releases/latest/download/ZunClip-Setup.exe" -ForegroundColor Green
} else {
    Write-Host ""
    Write-Host "Installateur prêt : $setup" -ForegroundColor Green
}

