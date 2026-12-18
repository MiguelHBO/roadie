"""Monta o Manual do Roadie (HTML A4) a partir das fotos das telas.

Uso: python -I build_manual.py <pasta-das-fotos> <pasta-saida>
Gera <pasta-saida>/index.html e <pasta-saida>/img/*.png; o PDF sai do Edge (print-to-pdf).
"""
import shutil
import sys
from pathlib import Path

from PIL import Image

SHOTS = Path(sys.argv[1])
OUT = Path(sys.argv[2])
IMG = OUT / "img"
if OUT.exists():
    # Só apaga uma pasta que este script mesmo gerou (ou vazia), para não levar nada junto por engano.
    if any(OUT.iterdir()) and not (OUT / "index.html").exists():
        sys.exit(f"A pasta de saída {OUT} já tem outros arquivos; escolha uma pasta vazia.")
    shutil.rmtree(OUT)
IMG.mkdir(parents=True)

W, H = 1320, 840  # tamanho das fotos da janela principal


def img(name, crop=None, out=None):
    """Copia (ou recorta) uma foto para img/ e devolve (arquivo, largura, altura)."""
    src = Image.open(SHOTS / f"{name}.png").convert("RGB")
    if crop:
        src = src.crop(crop)
    out = out or name
    src.save(IMG / f"{out}.png", optimize=True)
    return f"img/{out}.png", src.width, src.height


def shot(name, callouts=(), crop=None, out=None, cls="", boxes=()):
    """Foto com marcadores numerados. callouts: (número, x, y) em pixels da foto original."""
    path, w, h = img(name, crop, out)
    ox, oy = (crop[0], crop[1]) if crop else (0, 0)
    marks = []
    for x0, y0, x1, y1 in boxes:
        marks.append(
            f'<span class="hl" style="left:{(x0 - ox) / w * 100:.2f}%;top:{(y0 - oy) / h * 100:.2f}%;'
            f'width:{(x1 - x0) / w * 100:.2f}%;height:{(y1 - y0) / h * 100:.2f}%"></span>')
    for n, x, y in callouts:
        marks.append(f'<span class="co" style="left:{(x - ox) / w * 100:.2f}%;top:{(y - oy) / h * 100:.2f}%">{n}</span>')
    return f'<div class="shot {cls}"><img src="{path}" alt="">{"".join(marks)}</div>'


def legend(items):
    lis = "".join(f'<li><span class="n">{n}</span><div>{t}</div></li>' for n, t in items)
    return f'<ol class="legend">{lis}</ol>'


def ico(code, cls=""):
    return f'<i class="i {cls}">&#x{code};</i>'


def box(kind, title, body, icon=None):
    icons = {"tip": "EA80", "warn": "E7BA", "ok": "EA18", "info": "E946"}
    return (f'<div class="box {kind}"><div class="bh">{ico(icon or icons[kind])}<b>{title}</b></div>'
            f'<div class="bb">{body}</div></div>')


def page(num, kicker, title, icon, body, color="c1"):
    return f"""
<section class="page">
  <header class="chap {color}">
    <div class="chip">{ico(icon)}</div>
    <div><div class="kicker">{kicker}</div><h1>{title}</h1></div>
  </header>
  {body}
  <footer><span>{ico("E8D6")} Manual do Roadie</span><span class="pg">{num}</span></footer>
</section>"""


def steps(items):
    lis = "".join(f'<li><span class="n">{i}</span><div>{t}</div></li>' for i, t in enumerate(items, 1))
    return f'<ol class="steps">{lis}</ol>'


def btn(text):
    return f'<span class="btn">{text}</span>'


# ------------------------------------------------------------------ capa

def highway_svg():
    """Pista de notas em perspectiva (motivo genérico de jogo de ritmo) com 5 notas coloridas."""
    def left(y):
        return 335 - 300 * (y / 600)

    def right(y):
        return 465 + 300 * (y / 600)

    parts = [
        '<defs>'
        '<linearGradient id="hw" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#1a1440" stop-opacity="0"/>'
        '<stop offset=".35" stop-color="#1b1745" stop-opacity=".85"/><stop offset="1" stop-color="#0d0b25"/></linearGradient>'
        '<linearGradient id="edge" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#7b5cff" stop-opacity="0"/>'
        '<stop offset="1" stop-color="#4cc2ff"/></linearGradient>'
        '<radialGradient id="glow"><stop offset="0" stop-color="#fff" stop-opacity=".9"/><stop offset="1" stop-color="#fff" stop-opacity="0"/></radialGradient>'
        '</defs>',
        f'<polygon points="{left(0)},0 {right(0)},0 {right(600)},600 {left(600)},600" fill="url(#hw)"/>',
    ]
    for y in (560, 478, 410, 352, 303, 262, 227, 197, 171, 149, 130, 113, 98, 85, 73):
        parts.append(f'<line x1="{left(y):.1f}" y1="{y}" x2="{right(y):.1f}" y2="{y}" stroke="#ffffff" stroke-opacity="{0.05 + y / 600 * 0.14:.2f}" stroke-width="{1 + y / 300:.1f}"/>')
    for i in range(6):
        t = i / 5
        parts.append(f'<line x1="{left(0) + (right(0) - left(0)) * t:.1f}" y1="0" x2="{left(600) + (right(600) - left(600)) * t:.1f}" y2="600" '
                     f'stroke="{"url(#edge)" if i in (0, 5) else "#ffffff"}" stroke-opacity="{1 if i in (0, 5) else 0.12}" stroke-width="{4 if i in (0, 5) else 1.5}"/>')
    colors = ["#2ee06f", "#ff4757", "#ffd32a", "#2e9bff", "#ff9f1a"]
    gems = [(0, 470), (2, 470), (1, 380), (3, 318), (4, 262), (2, 228), (0, 186), (3, 160), (1, 130), (4, 112), (2, 96), (0, 82)]
    for lane, y in gems:
        lw = (right(y) - left(y)) / 5
        cx = left(y) + lw * (lane + 0.5)
        rx = lw * 0.36
        ry = rx * 0.42
        c = colors[lane]
        parts.append(f'<ellipse cx="{cx:.1f}" cy="{y + ry * 0.35:.1f}" rx="{rx:.1f}" ry="{ry:.1f}" fill="#000" opacity=".45"/>')
        parts.append(f'<ellipse cx="{cx:.1f}" cy="{y:.1f}" rx="{rx:.1f}" ry="{ry:.1f}" fill="{c}" stroke="#fff" stroke-opacity=".85" stroke-width="{max(1, rx / 9):.1f}"/>')
        parts.append(f'<ellipse cx="{cx - rx * 0.25:.1f}" cy="{y - ry * 0.3:.1f}" rx="{rx * 0.35:.1f}" ry="{ry * 0.3:.1f}" fill="#fff" opacity=".55"/>')
    y = 560
    lw = (right(y) - left(y)) / 5
    for lane in range(5):
        cx = left(y) + lw * (lane + 0.5)
        parts.append(f'<ellipse cx="{cx:.1f}" cy="{y}" rx="{lw * 0.4:.1f}" ry="{lw * 0.17:.1f}" fill="none" stroke="{colors[lane]}" stroke-width="5"/>')
        parts.append(f'<ellipse cx="{cx:.1f}" cy="{y}" rx="{lw * 0.55:.1f}" ry="{lw * 0.24:.1f}" fill="url(#glow)" opacity=".18"/>')
    return f'<svg class="highway" viewBox="0 0 800 600" preserveAspectRatio="none">{"".join(parts)}</svg>'


