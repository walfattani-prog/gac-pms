import { Component, effect, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api } from '../core/api';
import { State, fmtDate } from '../core/state';

interface Row {
  id: number; cycleEmployeeId: number; trigger: string; triggerRating: number; state: string; openedAt: string; closedAt: string | null; escalated: boolean;
  employeeName: string; jobTitle: string; execDeptName: string | null; managerName: string | null; lastSession: string | null; sessions: number; daysSinceLast: number;
}
interface Detail {
  file: { id: number; cycleEmployeeId: number; trigger: string; triggerRating: number; state: string; improvementAreas: string; improvementPlan: string;
    planApprovedAt: string | null; outcome: string | null; closedAt: string | null; closeReason: string; openedAt: string; escalated: boolean;
    escalatedAt: string | null; priorRating: number | null; action: string | null; actionNote: string; actionAt: string | null };
  employee: { fullName: string; employeeNo: string; jobTitle: string; managerName: string | null };
  sessions: { id: number; kind: string; sessionDate: string; notes: string; progress: string | null; createdAt: string; author: string; onBehalfOf: string | null }[];
  log: { id: number; action: string; toState: string; note: string; at: string; actor: string }[];
  planApprovedBy: string | null; hasFormal: boolean; followupsSinceApproval: number;
  can: { session: boolean; plan: boolean; submitPlan: boolean; decide: boolean; close: boolean; action: boolean };
}

const PROGRESS: Record<string, string> = { improving: 'تحسّن', no_change: 'لا تغيير', declining: 'تراجع' };
const BADGE: Record<string, string> = { open: 'warn', awaiting_plan_approval: 'lock', in_followup: 'info', closed: 'ok' };

