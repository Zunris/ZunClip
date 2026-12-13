# Clip ta mère — Architecture (proposition v1, à valider)

Logiciel de clips gaming 100 % local : replay buffer, audio multipiste par application,
éditeur, export avec préréglages. Pas de compte, pas de télémétrie, pas de watermark.

## 0. Machine cible (détectée automatiquement)

| Élément | Valeur |
|---|---|
| OS | Windows 11 Pro, build 26300 (process loopback OK, il faut ≥ 19041) |
| GPU principal | NVIDIA GeForce RTX 4060 (Ada) → NVENC H.264 / HEVC / **AV1** |
| GPU secondaire | AMD Radeon intégré (Ryzen 9700X) → AMF dispo en secours |
| Adaptateur virtuel | Parsec Virtual Display (à ignorer lors du choix du GPU) |
| CPU / RAM | Ryzen 7 9700X 8 cœurs / 31 Go → buffer en RAM confortable |
| Écrans | 2 × 1920×1080, principal à ~180 Hz |
| Disques | C: 35 Go libres (trop juste pour les clips) · H: 761 Go libres |
| Outils présents | Node.js, Git, .NET, winget |
| Outils manquants | Rust, VS Build Tools (C++), LLVM, FFmpeg → installés par un script à l'étape 1 |

## 1. Choix de la stack

**Rust (cœur natif) + Tauri 2 (interface web) + FFmpeg (bibliothèques + exécutable).**

Pourquoi :
- **Temps réel sans ramasse-miettes** : le mixage audio tourne toutes les 10 ms, le débruitage
  aussi. En Rust il n'y a pas de pause GC qui pourrait créer des micro-coupures (risque réel en C#).
- **API Windows officielles** : la crate `windows` (maintenue par Microsoft) expose directement
  Windows Graphics Capture, Direct3D 11, WASAPI et le process loopback.
- **Léger pendant le jeu** : quand la fenêtre est fermée, Tauri détruit la WebView ; il ne reste
  que le cœur Rust dans la zone de notification (~50–80 Mo + le buffer). Medal garde un Electron complet.
- **Installateur .exe intégré** (NSIS via le bundler Tauri) + version portable possible.
- **Interface moderne facile** : Svelte + TypeScript, thème sombre gaming.

Pourquoi pas les autres :
- **C# .NET 8 + WPF** : viable et plus simple à installer (.NET est déjà là), mais GC sur les
  threads audio temps réel et interop FFmpeg/D3D11 plus fragile. Deuxième choix si tu préfères.
- **libobs** : très solide pour la capture, mais énorme à compiler, limité à **6 pistes audio**
  par sortie, modèle de sources difficile à piloter hors OBS, et sa « capture de jeu » injecte une
  DLL dans le jeu (inutile ici, et jamais idéal avec certains anti-cheats). Notre pipeline maison
  n'injecte rien dans les jeux.

FFmpeg est utilisé de deux façons :
1. **En bibliothèque, dans le processus** (libavcodec/libavformat) pour l'encodage temps réel et
   l'écriture MKV, avec passage des textures GPU **sans copie** vers NVENC/AMF/QSV.
2. **En exécutable** (`ffmpeg.exe`, même build) pour tout le post-traitement : miniatures, proxy
   d'aperçu, montage, export, GIF.

## 2. Modules

