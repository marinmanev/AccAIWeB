#!/usr/bin/env python3
"""Imports Appendices 1, 1A (minimum insurable income) and 2, 2A (ТЗПБ rates) of the 2026 State Social Security
Budget Act from the original State Gazette page into the dataset AccAI ships.

Usage: python3 -I import_zbdoo.py <original.html> <output.json> <import-date YYYY-MM-DD>

The script only reads the official HTML tables; it never fills in or guesses a value. Every row's КИД text must be
understood by the selector parser below, otherwise the import fails.
"""
import hashlib, json, re, sys
from html.parser import HTMLParser

SOURCE_URL = "https://dv.parliament.bg/DVWeb/showMaterialDV.jsp?idMat=244982"
ORIGINAL_NAME = "zbdoo-2026-dv68-idMat244982.html"

class Tables(HTMLParser):
    def __init__(self):
        super().__init__(); self.merged = False; self.tables = []; self.stack = []; self.cell = None; self.row = None
    def handle_starttag(self, tag, attrs):
        a = dict(attrs)
        if tag == 'table': self.stack.append([]); self.merged = False
        elif tag == 'tr' and self.stack: self.row = []
        elif tag in ('td', 'th') and self.row is not None:
            self.merged = self.merged or int(a.get('colspan') or 1) != 1 or int(a.get('rowspan') or 1) != 1
            self.cell = ''
        elif tag == 'br' and self.cell is not None: self.cell += ' '
    def handle_endtag(self, tag):
        if tag in ('td', 'th') and self.cell is not None and self.row is not None:
            self.row.append(' '.join(self.cell.split())); self.cell = None
        elif tag == 'tr' and self.row is not None and self.stack:
            self.stack[-1].append(self.row); self.row = None
        elif tag == 'table' and self.stack:
            t = self.stack.pop()
            if t and t[0] and t[0][0] in ('Пореден номер', 'Код по КИД-2025') and self.merged:
                raise SystemExit('merged cells are not expected in the appendix tables')
            self.tables.append(t)
    def handle_data(self, d):
        if self.cell is not None: self.cell += d

CODE = re.compile(r'^\d{1,2}(\.\d{1,2})?$')

def norm_code(c):
    c = c.strip()
    if not CODE.match(c): raise SystemExit(f'not a КИД code: {c!r}')
    # The Gazette text writes "1.48" for class group 01.48 (Отглеждане на други животни); КИД-2025 has no division "1".
    head, _, tail = c.partition('.')
    return head.zfill(2) + ('.' + tail if tail else '')

def split_and(text):
    return [p for p in re.split(r',\s*|\s+и\s+', text.strip()) if p]

HEALTH = 'HEALTH_STAFF'; HEAD = 'HOSPITAL_HEAD'; FOOTBALL = 'PRO_FOOTBALLER'
RAIL = 'RAILWAY'; CCU = 'CENTRAL_COOP_UNION'; ELEC = 'ELECTRICITY_BROKER'; GAS = 'GAS_BROKER'

def selectors(row_no, kid, name):
    """Turns the КИД column of one row into include/exclude prefixes and the personnel or activity qualifiers
    stated in the row's name. Qualifiers are never inferred from anything but the official row text."""
    if kid == '':
        if name != 'Централен кооперативен съюз': raise SystemExit(f'row {row_no}: empty КИД')
        return [dict(include='', exclude=[], requires=CCU, forbids=[])]
    out = []
    for part in [p.strip() for p in kid.split(';') if p.strip()]:
        requires, forbids = None, []
        m = re.match(r'^(.*?)\s*\((само за|без) железопътен(?:ия)? транспорт\)$', part)
        if m:
            part = m.group(1)
            if m.group(2) == 'само за': requires = RAIL
            else: forbids = [RAIL]
        inc, _, exc = part.partition(' без ')
        excludes = [norm_code(c) for c in split_and(exc)] if exc else []
        for c in split_and(inc):
            out.append(dict(include=norm_code(c), exclude=list(excludes), requires=requires, forbids=list(forbids)))
    low = name.lower()
    for s in out:
        if s['include'].startswith('86'):
            if '/само за началник' in low: s['requires'] = HEAD
            elif '/само за медицинска сестра' in low: s['requires'] = HEALTH
            elif '/без началник' in low: s['forbids'] += [HEAD, HEALTH]
            elif '/без медицинска сестра' in low: s['forbids'] += [HEALTH]
        if s['include'] == '93.12' and 'само за професионален спортист' in low: s['requires'] = FOOTBALL
        if s['include'] == '35.4':
            if row_no == 49 and 'електрическата енергия' in low: s['requires'] = ELEC
            elif row_no == 50 and 'природния газ' in low: s['requires'] = GAS
            else: raise SystemExit(f'row {row_no}: unexpected 35.4')
    if 'за 93.12 дейност на спортни клубове – без професионален спортист' in low:
        for s in out:
            if s['include'] == '93': s['exclude'].append('93.12')
        out.append(dict(include='93.12', exclude=[], requires=None, forbids=[FOOTBALL]))
    return out