hero, _, _ = img("inicio", out="capa")
cover = f"""
<section class="page cover">
  <div class="beams"></div>
  {highway_svg()}
  <div class="cover-top">
    <div class="brand-row">
      <div class="brand">{ico("E8D6")}<span>ROADIE</span></div>
      <div class="cover-meta">Guia para jogadores · Windows 10 e 11<br>Versão 0.1 · Dezembro de 2026</div>
    </div>
    <div class="cover-kicker">Manual de utilização</div>
    <h1 class="cover-title">Suas músicas do YARG,</h1>
    <svg class="cover-grad" width="460" height="54" aria-label="sem complicação.">
      <defs><linearGradient id="tg" x1="0" y1="0" x2="1" y2="0">
        <stop offset="0" stop-color="#4cc2ff"/><stop offset=".5" stop-color="#a78bfa"/><stop offset="1" stop-color="#ff5c9a"/>
      </linearGradient></defs>
      <text x="0" y="41" fill="url(#tg)">sem complicação.</text>
    </svg>
    <p class="cover-sub">Baixe no RhythmVerse, converta sem abrir o C3, organize tudo num lugar só e troque músicas com os amigos.</p>
    <div class="cover-tags">
      <span>{ico("E719")} Loja</span><span>{ico("E8AB")} Conversão automática</span><span>{ico("E8F1")} Biblioteca</span><span>{ico("E716")} Sala com amigos</span>
    </div>
  </div>
  <div class="hero"><img src="{hero}" alt=""></div>
</section>"""

# ------------------------------------------------------------------ páginas

pages = [cover]

pages.append(page(2, "Antes de começar", "Olá! Este é o Roadie", "E8D6", f"""
<p class="lead">O Roadie é um programa para Windows que cuida das suas músicas do <b>YARG</b>. Você escolhe a música no
RhythmVerse e clica em <b>Download</b>; o Roadie faz o resto: baixa, converte se precisar, coloca na pasta certa e avisa
quando estiver pronta. E, se quiser, compara a sua coleção com a dos amigos e troca músicas com eles.</p>
<div class="features">
  <div class="feat f1">{ico("E719")}<h3>Loja</h3><p>O site RhythmVerse aberto dentro do Roadie. Clicou em Download, pronto.</p></div>
  <div class="feat f2">{ico("E8AB")}<h3>Conversão automática</h3><p>Músicas de Xbox 360 (CON) viram formato de PC sozinhas. Nada de abrir o C3 CON Tools.</p></div>
  <div class="feat f3">{ico("E8F1")}<h3>Biblioteca</h3><p>Todas as suas músicas num lugar só, com capa, busca e filtros.</p></div>
  <div class="feat f4">{ico("E716")}<h3>Sala com amigos</h3><p>Veja o que falta para você e baixe direto do computador do amigo.</p></div>
</div>
<div class="two">
  <div class="card">
    <h2>{ico("E73E")} Do que você precisa</h2>
    <ul class="check">
      <li>Um computador com <b>Windows 10 ou 11</b>.</li>
      <li>O <b>YARG</b> instalado (pelo YARC Launcher oficial).</li>
      <li><b>Internet</b> para baixar as músicas.</li>
      <li>Para a Sala: você e seus amigos na <b>mesma VPN</b>, como a Radmin VPN (é grátis).</li>
    </ul>
  </div>
  <div class="card">
    <h2>{ico("E8A5")} Neste manual</h2>
    <ul class="toc">
      <li><span>1. Instalando o Roadie</span><b>3</b></li>
      <li><span>2. Primeira vez: o assistente</span><b>4</b></li>
      <li><span>3. Tela Início</span><b>6</b></li>
      <li><span>4. Baixar músicas na Loja</span><b>7</b></li>
      <li><span>5. Instalações e decisões</span><b>8</b></li>
      <li><span>6. Biblioteca</span><b>10</b></li>
      <li><span>7. Músicas que você já tem</span><b>11</b></li>
      <li><span>8. Sala com amigos</span><b>12</b></li>
      <li><span>9. Configurações</span><b>15</b></li>
      <li><span>10. Problemas comuns</span><b>16</b></li>
      <li><span>Cola rápida</span><b>17</b></li>
    </ul>
  </div>
</div>
{box("tip", "Dica para ler este manual", "Os <span class='co inline'>1</span> círculos coloridos nas imagens mostram onde clicar. A explicação de cada número fica logo abaixo da imagem.")}
""", "c1"))

