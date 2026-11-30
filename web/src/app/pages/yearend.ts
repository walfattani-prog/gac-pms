import { Component, computed, effect, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api } from '../core/api';
import { State, fmtDate } from '../core/state';
import { readFirstSheet } from '../core/xlsx-read';

interface Row {
  id: number; fullName: string; jobTitle: string; execDeptId: number | null; departmentId: number | null; managerName: string | null; levelCode: string | null;
  specialCase: string | null; internalOnly: boolean; forcedExcluded: boolean; state: string; selfState: string; score: number | null; calcRating: number | null; rating: number | null;
  capReason: string | null; submittedAt: string | null; approvedAt: string | null; adjusted: number;
}

const BADGE: Record<string, string> = { not_started: '', manager_draft: 'warn', awaiting_next_level: 'lock', returned: 'warn', approved: 'ok' };

/** تقييمات نهاية العام مرتبة مع توزيعها: لمدير المدير على فريقه (US-21)، وللموارد البشرية على نطاقها. */
@Component({
  selector: 'app-yearend',
  imports: [FormsModule],
  template: `
<section>
  <div class="page-head">
    <div><h1>تقييم نهاية العام</h1><p class="sub">التقييمات مرتبة بالنتيجة مع توزيعها. لا تظهر أي نتيجة للموظف قبل الاعتماد النهائي (<bdi>BR-YE-07</bdi>).</p></div>
    @if (hr()) {
      <label class="field" style="width:220px">العرض
        <select [(ngModel)]="view" (ngModelChange)="reload()"><option value="all">كل النطاق (الموارد البشرية)</option><option value="next">فريقي (مدير المدير)</option></select></label>
    }
  </div>
  <div class="tiles">
    @for (d of dist(); track d.rating) { <div class="tile"><span class="tile-value">{{ d.count }}</span><span class="tile-label">{{ d.rating }} — {{ name(d.rating) }}</span></div> }
    <div class="tile"><span class="tile-value gold">{{ count('awaiting_next_level') }}</span><span class="tile-label">بانتظار مدير المدير</span></div>
    <div class="tile"><span class="tile-value green">{{ count('approved') }}</span><span class="tile-label">معتمد أولياً</span></div>
  </div>
  <article class="card table-card">
    <div class="table-wrap"><table>
      <thead><tr><th>الموظف</th><th>الإدارة</th><th>المدير المباشر</th><th>الحالة</th><th>F</th><th>التقييم</th><th>ملاحظات</th><th></th></tr></thead>
      <tbody>@for (r of rows(); track r.id) {
        <tr>
          <td><b>{{ r.fullName }}</b><br><span class="muted">{{ r.jobTitle }}</span></td>
          <td>{{ s.execName(r.execDeptId) }} {{ s.deptName(r.departmentId) }}</td>
          <td>{{ r.managerName }}</td>
          <td><span class="badge {{ badge(r.state) }}">{{ s.stageStateName('yearend', r.state) }}</span>@if (r.selfState === 'submitted') { <span class="muted"> · تقييم ذاتي</span> }</td>
          <td class="num-cell">{{ r.score === null ? '—' : (r.score * 100).toFixed(2) + '%' }}</td>
          <td>{{ r.rating ? r.rating + ' — ' + name(r.rating) : '—' }}@if (r.capReason) { <br><span class="hint">{{ r.calcRating }} قبل القيد</span> }</td>
          <td>@if (r.adjusted) { <span class="badge warn">عُدّل {{ r.adjusted }}</span> }@if (r.internalOnly) { <span class="badge">داخلي SC-03</span> }@if (r.forcedExcluded) { <span class="badge">خارج التصنيف</span> }@if (r.specialCase) { <span class="badge">{{ r.specialCase }}</span> }</td>
          <td class="tools"><button class="btn sm" (click)="s.go('plan', r.id)">{{ r.state === 'awaiting_next_level' && view === 'next' ? 'مراجعة' : 'فتح' }}</button></td>
        </tr>
      } @empty { <tr><td colspan="8" class="empty">لا تقييمات.</td></tr> }</tbody>
    </table></div>
  </article>
  @if (s.has('specialist')) {
    <article class="card">
      <header><h2>درجات العناصر الإضافية (مثل 360)</h2></header>
      <p class="sub">ملف Excel بأعمدة: الرقم الوظيفي، رمز العنصر، الدرجة. لا يكتمل احتساب من لعنصره الإضافي درجة قبل استقبالها (<bdi>BR-YE-08</bdi>).</p>
      <input type="file" accept=".xlsx" (change)="extraFile($event)">
    </article>
  }
</section>`,
})
export class YearendPage {
  readonly s = inject(State);
  private api = inject(Api);
  readonly rows = signal<Row[]>([]);
  readonly dist = signal<{ rating: number; count: number }[]>([]);
  readonly date = fmtDate;
  readonly hr = computed(() => this.s.has('specialist', 'hr_exec', 'admin'));
  view = 'next';

  constructor() {
    effect(() => { if (this.s.cycleId()) { if (this.hr() && this.view === 'next' && !(this.s.boot()?.nextLevelReports)) this.view = 'all'; this.reload(); } });
  }

  name(l: number) { return this.s.scale('final').find(x => x.level === l)?.name ?? ''; }
  badge(st: string) { return BADGE[st] ?? ''; }
  count(st: string) { return this.rows().filter(r => r.state === st).length; }

  async reload() {
    try {
      const r = await this.api.get<{ rows: Row[]; distribution: { rating: number; count: number }[] }>(`/api/yearend/${this.s.cycleId()}/overview?view=${this.view}`);
      this.rows.set(r.rows); this.dist.set(r.distribution);
    } catch (e) { this.s.fail(e); }
  }

  async extraFile(ev: Event) {
    const file = (ev.target as HTMLInputElement).files?.[0];
    if (!file) return;
    try {
      const rows = await readFirstSheet(await file.arrayBuffer());
      const scores = rows.slice(1).filter(r => (r[0] ?? '').toString().trim()).map(r => ({ employeeNo: String(r[0]).trim(), elementCode: String(r[1] ?? '').trim(), score: Number(r[2]) }));
      const res = await this.api.put<{ count: number }>(`/api/cycles/${this.s.cycleId()}/extra-scores`, { scores });
      this.s.say(`استُقبلت ${res.count} درجة.`);
      await this.reload();
    } catch (e) { this.s.fail(e); }
  }
}
