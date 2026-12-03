# Guide de contribution

Ce guide explique **comment l'équipe travaille ensemble sur GitHub** pour HyperFetch. Il est volontairement concret : si une règle n'est pas claire, ouvrez une discussion plutôt que de deviner.

Lisez d'abord le [README.md](README.md) (vision, architecture, jalons).

## Sommaire

1. [Principes](#1-principes)
2. [Mise en place](#2-mise-en-place)
3. [Organisation sur GitHub](#3-organisation-sur-github)
4. [Flux de travail pas à pas](#4-flux-de-travail-pas-à-pas)
5. [Branches](#5-branches)
6. [Messages de commit](#6-messages-de-commit)
7. [Règles de code](#7-règles-de-code)
8. [Tests](#8-tests)
9. [Pull requests](#9-pull-requests)
10. [Revue de code](#10-revue-de-code)
11. [Intégration continue](#11-intégration-continue)
12. [Conflits et synchronisation](#12-conflits-et-synchronisation)
13. [Sécurité et hygiène du dépôt](#13-sécurité-et-hygiène-du-dépôt)
14. [Répartition du travail](#14-répartition-du-travail)
15. [Définition de « terminé »](#15-définition-de--terminé-)
16. [Comportement attendu](#16-comportement-attendu)

---

## 1. Principes

- **`main` est toujours compilable et testée.** On n'y pousse jamais directement.
- **Petites contributions, souvent.** Une pull request (PR) = une idée = idéalement moins de 400 lignes modifiées.
- **Tout passe par une PR relue** par quelqu'un d'autre que l'auteur.
- **Pas de « ça marche chez moi ».** On ne déclare rien « terminé » sans avoir exécuté `dotnet build` et `dotnet test`, et on écrit honnêtement ce qui n'a pas pu être vérifié.
- **Un jalon à la fois.** On ne commence pas le jalon N+1 tant que les critères d'acceptation du jalon N ne sont pas validés (sauf accord explicite).

## 2. Mise en place

**Outils :** Windows 10/11, [SDK .NET 10](https://dotnet.microsoft.com/download), Git, Visual Studio 2022+ ou Rider.

```bash
git clone https://github.com/Rin-svg/X-save.git
cd X-save

# Identité Git (une seule fois par machine)
git config --global user.name  "Prénom Nom"
git config --global user.email "adresse@exemple.com"

# Fins de ligne : évite les conflits Windows/Linux
git config --global core.autocrlf input

dotnet restore
dotnet build -warnaserror
dotnet test
```

Si `dotnet build` ou `dotnet test` échoue sur un dépôt fraîchement cloné, **ne commencez pas à coder** : signalez-le dans une issue avec la version du SDK (`dotnet --version`) et le message d'erreur.

## 3. Organisation sur GitHub

L'équipe travaille dans **un dépôt unique** : les membres avec accès en écriture publient leurs branches de travail dans ce dépôt (pas de fork), puis proposent leurs changements par pull request. **Aucun contributeur ne pousse directement sur `main`** ; seul le propriétaire du dépôt peut contourner cette protection en tant qu'administrateur. Un contributeur externe passerait, lui, par un fork.

### Milestones (jalons)

Un milestone GitHub par jalon : **`J1`, `J2`, `J3`, `J4`, `J5`**. Chaque issue appartient à un milestone ; la barre de progression du milestone sert de tableau de bord.

### Issues

Toute tâche commence par une issue. Titre : `[J1] Segmentation dynamique des téléchargements`.

Contenu minimal :

```markdown
## Contexte
Pourquoi cette tâche existe (lien vers le README ou le critère d'acceptation concerné).

## Critères d'acceptation
- [ ] …
- [ ] …

## Scénarios à risque concernés
(ex. n°2 « fermeture en plein téléchargement », voir README §7)

## Tests attendus
Unitaires / ViewModel / sécurité / UI.
```

### Labels

| Famille | Labels |
|---|---|
| Jalon | `jalon:1` … `jalon:5` |
| Module | `module:core`, `module:downloads`, `module:torrents`, `module:media`, `module:catalog`, `module:ui`, `module:bench` |
| Type | `type:feature`, `type:bug`, `type:docs`, `type:test`, `type:chore`, `type:securite` |
| Priorité | `priorité:haute`, `priorité:normale`, `priorité:basse` |
| Autres | `bon-premier-ticket`, `bloqué`, `besoin-d-aide` |

### Tableau de suivi (GitHub Projects)

Colonnes : **Backlog → En cours → En revue → Terminé**.

- Une issue passe à *En cours* quand quelqu'un se l'assigne **et** crée sa branche.
- Elle passe à *En revue* quand la PR est ouverte.
- Elle passe à *Terminé* automatiquement à la fusion (grâce à `Closes #N`, voir §6).
- **Une personne = au plus 2 issues « En cours » en même temps.**

### Protection de `main`

La branche `main` du dépôt est protégée par GitHub :

- [x] Require a pull request before merging (**1 approbation minimum**)
- [x] Dismiss stale approvals when new commits are pushed
- [ ] Require status checks to pass (la CI, voir §11 ; à activer quand le workflow sera en place)
- [ ] Require conversation resolution before merging
- [ ] Require linear history
- [x] Do not allow force pushes / deletions
- [ ] Only allow **Squash and merge** (*Settings → General → Pull Requests*) et supprimer automatiquement les branches fusionnées

## 4. Flux de travail pas à pas

```bash
# 1. Partir d'une main à jour
git switch main
git pull --rebase

# 2. Créer sa branche (voir §5 pour le nommage)
git switch -c feat/j1-segmentation-dynamique

# 3. Coder, en petits commits
dotnet build -warnaserror
dotnet test
git add -p                       # relire ce qu'on commite
git commit -m "feat(downloads): répartit dynamiquement les segments entre connexions"

# 4. Publier la branche
git push -u origin feat/j1-segmentation-dynamique

# 5. Ouvrir la PR sur GitHub (remplir le modèle, §9)
# 6. Répondre aux revues, pousser les corrections sur la même branche
# 7. Après « Squash and merge » : nettoyer
git switch main
git pull --rebase
git branch -d feat/j1-segmentation-dynamique
```

## 5. Branches

Modèle **GitHub Flow** : une seule branche permanente (`main`), des branches courtes qui en partent et y reviennent.

**Nommage :** `<type>/<jalon>-<description-courte-en-minuscules>`

| Type | Usage | Exemple |
|---|---|---|
| `feat` | nouvelle fonctionnalité | `feat/j2-ouverture-magnet` |
| `fix` | correction de bug | `fix/j1-reprise-apres-coupure` |
| `test` | ajout ou amélioration de tests | `test/j1-fichiers-hostiles` |
| `docs` | documentation | `docs/j1-methode-benchmark` |
| `refactor` | restructuration sans changer le comportement | `refactor/j1-extraction-sondage` |
| `chore` | outillage, dépendances, CI | `chore/j1-ci-github-actions` |

Règles : durée de vie **courte** (quelques jours au plus), une branche = une issue, jamais de travail à plusieurs sur la même branche sans l'avoir convenu.

## 6. Messages de commit

Format **Conventional Commits**, en français :

```
<type>(<module>): <résumé à l'impératif, 72 caractères max>

<corps facultatif : POURQUOI ce changement, pas seulement quoi>

Closes #12
```

- **Types :** `feat`, `fix`, `docs`, `test`, `refactor`, `perf`, `chore`, `ci`.
- **Modules :** `core`, `downloads`, `torrents`, `media`, `catalog`, `viewmodels`, `ui`, `bench`, `infra`, `docs`.

Exemples :

```
feat(downloads): ajoute la reprise à partir du journal des plages
fix(ui): empêche le double démarrage d'un téléchargement
perf(downloads): écrit sur disque avec RandomAccess.WriteAsync
test(torrents): refuse un .torrent contenant des chemins "../"
```

Un commit = un changement logique. Pas de « wip », « fix », « truc ».

## 7. Règles de code

### Architecture

- Respecter le découpage du README §3 : `UI → ViewModels → Core ← modules / Infrastructure`.
- **Aucune logique dans le code-behind XAML.** Le code-behind ne contient que ce qui est strictement lié à la vue.
- Un ViewModel ne connaît ni `Window`, ni `MessageBox`, ni `Dispatcher` : il passe par une interface (`IDialogService`, etc.) remplaçable dans les tests.
- Pas de *service locator*, pas de singleton statique global : tout passe par le constructeur (injection de dépendances).
- **Un fichier = une responsabilité.**

### Règles non négociables

1. **Valider toute entrée externe** (saisie, URL, fichier, réponse réseau, presse-papiers, `.torrent`, flux RSS) avant usage, côté `Core`/ViewModel, jamais seulement dans la vue.
2. **Chemins de fichiers** : jamais de concaténation directe d'un nom venant de l'extérieur ; résoudre puis vérifier que le résultat reste dans le dossier autorisé.
3. **Processus externes (FFmpeg, ouverture de fichiers)** : `UseShellExecute = false` et `ArgumentList`. Jamais d'exécution automatique d'un fichier téléchargé.
4. **Réseau** : validation TLS jamais désactivée, schémas `http`/`https`/`magnet` uniquement, redirections bornées, timeouts explicites, tailles maximales.
5. **Asynchronisme** : pas de `async void` (sauf gestionnaire d'événement), pas de `.Result` / `.Wait()` sur le thread UI, `CancellationToken` en dernier paramètre de toute opération longue, `ConfigureAwait(false)` dans les modules (pas dans les ViewModels).
6. **Ré-entrance** : toute action déclenchable par clic est protégée contre le double déclenchement (`[RelayCommand]` asynchrone).
7. **Exceptions** : types précis, jamais de `catch {}` vide ; message clair pour l'utilisateur, **détail complet dans le journal**.
8. **Ne jamais perdre de données** : écriture atomique (fichier temporaire puis remplacement), reprise après arrêt brutal.
9. **Secrets** : jamais en dur, jamais dans les journaux (pas de cookies, jetons ni URL signées complètes).
10. **SQL** : requêtes paramétrées uniquement. **Sérialisation** : `System.Text.Json`, jamais `BinaryFormatter`.
11. **Aucune valeur magique** : limites, délais et tailles sont des constantes nommées et commentées.

### Style

- `Directory.Build.props` et `.editorconfig` du dépôt font foi : nullabilité activée, avertissements traités comme des erreurs.
- Avant de pousser : `dotnet format` puis `dotnet build -warnaserror`.
- **Les commentaires expliquent le *pourquoi*** (pas ce que fait la ligne). Un débutant de l'équipe doit pouvoir suivre la logique.
- Code **complet** : pas de `// TODO` ni de portion laissée vide dans une PR. Si une partie est hors périmètre, créer une issue et la lier.
- Noms de types et de membres en anglais (`DownloadSegment`, `PauseAsync`) ; commentaires, messages utilisateur et documentation en français.

## 8. Tests

Les tests sont livrés **avec** le code, dans la même PR.

| Couche | Ce qu'on teste |
|---|---|
| `Core` et modules | Chemin normal, limites, **entrées hostiles**, annulation |
| `ViewModels` | Commandes, validation, annulation, ré-entrance (double-clic) |
| `Security.Tests` | Chemins `../`, schémas interdits, torrents et flux piégés, injection dans les arguments de processus |
| `UI.Tests` (FlaUI, Windows) | Parcours critiques uniquement (ajouter, pause, reprise, fermeture) |

Règles :

- **Pas de réseau externe dans les tests automatiques** : serveur local (Kestrel) ou faux (`fakes`) injectés par interface.
- Chaque ligne de la matrice « scénarios à risque » (README §7) pertinente pour le jalon a **son test**.
- Nom des tests : `Methode_Scenario_ResultatAttendu` (ex. `Resume_AfterNetworkCut_DoesNotRedownloadCompletedRanges`).
- Un test qui ne peut jamais échouer ne prouve rien : en cas de doute, **casser volontairement le code** pour vérifier que le test rougit.
- **Données de test légales uniquement** : fichiers générés localement, distributions Linux, films Blender sous licence libre. **Jamais** de contenu protégé dans les tests, les benchmarks, les captures d'écran ni les issues.

```bash
dotnet test                                                # tout (sous Windows)
dotnet test --filter "FullyQualifiedName!~UI.Tests"        # sans les tests d'interface
```

## 9. Pull requests

- Ouvrir la PR **tôt** (en *Draft*) si on veut un avis ; la passer en *Ready for review* quand c'est prêt.
- Titre au même format que les commits : `feat(downloads): …`
- Lier l'issue : `Closes #12`.
- **Taille** : si la PR dépasse ~400 lignes, la découper (ou expliquer pourquoi c'est impossible).
- Ajouter, si l'interface change, **une capture d'écran** (sans contenu protégé).

**Modèle de description (à copier dans la PR) :**

```markdown
## Ce que fait cette PR
…

## Pourquoi
(issue liée, critère d'acceptation visé)

## Comment je l'ai vérifié
- [ ] `dotnet build -warnaserror` : OK
- [ ] `dotnet test` : OK (nombre de tests, dont nouveaux : …)
- [ ] Test manuel : …
- Non vérifié / limites : … (écrire « rien » seulement si c'est vrai)

## Checklist
- [ ] Aucune logique dans le code-behind
- [ ] Entrées externes validées, chemins sécurisés
- [ ] `async` / `CancellationToken` / double-clic traités
- [ ] Erreurs : message utilisateur clair + détail dans le journal
- [ ] Tests ajoutés (normal, limites, hostile, annulation)
- [ ] Aucun secret, aucun binaire, aucun contenu protégé commité
- [ ] README mis à jour si le périmètre ou le statut d'un jalon change
```

## 10. Revue de code

**Pour l'auteur**

- Relisez votre propre PR sur GitHub avant de demander une revue.
- Répondez à **chaque** commentaire (correction faite, ou argumentation). Seul le relecteur résout la conversation.

**Pour le relecteur**

- Répondre sous **48 h ouvrées** (au moins pour dire « pas disponible, je passe la main »).
- Vérifier : la PR fait ce que l'issue demande ; le code est compréhensible ; **les cas d'erreur sont gérés** ; les tests prouvent quelque chose ; les règles du §7 sont respectées.
- Distinguer le **bloquant** (« à corriger avant fusion ») du **suggéré** (préfixe `nit:`).
- Critiquer le code, jamais la personne. Poser des questions plutôt que donner des ordres (« Que se passe-t-il si le serveur ferme la connexion ici ? »).
- Idéalement, **cloner la branche et lancer les tests** sur les PR qui touchent le moteur de téléchargement.

**Fusion :** *Squash and merge*, par l'auteur, une fois l'approbation obtenue et la CI verte. Le titre de la PR devient le message de commit sur `main`.

## 11. Intégration continue

Un workflow GitHub Actions (ajouté au **jalon 1**, dans `.github/workflows/`) s'exécute à chaque PR :

| Étape | Commande |
|---|---|
| Restauration | `dotnet restore` |
| Compilation stricte | `dotnet build -warnaserror` |
| Formatage | `dotnet format --verify-no-changes` |
| Tests (couches portables, sous Linux **et** Windows) | `dotnet test --filter "FullyQualifiedName!~UI.Tests"` |
| Tests d'interface (Windows) | `dotnet test` sur `UI.Tests` |
| Audit des dépendances | audit NuGet + Dependabot |

Une PR dont la CI est rouge **ne se fusionne pas**. Si la CI échoue pour une raison étrangère à la PR, ouvrir une issue `type:chore` plutôt que de contourner.

## 12. Conflits et synchronisation

```bash
# Mettre sa branche à jour par rapport à main (de préférence à chaque début de journée)
git fetch origin
git rebase origin/main

# Après un rebase, la branche (la vôtre seule) doit être republiée :
git push --force-with-lease
```

- `--force-with-lease` **uniquement sur votre propre branche de travail**. **Jamais** de `--force` sur `main`.
- En cas de conflit : résolvez-le fichier par fichier, relancez `dotnet build` et `dotnet test`, puis `git rebase --continue`. En cas de doute, demandez à l'auteur de l'autre modification plutôt que d'« écraser ».
- Fichiers partagés sensibles (`HyperFetch.sln`, `Directory.Build.props`, composition root `App.xaml.cs`) : prévenez l'équipe avant de les modifier et faites des PR **courtes**.

## 13. Sécurité et hygiène du dépôt

- **Jamais** de secrets, jetons, cookies, mots de passe ni URL signées dans le code, les tests, les journaux ou les issues.
- **Ne commitez pas** : `bin/`, `obj/`, `.vs/`, `.idea/`, `*.user`, binaires FFmpeg, fichiers téléchargés, `*.part`, journaux, fichiers de paramètres locaux. Générer le `.gitignore` avec `dotnet new gitignore` et y ajouter ces cas.
- Activer sur le dépôt : **Dependabot**, **secret scanning**, **audit NuGet** (`NuGetAudit`).
- Toute nouvelle dépendance : justification dans la PR (rôle, licence, maintenance, alternative écartée), version stable vérifiée sur nuget.org.
- **Signaler une vulnérabilité** : en privé via *Security → Report a vulnerability* (GitHub Security Advisories), pas dans une issue publique.

## 14. Répartition du travail

Chaque jalon a **un responsable** (garant du périmètre, des critères d'acceptation et du statut dans le README) et **au moins un relecteur principal** différent. À remplir par l'équipe :

| Jalon | Responsable | Relecteur principal | Autres contributeurs |
|---|---|---|---|
| J1 — Socle + téléchargements | | | |
| J2 — BitTorrent | | | |
| J3 — YouTube / MP3 | | | |
| J4 — Catalogue | | | |
| J5 — Compléments + finalisation | | | |

Le responsable d'un jalon **découpe le jalon en issues** (une issue = une PR ≤ 400 lignes quand c'est possible) et le fait valider par l'équipe avant de démarrer. Penser à alterner : une personne qui n'a jamais touché au moteur doit pouvoir le relire.

## 15. Définition de « terminé »

Une issue est terminée quand :

- [ ] Le code est complet (aucun `TODO`, aucune portion tronquée).
- [ ] Les critères d'acceptation de l'issue sont cochés.
- [ ] `dotnet build -warnaserror` et `dotnet test` passent en local et en CI.
- [ ] Les tests couvrent : chemin normal, limites, entrées hostiles, annulation, ré-entrance.
- [ ] Les entrées externes sont validées et les règles du §7 respectées.
- [ ] La PR a été relue et approuvée, puis fusionnée en *squash*.
- [ ] Le statut de vérification est écrit honnêtement dans la PR (exécuté / non exécuté, et pourquoi).

Un **jalon** est terminé quand toutes ses issues le sont, que **tous les critères d'acceptation du README §5** sont cochés, et que le tableau de statut du README est mis à jour (⬜ → ✅) dans une PR dédiée.

## 16. Comportement attendu

- Respect, bienveillance et franchise : on discute des idées, pas des personnes.
- On demande de l'aide tôt (`besoin-d-aide`) plutôt que de rester bloqué plusieurs jours.
- On reconnaît ses erreurs simplement ; on corrige, on avance.
- Les questions « bêtes » sont bienvenues : c'est ainsi que le code devient compréhensible pour tous.

Merci de contribuer !
