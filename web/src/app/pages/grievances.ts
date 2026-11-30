import { Component, effect, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api } from '../core/api';
import { State, fmtDate } from '../core/state';

interface Row { id: number; cycleEmployeeId: number; state: string; originalRating: number; submittedAt: string; recommendation: string | null; proposedRating: number | null;
  decidedRating: number | null; decidedAt: string | null; minutesId: number | null; fullName: string; jobTitle: string; execDeptId: number | null; items: number; }
interface Overview {
  rows: Row[]; minutes: { id: number; state: string; submittedAt: string; approvedAt: string | null }[]; intakeEnd: string | null; minutesDue: string | null; committeeRole: string | null;
  committee: { userId: number; role: string; name: string }[]; can: { committee: boolean; minutes: boolean };
}
interface Detail {
  grievance: { id: number; cycleEmployeeId: number; state: string; originalRating: number; submittedAt: string; returnNote: string; referredAt: string | null; decidedRating: number | null;
    decidedAt: string | null; committeeView: string | null; recommendation: string | null; proposedRating: number | null; minutesId: number | null };
  employee: { fullName: string; employeeNo: string; jobTitle: string; managerName: string | null };
  items: { itemType: string; itemKey: number; title: string; justification: string; example: string }[];
  files: { id: number; fileName: string; sizeBytes: number }[];
  notes: { id: number; kind: string; noteDate: string; text: string; author: string }[] | null;
  result: { score: number | null; preliminary: number | null; calibratedRating: number | null; calibReason: string | null; finalRating: number | null } | null;
  committeeRole: string | null;
  can: { check: boolean; note: boolean; recommend: boolean; edit: boolean };
}
interface Minutes {
  id: number; state: string; submittedAt: string; approvedAt: string | null;
  content: { generatedAt: string; by: string; requests: { id: number; employee: string; items: string[]; originalRating: number; recommendation: string; proposedRating: number | null; view: string;
    impact: { unit: string; seats5: number; seats4: number; used5: number; used4: number; counted: boolean } | null }[] };
  can: { approve: boolean };
}

const ROLES: Record<string, string> = { chair: 'رئيس اللجنة', secretary: 'أمين اللجنة', member: 'عضو' };
const KINDS: Record<string, string> = { meeting: 'اجتماع', interview: 'مقابلة', note: 'ملاحظة' };
const TYPES: Record<string, string> = { goal: 'هدف', standard: 'معيار', competency: 'جدارة' };
const BADGE: Record<string, string> = { submitted: 'warn', returned: 'warn', referred: 'info', recommended: 'lock', in_minutes: 'lock', accepted: 'ok', rejected: '' };

