/**
 * قارئ مختصر لأول ورقة في ملف xlsx داخل المتصفح، بلا مكتبة: يفك ضغط الحزمة بـ DecompressionStream
 * ويقرأ XML بلا اعتماد على بادئات الأسماء. وُضع لأن نظام البصمة يصدّر ملفاته ببادئة «x:» (OpenXML SDK)
 * التي لا تقرؤها مكتبة ExcelJS. القيم: نص، أو رقم (والتواريخ والأوقات أرقام Excel كما هي).
 */
type Entry = { method: number; size: number; offset: number };

function entries(buf: Uint8Array): Map<string, Entry> {
  const dv = new DataView(buf.buffer, buf.byteOffset, buf.byteLength);
  let eocd = -1;
  for (let i = buf.length - 22; i >= Math.max(0, buf.length - 65557); i--) if (dv.getUint32(i, true) === 0x06054b50) { eocd = i; break; }
  if (eocd < 0) throw new Error('الملف ليس ملف Excel (xlsx) سليماً.');
  const count = dv.getUint16(eocd + 10, true);
  let p = dv.getUint32(eocd + 16, true);
  const out = new Map<string, Entry>(), dec = new TextDecoder();
  for (let n = 0; n < count && dv.getUint32(p, true) === 0x02014b50; n++) {
    const method = dv.getUint16(p + 10, true), size = dv.getUint32(p + 20, true);
    const nameLen = dv.getUint16(p + 28, true), extra = dv.getUint16(p + 30, true), comment = dv.getUint16(p + 32, true), local = dv.getUint32(p + 42, true);
    const name = dec.decode(buf.subarray(p + 46, p + 46 + nameLen)).replace(/^\/+/, '');
    const dataAt = local + 30 + dv.getUint16(local + 26, true) + dv.getUint16(local + 28, true);
    out.set(name.toLowerCase(), { method, size, offset: dataAt });
    p += 46 + nameLen + extra + comment;
  }
  return out;
}

async function read(buf: Uint8Array, all: Map<string, Entry>, name: string): Promise<string | null> {
  const e = all.get(name.replace(/^\/+/, '').toLowerCase());
  if (!e) return null;
  const raw = buf.slice(e.offset, e.offset + e.size);
  if (e.method === 0) return new TextDecoder().decode(raw);
  if (e.method !== 8) throw new Error('ضغط غير مدعوم في ملف Excel.');
  const stream = new Blob([raw]).stream().pipeThrough(new DecompressionStream('deflate-raw'));
  return new TextDecoder().decode(await new Response(stream).arrayBuffer());
}

const xml = (s: string) => new DOMParser().parseFromString(s.replace(/^﻿/, ''), 'application/xml');
const all = (d: Document | Element, tag: string) => Array.from(d.getElementsByTagNameNS('*', tag));
const textOf = (el: Element) => all(el, 't').map(t => t.textContent ?? '').join('');
const colIndex = (ref: string) => { let n = 0; for (const ch of ref.replace(/\d+$/, '')) n = n * 26 + ch.charCodeAt(0) - 64; return n - 1; };

/** صفوف أول ورقة: مصفوفة صفوف، كل صف مصفوفة قيم بترتيب الأعمدة (الخانة الفارغة null). */
export async function readFirstSheet(data: ArrayBuffer): Promise<(string | number | null)[][]> {
  const buf = new Uint8Array(data), files = entries(buf);
  const wb = await read(buf, files, 'xl/workbook.xml');
  let sheetPath = '';
  if (wb) {
    const first = all(xml(wb), 'sheet')[0];
    const rid = first ? Array.from(first.attributes).find(a => a.localName === 'id')?.value : undefined;
    const rels = await read(buf, files, 'xl/_rels/workbook.xml.rels');
    const target = rid && rels ? all(xml(rels), 'Relationship').find(r => r.getAttribute('Id') === rid)?.getAttribute('Target') : undefined;
    if (target) sheetPath = target.startsWith('/') ? target.slice(1) : 'xl/' + target.replace(/^\.\//, '');
  }
  if (!sheetPath || !files.has(sheetPath.toLowerCase())) sheetPath = [...files.keys()].filter(k => /^xl\/worksheets\/[^/]+\.xml$/.test(k)).sort()[0] ?? '';
  const sheet = sheetPath ? await read(buf, files, sheetPath) : null;
  if (!sheet) throw new Error('لا ورقة في ملف Excel.');
  const ss = await read(buf, files, 'xl/sharedStrings.xml');
  const shared = ss ? all(xml(ss), 'si').map(textOf) : [];

  const rows: (string | number | null)[][] = [];
  for (const row of all(xml(sheet), 'row')) {
    const ra = row.getAttribute('r'), r = ra ? Number(ra) - 1 : rows.length;
    const vals: (string | number | null)[] = rows[r] = [];
    let c = 0;
    for (const cell of Array.from(row.children).filter(x => x.localName === 'c')) {
      const ref = cell.getAttribute('r');
      if (ref) c = colIndex(ref);
      const t = cell.getAttribute('t') ?? '', v = Array.from(cell.children).find(x => x.localName === 'v')?.textContent ?? null;
      let val: string | number | null = null;
      if (t === 's') val = v === null ? null : shared[Number(v)] ?? null;
      else if (t === 'inlineStr') val = textOf(cell);
      else if (t === 'str' || t === 'e' || t === 'b') val = v;
      else if (v !== null && v !== '') val = Number.isFinite(Number(v)) ? Number(v) : v;
      vals[c++] = val;
    }
  }
  for (let i = 0; i < rows.length; i++) rows[i] ??= [];
  return rows.map(r => Array.from(r, x => x ?? null));
}
