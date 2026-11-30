import { Component, effect, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api } from '../core/api';
import { State, fmtDate } from '../core/state';
import { readFirstSheet } from '../core/xlsx-read';

interface Overview {
  release: { state: string; recommendedAt: string | null; recommendNote: string; approvedAt: string | null; publishedManagersAt: string | null; employeesPublishOn: string | null; publishedEmployeesAt: string | null };
  rewards: { rating: number; bonusPct: number; raisePct: number }[];
  units: number; closedUnits: number; members: number; unassigned: number;
  stats: { finals: number; notified: number; meetings: number; acks: number };
  distribution: { rating: number; count: number }[];
  can: { rewards: boolean; recommend: boolean; approve: boolean; publishManagers: boolean; publishEmployees: boolean; export: boolean };
}

/** اعتماد النتائج وإبلاغها (PR-08): المكافأة والعلاوة، والتوصية والاعتماد، والنشر، وملفا الرواتب والتدريب. */
@Component({
  selector: 'app-release',
  imports: [FormsModule],
  template: `
<section>
  <div class="page-head"><div><h1>اعتماد النتائج وإبلاغها</h1>
    <p class="sub">بعد الاعتماد تُقفل النتائج ولا تتغير إلا بقرار تظلم معتمد أو قرار موثق (<bdi>BR-REL-03</bdi>). تُنشر للمدراء أولاً ثم للموظفين، ومن تاريخ الإبلاغ تبدأ مهلة التظلم (<bdi>BR-REL-01</bdi>).</p></div></div>
  @if (o(); as o) {
    <div class="tiles">
      <div class="tile"><span class="tile-value">{{ o.closedUnits }} / {{ o.units }}</span><span class="tile-label">وحدات معايَرة</span></div>
      @for (d of o.distribution; track d.rating) { <div class="tile"><span class="tile-value">{{ d.count }}</span><span class="tile-label">{{ d.rating }} — {{ name(d.rating) }}</span></div> }
      <div class="tile"><span class="tile-value green">{{ o.stats.meetings }} / {{ o.stats.finals }}</span><span class="tile-label">اجتماعات النتيجة الموثقة</span></div>
      <div class="tile"><span class="tile-value">{{ o.stats.acks }} / {{ o.stats.notified }}</span><span class="tile-label">اطلاع الموظفين</span></div>
    </div>
    @if (o.unassigned) { <div class="issues soft"><b>{{ o.unassigned }} موظفين بتقييم أولي غير مسندين لوحدة معايرة؛ لن تُعتمد نتائجهم.</b></div> }

    <article class="card">
      <header class="row-head"><h2>المكافأة والعلاوة لكل فئة تقييم</h2><span class="badge {{ o.release.state === 'approved' ? 'ok' : o.release.state === 'recommended' ? 'lock' : '' }}">{{ s.stageStateName('release', o.release.state) }}</span></header>
      <div class="table-wrap"><table class="review"><thead><tr><th>التقييم</th><th>المكافأة %</th><th>العلاوة %</th></tr></thead>
        <tbody>@for (r of rewards; track r.rating) {
          <tr><td>{{ r.rating }} — {{ name(r.rating) }}</td><td><input type="number" min="0" [(ngModel)]="r.bonusPct" [disabled]="!o.can.rewards"></td><td><input type="number" min="0" [(ngModel)]="r.raisePct" [disabled]="!o.can.rewards"></td></tr>
        }</tbody></table></div>
      @if (o.can.rewards) { <div><button class="btn" (click)="saveRewards()" [disabled]="busy()">حفظ النسب</button></div> }
      @if (o.release.recommendedAt) { <p class="muted">أُوصي بها في {{ date(o.release.recommendedAt) }}@if (o.release.recommendNote) { — {{ o.release.recommendNote }} }@if (o.release.approvedAt) { · اعتُمدت في {{ date(o.release.approvedAt) }} }</p> }
      <div class="inline">
        @if (o.can.recommend) { <button class="btn primary" (click)="recommend()" [disabled]="busy()">التوصية بالنتائج والمكافآت</button> }
        @if (o.can.approve) { <button class="btn primary" (click)="approve()" [disabled]="busy()">اعتماد النتائج النهائية</button> }
      </div>
    </article>

    <article class="card">
      <header><h2>النشر</h2></header>
      <p>للمدراء: {{ o.release.publishedManagersAt ? date(o.release.publishedManagersAt) : 'لم تُنشر' }} · للموظفين: {{ o.release.publishedEmployeesAt ? date(o.release.publishedEmployeesAt) : o.release.employeesPublishOn ? 'مجدول في ' + date(o.release.employeesPublishOn) : 'لم تُنشر' }}</p>
      <div class="inline">
        @if (o.can.publishManagers) { <button class="btn primary" (click)="publishManagers()" [disabled]="busy()">نشر النتائج للمدراء</button> }
        @if (o.can.publishEmployees) {
          <label class="field" style="width:200px">تاريخ النشر للموظفين<input type="date" [(ngModel)]="date2"></label>
          <button class="btn primary" (click)="publishEmployees()" [disabled]="busy()">{{ date2 && date2 > today ? 'جدولة النشر' : 'نشر للموظفين الآن' }}</button>
        }
      </div>
    </article>

    @if (o.can.export) {
      <article class="card">
        <header><h2>الإرسال للأنظمة المرتبطة (<bdi>BR-REL-04</bdi>)</h2></header>
        <div class="inline"><button class="btn" (click)="download('payroll')">ملف الرواتب: النتيجة والاستحقاق والتناسب</button><button class="btn" (click)="download('training')">ملف الاحتياجات التدريبية</button></div>
      </article>
    }
  }
  @if (s.has('specialist')) {
    <article class="card">
      <header><h2>نتائج الدورات السابقة</h2></header>
      <p class="sub">ملف Excel بأعمدة: الرقم الوظيفي، السنة، التقييم النهائي. تُستخدم لتصعيد الأداء المنخفض المتكرر (<bdi>BR-LOW-02</bdi>).</p>
      <input type="file" accept=".xlsx" (change)="priorFile($event)">
    </article>
  }
</section>`,
})
export class ReleasePage {
  readonly s = inject(State);
  private api = inject(Api);
  readonly o = signal<Overview | null>(null);
  readonly busy = signal(false);
  readonly date = fmtDate;
  rewards: { rating: number; bonusPct: number; raisePct: number }[] = [];
  date2 = '';
  readonly today = new Date().toISOString().slice(0, 10);

