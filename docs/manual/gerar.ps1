# Gera "docs\Manual do Roadie.pdf" a partir das telas em docs\manual\telas.
# Precisa de: Python 3 com Pillow (pip install pillow) e Microsoft Edge (já vem no Windows).
# Uso: powershell -ExecutionPolicy Bypass -File docs\manual\gerar.ps1
$ErrorActionPreference = "Stop"
$here = $PSScriptRoot
$site = Join-Path $env:TEMP "roadie-manual-site"
$pdf = Join-Path (Split-Path $here -Parent) "Manual do Roadie.pdf"

python -I "$here\build_manual.py" "$here\telas" "$site"
if ($LASTEXITCODE -ne 0) { throw "Falha ao montar o HTML do manual." }

$edge = @(
    "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe",
    "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $edge) { throw "Microsoft Edge não encontrado." }

$edgeData = Join-Path $env:TEMP "roadie-manual-edge"
$url = "file:///" + ((Join-Path $site "index.html") -replace '\\', '/')
$p = Start-Process -FilePath $edge -PassThru -WindowStyle Hidden -ArgumentList @(
    "--headless=new", "--disable-gpu", "--no-first-run", "--no-default-browser-check",
    "--user-data-dir=`"$edgeData`"", "--no-pdf-header-footer", "--virtual-time-budget=4000",
    "--print-to-pdf=`"$pdf`"", "`"$url`"")
if (-not $p.WaitForExit(120000)) { Stop-Process -Id $p.Id -Force; throw "O Edge demorou demais para gerar o PDF." }
Write-Host "PDF gerado: $pdf"
