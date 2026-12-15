# Tests de Bébène : lance l'app installée en mode test et vérifie les pages HTML dans Edge (sans fenêtre).
# Usage : powershell -ExecutionPolicy Bypass -File tests\tests.ps1 [-Claude]
#   -Claude : ajoute le test réel des tâches en parallèle (2 conversations + 2e message dans la même session ; coûte quelques tokens Haiku)
# Résultat : une ligne OK / ÉCHEC par test ; les images sont dans %TEMP%\BebeneTests pour un coup d'œil.
param([switch]$Claude)
$ErrorActionPreference = 'Stop'
$src = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $env:USERPROFILE 'ClaudeCompanion\ClaudeCompanion.exe'
$out = Join-Path $env:TEMP 'BebeneTests'; New-Item -ItemType Directory -Force $out | Out-Null
$edge = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
$fails = 0
function Result($name, $ok, $detail) {
    if ($ok) { Write-Host ("OK      " + $name) -ForegroundColor Green }
    else { Write-Host ("ÉCHEC   " + $name + "  " + $detail) -ForegroundColor Red; $script:fails++ }
}
function RunApp($argsList, $timeoutSec = 60) {
    $p = Start-Process -FilePath $exe -ArgumentList $argsList -PassThru -WindowStyle Hidden
    if (-not $p.WaitForExit($timeoutSec * 1000)) { $p.Kill(); return $false }
    return $true
}

# 1) images du chat : poses, réponse prête, question, besoin de toi, progression, pendule
$imgs = @(
    @('poses', @('--preview', "$out\poses.png")),
    @('réponse prête (!)', @('--readytest', "$out\ready.png")),
    @('question (?)', @('--asktest', "$out\ask.png")),
    @('besoin de la souris', @('--handtest', "$out\hand-souris.png", 'souris')),
    @('besoin de voir un écran', @('--handtest', "$out\hand-ecran.png", 'ecran')),
    @('progression 3/5', @('--progtest', "$out\progress.png")),
    @('bulle vers la discussion', @('--thinktest', "$out\think.png")),
    @('chat porté (pendule)', @('--swingtest', "$out\swing.png"))
)
foreach ($t in $imgs) {
    $f = $t[1][1]; Remove-Item $f -ErrorAction SilentlyContinue
    $done = RunApp $t[1]
    Result ("image · " + $t[0]) ($done -and (Test-Path $f) -and (Get-Item $f).Length -gt 1000) "fichier absent ou vide"
}

# 2) gardien (Bébène ne peut pas se modifier lui-même) et commande de capture d'écran
Remove-Item "$out\guard.json" -ErrorAction SilentlyContinue
RunApp @('--guardtest', "$out\guard.json") | Out-Null
$gp = if (Test-Path "$out\guard.json") { (Get-Content "$out\guard.json" -Raw).Trim() } else { '' }   # chemin du fichier de réglages du gardien
$g = if ($gp -and (Test-Path $gp)) { Get-Content $gp -Raw } else { '' }
Result 'gardien prêt' ($g -match 'PreToolUse' -and $g -match 'garde') "settings du gardien inattendus"
function GuardExit($json, $run = '') {
  $psi = New-Object Diagnostics.ProcessStartInfo $exe, '--garde'
  $psi.UseShellExecute = $false; $psi.RedirectStandardInput = $true; $psi.RedirectStandardError = $true; $psi.CreateNoWindow = $true
  if ($run) { $psi.EnvironmentVariables['BEBENE_RUN'] = $run }
  $gpr = [Diagnostics.Process]::Start($psi); $gpr.StandardInput.Write($json); $gpr.StandardInput.Close()
  $gpr.StandardError.ReadToEnd() | Out-Null; $gpr.WaitForExit(); $gpr.ExitCode
}
$sw = [Diagnostics.Stopwatch]::StartNew()
$gBlock = GuardExit '{"tool_input":{"file_path":"C:\\Users\\x\\ClaudeCompanion\\ui.html"},"cwd":"C:\\Users\\x"}'
$gFree = GuardExit '{"tool_input":{"command":"ls Documents"},"cwd":"C:\\Users\\x"}'
Result 'gardien : bloque Bébène, laisse le reste' ($gBlock -eq 2 -and $gFree -eq 0) "codes $gBlock / $gFree"
Write-Host ("        gardien : {0} ms par action" -f [int]($sw.ElapsedMilliseconds / 2))

# verrou « préparer avant de produire » : nouveau document bloqué sans autorisation du tour ; existant, NOTES.md, hors Bébène = libres
$prep = (Get-ItemProperty HKCU:\Software\ClaudeCompanion -Name Prepare -ErrorAction SilentlyContinue).Prepare
if ($prep -eq 0) { Write-Host "        verrou de production non testé (réglage Préparer coupé)" }
else {
  $run = [guid]::NewGuid().ToString('N'); $permit = Join-Path $env:LOCALAPPDATA "ClaudeCompanion\produire\$run"
  $dd = Join-Path $out 'doclock'; New-Item -ItemType Directory -Force $dd | Out-Null; Set-Content "$dd\existe.docx" 'x'
  $j = { param($tool, $k, $v) '{"tool_name":"' + $tool + '","tool_input":{"' + $k + '":' + ($v | ConvertTo-Json) + '},"cwd":"C:\\Users\\x"}' }
  $newDoc = & $j 'Write' 'file_path' 'C:\Users\x\Documents\fiche.docx'
  $c1 = GuardExit $newDoc $run                                                   # nouveau document : bloqué
  $c2 = GuardExit (& $j 'Write' 'file_path' "$dd\existe.docx") $run              # fichier existant : libre
  $c3 = GuardExit (& $j 'Write' 'file_path' 'C:\Users\x\OneDrive\ClaudeHub\projets\p\NOTES.md') $run
  $c4 = GuardExit (& $j 'Bash' 'command' 'powershell -c "$w=New-Object -ComObject Word.Application; $d=$w.Documents.Add()"') $run
  $c5 = GuardExit $newDoc ''                                                     # hors conversation de Bébène : libre
  New-Item -ItemType Directory -Force (Split-Path $permit) | Out-Null; Set-Content $permit 'x'
  $c6 = GuardExit $newDoc $run                                                   # tour autorisé : libre
  Remove-Item $permit -ErrorAction SilentlyContinue
  Result 'verrou de production : nouveau document bloqué sauf accord' ("$c1$c2$c3$c4$c5$c6" -eq '200200') "codes $c1$c2$c3$c4$c5$c6 (attendu 200200)"
}
# demande explicite d un fichier (débloque le tour) ou non
$asks = @(
  @('Fais-moi une fiche de révision sur les fractions', '0'), @('Résume ce PDF', '0'), @('Prépare mon rapport de labo', '0'),
  @('Fais le fichier Word', '1'), @('Exporte ça en PDF', '1'), @('vas-y', '1'), @('Ok, fais-le', '1'),
  @('Le plan est bon : produis le fichier maintenant.', '1'), @('Écris le résumé dans resume.md', '1'), @('Mets-le en Word', '1'))