pages.append(page(3, "Capítulo 1", "Instalando o Roadie", "E896", f"""
<p class="lead">O Roadie vem num instalador: um arquivo chamado <b>Roadie-Setup</b> (por exemplo, <b>Roadie-Setup-0.1.0.exe</b>). Não precisa de senha de administrador.</p>
{steps([
    "Dê dois cliques no <b>Roadie-Setup</b>. Se aparecer uma tela azul do Windows, veja o quadro abaixo.",
    "Clique em <b>Avançar</b> até aparecer o botão <b>Instalar</b>. Deixe marcado <b>Criar um atalho na área de trabalho</b>.",
    "Clique em <b>Instalar</b> e espere a barra encher. Leva menos de um minuto.",
    "No final, deixe marcado <b>Abrir o Roadie agora</b> e clique em <b>Concluir</b>. Na primeira vez, um assistente faz 5 perguntas rápidas (próximo capítulo).",
])}
<div class="smart">
  <div class="smart-txt">
    <h2>{ico("EA18")} Apareceu uma tela azul do Windows?</h2>
    <p>Na primeira vez, o Windows pode mostrar <b>“O Windows protegeu o computador”</b>. Isso acontece com programas novos que
    ainda não têm assinatura digital, como o Roadie.</p>
    <p>Se você recebeu o instalador de alguém de confiança, clique em <b>Mais informações</b> e depois em <b>Executar assim mesmo</b>.
    Ele só pergunta isso uma vez.</p>
  </div>
  <div class="smart-ill" aria-hidden="true">
    <div class="sm-win">
      <div class="sm-title">O Windows protegeu o computador</div>
      <div class="sm-text">O Microsoft Defender SmartScreen impediu a inicialização de um aplicativo não reconhecido…</div>
      <div class="sm-link">Mais informações <span class="co small">1</span></div>
      <div class="sm-btns"><span class="sm-run">Executar assim mesmo <span class="co small">2</span></span><span class="sm-no">Não executar</span></div>
    </div>
    <div class="ill-cap">Ilustração simplificada</div>
  </div>
</div>
<div class="two">
  <div class="card">
    <h2>{ico("E768")} Depois de instalado</h2>
    <ul class="check">
      <li>Abra pelo atalho <b>Roadie</b> na Área de Trabalho ou no <b>menu Iniciar</b>.</li>
      <li>No menu Iniciar também fica este <b>Manual do Roadie</b>.</li>
      <li>A Loja precisa do <b>Microsoft Edge WebView2</b>. Se ele faltar, o instalador avisa e abre a página para baixar.</li>
    </ul>
  </div>
  <div class="stack">
    {box("ok", "Chegou uma versão nova?", "É só abrir o instalador novo e instalar por cima. Suas músicas, a biblioteca e as configurações continuam lá.")}
    {box("tip", "Quer desinstalar?", "Em <b>Configurações do Windows → Aplicativos</b>, procure <b>Roadie</b> e clique em <b>Desinstalar</b>. As suas músicas não são apagadas.")}
  </div>
</div>
{box("info", "Abriu e apareceu “O Roadie já está aberto”?", "Ele já estava rodando. Procure o ícone do Roadie na barra de tarefas, embaixo da tela.")}
""", "c2"))
wiz = {i: img(f"wiz-{i}")[0] for i in range(1, 6)}


def wstep(i, title, text):
    return f'<div class="wstep"><div class="wimg"><img src="{wiz[i]}" alt=""></div><div class="wtxt"><div class="wn">Passo {i}</div><h3>{title}</h3>{text}</div></div>'


pages.append(page(4, "Capítulo 2", "Primeira vez: o assistente", "E8FB", f"""
<p class="lead">Na primeira vez que você abre o Roadie, ele faz 5 perguntas. Leva menos de um minuto, e tudo pode ser mudado depois em <b>Configurações</b>.</p>
{wstep(1, "Onde está o YARG?", "<p>O Roadie procura o YARG sozinho. Se encontrar, o caminho já aparece preenchido com a mensagem <b>YARG.exe encontrado</b>.</p><p>Se não encontrar, clique em <b>Procurar…</b> e escolha o arquivo <b>YARG.exe</b>. Ainda não tem o YARG? Pode seguir sem ele e configurar depois.</p>")}
{wstep(2, "Onde guardar as músicas?", "<p>Escolha a pasta onde o Roadie vai guardar as músicas. Prefira um disco com bastante espaço livre: cada música ocupa em média de 15 a 40 MB.</p><p>Evite pastas do <b>OneDrive</b> ou de outros serviços de nuvem.</p>")}
{wstep(3, "Ligar a biblioteca ao YARG", "<p>Deixe a caixinha <b>marcada</b>. Assim o YARG passa a enxergar as músicas que o Roadie instalar.</p><p><b>Feche o YARG antes de concluir.</b> O Roadie guarda uma cópia de segurança das configurações do jogo antes de mexer.</p>")}
""", "c3"))

