# Régénère l'icône et le logo de Bébène à partir du VRAI sprite du chat (pose assise, de face),
# pour qu'ils ressemblent toujours au chat de l'application. À relancer après un changement du dessin du chat.
# Prérequis : Bébène compilé (build.ps1). Puis relancer build.ps1 pour refaire bebene.ico.
# Sorties :
#   assets\icone-bebene.png   buste 32×32 pixels du dessin, agrandi ×32 (1024 px) : source de bebene.ico
#   assets\logo-bebene.png    chat entier (1024 px, fond transparent)
#   docs\images\icone.png     copie de l'icône (README)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $env:USERPROFILE 'ClaudeCompanion\ClaudeCompanion.exe'
if (-not (Test-Path $exe)) { throw "Bébène n'est pas compilé : lance d'abord build.ps1" }
$tmp = Join-Path $env:TEMP 'bebene-icones'
$env:BEBENE_BUSTE = '17 7 32'          # cadrage du buste dans le sprite (x y côté, en pixels du dessin)
Start-Process $exe -ArgumentList '--icones', "`"$tmp`"" -Wait
Remove-Item Env:BEBENE_BUSTE
Copy-Item (Join-Path $tmp 'icone-bebene.png') (Join-Path $PSScriptRoot 'icone-bebene.png') -Force
Copy-Item (Join-Path $tmp 'logo-bebene.png') (Join-Path $PSScriptRoot 'logo-bebene.png') -Force
Copy-Item (Join-Path $tmp 'icone-bebene.png') (Join-Path $root 'docs\images\icone.png') -Force
Write-Host 'Icône et logo régénérés depuis le sprite. Relance build.ps1 pour refaire bebene.ico.'