/** متابعة الأداء المنخفض (PR-10، US-35، US-36): سرية بين المدير المباشر ومديره والموارد البشرية. */
@Component({
  selector: 'app-lowperf',
  imports: [FormsModule],
  template: `
@if (fileId()) {
  @if (d(); as d) {
  <section>
    <div class="page-head">
      <div><h1>ملف متابعة الأداء #{{ d.file.id }} — {{ d.employee.fullName }}</h1>
        <p class="sub">{{ d.employee.jobTitle }} · المدير المباشر: {{ d.employee.managerName || '—' }} · فُتح في {{ date(d.file.openedAt) }} بعد {{ d.file.trigger === 'midyear' ? 'تقدير مبدئي' : 'تقييم نهائي' }} {{ d.file.triggerRating }}</p></div>
      <span class="badge {{ badge(d.file.state) }}">{{ s.stageStateName('lowperf', d.file.state) }}</span>
    </div>
    @if (d.file.escalated) {
      <article class="card">
        <header><h2>تصعيد: أداء منخفض للدورة الثانية على التوالي (<bdi>BR-LOW-02</bdi>)</h2></header>
        <p>التقييم النهائي {{ d.file.triggerRating }} بعد {{ d.file.priorRating }} في الدورة السابقة · صُعّد في {{ date(d.file.escalatedAt) }}</p>
        @if (d.file.action) { <p><b>الإجراء:</b> {{ s.listName('esc_action', d.file.action) }} — {{ d.file.actionNote }} <span class="muted">({{ date(d.file.actionAt) }})</span></p> }
        @if (d.can.action) {
          <div class="grid2"><label class="field">الإجراء<select [(ngModel)]="escAction"><option value="">اختر…</option>@for (a of s.list('esc_action'); track a.code) { <option [value]="a.code">{{ a.name }}</option> }</select></label></div>
          <label class="field">المبرر ومرجع الاعتماد<textarea rows="2" [(ngModel)]="escNote"></textarea></label>
          <div><button class="btn primary" (click)="chooseAction()" [disabled]="busy() || !escAction || !escNote.trim()">تسجيل الإجراء</button></div>
        }
      </article>
    }
    <div class="issues soft"><b>ملف سري</b> بين المدير المباشر ومديره والموارد البشرية (<bdi>BR-LOW-03</bdi>)، ولا يظهر للموظف.</div>

    <div class="grid2">
      <article class="card">
        <header><h2>1. الجلسة الرسمية المفصلة</h2></header>
        @if (formal(d); as f) { <p style="white-space:pre-line">{{ f.notes }}</p><p class="muted">{{ f.author }} · {{ date(f.sessionDate) }}</p> }
        @else { <p class="muted">لم تُوثَّق بعد. تُشترط قبل خطة التحسين (<bdi>BR-MID-04</bdi>).</p> }
      </article>
      <article class="card">
        <header><h2>2. مناطق التحسين والخطة</h2></header>
        @if (d.can.plan) {
          <label class="field">مناطق التحسين<textarea rows="3" [(ngModel)]="areas"></textarea></label>
          <label class="field">خطة التحسين (تُدرج في خطة التطوير)<textarea rows="4" [(ngModel)]="plan"></textarea></label>
          <div class="inline">
            <button class="btn" (click)="savePlan(false)" [disabled]="busy()">حفظ</button>
            <button class="btn primary" (click)="savePlan(true)" [disabled]="busy() || !d.can.submitPlan">رفع لاعتماد مدير المدير</button>
          </div>
        } @else {
          <b>مناطق التحسين</b><p style="white-space:pre-line">{{ d.file.improvementAreas || '—' }}</p>
          <b>خطة التحسين</b><p style="white-space:pre-line">{{ d.file.improvementPlan || '—' }}</p>
          @if (d.file.planApprovedAt) { <p class="muted">اعتمدها {{ d.planApprovedBy }} في {{ date(d.file.planApprovedAt) }}</p> }
        }
        @if (d.can.decide) {
          <label class="field">ملاحظة (إلزامية للإعادة)<textarea rows="2" [(ngModel)]="note"></textarea></label>
          <div class="inline">
            <button class="btn primary" (click)="decide('approve')" [disabled]="busy()">اعتماد الخطة</button>
            <button class="btn" (click)="decide('return')" [disabled]="busy() || !note.trim()">إعادة للمدير</button>
          </div>
        }
      </article>
    </div>

    <article class="card">
      <header class="row-head"><h2>3. الجلسات</h2><span class="muted">{{ d.sessions.length }}</span></header>
      <ul class="timeline">
        @for (x of d.sessions; track x.id) {
          <li><b>{{ x.kind === 'formal' ? 'جلسة رسمية مفصلة' : 'جلسة متابعة' }}@if (x.progress) { — {{ progress(x.progress) }} }</b><span style="white-space:pre-line">{{ x.notes }}</span>
            <span class="muted">{{ date(x.sessionDate) }} · {{ x.author }}@if (x.onBehalfOf) { نيابةً عن {{ x.onBehalfOf }} }</span></li>
        } @empty { <li class="muted">لا جلسات بعد.</li> }
      </ul>
      @if (d.can.session) {
        <div class="grid3">
          <label class="field">نوع الجلسة<select [(ngModel)]="kind" [disabled]="!d.hasFormal">
            <option value="formal">جلسة رسمية مفصلة</option><option value="followup">جلسة متابعة</option></select></label>
          <label class="field">تاريخ الجلسة<input type="date" [(ngModel)]="sessionDate"></label>
          @if (kind === 'followup') {
            <label class="field">التقدم<select [(ngModel)]="sessionProgress"><option value="">اختر…</option>
              <option value="improving">تحسّن</option><option value="no_change">لا تغيير</option><option value="declining">تراجع</option></select></label>
          }
        </div>
        <label class="field">محضر الجلسة<textarea rows="3" [(ngModel)]="sessionNotes"></textarea></label>
        <div><button class="btn" (click)="addSession()" [disabled]="busy() || !sessionNotes.trim() || !sessionDate">توثيق الجلسة</button></div>
      }
    </article>

    @if (d.file.state === 'closed') {
      <article class="card"><header><h2>الإغلاق</h2></header>
        <p>{{ d.file.outcome === 'improved' ? 'تحسّن الأداء' : 'أخرى' }} — {{ d.file.closeReason }}</p><p class="muted">{{ date(d.file.closedAt) }}</p></article>
    } @else if (d.can.close) {
      <article class="card"><header><h2>إغلاق الملف</h2></header>
        <div class="grid2">
          <label class="field">النتيجة<select [(ngModel)]="outcome"><option value="improved">تحسّن الأداء</option><option value="other">أخرى</option></select></label>
        </div>
        <label class="field">سبب الإغلاق<textarea rows="2" [(ngModel)]="closeReason"></textarea></label>
        <div><button class="btn" (click)="close()" [disabled]="busy() || !closeReason.trim()">إغلاق الملف</button></div>
      </article>
    }

    <div class="actions-bar"><span class="grow"></span>
      <button class="btn" (click)="s.go('plan', d.file.cycleEmployeeId)">نموذج الموظف</button>
      <button class="btn ghost" (click)="s.go('lowperf')">كل الملفات</button>
    </div>
  </section>
  } @else if (err()) { <p class="form-error">{{ err() }}</p> } @else { <p class="empty">جارٍ التحميل…</p> }
} @else {
<section>
  <div class="page-head"><div><h1>متابعة الأداء المنخفض</h1>
    <p class="sub">يُفتح الملف آلياً عند تقدير مبدئي أو نهائي 1 أو 2 (<bdi>BR-LOW-01</bdi>)، ويُذكَّر المدير شهرياً إذا لم تُسجَّل جلسة. الملفات سرية بين المدير ومديره والموارد البشرية.</p></div></div>
  <div class="tiles">
    <div class="tile"><span class="tile-value gold">{{ count('open') }}</span><span class="tile-label">بانتظار الجلسة والخطة</span></div>
    <div class="tile"><span class="tile-value">{{ count('awaiting_plan_approval') }}</span><span class="tile-label">خطة بانتظار الاعتماد</span></div>
    <div class="tile"><span class="tile-value blue">{{ count('in_followup') }}</span><span class="tile-label">قيد المتابعة</span></div>
    <div class="tile"><span class="tile-value red">{{ overdue() }}</span><span class="tile-label">بلا جلسة منذ 30 يوماً</span></div>
    <div class="tile"><span class="tile-value green">{{ count('closed') }}</span><span class="tile-label">مغلقة</span></div>
  </div>
  <article class="card table-card">
    <div class="table-wrap"><table>
      <thead><tr><th>#</th><th>الموظف</th><th>الإدارة</th><th>المدير</th><th>المحفز</th><th>الحالة</th><th>الجلسات</th><th>آخر جلسة</th><th></th></tr></thead>
      <tbody>
        @for (r of rows(); track r.id) {
          <tr>
            <td>{{ r.id }}</td>
            <td><b>{{ r.employeeName }}</b> <span class="muted">{{ r.jobTitle }}</span></td>
            <td>{{ r.execDeptName }}</td><td>{{ r.managerName }}</td>
            <td>{{ r.trigger === 'midyear' ? 'نصف سنوي' : 'نهائي' }} {{ r.triggerRating }}</td>
            <td><span class="badge {{ badge(r.state) }}">{{ s.stageStateName('lowperf', r.state) }}</span></td>
            <td>{{ r.sessions }}</td>
            <td [class.late]="r.state !== 'closed' && r.daysSinceLast >= 30">{{ r.lastSession ? date(r.lastSession) : '—' }}</td>
            <td class="tools"><button class="btn sm" (click)="s.go('lowperf', r.id)">فتح</button></td>
          </tr>
        } @empty { <tr><td colspan="9" class="empty">لا ملفات.</td></tr> }
      </tbody>
    </table></div>
  </article>
</section>
}
`,
})
export class LowPerfPage {
  readonly fileId = input<number | null>(null);
  readonly s = inject(State);
  private api = inject(Api);
  readonly rows = signal<Row[]>([]);
  readonly d = signal<Detail | null>(null);
  readonly err = signal('');
  readonly busy = signal(false);
  readonly date = fmtDate;
  areas = ''; plan = ''; note = '';
  kind = 'formal'; sessionDate = ''; sessionNotes = ''; sessionProgress = '';
  outcome = 'improved'; closeReason = '';
  escAction = ''; escNote = '';