```
clip-ta-mere/
├─ Cargo.toml                    (workspace Rust)
├─ crates/
│  ├─ ctm-core/                  cœur d'enregistrement (aucune dépendance à l'UI)
│  │  ├─ config/                 types de config, lecture/écriture TOML, validation, migrations
│  │  ├─ clock/                  horloge maîtresse unique (QueryPerformanceCounter)
│  │  ├─ capture_video/          WGC (écran / fenêtre) + DXGI Desktop Duplication en secours,
│  │  │                          choix du bon GPU, conversion BGRA→NV12 + redimensionnement sur GPU
│  │  ├─ capture_audio/          WASAPI : sorties (loopback), applis (process loopback), micros,
│  │  │                          push-to-talk, RNNoise, rééchantillonnage, correction de dérive
│  │  ├─ mixer/                  pistes par source + piste « Mix » (volume, muet)
│  │  ├─ encode/                 détection NVENC/AMF/QSV/x264 au démarrage, encodeurs AAC
│  │  ├─ buffer/                 buffer circulaire de paquets encodés (RAM ou segments disque)
│  │  ├─ mux/                    écriture MKV, remux MP4, métadonnées des pistes
│  │  ├─ hotkeys/                raccourcis globaux (RegisterHotKey + hook clavier bas niveau)
│  │  ├─ game_detect/            processus au premier plan → nom du jeu pour le nommage
│  │  └─ recorder/               orchestrateur : état, sessions, clip, enregistrement long
│  ├─ ctm-media/                 post-traitement via ffmpeg.exe
│  │  ├─ library/                index SQLite, miniatures, corbeille Windows, nettoyage auto
│  │  ├─ editor/                 projets d'édition non destructifs (JSON), formes d'onde, proxy
│  │  └─ export/                 préréglages, recadrage 9:16, cible de taille Discord, GIF
│  └─ ctm-cli/                   petit outil console pour tester le cœur sans interface (étapes 1–3)
├─ app/                          application Tauri
│  ├─ src-tauri/                 commandes IPC, icône de notification, notifications, autostart
│  └─ src/                       interface Svelte : Bibliothèque, Éditeur, Export, Paramètres
├─ tools/ffmpeg/                 FFmpeg (DLL + exe), téléchargé par le script d'installation
└─ scripts/                      setup.ps1 (installe tout), build.ps1, package.ps1
```

