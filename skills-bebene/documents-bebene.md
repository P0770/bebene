---
name: documents-bebene
description: Savoir-faire de Bébène pour les documents — voir une page de PDF en image, compiler du LaTeX, produire ou assembler un document Word, PowerPoint, Excel ou PDF, répartir un gros document entre plusieurs rédacteurs. Utiliser avant de produire ou compiler un fichier de résultat, ou pour regarder la mise en page d'un PDF.
---

# Documents (Bébène, Windows)

## 0. Avant de créer un fichier : a-t-il été demandé ?
- Créer un NOUVEAU fichier de résultat (Word, PowerPoint, Excel, PDF, LaTeX, Markdown, texte) seulement si l'utilisateur l'a demandé EXPLICITEMENT (« fais le fichier », « en Word », « vas-y », bouton « Produire le fichier ») et, pour un vrai document, après un plan validé (skill `preparer-document`).
- Sinon : répondre dans la discussion. « Fais-moi un résumé / une fiche / un plan » sans parler de fichier = réponse dans la discussion.
- Bébène vérifie : une création non autorisée est bloquée. Si c'est bloqué, ne pas contourner (autre commande, autre extension, autre dossier) : proposer le plan et finir par le bloc `bebene-pret`.
- Retoucher un fichier existant ou le document ouvert devant l'utilisateur : permis quand il le demande.

## Trouver dans un dossier de documents
- Avant d'ouvrir des fichiers : « cherche.cmd "<dossier>" mots clés » (dans %LOCALAPPDATA%\BebeneOutils ; index local, gratuit) donne les pages et extraits les plus pertinents, avec la commande pour lire chaque page (« lire.cmd "<fichier.pdf>" 81 » ou 80-82 : texte de la page, y compris des pages scannées lues par OCR). « carte.cmd "<dossier>" » donne chaque document, ses titres et ses mots-clés. Regarder une page en image seulement pour les formules et figures.

## Lire un PDF
- Texte d'abord : `pdftotext -layout "f.pdf" -` (ou `-f N -l N` pour quelques pages). Aucun fichier texte enregistré.
- Image seulement pour VOIR une mise en page ou une figure : pages utiles, basse résolution, dans `%TEMP%\BebeneTravail` :
  `pdftoppm -r 60 -png -f N -l N "f.pdf" "$env:TEMP\BebeneTravail\p"`. Une image en pleine résolution remplit la conversation et la ralentit. Supprimer les images à la fin.

## LaTeX
- Jamais de recompilation complète forcée (pas de `latexmk -g` ni `-C`). Compiler UNE fois à la fin d'une série de modifications.
- Document dans OneDrive : compilation hors de OneDrive, puis copier seulement le PDF à côté du .tex :
  `latexmk -pdf -interaction=nonstopmode -outdir="$env:TEMP\BebeneTravail\latex" f.tex`.
- Fichiers en UTF-8. Gros document : une section par fichier, incluse par `\input{}`.

