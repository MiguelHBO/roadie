"""Desenha o ícone do Roadie (duas notas musicais sobre um quadrado azul arredondado).

Uso: python -I make_icon.py <saida.ico> [previa.png]
Precisa de Pillow. O desenho é feito com formas simples, sem fontes de terceiros.
"""
import sys

from PIL import Image, ImageDraw

S = 1024  # desenha grande e reduz, para as bordas ficarem suaves


def draw():
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))

    # Fundo: gradiente diagonal azul-claro -> azul, recortado num quadrado arredondado.
    grad = Image.new("RGBA", (S, S))
    top, bottom = (56, 189, 248), (37, 99, 235)
    px = grad.load()
    for y in range(S):
        for x in range(S):
            t = (x + y) / (2 * S - 2)
            px[x, y] = tuple(round(a + (b - a) * t) for a, b in zip(top, bottom)) + (255,)
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).rounded_rectangle((40, 40, S - 40, S - 40), radius=220, fill=255)
    img.paste(grad, (0, 0), mask)

    # Notas: duas cabeças inclinadas, duas hastes e uma barra grossa ligando as hastes.
    d = ImageDraw.Draw(img)
    white = (255, 255, 255, 255)
    for cx, cy in ((345, 730), (690, 650)):
        head = Image.new("RGBA", (300, 300), (0, 0, 0, 0))
        ImageDraw.Draw(head).ellipse((20, 70, 280, 230), fill=white)
        head = head.rotate(24, resample=Image.BICUBIC)
        img.alpha_composite(head, (cx - 150, cy - 150))
    stem = 52
    d.rectangle((452 - stem, 300, 452, 715), fill=white)
    d.rectangle((797 - stem, 220, 797, 635), fill=white)
    d.polygon([(400, 300), (797, 220), (797, 340), (400, 420)], fill=white)
    return img


def main():
    out = sys.argv[1]
    big = draw()
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    big.resize((256, 256), Image.LANCZOS).save(out, format="ICO", sizes=[(s, s) for s in sizes])
    if len(sys.argv) > 2:
        big.resize((256, 256), Image.LANCZOS).save(sys.argv[2])


if __name__ == "__main__":
    main()