  constructor() { effect(() => { if (this.s.cycleId()) this.reload(); }); }
  name(l: number) { return this.s.scale('final').find(x => x.level === l)?.name ?? ''; }

  async reload() {
    try {
      const o = await this.api.get<Overview>(`/api/release/${this.s.cycleId()}`);
      this.rewards = [1, 2, 3, 4, 5].map(r => o.rewards.find(x => x.rating === r) ?? { rating: r, bonusPct: 0, raisePct: 0 });
      this.o.set(o);
    } catch (e) { this.s.fail(e); }
  }

  private async run(fn: () => Promise<unknown>, ok: string) {
    this.busy.set(true);
    try { await fn(); this.s.say(ok); await this.reload(); } catch (e) { this.s.fail(e); } finally { this.busy.set(false); }
  }
  saveRewards() { return this.run(() => this.api.put(`/api/release/${this.s.cycleId()}/rewards`, { rewards: this.rewards.map(r => ({ rating: r.rating, bonusPct: +r.bonusPct, raisePct: +r.raisePct })) }), 'حُفظت النسب.'); }
  recommend() { const note = prompt('ملاحظة التوصية (اختيارية):'); if (note === null) return; return this.run(() => this.api.post(`/api/release/${this.s.cycleId()}/recommend`, { reason: note }), 'رُفعت التوصية للرئيس التنفيذي.'); }
  approve() { if (!confirm('بعد الاعتماد تُقفل النتائج، وتُفتح ملفات متابعة الأداء المنخفض وتُصعَّد المتكررة. هل تتابع؟')) return; return this.run(() => this.api.post(`/api/release/${this.s.cycleId()}/approve`), 'اعتُمدت النتائج وأُقفلت.'); }
  publishManagers() { return this.run(() => this.api.post(`/api/release/${this.s.cycleId()}/publish-managers`), 'نُشرت النتائج للمدراء.'); }
  publishEmployees() { return this.run(() => this.api.put(`/api/release/${this.s.cycleId()}/employees-date`, { date: this.date2 || null }), this.date2 && this.date2 > this.today ? 'جُدول النشر للموظفين.' : 'نُشرت النتائج للموظفين.'); }
  async download(kind: string) { try { await this.api.download(`/api/release/${this.s.cycleId()}/${kind}`, `${kind}.xlsx`); } catch (e) { this.s.fail(e); } }
  async priorFile(ev: Event) {
    const file = (ev.target as HTMLInputElement).files?.[0]; if (!file) return;
    try {
      const rows = (await readFirstSheet(await file.arrayBuffer())).slice(1).filter(r => (r[0] ?? '').toString().trim())
        .map(r => ({ employeeNo: String(r[0]).trim(), year: Number(r[1]), rating: Number(r[2]) }));
      const res = await this.api.post<{ count: number }>('/api/prior-results', { rows, source: file.name });
      this.s.say(`استُورد ${res.count} سطراً.`);
    } catch (e) { this.s.fail(e); }
  }
}
