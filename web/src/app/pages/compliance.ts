import { Component, computed, effect, inject, signal } from '@angular/core';
import { Api } from '../core/api';
import { STATE_BADGE, State, fmtDate } from '../core/state';

interface Row { id: number; employeeId: number; fullName: string; jobTitle: string; execDeptId: number | null; departmentId: number | null; state: string; stateAt: string; managerName: string; late: boolean; }

/** لوحة الالتزام بمرحلة التخطيط (RP-01): نسبة الاعتماد حسب الإدارة، والمتأخرون بالاسم، ضمن نطاق المستخدم. */
@Component({
  selector: 'app-compliance',
  template: `
<section>
  <div class="page-head"><div><h1>الالتزام بمرحلة التخطيط</h1><p class="sub">آخر موعد: {{ date(closes()) }}. تُعرض السجلات ضمن نطاق صلاحيتك فقط.</p></div></div>
  <div class="tiles">
    <div class="tile"><span class="tile-value">{{ rows().length }}</span><span class="tile-label">المشمولون</span></div>
    <div class="tile"><span class="tile-value green">{{ count('approved') }}</span><span class="tile-label">معتمد</span></div>
    <div class="tile"><span class="tile-value gold">{{ count('awaiting_manager') }}</span><span class="tile-label">بانتظار المدير</span></div>
    <div class="tile"><span class="tile-value">{{ count('awaiting_consent') }}</span><span class="tile-label">بانتظار موافقة الموظف</span></div>
    <div class="tile"><span class="tile-value red">{{ late().length }}</span><span class="tile-label">متأخر</span></div>
  </div>
  <article class="card table-card">
    <div class="table-wrap"><table>
      <thead><tr><th>الإدارة التنفيذية / الإدارة</th><th>المشمولون</th><th>معتمد</th><th>نسبة الاعتماد</th><th>متأخر</th></tr></thead>
      <tbody>@for (g of byDept(); track g.key) {
        <tr><td>{{ g.label }}</td><td>{{ g.total }}</td><td>{{ g.done }}</td><td><div class="weights"><div class="weight-bar"><i [style.width.%]="g.pct"></i></div><b>{{ g.pct }}%</b></div></td><td>{{ g.late }}</td></tr>
      }</tbody>
    </table></div>
  </article>
  <article class="card table-card">
    <header class="row-head" style="padding:14px 18px"><h2>المتأخرون</h2></header>
    <div class="table-wrap"><table>
      <thead><tr><th>الموظف</th><th>الإدارة</th><th>المدير المباشر</th><th>الحالة</th><th></th></tr></thead>
      <tbody>@for (r of late(); track r.id) {
        <tr><td><b>{{ r.fullName }}</b><br><span class="muted">{{ r.jobTitle }}</span></td><td>{{ s.execName(r.execDeptId) }} {{ s.deptName(r.departmentId) }}</td><td>{{ r.managerName }}</td>
          <td><span class="badge {{ badge(r.state) }}">{{ s.stateName(r.state) }}</span></td><td class="tools"><button class="btn sm" (click)="s.go('plan', r.id)">فتح</button></td></tr>
      } @empty { <tr><td colspan="5" class="empty">لا متأخرين.</td></tr> }</tbody>
    </table></div>
  </article>
</section>`,
})
export class CompliancePage {
  readonly s = inject(State);
  private api = inject(Api);
  readonly rows = signal<Row[]>([]);
  readonly closes = signal<string | null>(null);
  readonly date = fmtDate;
  readonly late = computed(() => this.rows().filter(r => r.late));
  readonly byDept = computed(() => {
    const m = new Map<string, { key: string; label: string; total: number; done: number; late: number; pct: number }>();
    for (const r of this.rows()) {
      const key = `${r.execDeptId ?? 0}-${r.departmentId ?? 0}`;
      const g = m.get(key) ?? { key, label: [this.s.execName(r.execDeptId) || 'القطاع', this.s.deptName(r.departmentId)].filter(Boolean).join(' / '), total: 0, done: 0, late: 0, pct: 0 };
      g.total++; if (r.state === 'approved') g.done++; if (r.late) g.late++;
      g.pct = Math.round(g.done / g.total * 100);
      m.set(key, g);
    }
    return [...m.values()].sort((a, b) => a.label.localeCompare(b.label, 'ar'));
  });
  count(st: string) { return this.rows().filter(r => r.state === st).length; }
  badge(st: string) { return STATE_BADGE[st] ?? ''; }
  constructor() {
    effect(() => {
      const c = this.s.cycleId();
      if (c) this.api.get<{ rows: Row[]; closesOn: string }>(`/api/planning/${c}/compliance`).then(r => { this.rows.set(r.rows); this.closes.set(r.closesOn); }).catch(e => this.s.fail(e));
    });
  }
}