home_empty = img("home-vazio")[0]
pages.append(page(5, "Capítulo 2", "Primeira vez: o assistente", "E8FB", f"""
{wstep(4, "Conversão", "<p>Deixe <b>Converter para o formato de PC (recomendado)</b>. Assim, toda música de Xbox 360 (CON) que você baixar é convertida sozinha.</p><p>As outras opções são para quem já conhece: <b>Manter o CON como está</b> e <b>Perguntar a cada download</b>.</p>")}
{wstep(5, "Sala com amigos (opcional)", "<p>Escreva o <b>apelido</b> que seus amigos vão ver na Sala. Depois clique em <b>Concluir</b>.</p><p>A Sala é opcional: você só usa se quiser trocar músicas com amigos.</p>")}
<div class="done">
  <div class="done-txt">
    <h2>{ico("E73E")} Pronto!</h2>
    <p>O Roadie abre na tela <b>Início</b>. Ainda não tem nenhuma música, e está tudo certo: no próximo passo você baixa a primeira na <b>Loja</b>.</p>
    <p class="muted">Se ainda não abriu o YARG nenhuma vez, pode aparecer um aviso amarelo sobre as configurações do YARG. Abra o jogo uma vez, feche, e clique em <b>Adicionar ao YARG</b> no aviso.</p>
  </div>
  <div class="shot small"><img src="{home_empty}" alt=""></div>
</div>
""", "c3"))

pages.append(page(6, "Capítulo 3", "Tela Início", "E80F", f"""
<p class="lead">É a primeira tela que aparece. Dela você abre o jogo e vê, num relance, como estão as suas músicas.</p>
{shot("inicio", [(1, 190, 158), (2, 252, 262), (3, 1100, 175), (4, 1110, 280), (5, 1110, 375), (6, 482, 461)])}
{legend([
    (1, "<b>Menu.</b> Troque de tela por aqui: Início, Loja, Instalações, Biblioteca, Sala e Configurações. O <b>número azul</b> ao lado de Instalações avisa que tem algo esperando você."),
    (2, "<b>JOGAR</b> abre o YARG. Enquanto você joga, o botão mostra “Jogando…”."),
    (3, "<b>Biblioteca:</b> quantas músicas você tem. <b>Abrir</b> leva para a lista completa."),
    (4, "<b>Instalações:</b> o que está sendo baixado ou instalado, e o que precisa da sua decisão."),
    (5, "<b>Amigos:</b> se você está numa sala e quantos amigos estão online."),
    (6, "<b>Instaladas recentemente:</b> as últimas músicas que chegaram, com capa."),
])}
{box("tip", "Quer que o Roadie saia da frente quando você joga?", "Em <b>Configurações → Geral</b>, marque <b>Minimizar o Roadie ao abrir o jogo</b>.")}
""", "c1"))

pages.append(page(7, "Capítulo 4", "Baixar músicas na Loja", "E719", f"""
<p class="lead">A Loja é o site <b>RhythmVerse</b> aberto dentro do Roadie. Você navega do jeito de sempre; a diferença é o que acontece depois do clique em Download.</p>
{shot("loja", [(1, 322, 12), (2, 802, 695), (3, 1165, 250), (4, 1150, 12)], boxes=[(836, 674, 968, 717), (240, 40, 404, 74), (1088, 40, 1254, 75)])}
{legend([
    (1, "<b>Voltar, avançar, recarregar e página inicial</b> da Loja, como num navegador."),
    (2, "<b>Download:</b> clique no botão de download da música no site. O Roadie pega o arquivo daqui."),
    (3, "<b>Downloads:</b> acompanhe o progresso. O botão azul no canto de cima mostra ou esconde este painel."),
    (4, "<b>Abrir no navegador:</b> abre a mesma página no seu navegador de sempre, se precisar."),
])}
<div class="two">
  {box("ok", "Depois do clique, o Roadie faz sozinho", "Baixa o arquivo, confere se é mesmo uma música, <b>converte</b> se for de Xbox 360 (CON) e instala na pasta certa. Você acompanha tudo em <b>Instalações</b>.")}
  {box("tip", "Login e outros sites", "Se o site pedir login, entre normalmente na Loja: o Roadie lembra. Se o download abrir outro site, ele aparece numa nova aba da Loja, e o arquivo também vem para o Roadie.")}
</div>
""", "c2"))

pages.append(page(8, "Capítulo 5", "Instalações", "E896", f"""
<p class="lead">Tudo o que chega (da Loja, de um amigo ou de um arquivo seu) passa por aqui antes de ir para a Biblioteca.</p>
{shot("instalacoes", [(1, 515, 148), (2, 985, 104), (3, 247, 203), (4, 247, 274), (5, 1112, 205)])}
{legend([
    (1, "<b>Filtro:</b> mostre só o que está em andamento, aguardando decisão, concluído ou com erro."),
    (2, "<b>Importar arquivos… / Importar pasta…</b> para músicas que já estão no computador (capítulo 7)."),
    (3, "<b>Instalado:</b> o ✓ verde mostra que a música já está na Biblioteca."),
    (4, "<b>Aguardando sua decisão:</b> o Roadie precisa de uma resposta sua. Clique numa das opções da caixa amarela."),
    (5, "<b>Botões da linha:</b> abrir a pasta da música, ver o registro do que aconteceu e tirar da lista."),
])}
<table class="states">
  <tr><td><span class="st ok">{ico("E73E")}</span></td><td><b>Instalado</b></td><td>Está na Biblioteca e pronta para o YARG.</td></tr>
  <tr><td><span class="st run">{ico("E896")}</span></td><td><b>Baixando, Convertendo, Instalando…</b></td><td>É só esperar. Você pode continuar usando o Roadie.</td></tr>
  <tr><td><span class="st ask">{ico("E9CE")}</span></td><td><b>Aguardando sua decisão</b></td><td>Responda na caixa amarela (veja a próxima página).</td></tr>
  <tr><td><span class="st err">{ico("E783")}</span></td><td><b>Erro</b></td><td>Leia a mensagem e use <b>Tentar de novo</b>, se aparecer.</td></tr>
</table>
""", "c3"))

