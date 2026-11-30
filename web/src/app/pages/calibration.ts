import { Component, effect, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api, ApiError, Issue } from '../core/api';
import { State, fmtDate } from '../core/state';

interface Seats { n: number; seats4: number; seats5: number; frac4: number; frac5: number; used4: number; used5: number; low: number; lowLimit: number; }
interface Model { max5Pct: number; max4Pct: number; max12Pct: number; justification: string; state: string; }
interface Dist { rating: number; count: number; }
interface UnitSummary {
  id: number; name: string; state: string; extra4: number; extra5: number; keys: string[]; members: number; seats: Seats; pending: number;
  before: Dist[]; after: Dist[]; team: { userId: number; role: string; name: string; isHr: boolean }[]; mine: boolean;
}
interface Overview { model: Model; units: UnitSummary[]; pool: { pool4: number; pool5: number; used4: number; used5: number }; unassigned: { id: number; fullName: string }[]; released: boolean; }
interface UnitMember {
  id: number; employeeNo: string; fullName: string; jobTitle: string; execDeptId: number | null; managerName: string; counted: boolean; specialCase: string | null;
  score: number | null; calcRating: number | null; rating: number | null; capReason: string | null; calibratedRating: number | null; calibReason: string | null; calibCriterion: string | null;
  effective: number | null; yearendState: string | null; candidate: boolean; justifications: { itemType: string; rating: number | null; justification: string }[];
}
interface UnitDetail {
  unit: { id: number; cycleId: number; name: string; state: string; extra4: number; extra5: number; startedAt: string | null; closedAt: string | null; minutes: Minutes | null };
  model: Model; seats: Seats; team: { userId: number; role: string; name: string; isHr: boolean }[]; deptSeats: { execDeptId: number; seats4: number; seats5: number; justification: string }[];
  members: UnitMember[]; before: Dist[]; after: Dist[];
  can: { rate: boolean; start: boolean; close: boolean; reopen: boolean; team: boolean; deptSeats: boolean };
}
interface Minutes {
  unit: string; closedAt: string; closedBy: string; attendees: { name: string; role: string }[]; seats: Seats; before: Dist[]; after: Dist[];
  changes: { employeeNo: string; fullName: string; preliminary: number; calibrated: number; reason: string; criterion: string; counted: boolean }[]; notes: string;
}
interface UserOpt { id: number; name: string; jobTitle: string | null; isHr: boolean; }

const UNIT_BADGE: Record<string, string> = { draft: '', in_session: 'lock', closed: 'ok' };
const ROLE: Record<string, string> = { chair: 'رئيس الفريق', member: 'عضو', hr: 'ممثل الموارد البشرية' };

