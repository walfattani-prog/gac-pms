import { Component, computed, effect, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api, ApiError, Issue } from '../core/api';
import { STATE_BADGE, State, fmtDate } from '../core/state';

interface Row {
  id: number; cycleEmployeeId: number; state: string; reason: string; submittedAt: string; decidedAt: string | null; decisionNote: string; isException: boolean;
  employeeName: string; jobTitle: string; execDeptName: string | null; managerName: string | null; requestedByName: string; decidedByName: string | null;
  attachments: number; workDaysOpen: number;
}
interface GoalView { kind: string; text: string; weight: number; targetType: string | null; targetValue: number | null; qualGoalId: number | null; }
interface Detail {
  id: number; cycleEmployeeId: number; state: string; reason: string; submittedAt: string; decidedAt: string | null; decisionNote: string; isException: boolean;
  employee: string; requestedBy: string; decidedBy: string | null; stale: boolean;
  current: GoalView[]; proposed: GoalView[];
  diff: { goal: number; field: string; before: string | null; after: string | null }[];
  attachments: { id: number; fileName: string; sizeBytes: number; uploadedAt: string }[];
  byEmployee: boolean; endorseNote: string | null;
  can: { decide: boolean; review: boolean; edit: boolean; withdraw: boolean };
}

/** طلبات تغيير الأهداف (PR-04، RP-03): سجل للموارد البشرية والمدراء، وتفاصيل الطلب وقراره. */
@Component({
  selector: 'app-changes',
  imports: [FormsModule],
  template: `
@if (requestId()) {
  @if (d(); as d) {
  <section>
    <div class="page-head">
      <div><h1>طلب تغيير الأهداف #{{ d.id }} — {{ d.employee }}</h1>
        <p class="sub">رفعه {{ d.requestedBy }} في {{ date(d.submittedAt) }}@if (d.isException) { · باستثناء من الموارد البشرية (<bdi>BR-CHG-03</bdi>) }</p></div>
      <span class="badge {{ badge(d.state) }}">{{ s.stageStateName('change', d.state) }}</span>
    </div>
    @if (d.stale) { <div class="issues" role="alert"><b>تغيّرت الأهداف النافذة بعد رفع الطلب؛ لا يُعتمد قبل أن يحدّثه المدير.</b></div> }
    @if (issues().length) { <div class="issues" role="alert">@for (i of issues(); track $index) { <div><b>{{ i.rule }}</b>{{ i.message }}</div> }</div> }

    <article class="card">
      <header><h2>الأسباب والمبررات</h2></header>
      <p style="white-space:pre-line">{{ d.reason }}</p>
      @if (d.attachments.length) {
        <div class="inline">@for (a of d.attachments; track a.id) { <button class="btn sm ghost" (click)="download(a)">{{ a.fileName }} ({{ kb(a.sizeBytes) }})</button> }</div>
      } @else { <p class="muted">بلا مرفقات.</p> }
      @if (d.decidedAt) { <p class="muted">القرار: {{ d.decidedBy }} في {{ date(d.decidedAt) }}@if (d.decisionNote) { — {{ d.decisionNote }} }</p> }
    </article>

    <article class="card table-card">
      <header class="row-head" style="padding:14px 18px"><h2>ما يتغيّر</h2><span class="muted">{{ d.diff.length }} تغيير</span></header>
      <div class="table-wrap"><table class="diff">
        <thead><tr><th>الهدف</th><th>الحقل</th><th>الحالي</th><th>المقترح</th></tr></thead>
        <tbody>@for (c of d.diff; track $index) { <tr><td>{{ c.goal }}</td><td>{{ c.field }}</td><td class="muted">{{ c.before ?? '—' }}</td><td><b>{{ c.after ?? '—' }}</b></td></tr> }</tbody>
      </table></div>
    </article>

    <div class="grid2">
      <article class="card"><header><h2>الأهداف النافذة</h2></header>
        <ol class="goal-list">@for (g of d.current; track $index) { <li>{{ title(g) }} <span class="muted">{{ g.weight }}%</span></li> }</ol></article>
      <article class="card"><header><h2>الأهداف المقترحة</h2></header>
        <ol class="goal-list">@for (g of d.proposed; track $index) { <li>{{ title(g) }} <span class="muted">{{ g.weight }}%</span></li> }</ol></article>
    </div>

    @if (d.can.review) {
      <article class="card">
        <header><h2>مراجعة المدير المباشر</h2></header>
        <p class="sub">رفع الموظف هذا الطلب لتغيير أهدافه. اعتمادك ينفّذه مباشرة حتى نهاية فترة التعديل المباشر، وبعدها يُرفع بتأييدك إلى مختص إدارة الأداء.</p>
        <label class="field">الملاحظة (إلزامية للرفض والإعادة)<textarea rows="2" [(ngModel)]="note"></textarea></label>
        <div class="inline">
          <button class="btn primary" (click)="review('approve')" [disabled]="busy() || d.stale">اعتماد الطلب</button>
          <button class="btn" (click)="review('return')" [disabled]="busy() || !note.trim()">إعادة للموظف</button>
          <button class="btn danger" (click)="review('reject')" [disabled]="busy() || !note.trim()">رفض</button>
        </div>
      </article>
    }
    @if (d.endorseNote) { <article class="card"><p><b>تأييد المدير:</b> {{ d.endorseNote }}</p></article> }
    @if (d.can.decide) {
      <article class="card">
        <header><h2>قرار الموارد البشرية</h2></header>
        <label class="field">الملاحظة (إلزامية للرفض والإعادة)<textarea rows="2" [(ngModel)]="note"></textarea></label>
        <div class="inline">
          <button class="btn primary" (click)="decide('approve')" [disabled]="busy() || d.stale">اعتماد وإحلال الأهداف الجديدة</button>
          <button class="btn" (click)="decide('return')" [disabled]="busy() || !note.trim()">إعادة للمدير</button>
          <button class="btn danger" (click)="decide('reject')" [disabled]="busy() || !note.trim()">رفض</button>
        </div>
      </article>
    }
    <div class="actions-bar">
      <span class="grow"></span>
      <button class="btn" (click)="s.go('plan', d.cycleEmployeeId)">نموذج الموظف</button>
      @if (d.can.edit) { <button class="btn primary" (click)="s.go('plan', d.cycleEmployeeId)">تحديث الطلب من نموذج الموظف</button> }
      @if (d.can.withdraw) { <button class="btn" (click)="withdraw()" [disabled]="busy()">سحب الطلب</button> }
      <button class="btn ghost" (click)="s.go('changes')">كل الطلبات</button>
    </div>
  </section>
  } @else if (err()) { <p class="form-error">{{ err() }}</p> } @else { <p class="empty">جارٍ التحميل…</p> }
} @else {
<section>
  <div class="page-head">
    <div><h1>طلبات تغيير الأهداف</h1><p class="sub">بعد نهاية الربع الأول لا يتغير هدف أو مستهدف أو وزن إلا بطلب يعتمده مختص إدارة الأداء (<bdi>BR-CHG-02</bdi>). المهلة 3 أيام عمل، ثم يُذكَّر المختص.</p></div>
    <button class="btn" (click)="exportXlsx()">تصدير Excel</button>
    <label class="field" style="width:220px">الحالة
      <select [(ngModel)]="filter" (ngModelChange)="reload()">
        <option value="">الكل</option>
        @for (st of states; track st) { <option [value]="st">{{ s.stageStateName('change', st) }}</option> }
      </select>
    </label>
  </div>
  <div class="tiles">
    <div class="tile"><span class="tile-value gold">{{ count('awaiting_hr') }}</span><span class="tile-label">بانتظار القرار</span></div>
    <div class="tile"><span class="tile-value green">{{ count('approved') }}</span><span class="tile-label">معتمدة</span></div>
    <div class="tile"><span class="tile-value red">{{ count('rejected') + count('returned') }}</span><span class="tile-label">مرفوضة أو مُعادة</span></div>
    <div class="tile"><span class="tile-value">{{ avg() }}</span><span class="tile-label">متوسط زمن القرار (أيام عمل)</span></div>
  </div>
  <article class="card table-card">
    <div class="table-wrap"><table>
      <thead><tr><th>#</th><th>الموظف</th><th>الإدارة</th><th>المدير</th><th>السبب</th><th>رُفع</th><th>الحالة</th><th>أيام العمل</th><th></th></tr></thead>
      <tbody>
        @for (r of rows(); track r.id) {
          <tr>
            <td>{{ r.id }}</td>
            <td><b>{{ r.employeeName }}</b> <span class="muted">{{ r.jobTitle }}</span></td>
            <td>{{ r.execDeptName }}</td>
            <td>{{ r.managerName }}</td>
            <td class="clip" [title]="r.reason">{{ r.reason }}</td>
            <td class="muted">{{ date(r.submittedAt) }}</td>
            <td><span class="badge {{ badge(r.state) }}">{{ s.stageStateName('change', r.state) }}</span>@if (r.attachments) { <span class="muted"> · {{ r.attachments }} مرفق</span> }</td>
            <td [class.late]="r.state === 'awaiting_hr' && r.workDaysOpen >= 3">{{ r.workDaysOpen }}</td>
            <td class="tools"><button class="btn sm" (click)="s.go('changes', r.id)">{{ r.state === 'awaiting_hr' && s.has('specialist') ? 'دراسة' : 'فتح' }}</button></td>
          </tr>
        } @empty { <tr><td colspan="9" class="empty">لا طلبات.</td></tr> }
      </tbody>
    </table></div>
  </article>
</section>
}
`,
})
export class ChangesPage {
  readonly requestId = input<number | null>(null);
  readonly s = inject(State);
  private api = inject(Api);
  readonly rows = signal<Row[]>([]);
  readonly d = signal<Detail | null>(null);
  readonly err = signal('');
  readonly busy = signal(false);
  readonly issues = signal<Issue[]>([]);
  readonly states = ['awaiting_manager', 'returned_emp', 'awaiting_hr', 'returned', 'approved', 'rejected', 'withdrawn'];
  readonly date = fmtDate;
  filter = '';
  note = '';
  readonly avg = computed(() => {
    const done = this.rows().filter(r => r.decidedAt);
    return done.length ? (done.reduce((a, r) => a + r.workDaysOpen, 0) / done.length).toFixed(1) : '—';
  });

