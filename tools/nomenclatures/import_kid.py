#!/usr/bin/env python3
"""Imports the official КИД-2025 (Заповед № РД-05-950 от 29.11.2024 г. на председателя на НСИ, ДВ, бр. 106 от
17.12.2024 г., неофициален раздел, стр. 54) into the dataset AccAI ships.

Usage: python3 -I import_kid.py <original.html> <output.json> <import-date YYYY-MM-DD>

The original is the Държавен вестник page https://dv.parliament.bg/DVWeb/showMaterialDV.jsp?idMat=231271. Every table
row after the header must be a code row (section letter, NN, NN.N or NN.NN with a name); otherwise the import fails.
"""
import hashlib, html, json, re, sys
from html.parser import HTMLParser

SOURCE_URL = "https://dv.parliament.bg/DVWeb/showMaterialDV.jsp?idMat=231271"
CYRILLIC = dict(zip('АВСЕНКМОРТХ', 'ABCEHKMOPTX'))
LEVELS = [(r'[A-V]', 'Сектор'), (r'\d\d', 'Раздел'), (r'\d\d\.\d', 'Група'), (r'\d\d\.\d\d', 'Клас')]

class Rows(HTMLParser):
    def __init__(self):
        super().__init__(); self.rows = []; self.row = None; self.cell = None
    def handle_starttag(self, tag, attrs):
        if tag == 'tr': self.row = []
        elif tag in ('td', 'th') and self.row is not None: self.cell = []
        elif tag == 'br' and self.cell is not None: self.cell.append(' ')
    def handle_endtag(self, tag):
        if tag in ('td', 'th') and self.cell is not None:
            self.row.append(' '.join(''.join(self.cell).replace('\xa0', ' ').split())); self.cell = None
        elif tag == 'tr' and self.row is not None:
            if any(self.row): self.rows.append(self.row)
            self.row = None
    def handle_data(self, d):
        if self.cell is not None: self.cell.append(d)

def level_of(code):
    for rx, name in LEVELS:
        if re.fullmatch(rx, code): return name
    return None

def main(src, dst, imported):
    raw = open(src, 'rb').read()
    text = raw.decode('utf-8')
    plain = ' '.join(html.unescape(re.sub(r'<[^>]+>', ' ', text)).split())
    for must in ('Заповед № РД-05-950 от 29 ноември 2024 г.', 'брой: 106, от дата 17.12.2024 г.', '„КИД – 2025“',
                 'влиза в сила от 1 януари 2025 г.'):
        if must not in plain: raise SystemExit('unexpected source, missing: ' + must)
    p = Rows(); p.feed(text)
    items, seen, started, fixes = [], set(), False, []
    section = division = None
    for r in p.rows:
        cells = [c for c in r if c]
        if not started:
            started = len(cells) >= 2 and cells[0].startswith('Код') and 'Наименование' in cells[1]
            continue
        if len(cells) != 2: raise SystemExit('unparsed row: %r' % r)
        code, name = cells
        if re.fullmatch(r'[АВСЕНКМОРТХ]', code):
            # The Gazette text types a few section letters in Cyrillic. Sections are Latin letters (NACE.BG-2025);
            # the correction is listed in the manifest notes, never applied silently.
            latin = CYRILLIC[code]; fixes.append(f'{code} (кирилица) → {latin} (латиница) за „{name}“'); code = latin
        level = level_of(code)
        if level is None: raise SystemExit('bad code: %r' % r)
        if code in seen: raise SystemExit('duplicate code ' + code)
        seen.add(code)
        if level == 'Сектор': parent, section = None, code
        elif level == 'Раздел': parent, division = section, code
        else: parent = code[:len(code) - 1] if level == 'Клас' else code[:2]
        if level != 'Сектор' and parent not in seen: raise SystemExit('no parent for ' + code)
        if level == 'Група' and parent != division: raise SystemExit('group outside its division: ' + code)
        items.append(dict(code=code, name=name, level=level, parent=parent))
    if not started: raise SystemExit('header row not found')
    out = dict(manifest=dict(
        kind='KID', classification='КИД-2025', version='КИД-2025 (NACE.BG-2025), Заповед № РД-05-950/29.11.2024 г. на НСИ',
        title='Класификация на икономическите дейности КИД-2025 – ДВ, бр. 106 от 17.12.2024 г.',
        law='Заповед № РД-05-950 от 29.11.2024 г. на председателя на НСИ', gazette='ДВ, бр. 106 от 17.12.2024 г., неофициален раздел, стр. 54',
        validFrom='2025-01-01', validTo=None, sourceUrl=SOURCE_URL,
        originalFileName='kid-2025-dv106-2024-idMat231271.html', originalSha256=hashlib.sha256(raw).hexdigest(),
        importedAt=imported, importer='tools/nomenclatures/import_kid.py',
        notes=('Поправени букви на сектори, набрани на кирилица в ДВ: ' + '; '.join(fixes)) if fixes else ''),
        items=items)
    json.dump(out, open(dst, 'w', encoding='utf-8'), ensure_ascii=False, indent=0)
    from collections import Counter
    print(Counter(i['level'] for i in items))

if __name__ == '__main__':
    main(*sys.argv[1:4])
