import { Component, computed, effect, inject, signal } from '@angular/core';
import { Api } from '../core/api';
import { State, fmtDate } from '../core/state';

interface Row {
  id: number; employeeId: number; fullName: string; jobTitle: string; execDeptId: number | null; departmentId: number | null; managerName: string;
  state: string; documentedAt: string | null; acknowledgedAt: string | null; noticeAt: string | null; late: boolean;
}
interface Phase { name: string; opensOn: string; closesOn: string; isOpen: boolean; noticeUntil: string; }

const BADGE: Record<string, string> = { not_started: '', draft: 'warn', documented: 'info', acknowledged: 'ok' };

/** متابعة الالتزام بالمراجعة نصف السنوية (PR-05 الخطوة 8): نسبة التوثيق حسب الإدارة، والمتأخرون، والإخطارات. */
@Component({
  selector: 'app-midyear',
  template: `
<section>
  <div class="page-head"><div><h1>المراجعة نصف السنوية</h1>
    <p class="sub">@if (phase(); as p) { {{ date(p.opensOn) }} – {{ date(p.closesOn) }} · {{ p.isOpen ? 'المرحلة مفتوحة' : 'المرحلة مغلقة' }} · الإخطار متاح للموظف حتى {{ date(p.noticeUntil) }}. } التوثيق إلزامي لكل مشمول (<bdi>BR-MID-02</bdi>)، ضمن نطاق صلاحيتك.</p></div></div>
  <div class="tiles">
    <div class="tile"><span class="tile-value">{{ rows().length }}</span><span class="tile-label">المشمولون</span></div>
    <div class="tile"><span class="tile-value green">{{ done() }}</span><span class="tile-label">موثقة</span></div>
    <div class="tile"><span class="tile-value">{{ count('acknowledged') }}</span><span class="tile-label">اطّلع الموظف</span></div>
    <div class="tile"><span class="tile-value gold">{{ count('draft') + count('not_started') }}</span><span class="tile-label">لم تُوثَّق</span></div>
    <div class="tile"><span class="tile-value red">{{ notices().length }}</span><span class="tile-label">إخطارات الموظفين</span></div>
  </div>
  <article class="card table-card">
    <div class="table-wrap"><table>
      <thead><tr><th>الإدارة التنفيذية / الإدارة</th><th>المشمولون</th><th>موثقة</th><th>نسبة التوثيق</th><th>متأخرة</th></tr></thead>
      <tbody>@for (g of byDept(); track g.key) {
        <tr><td>{{ g.label }}</td><td>{{ g.total }}</td><td>{{ g.done }}</td><td><div class="weights"><div class="weight-bar"><i [style.width.%]="g.pct"></i></div><b>{{ g.pct }}%</b></div></td><td>{{ g.late }}</td></tr>
      }</tbody>
    </table></div>
  </article>
  <article class="card table-card">
    <header class="row-head" style="padding:14px 18px"><h2>لم تُوثَّق أو فيها إخطار</h2></header>
    <div class="table-wrap"><table>
      <thead><tr><th>الموظف</th><th>الإدارة</th><th>المدير المباشر</th><th>الحالة</th><th>إخطار</th><th></th></tr></thead>
      <tbody>@for (r of pending(); track r.id) {
        <tr><td><b>{{ r.fullName }}</b><br><span class="muted">{{ r.jobTitle }}</span></td><td>{{ s.execName(r.execDeptId) }} {{ s.deptName(r.departmentId) }}</td><td>{{ r.managerName }}</td>
          <td><span class="badge {{ badge(r.state) }}">{{ s.stageStateName('midyear', r.state) }}</span>@if (r.late) { <span class="badge warn">متأخرة</span> }</td>
          <td>{{ r.noticeAt ? date(r.noticeAt) : '—' }}</td>
          <td class="tools"><button class="btn sm" (click)="s.go('plan', r.id)">فتح</button></td></tr>
      } @empty { <tr><td colspan="6" class="empty">وُثّقت كل المراجعات.</td></tr> }</tbody>
    </table></div>
  </article>
</section>`,
})
export class MidyearPage {
  readonly s = inject(State);
  private api = inject(Api);
  readonly rows = signal<Row[]>([]);
  readonly phase = signal<Phase | null>(null);
  readonly date = fmtDate;
  readonly done = computed(() => this.rows().filter(r => r.state === 'documented' || r.state === 'acknowledged').length);
  readonly notices = computed(() => this.rows().filter(r => r.noticeAt));
  readonly pending = computed(() => this.rows().filter(r => !(r.state === 'documented' || r.state === 'acknowledged') || r.noticeAt));
  readonly byDept = computed(() => {
    const m = new Map<string, { key: string; label: string; total: number; done: number; late: number; pct: number }>();
    for (const r of this.rows()) {
      const key = `${r.execDeptId ?? 0}-${r.departmentId ?? 0}`;
      const g = m.get(key) ?? { key, label: [this.s.execName(r.execDeptId) || 'القطاع', this.s.deptName(r.departmentId)].filter(Boolean).join(' / '), total: 0, done: 0, late: 0, pct: 0 };
      g.total++; if (r.state === 'documented' || r.state === 'acknowledged') g.done++; if (r.late) g.late++;
      g.pct = Math.round(g.done / g.total * 100);
      m.set(key, g);
    }
    return [...m.values()].sort((a, b) => a.label.localeCompare(b.label, 'ar'));
  });
  count(st: string) { return this.rows().filter(r => r.state === st).length; }
  badge(st: string) { return BADGE[st] ?? ''; }
  constructor() {
    effect(() => {
      const c = this.s.cycleId();
      if (c) this.api.get<{ rows: Row[]; phase: Phase | null }>(`/api/midyear/${c}/compliance`).then(r => { this.rows.set(r.rows); this.phase.set(r.phase); }).catch(e => this.s.fail(e));
    });
  }
}
