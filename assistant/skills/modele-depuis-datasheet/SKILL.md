---
name: modele-depuis-datasheet
description: Générer le modèle SPICE d'une diode, d'un transistor bipolaire, d'un MOSFET ou d'un JFET à partir de sa datasheet (PDF) avec Silx. À utiliser quand l'utilisateur donne une datasheet ou une référence de composant discret et demande un modèle, ou veut un modèle « conforme à la datasheet » plutôt qu'un modèle générique.
---

# Modèle depuis une datasheet (diode, bipolaire, MOSFET, JFET)

Silx calcule le modèle ; **vous lisez le document et recopiez des valeurs avec leur source**. Vous ne calculez aucun
paramètre (Is, Bf, Kp, Rd, Tf…) : le calcul, la simulation et la comparaison à la datasheet sont faits par les outils.

## Démarche

1. **Un modèle officiel existe-t-il ?** Si le fabricant fournit un fichier `.lib`/`.mod`, proposez de l'importer
   (il est plus fiable qu'un modèle généré). Générez seulement s'il n'y en a pas, ou à la demande de l'utilisateur.
2. `describe_datasheet_format` : la consigne et, par famille (`diode`, `bipolaire`, `mosfet`, `jfet`), les grandeurs attendues et leurs conditions.
3. Lisez le PDF. Dans le tableau « Electrical Characteristics », recopiez ce que la famille demande :
   - **diode** : Vf (3 courants ou plus), Cj (une ligne par tension inverse, avec f), Trr (If, Ir ou Vr, Irr, Rl), Vbr (min), Ir (informatif) ;
   - **bipolaire** : hFE (un point par courant, avec Vce), Vbe (Ic, Vce), VceSat et VbeSat (Ic, Ib), Cobo (Vcb, f), Cibo (Veb, f), fT (Ic, Vce, f),
     ts et tf (Ic, Ib1, Ib2, Vcc), et Ic(Vce) à Ib fixé si la figure de sortie est lisible (donne la tension d'Early) ;
   - **mosfet** : Vth (Id de test), Rds(on) (Vgs, Id), gfs (Vds, Id), Ciss/Coss/Crss (Vds, f), Vsd (Is), points Id(Vgs) ;
   - **jfet** : Idss, Vgs(off) (valeur absolue, avec Id de test), gfs, gos, Ciss/Crss (Vds, Vgs).
4. Recopiez en **unités SI** et en **valeurs absolues** (715 mV → 0.715 ; 4 pF → 4e-12 ; un PNP a Vbe = 0.65 ; un canal P a Vth = 2), min, typ et max
   **séparés**, avec la **page** et la **citation exacte** de la ligne. Ne devinez rien : une valeur illisible ou ambiguë est omise, et vous le dites.
5. **Courbes.** Quand le tableau ne donne qu'une valeur et que la figure montre l'évolution (hFE en fonction de Ic, Id en fonction de Vgs, Cobo en
   fonction de Vcb), relevez 4 à 10 points le long de la courbe dans `courbes` (grandeur en ordonnée, condition en abscisse, autres conditions de la
   figure, points [x, y] en SI, figure, page) et donnez l'**incertitude** réaliste de votre lecture (0.08 = ±8 % par défaut ; davantage si la figure est
   petite). Une lecture sur figure est moins sûre qu'une valeur de tableau : dites-le à l'utilisateur.
6. `generate_model` (famille, polarité N ou P, composant, document, valeurs, courbes) → un identifiant (`m1`…), les paramètres avec leur origine
   (calibré ou défaut du gabarit), le texte SPICE et le **rapport de validation** (chaque valeur de la datasheet simulée, écart, verdict).
7. **Montrez à l'utilisateur** : les valeurs recopiées (pour qu'il les compare au PDF), le rapport d'écarts, et ce qui n'est pas calibré
   (« Br, Ne par défaut »…). Dites clairement ce que le statut « validé » prouve : le modèle reproduit **les points de la datasheet**,
   pas forcément le comportement ailleurs (surtout sans valeur de contrôle).
8. Seulement après son accord : `save_model` avec `accord_utilisateur = true`. Le composant apparaît dans la palette (Diode, Bipolaire NPN/PNP, MOSFET canal N/P, JFET).

## À savoir

- Gardez une ou deux valeurs en `calage = false` : simulées et comparées sans servir au calage, elles prouvent le modèle ailleurs.
- Valeur « max » seule (pas de typique) : le modèle suit le pire cas publié ; dites-le.
- Diode avec un ou deux points Vf, ou bipolaire avec un seul hFE : paramètres par défaut, fiables seulement près du point donné. Plus de points, meilleur modèle.
- Des écarts hors tolérance viennent presque toujours d'une valeur mal recopiée (unité, condition) : relisez le PDF avant de conclure.
  Ne contournez jamais avec `accepter_ecarts` sans que l'utilisateur ait vu le rapport et le veuille.
- MOSFET : le modèle est de niveau 1 (loi quadratique) ; si Rds(on) et gfs ne se concilient pas, Silx respecte Rds(on) et le signale.
  Crss est fixe : seule la valeur à la plus haute tension sert au calage, les autres sont informatives.
- Fuite inverse, claquage progressif, température et charge de grille ne sont pas modélisés : informatif ou absent.
- Zener, logique : pas encore pris en charge ; ne fabriquez pas de modèle à la main pour les remplacer sans le dire (voir `spice-bonnes-pratiques`).