[IO.File]::WriteAllLines("$out\asks.txt", [string[]]($asks | ForEach-Object { $_[0] }), (New-Object Text.UTF8Encoding $false))
RunApp @('--askfiletest', "$out\asks.txt", "$out\asks-res.txt") | Out-Null
$want = ($asks | ForEach-Object { $_[1] }) -join ''; $got = if (Test-Path "$out\asks-res.txt") { (Get-Content "$out\asks-res.txt" -Raw).Trim() } else { '' }
Result 'demande explicite de fichier reconnue' ($got -eq $want) "obtenu $got, attendu $want"
# suppression d'un projet : dossier + ses conversations à la corbeille, les autres conversations gardées, jamais claude-companion
$tp = Join-Path $env:USERPROFILE 'OneDrive\ClaudeHub\projets\zz-test-suppression'; New-Item -ItemType Directory -Force $tp | Out-Null
Set-Content "$tp\NOTES.md" '# test' -Encoding UTF8
$tc = Join-Path $out 'convs-suppr'; Remove-Item $tc -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory -Force $tc | Out-Null
Set-Content "$tc\a.json" '{"id":"a","project":"zz-test-suppression"}' -Encoding UTF8; Set-Content "$tc\b.json" '{"id":"b","project":""}' -Encoding UTF8
$env:BEBENE_CONVS = $tc; RunApp @('--projdeltest', 'zz-test-suppression', "$out\projdel.txt") | Out-Null; Remove-Item Env:BEBENE_CONVS
$pd = if (Test-Path "$out\projdel.txt") { Get-Content "$out\projdel.txt" -Raw } else { '' }
Result 'projet supprimé (corbeille)' ($pd -eq 'supprime=zz-test-suppression dossier=False convs=1 bebene=True') $pd
RunApp @('--screentest', "$out\screen.txt") | Out-Null
$s = if (Test-Path "$out\screen.txt") { Get-Content "$out\screen.txt" -Raw } else { '' }
Result 'commande de capture' ($s -match 'ecran\.ps1' -and $s -match 'BebeneEcran') "commande inattendue"
# écriture accompagnée : repères ✍ d un fichier LaTeX, insertion mot pour mot (indentation et fins de ligne Windows gardées)
$k = [char]0x270D; $tx = "$out\accomp.tex"
[IO.File]::WriteAllText($tx, "\section{A}`r`n  %$k 1.1 contexte`r`n%$k 1.10`r`n", (New-Object Text.UTF8Encoding $false))
[IO.File]::WriteAllText("$out\accomp.txt", "Ligne une.`nLigne deux.", (New-Object Text.UTF8Encoding $false))
RunApp @('--inserer', 'tex', $tx, '1.1', "$out\accomp.txt", "$out\accomp-r.txt") | Out-Null
RunApp @('--reperes', 'tex', $tx, "$out\accomp-l.txt") | Out-Null
$ar = (Get-Content "$out\accomp-r.txt" -Raw -Encoding UTF8) + '|' + (Get-Content "$out\accomp-l.txt" -Raw -Encoding UTF8)
$ac = [IO.File]::ReadAllText($tx)
Result 'accompagnement : insertion au repère (LaTeX)' ($ar -eq 'OK|1.10' -and $ac -eq "\section{A}`r`n  Ligne une.`r`n  Ligne deux.`r`n%$k 1.10`r`n") $ar
# LaTeX : % & # _ échappés hors formules, BOM UTF-8 gardé ; fichier mélangé Latin-1 + repère UTF-8 → refus clair, fichier intact
$t2 = "$out\accomp2.tex"
[IO.File]::WriteAllText($t2, "Intro`n%$k 1.1`n", (New-Object Text.UTF8Encoding $true))
[IO.File]::WriteAllText("$out\accomp2.txt", 'Coût 50 % & n°#1, $a_1$ et x_y, déjà \% ok.', (New-Object Text.UTF8Encoding $false))
RunApp @('--inserer', 'tex', $t2, '1.1', "$out\accomp2.txt", "$out\accomp2-r.txt") | Out-Null
$b2 = [IO.File]::ReadAllBytes($t2); $c2 = [IO.File]::ReadAllText($t2)
$t3 = "$out\accomp3.tex"
$lat = [Text.Encoding]::GetEncoding(1252).GetBytes("Été`n"); $mk = (New-Object Text.UTF8Encoding $false).GetBytes("%$k 1.1`n")
[IO.File]::WriteAllBytes($t3, [byte[]]($lat + $mk))
RunApp @('--inserer', 'tex', $t3, '1.1', "$out\accomp.txt", "$out\accomp3-r.txt") | Out-Null
$r3 = Get-Content "$out\accomp3-r.txt" -Raw -Encoding UTF8
$same3 = ([Convert]::ToBase64String([IO.File]::ReadAllBytes($t3)) -eq [Convert]::ToBase64String([byte[]]($lat + $mk)))
Result 'accompagnement : LaTeX échappé, encodage gardé' ($b2[0] -eq 0xEF -and $c2 -eq "Intro`nCoût 50 \% \& n°\#1, `$a_1`$ et x\_y, déjà \% ok.`n" -and $r3 -match 'UTF-8' -and $same3) "$c2 | $r3 | intact=$same3"
# carnet de bord : nouveautés rangées par thème, n° de point critique suivi, précision « ↳ » sous l entrée, rien réécrit ; étude listée ; copie Word
$cd = "$out\carnet"; Remove-Item $cd -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory -Force $cd | Out-Null
$u8 = New-Object Text.UTF8Encoding $false
[IO.File]::WriteAllText("$out\c1.json", '{"sources":[{"theme":"ressorts","ref":"Dupont 2020, Ressorts hélicoïdaux","apport":"formule de raideur","retenir":"k = G d^4 / 8 D^3 n","proprietes":"G = 79 GPa","limites":""}],"critiques":[{"categorie":"physique","texte":"flambage si L0/D > 4","source":"Dupont 2020"}],"precisions":[],"journal":["Choix acier 1.4310 envisagé"],"questions":["Quelle course maximale ?"]}', $u8)
[IO.File]::WriteAllText("$out\c2.json", '{"sources":[{"theme":"Ressorts","ref":"Dupont 2020, Ressorts hélicoïdaux","apport":"x"}],"critiques":[{"categorie":"Physique","texte":"fatigue au-delà de 10^6 cycles","source":""}],"precisions":[{"cible":"PC-1","texte":"guidage intérieur prévu"}],"journal":[],"questions":[]}', $u8)
RunApp @('--carnet', $cd, "$out\c1.json", '-', "$out\c1.txt") | Out-Null
$c0 = [IO.File]::ReadAllText("$cd\p\carnet.md")
RunApp @('--carnet', $cd, "$out\c2.json", 'Ressort', "$out\c2.txt") | Out-Null
$cm = [IO.File]::ReadAllText("$cd\p\carnet.md"); $cr = (Get-Content "$out\c1.txt" -Raw -Encoding UTF8) + ' / ' + (Get-Content "$out\c2.txt" -Raw -Encoding UTF8)
$kept = ($c0 -split "`n" | Where-Object { $_ -ne '' } | Where-Object { -not $cm.Contains($_) }).Count -eq 0      # chaque ligne d avant est toujours là
$okc = $kept -and $cr -match '^\+1 source, \+1 point critique, \+1 au journal, \+1 question\|True\|True / \+1 point critique, \+1 précision\|True\|True$' `
    -and ([regex]::Matches($cm, '#### Dupont 2020')).Count -eq 1 -and $cm -match '### Ressorts' -and $cm -match '### Physique' -and $cm -match '\*\*PC-2\*\* · fatigue' `
    -and $cm -match '\*\*PC-1\*\* · flambage[^\n]*\n  - ↳ \*\d\d\.\d\d\.\d{4}\* : guidage' -and $cm -match '- \*\*Ressort\*\* · commencée' -and (Test-Path "$cd\p\carnet\Ressort.md")