/** التظلمات (PR-09، US-31 إلى US-34): التحقق والإحالة، ودراسة اللجنة بلا تعارض، والمحضر واعتماده. */
@Component({
  selector: 'app-grievances',
  imports: [FormsModule],
  template: `
@if (minutesId()) {
  @if (m(); as m) {
    <section class="printable">
      <div class="page-head"><div><h1>محضر لجنة التظلمات #{{ m.id }}</h1>
        <p class="sub">أعدّه {{ m.content.by }} في {{ date(m.submittedAt) }}@if (m.approvedAt) { · اعتمده الرئيس التنفيذي في {{ date(m.approvedAt) }} }</p></div>
        <div class="inline no-print"><button class="btn" (click)="print()">طباعة / PDF</button><button class="btn ghost" (click)="s.go('grievances')">رجوع</button></div></div>
      <article class="card">
        <div class="table-wrap"><table class="review"><thead><tr><th>الطلب</th><th>الموظف</th><th>العناصر</th><th>النتيجة الحالية</th><th>التوصية</th><th>المرئيات</th><th>الأثر على المقاعد (<bdi>BR-GRV-05</bdi>)</th></tr></thead>
          <tbody>@for (r of m.content.requests; track r.id) {
            <tr><td>#{{ r.id }}</td><td>{{ r.employee }}</td><td>{{ r.items.join('، ') }}</td><td>{{ r.originalRating }}</td>
              <td>{{ r.recommendation === 'accept' ? 'قبول — تعديل إلى ' + r.proposedRating : 'رفض' }}</td><td>{{ r.view }}</td>
              <td>@if (r.impact; as i) { {{ i.unit }}: (5) {{ i.used5 }}/{{ i.seats5 }} · (4) {{ i.used4 }}/{{ i.seats4 }}@if (i.used5 > i.seats5 || i.used4 > i.seats4) { <span class="badge warn">تجاوز</span> } } @else { — }</td></tr>
          }</tbody></table></div>
      </article>
      @if (m.can.approve) { <div class="no-print"><button class="btn primary" (click)="approveMinutes(m.id)" [disabled]="busy()">اعتماد المحضر وإبلاغ القرارات</button></div> }
    </section>
  }
} @else if (grievanceId()) {
  @if (d(); as d) {
    <section>
      <div class="page-head"><div><h1>طلب التظلم #{{ d.grievance.id }} — {{ d.employee.fullName }}</h1>
        <p class="sub">{{ d.employee.jobTitle }} · المدير المباشر: {{ d.employee.managerName || '—' }} · قُدّم في {{ date(d.grievance.submittedAt) }} · النتيجة محل التظلم {{ d.grievance.originalRating }}</p></div>
        <span class="badge {{ badge(d.grievance.state) }}">{{ s.stageStateName('grievance', d.grievance.state) }}</span></div>

      <article class="card">
        <header><h2>العناصر محل التظلم</h2></header>
        @for (i of d.items; track $index) {
          <div class="note-block"><b>{{ types[i.itemType] }}: {{ i.title }}</b><p>{{ i.justification }}</p>@if (i.example) { <p class="muted">مثال: {{ i.example }}</p> }</div>
        }
        @if (d.files.length) { <div class="chips">@for (f of d.files; track f.id) { <button class="btn sm ghost" (click)="file(f)">{{ f.fileName }}</button> }</div> }
        @if (d.grievance.returnNote) { <p class="muted">ملاحظة الإعادة: {{ d.grievance.returnNote }}</p> }
      </article>

      @if (d.result; as r) {
        <article class="card"><header><h2>النتيجة الحالية</h2></header>
          <p>الدرجة {{ r.score !== null ? (r.score * 100).toFixed(2) + '%' : '—' }} · التقييم الأولي {{ r.preliminary ?? '—' }} · بعد المعايرة {{ r.calibratedRating ?? '—' }}@if (r.calibReason) { ({{ r.calibReason }}) } · النهائي {{ r.finalRating ?? '—' }}</p>
        </article>
      }

      @if (d.can.check) {
        <article class="card"><header><h2>التحقق من اكتمال الطلب (<bdi>US-32</bdi>)</h2></header>
          <label class="field">ملاحظة (إلزامية عند الإعادة)<textarea rows="2" [(ngModel)]="checkNote"></textarea></label>
          <div class="inline"><button class="btn primary" (click)="check('refer')" [disabled]="busy()">إحالة للجنة</button><button class="btn" (click)="check('return')" [disabled]="busy()">إعادة للموظف للاستكمال</button></div>
        </article>
      }

      @if (d.notes) {
        <article class="card"><header><h2>دراسة اللجنة</h2></header>
          @if (d.notes.length) { <ul class="timeline">@for (n of d.notes; track n.id) { <li><b>{{ kinds[n.kind] }} — {{ date(n.noteDate) }}</b><span>{{ n.text }} · {{ n.author }}</span></li> }</ul> }
          @else { <p class="muted">لا اجتماعات أو مقابلات مسجلة.</p> }
          @if (d.can.note) {
            <div class="grid3">
              <label class="field">النوع<select [(ngModel)]="noteKind"><option value="meeting">اجتماع</option><option value="interview">مقابلة</option><option value="note">ملاحظة</option></select></label>
              <label class="field">التاريخ<input type="date" [(ngModel)]="noteDate"></label>
            </div>
            <label class="field">النص<textarea rows="2" [(ngModel)]="noteText"></textarea></label>
            <div><button class="btn" (click)="addNote()" [disabled]="busy()">تسجيل</button></div>
          }
          @if (d.grievance.recommendation) { <p><b>التوصية:</b> {{ d.grievance.recommendation === 'accept' ? 'قبول وتعديل النتيجة إلى ' + d.grievance.proposedRating : 'رفض' }} — {{ d.grievance.committeeView }}</p> }
          @if (d.can.recommend) {
            <div class="grid3">
              <label class="field">التوصية<select [(ngModel)]="rec"><option value="accept">قبول</option><option value="reject">رفض</option></select></label>
              @if (rec === 'accept') { <label class="field">التقييم المقترح<select [(ngModel)]="proposed">@for (l of [1,2,3,4,5]; track l) { <option [ngValue]="l">{{ l }}</option> }</select></label> }
            </div>
            <label class="field">مرئيات اللجنة<textarea rows="3" [(ngModel)]="view"></textarea></label>
            <div><button class="btn primary" (click)="recommend()" [disabled]="busy()">حفظ التوصية</button></div>
          }
        </article>
      }
      @if (d.grievance.decidedAt) { <article class="card"><p><b>القرار:</b> {{ d.grievance.state === 'accepted' ? 'قُبل التظلم وعُدّلت النتيجة إلى ' + d.grievance.decidedRating : 'رُفض التظلم' }} في {{ date(d.grievance.decidedAt) }}</p></article> }
      <div><button class="btn ghost" (click)="s.go('grievances')">رجوع للقائمة</button></div>
    </section>
  }
} @else {
  <section>
    <div class="page-head"><div><h1>التظلمات</h1>
      <p class="sub">مهلة التقديم 30 يوم عمل من الإبلاغ بالنتيجة، ويُستبعد من النظر المدير المباشر ومديره (<bdi>BR-ROL-04</bdi>). يُرفع المحضر للرئيس التنفيذي خلال 5 أيام عمل من انتهاء المهلة.</p></div></div>
    @if (o(); as o) {
      <div class="tiles">
        <div class="tile"><span class="tile-value">{{ o.rows.length }}</span><span class="tile-label">طلبات ظاهرة لك</span></div>
        <div class="tile"><span class="tile-value">{{ count(o, 'submitted') }}</span><span class="tile-label">بانتظار التحقق</span></div>
        <div class="tile"><span class="tile-value">{{ count(o, 'referred') + count(o, 'recommended') }}</span><span class="tile-label">لدى اللجنة</span></div>
        <div class="tile"><span class="tile-value green">{{ count(o, 'accepted') }} / {{ count(o, 'accepted') + count(o, 'rejected') }}</span><span class="tile-label">مقبولة من المبتوت فيها</span></div>
        <div class="tile"><span class="tile-value">{{ o.intakeEnd ? date(o.intakeEnd) : '—' }}</span><span class="tile-label">نهاية مهلة التقديم</span></div>
        <div class="tile"><span class="tile-value">{{ o.minutesDue ? date(o.minutesDue) : '—' }}</span><span class="tile-label">موعد رفع المحضر</span></div>
      </div>

      <article class="card">
        <header class="row-head"><h2>اللجنة</h2>@if (o.committeeRole) { <span class="badge info">دورك: {{ roles[o.committeeRole] }}</span> }</header>
        @if (o.can.committee) {
          @for (t of team; track $index; let i = $index) {
            <div class="inline">
              <select [(ngModel)]="t.userId"><option [ngValue]="0">اختر…</option>@for (u of users(); track u.id) { <option [ngValue]="u.id">{{ u.name }}</option> }</select>
              <select [(ngModel)]="t.role"><option value="chair">رئيس اللجنة</option><option value="secretary">أمين اللجنة</option><option value="member">عضو</option></select>
              <button class="btn sm" (click)="team.splice(i, 1)">حذف</button>
            </div>
          }
          <div class="inline"><button class="btn sm ghost" (click)="team.push({ userId: 0, role: 'member' })">إضافة عضو</button><button class="btn sm" (click)="saveCommittee()" [disabled]="busy()">حفظ اللجنة</button></div>
        } @else {
          <ul class="timeline">@for (c of o.committee; track c.userId) { <li><b>{{ c.name }}</b><span>{{ roles[c.role] }}</span></li> } @empty { <li>لم تُشكَّل اللجنة بعد.</li> }</ul>
        }
      </article>

      <article class="card">
        <header class="row-head"><h2>الطلبات</h2>@if (o.can.minutes) { <button class="btn primary sm" (click)="generateMinutes()" [disabled]="busy()">توليد المحضر من التوصيات</button> }</header>
        <div class="table-wrap"><table><thead><tr><th>#</th><th>الموظف</th><th>الإدارة التنفيذية</th><th>العناصر</th><th>النتيجة</th><th>الحالة</th><th>تاريخ التقديم</th></tr></thead>
          <tbody>@for (r of o.rows; track r.id) {
            <tr class="click" (click)="s.go('grievances', r.id)"><td>{{ r.id }}</td><td>{{ r.fullName }}<div class="muted">{{ r.jobTitle }}</div></td><td>{{ s.execName(r.execDeptId) }}</td><td>{{ r.items }}</td>
              <td>{{ r.originalRating }}@if (r.decidedRating && r.decidedRating !== r.originalRating) { ← {{ r.decidedRating }} }</td>
              <td><span class="badge {{ badge(r.state) }}">{{ s.stageStateName('grievance', r.state) }}</span></td><td>{{ date(r.submittedAt) }}</td></tr>
          } @empty { <tr><td colspan="7" class="muted">لا طلبات.</td></tr> }</tbody></table></div>
      </article>

      @if (o.minutes.length) {
        <article class="card"><header><h2>المحاضر</h2></header>
          <ul class="timeline">@for (x of o.minutes; track x.id) { <li class="click" (click)="openMinutes(x.id)"><b>محضر #{{ x.id }} — {{ x.state === 'approved' ? 'معتمد' : 'بانتظار الرئيس التنفيذي' }}</b><span>{{ date(x.submittedAt) }}</span></li> }</ul>
        </article>
      }
    }
  </section>
}`,
})
export class GrievancesPage {
  readonly s = inject(State);
  private api = inject(Api);
  readonly grievanceId = input<number | null>(null);
  readonly minutesId = signal<number | null>(null);
  readonly o = signal<Overview | null>(null);
  readonly d = signal<Detail | null>(null);
  readonly m = signal<Minutes | null>(null);
  readonly users = signal<{ id: number; name: string }[]>([]);
  readonly busy = signal(false);
  readonly date = fmtDate;
  readonly roles = ROLES; readonly kinds = KINDS; readonly types = TYPES;
  team: { userId: number; role: string }[] = [];
  checkNote = ''; noteKind = 'meeting'; noteDate = new Date().toISOString().slice(0, 10); noteText = '';
  rec = 'reject'; proposed = 3; view = '';

