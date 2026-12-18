# Gera o instalador do Roadie: dist\Roadie-Setup-<versão>.exe
#   .\build\installer.ps1              -> publica o app e monta o instalador
#   .\build\installer.ps1 -SkipPublish -> só monta o instalador com o dist\Roadie que já existe
#
# Precisa do Inno Setup 6 (https://jrsoftware.org/isinfo.php), instalado para o usuário ou para todos.
param([switch]$SkipPublish)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$source = Join-Path $root 'dist\Roadie'

# A versão vem de src\Directory.Build.props, a mesma que aparece no app.
$version = ([xml](Get-Content (Join-Path $root 'src\Directory.Build.props') -Raw)).Project.PropertyGroup.Version
if (-not $version) { throw 'Versão não encontrada em src\Directory.Build.props.' }

$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 não encontrado. Instale em https://jrsoftware.org/isinfo.php e rode de novo.' }

if (-not $SkipPublish) { & (Join-Path $PSScriptRoot 'publish.ps1') -Output $source }
if (-not (Test-Path (Join-Path $source 'Roadie.exe'))) { throw "Não achei $source\Roadie.exe. Rode sem -SkipPublish." }

Write-Host "Montando o instalador do Roadie $version"
& $iscc /Qp "/DAppVersion=$version" "/DSourceDir=$source" (Join-Path $PSScriptRoot 'installer\Roadie.iss')
if ($LASTEXITCODE -ne 0) { throw 'O Inno Setup não conseguiu montar o instalador.' }

$setup = Get-Item (Join-Path $root "dist\Roadie-Setup-$version.exe")
Write-Host ("Pronto: {0} ({1:N0} MB)" -f $setup.FullName, ($setup.Length / 1MB))