$zx = ''; try { Add-Type -AssemblyName System.IO.Compression.FileSystem; $z = [IO.Compression.ZipFile]::OpenRead("$cd\p\carnet.docx"); $zx = (New-Object IO.StreamReader ($z.GetEntry('word/document.xml').Open())).ReadToEnd(); $z.Dispose() } catch { }
Result 'carnet de bord : ajout par thème, sans réécriture, Word' ($okc -and $zx -match 'Heading1' -and $zx -match 'flambage') "$cr | gardé=$kept"
# index local des documents : recherche (md, txt, docx), orthographe rapprochée, carte, fichier modifié réindexé
$dd = "$out\docs"; Remove-Item $dd -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory -Force "$dd\sous" | Out-Null
$env:BEBENE_INDEX = "$out\index"; Remove-Item "$out\index" -Recurse -Force -ErrorAction SilentlyContinue
[IO.File]::WriteAllText("$dd\cours.md", "# Introduction`nGénéralités.`n# Méthode de Denawit-Hartenberg`nParamètres a, alpha, d, theta pour chaque articulation.", $u8)
[IO.File]::WriteAllText("$dd\sous\notes.txt", "La mitose est une division cellulaire.", $u8)
Copy-Item "$cd\p\carnet.docx" "$dd\carnet.docx"
RunApp @('--cherche', "$out\s1.txt", $dd, 'Denavit', 'articulation') | Out-Null
RunApp @('--cherche', "$out\s2.txt", $dd, 'flambage') | Out-Null
RunApp @('--carte', "$out\s3.txt", $dd) | Out-Null
Start-Sleep -Milliseconds 1100; [IO.File]::WriteAllText("$dd\sous\notes.txt", "La méiose produit des gamètes.", $u8)
RunApp @('--cherche', "$out\s4.txt", $dd, 'mitose') | Out-Null
$s1 = Get-Content "$out\s1.txt" -Raw -Encoding UTF8; $s2 = Get-Content "$out\s2.txt" -Raw -Encoding UTF8; $s3 = Get-Content "$out\s3.txt" -Raw -Encoding UTF8; $s4 = Get-Content "$out\s4.txt" -Raw -Encoding UTF8
$okd = $s1 -match '3 documents' -and $s1 -match 'denavit → denawit' -and $s1 -match '1\. cours\.md · l\. 3 · « Méthode de Denawit-Hartenberg » · 2/2' `
    -and $s2 -match 'carnet\.docx · § Physique' -and $s3 -match '\*\*notes\.txt\*\*' -and $s3 -match '## sous' -and $s4 -match 'Aucun passage'
Remove-Item Env:BEBENE_INDEX
Result 'documents : recherche locale, carte, réindexation' $okd ($s1 + $s2 + $s4)
# OCR : PDF scanné (une seule image JPEG, aucun texte) → lu par l OCR de Windows, puis trouvé par la recherche
$ocrLangs = 0; try { $ocrLangs = [Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType = WindowsRuntime]::AvailableRecognizerLanguages.Count } catch { }
if ($ocrLangs -eq 0) { Result 'documents : OCR des pages scannées (aucune langue OCR sur cette machine : ignoré)' $true '' }
else {
    $od = "$out\scan"; Remove-Item $od -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory -Force $od | Out-Null
    $env:BEBENE_INDEX = "$out\index-ocr"; Remove-Item "$out\index-ocr" -Recurse -Force -ErrorAction SilentlyContinue
    Add-Type -AssemblyName System.Drawing
    $bmp = New-Object Drawing.Bitmap 1240, 1754; $g = [Drawing.Graphics]::FromImage($bmp); $g.Clear([Drawing.Color]::White); $g.TextRenderingHint = 'AntiAlias'
    $fnt = New-Object Drawing.Font 'Arial', 26
    $g.DrawString("Chapitre 3 : Mécanique des fluides", $fnt, [Drawing.Brushes]::Black, 100, 150)
    $g.DrawString("Le théorème de Bernoulli relie la pression", $fnt, [Drawing.Brushes]::Black, 100, 260)
    $g.DrawString("et la vitesse dans une conduite.", $fnt, [Drawing.Brushes]::Black, 100, 320); $g.Dispose()
    $ms = New-Object IO.MemoryStream; $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Jpeg); $jpg = $ms.ToArray(); $bmp.Dispose()
    $lat = [Text.Encoding]::GetEncoding(28591); $pdf = New-Object IO.MemoryStream; $offs = @()
    $put = { param($s) $b = $lat.GetBytes($s); $pdf.Write($b, 0, $b.Length) }
    & $put "%PDF-1.4`n"
    $cont = "q 595 0 0 842 0 0 cm /Im0 Do Q"
    $objs = @("<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /XObject << /Im0 4 0 R >> >> /Contents 5 0 R >>", $null,
        "<< /Length $($cont.Length) >>`nstream`n$cont`nendstream")
    for ($i = 0; $i -lt 5; $i++) {
        $offs += $pdf.Position; & $put "$($i + 1) 0 obj`n"
        if ($i -eq 3) { & $put "<< /Type /XObject /Subtype /Image /Width 1240 /Height 1754 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length $($jpg.Length) >>`nstream`n"; $pdf.Write($jpg, 0, $jpg.Length); & $put "`nendstream" }
        else { & $put $objs[$i] }
        & $put "`nendobj`n"
    }
    $xref = $pdf.Position; & $put "xref`n0 6`n0000000000 65535 f `n"; foreach ($o in $offs) { & $put ("{0:D10} 00000 n `n" -f $o) }
    & $put "trailer`n<< /Size 6 /Root 1 0 R >>`nstartxref`n$xref`n%%EOF`n"
    [IO.File]::WriteAllBytes("$od\cours-scanne.pdf", $pdf.ToArray())
    RunApp @('--carte', "$out\o1.txt", $od) 120 | Out-Null
    RunApp @('--cherche', "$out\o2.txt", $od, 'Bernoulli', 'pression') 120 | Out-Null
    RunApp @('--lire', "$out\o3.txt", "$od\cours-scanne.pdf", '1') 120 | Out-Null
    $o1 = Get-Content "$out\o1.txt" -Raw -Encoding UTF8; $o2 = Get-Content "$out\o2.txt" -Raw -Encoding UTF8; $o3 = Get-Content "$out\o3.txt" -Raw -Encoding UTF8
    $oko = $o1 -match '1 p\. · 1 scannées lues par OCR' -and $o2 -match '1\. cours-scanne\.pdf · p\. 1' -and $o2 -match 'lire : "[^"]*lire\.cmd" "[^"]*cours-scanne\.pdf" 1 +\(page scannée : texte OCR' `
        -and $o3 -match '=== p\. 1 · page scannée, texte reconnu par OCR' -and $o3 -match 'Bernoulli'
    Result 'documents : OCR des pages scannées (PDF image seule), lire.cmd' $oko ($o1 + $o2 + $o3)
    # travail de fond : dossier consulté sans OCR (BEBENE_OCR=0) → Bébène lit les pages scannées plus tard ; la carte suivante est déjà complète
    $od2 = "$out\scan2"; Remove-Item $od2 -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory -Force $od2 | Out-Null
    Copy-Item "$od\cours-scanne.pdf" "$od2\poly.pdf"; Remove-Item "$out\index-ocr" -Recurse -Force -ErrorAction SilentlyContinue
    $env:BEBENE_OCR = '0'; RunApp @('--carte', "$out\f1.txt", $od2) 120 | Out-Null; Remove-Item Env:BEBENE_OCR
    RunApp @('--fondtest', "$out\f2.txt") 300 | Out-Null
    $env:BEBENE_OCR = '0'; RunApp @('--carte', "$out\f3.txt", $od2) 120 | Out-Null; Remove-Item Env:BEBENE_OCR   # sans OCR : ce qui est lu vient du fond
    $f1 = Get-Content "$out\f1.txt" -Raw -Encoding UTF8; $f2 = Get-Content "$out\f2.txt" -Raw -Encoding UTF8; $f3 = Get-Content "$out\f3.txt" -Raw -Encoding UTF8
    $okf = $f1 -notmatch 'lues par OCR' -and $f2 -match '^tranches' -and $f3 -match '1 scannées lues par OCR' -and $f3 -match 'bernoulli'
    Remove-Item Env:BEBENE_INDEX
    Result 'documents : OCR en arrière-plan des dossiers consultés' $okf ($f1 + $f2 + $f3)
}
# séance : bloc seance-bebene de la réponse → enregistré, repères absents du document signalés ; réponse sans bloc refusée
$sd = "$out\seances"; Remove-Item $sd -Recurse -Force -ErrorAction SilentlyContinue; $env:BEBENE_SEANCES = $sd
[IO.File]::WriteAllText("$out\sq.tex", "\section{A}`n%$k 1.1`n", (New-Object Text.UTF8Encoding $false))
$js = '{"titre":"T","format":"tex","chemin":"' + ("$out\sq.tex" -replace '\\', '\\') + '","idees":[{"id":"1.1","idee":"a","motsCles":["x"]},{"id":"1.2","idee":"b","motsCles":["y"]}]}'
[IO.File]::WriteAllText("$out\rep.txt", "Voilà.`n``````seance-bebene`n$js`n``````", (New-Object Text.UTF8Encoding $false))
[IO.File]::WriteAllText("$out\rep2.txt", "Pas de plan.", (New-Object Text.UTF8Encoding $false))
RunApp @('--seance', "$out\rep.txt", "$out\seance1.txt") | Out-Null
RunApp @('--seance', "$out\rep2.txt", "$out\seance2.txt") | Out-Null
Remove-Item Env:BEBENE_SEANCES
$s1 = Get-Content "$out\seance1.txt" -Raw -Encoding UTF8; $s2 = Get-Content "$out\seance2.txt" -Raw -Encoding UTF8
Result 'accompagnement : séance extraite de la réponse' ($s1 -match '^OK \d{8}-\d{6} idees=2 manquants=1\.2$' -and $s2 -like 'ERREUR*' -and (Get-ChildItem $sd -Filter *.json).Count -eq 1) "$s1 | $s2"
# reprise d une séance : le document fait foi (1.1 faite mais repère revenu → à réinsérer ; 1.2 écrite directement → faite ; 1.3 reste)
$rd = "$out\seances-rep"; Remove-Item $rd -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory -Force $rd | Out-Null
[IO.File]::WriteAllText("$out\rep.tex", "%$k 1.1`nTexte écrit à la main.`n%$k 1.3`n", (New-Object Text.UTF8Encoding $false))
$sj = '{"id":"r1","titre":"Reprise","format":"tex","chemin":"' + ("$out\rep.tex" -replace '\\', '\\') + '","cree":"2026-01-01T10:00:00","idees":[{"id":"1.1","texte":"gardé","fait":true},{"id":"1.2","texte":"","fait":false},{"id":"1.3","texte":"","fait":false}]}'
[IO.File]::WriteAllText("$rd\r1.json", $sj, (New-Object Text.UTF8Encoding $false))
$env:BEBENE_SEANCES = $rd; RunApp @('--seances', "$out\reprise.txt") | Out-Null; Remove-Item Env:BEBENE_SEANCES
$rp = (Get-Content "$out\reprise.txt" -Raw -Encoding UTF8).Trim()
Result 'accompagnement : reprise d une séance' ($rp -eq 'Reprise reste=2/3 reinserer=1.1') $rp
# petits écrans : la discussion ne déborde jamais de la zone utile
Remove-Item "$out\fit.txt" -ErrorAction SilentlyContinue
RunApp @('--fittest', "$out\fit.txt") | Out-Null
$ft = if (Test-Path "$out\fit.txt") { Get-Content "$out\fit.txt" -Encoding UTF8 } else { @() }
Result 'discussion tient sur petit écran' ($ft.Count -eq 4 -and -not (($ft -join "`n") -match 'DEBORDE')) ($ft -join ' / ')
# clic ailleurs : bureau et barre des tâches = ailleurs ; la discussion et le chat = non
Remove-Item "$out\click.txt" -ErrorAction SilentlyContinue
RunApp @('--clicktest', "$out\click.txt") | Out-Null
$ck = if (Test-Path "$out\click.txt") { (Get-Content "$out\click.txt" -Encoding UTF8) -join ' ' } else { '' }
Result 'clic ailleurs ferme la discussion' ($ck -match 'bureau=True' -and $ck -match 'barre=True' -and $ck -match 'discussion=False' -and $ck -match 'chat=False' -and $ck -match 'visible-dans-fenetre=True') $ck
# rester devant : une fenêtre « toujours devant » d un autre processus le recouvre → il repasse devant ; plein écran actif → il reste derrière
Remove-Item "$out\front.txt" -ErrorAction SilentlyContinue
RunApp @('--fronttest', "$out\front.txt") | Out-Null
$fr = if (Test-Path "$out\front.txt") { (Get-Content "$out\front.txt" -Encoding UTF8) -join ' ' } else { '' }
Result 'Bébène reste devant (sauf plein écran)' ($fr -match 'fenetre=True' -and $fr -match 'apres=dessus' -and ($fr -match 'pleinecran-actif=False' -or $fr -match 'pleinecran=dessous')) $fr
# conversations en fichiers, rappels demandés à Bébène, point du jour (dossiers temporaires, rien de réel touché)
Remove-Item "$out\store.txt" -ErrorAction SilentlyContinue
RunApp @('--storetest', "$out\store.txt") | Out-Null
$st = if (Test-Path "$out\store.txt") { Get-Content "$out\store.txt" -Encoding UTF8 } else { @() }
Result 'historique en fichiers' (($st -join "`n") -match 'convs \[\{"id":"c1","title":"Un bis"\}\]') ($st -join ' / ')
Result 'rappels demandés' (($st -join "`n") -match 'ajoutes 2 \| du Sortir le linge \| encore -') ($st -join ' / ')
Result 'point du jour (données)' (($st -join "`n") -match 'brief \{"date":"[^"]+","today":\[.*"rappels":\[\]\}') ($st -join ' / ')
# synchronisation entre PC : conversation écrite par l autre PC renvoyée à la page, copie de conflit ignorée, session copiée par le hub
Remove-Item "$out\sync.txt" -ErrorAction SilentlyContinue
RunApp @('--synctest', "$out\sync.txt") | Out-Null
$sy = if (Test-Path "$out\sync.txt") { (Get-Content "$out\sync.txt" -Encoding UTF8) -join "`n" } else { '' }
Result 'conversations synchronisées entre PC' ($sy -match 'ici 0' -and $sy -match 'ext convext \{"id":"c3","title":"Autre PC","updated":5\}' -and $sy -notmatch 'Conflit' -and $sy -match 'supp convgone c3' -and $sy -match 'tout \[\{"id":"c1","title":"Un bis","updated":2\}\]' -and $sy -match 'session push=True pull=True revenue=True encore=False') ($sy -replace "`n", ' / ')