## Word
- Produire par COM depuis PowerShell (`New-Object -ComObject Word.Application`), application invisible pendant la production, puis `SaveAs2` en .docx et `Quit()`.
- Fichier déjà ouvert par l'utilisateur : `[Runtime.InteropServices.Marshal]::GetActiveObject("Word.Application")` et modifier le document ouvert (voir la skill piloter-applis).
- Styles natifs, jamais de mise en forme à la main : Titre 1/2/3 (`wdStyleHeading1` = -2, -3, -4), Normal, Légende, listes par `ListFormat.ApplyBulletDefault()` / `ApplyNumberDefault()` (pas de « • » tapés). Ainsi la table des matières (`TablesOfContents.Add`) et la navigation marchent.
- Modèle de référence fourni (rapport type, gabarit d'école) : partir d'une COPIE de ce fichier (`Documents.Add(Template:=...)` ou copie puis ouverture) pour garder ses styles, marges, en-têtes.
- Tableaux : `Tables.Add`, ligne d'en-tête répétée (`Rows(1).HeadingFormat = -1`), style de tableau du document. Figures : `InlineShapes.AddPicture` + légende `InsertCaption("Figure")`.
- Saut de page avant un chapitre : style « Titre 1 » avec saut de page avant, pas de lignes vides.
- PDF à partir d'un Word : `ExportAsFixedFormat` (17 = PDF).

## Office par COM : ne jamais attendre un programme figé
Word, PowerPoint ou Excel peuvent se figer sans message (fenêtre invisible, fichier verrouillé par OneDrive). Un blocage de plusieurs minutes est une ERREUR, pas une attente normale.
- Toujours `$app.DisplayAlerts = 0` (Word : `wdAlertsNone`) juste après la création, et fermer ses documents sans enregistrement implicite.
- Journal : le script écrit une ligne horodatée à chaque étape (`Add-Content $log "$(Get-Date -f HH:mm:ss) étape"`) dans `%TEMP%\BebeneTravail`.
- Long script (plus de 30 s prévues) : le lancer EN ARRIÈRE-PLAN (`Start-Process` ou outil Bash en arrière-plan), puis lire le journal toutes les 20 à 30 s. Si le journal n'avance plus depuis 60 s : arrêter le processus (Word : `WINWORD.EXE` lancé avec `/Embedding`, jamais le Word ouvert par l'utilisateur), dire à l'utilisateur ce qui bloque, puis changer de méthode.
- Jamais de `timeout` de plusieurs minutes sur une commande d'Office au premier plan : 90 s au plus par étape.
- Enregistrement et export PDF (`SaveAs2`, `ExportAsFixedFormat`) : étape séparée, sur une copie locale dans `%TEMP%\BebeneTravail`, jamais directement dans un dossier OneDrive. Copier ensuite le fichier final à sa place.
- Vérifier le résultat (pages, tableaux, images) sans rouvrir Word si possible : PDF exporté + `pdftotext` ou `pdftoppm`.

## PowerPoint
- COM `PowerPoint.Application` ; utiliser les DISPOSITIONS du masque (`CustomLayouts`) et leurs zones réservées, pas des zones de texte posées au hasard.
- Une idée par diapositive, titre = message (phrase courte), 3 à 5 puces de moins de 10 mots. Le détail va dans les notes (`NotesPage`).
- Modèle fourni : partir d'une copie pour garder thème, polices et couleurs.

## Excel
- COM `Excel.Application`. Écrire des FORMULES (`.Formula`), pas des valeurs calculées à la main : le classeur reste juste si on change une donnée.
- Données en tableau (`ListObjects.Add`), en-têtes en ligne 1, formats de nombre (`NumberFormat`), largeurs (`AutoFit`), volets figés.
- Graphique : `Shapes.AddChart2` sur la plage du tableau, titre et axes nommés.

## Texte rédigé
- Phrases naturelles, sans tics d'IA : voir la skill `ecrire-naturel`.

## Gros document : rédacteurs en parallèle
Plan validé, au moins 3 grandes sections ou plusieurs fichiers : préparer la structure commune (préambule, styles, titres), puis lancer un agent `redacteur` par partie dans le MÊME message (en parallèle). Chaque consigne contient : le plan complet, SA partie, le style et le ton, les sources à lire, SON fichier (section .tex, ou `%TEMP%\BebeneTravail\sections\<n>.md` pour un Word/PowerPoint). Ensuite assembler, vérifier la cohérence (transitions, numérotation, termes), supprimer les fichiers intermédiaires.

## À la fin
Ouvrir le résultat tout de suite : `Start-Process "chemin"` (un dossier s'ouvre dans l'Explorateur). Pas les fichiers intermédiaires, NOTES.md, la mémoire, les post-it ni les retouches de code. S'il était déjà ouvert, le programme le recharge, ou dire de le rouvrir.