  constructor() {
    effect(() => {
      const id = this.requestId();
      const c = this.s.cycleId();
      if (id) this.open(id); else if (c) this.reload();
    });
  }

  badge(st: string) { return STATE_BADGE[st] ?? ''; }
  count(st: string) { return this.rows().filter(r => r.state === st).length; }
  kb(n: number) { return n < 1024 * 1024 ? `${Math.ceil(n / 1024)} ك.ب` : `${(n / 1024 / 1024).toFixed(1)} م.ب`; }
  title(g: GoalView) { return g.kind === 'qual' ? `هدف نوعي #${g.qualGoalId}` : g.text; }

  async reload() {
    const c = this.s.cycleId();
    try { this.rows.set(await this.api.get<Row[]>(`/api/changes?cycleId=${c}${this.filter ? '&state=' + this.filter : ''}`)); }
    catch (e) { this.s.fail(e); }
  }

  async open(id: number) {
    this.issues.set([]); this.note = '';
    try { this.d.set(await this.api.get<Detail>(`/api/changes/${id}`)); }
    catch (e) { this.err.set(e instanceof Error ? e.message : 'تعذّر فتح الطلب.'); }
  }

  async decide(decision: 'approve' | 'reject' | 'return') {
    const id = this.requestId()!;
    this.busy.set(true); this.issues.set([]);
    try {
      await this.api.post(`/api/changes/${id}/decide`, { decision, note: this.note });
      this.s.say({ approve: 'اعتُمد الطلب وحلّت الأهداف الجديدة محل السابقة، وأُبلغ المدير والموظف.', reject: 'رُفض الطلب وأُبلغ المدير.', return: 'أُعيد الطلب للمدير.' }[decision]);
      await this.open(id);
    } catch (e) {
      if (e instanceof ApiError && e.issues.length) this.issues.set(e.issues);
      this.s.fail(e);
    } finally { this.busy.set(false); }
  }