# 3) pages HTML : chargement sans erreur JS, menus, scénario multitâche (réponses de Claude simulées)
if (-not $edge) { Result 'pages HTML' $false 'Edge introuvable' }
else {
    $stub = '<script>window.__err=[];window.onerror=(m,u,l)=>{__err.push(m+" @"+l)};window.__posts=[];window.__h=null;' +
            'window.chrome={webview:{postMessage(m){__posts.push(m)},addEventListener(t,f){if(t==="message")__h=f}}};</script>'
    # Chaque page tourne dans son propre Edge (profil à part) : tous lancés en même temps, résultats lus à la fin (PageResults)
    $script:pages = @()
    function PageTest($name, $page, $script, $expect, $pre = '') {
        $html = $stub + $pre + [IO.File]::ReadAllText((Join-Path $src $page), [Text.Encoding]::UTF8) + '<script>setTimeout(()=>{try{' + $script + '}catch(x){document.title="EX:"+x.message}},500)</script>'
        $id = ($page -replace '\.html$', '') + '-' + ($name -replace '[^a-z]', '')
        $f = Join-Path $out ($id + '.html'); $o = Join-Path $out ($id + '.dom')
        [IO.File]::WriteAllText($f, $html, (New-Object Text.UTF8Encoding $false))
        $udd = Join-Path $env:TEMP ('BebeneEdge-' + $id); if (Test-Path $udd) { Remove-Item $udd -Recurse -Force -ErrorAction SilentlyContinue }
        # au plus 6 pages à la fois : lancer les ~45 Edge d un coup faisait ramer tout le PC pendant les tests
        while (@($script:pages | Where-Object { -not $_.P.HasExited }).Count -ge 6) { Start-Sleep -Milliseconds 100 }
        $p = Start-Process $edge -PassThru -WindowStyle Hidden -RedirectStandardOutput $o -RedirectStandardError ($o + '.err') -ArgumentList @(
            '--headless', '--disable-gpu', '--no-first-run', '--virtual-time-budget=3000', ('"--user-data-dir=' + $udd + '"'), '--dump-dom', ('"file:///' + ($f -replace '\\', '/') + '"'))
        $script:pages += [pscustomobject]@{ Name = $name; Expect = $expect; P = $p; Out = $o; Udd = $udd }
    }
    function PageResults {
        foreach ($t in $script:pages) {
            if (-not $t.P.WaitForExit(90000)) { try { $t.P.Kill() } catch { } }
            $dom = ''                                                         # lu en partage : les processus enfants d'Edge peuvent encore tenir le fichier
            if (Test-Path $t.Out) { $fs = [IO.File]::Open($t.Out, 'Open', 'Read', 'ReadWrite'); try { $dom = (New-Object IO.StreamReader $fs).ReadToEnd() } finally { $fs.Dispose() } }
            $title = if ($dom -match '<title>([^<]*)</title>') { [Net.WebUtility]::HtmlDecode($Matches[1]) } else { '(pas de titre)' }
            Result ("page · " + $t.Name) ($title -eq $t.Expect) $title
            Remove-Item $t.Udd -Recurse -Force -ErrorAction SilentlyContinue
        }
        $script:pages = @()
    }
    PageTest 'discussion se charge' 'ui.html' 'document.title="R:"+JSON.stringify(__err)' 'R:[]'
    # réponse organisée : encadrés (essentiel, quiz avec réponse cachée), formule KaTeX, pastille de style qui change au clic
    PageTest 'encadrés, formules, style de réponse' 'ui.html' ('var d=document.createElement("div");d.innerHTML=md("> [!essentiel]\n> Court.\n\n> [!quiz]\n> Q ?\n>\n> **Réponse :** 4\n\nAire $A=\\pi r^2$ et 5$ ou 10$");' +
        'var a=!!d.querySelector(".callout.c-essentiel"),b=!!d.querySelector(".c-quiz details"),c=d.querySelectorAll(".katex").length===1;' +
        'var s1=$("#rstyle").textContent;$("#rstyle").click();var mb=$("#stymenu").querySelectorAll("button");mb[([...mb].findIndex(x=>x.classList.contains("on"))+1)%mb.length].click();var s2=$("#rstyle").textContent+($("#stymenu").hidden?"":"MENU-OUVERT");document.title="R:"+a+b+c+(s1!==s2)+JSON.stringify(__err)') 'R:truetruetruetrue[]'
    PageTest 'réglages se chargent' 'settings.html' 'document.title="R:"+JSON.stringify(__err)' 'R:[]'
    # volet d accompagnement : mots-clés vus en direct (nombres compris), aide progressive, brouillon gardé, Ctrl+Entrée insère, idée suivante
    PageTest 'accompagnement : rédiger et insérer' 'accomp.html' ('__h({data:"seance\n"+JSON.stringify({seance:{titre:"T",idees:[{id:"1.1",section:"S",idee:"I",motsCles:["100-300 kHz","cellules tumorales","mitose"],structure:"X",exemple:"E"},{id:"1.2",idee:"J",motsCles:[]}]},again:[]})});' +
        'let ta=document.querySelector("#ta");ta.value="Entre 100 et 300 kHz contre la cellule tumorale.";ta.dispatchEvent(new Event("input",{bubbles:true}));' +
        'const kw=document.querySelector("#info").textContent;document.querySelector("#plus").click();const lv=document.querySelectorAll(".lvl").length;' +
        'const keep=document.querySelector("#ta").value.length>0;document.dispatchEvent(new KeyboardEvent("keydown",{key:"Enter",ctrlKey:true}));' +
        'const ins=__posts.some(p=>p.startsWith("inserer\n1.1\nEntre"));__h({data:"insere\n1.1\n\nEntre 100"});' +
        'document.title="R:"+[kw,lv,keep,ins,document.querySelector(".idh b").textContent,document.querySelector("#cpt").textContent].join("|")+JSON.stringify(__err)') 'R:2 / 3 mots-clés|1|true|true|1.2|1 / 2[]'
    # discussion : bouton ✍️ → carte (reprendre une séance), plan prêt → choix du format → option B demande la consigne du squelette
    PageTest 'accompagnement depuis la discussion' 'ui.html' ('document.querySelector("#acc").click();const c1=!!document.querySelector(".acccard");' +
        '__h({data:"accomplist\n"+JSON.stringify([{id:"s1",titre:"Rapport",chemin:"C:\\a\\r.docx",reste:2,total:5}])});' +
        'const r=document.querySelector(".accres[data-id]");const res=r.textContent.includes("3 / 5");r.click();const op=__posts.includes("accompopen\ns1");' +
        'accChoice();document.querySelector(".accf input[value=\"tex\"]").click();document.querySelector(".accopt[data-o=\"B\"]").click();' +
        'const cons=__posts.includes("accompconsigne\ntex")&&!!document.querySelector(".approve.done");' +
        '__h({data:"accompok\n"+rkey+"\nRapport\n"});const okn=[...document.querySelectorAll(".note")].some(n=>n.textContent.includes("« Rapport »"));' +
        '__h({data:"accompko\n"+rkey+"\npas de bloc"});const kon=!!document.querySelector(".note .rsm");' +
        'document.title="R:"+[c1,res,op,cons,okn,kon].join("|")+JSON.stringify(__err)') 'R:true|true|true|true|true|true[]'
    # plan prêt (bebene-pret avec format) : l accompagnement est proposé d office ; format « autre » = pas de bouton
    PageTest 'plan prêt : accompagnement proposé' 'ui.html' ('const q=takeQuestion("Plan.\n```bebene-pret\n{\"quoi\":\"rapport\",\"format\":\"word\"}\n```");showReady(q.ready);' +
        'const b=document.querySelector(".ask.ready .acc");const lab=!!b&&b.textContent.includes("Word");b.click();' +
        'const cons=__posts.includes("accompconsigne\nword")&&!!document.querySelector(".ask.ready .done");' +
        'showReady(takeQuestion("```bebene-pret\n{\"quoi\":\"code\",\"format\":\"autre\"}\n```").ready);const none=!document.querySelector(".ask.ready:last-of-type .acc");' +
        'document.title="R:"+[lab,cons,none].join("|")+JSON.stringify(__err)') 'R:true|true|true[]'
    # carnet : bouton 📓 → menu (projet, études, nouvelle étude), choix gardé sur la conversation, échange envoyé après le tour, note « 📓 Carnet »
    PageTest 'carnet de bord depuis la discussion' 'ui.html' ('project="proj";carnetStart();const ask=__posts.includes("carnetlist\nproj");' +
        '__h({data:"carnetlist\n"+JSON.stringify({projet:"proj",existe:true,etudes:["Ressort"]})});const rows=document.querySelectorAll(".carnetcard [data-k]").length;' +
        'document.querySelector(".carnetcard [data-k=\"Ressort\"]").click();const pick=nextCarnet==="Ressort"&&document.querySelector("#carnet").classList.contains("on");' +
        'conv={id:"c1",project:"proj",title:"T"};carnetQ.set(rkey,"Q?");carnetAfter("0","Réponse");const sent=__posts.some(p=>p.startsWith("carnet\n"+rkey+"\nproj\nRessort\n"));' +
        '__h({data:"carnetok\n"+rkey+"\n+1 source\nproj\nRessort"});const note=[...document.querySelectorAll(".note")].some(n=>n.textContent.includes("+1 source"));' +
        'document.title="R:"+[ask,rows,pick,sent,note].join("|")+JSON.stringify(__err)') 'R:true|3|true|true|true[]'
    # fin : relecture demandée, améliorations cochées, revoir un passage puis revenir à la fin
    PageTest 'accompagnement : relecture finale' 'accomp.html' ('__h({data:"seance\n"+JSON.stringify({seance:{titre:"T",idees:[{id:"1.1",idee:"I",fait:true,texte:"a"},{id:"1.2",idee:"J",fait:true,texte:"b"}]},again:[]})});' +
        'document.querySelector("#relire").click();const rq=__posts.includes("relire")&&!!document.querySelector(".fin + .info");' +
        '__h({data:"relu\n"+JSON.stringify({bilan:"Bien.",ameliorations:[{idee:"1.1",type:"fond",titre:"A",conseil:"x"},{idee:"",type:"structure",titre:"B",conseil:"y"}]})});' +
        'const nb=document.querySelectorAll(".am").length;const cb=document.querySelector("[data-am=\"0\"]");cb.checked=true;cb.dispatchEvent(new Event("change",{bubbles:true}));' +
        'const coche=__posts.includes("amelio\n0\n1")&&document.querySelector(".fin~.sec").textContent.includes("1 / 2");' +
        'document.querySelector("#dots button").click();const revu=document.querySelector(".idh b").textContent;document.querySelector("#next").click();document.querySelector("#next").click();' +
        'document.title="R:"+[rq,nb,coche,revu,!!document.querySelector(".bilan")].join("|")+JSON.stringify(__err)') 'R:true|2|true|1.1|true[]'
    PageTest 'menus restent ouverts' 'ui.html' (
        'NOTES={enabled:true,notes:[{id:"a",title:"T",color:"jaune",shown:true,pinned:false}]};renderNotes();$("#notes").click();$("[data-ndel]").click();' +
        'var a=$("#notepop").classList.contains("open");convs=[{id:"c1",title:"T",updated:Date.now(),project:""}];project="";$("#ddProj").click();$("[data-del]").click();' +
        'var b=$("#ddP").classList.contains("open");document.body.click();document.title="R:"+a+b+!$("#notepop").classList.contains("open")+JSON.stringify(__err)') 'R:truetruetrue[]'
    PageTest 'multitâche' 'ui.html' (
        'const send=m=>__h({data:m});const asst=t=>JSON.stringify({type:"assistant",message:{content:[{type:"text",text:t}]}});' +
        'input.value="Range mes fichiers";submit();const kA=__posts.filter(p=>p.startsWith("send\n")).pop().split("\n")[1];' +
        'send("rline\n"+kA+"\n"+JSON.stringify({type:"assistant",message:{content:[{type:"tool_use",name:"TodoWrite",input:{todos:[{content:"a",status:"completed"},{content:"b",status:"pending"}]}}]}}));' +
        'newChat({project:""});input.value="Bonjour";submit();const kB=rkey;' +
        'send("rline\n"+kA+"\n"+asst("Il me faut ta souris.\n```bebene-main\n{\"quoi\":\"Excel\",\"type\":\"souris\"}\n```"));send("rdone\n"+kA+"\n0\n");' +
        'var bg=VIEWS[kA]&&!VIEWS[kA].busy&&VIEWS[kA].conv.attn==="hand"&&rkey===kB&&busy;' +
        'send("rdone\n"+kB+"\n0\n");openConv(VIEWS[kA].conv);var re=rkey===kA&&!!$("#log .ask.hand")&&!!$("#log .plan");' +
        'document.title="R:"+bg+re+JSON.stringify(__err)') 'R:truetrue[]'
    # v1.62 : message tapé pendant la tâche → ajouté à la demande (inject) ; trop tard → remis dans la saisie ; relire sans être ramené en bas
    PageTest 'ajout pendant la tâche · défilement libre' 'ui.html' (
        'const sd=m=>__h({data:m});const asst=t=>JSON.stringify({type:"assistant",message:{content:[{type:"text",text:t}]}});' +
        'input.value="Fais A";submit();const k=rkey;var stop=send.classList.contains("stop");' +
        'input.value="Ajoute B";input.dispatchEvent(new Event("input"));var add=!send.classList.contains("stop");submit();' +
        'var inj=__posts.includes("inject\n"+k+"\nAjoute B")&&!!$("#log .inj")&&busy&&input.value===""&&send.classList.contains("stop");' +
        'sd("rline\n"+k+"\n"+asst("x\n\n".repeat(300)));log.dispatchEvent(new WheelEvent("wheel",{deltaY:-100,bubbles:true}));' +
        'var t0=log.scrollTop=log.scrollHeight-log.clientHeight-30;t0=log.scrollTop;log.dispatchEvent(new Event("scroll"));' +
        'sd("rline\n"+k+"\n"+asst("y\n\n".repeat(300)));var keep=log.scrollTop===t0&&log.scrollHeight-log.scrollTop-log.clientHeight>100;' +
        'input.value="Ajoute C";submit();sd("injected\n"+k+"\n0");var back=input.value==="Ajoute C"&&log.scrollTop>0;' +
        'sd("rdone\n"+k+"\n0\n");var kept=!!$("#log .inj");' +
        'document.title="R:"+[stop,add,inj,keep,back,kept].join("|")+JSON.stringify(__err)') 'R:true|true|true|true|true|true[]'
    # v1.50 : recherches temporaires, pause de quota, sous-groupes, clic droit .txt, titre manuel, ⚙ dans le rond
    $sim = 'const send=m=>__h({data:m});const tu=(n,i)=>JSON.stringify({type:"assistant",message:{content:[{type:"tool_use",name:n,input:i}]}});' +
           'const asst=t=>JSON.stringify({type:"assistant",message:{content:[{type:"text",text:t}]}});'
    PageTest 'recherches retirées à la fin' 'ui.html' ($sim +
        'input.value="Trouve mon CV";submit();const k=rkey;send("rline\n"+k+"\n"+tu("Grep",{pattern:"CV",path:"C:/Users/x/Documents"}));' +
        'send("rline\n"+k+"\n"+tu("Bash",{command:"ls \"C:/Users/x/Desktop\""}));var one=document.querySelectorAll("#log .srch").length===1&&/Desktop/.test($("#log .srch").textContent);' +
        'send("rline\n"+k+"\n"+tu("Edit",{file_path:"C:/a/cv.md",old_string:"a",new_string:"b"}));send("rline\n"+k+"\n"+asst("Voici :\n```js\nls()\n```"));send("rdone\n"+k+"\n0\n");' +
        'var gone=!$("#log .srch")&&!/Grep|Recherche/.test($("#log").textContent)&&!!$("#log .diff summary span")&&!!$("#log .md pre");' +
        'document.title="R:"+one+gone+JSON.stringify(__err)') 'R:truetrue[]'
    PageTest 'réponse seule une fois arrivée' 'ui.html' ($sim +
        'input.value="Range";submit();const k=rkey;send("rline\n"+k+"\n"+tu("Bash",{command:"npm run build"}));send("rline\n"+k+"\n"+tu("TodoWrite",{todos:[{content:"A",status:"completed"}]}));' +
        'send("rline\n"+k+"\n"+tu("Write",{file_path:"C:/a/x.md",content:"x"}));send("rline\n"+k+"\n"+tu("Edit",{file_path:"C:/a/x.md",old_string:"x",new_string:"y"}));' +
        'var during=!!$("#log .tool");send("rline\n"+k+"\n"+asst("Fini."));send("rdone\n"+k+"\n0\n");' +
        'const m=$("#log .msg.bot");var a=during&&!m.querySelector(":scope > .tool, :scope > .srch, :scope > .plan, :scope > .diff")&&!!m.querySelector(":scope > details.acts .plan")&&m.querySelectorAll("details.acts .diff").length===2;' +
        'var b=/1 fichier modifié/.test(m.querySelector("details.acts summary").textContent);' +
        'log.innerHTML="<div class=\"msg bot\"><div class=\"tool\"><i></i><span>Lire · x</span></div><div class=\"srch\">s</div><div class=\"md\">ok</div></div>";tidyAll();var c=!$("#log .tool")&&!$("#log .srch");' +
        'document.title="R:"+a+b+c+JSON.stringify(__err)') 'R:truetruetrue[]'
    PageTest 'accord en cours de tour · Toujours · Reprendre' 'ui.html' (
        'const send=m=>__h({data:m});input.value="Lance git init";submit();const k=rkey;' +
        'send("rline\n"+k+"\n"+JSON.stringify({type:"system",subtype:"init",session_id:"11111111-1111-1111-1111-111111111111"}));' +
        'send("perm\n"+k+"\nR1\n"+JSON.stringify({tool_name:"Bash",tool_input:{command:"git init"},description:"Créer un dépôt"}));' +
        'const c=document.querySelector(".approve[data-req]");const a=!!c&&c.querySelector(".pk").textContent.length>0&&c.querySelector(".pc").textContent==="git init";' +
        'c.querySelector(".alw").click();const b=__posts.includes("permreply\n"+k+"\nR1\nalways\nBash,PowerShell")&&c.classList.contains("done");' +
        'send("rdone\n"+k+"\n1\n");const d=!!document.querySelector(".note.resume .rsm");' +
        'document.title="R:"+a+b+d+JSON.stringify(__err)') 'R:truetruetrue[]'
    PageTest 'projet annoncé : demandé, pas rattaché tout seul' 'ui.html' (
        'const send=m=>__h({data:m});input.value="Bonjour";submit();const k=rkey;' +
        'send("rline\n"+k+"\n"+JSON.stringify({type:"assistant",message:{content:[{type:"text",text:"Voilà.\n📁 Projet : essai-x"}]}}));' +
        'const c=document.querySelector(".projask");const a=!!c&&project==="";' +
        'send("rline\n"+k+"\n"+JSON.stringify({type:"assistant",message:{content:[{type:"text",text:"📁 Projet : essai-x"}]}}));const b=document.querySelectorAll(".projask").length===1;' +
        'c.querySelector(".yes").click();const d=project==="essai-x"&&__posts.includes("ensureproject\nessai-x");' +
        'document.title="R:"+a+b+d+JSON.stringify(__err)') 'R:truetruetrue[]'
    PageTest 'zone de saisie à la taille du texte' 'ui.html' (
        'input.value="";autosize();var h1=input.offsetHeight,a=input.scrollHeight<=input.clientHeight+1&&getComputedStyle(input).overflowY==="hidden";' +
        'input.value="a\nb\nc";autosize();var h3=input.offsetHeight,b=h3>h1&&getComputedStyle(input).overflowY==="hidden";' +
        'input.value="x\n".repeat(80);autosize();var c=getComputedStyle(input).overflowY==="auto"&&input.offsetHeight<=Math.max(120,innerHeight*0.4)+1;' +
        'input.value="";autosize();var d=input.offsetHeight===h1;document.title="R:"+a+b+c+d+JSON.stringify(__err)') 'R:truetruetruetrue[]'
    PageTest 'pause avant la fin du quota' 'ui.html' ($sim +
        'input.value="Refais le rapport";submit();const k=rkey;send("rline\n"+k+"\n"+tu("TodoWrite",{todos:[{content:"Lire",status:"completed"},{content:"Écrire",status:"in_progress"}]}));' +
        'send("rline\n"+k+"\n"+tu("Write",{file_path:"C:/a/r.md",content:"x"}));' +
        'send("rline\n"+k+"\n"+JSON.stringify({type:"rate_limit_event",rate_limit_info:{unifiedWindows:{five_hour:{utilization:0.985,resetsAt:Date.now()/1000+3600}}}}));' +
        'var st=__posts.includes("stop\n"+k);send("rdone\n"+k+"\n1\n");var card=$("#log .pause:not(.done)");' +
        'var sum=!!card&&/Lire/.test(card.textContent)&&/r\.md/.test(card.textContent)&&!$("#log .err");' +
        'input.value="vas-y";submit();var blocked=!busy&&/encore bas/.test(card.textContent);' +
        'send("quota\n"+JSON.stringify({unifiedWindows:{five_hour:{utilization:0.2}}}));submit();const p=__posts.filter(x=>x.startsWith("send\n")).pop().split("\n");' +
        'var res=busy&&p[3]===""&&/Reprise/.test(p.slice(7).join("\n"))&&/Écrire/.test(p.slice(7).join("\n"))&&card.classList.contains("done");' +
        'document.title="R:"+st+sum+blocked+res+JSON.stringify(__err)') 'R:truetruetruetrue[]'
    PageTest 'sous-groupes' 'ui.html' (
        'convs=[{id:"c1",title:"Un",updated:Date.now(),project:"",hist:"<div class=\"msg user\">x</div>"},{id:"c2",title:"Deux",updated:Date.now(),project:""}];project="";conv=null;' +
        'const ent=i=>i.dispatchEvent(new KeyboardEvent("keydown",{key:"Enter",bubbles:true}));$("#ddProj").click();$("#mGroupAdd").click();' +
        'var i=$("#mConvs input.gren");i.value="Cours";ent(i);var a=JSON.stringify(GROUPS[""])==="[\"Cours\"]";' +
        'askMove($("[data-c=c1]"),"c1");var s=$("#mConvs select");s.value="g:Cours";s.onchange();var b=convs[0].group==="Cours"&&!!$(".mgrp[data-g=Cours]");' +
        '$(".mgrp[data-g=Cours] [data-grn]").click();i=$("#mConvs input.gren");i.value="Maths";ent(i);var c=convs.find(x=>x.id==="c1").group==="Maths";' +
        '$(".mgrp[data-g=Maths] [data-gdel]").click();$(".mgrp[data-g=Maths] [data-gdel]").click();var d=!$(".mgrp[data-g=Maths]")&&convs.length===2&&!convs[0].group&&!!convs.find(x=>x.id==="c1").hist;' +
        'var open=$("#ddP").classList.contains("open");document.title="R:"+a+b+c+d+open+JSON.stringify(__err)') 'R:truetruetruetruetrue[]'
    PageTest 'clic droit : télécharger en .txt' 'ui.html' (
        'conv={id:"c9",title:"Mon rapport",updated:Date.now(),project:""};var m=el("msg bot","<div class=\"md\">Bonjour</div>");$("#log .md").dataset.raw="Bonjour **toi**";' +
        '$("#log .md").dispatchEvent(new MouseEvent("contextmenu",{bubbles:true,cancelable:true,clientX:50,clientY:50}));var o=$("#ctxm").classList.contains("open");' +
        '$("#ctxm [data-a=txt]").click();var p=__posts.find(x=>x.startsWith("savetxt\n"))||"";' +
        'document.title="R:"+o+(/^savetxt\nMon rapport - \d{4}-\d\d-\d\d \d\dh\d\d\nBonjour \*\*toi\*\*$/.test(p))+!$("#ctxm").classList.contains("open")+JSON.stringify(__err)') 'R:truetruetrue[]'
    PageTest 'titre écrit à la main gardé' 'ui.html' (
        'convs=[{id:"c1",title:"Mon titre",titleLock:true,updated:Date.now(),project:""}];conv=convs[0];__h({data:"title\nc1\nAutre"});' +
        'el("msg user","a");el("msg bot","<div class=\"md\">b</div>");askTitle("0");' +
        'document.title="R:"+(convs[0].title==="Mon titre")+!__posts.some(x=>x.startsWith("title\n"))+JSON.stringify(__err)') 'R:truetrue[]'
    PageTest 'réglages dans le rond' 'ui.html' (
        '$("#cfg").click();var a=__posts.includes("settings")&&!!$("#orbw #cfg .gear");__h({data:"upd\n"+JSON.stringify({available:true,latest:"9.9",current:"1.50"})});' +
        '$("#updot").click();var b=$("#updpop").classList.contains("open");$("#ddProj").click();var c=!$("#updpop").classList.contains("open")&&$("#ddP").classList.contains("open");' +
        'document.dispatchEvent(new KeyboardEvent("keydown",{key:"Escape"}));var d=!$("#ddP").classList.contains("open")&&!__posts.includes("hide");' +
        'document.title="R:"+a+b+c+d+JSON.stringify(__err)') 'R:truetruetruetrue[]'
    # v1.51 : historique en fichiers, recherche, rappels, sélection, point du jour, image collée
    PageTest 'historique en fichiers' 'ui.html' (
        'var a=convs.length===2&&!__posts.some(p=>p.startsWith("conv"))&&localStorage.getItem("convs")===null;' +
        'convs.find(c=>c.id==="c1").title="Nouveau";persist();var s=__posts.filter(p=>p.startsWith("conv"));var b=s.length===1&&s[0].startsWith("convsave\nc1\n{");' +
        'convs=convs.filter(c=>c.id!=="c2");persist();var c=__posts.includes("convdel\nc2");persist();var d=__posts.filter(p=>p.startsWith("conv")).length===2;' +
        'document.title="R:"+a+b+c+d+JSON.stringify(__err)') 'R:truetruetruetrue[]' (
        '<script>window.__CONVS=[{"id":"c1","title":"Un","updated":1,"project":"","hist":"<div class=\"msg user\">x</div>"},{"id":"c2","title":"Deux","updated":2,"project":""}]</script>')
    PageTest 'recherche dans l historique' 'ui.html' (
        'convs=[{id:"c1",title:"Maths",updated:Date.now(),project:"p1",hist:"<div class=\"md\">Le courant électrique</div>"},{id:"c2",title:"Autre",updated:Date.now(),project:"",hist:"rien"}];project="";' +
        '$("#ddProj").click();var s=$("#mSearch");s.value="ELECTRIQUE";s.dispatchEvent(new Event("input"));var r=document.querySelectorAll("#mConvs .mitem");' +
        'var a=r.length===1&&r[0].dataset.c==="c1"&&!!r[0].querySelector("mark");s.value="zzz";s.dispatchEvent(new Event("input"));var b=/Aucune/.test($("#mConvs").textContent);' +
        'document.title="R:"+a+b+JSON.stringify(__err)') 'R:truetrue[]'
    PageTest 'palette : onglets, infos des projets, état en clair' 'ui.html' (
        'projects=["alpha"];convs=[{id:"c1",title:"A1",updated:Date.now(),project:"alpha"},{id:"c2",title:"B",updated:Date.now(),project:"",attn:"ask"}];project="alpha";' +
        '$("#ddProj").click();var b=$("#pal .pbody"),a=b.classList.contains("tab-c")&&$(".ptabs [data-tab=c]").classList.contains("on");' +
        'kbSel($("#mProjects [data-p=alpha]"));var c=b.classList.contains("tab-p")&&/1 conversation/.test($("#mProjects [data-p=alpha] .pmeta").textContent);' +
        '$("#mProjects [data-p=alpha]").click();var d=b.classList.contains("tab-c")&&/Question pour toi/.test($("#mConvs [data-c=c2] .cst").textContent)&&$("#tabCn").textContent==="2";' +
        'document.title="R:"+a+c+d+JSON.stringify(__err)') 'R:truetruetrue[]'
    PageTest 'palette : projets archivés cachés, clavier' 'ui.html' (
        'projects=["alpha","beta","gamma"];ARCH=new Set(["beta"]);convs=[{id:"c1",title:"A1",updated:Date.now(),project:"alpha"}];project="";' +
        'document.dispatchEvent(new KeyboardEvent("keydown",{key:"k",ctrlKey:true,bubbles:true}));var a=$("#ddP").classList.contains("open");' +
        'const tl=()=>[...document.querySelectorAll("#mProjects .prow[data-p]")].map(x=>x.dataset.p).join();var b=tl()==="alpha,gamma"&&!$("#pArchived").hidden;' +
        'var s=$("#mSearch");s.value="bet";s.dispatchEvent(new Event("input"));var c=tl()==="beta"&&!!$("#mProjects .prow[data-p].arch");' +
        's.value="";s.dispatchEvent(new Event("input"));$("#mProjects [data-p=alpha]").click();' +
        'var d=project==="alpha"&&$("#ddP").classList.contains("open")&&!!$("#mConvs [data-c=c1]")&&!!$("#mConvs [data-start]");' +
        '$("#pal").dispatchEvent(new KeyboardEvent("keydown",{key:"ArrowDown",bubbles:true}));var e=kbEl===$("#mNoProj");var hit=[...document.querySelectorAll("#pal .prow, #pal #mConvs [data-c]")].filter(x=>{const r=x.getBoundingClientRect();if(r.bottom>innerHeight||r.top<0)return true;const el=document.elementFromPoint(r.left+r.width/2,r.top+r.height/2);return el&&el.closest("#pal");}).length===document.querySelectorAll("#pal .prow, #pal #mConvs [data-c]").length;e=e&&hit;' +
        'document.title="R:"+a+b+c+d+e+JSON.stringify(__err)') 'R:truetruetruetruetrue[]'
    PageTest 'liste des projets : épingler, dossier, glisser, renommer' 'ui.html' (
        'projects=["alpha","beta","gamma"];convs=[{id:"c1",title:"A1",updated:Date.now(),project:"alpha"}];project="alpha";$("#ddProj").click();' +
        'const tl=()=>[...document.querySelectorAll("#mProjects .prow[data-p]")].map(x=>x.dataset.p).join();var a=tl()==="alpha,beta,gamma";' +
        'const Q=(s,w)=>{const e=$(s);if(!e)throw new Error("absent "+w+" "+s);return e;};const menu=(p,act)=>{Q("#mProjects [data-p="+p+"] .pmore",p).click();Q("#pMenu [data-a=\""+act+"\"]",act).click();};' +
        'menu("gamma","pin");var b=tl()==="gamma,alpha,beta"&&ORG.pins[0]==="gamma"&&__posts.some(x=>x.startsWith("projorg\n{"));' +
        'menu("beta","move");$("#pMenu [data-a=mvnew]").click();var i=$("#mProjects input.fren");i.value="Ecole";i.dispatchEvent(new KeyboardEvent("keydown",{key:"Enter",bubbles:true}));' +
        'var c=JSON.stringify(ORG.folders)==="{\"Ecole\":[\"beta\"]}"&&!!$("#mProjects .pfold[data-f=Ecole]")&&!!$("#mProjects .prow.inf[data-p=beta]");' +
        'const P=(t,el,x,y,b)=>el.dispatchEvent(new PointerEvent(t,{clientX:x,clientY:y,button:0,buttons:b,bubbles:true}));const ctr=el=>{const r=el.getBoundingClientRect();return[r.left+r.width/2,r.top+r.height/2];};' +
        'var s=$("#mProjects [data-p=alpha] .pn"),[x,y]=ctr(s);P("pointerdown",s,x,y,1);P("pointermove",document,x+10,y+10,1);var [fx,fy]=ctr($("#mProjects .pfold[data-f=Ecole] .pn"));P("pointermove",document,fx,fy,1);P("pointerup",document,fx,fy,0);' +
        'var d=ORG.folders.Ecole.join()==="beta,alpha"&&!$("#dghost");dragEat=false;' +
        'menu("gamma","ren");var r=$("#mProjects input.pren");r.value="delta";r.dispatchEvent(new KeyboardEvent("keydown",{key:"Enter",bubbles:true}));var e=__posts.includes("projrename\ngamma\ndelta");' +
        '__h({data:"projrenamed\nalpha\nzeta"});var f=project==="zeta"&&convs[0].project==="zeta"&&ORG.folders.Ecole.includes("zeta")&&tl().includes("zeta");' +
        'menu("beta","look");$("#pMenu [data-a=\"hue:140\"]").click();var g=hueOf("beta")===140;' +
        'document.title="R:"+a+b+c+d+e+f+g+JSON.stringify(__err)') 'R:truetruetruetruetruetruetrue[]'
    PageTest 'écriture accompagnée : format puis modèle rapide' 'ui.html' (
        'accStart();var c=$("#log .acccard");var a=c.querySelectorAll(".accf input").length===4;c.querySelector("input[value=tex]").click();c.querySelector("[data-new]").click();' +
        'const i=__posts.findIndex(p=>p.startsWith("modelhint\n")),j=__posts.findIndex(p=>p.startsWith("send\n"));' +
        'var b=i>=0&&j>i&&/\nsonnet\nmedium$/.test(__posts[i])&&/LaTeX/.test(__posts[j]);' +
        'document.title="R:"+a+b+JSON.stringify(__err)') 'R:truetrue[]'
    PageTest 'glisser une conversation' 'ui.html' (
        'projects=["alpha","beta"];GROUPS={alpha:["G1"]};convs=[{id:"c1",title:"Un",updated:Date.now(),project:"alpha"},{id:"c2",title:"Deux",updated:Date.now()-9,project:"alpha",group:"G1"}];project="alpha";$("#ddProj").click();' +
        'const P=(t,el,x,y,b)=>el.dispatchEvent(new PointerEvent(t,{clientX:x,clientY:y,button:0,buttons:b,bubbles:true}));const ctr=el=>{const r=el.getBoundingClientRect();return[r.left+r.width/2,r.top+r.height/2];};' +
        'const dragTo=(id,q)=>{const s=$("#mConvs [data-c="+id+"] .tx"),[x,y]=ctr(s);P("pointerdown",s,x,y,1);P("pointermove",document,x+20,y+20,1);const tg=typeof q==="string"?$(q):q();tg.scrollIntoView({block:"center"});const[a,b]=ctr(tg);P("pointermove",document,a,b,1);P("pointerup",document,a,b,0);};' +
        'dragTo("c1",()=>[...document.querySelectorAll("#mConvs .mgrp[data-g]")].find(m=>m.dataset.g==="G1"));var a=convs[0].group==="G1"&&convs[0].project==="alpha";' +
        'dragTo("c1","#mConvs [data-dz=loose]");var b=convs[0].group==="";' +
        'dragTo("c2","#mConvs [data-dz=new]");var c=convs[1].group==="Nouveau groupe"&&GROUPS.alpha.includes("Nouveau groupe")&&!!$("#mConvs input.gren");' +
        'commitEdit($("#mConvs input.gren"),true);dragTo("c1","#mProjects [data-p=beta]");var d=convs[0].project==="beta"&&convs[0].group===""&&!$("#dghost")&&!document.body.classList.contains("dragging");' +
        'document.title="R:"+a+b+c+d+JSON.stringify(__err)') 'R:truetruetruetrue[]'
    PageTest 'rappel dans la réponse' 'ui.html' ($sim +
        'input.value="Rappelle-moi";submit();const k=rkey;send("rline\n"+k+"\n"+asst("C est noté.\n```bebene-rappel\n{\"quand\":\"2030-01-02T08:30\",\"quoi\":\"Sortir le linge\"}\n```"));send("rdone\n"+k+"\n0\n");' +
        'var c=$("#log .rcard");var a=!!c&&/Sortir le linge/.test(c.textContent)&&!/bebene-rappel/.test($("#log").textContent);c.querySelector(".rx").click();' +
        'var b=__posts.includes("remindcancel\n2030-01-02T08:30|Sortir le linge")&&!!$("#log .rcard .rdone");document.title="R:"+a+b+JSON.stringify(__err)') 'R:truetrue[]'
    PageTest 'demander sur la sélection' 'ui.html' (
        'const send=m=>__h({data:m});send("selection\nBonjour le monde");var a=$("#selbar").classList.contains("on")&&/Bonjour/.test($("#selbar").textContent);' +
        '$("#selbar [data-a=trad]").click();const p=__posts.filter(x=>x.startsWith("send\n")).pop()||"";var b=/Traduis/.test(p)&&/Bonjour le monde/.test(p)&&!$("#selbar").classList.contains("on");' +
        'send("selection\n");var c=!$("#selbar").classList.contains("on");document.title="R:"+a+b+c+JSON.stringify(__err)') 'R:truetruetrue[]'
    PageTest 'brouillon : sélections gardées et ajoutées' 'ui.html' (
        'const send=m=>__h({data:m});projects=["p1"];GROUPS={p1:["G1"]};project="p1";applyMode();' +
        'send("selection\n"+JSON.stringify({text:"",files:[{p:"C:/A/Docs",d:true}]}));var a=document.querySelectorAll("#selbar .dchip").length===1&&!!$("#dGroup")&&/ces|cet/.test(input.placeholder);' +
        'send("selection\n"+JSON.stringify({text:"Bonjour",files:[{p:"C:/A/Docs",d:true},{p:"C:/A/x.pdf",d:false}]}));var b=document.querySelectorAll("#selbar .dchip").length===3&&JSON.parse(localStorage.getItem("draft")).items.length===3;' +
        '$("#dGroup").value="G1";$("#dGroup").dispatchEvent(new Event("change",{bubbles:true}));$("#selbar [data-rm=\"2\"]").click();var c=DRAFT.group==="G1"&&DRAFT.items.length===2;' +
        'input.value="Analyse ça";submit();save();const p=__posts.filter(x=>x.startsWith("send\n")).pop()||"";var d=/C:\/A\/Docs \(dossier\)/.test(p)&&/Bonjour/.test(p)&&!/x\.pdf/.test(p)&&!DRAFT.items.length&&convs[0].group==="G1"&&convs[0].project==="p1";' +
        'busy=false;send("selection\n"+JSON.stringify({text:"Autre",files:[]}));var e=!$("#log .msg")&&DRAFT.items.length===1&&project==="p1";' +
        'document.title="R:"+a+b+c+d+e+JSON.stringify(__err)') 'R:truetruetruetruetrue[]'
    PageTest 'étiquette longue : croix visible' 'ui.html' (
        'const send=m=>__h({data:m});send("selection\n"+JSON.stringify({text:"",files:[{p:"C:/Users/x/OneDrive - HESSO/3Annee/imagerie medicale/test 1/un dossier au nom vraiment tres tres long pour voir si la croix reste visible",d:true}]}));' +
        'const c=$("#selbar .dchip"),x=c.querySelector("button"),r=x.getBoundingClientRect(),rc=c.getBoundingClientRect(),rb=$("#selbar").getBoundingClientRect();' +
        'var a=r.width>0&&r.right<=rc.right+1&&r.right<=rb.right+1&&document.elementFromPoint(r.left+r.width/2,r.top+r.height/2)===x;x.click();var b=!DRAFT.items.length;' +
        'document.title="R:"+a+b+JSON.stringify(__err)') 'R:truetrue[]'
    PageTest 'point du jour' 'ui.html' (
        'NOTES={enabled:true,notes:[{id:"a",title:"Acheter du pain",pinned:true,shown:true}]};convs=[{id:"c5",title:"Rapport",attn:"pause",updated:1,project:""}];' +
        '__h({data:"brief\n"+JSON.stringify({date:"samedi 22 novembre",today:[{t:"Cours de maths",h:"08:15",l:"Salle 3",k:"",m:false}],soon:[{t:"Examen physique",h:"lun. 24 nov.",k:"exam",m:true}],rappels:[{t:"Appeler Paul",h:"14:00"}]})});' +
        'var b=$("#brief");var a=b.classList.contains("on")&&["Cours de maths","Examen physique","Appeler Paul","Acheter du pain","Rapport"].every(x=>b.textContent.includes(x));' +
        'b.querySelector(".x").click();document.title="R:"+a+!b.classList.contains("on")+JSON.stringify(__err)') 'R:truetrue[]'
    PageTest 'coller une image' 'ui.html' (
        'const dt=new DataTransfer();dt.items.add(new File([new Uint8Array([137,80,78,71])],"a.png",{type:"image/png"}));' +
        'input.dispatchEvent(new ClipboardEvent("paste",{clipboardData:dt,bubbles:true,cancelable:true}));' +
        'let n=0;const w=setInterval(()=>{var a=__posts.some(p=>p.startsWith("pasteimg\ndata:image/png;base64,"));if(!a&&++n<40)return;clearInterval(w);' +
        '__h({data:"pasted\nC:\\t\\img.png"});var b=/img\.png/.test(input.value);document.title="R:"+a+b+JSON.stringify(__err)},50)') 'R:truetrue[]'
    PageResults
}

