# Brancher une IA sur Silx : paramétrer le serveur MCP

Silx ne contient pas d'IA. Il fournit un **serveur MCP**, `silx-mcp`, qui donne à l'IA de votre choix (Claude Code,
Claude Desktop ou tout autre client MCP) des outils pour ouvrir vos projets, lancer simulations et campagnes, lire
verdicts, pire cas et courbes, et changer une valeur de composant. Chaque valeur que l'IA rapporte vient d'une
simulation ngspice.

Ce guide couvre :

1. [Ce qu'il faut savoir avant de commencer](#1-avant-de-commencer)
2. [Claude Code : installer le plugin Silx](#2-claude-code--installer-le-plugin-silx) (recommandé)
3. [Claude Code : déclarer le serveur seul](#3-claude-code--déclarer-le-serveur-seul)
4. [Claude Desktop](#4-claude-desktop)
5. [Autre client MCP, IA locale](#5-autre-client-mcp-ia-locale)
6. [Le mode direct : voir l'IA travailler dans Silx](#6-le-mode-direct--voir-lia-travailler-dans-silx)
7. [Vérifier et dépanner](#7-vérifier-et-dépanner)

## 1. Avant de commencer

![Le client IA lance silx-mcp, qui rejoint Silx s'il est ouvert ou travaille en arrière-plan sinon](captures/ia-schema.png)

- **Prérequis** : Silx installé dans `/Applications` (voir le [README](../../README.md#télécharger-silx-macos-apple-silicon)).
  Le serveur est livré dans le paquet, à côté de l'application, avec le même ngspice :
  `/Applications/Silx.app/Contents/MacOS/silx-mcp`. Rien d'autre à installer (ni .NET, ni ngspice).
- **Une seule fois** : vous déclarez le serveur dans votre client IA une fois pour toutes. C'est ensuite le client qui
  lance `silx-mcp` à chaque session et l'arrête à la fin ; vous ne le lancez jamais vous-même.
- **Silx ouvert ou non** : les deux marchent. Silx ouvert, l'IA travaille dans vos onglets et vous voyez chaque action
  ([mode direct](#6-le-mode-direct--voir-lia-travailler-dans-silx)). Silx fermé, le serveur travaille en arrière-plan
  sur les fichiers `.silx`. Vous pouvez ouvrir Silx en cours de session : le serveur le rejoint au prochain appel.
- **Rien sur le réseau** : le transport est stdio (le client parle au serveur par son entrée et sa sortie standard), et
  le serveur rejoint l'application par un socket local lisible par vous seul. Seul votre client IA parle à son
  fournisseur de modèle.
- **Silx installé ailleurs** que dans `/Applications` : remplacez le chemin dans toutes les commandes de ce guide.

## 2. Claude Code : installer le plugin Silx

Le plugin `assistant/` du dépôt déclare le serveur MCP **et** ajoute 22 Skills d'électronique (polarisation, bruit,
campagnes, RF, audio, capteurs, instrumentation…) que Claude charge quand la demande les concerne. C'est la voie
recommandée.

Dans une session Claude Code :

```text
/plugin marketplace add arkoan/silx      ← ajoute le catalogue décrit par .claude-plugin/marketplace.json du dépôt
/plugin install silx@silx                ← installe le plugin « silx » de ce catalogue (serveur MCP + Skills)
```

ou, depuis le terminal :

```bash
claude plugin marketplace add arkoan/silx
claude plugin install silx@silx
```

Relancez ensuite Claude Code. Le plugin est actif dans toutes vos sessions ; `/plugin` permet de le voir, le
désactiver ou le désinstaller.

- Mise à jour après une nouvelle version du plugin : `/plugin marketplace update silx`.
- Essai depuis une copie locale du dépôt (développement des Skills) : `claude --plugin-dir ./assistant`.
- Le serveur déclaré par le plugin s'appelle `silx` (fichier `assistant/.mcp.json`). **Ne le déclarez pas une
  seconde fois** avec `claude mcp add` : vous auriez deux serveurs Silx.

## 3. Claude Code : déclarer le serveur seul

Si vous voulez les outils sans les Skills :

```bash
claude mcp add --scope user silx -- /Applications/Silx.app/Contents/MacOS/silx-mcp
#              └─ portée      └─ nom   └─ commande lancée par Claude Code à chaque session
```

- `--scope user` : le serveur est disponible dans tous vos projets. Sans cette option, il ne vaut que pour le dossier
  courant (`local`) ; `--scope project` l'écrit dans un fichier `.mcp.json` à partager avec l'équipe.
- Contrôle : `claude mcp list` doit afficher `silx: … - ✓ Connected`. Dans une session, `/mcp` liste les serveurs et
  leurs outils.
- Retrait : `claude mcp remove silx --scope user`.

## 4. Claude Desktop

1. Claude Desktop › **Réglages** › **Développeur** › **Modifier la configuration**. Le bouton ouvre le fichier
   `~/Library/Application Support/Claude/claude_desktop_config.json` (créez-le s'il n'existe pas).
2. Ajoutez le serveur Silx dans `mcpServers` :

   ```jsonc
   {
     "mcpServers": {
       "silx": {                                                    // nom affiché dans Claude Desktop
         "command": "/Applications/Silx.app/Contents/MacOS/silx-mcp" // chemin absolu, sans argument
       }
     }
   }
   ```

   Le fichier réel est du JSON strict : ne recopiez pas les commentaires `//`. Si `mcpServers` contient déjà d'autres
   serveurs, ajoutez seulement le bloc `"silx": { … }` à la suite, séparé par une virgule.
3. Quittez complètement Claude Desktop (⌘Q, pas seulement la fenêtre) et rouvrez-le.
4. Dans une nouvelle conversation, le menu des outils (icône sous la zone de saisie) doit lister **silx** et ses
   outils. Demandez par exemple : « Ouvre la démo filtre RC dans Silx et simule ses bancs. »

**Skills dans Claude Desktop** : le fichier de configuration ne déclare que le serveur. Pour les Skills, zippez le
dossier de chacune (`assistant/skills/<nom>/`) et importez-la dans les réglages de Claude Desktop, section des Skills.

## 5. Autre client MCP, IA locale

Tout client compatible MCP (y compris un client branché sur un modèle local) se configure de la même façon :

| Réglage | Valeur |
|---|---|
| Transport | stdio |
| Commande | `/Applications/Silx.app/Contents/MacOS/silx-mcp` |
| Arguments | aucun (voir les options ci-dessous) |

Les consignes de travail de l'IA (ne rapporter que des nombres issus d'un outil, confirmer par simulation…) sont
envoyées par le serveur lui-même à la connexion : elles valent quel que soit le client. Les Skills, elles, sont propres
à Claude.

## 6. Le mode direct : voir l'IA travailler dans Silx

Il n'y a rien à régler : dès que Silx est ouvert, `silx-mcp` lui passe les appels de l'IA. Dans la barre d'outils, le
badge **IA connectée** indique qu'un client est relié.

![Silx avec le badge « IA connectée » : l'IA a simulé le banc « Réponse en fréquence », verdicts et courbe affichés](captures/90-ia-simulation.png)

*L'IA a lancé la simulation du banc « Réponse en fréquence » : l'onglet et le banc passent au premier plan, les
verdicts et la courbe s'affichent, la barre d'état rappelle la dernière action (« IA : simule… »).*

Quand l'IA modifie le circuit, le composant changé est sélectionné et ⌘Z annule le changement :

![L'IA a changé R1 en 2,2 kΩ : la résistance est sélectionnée dans le circuit sous test](captures/91-ia-modification.png)

Pendant une opération longue (une campagne Monte-Carlo par exemple), le badge dit ce que fait l'IA et la barre d'état
montre la progression. Le bouton **Interrompre** arrête l'opération en cours et met l'IA en pause : ses appels suivants
sont refusés, avec la consigne de s'arrêter et de vous demander, jusqu'à ce que vous cliquiez **Reprendre**.

![Badge « IA : lance une campagne… », bouton Interrompre et progression 4/3000 dans la barre d'état](captures/92-ia-en-cours.png)

Bon à savoir :

- `list_projects` donne à l'IA vos onglets ouverts, y compris les modifications non enregistrées : l'onglet fait foi.
- L'IA ne ferme jamais un onglet modifié non enregistré, et n'écrase jamais un fichier sans qu'on le lui demande.
- L'IA et vous ne modifiez jamais le projet au même instant : ses outils passent l'un après l'autre sur le fil de
  l'interface.
- Une seule fenêtre Silx prend la liaison avec l'IA.
- Silx fermé pendant une opération : celle-ci se termine par une erreur lisible et la suite repart en arrière-plan.

## 7. Vérifier et dépanner

**Le serveur se lance-t-il ?** Dans le Terminal :

```bash
/Applications/Silx.app/Contents/MacOS/silx-mcp --version
```

doit afficher `silx-mcp <version>`. Si macOS bloque le programme (application non notarisée), ouvrez d'abord Silx une
fois par clic droit › **Ouvrir**, comme au premier lancement.

**Le client ne voit pas les outils** :

- Claude Code : `claude mcp list`, puis `/mcp` dans la session pour l'erreur détaillée.
- Claude Desktop : vérifiez que le JSON est valide (une virgule en trop suffit à tout bloquer) et que le chemin est
  exact ; journal du serveur dans `~/Library/Logs/Claude/mcp-server-silx.log`.

**L'IA ne travaille pas dans la fenêtre Silx** : vérifiez que Silx est ouvert et que le badge **IA connectée** est
visible. Pour voir les bascules entre mode direct et arrière-plan, ajoutez `SILX_MCP_JOURNAL=1` à l'environnement du
serveur (elles s'écrivent dans le journal ci-dessus).

**Options et variables d'environnement** (à mettre dans `"args"` et `"env"` de la configuration Claude Desktop, ou
avec `claude mcp add … --env NOM=valeur`) :

| Réglage | Effet |
|---|---|
| `--arriere-plan` | Ne rejoint jamais l'application : travail sur les fichiers, sans fenêtre |
| `SILX_DIRECT=off` | Désactive le mode direct (à mettre aussi côté application pour qu'elle n'écoute pas) |
| `SILX_DIRECT=<chemin>` | Autre emplacement du socket (par défaut `~/Library/Application Support/Silx/direct.sock`) |
| `SILX_MCP_JOURNAL=1` | Écrit les bascules direct / arrière-plan sur la sortie d'erreur |
| `SILX_DELAI_SIMULATION=<s>` | Durée maximale d'une simulation, en secondes (300 par défaut) |
| `SILX_NGSPICE=<chemin>` | Autre ngspice que celui livré avec Silx |

Exemple Claude Desktop avec journal :

```json
{
  "mcpServers": {
    "silx": {
      "command": "/Applications/Silx.app/Contents/MacOS/silx-mcp",
      "env": { "SILX_MCP_JOURNAL": "1" }
    }
  }
}
```

Liste détaillée des outils : [`mcp/README.md`](../../mcp/README.md#outils). Liste des Skills :
[`assistant/README.md`](../../assistant/README.md#skills-livrées).