  async review(decision: 'approve' | 'reject' | 'return') {
    const id = this.requestId()!;
    this.busy.set(true); this.issues.set([]);
    try {
      const r = await this.api.post<{ state: string }>(`/api/changes/${id}/review`, { decision, note: this.note });
      this.s.say(decision === 'approve' ? (r.state === 'approved' ? 'اعتُمد الطلب وحلّت الأهداف الجديدة، وأُبلغ الموظف.' : 'أُيّد الطلب ورُفع إلى مختص إدارة الأداء.') : decision === 'reject' ? 'رُفض الطلب وأُبلغ الموظف.' : 'أُعيد الطلب للموظف.');
      await this.open(id);
    } catch (e) {
      if (e instanceof ApiError && e.issues.length) this.issues.set(e.issues);
      this.s.fail(e);
    } finally { this.busy.set(false); }
  }

  async withdraw() {
    const id = this.requestId()!;
    this.busy.set(true);
    try { await this.api.post(`/api/changes/${id}/withdraw`); this.s.say('سُحب الطلب.'); await this.open(id); }
    catch (e) { this.s.fail(e); } finally { this.busy.set(false); }
  }

  async exportXlsx() {
    const c = this.s.cycleId();
    try { await this.api.download(`/api/changes/export?cycleId=${c}${this.filter ? '&state=' + this.filter : ''}`, `سجل-تغيير-الأهداف.xlsx`); } catch (e) { this.s.fail(e); }
  }

  async download(a: { id: number; fileName: string }) {
    try { await this.api.download(`/api/changes/attachments/${a.id}`, a.fileName); } catch (e) { this.s.fail(e); }
  }
}
