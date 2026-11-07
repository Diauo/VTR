#!/usr/bin/env python3
"""Rasterize production scene commands on Linux. These are previews, not Windows GDI screenshots."""
import json
import sys
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

root = Path(sys.argv[1] if len(sys.argv) > 1 else 'docs/batch6-renders')
font_path = '/usr/share/fonts/truetype/wqy/wqy-zenhei.ttc'
fonts = {}
for path in sorted(root.glob('*.json')):
    data = json.loads(path.read_text())
    scale = data['scale'] * 2
    image = Image.new('RGB', (data['width'] * 2, data['height'] * 2))
    draw = ImageDraw.Draw(image)
    for op in data['commands']:
        kind = op['kind']
        if kind == 'background':
            draw.rectangle((0, 0, image.width, image.height), fill=op['fill'])
            continue
        if kind in ('rect', 'ellipse', 'text'):
            x, y, w, h = [v * scale for v in op['rect']]
        if kind in ('rect', 'ellipse'):
            getattr(draw, 'rectangle' if kind == 'rect' else 'ellipse')(
                (x, y, x + w, y + h), fill=op['fill'], outline=op['stroke'], width=max(1, round(scale)))
        elif kind in ('line', 'polygon'):
            points = [(op['points'][i] * scale, op['points'][i+1] * scale) for i in range(0, len(op['points']), 2)]
            if kind == 'polygon':
                points.append(points[0])
            draw.line(points, fill=op['stroke'], width=max(1, round(scale)))
        elif kind == 'text':
            size = max(1, round(op['size'] * scale))
            font = fonts.setdefault(size, ImageFont.truetype(font_path, size))
            text = op['text']
            if draw.textlength(text, font=font) > w:
                while text and draw.textlength(text + '…', font=font) > w:
                    text = text[:-1]
                text += '…'
            box = draw.textbbox((0, 0), text, font=font)
            draw.text((x, y + (h - box[3] + box[1]) / 2 - box[1]), text, fill=op['fill'], font=font)
    image.resize((data['width'], data['height']), Image.Resampling.LANCZOS).save(path.with_suffix('.png'))
print('PREVIEW_OK', len(list(root.glob('*.png'))), 'PNGs; native Windows GDI verification pending')