def amount(v):
    if v == '': return None
    if not re.match(r'^\d+[.,]\d{2}$', v): raise SystemExit(f'bad amount {v!r}')
    return v.replace(',', '.')

def rate(v):
    if not re.match(r'^\d[.,]\d$', v): raise SystemExit(f'bad rate {v!r}')
    return v.replace(',', '.')

def main(src, dst, imported):
    raw = open(src, 'rb').read()
    p = Tables(); p.feed(raw.decode('utf-8'))
    mod = [t for t in p.tables if t and t[0] and t[0][0] == 'Пореден номер']
    tz = [t for t in p.tables if t and t[0] and t[0][0] == 'Код по КИД-2025']
    if len(mod) != 2 or len(tz) != 2: raise SystemExit('expected 2 МОД and 2 ТЗПБ tables')
    groups = mod[0][0][4:13]
    tables = []
    periods = [('Приложение № 1', 'чл. 9, т. 1', '2026-01-01', '2026-07-31'), ('Приложение № 1А', 'чл. 9, т. 2', '2026-08-01', '2026-12-31')]
    for t, (app, art, vf, vt) in zip(mod, periods):
        if t[0][4:13] != groups or t[1][4:13] != [str(i) for i in range(1, 10)]: raise SystemExit('unexpected header')
        rows = []
        for r in t[2:]:
            if len(r) != 13: raise SystemExit(f'row with {len(r)} cells')
            no = int(r[0])
            rows.append(dict(row=no, sections=r[1], kidText=r[2], name=r[3], selectors=selectors(no, r[2], r[3]),
                             amounts=[amount(v) for v in r[4:13]]))
        if [x['row'] for x in rows] != list(range(1, len(rows) + 1)): raise SystemExit('row numbers not consecutive')
        tables.append(dict(kind='MOD', appendix=app, article=art, validFrom=vf, validTo=vt, currency='EUR', groups=groups, rows=rows))
    periods = [('Приложение № 2', 'чл. 14, т. 1', '2026-01-01', '2026-07-31'), ('Приложение № 2А', 'чл. 14, т. 2', '2026-08-01', '2026-12-31')]
    for t, (app, art, vf, vt) in zip(tz, periods):
        rows = []
        for i, r in enumerate(t[2:], start=1):
            if len(r) != 3 or not re.match(r'^\d{2}$', r[0]): raise SystemExit(f'bad ТЗПБ row {r}')
            rows.append(dict(row=i, code=r[0], name=r[1], rate=rate(r[2])))
        if len({x['code'] for x in rows}) != len(rows): raise SystemExit('duplicate ТЗПБ code')
        tables.append(dict(kind='TZPB', appendix=app, article=art, validFrom=vf, validTo=vt, unit='%', rows=rows))
    out = dict(manifest=dict(
        kind='ZBDOO', version='ЗБДОО-2026 (ДВ, бр. 68 от 28.07.2026)',
        law='Закон за бюджета на държавното обществено осигуряване за 2026 г.', gazette='ДВ, бр. 68 от 28.07.2026 г.',
        validFrom='2026-01-01', validTo='2026-12-31', sourceUrl=SOURCE_URL, originalFileName=ORIGINAL_NAME,
        originalSha256=hashlib.sha256(raw).hexdigest(), importedAt=imported, importer='tools/nomenclatures/import_zbdoo.py'),
        tables=tables)
    json.dump(out, open(dst, 'w', encoding='utf-8'), ensure_ascii=False, indent=1)
    for t in tables: print(t['kind'], t['appendix'], len(t['rows']))

if __name__ == '__main__':
    main(*sys.argv[1:4])
