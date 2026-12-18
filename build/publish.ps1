# Gera a pasta distribuível do Roadie (sem exigir .NET instalado na máquina do usuário).
#   .\build\publish.ps1                 -> dist\Roadie
#   .\build\publish.ps1 -Output D:\x    -> D:\x
#
# O conversor é publicado na mesma pasta do aplicativo e usa o mesmo runtime autocontido.
# Nada é empacotado em arquivo único: o YARG.Core (LGPL-3.0) continua um YARG.Core.dll separado e substituível.
param(
    [string]$Output = (Join-Path $PSScriptRoot '..\dist\Roadie'),
    [string]$Runtime = 'win-x64',
    [string]$Configuration = 'Release'
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$Output = [IO.Path]::GetFullPath($Output)

Write-Host "Publicando o Roadie em $Output ($Runtime, $Configuration)"

# 1. Aplicativo (WPF + Sync), autocontido.
dotnet publish (Join-Path $root 'src\Roadie.App\Roadie.App.csproj') -c $Configuration -r $Runtime --self-contained true `
    -o $Output -p:DebugType=none
if ($LASTEXITCODE -ne 0) { throw 'Falha ao publicar o aplicativo.' }

# 2. Conversor (processo separado), na mesma pasta e com o mesmo runtime.
dotnet publish (Join-Path $root 'src\Roadie.ConverterHost\Roadie.ConverterHost.csproj') -c $Configuration -r $Runtime --self-contained true `
    -o $Output -p:DebugType=none
if ($LASTEXITCODE -ne 0) { throw 'Falha ao publicar o conversor.' }

# A pasta "converter" da compilação de desenvolvimento não deve ir junto.
$devConverter = Join-Path $Output 'converter'
if (Test-Path $devConverter) { Remove-Item $devConverter -Recurse -Force }

# 3. Documentação e licenças de terceiros (inclui o código-fonte do YARG.Core em third_party, exigido pela LGPL).
Copy-Item (Join-Path $root 'README.md') $Output -Force
Copy-Item (Join-Path $root 'THIRD-PARTY-NOTICES.md') $Output -Force
$manual = Join-Path $root 'docs\Manual do Roadie.pdf'
if (Test-Path $manual) { Copy-Item $manual $Output -Force }  # manual para quem vai usar (docs\manual\gerar.ps1 recria)
$licenses = Join-Path $Output 'licenses'
New-Item -ItemType Directory -Force $licenses | Out-Null
Copy-Item (Join-Path $root 'third_party\YARG.Core\LICENSE') (Join-Path $licenses 'YARG.Core-LGPL-3.0.txt') -Force

$size = (Get-ChildItem $Output -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
Write-Host ("Pronto: {0} ({1:N0} MB). Execute Roadie.exe." -f $Output, $size)
