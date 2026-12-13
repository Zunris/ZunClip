<p align="center"><img src="ui/public/logo.png" width="96" alt="Logo ZunClip : un cookie avec une caméra"></p>

<h1 align="center">ZunClip</h1>

<p align="center">Enregistreur de clips de jeu pour Windows. 100 % local, gratuit, open source, sans watermark.</p>

<p align="center"><a href="../../releases/latest/download/ZunClip-Setup.exe"><b>Télécharger ZunClip pour Windows</b></a></p>

---

ZunClip garde en permanence les dernières minutes de jeu en mémoire. Un raccourci (Alt+F10 par défaut) sauvegarde le moment qui vient de se passer, comme l'instant replay de NVIDIA, Medal ou SteelSeries Moments, mais sans compte, sans publicité et sans rien envoyer sur Internet.

## Ce qu'il fait

- **Replay buffer** : 30 s à 20 min gardées en mémoire, clips de la durée de votre choix, plusieurs raccourcis (clavier, souris, manette).
- **Encodage par la carte graphique** (NVIDIA NVENC, AMD AMF, Intel QSV) : quasiment aucun impact sur les FPS.
- **Son sur pistes séparées** : Game, Chat, Mic et Aux, plus une piste Mix. Capture par application (le jeu seul, Discord seul) ou par sortie audio. Compatible SteelSeries Sonar en un clic.
- **Micro** : réduction du bruit, noise gate, compresseur, push-to-talk.
- **Détection automatique des jeux** pour nommer et ranger les clips.
- **Bibliothèque** : favoris, étiquettes, filtres par jeu et par type, corbeille, nettoyage automatique.
- **Montage** : découpe, zoom, flou, texte, sous-titres, volume de chaque piste, format vertical pour TikTok et Shorts.
- **Export à la taille voulue** : 10 Mo pour Discord, 25, 50, 100, 500 Mo… quelle que soit la durée de la vidéo.
- **Mises à jour automatiques** : une notification propose la nouvelle version, un clic l'installe.

## Installation

1. Téléchargez [ZunClip-Setup.exe](../../releases/latest/download/ZunClip-Setup.exe) et lancez-le. ZunClip s'installe et s'ouvre tout seul, avec un raccourci sur le Bureau.
2. Windows peut afficher « Windows a protégé votre ordinateur » : ZunClip n'est pas signé par un certificat payant. Cliquez sur **Informations complémentaires**, puis **Exécuter quand même**.

**Version portable**, sans installation (clé USB, PC du lycée…) : téléchargez [ZunClip-Portable.zip](../../releases/latest/download/ZunClip-Portable.zip), dézippez et lancez `ZunClip.exe`. Réglages et bibliothèque restent dans le dossier. Elle ne se met pas à jour toute seule. Les empreintes SHA-256 des deux fichiers sont dans `SHA256.txt` sur la page de chaque version.

Configuration : Windows 10 (version 2004) ou Windows 11, 64 bits. Pour désinstaller : Paramètres Windows, Applications. Vos clips ne sont jamais supprimés.

## Vie privée

- Les clips restent sur votre PC. Aucun compte, aucune télémétrie, aucune publicité.
- Seules connexions à Internet, désactivables dans les paramètres : la recherche de mises à jour sur GitHub et la liste des jeux connus. Aucune donnée personnelle n'est envoyée.
- Le partage (Discord) ne se fait que quand vous cliquez dessus.
- Compatible anti-cheat : aucune injection ni hook dans les jeux. L'image est capturée par Windows (Windows Graphics Capture).

## Compiler ZunClip

Prérequis : Windows 10 ou 11, le [SDK .NET 10](https://dotnet.microsoft.com/download), [Node.js](https://nodejs.org) 22 ou plus.

```powershell
.\scripts\ffmpeg.ps1                      # FFmpeg 8.1 LGPL dans tools\ffmpeg
cd ui; npm install; npm run build; cd ..  # interface (Svelte)
dotnet run --project src\ZunClip.App   # lance ZunClip
dotnet test tests\ZunClip.Tests        # tests
```

Publier une version (installateur et mise à jour pour tout le monde) : `dotnet tool install -g vpk`, `gh auth login`, puis

```powershell
.\scripts\publier.ps1 -Version 1.0.1 -Envoyer -Notes "Ce qui a changé"
```

Organisation du code : voir [ARCHITECTURE.md](ARCHITECTURE.md).

## Licence

ZunClip est sous licence [MIT](LICENSE). Il utilise FFmpeg sous licence LGPL 2.1 (bibliothèques partagées, non modifiées), la police Geist (SIL OFL 1.1) et les icônes Lucide (ISC).
