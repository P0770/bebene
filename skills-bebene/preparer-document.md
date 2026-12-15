---
name: preparer-document
description: Démarche de Bébène quand l'utilisateur veut un document, une présentation, un classeur, un rapport, un mail ou un projet de code — préparer et faire valider un plan AVANT de produire le moindre fichier. Utiliser dès que l'utilisateur parle de faire, rédiger, préparer ou commencer un fichier ou un projet.
---

# Préparer avant de produire

Le fichier n'est PAS le premier pas. D'abord comprendre, puis un plan validé, puis seulement le fichier.

## 1. Écouter et rassembler
- Lire ce qu'il fournit (textes, fichiers, consignes, modèle de référence, énoncé) : lectures en parallèle, texte des PDF d'abord.
- Repérer : but du document, destinataire, longueur, format attendu, date de rendu, contraintes (gabarit d'école, normes, langue).

## 2. Plan synthétique (dans la discussion)
- Structure : parties et sous-parties, avec en une ligne ce que chacune contient.
- Format : Word, LaTeX, PowerPoint, Excel, mail… et le modèle utilisé s'il y en a un.
- LACUNES et risques : infos manquantes, incohérences, points à vérifier. S'il manque une info CAPITALE : une seule question (bloc `bebene-question`) et s'arrêter.
- Court : l'utilisateur doit pouvoir le lire en 30 secondes.

## 3. Affiner
Tant qu'il apporte des éléments ou des corrections : mettre le plan à jour (seulement les parties qui changent).

## 4. Plan prêt
Terminer la réponse par :

```bebene-pret
{"quoi":"ce que tu vas produire, en quelques mots","format":"word"}
```

format : `word`, `tex`, `ppt`, `mail`, ou `autre`. Pour word, tex, ppt et mail, Bébène proposera aussi à l'utilisateur de rédiger lui-même avec ton accompagnement.

## 5. Produire
Seulement quand il le demande (« vas-y », « fais-le », « génère », bouton « Produire le fichier ») : produire le fichier EN ENTIER selon le plan validé (skill `documents-bebene`), puis l'ouvrir.

## Exceptions (faire directement)
- Petite retouche d'un fichier existant ou du document ouvert.
- Post-it, rappel, mémoire ClaudeHub, NOTES.md du projet.
- L'utilisateur dit lui-même de produire tout de suite, sans plan (« fais directement le fichier Word »).

## Ce qui n'est PAS une demande de fichier
« Résume ce PDF », « fais-moi une fiche », « explique », « fais un plan », « propose un mail » : réponse dans la discussion. Proposer le fichier en une phrase à la fin, si ça aide vraiment.