pages.append(page(9, "Capítulo 5", "Quando o Roadie pede sua ajuda", "E9CE", f"""
<p class="lead">Às vezes o Roadie precisa que você decida. A pergunta aparece em <b>Instalações</b> e também num aviso embaixo da janela. As respostas mais comuns:</p>
<div class="qa">
  <div class="q"><h3>{ico("EA18")} “O arquivo tinha executável(is) ou script(s)…”</h3>
    <p>O download veio com um programa junto (.exe, por exemplo). O Roadie <b>nunca executa</b> nada que vem de download: ele separa o programa e pergunta se pode instalar só as músicas.</p>
    <p class="ans">Responda: {btn("Instalar só as músicas")} ou {btn("Cancelar")}</p></div>
  <div class="q"><h3>{ico("E8C8")} “… já está na biblioteca, com conteúdo idêntico”</h3>
    <p>Você já tem exatamente essa música.</p>
    <p class="ans">Responda: {btn("Ignorar (recomendado)")} ou {btn("Instalar mesmo assim")}</p></div>
  <div class="q"><h3>{ico("E8C8")} Uma versão parecida já existe</h3>
    <p>Mesma música, mas com outro chart ou outro áudio.</p>
    <p class="ans">Responda: {btn("Instalar e manter as duas")}, {btn("Substituir a existente (vai para a Lixeira)")} ou {btn("Não instalar")}</p></div>
  <div class="q"><h3>{ico("E8AB")} “Este é um pacote de Xbox 360 (CON). Como instalar?”</h3>
    <p>Só aparece se você escolheu <b>Perguntar a cada download</b> nas configurações.</p>
    <p class="ans">Responda: {btn("Converter para o formato de PC (recomendado)")} ou {btn("Manter como CON")}</p></div>
</div>
<h2 class="sec">{ico("E783")} Quando dá erro</h2>
<table class="errs">
  <tr><th>A mensagem fala de…</th><th>O que fazer</th></tr>
  <tr><td>Download falhou / problema de rede</td><td>Clique em <b>Tentar de novo</b>.</td></tr>
  <tr><td>Arquivo corrompido ou incompleto</td><td>Baixe a música de novo na Loja.</td></tr>
  <tr><td>Áudio criptografado</td><td>Essa versão não funciona no YARG nem no Roadie. Procure outra versão da música.</td></tr>
  <tr><td>Arquivo com senha</td><td>O Roadie não abre arquivos protegidos por senha.</td></tr>
  <tr><td>Formato não reconhecido</td><td>O arquivo não é uma música que o YARG usa (veja os formatos no capítulo 7).</td></tr>
</table>
{box("tip", "Na dúvida, escolha a opção recomendada", "As respostas marcadas como <b>(recomendado)</b> são as mais seguras. E se mudar de ideia depois, é só remover a música na <b>Biblioteca</b> e baixar de novo.")}
""", "c3"))

pages.append(page(10, "Capítulo 6", "Biblioteca", "E8F1", f"""
<p class="lead">Aqui ficam todas as suas músicas. Clique numa delas para ver os detalhes ao lado.</p>
{shot("biblioteca-final", [(1, 400, 148), (2, 760, 148), (3, 236, 329), (4, 1110, 418), (5, 1030, 12), (6, 1140, 12)], crop=(0, 0, 1320, 780), out="biblioteca", boxes=[(944, 56, 1116, 94), (1120, 56, 1284, 94)])}
{legend([
    (1, "<b>Busca:</b> digite parte do nome da música, do artista, do álbum ou do charter. Não precisa de acento."),
    (2, "<b>Filtros:</b> por origem (RhythmVerse, Amigos, Importadas…), por formato e por estado."),
    (3, "<b>Lista:</b> clique com o <b>botão direito</b> numa música para abrir a pasta, abrir a página de origem, compartilhar com a sala ou remover."),
    (4, "<b>Detalhes:</b> capa, álbum, charter, ano e de onde a música veio. Role este painel para ver os botões <b>Abrir pasta</b>, <b>Compartilhar com a sala</b> e <b>Remover</b>."),
    (5, "<b>Ler rejeitadas do YARG:</b> marca as músicas que o jogo não conseguiu abrir."),
    (6, "<b>Verificar biblioteca:</b> procura de novo músicas novas, apagadas ou alteradas nas pastas."),
])}
<table class="states">
  <tr><td><span class="pill ok">OK</span></td><td>Tudo certo.</td><td><span class="pill warn">Duplicata provável</span></td><td>Parece que você tem essa música duas vezes.</td></tr>
  <tr><td><span class="pill err">Rejeitada pelo YARG</span></td><td>O jogo não abriu. Remova ou baixe de novo.</td><td><span class="pill err">Com problema</span></td><td>Falta algum arquivo da música.</td></tr>
</table>
{box("ok", "Removeu sem querer?", "Músicas removidas vão para a <b>Lixeira do Windows</b>. Dá para restaurar de lá.")}
""", "c1"))

