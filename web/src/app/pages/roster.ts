import { Component, computed, effect, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api } from '../core/api';
import { STATE_BADGE, State, fmtDate } from '../core/state';

interface Row {
  id: number; employeeId: number; employeeNo: string; fullName: string; jobTitle: string; gradeCode: string | null; execDeptId: number | null; departmentId: number | null;
  hireDate: string | null; serviceStatus: string; levelCode: string | null; titleProfileId: number | null; profilePattern: string | null; managerId: number | null; managerName: string | null;
  isIncluded: boolean; forcedExcluded: boolean; rewardEligible: string; specialCase: string | null; planDueDate: string | null; overrideReason: string; state: string; competencies: number;
}

/** قائمة المشمولين وتصنيفهم (US-02، PR-01 الخطوات 6 و7): يراجعها مختص إدارة الأداء ويصحح التصنيف بسبب. */
@Component({
  selector: 'app-roster',
  imports: [FormsModule],
  template: `
<section>
  <div class="page-head">
    <div><h1>المشمولون في {{ s.cycle()?.name }}</h1><p class="sub">التصنيف آلي من المسمى والدرجة وتاريخ المباشرة وحالة الخدمة. ما يحتاج مراجعة يظهر أولاً.</p></div>
    @if (s.has('admin', 'specialist')) { <button class="btn primary" (click)="sync()" [disabled]="busy()">{{ s.cycle()?.status === 'draft' ? 'بناء القائمة من بيانات الموظفين' : 'إضافة الموظفين الجدد' }}</button> }
  </div>
  <div class="tiles">
    <div class="tile"><span class="tile-value">{{ included() }}</span><span class="tile-label">مشمول</span></div>
    <div class="tile"><span class="tile-value red">{{ attention().length }}</span><span class="tile-label">يحتاج مراجعة</span></div>
    <div class="tile"><span class="tile-value gold">{{ forced() }}</span><span class="tile-label">خارج التصنيف الإجباري</span></div>
    <div class="tile"><span class="tile-value">{{ special() }}</span><span class="tile-label">حالات خاصة</span></div>
  </div>
  <div class="inline"><input placeholder="بحث بالاسم أو الرقم أو المسمى" [(ngModel)]="q"></div>
  <article class="card table-card"><div class="table-wrap"><table>
    <thead><tr><th>الموظف</th><th>المسمى والدرجة</th><th>المستوى</th><th>المدير المباشر</th><th>الحالة</th><th></th></tr></thead>
    <tbody>@for (r of shown(); track r.id) {
      <tr [class.off]="!r.isIncluded">
        <td><b>{{ r.fullName }}</b><br><span class="muted">{{ r.employeeNo }} · {{ s.execName(r.execDeptId) }}</span></td>
        <td>{{ r.jobTitle }}<br><span class="muted">درجة {{ r.gradeCode || '—' }}@if (r.profilePattern) { · فئة «{{ r.profilePattern }}» }</span></td>
        <td>@if (r.levelCode) { {{ levelName(r.levelCode) }} <span class="muted">({{ r.competencies }} جدارات)</span> } @else { <span class="badge err">غير محدد</span> }</td>
        <td>{{ r.managerName || '—' }}</td>
        <td>
          @if (!r.isIncluded) { <span class="badge">غير مشمول</span> } @else { <span class="badge {{ badge(r.state) }}">{{ s.stateName(r.state) }}</span> }
          @if (r.specialCase) { <span class="badge warn">{{ r.specialCase }}</span> }
          @if (r.forcedExcluded) { <span class="badge info">خارج التصنيف</span> }
          @if (r.overrideReason) { <div class="hint">تصحيح: {{ r.overrideReason }}</div> }
        </td>
        <td class="tools">@if (s.has('admin', 'specialist')) { <button class="btn sm" (click)="edit(r)">تصحيح</button> }</td>
      </tr>
    } @empty { <tr><td colspan="6" class="empty">القائمة فارغة. ابنِها من بيانات الموظفين.</td></tr> }</tbody>
  </table></div></article>

  @if (editing(); as e) {
    <div class="backdrop" (click)="editing.set(null)"></div>
    <div class="modal" role="dialog" aria-label="تصحيح التصنيف">
      <header><h2>تصحيح تصنيف {{ e.fullName }}</h2><button class="icon-btn" (click)="editing.set(null)" aria-label="إغلاق">✕</button></header>
      <div class="modal-body">
        <label class="field">فئة المسمى (تحدد المستوى والجدارات)
          <select [(ngModel)]="form.titleProfileId"><option [ngValue]="null">بلا تغيير</option>@for (p of profiles(); track p.id) { <option [ngValue]="p.id">{{ p.pattern }} — {{ levelName(p.levelCode) }}</option> }</select>
        </label>
        <label class="field">المدير المباشر (الرقم الوظيفي)<input [(ngModel)]="form.managerNo" dir="ltr"></label>
        <label class="check"><input type="checkbox" [(ngModel)]="form.isIncluded">مشمول في الدورة</label>
        <label class="check"><input type="checkbox" [(ngModel)]="form.forcedExcluded">مستثنى من التصنيف الإجباري</label>
        <label class="field wide">سبب التصحيح (إلزامي)<textarea rows="2" [(ngModel)]="form.reason"></textarea></label>
      </div>
      <footer><button class="btn primary" (click)="saveEdit()" [disabled]="busy() || !form.reason.trim()">حفظ</button><button class="btn" (click)="editing.set(null)">إلغاء</button></footer>
    </div>
  }
</section>`,
})
export class RosterPage {
  readonly s = inject(State);
  private api = inject(Api);
  readonly rows = signal<Row[]>([]);
  readonly profiles = signal<{ id: number; pattern: string; levelCode: string; isActive: boolean }[]>([]);
  readonly levels = signal<{ code: string; name: string }[]>([]);
  readonly busy = signal(false);
  readonly editing = signal<Row | null>(null);
  q = '';
  form = { titleProfileId: null as number | null, managerNo: '', isIncluded: true, forcedExcluded: false, reason: '' };
  readonly date = fmtDate;
  readonly included = computed(() => this.rows().filter(r => r.isIncluded).length);
  readonly attention = computed(() => this.rows().filter(r => r.isIncluded && r.state !== 'not_required' && (!r.levelCode || !r.managerId)));
  readonly forced = computed(() => this.rows().filter(r => r.isIncluded && r.forcedExcluded).length);
  readonly special = computed(() => this.rows().filter(r => r.specialCase).length);