Règle d'or : `ctm-core` ne connaît pas l'interface. L'UI envoie des commandes et reçoit des
événements (clip sauvegardé, erreur d'encodeur, source audio perdue…). Chaque erreur remonte en
message clair en français, jamais en crash : un thread de capture qui échoue est isolé,
signalé et relancé ; la session continue sans lui.

## 3. Pipeline vidéo (zéro copie CPU)

```
 Écran / fenêtre du jeu
        │  Windows Graphics Capture (DXGI Desktop Duplication en secours)
        ▼
 Texture BGRA (VRAM, GPU RTX 4060)        ← horodatée en QPC par Windows
        │  limiteur de cadence : garde 1 image toutes les 1/FPS s,
        │  duplique la dernière si l'écran ne bouge pas (vidéo à cadence fixe)
        ▼
 ID3D11VideoProcessor (matériel)          ← redimensionnement + conversion BGRA → NV12
        ▼
 Texture NV12 (toujours en VRAM)
        │  AVFrame D3D11 (hw_frames_ctx FFmpeg)
        ▼
 Encodeur matériel  h264_nvenc / hevc_nvenc / av1_nvenc   (puce dédiée, pas les cœurs 3D)
        │  secours : *_amf → *_qsv → libx264
        ▼
 Paquets compressés  ──►  Buffer circulaire  ──►  (Alt+F10)  ──►  clip MKV
                     └─►  Enregistrement long (MKV direct) si actif
```

Points clés pour l'impact FPS (objectif < 3–5 %) :
- l'image ne repasse **jamais** par le CPU ni la RAM ;
- NVENC est une puce séparée des cœurs de rendu ;
- le D3D11 device est créé **sur l'adaptateur qui affiche l'écran capturé** (la RTX 4060), sinon
  Windows copierait les images entre GPU (piège classique avec iGPU + Parsec) ;
- capture à 60 FPS d'un écran à 180 Hz : les images en trop sont jetées dès l'arrivée, sans traitement ;
- un **seul encodage** sert à la fois au replay buffer et à l'enregistrement long.

Paramètres d'encodage : GOP de 1 s (une image clé par seconde → un clip démarre au plus à 1 s
près, puis on recoupe précisément à l'export), preset NVENC « p4/p5 », CBR / VBR / CQP.

## 4. Replay buffer

On stocke des **paquets déjà compressés**, pas des images brutes : 2 min en 1080p60 à 25 Mb/s
≈ 375 Mo. Taille ≈ débit × durée ÷ 8.

```
 temps ─────────────────────────────────────────────────────────────►
 [K p p p p][K p p p p][K p p p p][K p p p p][K p p p p][K p p p p]   vidéo (K = image clé)
 [a a a a a a a a a a a a a a a a a a a a a a a a a a a a a a a a]   chaque piste audio
  ▲ les plus anciens sont jetés dès que (dernier – premier) > durée du buffer
                    ▲
                    Alt+F10 : on remonte de 30 s, on recule jusqu'à l'image clé
                    précédente, on copie les références (instantané, aucun gel),
                    puis un thread d'arrière-plan écrit le MKV.
```

- **Mode RAM** (défaut, idéal avec 31 Go) : file de paquets en mémoire.
- **Mode disque** : segments de 10 s écrits dans un dossier temporaire sur le disque choisi,
  le plus ancien est supprimé ; à la sauvegarde, les segments utiles sont assemblés sans réencodage.
- Durées : 15 s, 30 s, 1 min, 2 min, 5 min ou perso. L'UI affiche la RAM/le disque estimé.
- Sauvegarder un clip ne coupe jamais l'enregistrement en cours.

## 5. Audio multipiste

```
 SOURCES (un thread WASAPI chacune)                 TRAITEMENT              PISTES DU FICHIER
 ┌──────────────────────────────────────┐
 │ Jeu actif   (process loopback, arbre)│──┐
 │ Discord.exe (process loopback, arbre)│──┤   → 48 kHz float stéréo    Piste 1 : Mix (tout)
 │ Spotify.exe (process loopback, arbre)│──┤   → horodatage QPC         Piste 2 : Jeu
 │ Navigateur  (process loopback, arbre)│──┼─► → silence si trou    ─►  Piste 3 : Discord
 │ Casque      (loopback périphérique)  │──┤   → correction dérive      Piste 4 : Spotify
 │ Enceintes   (loopback périphérique)  │──┤   → volume / muet          Piste 5 : Micro
 │ Micro       (capture + PTT + RNNoise)│──┘   → mixage toutes 10 ms    …
 └──────────────────────────────────────┘                 │
                                                          ▼
                                       un encodeur AAC 48 kHz par piste → buffer
```

- **Piste 1 = Mix** de toutes les sources cochées « dans le mix » : c'est elle que lisent les
  lecteurs, Discord, TikTok… Les pistes suivantes sont les sources isolées, nommées dans le
  fichier (« Jeu », « Discord », « Micro »), pour l'éditeur et pour Premiere/DaVinci.
- **Process loopback** (`AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK`, mode
  « inclure l'arbre de processus ») : capte tout ce que l'appli et ses sous-processus jouent,
  quel que soit le périphérique de sortie.
- **Règles** dans les paramètres, par ex. « Jeu actif + Discord + Micro » : chaque règle crée
  une piste **fixe**. Si l'appli n'est pas lancée, la piste contient du silence et la capture
  s'accroche dès que le processus apparaît (surveillance toutes les 2 s). La piste « Jeu actif »
  suit le jeu au premier plan.
- **Micro** : volume, muet, push-to-talk (touche globale, petite queue de 150 ms au relâchement),
  débruitage RNNoise via `nnnoiseless` (port Rust de RNNoise, activable).

### Synchronisation (y compris clips longs)
- **Une seule horloge** : QueryPerformanceCounter. Windows horodate chaque image vidéo et chaque
  bloc audio dans cette horloge ; on n'utilise jamais « l'heure d'arrivée ».
- **Trous** : un loopback n'envoie rien quand l'appli est silencieuse → on insère le silence
  exact, la piste reste continue.
- **Dérive** : la carte son et la QPC divergent de quelques ms par heure ; un rééchantillonneur
  à ratio ajustable (`rubato`) corrige en continu pour rester sous ±1 ms.
- Le mixeur avance au rythme de l'horloge maîtresse, pas à celui des sources.

## 6. Bibliothèque, éditeur, export

**Bibliothèque** : index SQLite (`%LOCALAPPDATA%`), miniatures en cache, tri par jeu/date,
recherche, renommage, favoris, taille/durée/espace utilisé. Suppression → **Corbeille Windows**.
Nettoyage auto « plus de X jours, sauf favoris » (aussi vers la corbeille).

**Éditeur** (non destructif, sauvegardé en JSON à côté du clip) :
- La WebView ne sait lire ni le MKV ni (de façon fiable) HEVC/AV1. Solution : à l'ouverture d'un
  clip, création en tâche de fond d'un **proxy H.264** léger (NVENC, ~1–2 s pour 30 s) + extraction
  de chaque piste audio. Lecture : vidéo muette + Web Audio (un gain par piste), synchronisés.
- Timeline avec formes d'onde par piste, trim à l'image près, volume/muet/fondu par piste,
  musique ajoutée, découpe et fusion de segments.

**Export** (`ffmpeg.exe`, réencodage NVENC) :
- TikTok/Shorts 1080×1920 : recadrage centre, recadrage manuel (position choisie dans l'UI),
  ou « vidéo au centre + fond flouté » (filtre split → scale/crop/gblur → overlay).
- YouTube 1080p / 1440p, carré 1:1, préréglages perso sauvegardés, GIF (palettegen/paletteuse).
- Discord taille cible : débit = (taille × 0,95 − audio) ÷ durée ; si le débit devient trop
  bas, la résolution baisse automatiquement (720p) ; vérification de la taille finale et
  nouvelle passe si dépassement.
- Aucune image, logo, intro ou watermark ajouté. Jamais.

## 7. Interface et système
- Tauri 2 + Svelte, thème sombre, entièrement en français.
- Icône zone de notification : Sauvegarder un clip · Bibliothèque · Paramètres · Quitter.
- Notification : son (toujours audible) + petite fenêtre discrète. Désactivable.
- Lancement au démarrage (clé Run du registre), installateur NSIS + version portable.
- Config : `%APPDATA%\ZunClip\config.toml` (lisible et commentable). Logs locaux uniquement.
- **Aucun accès réseau** : pas de crate HTTP dans les dépendances, mise à jour automatique désactivée.

## 8. Limites connues (dites honnêtement)

| Limite | Conséquence / contournement |
|---|---|
| Vieux jeux en **plein écran exclusif** (DX9, certains DX11) | Possible écran noir avec WGC → passer le jeu en « fenêtré sans bordure » ou utiliser le mode DXGI. Les jeux récents (flip model / optimisations plein écran) fonctionnent. |
| Fenêtres protégées (Netflix, contenu DRM) | Noires à l'enregistrement, comportement voulu par Windows. |
| Notifications Windows en plein écran | Masquées par le mode jeu de Windows → le **son** de confirmation reste toujours actif. |
| « Tout sauf ces applis » | L'API ne sait exclure qu'**un seul** arbre de processus. Si tu mets « Casque » + « Discord » dans le mix, Discord sera en double : l'UI t'avertira. |
| Alt+F10 | C'est aussi le raccourci de l'**instant replay NVIDIA App** → à désactiver dans NVIDIA App, sinon conflit (le logiciel signalera si le raccourci est déjà pris). |
| HDR | V1 en SDR. Capture HDR + conversion propre : V2. |
| Trim à l'image près | Toujours exact à l'export (réencodage). L'option « coupe rapide sans réencodage » est, elle, alignée sur les images clés. |
| Licence | FFmpeg avec x264 = GPL. Aucun souci pour un usage perso ; à savoir si tu distribues un jour. |

## 9. Plan d'étapes
1. Capture vidéo (WGC) + NVENC + Alt+F10 → 30 dernières secondes en MKV (test via `ctm-cli`).
2. Audio multipiste synchronisé (périphériques, applis, micro, PTT, RNNoise).
3. Paramètres complets + fichier de config + détection et repli des encodeurs.
4. Application Tauri + bibliothèque.
5. Éditeur (trim + mixage par piste).
6. Export et préréglages.
7. Finitions : zone de notification, notifications, démarrage auto, installateur.
