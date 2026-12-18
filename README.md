# Roadie

**Launcher de músicas para o [YARG](https://github.com/YARC-Official/YARG).** Você baixa no RhythmVerse, o Roadie
converte os pacotes de Xbox 360 sem precisar do C3 e deixa tudo pronto no jogo. Também dá para trocar músicas com os
amigos. É um programa só, para Windows.

![Tela Início do Roadie](docs/manual/telas/inicio.png)

## O que ele faz

- **Loja:** o RhythmVerse dentro do launcher. Você navega e clica em Download como num navegador; o Roadie recebe o arquivo.
- **Conversão automática:** pacotes de Rock Band de Xbox 360 (CON) viram músicas de PC (`song.ini`, `notes.mid`,
  áudio Opus por instrumento, capa), como o C3 CON Tools faria, e vão para a pasta certa.
- **Biblioteca:** tudo o que você tem, com busca, filtros, duplicatas e músicas rejeitadas pelo YARG.
- **Sala com amigos (P2P):** compara as bibliotecas e troca músicas direto entre os computadores, por VPN (Radmin,
  Tailscale, ZeroTier, Hamachi), só com o que cada um autorizar.
- **Jogar:** abre o YARG e, depois da partida, marca as músicas que o jogo não conseguiu abrir.

## Para usar

- **Manual com fotos, passo a passo:** [`docs/Manual do Roadie.pdf`](<docs/Manual do Roadie.pdf>).
- **Instalador:** `Roadie-Setup-<versão>.exe`, gerado por `build\installer.ps1`. Ele instala só para o usuário,
  sem pedir administrador, em `%LOCALAPPDATA%\Programs\Roadie`. Cria atalhos no menu Iniciar e, se a pessoa quiser,
  na Área de Trabalho, e aparece em "Aplicativos" do Windows para desinstalar. Não precisa instalar o .NET. Para
  atualizar, basta instalar a versão nova por cima; desinstalar não apaga músicas nem configurações.
- Precisa de:
  - Windows 10 ou 11, 64 bits;
  - Microsoft Edge WebView2 Runtime para a Loja (já vem no Windows 11);
  - o YARG instalado pelo YARC Launcher. Isso é opcional: dá para baixar e organizar músicas antes.
- Para usar a Sala com amigos, todos precisam estar na mesma VPN.

## Para desenvolver

Requisitos: Windows e o .NET SDK 10. A interface é em WPF.

```powershell
dotnet build Roadie.sln
dotnet test tests\Roadie.Tests
dotnet run --project src\Roadie.App          # abre o launcher
.\build\publish.ps1                          # pasta distribuível em dist\Roadie (não exige .NET instalado)
.\build\installer.ps1                        # instalador em dist\Roadie-Setup-<versão>.exe (precisa do Inno Setup 6)
```

A versão do app e do instalador vem de `src\Directory.Build.props`.

Para importar ao abrir: `Roadie.exe <arquivo ou pasta>`. Também funciona arrastando arquivos para a janela ou para o ícone.

### Estrutura

| Pasta | Papel |
|---|---|
| `src/Roadie.Core` | Formatos (CON/STFS, DTA, mogg, song.ini, sng), biblioteca, banco SQLite, pipeline de instalação, extração segura de zip/rar/7z, integração com o YARG |
| `src/Roadie.Converter` | Motor de conversão CON → PC: decodifica o mogg (Vorbis), separa os instrumentos e grava Opus |
| `src/Roadie.ConverterHost` | Processo separado que roda o conversor (o launcher não cai se uma conversão falhar) |
| `src/Roadie.Sync` | Sala P2P: servidor HTTP local (Kestrel), cliente, inventário, consentimento e comparação |
| `src/Roadie.App` | Interface WPF (tema Fluent escuro/claro) com a Loja em WebView2 |
| `tests/Roadie.Tests` | Testes de formatos, conversão (inclusive pelo processo separado), pipeline, arquivos compactados, jogo e sync |
| `third_party/YARG.Core` | Leitura de CON (STFS) e de DTA com o mesmo código do jogo (LGPL-3.0, sem modificações) |
| `build/` | `publish.ps1` (pasta para distribuir) e `installer.ps1` com `installer/Roadie.iss` (instalador Inno Setup) e `installer/make_icon.py` (desenha o ícone) |
| `docs/` | Manual do usuário em PDF. As fotos das telas e o gerador ficam em `docs/manual` (`gerar.ps1` refaz o PDF; precisa de Python com Pillow e do Microsoft Edge) |

### Como uma música chega ao jogo

1. **Download ou importação:** o arquivo vai para `staging\<job>`, nunca direto para a pasta do jogo.
2. **Análise:** identifica o formato pelo conteúdo, não pelo nome. Arquivos compactados são extraídos com limites de
   tamanho, quantidade e taxa de compressão. Executáveis e scripts são descartados e nunca executados.
3. **Conversão (CON):** acontece no processo `Roadie.ConverterHost`, com tempo limite. Áudio criptografado não é
   convertido.
4. **Validação:** confere os arquivos e calcula a identidade da música (BLAKE3 do conteúdo).
5. **Duplicatas:** uma música com conteúdo idêntico é ignorada. Uma versão parecida (mesmo título, artista e charter)
   pede a sua decisão.
6. **Instalação atômica:** a pasta final só aparece completa, em uma destas subpastas da biblioteca: `RhythmVerse`,
   `RhythmVerse (CON)`, `Amigos`, `Importadas`.

Na primeira execução, o assistente adiciona a pasta da biblioteca às configurações do YARG, com cópia de segurança do
`settings.json`. Também dá para fazer isso depois, pela tela Início.

### Decisões de implementação

- **Motor de conversão próprio.** O C3 CON Tools e o Nautilus são programas com interface, não bibliotecas, e não
  podem ser automatizados com segurança. O Roadie lê o CON e o DTA com o YARG.Core, o mesmo código do jogo: o que ele
  lê, o YARG também lê. A conversão roda em processo separado.
- **Áudio em Opus** (`.opus`, que o YARG lê). O codificador Vorbis disponível para .NET se mostrou instável com mais de
  2 canais e adiantava o áudio em ~23 ms. O Opus (Concentus) mantém a sincronia exata, verificada por teste.
  Qualidade 1–10 = 64–208 kbps por faixa (padrão 5 = 128 kbps).
- **Faixas por instrumento (stems)**, com a mesma divisão de canais que o YARG usa. Faixas em silêncio são descartadas.
- **Sala sem servidor central.** Cada computador abre um servidor HTTP só na rede escolhida (a VPN). O convite
  (`ROADIE-...`) leva a sala, o segredo e o endereço de quem convidou. Nada é compartilhado sem permissão por música, e
  o que chega de um amigo passa pela mesma análise de um download.

### Dados, logs e variáveis

- **Dados do aplicativo:** ficam em `%LOCALAPPDATA%\Roadie`. Lá estão o banco `roadie.db`, as pastas `staging`,
  `originais` e `quarentena`, o perfil do navegador e os `logs`. Nada disso fica dentro das pastas lidas pelo YARG.
- **`ROADIE_DATA_DIR`:** usa outra pasta de dados, por exemplo para uma cópia portátil ou para testes. Roda uma
  instância por pasta de dados.
- **`ROADIE_LOG_DEBUG=1`:** liga o log detalhado.

## Limitações conhecidas

- Os testes usam arquivos gerados (CON/STFS e áudio sintéticos). Ainda falta validar com uma amostra grande de CONs
  reais do RhythmVerse e com o YARG lendo a biblioteca.
- CON com áudio criptografado não é convertido nem instalado (o YARG também não o abriria).
- Pacotes PIRS e `.yargsong` são reconhecidos, mas não suportados.
- Sem atualização automática: para atualizar, instale a versão nova por cima.
- O instalador e o programa não têm assinatura digital, então o Windows mostra o aviso "O Windows protegeu o
  computador" na primeira vez (o manual explica o que fazer).
- Downloads da Loja e transferências da Sala só podem ser cancelados; ainda não dá para pausar e retomar.

## Licenças

- **Componentes de terceiros:** cada um segue a sua própria licença, listada em
  [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md).
- **YARG.Core (LGPL-3.0):** é usado sem modificações, como biblioteca separada. O código-fonte está em
  `third_party/YARG.Core`.
- **Código do próprio Roadie:** ainda não tem uma licença escolhida. Até lá, todos os direitos ficam com o autor.

## Aviso

O Roadie é um projeto independente. Não é afiliado ao YARG/YARC, ao RhythmVerse, à Microsoft nem aos autores do C3 CON
Tools. As músicas e os charts pertencem aos seus autores: o Roadie mantém os créditos de cada chart e não redistribui
conteúdo por conta própria.