pages.append(page(11, "Capítulo 7", "Músicas que você já tem", "E8E5", f"""
<p class="lead">Já tem músicas baixadas no computador? Traga para o Roadie de um destes jeitos:</p>
<div class="ways">
  <div class="way"><div class="wico">{ico("E7C9")}</div><h3>Arrastar e soltar</h3><p>Arraste os arquivos ou pastas para dentro da janela do Roadie. Funciona em qualquer tela.</p>
    <div class="dnd"><div class="dnd-win"><div class="dnd-bar"></div><div class="dnd-drop">Solte aqui</div></div><div class="dnd-file">{ico("E8A5")}<span>musica.zip</span></div></div></div>
  <div class="way"><div class="wico">{ico("E896")}</div><h3>Importar</h3><p>Em <b>Instalações</b>, clique em <b>Importar arquivos…</b> ou <b>Importar pasta…</b> e escolha o que quer trazer.</p>
    <p class="muted">Você pode escolher vários arquivos de uma vez.</p></div>
  <div class="way"><div class="wico">{ico("E8B7")}</div><h3>Pasta monitorada</h3><p>Em <b>Configurações → Loja</b>, marque <b>Monitorar uma pasta…</b> e escolha, por exemplo, a pasta <b>Downloads</b>.</p>
    <p class="muted">Quando chegar uma música nova lá, o Roadie pergunta se pode importar. Ele nunca importa sem perguntar.</p></div>
</div>
<h2 class="sec">{ico("E8AB")} O caminho de cada música</h2>
<div class="flow">
  <div class="fnode">{ico("E8A5")}<b>Arquivo</b><span>da Loja, de um amigo ou seu</span></div>
  <div class="farrow">{ico("E72A")}</div>
  <div class="fnode">{ico("E896")}<b>Instalações</b><span>confere e converte, se for CON</span></div>
  <div class="farrow">{ico("E72A")}</div>
  <div class="fnode">{ico("E8F1")}<b>Biblioteca</b><span>guardada na pasta certa</span></div>
  <div class="farrow">{ico("E72A")}</div>
  <div class="fnode">{ico("E768")}<b>YARG</b><span>pronta para jogar</span></div>
</div>
<div class="two">
  <div class="card">
    <h2>{ico("E8F4")} O que o Roadie entende</h2>
    <div class="chips"><span>CON / LIVE (Xbox 360)</span><span>ex-CON</span><span>Pastas de PC (song.ini)</span><span>.sng</span><span>.zip</span><span>.rar</span><span>.7z</span></div>
    <p class="muted">Arquivos de PS3, Wii e pacotes com senha não são aceitos.</p>
  </div>
  <div class="card">
    <h2>{ico("E8B7")} Onde as músicas ficam</h2>
    <div class="tree">
      <div>{ico("E8B7")} <b>Sua pasta da biblioteca</b></div>
      <div class="t1">{ico("E8B7")} RhythmVerse <span class="muted">— baixadas e convertidas</span></div>
      <div class="t1">{ico("E8B7")} RhythmVerse (CON) <span class="muted">— mantidas como CON</span></div>
      <div class="t1">{ico("E8B7")} Amigos <span class="muted">— recebidas na Sala</span></div>
      <div class="t1">{ico("E8B7")} Importadas <span class="muted">— que você trouxe</span></div>
    </div>
  </div>
</div>
{box("tip", "Tem uma coleção grande e não quer mexer nela?", "Em <b>Configurações → Biblioteca</b>, use <b>Adicionar pasta externa…</b>. O Roadie mostra essas músicas na Biblioteca, mas <b>só lê</b>: não move, não renomeia e não apaga nada.")}
""", "c2"))

room_none = shot("sala-sem", [(1, 418, 258), (2, 764, 232), (3, 897, 280)], crop=(250, 130, 1080, 320), out="sala-sem-crop", cls="crop")
room_invite = shot("sala-criada", [(1, 560, 232), (2, 492, 311)], crop=(262, 150, 590, 334), out="sala-convite", cls="crop narrow")
pages.append(page(12, "Capítulo 8", "Sala com amigos: entrar na sala", "E716", f"""
<p class="lead">Na Sala, você e seus amigos comparam as bibliotecas e trocam músicas <b>direto de um computador para o outro</b>, sem servidor no meio.</p>
<div class="vpn">
  <div class="pc">{ico("E7F4")}<b>Você</b></div>
  <div class="link"><span>{ico("E72E")} VPN (ex.: Radmin VPN)</span></div>
  <div class="pc">{ico("E7F4")}<b>Amigo</b></div>
  <div class="vpn-txt"><h3>Antes de tudo: a VPN</h3><p>Todos instalam a mesma VPN. Um de vocês cria uma rede com nome e senha, e os outros entram nessa rede. Deixe a VPN <b>ligada</b> sempre que for usar a Sala.</p></div>
</div>
<div class="two">
  <div>
    <h2 class="sec">{ico("E710")} Quem convida</h2>
    {steps(["Vá em <b>Sala</b> e clique em <b>Criar sala</b> <span class='co inline'>1</span>.", "No quadro <b>Convite</b>, clique em <b>Copiar</b>.", "Mande o código para os amigos (WhatsApp, Discord…). Ele começa com <b>ROADIE-</b>."])}
  </div>
  <div>
    <h2 class="sec">{ico("E8FA")} Quem foi convidado</h2>
    {steps(["Vá em <b>Sala</b>.", "Cole o código no campo de <b>Entrar com convite</b> <span class='co inline'>2</span>.", "Clique em <b>Entrar</b> <span class='co inline'>3</span>. Pronto, você está na sala."])}
  </div>
</div>
<div class="pair">{room_none}{room_invite}</div>
<p class="cap">À esquerda, a Sala antes de criar ou entrar. À direita, o quadro de convite: <span class="co inline">1</span> o código e <span class="co inline">2</span> o botão <b>Copiar</b>.</p>
{box("warn", "O Windows perguntou sobre o firewall?", "Na primeira vez, o Windows pode perguntar se o Roadie pode usar a rede. Clique em <b>Permitir acesso</b>, senão os amigos não conseguem se conectar a você.")}
""", "c4"))