  constructor() {
    effect(() => {
      const id = this.grievanceId();
      if (!this.s.cycleId()) return;
      this.minutesId.set(null);
      if (id) this.loadItem(id); else this.reload();
    });
  }

  badge(st: string) { return BADGE[st] ?? ''; }
  count(o: Overview, st: string) { return o.rows.filter(r => r.state === st).length; }

  async reload() {
    try {
      const o = await this.api.get<Overview>(`/api/grievances/${this.s.cycleId()}`);
      this.team = o.committee.map(c => ({ userId: c.userId, role: c.role }));
      if (o.can.committee && !this.users().length) this.users.set(await this.api.get('/api/calibration/users'));
      this.o.set(o);
    } catch (e) { this.s.fail(e); }
  }
  async loadItem(id: number) {
    try {
      const d = await this.api.get<Detail>(`/api/grievances/item/${id}`);
      this.proposed = d.grievance.proposedRating ?? Math.min(5, d.grievance.originalRating + 1);
      this.rec = d.grievance.recommendation ?? 'reject'; this.view = d.grievance.committeeView ?? '';
      this.d.set(d);
    } catch (e) { this.s.fail(e); }
  }
  async openMinutes(mid: number) {
    try { this.m.set(await this.api.get<Minutes>(`/api/grievances/minutes/${mid}`)); this.minutesId.set(mid); } catch (e) { this.s.fail(e); }
  }