  constructor() {
    effect(() => {
      const id = this.fileId();
      const c = this.s.cycleId();
      if (id) this.open(id); else if (c) this.api.get<Row[]>(`/api/lowperf?cycleId=${c}`).then(r => this.rows.set(r)).catch(e => this.s.fail(e));
    });
  }

  badge(st: string) { return BADGE[st] ?? ''; }
  progress(p: string) { return PROGRESS[p] ?? p; }
  count(st: string) { return this.rows().filter(r => r.state === st).length; }
  overdue() { return this.rows().filter(r => r.state !== 'closed' && r.daysSinceLast >= 30).length; }
  formal(d: Detail) { return d.sessions.find(x => x.kind === 'formal') ?? null; }

  async open(id: number) {
    try {
      const d = await this.api.get<Detail>(`/api/lowperf/${id}`);
      this.areas = d.file.improvementAreas; this.plan = d.file.improvementPlan; this.note = '';
      this.kind = d.hasFormal ? 'followup' : 'formal'; this.sessionDate = ''; this.sessionNotes = ''; this.sessionProgress = '';
      this.closeReason = '';
      this.d.set(d);
    } catch (e) { this.err.set(e instanceof Error ? e.message : 'تعذّر فتح الملف.'); }
  }

  private async run(fn: () => Promise<unknown>, ok: string) {
    const id = this.fileId()!;
    this.busy.set(true);
    try { await fn(); this.s.say(ok); await this.open(id); } catch (e) { this.s.fail(e); } finally { this.busy.set(false); }
  }

  addSession() {
    return this.run(() => this.api.post(`/api/lowperf/${this.fileId()}/sessions`, { kind: this.kind, sessionDate: this.sessionDate, notes: this.sessionNotes, progress: this.sessionProgress || null }), 'وُثّقت الجلسة.');
  }
  savePlan(submit: boolean) {
    return this.run(() => this.api.put(`/api/lowperf/${this.fileId()}/plan`, { improvementAreas: this.areas, improvementPlan: this.plan, submit }), submit ? 'رُفعت الخطة لاعتماد مدير المدير.' : 'حُفظت الخطة.');
  }
  decide(decision: 'approve' | 'return') {
    return this.run(() => this.api.post(`/api/lowperf/${this.fileId()}/decide`, { decision, note: this.note }), decision === 'approve' ? 'اعتُمدت الخطة.' : 'أُعيدت الخطة للمدير.');
  }
  chooseAction() { return this.run(() => this.api.post(`/api/lowperf/${this.fileId()}/action`, { action: this.escAction, note: this.escNote }), 'سُجّل الإجراء.'); }
  close() {
    return this.run(() => this.api.post(`/api/lowperf/${this.fileId()}/close`, { outcome: this.outcome, reason: this.closeReason }), 'أُغلق الملف.');
  }
}