pages.append(page(13, "Capítulo 8", "Sala com amigos: o que compartilhar", "E716", f"""
<p class="lead">Com os amigos na sala, clique em <b>Atualizar</b>. O Roadie compara as bibliotecas e separa as músicas em abas.</p>
{shot("sala-amigos", [(1, 1130, 12), (2, 480, 425), (3, 574, 209), (4, 1235, 236), (5, 1000, 326), (6, 1045, 800)], boxes=[(1077, 56, 1183, 94), (1070, 260, 1283, 298), (930, 260, 1068, 298), (1076, 783, 1151, 818)])}
{legend([
    (1, "<b>Atualizar:</b> compara de novo a sua biblioteca com a dos amigos online."),
    (2, "<b>Participantes:</b> quem está na sala, se está online e quantas músicas tem disponíveis."),
    (3, "<b>Só você tem:</b> músicas que nenhum amigo online tem. Aqui você decide o que liberar."),
    (4, "<b>Compartilhar:</b> marque as músicas (ou use <b>Selecionar todas</b>) e clique aqui para liberar."),
    (5, "<b>Não compartilhar:</b> marca as músicas como “não liberar”. Você pode mudar de ideia depois."),
    (6, "O Roadie também <b>avisa</b> quando você tem músicas novas que os amigos não têm. Clique em <b>Revisar</b> para escolher."),
])}
{box("ok", "Nada sai do seu computador sem você deixar", "Os amigos só conseguem baixar as músicas que você liberou. Mesmo marcando <b>Não perguntar ao entrar na sala</b>, músicas novas <b>não</b> são liberadas sozinhas. Para parar de compartilhar uma música, use o botão direito nela na <b>Biblioteca</b>.")}
""", "c4"))

room_missing = shot("sala-faltam-sel", [(1, 785, 184), (2, 583, 252), (3, 583, 302), (4, 1124, 252)], crop=(580, 120, 1300, 420), out="sala-faltam", cls="crop", boxes=[(708, 191, 850, 227)])
room_transfers = shot("sala-transferencias", [(1, 990, 209)], crop=(580, 120, 1300, 420), out="sala-transf", cls="crop")
pages.append(page(14, "Capítulo 8", "Sala com amigos: baixar o que falta", "E716", f"""
<p class="lead">A aba <b>Faltam para você</b> mostra as músicas que os amigos liberaram e que você ainda não tem.</p>
{room_missing}
{legend([
    (1, "<b>Faltam para você:</b> o número entre parênteses diz quantas músicas estão disponíveis."),
    (2, "<b>Selecionar todas</b> marca tudo de uma vez. <b>Limpar</b> desmarca."),
    (3, "Ou marque só as músicas que quiser. Embaixo do nome aparece de quem é e quem fez o chart."),
    (4, "<b>Baixar … do amigo:</b> começa a transferência das músicas marcadas."),
])}
{room_transfers}
<p class="cap"><span class="co inline">1</span> Na aba <b>Transferências</b>, cada música mostra o progresso e termina como <b>Instalada na pasta Amigos</b>.</p>
<div class="two">
  {box("ok", "Chegou com segurança", "O que vem de um amigo passa pelas mesmas verificações de um download da Loja antes de entrar na sua Biblioteca, na pasta <b>Amigos</b>.")}
  {box("tip", "Prefere baixar do site original?", "Se aparecer o botão <b>RhythmVerse</b> ao lado da música, ele abre a página dela na Loja. Assim o download conta para o autor do chart.")}
</div>
""", "c4"))

cfg1 = shot("config-1", [], crop=(240, 120, 1040, 680), out="config-1", cls="crop")
cfg2 = shot("config-2", [], crop=(240, 180, 1040, 800), out="config-2", cls="crop")
pages.append(page(15, "Capítulo 9", "Configurações", "E713", f"""
<p class="lead">Quase tudo já vem certo. As mudanças são salvas na hora, sem botão de salvar. O que vale a pena conhecer:</p>
<div class="pair cfg">{cfg1}{cfg2}</div>
<table class="cfgt">
  <tr><th>Seção</th><th>Opção</th><th>Para que serve</th></tr>
  <tr><td rowspan="2"><b>Geral</b></td><td>Tema</td><td>Escuro, Claro ou Igual ao Windows.</td></tr>
  <tr><td>Minimizar o Roadie ao abrir o jogo</td><td>Tira o Roadie da frente quando você clica em JOGAR.</td></tr>
  <tr><td><b>Jogo (YARG)</b></td><td>Executável</td><td>Onde está o YARG.exe. Use <b>Detectar</b> se você reinstalou o jogo.</td></tr>
  <tr><td rowspan="2"><b>Loja</b></td><td>Limpar dados de navegação</td><td>Apaga login e cookies da Loja.</td></tr>
  <tr><td>Monitorar uma pasta</td><td>Oferece importar músicas novas de uma pasta, como Downloads.</td></tr>
  <tr><td rowspan="2"><b>Conversão de CON</b></td><td>Ao baixar um CON</td><td>Converter (recomendado), manter como CON ou perguntar.</td></tr>
  <tr><td>Áudio e Qualidade</td><td>Faixas por instrumento (recomendado) ou uma mistura só, que ocupa menos espaço.</td></tr>
  <tr><td rowspan="2"><b>Biblioteca</b></td><td>Pasta da biblioteca</td><td>Onde as músicas ficam. Use <b>Mudar…</b> para trocar de disco.</td></tr>
  <tr><td>Arquivos originais</td><td>Guardar o arquivo baixado por 30 dias, sempre, ou apagar depois de instalar.</td></tr>
  <tr><td><b>Sala e rede</b></td><td>Apelido e Rede usada pela sala</td><td>Seu nome na sala e qual rede usar. Escolha a rede da sua VPN.</td></tr>
</table>
{box("tip", "Na dúvida, deixe como está", "O que já vem marcado é o recomendado. Você só precisa mexer aqui se mudar o YARG de lugar, trocar de disco ou for usar a Sala com amigos.")}
""", "c2"))