  shown() {
    const q = this.q.trim();
    const need = new Set(this.attention().map(r => r.id));
    return this.rows().filter(r => !q || r.fullName.includes(q) || r.employeeNo.includes(q) || r.jobTitle.includes(q))
      .sort((a, b) => +need.has(b.id) - +need.has(a.id));
  }
  badge(st: string) { return STATE_BADGE[st] ?? ''; }
  levelName(c: string) { return this.levels().find(l => l.code === c)?.name ?? c; }

  constructor() { effect(() => { const c = this.s.cycleId(); if (c) this.load(c); }); }

  async load(c: number) {
    try {
      const [rows, cfg] = await Promise.all([this.api.get<Row[]>(`/api/cycles/${c}/roster`), this.api.get<{ profiles: { id: number; pattern: string; levelCode: string; isActive: boolean }[]; levels: { code: string; name: string }[] }>(`/api/cycles/${c}/config`)]);
      this.rows.set(rows); this.profiles.set(cfg.profiles.filter(p => p.isActive)); this.levels.set(cfg.levels);
    } catch (e) { this.s.fail(e); }
  }

  async sync() {
    this.busy.set(true);
    try { const r = await this.api.post<{ added: number; updated: number }>(`/api/cycles/${this.s.cycleId()}/sync`); this.s.say(`أُضيف ${r.added} وحُدِّث ${r.updated}.`); await this.load(this.s.cycleId()!); }
    catch (e) { this.s.fail(e); } finally { this.busy.set(false); }
  }

  edit(r: Row) {
    const mgr = this.rows().find(x => x.employeeId === r.managerId)?.employeeNo ?? '';
    this.form = { titleProfileId: null, managerNo: mgr, isIncluded: r.isIncluded, forcedExcluded: r.forcedExcluded, reason: '' };
    this.editing.set(r);
  }

  async saveEdit() {
    const r = this.editing()!;
    const managerId = this.form.managerNo.trim() ? this.rows().find(x => x.employeeNo === this.form.managerNo.trim())?.employeeId : undefined;
    if (this.form.managerNo.trim() && !managerId) { this.s.say('الرقم الوظيفي للمدير غير موجود في القائمة.', true); return; }
    this.busy.set(true);
    try {
      await this.api.put(`/api/cycles/${this.s.cycleId()}/roster/${r.id}`, { titleProfileId: this.form.titleProfileId, managerId: managerId ?? null, isIncluded: this.form.isIncluded, forcedExcluded: this.form.forcedExcluded, reason: this.form.reason });
      this.editing.set(null); this.s.say('حُفظ التصحيح.'); await this.load(this.s.cycleId()!);
    } catch (e) { this.s.fail(e); } finally { this.busy.set(false); }
  }
}
