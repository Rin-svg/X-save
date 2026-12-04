# X-Save (dépôt GitHub : Rin-svg/X-save)

> *Nom de travail : à renommer librement avant la première publication.*

Application de bureau **Windows** en **C# / .NET 10** qui regroupe, dans une seule interface, un gestionnaire de téléchargements segmenté (type IDM), un client BitTorrent (type uTorrent), un module YouTube / playlists → MP3 et un catalogue de repacks, avec des fonctionnalités complémentaires (historique, limitation de débit, planification, notifications).

> **Statut actuel : J1 et J2 terminés ; J3 en cours (environ 90 %), J4 terminé (100 %) et J5 commencé.** Les critères du moteur HTTP, de la reprise et de la virtualisation du J1 sont vérifiés. Le client BitTorrent est validé par des tests locaux et un téléchargement légal de bout en bout. L'écran média J3 est intégré et son parcours vidéo a été validé avec un film libre et FFmpeg ; les sources génériques RSS/Atom et HTML de J4 sont intégrées et testées de bout en bout sur HTTP local.

> **IA locale :** Ollama est intégrable depuis l’onglet « IA locale » avec `llama3.2:1b` par défaut.

## Sommaire

1. [Vision et périmètre](#1-vision-et-périmètre)
2. [Choix techniques](#2-choix-techniques)
3. [Architecture](#3-architecture)
4. [Performance : comment l'objectif est visé et mesuré](#4-performance--comment-lobjectif-est-visé-et-mesuré)
5. [Les 5 jalons](#5-les-5-jalons)
6. [Fonctionnalités complémentaires](#6-fonctionnalités-complémentaires)
7. [Fiche de conception : menaces et scénarios à risque](#7-fiche-de-conception--menaces-et-scénarios-à-risque)
8. [Prérequis, compilation et lancement](#8-prérequis-compilation-et-lancement)
9. [Limites connues (anticipées)](#9-limites-connues-anticipées)
10. [Avertissement légal et licences](#10-avertissement-légal-et-licences)
11. [Contribuer](#11-contribuer)

---

## 1. Vision et périmètre

Les cinq fonctions de départ (liste d'origine) et le jalon qui les livre :

| # | Fonction demandée | Jalon |
|---|---|---|
| 1 | Clone d'IDM : téléchargement segmenté multi-connexions, pause/reprise, file d'attente, progression et vitesse | **J1** |
| 2 | Clone de uTorrent : fichiers `.torrent` et liens magnet, pause/reprise/suppression, état des pairs | **J2** |
| 3 | Récupérer les liens d'une playlist et les télécharger en fichiers MP3 | **J3** |
| 4 | Récupérer les liens de vidéos YouTube et les télécharger | **J3** |
| 5 | Récupérer des repacks (liste, liens de téléchargement/torrent) et les télécharger via les modules ci-dessus | **J4** |
| + | Fonctionnalités complémentaires (historique, limitation de débit, planification, notifications, paramètres) | **J5** |

Principe de livraison : **chaque jalon est livré en entier, utilisable et testable** avant de passer au suivant.

---

## 2. Choix techniques

| Domaine | Choix | Pourquoi |
|---|---|---|
| Runtime | **.NET 10 (LTS)**, support jusqu'en novembre 2028 | .NET 8 et 9 sont hors support depuis le 10 novembre 2026. |
| Interface | **WPF** (`net10.0-windows`) | Mature, excellent pour MVVM, listes virtualisées performantes (des centaines de téléchargements). WinUI 3 est écarté : écosystème plus jeune et déploiement MSIX plus contraignant, sans bénéfice décisif ici. |
| MVVM | `CommunityToolkit.Mvvm` | Génère les propriétés et commandes ; `AsyncRelayCommand` refuse l'exécution concurrente (anti double-clic). |
| Injection de dépendances | `Microsoft.Extensions.Hosting` | Un seul point de composition, tout est testable. |
| Journalisation | `Serilog` (sink fichier avec rotation) | Diagnostic des coupures réseau et des échecs d'extraction. |
| BitTorrent | **MonoTorrent** | Bibliothèque BitTorrent .NET établie (`.torrent`, magnet, DHT, PEX). |
| Extraction YouTube | **YoutubeExplode** | Évite de réécrire l'extraction ; un repli sur `yt-dlp` (processus externe) est étudié au J3. |
| Conversion MP3 / fusion audio+vidéo | **FFmpeg** (outil externe, lancé comme processus) | Standard de fait ; non lié au binaire, ce qui simplifie sa licence. |
| HTML / flux | Extraction HTML et `System.Xml` (BCL) | Lecture générique des liens HTML et des flux RSS/Atom sans dépendance de parsing supplémentaire. |
| Historique | `Microsoft.Data.Sqlite` | Base locale sans serveur, requêtes paramétrées uniquement. |
| Tests | `xUnit`, `FlaUI` (UI) | Voir [CONTRIBUTING.md](CONTRIBUTING.md). |

> **Versions des paquets NuGet** : elles ne sont volontairement pas épinglées ici. La dernière version stable de chaque paquet est vérifiée sur nuget.org et épinglée **au démarrage du jalon qui l'utilise** (et notée dans la PR).

---

## 3. Architecture

```
HyperFetch/
├── HyperFetch.sln
├── Directory.Build.props          # nullabilité, analyseurs, avertissements bloquants
├── .editorconfig
├── README.md · CONTRIBUTING.md
├── docs/                          # architecture.md, benchmark.md (ajoutés au fil des jalons)
├── src/
│   ├── HyperFetch.Core/           net10.0  contrats (interfaces), modèles, règles pures, validation
│   ├── HyperFetch.Downloads/      net10.0  [J1] moteur HTTP segmenté, file d'attente, reprise
│   ├── HyperFetch.Torrents/       net10.0  [J2] adaptateur MonoTorrent
│   ├── HyperFetch.Media/          net10.0  [J3] YouTube, playlists, FFmpeg
│   ├── HyperFetch.Catalog/        net10.0  [J4] sources de catalogue (RSS / HTML)
│   ├── HyperFetch.Infrastructure/ net10.0  [J1→J5] paramètres, journaux, SQLite, notifications
│   ├── HyperFetch.ViewModels/     net10.0  état des écrans + commandes (aucun type WPF)
│   └── HyperFetch.UI/             net10.0-windows  vues XAML, composition (DI)
├── tools/
│   └── HyperFetch.Bench/          console de benchmark + serveur de test local [J1]
└── tests/
    ├── HyperFetch.Core.Tests/          ├── HyperFetch.Downloads.Tests/
    ├── HyperFetch.Torrents.Tests/      ├── HyperFetch.Media.Tests/
    ├── HyperFetch.Catalog.Tests/       ├── HyperFetch.ViewModels.Tests/
    ├── HyperFetch.Security.Tests/      └── HyperFetch.UI.Tests/   (Windows uniquement)
```

**Un module = un projet** (`Downloads`, `Torrents`, `Media`, `Catalog`) qui implémente des interfaces définies dans `Core`.

**Sens des dépendances (jamais l'inverse) :** `UI → ViewModels → Core ← modules / Infrastructure`.
Tout sauf `UI` cible `net10.0` : cela se compile et se teste partout, y compris en intégration continue sous Linux.

**Règle d'or :** aucune logique dans le code-behind XAML. Raison : seul le code hors interface est testable automatiquement.

---

## 4. Performance : comment l'objectif est visé et mesuré

### 4.1 Techniques retenues (moteur du J1)

| Technique | Détail | Effet attendu |
|---|---|---|
| **`HttpClient` unique et partagé** | Basé sur `SocketsHttpHandler` (`PooledConnectionLifetime`, `MaxConnectionsPerServer` élevé, `EnableMultipleHttp2Connections`), décompression automatique **désactivée** pour les fichiers binaires | Pas de ré-ouverture TCP/TLS à chaque requête ; sémantique `Range` correcte |
| **Sondage préalable** | Requête `HEAD` (ou `GET` avec `Range: bytes=0-0`) : `Accept-Ranges`, `Content-Length`, `ETag`/`Last-Modified` | Décide segmenté ou mono-connexion ; `If-Range` sécurise la reprise |
| **Segmentation dynamique** | Fichier découpé en petites unités de travail (ordre de 1 à 4 Mio) ; N workers prennent la prochaine unité libre. Quand il n'en reste plus, le plus gros segment restant est **scindé en deux** (répartition dynamique, comme IDM) | Pas de worker inactif en fin de fichier |
| **Concurrence adaptative** | Démarre à une valeur par défaut (par ex. 8), monte tant que le débit global augmente, redescend sur `429`/`503` | Exploite le serveur sans le saturer |
| **Gros tampons, sans copie inutile** | Lecture par blocs de 128 Kio à 1 Mio via `ArrayPool<byte>` | Moins d'allocations, moins de pression sur le GC |
| **Écriture disque non bloquante** | Fichier ouvert en `FileOptions.Asynchronous`, pré-alloué, écritures positionnelles `RandomAccess.WriteAsync` (pas de verrou global) | Le réseau n'attend pas le disque |
| **Reprise** | Fichier `.part` + journal des plages terminées (écrit de façon atomique) ; renommage final seulement quand tout est complet | Reprise après pause, coupure ou fermeture brutale |
| **Robustesse réseau** | Nouvelles tentatives par segment, attente exponentielle avec gigue, annulation par `CancellationToken` | Une coupure ne perd jamais le travail déjà fait |

### 4.2 Méthode de mesure (outil `tools/HyperFetch.Bench`)

1. **Serveur de test local** (Kestrel) avec une limite de débit **par connexion** configurable (par ex. 1 Mo/s) : mesure le passage à l'échelle du moteur, indépendamment d'Internet.
2. **Comparatif mono-connexion → N connexions** (1, 4, 8, 16, 32) sur le même fichier : débit médian, p95, temps jusqu'au premier octet, CPU.
3. **Comparatif avec IDM** (manuel) : même fichier, même réseau, **runs alternés** (IDM, HyperFetch, IDM, HyperFetch…), au moins 5 runs chacun, même disque de destination, chronométrage identique (de la requête au fichier complet et fermé). On rapporte la **médiane**.
4. **Intégrité** : SHA-256 du fichier obtenu comparé à la référence.

Deux indicateurs sont publiés dans `docs/benchmark.md`, avec les conditions de chaque mesure :

- **Ratio vs IDM** = débit médian HyperFetch ÷ débit médian IDM.
- **Taux de saturation** = débit médian ÷ capacité maximale mesurée de la liaison (ou du disque).

### 4.3 Ce qui limite la vitesse réelle

- **La bande passante de la liaison** : aucun logiciel ne la dépasse.
- **Le débit servi par le serveur** : certains hébergeurs plafonnent le débit total ou par IP.
- **Les limites de connexions imposées par l'hébergeur** : au-delà de quelques connexions par IP, on obtient des `429`/`503` ou un bannissement temporaire.
- **Serveurs sans `Range`** : retour obligatoire à une seule connexion.
- **Le débit d'écriture du disque** (HDD, antivirus qui analyse chaque fichier, SMR, USB).
- **Le CPU et le TLS** sur de très hauts débits, et les liens signés qui expirent.

### 4.4 Lecture honnête de l'objectif « 100× plus rapide qu'IDM »

IDM utilise déjà plusieurs connexions parallèles (jusqu'à 32 selon sa configuration) et sature déjà la plupart des liaisons : dans ce cas, le gain maximal possible de **n'importe quel** logiciel est d'environ **1×**, pas 100×. Un facteur élevé n'apparaît que dans des conditions précises (serveur qui bride chaque connexion et en tolère beaucoup, IDM mal configuré), et il reste **borné par la liaison**.

Par conséquent :

- L'objectif d'ingénierie est : **saturer la liaison (≥ 90 %), égaler ou dépasser IDM, et passer à l'échelle de façon quasi linéaire avec le nombre de connexions** jusqu'à la saturation.
- Le « ×100 » reste un objectif ambitieux **suivi**, mais **jamais annoncé sans mesure** : on publiera le ratio réel et ses conditions.

---

## 5. Les 5 jalons

| Jalon | Contenu | Taille | Statut |
|---|---|---|---|
| **J1** | Socle + gestionnaire de téléchargements (clone IDM) + benchmark | XL | ✅ Terminé |
| **J2** | Client BitTorrent (clone uTorrent) | L | ✅ Terminé |
| **J3** | YouTube : vidéos et playlists → MP3 | L | 🟡 En cours — environ 90 % |
| **J4** | Catalogue générique (sources externes RSS/Atom et HTML) | M | ✅ Terminé — 100 % |
| **J5** | Fonctionnalités complémentaires + finalisation | L | ⬜ À faire |

*Les jalons se suivent dans cet ordre : J2, J3 et J4 dépendent des contrats et du moteur posés au J1.*

### Jalon 1 — Socle + gestionnaire de téléchargements (clone IDM)

**Objectif :** une application déjà utile : télécharger n'importe quel fichier HTTP(S), vite et sans jamais figer l'interface.

**Livrables**

- Solution, `Directory.Build.props`, `.editorconfig`, intégration continue GitHub Actions, composition root (`Host`), journalisation, **filets d'exceptions globaux**, paramètres persistants (`%APPDATA%\HyperFetch\settings.json` : dossier de destination, téléchargements simultanés, connexions, DHT/PEX).
- `HyperFetch.Downloads` : sondage du serveur, segmentation dynamique, écriture positionnelle, reprise après pause / coupure / crash, **file d'attente** (N téléchargements simultanés), progression et vitesse (moyenne glissante), annulation, gestion des noms en double, validation d'URL et de nom de fichier.
- Interface : fenêtre principale (liste virtualisée), barre d'outils (Ajouter, Pause, Reprendre, Supprimer), panneau de détails (mode de connexion, vitesse, temps restant), saisie rapide et glisser-déposer d'une URL HTTP(S).
- `tools/HyperFetch.Bench` + `docs/benchmark.md`.

**Paquets / outils :** `CommunityToolkit.Mvvm`, `Microsoft.Extensions.Hosting`, `Serilog` (+ sinks), `xUnit`. Serveur de test : Kestrel (inclus dans le framework).

**Critères d'acceptation**

- [x] Un fichier de 1 Go (serveur local) est téléchargé et son SHA-256 est identique à la référence (voir [docs/benchmark.md](docs/benchmark.md)).
- [x] Coupure réseau simulée et fermeture brutale du processus : reprise **sans re-télécharger** les plages déjà reçues (tests moteur et processus enfant).
- [x] Serveur sans `Range` : repli mono-connexion annoncé dans le statut et le détail du transfert.
- [x] Liste de 1 000 éléments : virtualisation WPF active et recyclage des lignes vérifiés par un test d'interface Windows.
- [x] Benchmark exécutable par n'importe quel membre de l'équipe, résultats publiés avec leurs conditions (voir [docs/benchmark.md](docs/benchmark.md)).

### Jalon 2 — Client BitTorrent (clone uTorrent)

**Objectif :** ouvrir un `.torrent` ou un lien magnet et le télécharger, avec une gestion complète.

**Livrables**

- `HyperFetch.Torrents` : adaptateur sur **MonoTorrent** (derrière une interface de `Core`, pour pouvoir le remplacer et le simuler dans les tests).
- Ouverture d'un `.torrent` (dialogue, glisser-déposer) et d'un lien magnet (saisie / collage), choix des fichiers à télécharger.
- Pause, reprise, arrêt, suppression (avec ou sans les données), re-vérification des données (hash check), reprise après redémarrage.
- Écran de détails : état (téléchargement, partage, vérification, erreur), progression, débits, ratio, **liste des pairs** (nombre de seeds et de leechers, adresse, client, débit), liste des fichiers.
- Dossier de destination par torrent, DHT / PEX activables dans les paramètres.

**Critères d'acceptation**

- [x] Un torrent **légal** (image Debian 13.8 netinst) est téléchargé, revérifié et correspond au SHA-256 officiel.
- [x] Un lien magnet obtient ses métadonnées puis télécharge depuis un seeder local ; un test couvre aussi la restauration de ces métadonnées après redémarrage.
- [x] Redémarrage du service : les torrents reprennent depuis la bibliothèque persistée, avec sélection de fichiers conservée.
- [x] Un `.torrent` malveillant (chemin `../`, flux de données trop volumineux ou taille invalide) est refusé avant son enregistrement ; des tests couvrent les chemins et tailles hostiles.

**Avancement J2 (terminé) :** client MonoTorrent intégré à l'interface, ouverture `.torrent`/magnet (y compris glisser-déposer), pause/reprise/arrêt/suppression, re-vérification, sélection des fichiers, restauration après redémarrage, état des pairs et réglages DHT/PEX. Les protections contre les métadonnées et chemins hostiles sont testées ; un téléchargement Debian légal a été complété puis vérifié par son SHA-256 officiel, et le parcours magnet a été testé avec un tracker local.

### Jalon 3 — YouTube : vidéos et playlists → MP3

**Objectif :** coller un lien YouTube (vidéo ou playlist), voir ce qu'il contient, choisir et télécharger.

**Livrables**

- `HyperFetch.Media` : extraction via **YoutubeExplode** ; repli `yt-dlp` étudié si l'extraction casse.
- **Vidéo** : métadonnées (titre, durée, miniature), choix de la qualité et du format (résolution, conteneur), flux audio et vidéo séparés téléchargés via le moteur du J1 puis fusionnés par FFmpeg.
- **Playlist** : récupération de la liste des liens, sélection des éléments, dossier dédié, numérotation, **conversion en MP3** (débit au choix) avec métadonnées (titre, artiste).
- Détection de FFmpeg (dossier `tools/ffmpeg`, `PATH`, ou aide guidée à l'installation) ; **FFmpeg est lancé avec `ArgumentList`, jamais via une chaîne de commande assemblée**.
- Erreurs claires : vidéo privée, restreinte par âge ou région, supprimée, lien expiré ; **une vidéo en échec n'arrête pas la playlist**.

**Critères d'acceptation**

- [x] Une vidéo sous licence libre (Big Buck Bunny, Blender Foundation) est téléchargée dans la qualité choisie, fusionnée et décodée par FFmpeg.
- [ ] Une playlist de 10 titres produit 10 fichiers MP3 valides.
- [ ] Annulation : les fichiers temporaires sont supprimés.
- [ ] Les erreurs d'extraction produisent un message exploitable (et un journal complet), jamais un plantage.

**Avancement J3 (environ 90 %) :** extraction des métadonnées et des flux YouTube, validation des URL, sélection des pistes, téléchargement via le moteur HTTP J1, conversion des playlists en MP3 avec métadonnées, téléchargement vidéo et fusion audio/vidéo par FFmpeg. L’onglet « Médias » accepte maintenant les URL de playlist : liste virtualisée, sélection/désélection des vidéos, dossier de sortie, débits MP3 128/192/256/320 kbit/s, progression et annulation. Un lien YouTube envoyé dans l’onglet IA est transmis au téléchargeur ; le téléchargement reste explicite après sélection des pistes. Big Buck Bunny (Blender Foundation) a été récupéré via YouTube en MP4 144p, fusionné avec FFmpeg et décodé sans erreur ; les tests de workflow playlist passent. Restent la validation manuelle d'une playlist de 10 titres et les vérifications de bout en bout des cas d'échec/annulation.

### Jalon 4 — Catalogue de repacks (sources externes)

**Objectif :** parcourir un catalogue de repacks depuis l'application et envoyer un élément vers le bon moteur.

**Livrables**

- `HyperFetch.Catalog` : contrat `ICatalogSource` (une source = un parseur isolé), implémentations génériques **flux RSS/Atom** et **page HTML**, avec URL de source saisie par l'utilisateur.
- Écran de catalogue : liste paginée, recherche / filtre, détail d'une entrée (titre, taille, liens de téléchargement / magnet / torrent).
- Envoi d'une entrée vers le moteur HTTP (**J1**) ou le client torrent (**J2**).
- Garde-fous : taille maximale des réponses, délais d'attente, texte affiché nettoyé, schémas d'URL limités à `http`, `https` et `magnet`.

**Critères d'acceptation**

- [x] Un flux RSS de test servi en HTTP local est lu et affiché ; un flux malformé ou trop volumineux est refusé proprement.
- [x] Un lien magnet et un lien HTTP d'une entrée sont envoyés respectivement au client BitTorrent et à la file de téléchargements HTTP.
- [x] Si une page HTML ne correspond plus à la structure générique attendue, l'application affiche « source illisible » et journalise la cause (voir §9).

**Avancement J4 (100 %, terminé) :** l’écran Catalogue permet de choisir une source RSS/Atom ou une page HTML, avec recherche, pagination et détails des liens et tailles. Les deux parseurs bornent les réponses à 2 Mio et 500 entrées, appliquent un délai maximal, interdisent les schémas dangereux et nettoient le texte affiché ; les liens magnet, `.torrent` et HTTP sont envoyés aux modules correspondants. Les tests de bout en bout servent des flux RSS et des pages HTML représentatives sur HTTP local, vérifient l’affichage et le routage, puis couvrent les flux malformés/surdimensionnés et les changements de structure avec message utilisateur et journalisation. J4 fournit des lecteurs génériques : il ne garantit pas de connecteurs dédiés à la structure particulière de chaque site tiers.

### Jalon 5 — Fonctionnalités complémentaires + finalisation

**Objectif :** transformer l'ensemble en produit cohérent.

**Livrables :** les fonctionnalités du §6, plus : revue de sécurité complète, tests d'interface (FlaUI) sur les parcours critiques, benchmark final, installateur / publication (`dotnet publish`), documentation à jour.

**Critères d'acceptation**

- [ ] La limitation de débit s'applique de façon cohérente à HTTP, torrents et médias.
- [ ] Un téléchargement planifié démarre et s'arrête à l'heure prévue, même application réduite.
- [ ] L'historique survit à un redémarrage et à une fermeture brutale.
- [ ] Le script d'audit des motifs dangereux ne remonte aucune alerte non justifiée.

**Avancement J5 (premier incrément) :** les téléchargements HTTP terminés sont enregistrés dans une base SQLite persistante ; l’écran Historique permet de rechercher par URL ou chemin, relancer un téléchargement et ouvrir son dossier. Le partage local découvre les autres instances sur le réseau, publie uniquement les fichiers ajoutés explicitement et permet de les recevoir sans écraser un fichier existant. Des tests couvrent la recherche historique et les échanges de fichiers locaux. La limitation de débit partagée, la planification, l’historique des torrents et médias, les notifications et l’audit final restent à réaliser.

**Partage local :** ouvrez l’onglet « Partage local », choisissez les fichiers à publier, puis sélectionnez un appareil détecté et consultez ses fichiers pour en télécharger un. Les appareils doivent être sur le même réseau local et autoriser la découverte UDP (port 45873) ainsi que les connexions TCP entrantes (port choisi automatiquement). Le transfert est direct, sans chiffrement ni authentification : ne partagez que des fichiers destinés aux personnes présentes sur un réseau privé de confiance.

**X-Save 1.1.0 :** la file HTTP permet de choisir une priorité (haute, normale ou basse) pour chaque téléchargement en attente ; les éléments sont lancés par priorité, en conservant l’ordre d’arrivée à priorité égale. L’onglet Paramètres centralise les dossiers, les limites de transfert, DHT/PEX et la configuration Ollama ; les réglages sont enregistrés explicitement et les options nécessitant un redémarrage sont signalées. L’onglet Médias permet aussi de charger une playlist YouTube, sélectionner ses vidéos et les convertir en MP3 au débit choisi. J3 reste en cours : les validations manuelles de playlist, d’annulation et des cas d’échec restent à compléter.

---

## 6. Fonctionnalités complémentaires

| Fonctionnalité | Pourquoi |
|---|---|
| **Historique** (SQLite : recherche, relancer, ouvrir le dossier) | Retrouver ce qui a été téléchargé et relancer sans recoller l'URL. |
| **Limitation de bande passante** (globale et par tâche) | Télécharger sans écraser le reste de la connexion ; un seul limiteur partagé par les trois moteurs. |
| **Planification** (heures de début et de fin, action à la fin) | Profiter des heures creuses ; extinction ou mise en veille automatique au retour. |
| **Choix de qualité et de format** (vidéo, audio) | Indispensable au module YouTube ; réutilisé pour les débits MP3. |
| **Notifications** (toasts Windows + icône de zone de notification) | Savoir qu'un téléchargement est terminé ou en échec sans garder la fenêtre ouverte. |
| **Partage local** (découverte des appareils et transfert direct) | Envoyer des fichiers choisis aux autres utilisateurs de X-Save présents sur le même réseau. |
| **Paramètres persistants** (dossiers, connexions, proxy, limites, thème) | Un comportement identique à chaque lancement, sans toucher aux fichiers. |
| **Détection de liens dans le presse-papiers** | Geste le plus courant d'IDM : copier un lien, l'application propose de le télécharger. |
| **Vérification d'intégrité** (SHA-256 / somme fournie) | Détecter un fichier corrompu après une longue reprise. |

---

## 7. Fiche de conception : menaces et scénarios à risque

### Top 5 des menaces

| # | Menace | Parade prévue |
|---|---|---|
| 1 | **Chemin malveillant** : nom de fichier venant de l'URL, de `Content-Disposition` ou d'un `.torrent` (`../../…`) | Nom nettoyé, chemin résolu puis vérifié dans le dossier autorisé (`SafePath`), tests dédiés |
| 2 | **Redirections et schémas dangereux** (`file://`, redirection vers le réseau local, TLS invalide) | Schémas `http`/`https`/`magnet` seulement, nombre de redirections borné, **validation TLS jamais désactivée** |
| 3 | **Injection de commande** via FFmpeg ou l'ouverture d'un fichier | `UseShellExecute = false` + `ArgumentList` ; **un fichier téléchargé n'est jamais exécuté automatiquement** |
| 4 | **Contenu distant hostile** (réponse gigantesque, XML/HTML piégé, fausse `Content-Length`, disque saturé) | Tailles et délais maximaux, vérification de l'espace libre avant de démarrer, texte affiché nettoyé |
| 5 | **Chaîne d'approvisionnement** (paquet NuGet compromis, FFmpeg falsifié) | Versions épinglées, audit NuGet activé, Dependabot, FFmpeg téléchargé uniquement depuis une source officielle |

### Top 10 des scénarios utilisateur à risque

| # | Situation | Comportement attendu |
|---|---|---|
| 1 | Double-clic frénétique sur « Démarrer » / « Pause » | Une seule exécution à la fois, bouton grisé |
| 2 | Fermeture de l'application en plein téléchargement | État sauvegardé, reprise au prochain lancement, aucune perte |
| 3 | Coupure Wi-Fi ou changement de réseau | Nouvelles tentatives automatiques, état « en attente du réseau » |
| 4 | Disque plein ou dossier de destination en lecture seule | Message clair avant ou pendant le téléchargement, rien de corrompu |
| 5 | Le fichier existe déjà ou est ouvert dans un autre programme | Renommage proposé, pas d'écrasement silencieux |
| 6 | Serveur sans `Range` ou qui renvoie une page d'erreur HTML avec un code 200 | Repli mono-connexion ; détection du type de contenu inattendu |
| 7 | Collage d'un énorme texte ou d'une URL de 10 000 caractères | Longueur limitée, message de validation |
| 8 | Saisie d'une limite de débit avec virgule décimale (« 1,5 ») | Lecture selon la culture de l'utilisateur, pas de plantage |
| 9 | Lien YouTube expiré, privé ou supprimé | Message exploitable, la playlist continue |
| 10 | Chemin de plus de 260 caractères, ou 4 000 éléments dans la liste | Gestion des chemins longs ; liste virtualisée |

Chaque ligne sera **implémentée et testée** dans le jalon concerné (voir [CONTRIBUTING.md](CONTRIBUTING.md) §Tests).

---

## 8. Prérequis, compilation et lancement

**Prérequis :** Windows 10 ou 11, [SDK .NET 10](https://dotnet.microsoft.com/download), Git, un éditeur (Visual Studio 2022+ ou Rider). Pour le jalon 3 : **FFmpeg** (par exemple `winget install Gyan.FFmpeg`, ou binaire officiel depuis ffmpeg.org).

```bash
git clone https://github.com/Rin-svg/X-save.git
cd X-save

dotnet restore
dotnet build -warnaserror
dotnet test HyperFetch.slnx
dotnet run --project src/HyperFetch.UI
```

Le jalon 1 est terminé : le moteur utilise des plages HTTP parallèles lorsque le serveur les prend en charge, journalise les plages terminées pour les reprendre après une coupure ou un arrêt brutal, et retombe en connexion unique si le serveur ignore `Range`. Les paramètres sont enregistrés dans `%APPDATA%\HyperFetch\settings.json`. Les tests du moteur, de la reprise après arrêt de processus et de la virtualisation WPF sur 1 000 éléments sont inclus dans la solution. Le benchmark local et ses résultats sont décrits dans [docs/benchmark.md](docs/benchmark.md).

**Benchmark (J1) :**

```bash
dotnet run --project tools/HyperFetch.Bench -c Release -- --help
```

**Publication (J5) :**

```bash
dotnet publish src/HyperFetch.UI -c Release -r win-x64 --self-contained false
```

---

## 9. Limites connues (anticipées)

- **Extraction YouTube fragile** : YouTube modifie régulièrement son site ; l'extraction peut casser du jour au lendemain jusqu'à la mise à jour de la bibliothèque. Le repli `yt-dlp` réduit le risque sans le supprimer.
- **Plafonds imposés par les serveurs** : débit par IP, nombre de connexions, liens signés qui expirent, protections anti-bot.
- **Parseurs de catalogue fragiles** : une source HTML change de structure sans prévenir ; le flux RSS est plus stable mais pas garanti.
- **Torrents** : sans pairs, pas de téléchargement ; certains réseaux (entreprise, campus, FAI) bloquent ou brident le protocole BitTorrent.
- **Windows uniquement** (WPF) ; les couches hors interface restent portables si un portage Avalonia est un jour décidé.
- **Le « ×100 »** n'est pas garanti (voir §4.4).

---

## 10. Avertissement légal et licences

- N'utilisez HyperFetch que pour télécharger **du contenu dont vous avez le droit**. Les conditions d'utilisation de YouTube interdisent en général le téléchargement en dehors des fonctions officielles ; les repacks de jeux sont souvent des copies modifiées de logiciels commerciaux. **Chaque utilisateur est responsable de l'usage qu'il fait de l'outil.**
- Le dépôt **ne contient et ne distribue aucun contenu protégé**. Les tests et benchmarks utilisent uniquement des contenus libres (distributions Linux, films Blender, fichiers générés localement).
- Aucun parseur dédié à un site tiers n'est garanti : le module de catalogue est conçu comme un lecteur générique de flux et de pages.
- **Licences des dépendances** (à vérifier à l'épinglage de chaque version) : MonoTorrent (MIT), YoutubeExplode (LGPL-3.0), CommunityToolkit.Mvvm (MIT), Serilog (Apache-2.0), xUnit (Apache-2.0). **FFmpeg** (LGPL ou GPL selon la construction) est utilisé comme **programme externe** et n'est pas intégré au dépôt.
- La licence du projet lui-même sera choisie par l'équipe avant la première publication (ajouter un fichier `LICENSE`).

---

## 11. Contribuer

Toute l'organisation du travail sur GitHub (branches, issues, commits, pull requests, revues, tests, intégration continue) est décrite dans **[CONTRIBUTING.md](CONTRIBUTING.md)**. À lire avant la première ligne de code.
