# Builder Silx en local sur macOS

Cette note décrit la chaîne de développement locale sur un Mac Apple Silicon : compiler, tester, lancer et empaqueter
Silx sans passer par la CI. Tout a été vérifié le 29 novembre 2026 sur macOS 26 (Darwin 25.5), SDK .NET 10.0.404.

## Prérequis

| Outil | Rôle | Installation |
| --- | --- | --- |
| SDK .NET 10 | build, tests, publication | script officiel `dotnet-install.sh` dans `~/.dotnet`, ou `brew install --cask dotnet-sdk` |
| ngspice (Homebrew) | moteur de simulation utilisé en développement | `brew install ngspice` |
| Xcode Command Line Tools | `cc`/`make` pour compiler le ngspice embarqué, `codesign`, `hdiutil` | `xcode-select --install` |

Vérifier :

```bash
dotnet --list-sdks      # 10.0.x
ngspice --version       # ngspice-47
xcode-select -p         # /Library/Developer/CommandLineTools
```

## Configuration du shell

Si le SDK est dans `~/.dotnet` (installation par script), il n'est **pas** dans le PATH par défaut : `which dotnet` ne
trouve rien alors que le SDK est bien là. Ajouter à `~/.zshrc` :

```bash
export DOTNET_ROOT="$HOME/.dotnet"
export PATH="$HOME/.dotnet:$HOME/.dotnet/tools:$PATH"
```

puis ouvrir un nouveau terminal. `DOTNET_ROOT` permet aux exécutables publiés non autonomes de trouver le runtime.

## Build et lancement

Depuis la racine du dépôt (il n'y a pas de fichier `.sln` : on vise chaque projet) :

```bash
dotnet build app/src/Silx.App -c Release
dotnet run --project app/src/Silx.App -c Release
```

Le premier `build` restaure les paquets NuGet ; les suivants prennent quelques secondes. En développement, Silx
utilise le ngspice de Homebrew (`/opt/homebrew/bin/ngspice` et ses modèles XSPICE dans `/opt/homebrew/lib/ngspice`).

Le serveur MCP se compile de la même façon :

```bash
dotnet build mcp/src/Silx.Mcp -c Release
```

## Tests

Quatre suites, une par module :

```bash
dotnet test socle-ngspice/tests/Silx.Core.Tests -c Release
dotnet test mesures/tests/Silx.Mesures.Tests -c Release
dotnet test mcp/tests/Silx.Mcp.Tests -c Release
dotnet test app/tests/Silx.App.Tests -c Release
```

Résultat de référence (29 novembre 2026) : 11 + 49 + 21 + 238 = 319 tests, tous verts. La suite de l'application est
la plus longue (environ 35 s), les autres durent une seconde ou moins.

## Paquet installable (Silx.app et .dmg)

### 1. Compiler le ngspice embarqué (une fois)

Le ngspice de Homebrew dépend de bibliothèques Homebrew ; il ne peut pas être copié tel quel dans l'application. Ce
script télécharge les sources officielles et compile un ngspice sans dépendance hors système (XSPICE et CIDER inclus) :

```bash
app/packaging/ngspice-construire.sh ~/dev/ngspice-embarque 47
```

Environ 1 min 20 sur un Mac M-series. Le résultat (`bin/ngspice`, `lib/ngspice/*.cm`) se réutilise pour tous les
paquets suivants ; ne le refaire que pour changer de version de ngspice. En fin de script, `otool -L` ne doit lister
que `libSystem` et `libc++`.

### 2. Construire l'application et l'image disque

```bash
NGSPICE_DIR=~/dev/ngspice-embarque app/packaging/paquet-macos.sh
```

Environ 20 s. Résultat :

- `app/build/Silx.app` : application autonome (runtime .NET inclus), avec `silx-mcp` à côté dans `Contents/MacOS` ;
- `app/build/Silx-<version>-osx-arm64.dmg` (environ 55 Mo).

Sans `NGSPICE_DIR`, l'application utilise le ngspice du système à l'exécution. Pour un Mac Intel : `RID=osx-x64`. La
version vient du dernier tag git (`0.1.0` par défaut), modifiable avec `VERSION=…`.

Pour essayer le paquet sans l'installer :

```bash
open app/build/Silx.app
```

## Pièges rencontrés

- **`dotnet` introuvable alors que le SDK est installé** : SDK dans `~/.dotnet` hors du PATH, voir « Configuration du
  shell ». En attendant, `~/.dotnet/dotnet` fonctionne directement.
- **Silx lancé par un outil qui se ferme tout seul** : un `dotnet run` lancé en tâche de fond s'arrête avec la session
  qui l'a démarré. Pour qu'il reste ouvert, le lancer détaché (`nohup dotnet run … &`) ou ouvrir `Silx.app`.
- **Le dossier `.delta/worktrees/`** peut contenir des copies du dépôt laissées par d'anciennes sessions : un `find`
  des projets y trouve des doublons. Toujours viser les chemins ci-dessus depuis la racine.
- **Silx et `silx-mcp` doivent partager les mêmes dépendances** : `paquet-macos.sh` s'arrête sur « diffère entre Silx
  et silx-mcp » si une version de paquet NuGet n'est pas alignée entre `app/` et `mcp/`.
- **Signature** : le script signe ad hoc (`codesign --sign -`), ce qui suffit pour lancer l'application sur son propre
  Mac. Pour la distribuer, il faudra une signature Developer ID et une notarisation.