  private async run(fn: () => Promise<unknown>, ok: string, after?: () => Promise<void>) {
    this.busy.set(true);
    try { await fn(); this.s.say(ok); await (after ? after() : this.grievanceId() ? this.loadItem(this.grievanceId()!) : this.reload()); }
    catch (e) { this.s.fail(e); } finally { this.busy.set(false); }
  }
  saveCommittee() { return this.run(() => this.api.put(`/api/grievances/${this.s.cycleId()}/committee`, { members: this.team.filter(t => t.userId) }), 'حُفظت اللجنة.'); }
  check(decision: string) { return this.run(() => this.api.post(`/api/grievances/item/${this.grievanceId()}/check`, { decision, note: this.checkNote }), decision === 'refer' ? 'أُحيل الطلب للجنة.' : 'أُعيد الطلب للموظف.'); }
  addNote() { return this.run(() => this.api.post(`/api/grievances/item/${this.grievanceId()}/notes`, { kind: this.noteKind, date: this.noteDate, text: this.noteText }).then(() => this.noteText = ''), 'سُجّلت.'); }
  recommend() { return this.run(() => this.api.post(`/api/grievances/item/${this.grievanceId()}/recommend`, { recommendation: this.rec, proposedRating: this.rec === 'accept' ? this.proposed : null, view: this.view }), 'حُفظت التوصية.'); }
  async generateMinutes() {
    this.busy.set(true);
    try { const r = await this.api.post<{ id: number }>(`/api/grievances/${this.s.cycleId()}/minutes`); this.s.say('رُفع المحضر للرئيس التنفيذي.'); await this.openMinutes(r.id); }
    catch (e) { this.s.fail(e); } finally { this.busy.set(false); }
  }
  approveMinutes(mid: number) {
    if (!confirm('اعتماد المحضر يعدّل النتائج النهائية للطلبات المقبولة ويبلغ الموظفين ومدراءهم. هل تتابع؟')) return;
    return this.run(() => this.api.post(`/api/grievances/minutes/${mid}/approve`), 'اعتُمد المحضر وأُبلغت القرارات.', () => this.openMinutes(mid));
  }
  async file(f: { id: number; fileName: string }) { try { await this.api.download(`/api/grievances/attachments/${f.id}`, f.fileName); } catch (e) { this.s.fail(e); } }
  print() { window.print(); }
}