/** المعايرة (PR-07): النموذج والوحدات والمقاعد، وجلسة معايرة الوحدة ومحضرها. */
@Component({
  selector: 'app-calibration',
  imports: [FormsModule],
  template: `
@if (unitId()) {
  @if (d(); as d) {
  <section>
    <div class="page-head">
      <div><h1>معايرة وحدة: {{ d.unit.name }}</h1>
        <p class="sub">المرشحون لـ(4-5) و(1-2) بنتائجهم ومبرراتهم، والتعديل على التقييم النهائي بسبب ومعيار مفاضلة، ويبقى التقييم الأولي (<bdi>BR-CAB-06</bdi>).</p></div>
      <span class="badge {{ unitBadge(d.unit.state) }}">{{ s.stageStateName('calunit', d.unit.state) }}</span>
    </div>
    @if (issues().length) { <div class="issues" role="alert">@for (i of issues(); track $index) { <div><b>{{ i.rule }}</b>{{ i.message }}</div> }</div> }
    <div class="tiles">
      <div class="tile"><span class="tile-value">{{ d.seats.n }}</span><span class="tile-label">العدد المرجعي (المشمولون بالتصنيف)</span></div>
      <div class="tile"><span class="tile-value" [class.red]="d.seats.used5 > d.seats.seats5" [class.green]="d.seats.used5 <= d.seats.seats5">{{ d.seats.used5 }} / {{ d.seats.seats5 }}</span><span class="tile-label">مقاعد (5) — {{ d.model.max5Pct }}%</span></div>
      <div class="tile"><span class="tile-value" [class.red]="d.seats.used4 > d.seats.seats4" [class.green]="d.seats.used4 <= d.seats.seats4">{{ d.seats.used4 }} / {{ d.seats.seats4 }}</span><span class="tile-label">مقاعد (4) — {{ d.model.max4Pct }}%</span></div>
      <div class="tile"><span class="tile-value" [class.gold]="d.seats.low > d.seats.lowLimit">{{ d.seats.low }}</span><span class="tile-label">(1-2) معاً · المرن {{ d.seats.lowLimit.toFixed(1) }}</span></div>
    </div>

    <article class="card table-card">
      <header class="row-head" style="padding:14px 18px"><h2>المرشحون والتقييمات</h2><span class="muted">مرتبة بالنتيجة</span></header>
      <div class="table-wrap"><table>
        <thead><tr><th>الموظف</th><th>F</th><th>الأولي</th><th>بعد المعايرة</th><th>المبررات</th>@if (d.can.rate) { <th>التعديل</th> }</tr></thead>
        <tbody>@for (m of d.members; track m.id) {
          <tr [class.cand]="m.candidate">
            <td><b>{{ m.fullName }}</b> <span class="muted">{{ m.employeeNo }}</span><br><span class="muted">{{ m.jobTitle }} · {{ m.managerName }}</span>
              @if (!m.counted) { <br><span class="badge">لا يُحتسب من المقاعد{{ m.specialCase ? ' · ' + m.specialCase : '' }}</span> }
              @if (m.capReason) { <br><span class="hint">{{ m.capReason }}</span> }</td>
            <td class="num-cell">{{ m.score === null ? '—' : (m.score * 100).toFixed(2) + '%' }}</td>
            <td>{{ m.rating ?? '—' }}</td>
            <td>@if (m.calibratedRating !== null) { <b>{{ m.calibratedRating }}</b><br><span class="hint">{{ m.calibReason }} · {{ s.listName('tiebreak', m.calibCriterion) }}</span> } @else { — }</td>
            <td class="just">@for (j of m.justifications; track $index) { <div><span class="muted">{{ j.itemType === 'goal' ? 'هدف' : j.itemType === 'standard' ? 'معيار' : 'بند' }} {{ j.rating ?? '' }}:</span> {{ j.justification }}</div> }</td>
            @if (d.can.rate) {
              <td class="rate-cell">
                <select [(ngModel)]="edit[m.id].rating"><option [ngValue]="null">—</option>@for (l of [1,2,3,4,5]; track l) { <option [ngValue]="l">{{ l }}</option> }</select>
                <select [(ngModel)]="edit[m.id].criterion"><option value="">المعيار…</option>@for (c of s.list('tiebreak'); track c.code) { <option [value]="c.code">{{ c.name }}</option> }</select>
                <input [(ngModel)]="edit[m.id].reason" placeholder="السبب">
                <button class="btn sm" (click)="rate(m)" [disabled]="busy() || edit[m.id].rating === null">حفظ</button>
              </td>
            }
          </tr>
        }</tbody>
      </table></div>
    </article>

    <div class="grid2">
      <article class="card">
        <header><h2>التوزيع قبل المعايرة وبعدها</h2></header>
        <div class="table-wrap"><table class="review"><thead><tr><th>التقييم</th><th>قبل</th><th>بعد</th></tr></thead>
          <tbody>@for (b of d.before; track b.rating; let i = $index) { <tr><td>{{ b.rating }} — {{ finalName(b.rating) }}</td><td>{{ b.count }}</td><td>{{ d.after[i].count }}</td></tr> }</tbody></table></div>
      </article>
      <article class="card">
        <header><h2>فريق المعايرة</h2></header>
        @if (d.can.team) {
          @for (t of team; track $index; let i = $index) {
            <div class="inline">
              <select [(ngModel)]="t.userId"><option [ngValue]="0">اختر…</option>@for (u of users(); track u.id) { <option [ngValue]="u.id">{{ u.name }}{{ u.isHr ? ' (الموارد البشرية)' : '' }}</option> }</select>
              <select [(ngModel)]="t.role"><option value="chair">رئيس الفريق</option><option value="member">عضو</option><option value="hr">ممثل الموارد البشرية</option></select>
              <button class="btn sm" (click)="team.splice(i, 1)">حذف</button>
            </div>
          }
          <div class="inline"><button class="btn sm ghost" (click)="team.push({ userId: 0, role: 'member' })">إضافة عضو</button><button class="btn sm" (click)="saveTeam()" [disabled]="busy()">حفظ الفريق</button></div>
        } @else {
          <ul class="timeline">@for (t of d.team; track t.userId) { <li><b>{{ t.name }}</b><span>{{ role(t.role) }}</span></li> }</ul>
        }
        @if (d.unit.state === 'in_session' && d.can.close) {
          <h3 class="sub-h">إغلاق المعايرة وتوثيق المحضر</h3>
          <div class="chips">@for (t of d.team; track t.userId) { <label class="check chip"><input type="checkbox" [checked]="attend.has(t.userId)" (change)="toggleAttend(t.userId)">{{ t.name }}</label> }</div>
          <label class="field">ملاحظات المحضر<textarea rows="2" [(ngModel)]="notes"></textarea></label>
          <div><button class="btn primary" (click)="close()" [disabled]="busy()">إغلاق المعايرة</button></div>
        }
        <div class="inline">
          @if (d.can.start) { <button class="btn primary" (click)="start()" [disabled]="busy()">بدء المعايرة</button> }
          @if (d.can.reopen) { <button class="btn" (click)="reopen()">إعادة الفتح</button> }
        </div>
      </article>
    </div>

    @if (d.can.deptSeats || d.deptSeats.length) {
      <article class="card">
        <header><h2>توزيع المقاعد على الإدارات (<bdi>US-24</bdi>)</h2></header>
        @for (r of deptSeats; track $index; let i = $index) {
          <div class="grid3">
            <label class="field">الإدارة التنفيذية<select [(ngModel)]="r.execDeptId" [disabled]="!d.can.deptSeats">@for (e of s.boot()?.execDepts ?? []; track e.id) { <option [ngValue]="e.id">{{ e.shortName }}</option> }</select></label>
            <label class="field">مقاعد (5)<input type="number" min="0" [(ngModel)]="r.seats5" [disabled]="!d.can.deptSeats"></label>
            <label class="field">مقاعد (4)<input type="number" min="0" [(ngModel)]="r.seats4" [disabled]="!d.can.deptSeats"></label>
          </div>
          <label class="field">المبرر<input [(ngModel)]="r.justification" [disabled]="!d.can.deptSeats"></label>
        }
        @if (d.can.deptSeats) { <div class="inline"><button class="btn sm ghost" (click)="deptSeats.push({ execDeptId: s.boot()!.execDepts[0].id, seats4: 0, seats5: 0, justification: '' })">إضافة إدارة</button><button class="btn sm" (click)="saveDeptSeats()">حفظ التوزيع</button></div> }
      </article>
    }

    @if (d.unit.minutes; as mn) {
      <article class="card">
        <header><h2>محضر المعايرة (<bdi>BR-CAB-07</bdi>)</h2></header>
        <p class="muted">أُغلقت في {{ date(mn.closedAt) }} بواسطة {{ mn.closedBy }}. الحضور: @for (a of mn.attendees; track $index) { {{ a.name }} ({{ role(a.role) }})@if (!$last) {، } }</p>
        <div class="table-wrap"><table class="review"><thead><tr><th>الموظف</th><th>الأولي</th><th>بعد المعايرة</th><th>السبب</th><th>المعيار</th></tr></thead>
          <tbody>@for (c of mn.changes; track c.employeeNo) { <tr><td>{{ c.fullName }} <span class="muted">{{ c.employeeNo }}</span></td><td>{{ c.preliminary }}</td><td>{{ c.calibrated }}</td><td>{{ c.reason }}</td><td>{{ c.criterion }}</td></tr> }
          @empty { <tr><td colspan="5" class="empty">لا تغييرات.</td></tr> }</tbody></table></div>
        @if (mn.notes) { <p>{{ mn.notes }}</p> }
      </article>
    }
    <div class="actions-bar"><span class="grow"></span><button class="btn ghost" (click)="s.go('calibration')">كل الوحدات</button></div>
  </section>
  } @else if (err()) { <p class="form-error">{{ err() }}</p> } @else { <p class="empty">جارٍ التحميل…</p> }
} @else {
<section>
  <div class="page-head"><div><h1>المعايرة</h1>
    <p class="sub">التصنيف الإجباري على المشمولين فقط (<bdi>BR-CAB-01</bdi>)، والمقاعد بالتقريب للأسفل والكسور مقاعد شاغرة للرئيس التنفيذي (<bdi>BR-CAB-04</bdi>).</p></div></div>
  @if (o(); as o) {
    <article class="card">
      <header class="row-head"><h2>نموذج التصنيف الإجباري</h2><span class="badge {{ o.model.state === 'approved' ? 'ok' : o.model.state === 'recommended' ? 'lock' : '' }}">{{ modelState(o.model.state) }}</span></header>
      <div class="grid3">
        <label class="field">(5) بحد أقصى %<input type="number" [(ngModel)]="model.max5Pct" [disabled]="!canModel()"></label>
        <label class="field">(4) بحد أقصى %<input type="number" [(ngModel)]="model.max4Pct" [disabled]="!canModel()"></label>
        <label class="field">(1-2) معاً حتى % (مرن)<input type="number" [(ngModel)]="model.max12Pct" [disabled]="!canModel()"></label>
      </div>
      <label class="field">المبررات: الأداء المؤسسي، والميزانية، والدوران الوظيفي<textarea rows="2" [(ngModel)]="model.justification" [disabled]="!canModel()"></textarea></label>
      <div class="inline">
        @if (canModel()) { <button class="btn" (click)="saveModel()" [disabled]="busy()">حفظ النموذج</button> }
        @if (s.has('deputy') && o.model.state === 'draft') { <button class="btn primary" (click)="modelOp('recommend')">التوصية بالنموذج</button> }
        @if (s.has('ceo') && o.model.state === 'recommended') { <button class="btn primary" (click)="modelOp('approve')">اعتماد النموذج</button> }
      </div>
    </article>

    <article class="card table-card">
      <header class="row-head" style="padding:14px 18px"><h2>وحدات المعايرة</h2>
        @if (s.has('specialist')) { <div class="inline"><button class="btn sm" (click)="generate()">إنشاء الوحدات آلياً</button><button class="btn sm ghost" (click)="createUnit()">وحدة بنطاق محدد</button></div> }</header>
      <div class="table-wrap"><table>
        <thead><tr><th>الوحدة</th><th>الحالة</th><th>العدد المرجعي</th><th>(5)</th><th>(4)</th><th>لم يُعتمد أولياً</th><th>الفريق</th><th></th></tr></thead>
        <tbody>@for (u of o.units; track u.id) {
          <tr>
            <td><b>{{ u.name }}</b><br><span class="muted">{{ u.keys.join('، ') }}</span>@if (u.seats.n < 10) { <br><span class="badge warn">أقل من 10 — يلزم الدمج</span> }</td>
            <td><span class="badge {{ unitBadge(u.state) }}">{{ s.stageStateName('calunit', u.state) }}</span></td>
            <td>{{ u.seats.n }} <span class="muted">من {{ u.members }}</span></td>
            <td [class.late]="u.seats.used5 > u.seats.seats5">{{ u.seats.used5 }} / {{ u.seats.seats5 }}@if (u.extra5) { <span class="muted"> (+{{ u.extra5 }})</span> }</td>
            <td [class.late]="u.seats.used4 > u.seats.seats4">{{ u.seats.used4 }} / {{ u.seats.seats4 }}@if (u.extra4) { <span class="muted"> (+{{ u.extra4 }})</span> }</td>
            <td>{{ u.pending }}</td>
            <td class="muted">@for (t of u.team; track t.userId) { {{ t.name }}@if (!$last) {، } }</td>
            <td class="tools">
              <button class="btn sm" (click)="s.go('calibration', u.id)">فتح</button>
              @if (s.has('specialist') && u.state === 'draft' && o.units.length > 1) { <button class="btn sm ghost" (click)="merge(u)">دمج</button> }
              @if (s.has('specialist') && u.state === 'draft') { <button class="btn sm ghost" (click)="remove(u)">حذف</button> }
            </td>
          </tr>
        } @empty { <tr><td colspan="8" class="empty">لا وحدات بعد.</td></tr> }</tbody>
      </table></div>
    </article>

    <article class="card">
      <header><h2>المقاعد الشاغرة تحت تصرف الرئيس التنفيذي (<bdi>US-26</bdi>)</h2></header>
      <p>(5): {{ o.pool.pool5 }} متاحة، وُزّع منها {{ o.pool.used5 }} · (4): {{ o.pool.pool4 }} متاحة، وُزّع منها {{ o.pool.used4 }}</p>
      @if (s.has('ceo') && !o.released) {
        @for (u of o.units; track u.id) {
          <div class="grid3"><b>{{ u.name }}</b>
            <label class="field">إضافي (5)<input type="number" min="0" [(ngModel)]="pool[u.id].extra5"></label>
            <label class="field">إضافي (4)<input type="number" min="0" [(ngModel)]="pool[u.id].extra4"></label></div>
        }
        <div><button class="btn" (click)="savePool()" [disabled]="busy()">حفظ التوزيع</button></div>
      }
    </article>
    @if (o.unassigned.length) { <div class="issues soft"><b>{{ o.unassigned.length }} موظفين غير مسندين لوحدة:</b> @for (x of o.unassigned; track x.id) { {{ x.fullName }}@if (!$last) {، } }</div> }
  }
</section>
}
`,
})
export class CalibrationPage {
  readonly unitId = input<number | null>(null);
  readonly s = inject(State);
  private api = inject(Api);
  readonly o = signal<Overview | null>(null);
  readonly d = signal<UnitDetail | null>(null);
  readonly users = signal<UserOpt[]>([]);
  readonly err = signal('');
  readonly busy = signal(false);
  readonly issues = signal<Issue[]>([]);
  readonly date = fmtDate;
  model: Model = { max5Pct: 20, max4Pct: 35, max12Pct: 10, justification: '', state: 'draft' };
  pool: Record<number, { extra4: number; extra5: number }> = {};
  edit: Record<number, { rating: number | null; criterion: string; reason: string }> = {};
  team: { userId: number; role: string }[] = [];
  deptSeats: { execDeptId: number; seats4: number; seats5: number; justification: string }[] = [];
  attend = new Set<number>();
  notes = '';