faq = [
    ("E8F1", "A música não aparece no YARG.",
     "Veja se a tela <b>Início</b> mostra um aviso amarelo; se mostrar, clique em <b>Adicionar ao YARG</b>. Depois feche e abra o YARG de novo: ele procura músicas novas ao abrir. Se ainda faltar, mande o YARG procurar as músicas de novo nas configurações dele."),
    ("E783", "O YARG não quis abrir uma música.",
     "Na <b>Biblioteca</b>, clique em <b>Ler rejeitadas do YARG</b>. As músicas com problema ficam marcadas como <b>Rejeitada pelo YARG</b>. Remova ou baixe de novo."),
    ("E719", "A Loja não abre ou fica em branco.",
     "A Loja usa o Microsoft Edge WebView2, que já vem no Windows 10 e 11. Se aparecer um aviso, clique em <b>Baixar o WebView2</b>, instale e depois clique em <b>Tentar de novo</b>."),
    ("E896", "O download deu erro.",
     "Em <b>Instalações</b>, clique em <b>Tentar de novo</b>. Se continuar, abra a música na Loja e baixe outra vez."),
    ("E72E", "Apareceu “áudio criptografado”.",
     "Algumas músicas de Xbox 360 têm o áudio protegido. Nem o YARG nem o Roadie conseguem usar. Procure outra versão da música."),
    ("E716", "Meu amigo não aparece na Sala.",
     "Confira: a VPN está ligada nos dois computadores? O Roadie está aberto nos dois? Em <b>Configurações → Sala e rede</b>, a rede escolhida é a da VPN? Se o endereço da VPN mudou, crie um convite novo com <b>Gerar convite</b>."),
    ("E8B7", "Onde ficam as minhas músicas?",
     "Na tela <b>Início</b>, clique em <b>Abrir pasta da biblioteca</b>."),
    ("E74D", "Apaguei uma música sem querer.",
     "Ela está na <b>Lixeira do Windows</b>. Restaure de lá e clique em <b>Verificar biblioteca</b>."),
    ("E897", "Nada disso resolveu.",
     "Em <b>Configurações → Avançado</b>, clique em <b>Abrir logs</b> e mande o arquivo mais recente para quem te passou o Roadie."),
]
faq_html = "".join(f'<div class="faq">{ico(i)}<div><h3>{q}</h3><p>{a}</p></div></div>' for i, q, a in faq)
pages.append(page(16, "Capítulo 10", "Problemas comuns", "E897", f"""
<p class="lead">Algo não saiu como esperado? Veja se a resposta está aqui.</p>
<div class="faqs">{faq_html}</div>
""", "c3"))

cheat = [
    ("E768", "Jogar", "Início → <b>JOGAR</b>"),
    ("E719", "Baixar uma música", "Loja → clique em <b>Download</b> no site"),
    ("E896", "Ver o que está chegando", "Menu → <b>Instalações</b>"),
    ("E9CE", "Responder uma pergunta", "Instalações → botões da caixa amarela"),
    ("E721", "Achar uma música", "Biblioteca → campo de busca"),
    ("E8E5", "Trazer músicas que já tenho", "Arraste para a janela do Roadie"),
    ("E8C8", "Convidar amigos", "Sala → <b>Criar sala</b> → <b>Copiar</b>"),
    ("E896", "Baixar do amigo", "Sala → <b>Atualizar</b> → <b>Faltam para você</b>"),
    ("E8B7", "Abrir a pasta das músicas", "Início → <b>Abrir pasta da biblioteca</b>"),
    ("E713", "Mudar alguma coisa", "Menu → <b>Configurações</b>"),
]
cheat_html = "".join(f'<div class="cs">{ico(i)}<div><b>{t}</b><span>{d}</span></div></div>' for i, t, d in cheat)
pages.append(f"""
<section class="page back">
  <header class="chap c1"><div class="chip">{ico("E8A5")}</div><div><div class="kicker">Para deixar perto do computador</div><h1>Cola rápida</h1></div></header>
  <div class="cheat">{cheat_html}</div>
  <div class="respect">
    <h2>{ico("EB51")} Respeite quem faz as músicas</h2>
    <p>Cada chart do RhythmVerse é feito por alguém da comunidade, de graça. O Roadie mantém os créditos de cada música: se curtir,
    visite a página do autor e agradeça. Use o Roadie só com músicas customizadas e dentro das regras do RhythmVerse.</p>
  </div>
  <div class="legal">O Roadie não é afiliado ao YARG/YARC, ao RhythmVerse, à Microsoft nem aos autores do C3 CON Tools. Os nomes
  desses produtos aparecem aqui só para explicar o uso. As músicas, artistas e capas mostrados nas imagens do Roadie são fictícios,
  criados para este manual.</div>
  <div class="back-brand">{ico("E8D6")} ROADIE <span>· Manual de utilização · versão 0.1</span></div>
  <footer><span>{ico("E8D6")} Manual do Roadie</span><span class="pg">17</span></footer>
</section>""")

CSS = (Path(__file__).parent / "manual.css").read_text(encoding="utf-8")
html = f"""<!DOCTYPE html>
<html lang="pt-BR"><head><meta charset="utf-8"><title>Manual do Roadie</title><style>{CSS}</style></head>
<body>{"".join(pages)}</body></html>"""
(OUT / "index.html").write_text(html, encoding="utf-8")
print("ok", OUT / "index.html", len(pages), "páginas")
