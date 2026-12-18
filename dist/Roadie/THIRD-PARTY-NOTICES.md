# Componentes de terceiros

O Roadie usa os componentes abaixo. Cada um continua sob a sua própria licença.

## Distribuídos com o Roadie

| Componente | Versão | Licença | Projeto |
|---|---|---|---|
| YARG.Core | commit `143cf57c6fb639fd527365c7440d9d27d3cbda94` | **LGPL-3.0** | https://github.com/YARC-Official/YARG.Core |
| Melanchall.DryWetMidi.Nativeless (dependência do YARG.Core) | 7.0.0 | MIT | https://github.com/melanchall/drywetmidi |
| Newtonsoft.Json (dependência do YARG.Core) | 13.0.3 | MIT | https://www.newtonsoft.com/json |
| ZString (dependência do YARG.Core) | 2.5.1 | MIT | https://github.com/Cysharp/ZString |
| Concentus (codificador Opus) | 2.2.3 | BSD (licença do libopus) | https://github.com/lostromb/concentus |
| NVorbis (decodificador Vorbis) | 0.10.5 | MIT | https://github.com/NVorbis/NVorbis |
| SharpCompress (zip, rar, 7z) | 0.50.12 | MIT | https://github.com/adamhathcock/sharpcompress |
| Blake3.NET | 3.0.2 | BSD-2-Clause | https://github.com/xoofx/Blake3.NET |
| Microsoft.Data.Sqlite | 11.0.1 | MIT | https://github.com/dotnet/efcore |
| SQLitePCLRaw | 3.0.5 | Apache-2.0 | https://github.com/ericsink/SQLitePCL.raw |
| SQLite | — | Domínio público | https://sqlite.org |
| Serilog e Serilog.Sinks.File | 4.4.2 / 8.0.0 | Apache-2.0 | https://serilog.net |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | https://github.com/CommunityToolkit/dotnet |
| Microsoft.Web.WebView2 (SDK) | 1.0.4402.50 | Licença BSD da Microsoft (ver o pacote) | https://aka.ms/webview |
| .NET (runtime, WPF, ASP.NET Core/Kestrel) | 10 | MIT | https://github.com/dotnet |

O Microsoft Edge WebView2 Runtime não é distribuído com o Roadie: ele vem com o Windows 11 ou é instalado pela Microsoft.

## Somente nos testes (não distribuídos)

| Componente | Licença |
|---|---|
| OggVorbisEncoder 1.2.2 (gera áudio de teste) | MIT |
| xUnit, Microsoft.NET.Test.Sdk, coverlet | Apache-2.0 / MIT |

## Sobre a LGPL-3.0 do YARG.Core

- O YARG.Core é usado **sem modificações**, como biblioteca separada (`YARG.Core.dll`).
- O código-fonte usado está em `third_party/YARG.Core` (commit acima) e no repositório oficial.
- Na versão publicada, o texto da licença está em `licenses/YARG.Core-LGPL-3.0.txt`.
- Você pode trocar o `YARG.Core.dll` por outra versão compatível compilada por você: nada é empacotado em arquivo único.

## Marcas

YARG, YARC, RhythmVerse, Rock Band, Clone Hero e Xbox são marcas dos seus respectivos donos. O Roadie é um projeto
independente: não é afiliado nem endossado por eles. As músicas e charts pertencem aos seus autores; o Roadie mantém os
créditos de cada chart e não redistribui conteúdo por conta própria.