  constructor() {
    effect(() => {
      const id = this.unitId(); const c = this.s.cycleId();
      if (id) this.open(id); else if (c) this.reload();
    });
  }

  unitBadge(st: string) { return UNIT_BADGE[st] ?? ''; }
  role(r: string) { return ROLE[r] ?? r; }
  finalName(l: number) { return this.s.scale('final').find(x => x.level === l)?.name ?? ''; }
  modelState(st: string) { return { draft: 'مسودة', recommended: 'موصى به — بانتظار الرئيس التنفيذي', approved: 'معتمد' }[st] ?? st; }
  canModel() { return this.s.has('specialist') && !this.o()?.released && !(this.o()?.units ?? []).some(u => u.state !== 'draft'); }

  async reload() {
    try {
      const o = await this.api.get<Overview>(`/api/calibration/${this.s.cycleId()}`);
      this.model = { ...o.model };
      this.pool = Object.fromEntries(o.units.map(u => [u.id, { extra4: u.extra4, extra5: u.extra5 }]));
      this.o.set(o);
    } catch (e) { this.s.fail(e); }
  }

  async open(id: number) {
    try {
      const d = await this.api.get<UnitDetail>(`/api/calibration/units/${id}`);
      this.edit = Object.fromEntries(d.members.map(m => [m.id, { rating: m.calibratedRating ?? m.rating, criterion: m.calibCriterion ?? '', reason: m.calibReason ?? '' }]));
      this.team = d.team.map(t => ({ userId: t.userId, role: t.role }));
      this.deptSeats = d.deptSeats.map(x => ({ ...x }));
      this.attend = new Set(d.team.map(t => t.userId));
      if (d.can.team && !this.users().length) this.users.set(await this.api.get<UserOpt[]>('/api/calibration/users'));
      this.d.set(d);
    } catch (e) { this.err.set(e instanceof Error ? e.message : 'تعذّر فتح الوحدة.'); }
  }

