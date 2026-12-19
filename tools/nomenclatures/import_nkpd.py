#!/usr/bin/env python3
"""Imports the official НКПД-2011 list of occupations (МТСП, Приложение 4 към Заповед № РД01-931/27.12.2010 г.,
updated version in force from 01.01.2026) into the dataset AccAI ships.

Usage: pdftotext -layout list-of-occupations-01-01-2026.pdf list.txt
       python3 -I import_nkpd.py <original.pdf> <list.txt> <output.json> <import-date YYYY-MM-DD>

Every non-empty line after the header must be a code line; otherwise the import fails. Codes are kept as text.
"""
import hashlib, json, re, sys

SOURCE_URL = "https://www.mlsp.government.bg/uploads/71/ppt/list-of-occupations-01-01-2026.pdf"
LEVELS = {1: 'Клас', 2: 'Подклас', 3: 'Група', 4: 'Единична група', 8: 'Длъжност'}

def main(pdf, txt, dst, imported):
    raw = open(pdf, 'rb').read()
    lines = open(txt, encoding='utf-8').read().replace('\f', '').splitlines()
    header = lines[0]
    if 'от 01.01.2026' not in header or 'НКПД-2011' not in header: raise SystemExit('unexpected header: ' + header)
    items, seen = [], set()
    started = False
    for ln in lines:
        if not started:
            started = ln.strip().startswith('Код') and 'Наименование' in ln
            continue
        if not ln.strip(): continue
        m = re.match(r'^(\d{4}) (\d{4}) (\S.*)$', ln) or re.match(r'^(\d{1,4})()\s{2,}(\S.*)$', ln)
        if not m: raise SystemExit('unparsed line: ' + ln)
        code = m.group(1) + m.group(2)
        name = ' '.join(m.group(3).split())
        if code in seen: raise SystemExit('duplicate code ' + code)
        seen.add(code)
        items.append(dict(code=code, name=name, level=LEVELS[len(code)]))
    codes = {i['code'] for i in items}
    missing = []
    for i in items:
        c = i['code']
        if len(c) == 1: parent = None
        elif len(c) == 8: parent = c[:4]
        else:
            parent = next((c[:n] for n in range(len(c) - 1, 0, -1) if c[:n] in codes), None)
            if parent != c[:len(c) - 1]: missing.append(c[:len(c) - 1])
        if parent is not None and parent not in codes: raise SystemExit('no parent for ' + c)
        i['parent'] = parent
    out = dict(manifest=dict(
        kind='NKPD', classification='НКПД-2011', version='НКПД-2011, списък на длъжностите в сила от 01.01.2026 г.',
        title=' '.join(header.split()), validFrom='2026-01-01', validTo=None, sourceUrl=SOURCE_URL,
        originalFileName='list-of-occupations-01-01-2026.pdf', originalSha256=hashlib.sha256(raw).hexdigest(),
        importedAt=imported, importer='tools/nomenclatures/import_nkpd.py',
        notes=('Липсващи в официалния списък междинни нива (родителят е най-близкото налично по-горно ниво): ' + ', '.join(sorted(set(missing)))) if missing else ''),
        items=items)
    json.dump(out, open(dst, 'w', encoding='utf-8'), ensure_ascii=False, indent=0)
    from collections import Counter
    print(Counter(i['level'] for i in items), 'missing intermediate:', sorted(set(missing)))

if __name__ == '__main__':
    main(*sys.argv[1:5])
