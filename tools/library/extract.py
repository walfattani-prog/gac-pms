"""
استخراج مكتبة الجدارات وقاموس معايير الأداء من عرض ورشة المدراء (مايو 2026).
الاستخدام: python3 -I extract.py <ملف العرض> <ملف JSON الناتج>
"""
import json, sys
from pptx import Presentation

def tables(slide):
    out = []
    for sh in slide.shapes:
        if sh.has_table:
            out.append([[c.text.strip().replace('\n', ' ') for c in r.cells] for r in sh.table.rows])
    return out

def clean(s):
    return ' '.join(s.split())

p = Presentation(sys.argv[1])
S = lambda n: p.slides[n - 1]
lib = {'competencies': [], 'standards': []}

# قائمة الجدارات: الشريحة 44 (الأساسية) و50 (القيادية) — الاسم والتعريف
defs = {}
for n, kind in ((44, 'core'), (50, 'leadership')):
    for t in tables(S(n)):
        for r in t:
            if len(r) == 3 and r[0] not in ('الجدارة', '') and 'الجدارات' not in r[0]:
                defs[clean(r[0])] = (kind, clean(r[1]))

# دليل كل جدارة: جدولان في كل شريحة، أحدهما الاسم والتعريف، والآخر العناصر بمستوياتها الأربعة
order = []
for n in list(range(45, 50)) + list(range(51, 55)):
    ts = tables(S(n))
    head = next(t for t in ts if t[0][0] == 'الجدارة')
    name = clean(head[0][1])
    grid = next(t for t in ts if t[0][0] == '' and len(t[0]) == 5)
    elems = [{'name': clean(r[0]), 'levels': [clean(x) for x in r[1:5]]} for r in grid[1:] if r[0].strip()]
    kind, definition = defs[name]
    lib['competencies'].append({'name': name, 'kind': kind, 'definition': definition, 'elements': elems})

# قاموس معايير الأداء: الشريحة 18، يُعرف كل جدول من أول وصف فيه
keys = {'جودة': 'جودة العمل', 'المعرفة': 'المعرفة الفنية', 'السياسات': 'الالتزام بالسياسات والإجراءات', 'الوقت': 'سرعة العمل'}
std = {}
for t in tables(S(18)):
    rows = [r for r in t[1:] if r[-1].strip().isdigit()]
    rows.sort(key=lambda r: int(r[-1]))
    text = ' '.join(r[0] for r in rows)
    name = next(v for k, v in keys.items() if k in rows[0][0] or k in text)
    std[name] = [clean(r[0]) for r in rows]
for name in ['المعرفة الفنية', 'جودة العمل', 'سرعة العمل', 'الالتزام بالسياسات والإجراءات']:
    lib['standards'].append({'name': name, 'levels': std[name]})

json.dump(lib, open(sys.argv[2], 'w', encoding='utf-8'), ensure_ascii=False, indent=1)
print(len(lib['competencies']), 'competencies,', sum(len(c['elements']) for c in lib['competencies']), 'elements,', len(lib['standards']), 'standards')
for c in lib['competencies']: print(' ', c['kind'], c['name'], [e['name'] for e in c['elements']])
