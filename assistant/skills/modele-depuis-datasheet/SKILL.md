---
name: modele-depuis-datasheet
description: Générer le modèle SPICE d'une diode à partir de sa datasheet (PDF) avec Silx. À utiliser quand l'utilisateur donne une datasheet ou une référence de diode et demande un modèle, ou veut un modèle « conforme à la datasheet » plutôt qu'un modèle générique.
---

# Modèle de diode depuis une datasheet

Silx calcule le modèle ; **vous lisez le document et recopiez des valeurs avec leur source**. Vous ne calculez aucun
paramètre (Is, N, Rs, Cjo, Tt…) : le calcul, la simulation et la comparaison à la datasheet sont faits par les outils.

## Démarche

1. **Un modèle officiel existe-t-il ?** Si le fabricant fournit un fichier `.lib`/`.mod`, proposez de l'importer
   (il est plus fiable qu'un modèle généré). Générez seulement s'il n'y en a pas, ou à la demande de l'utilisateur.
2. `describe_datasheet_format` : la consigne et les grandeurs attendues (Vf, Cj, Trr, Vbr, Ir).
3. Lisez le PDF. Dans le tableau « Electrical Characteristics » :
   - **Vf** : une ligne par courant (si le document en donne plusieurs : prenez-les tous, au moins 3 si possible) ;
   - **Cj** (ou CT) : une ligne par tension inverse, avec la fréquence ;
   - **Trr** : avec If et, selon le document, Ir ou Vr, Irr, Rl ;
   - **Vbr** (min) avec le courant de test ; **Ir** (fuite, informatif).
4. Recopiez en **unités SI** (715 mV → 0.715 ; 4 pF → 4e-12 ; 4 ns → 4e-9), min, typ et max **séparés**, avec la **page** et la
   **citation exacte** de la ligne. Ne devinez rien : une valeur illisible ou ambiguë est omise, et vous le dites.
5. `generate_diode_model` → un identifiant (`m1`…), les paramètres avec leur origine (calibré ou défaut du gabarit),
   le texte SPICE et le **rapport de validation** (chaque valeur de la datasheet simulée, écart, verdict).
6. **Montrez à l'utilisateur** : les valeurs recopiées (pour qu'il les compare au PDF), le rapport d'écarts, et ce qui n'est pas calibré
   (« Vj, Tt par défaut »…). Dites clairement ce que le statut « validé » prouve : le modèle reproduit **les points de la datasheet**,
   pas forcément le comportement ailleurs (surtout sans valeur de contrôle).
7. Seulement après son accord : `save_model` avec `accord_utilisateur = true`. Le composant apparaît dans la palette (catégorie Diode).

## À savoir

- Valeur « max » seule (pas de typique) : le modèle suit le pire cas publié ; dites-le.
- Un seul point Vf, ou deux : N est une valeur par défaut. Mieux vaut trois points ou plus.
- Des écarts hors tolérance viennent presque toujours d'une valeur mal recopiée (unité, condition) : relisez le PDF avant de conclure.
  Ne contournez jamais avec `accepter_ecarts` sans que l'utilisateur ait vu le rapport et le veuille.
- Valeurs de contrôle : `calage = false` sur une ligne la simule et la compare sans l'utiliser pour caler. Utile pour prouver le modèle.
- La fuite inverse (Ir), le claquage progressif et la température ne sont pas modélisés par le gabarit de base : informatif seulement.
- Zener, transistors, MOSFET, logique : pas encore pris en charge ; ne fabriquez pas de modèle à la main pour les remplacer
  sans le dire (voir `spice-bonnes-pratiques`).
