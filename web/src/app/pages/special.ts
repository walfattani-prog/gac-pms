import { Component, effect, inject, signal } from '@angular/core';
import { Api } from '../core/api';
import { State, fmtDate } from '../core/state';

interface Ev { id: number; cycleEmployeeId: number; code: string; startDate: string | null; endDate: string | null; days: number | null; decisionNo: string; note: string; createdAt: string; isCancelled: boolean; fullName: string; employeeNo: string; }
interface Tk { id: number; kind: string; title: string; dueDate: string | null; doneAt: string | null; assignee: string; }

const NAMES: Record<string, string> = { sick: 'إجازة مرضية', 'SC-04': 'تغيير الوظيفة', 'SC-07': 'إجازة مدفوعة طويلة', 'SC-08': 'إجازة بدون أجر', 'SC-09': 'إعارة', 'SC-10': 'استعارة', 'SC-11': 'تفرغ للدراسة', 'SC-12': 'متدرب', 'SC-14': 'مسار قيادي خاص' };

/** سجل الحالات الخاصة (PR-11): الوقائع بقراراتها، ومهام المدراء الناتجة عنها. التسجيل نفسه من نموذج الموظف. */
@Component({
  selector: 'app-special',
  template: `
<section>
  <div class="page-head"><div><h1>الحالات الخاصة</h1>
    <p class="sub">تُسجَّل الواقعة من نموذج الموظف بقرار مرجعي، فيطبّق النظام قاعدتها: سقف التقييم للإجازة المرضية، ونقل الملف بعد ملخص المدير السابق، والاجتماعات قبل الإجازة الطويلة وبعدها، وإيقاف التقييم إذا قلّ العمل الفعلي عن 6 أشهر.</p></div>
    <button class="btn" (click)="s.go('reports', 'RP-11')">تقرير RP-11</button></div>
  <article class="card"><header><h2>الوقائع</h2></header>
    <div class="table-wrap"><table><thead><tr><th>الموظف</th><th>الواقعة</th><th>المدة</th><th>القرار</th><th>ملاحظة</th><th>التسجيل</th><th></th></tr></thead>
      <tbody>@for (e of events(); track e.id) {
        <tr [class.muted]="e.isCancelled"><td class="click" (click)="s.go('plan', e.cycleEmployeeId)">{{ e.fullName }} <bdi class="muted">{{ e.employeeNo }}</bdi></td><td>{{ name(e.code) }}</td>
          <td>@if (e.startDate) { {{ date(e.startDate) }} — {{ date(e.endDate) }} }@if (e.days) { ({{ e.days }} يوماً) }</td><td>{{ e.decisionNo }}</td><td>{{ e.note }}</td><td>{{ date(e.createdAt) }}</td>
          <td>@if (e.isCancelled) { <span class="badge">ملغاة</span> } @else { <button class="btn sm ghost" (click)="cancel(e)">إلغاء</button> }</td></tr>
      } @empty { <tr><td colspan="7" class="muted">لا وقائع مسجلة.</td></tr> }</tbody></table></div>
  </article>
  <article class="card"><header><h2>مهام المدراء</h2></header>
    <div class="table-wrap"><table><thead><tr><th>المهمة</th><th>المسندة إلى</th><th>الموعد</th><th>الحالة</th></tr></thead>
      <tbody>@for (t of tasks(); track t.id) {
        <tr><td>{{ t.title }}</td><td>{{ t.assignee }}</td><td>{{ t.dueDate ? date(t.dueDate) : '—' }}</td><td>@if (t.doneAt) { <span class="badge ok">أُنجزت {{ date(t.doneAt) }}</span> } @else { <span class="badge warn">معلقة</span> }</td></tr>
      } @empty { <tr><td colspan="4" class="muted">لا مهام.</td></tr> }</tbody></table></div>
  </article>
</section>`,
})
export class SpecialPage {
  readonly s = inject(State);
  private api = inject(Api);
  readonly events = signal<Ev[]>([]);
  readonly tasks = signal<Tk[]>([]);
  readonly date = fmtDate;
  constructor() { effect(() => { if (this.s.cycleId()) this.reload(); }); }
  name(c: string) { return NAMES[c] ?? c; }
  async reload() {
    try { const r = await this.api.get<{ events: Ev[]; tasks: Tk[] }>(`/api/special-cases/${this.s.cycleId()}`); this.events.set(r.events); this.tasks.set(r.tasks); } catch (e) { this.s.fail(e); }
  }
  async cancel(e: Ev) {
    const reason = prompt('سبب إلغاء الواقعة (يُعاد احتساب أثرها):'); if (!reason) return;
    try { await this.api.post(`/api/special-cases/${e.id}/cancel`, { reason }); this.s.say('أُلغيت الواقعة.'); await this.reload(); } catch (x) { this.s.fail(x); }
  }
}
