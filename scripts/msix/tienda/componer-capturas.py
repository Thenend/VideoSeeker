"""Pone encima de cada captura de la tienda una franja con su texto (el pie de la captura en textos.json).

Uso: python componer-capturas.py <carpeta de las capturas> <carpeta de salida> [idioma ...]
  - Entrada: la de la autoprueba «capturas», con una subcarpeta por idioma (out\\selftest\\data\\resultados\\capturas\\es)
    y en cada una NN-nombre.png de 1920 × 960.
  - Salida: <salida>\\<idioma>\\NN-nombre.png de 1920 × 1080 (out\\capturas-tienda, la que usa rellenar-ficha.py).
  - Sin idiomas, todos los que haya en la entrada.
La franja es del gris de fondo de la app y el texto, en Segoe UI Semibold, va en una línea; si no cabe, más pequeño y,
si aun así no cabe, en dos.
"""
import json
import os
import sys

from PIL import Image, ImageDraw, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__))
WIDTH, HEIGHT, BAND = 1920, 1080, 120
BACKGROUND = (0x16, 0x18, 0x1C)  # Bg de App.xaml
TEXT = (0xE6, 0xE8, 0xEB)  # Fg
FONT = r'C:\Windows\Fonts\seguisb.ttf'
MARGIN = 80


def fit_lines(draw, text):
    """El tamaño y las líneas con que cabe el texto: una línea de 46 a 38 px, si no dos de 38 a 32."""
    for size in (46, 44, 42, 40, 38):
        font = ImageFont.truetype(FONT, size)
        if draw.textlength(text, font=font) <= WIDTH - 2 * MARGIN:
            return font, [text]
    words = text.split()
    for size in (38, 36, 34, 32):
        font = ImageFont.truetype(FONT, size)
        # El corte que deja las dos líneas más parecidas.
        best = None
        for i in range(1, len(words)):
            a, b = ' '.join(words[:i]), ' '.join(words[i:])
            wide = max(draw.textlength(a, font=font), draw.textlength(b, font=font))
            if best is None or wide < best[0]:
                best = (wide, [a, b])
        if best and best[0] <= WIDTH - 2 * MARGIN:
            return font, best[1]
    raise SystemExit(f'No cabe ni en dos líneas: {text}')


def compose(src, dst, text):
    shot = Image.open(src).convert('RGB')
    if shot.size != (WIDTH, HEIGHT - BAND):
        raise SystemExit(f'{src} mide {shot.size[0]} × {shot.size[1]}, no {WIDTH} × {HEIGHT - BAND}')
    canvas = Image.new('RGB', (WIDTH, HEIGHT), BACKGROUND)
    canvas.paste(shot, (0, BAND))
    draw = ImageDraw.Draw(canvas)
    font, lines = fit_lines(draw, text)
    step = font.size * 1.25
    top = BAND / 2 - step * (len(lines) - 1) / 2
    for i, line in enumerate(lines):
        draw.text((WIDTH / 2, top + i * step), line, font=font, fill=TEXT, anchor='mm')
    canvas.save(dst, optimize=True)
    return font.size, len(lines)


def main(source, out, languages):
    texts = json.load(open(os.path.join(HERE, 'textos.json'), encoding='utf-8'))
    languages = languages or sorted(d for d in os.listdir(source) if os.path.isdir(os.path.join(source, d)))
    for language in languages:
        captions = texts[language]['Captions']
        pngs = sorted(f for f in os.listdir(os.path.join(source, language)) if f.lower().endswith('.png'))
        if len(pngs) != len(captions):
            raise SystemExit(f'{language}: {len(pngs)} capturas y {len(captions)} textos')
        target = os.path.join(out, language)
        os.makedirs(target, exist_ok=True)
        for old in os.listdir(target):
            if old.lower().endswith('.png'):
                os.remove(os.path.join(target, old))
        for png, caption in zip(pngs, captions):
            size, count = compose(os.path.join(source, language, png), os.path.join(target, png), caption)
            print(f'{language}/{png}: {size} px, {count} línea{"s" if count > 1 else ""}')


if __name__ == '__main__':
    if len(sys.argv) < 3:
        sys.exit(__doc__)
    main(sys.argv[1], sys.argv[2], sys.argv[3:])
