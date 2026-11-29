import { Component, effect, inject, signal } from '@angular/core';
import { Api } from '../core/api';
import { State, fmtDate } from '../core/state';

interface Entry { id: number; at: string; userName: string; action: string; entity: string; entityId: string; target: string; before: string | null; after: string | null; reason: string; }

/** سجل التدقيق غير القابل للتعديل (NFR-06): من، متى، ماذا، القيمة قبل وبعد، والسبب. */
@Component({
  selector: 'app-audit',
  template: `
<section>
  <div class="page-head"><div><h1>سجل التدقيق</h1><p class="sub">آخر 500 إجراء. السجل لا يُعدَّل ولا يُحذف من قاعدة البيانات نفسها.</p></div></div>
  <article class="card table-card"><div class="table-wrap"><table>
    <thead><tr><th>الوقت</th><th>المستخدم</th><th>الإجراء</th><th>على</th><th>السبب</th><th></th></tr></thead>
    <tbody>@for (e of rows(); track e.id) {
      <tr><td class="nowrap">{{ date(e.at) }}</td><td>{{ e.userName }}</td><td>{{ e.action }}</td><td>{{ e.target }}</td><td>{{ e.reason }}</td>
        <td class="tools">@if (e.before || e.after) { <button class="btn sm" (click)="open.set(open() === e.id ? null : e.id)">التفاصيل</button> }</td></tr>
      @if (open() === e.id) { <tr><td colspan="6"><div class="grid2"><pre dir="ltr" class="hint">{{ pretty(e.before) }}</pre><pre dir="ltr" class="hint">{{ pretty(e.after) }}</pre></div></td></tr> }
    }</tbody>
  </table></div></article>
</section>`,
})
export class AuditPage {
  readonly s = inject(State);
  private api = inject(Api);
  readonly rows = signal<Entry[]>([]);
  readonly open = signal<number | null>(null);
  readonly date = (s: string) => fmtDate(s) + ' ' + new Date(s + (s.endsWith('Z') ? '' : 'Z')).toLocaleTimeString('ar-SA-u-nu-latn', { hour: '2-digit', minute: '2-digit' });
  pretty(s: string | null) { if (!s) return '—'; try { return JSON.stringify(JSON.parse(s), null, 1); } catch { return s; } }
  constructor() { effect(() => { if (this.s.boot()) this.api.get<Entry[]>('/api/audit').then(r => this.rows.set(r)).catch(e => this.s.fail(e)); }); }
}