  private async run(fn: () => Promise<unknown>, ok: string) {
    this.busy.set(true); this.issues.set([]);
    try { await fn(); this.s.say(ok); const id = this.unitId(); if (id) await this.open(id); else await this.reload(); }
    catch (e) { if (e instanceof ApiError && e.issues.length) this.issues.set(e.issues); this.s.fail(e); }
    finally { this.busy.set(false); }
  }

  saveModel() { return this.run(() => this.api.put(`/api/calibration/${this.s.cycleId()}/model`, this.model), 'حُفظ النموذج.'); }
  modelOp(op: string) { return this.run(() => this.api.post(`/api/calibration/${this.s.cycleId()}/model/${op}`), op === 'approve' ? 'اعتُمد النموذج.' : 'رُفعت التوصية.'); }
  generate() { return this.run(() => this.api.post(`/api/calibration/${this.s.cycleId()}/units/generate`), 'أُنشئت الوحدات.'); }
  createUnit() {
    const name = prompt('اسم الوحدة:'); if (!name?.trim()) return;
    const keys = prompt('النطاق (مثل exec:1 أو sector:1 أو ceo، ويُفصل بفواصل):'); if (!keys?.trim()) return;
    return this.run(() => this.api.post(`/api/calibration/${this.s.cycleId()}/units`, { name, keys: keys.split(/[,،\s]+/).filter(Boolean) }), 'أُنشئت الوحدة.');
  }
  merge(u: UnitSummary) {
    const others = this.o()!.units.filter(x => x.id !== u.id && x.state === 'draft');
    const into = prompt(`دمج «${u.name}» في أي وحدة؟ اكتب رقمها:\n${others.map(x => `${x.id}: ${x.name}`).join('\n')}`);
    if (!into) return;
    return this.run(() => this.api.post(`/api/calibration/units/${u.id}/merge/${+into}`), 'دُمجت الوحدتان.');
  }
  remove(u: UnitSummary) { if (confirm(`حذف وحدة «${u.name}»؟`)) return this.run(() => this.api.del(`/api/calibration/units/${u.id}`), 'حُذفت الوحدة.'); return; }
  savePool() { return this.run(() => this.api.put(`/api/calibration/${this.s.cycleId()}/pool`, { units: Object.entries(this.pool).map(([k, v]) => ({ unitId: +k, extra4: +v.extra4, extra5: +v.extra5 })) }), 'حُفظ التوزيع.'); }
  saveTeam() { return this.run(() => this.api.put(`/api/calibration/units/${this.unitId()}/team`, { members: this.team.filter(t => t.userId) }), 'حُفظ الفريق.'); }
  saveDeptSeats() { return this.run(() => this.api.put(`/api/calibration/units/${this.unitId()}/dept-seats`, { rows: this.deptSeats.map(r => ({ ...r, seats4: +r.seats4, seats5: +r.seats5 })) }), 'حُفظ التوزيع.'); }
  start() { return this.run(() => this.api.post(`/api/calibration/units/${this.unitId()}/start`), 'بدأت المعايرة وأُبلغ الفريق.'); }
  rate(m: UnitMember) {
    const e = this.edit[m.id];
    return this.run(() => this.api.post(`/api/calibration/units/${this.unitId()}/rate`, { recordId: m.id, rating: e.rating, reason: e.reason, criterion: e.criterion }), 'حُفظ التعديل.');
  }
  toggleAttend(id: number) { if (this.attend.has(id)) this.attend.delete(id); else this.attend.add(id); }
  close() { return this.run(() => this.api.post(`/api/calibration/units/${this.unitId()}/close`, { attendees: [...this.attend], notes: this.notes }), 'أُغلقت المعايرة ووُثّق المحضر.'); }
  reopen() { const reason = prompt('سبب إعادة الفتح:'); if (reason?.trim()) return this.run(() => this.api.post(`/api/calibration/units/${this.unitId()}/reopen`, { reason }), 'أُعيد فتح المعايرة.'); return; }
}