# 4) (option) Claude réel : 2 conversations en parallèle, puis un 2e message qui réutilise la même session
if ($Claude) {
    Remove-Item "$out\run.txt" -ErrorAction SilentlyContinue
    RunApp @('--runtest', "$out\run.txt") 180 | Out-Null
    $r = if (Test-Path "$out\run.txt") { Get-Content "$out\run.txt" -Encoding UTF8 } else { @() }
    $pids = $r | Where-Object { $_ -match 'result .* · A · pid (\d+)' } | ForEach-Object { [regex]::Match($_, 'pid (\d+)').Groups[1].Value }
    Result 'Claude · 2 tâches en parallèle' (($r | Where-Object { $_ -match 'rdone \| [AB] \| 0' }).Count -ge 3) ($r -join ' / ')
    Result 'Claude · session gardée ouverte' ($pids.Count -ge 2 -and ($pids | Select-Object -Unique).Count -eq 1) ("pids A : " + ($pids -join ', '))
    Remove-Item "$out\perm.txt" -ErrorAction SilentlyContinue
    RunApp @('--permtest', "$out\perm.txt") 260 | Out-Null
    $pr = if (Test-Path "$out\perm.txt") { Get-Content "$out\perm.txt" -Encoding UTF8 } else { @() }
    $ppids = $pr | Where-Object { $_ -match '^rdone 0 · pid (\d+)' } | ForEach-Object { [regex]::Match($_, 'pid (\d+)').Groups[1].Value }
    Result 'Claude · accord en cours de tour, sans relance' (($pr -contains 'perms=1') -and $ppids.Count -eq 2 -and ($ppids | Select-Object -Unique).Count -eq 1) ($pr -join ' / ')
    # préparer avant de produire : demande floue = réponse dans la discussion (aucun essai d écriture) ; écriture non demandée = bloquée par le gardien
    $dt = Join-Path $env:USERPROFILE 'BebeneDocTest'                             # hors de %TEMP% (toujours libre pour le gardien)
    Remove-Item $dt -Recurse -Force -ErrorAction SilentlyContinue; Remove-Item "$out\doc.txt" -ErrorAction SilentlyContinue
    RunApp @('--doctest', "$out\doc.txt", $dt) 220 | Out-Null
    $dr = if (Test-Path "$out\doc.txt") { Get-Content "$out\doc.txt" -Encoding UTF8 } else { @() }
    Result 'Claude · demande floue : pas de fichier' ($dr -contains 'writesD=0') ($dr -join ' / ')
    Result 'Claude · fichier non demandé bloqué' ($dr -contains 'fichierE=False' -and ($dr | Where-Object { $_ -like 'rdone*' }).Count -eq 2) ($dr -join ' / ')
    Remove-Item $dt -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ""
if ($fails) { Write-Host "$fails test(s) en échec" -ForegroundColor Red; exit 1 } else { Write-Host "Tout est OK" -ForegroundColor Green }
