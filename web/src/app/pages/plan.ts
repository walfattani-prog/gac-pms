import { Component, computed, effect, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api, ApiError, Issue } from '../core/api';
import { STATE_BADGE, State, fmtDate } from '../core/state';

interface Outcome { outcome: string; level: number; }
interface Goal {
  kind: 'smart' | 'qual'; text: string; kpiId: number | null; qualGoalId: number | null; targetType: string | null; targetValue: number | null;
  direction: string | null; formula: string; dataSource: string; startDate: string | null; endDate: string | null; weight: number; details: string; outcomes: Outcome[];
}
interface DevItem {
  competencyId: number | null; elementId: number | null; currentMastery: number | null; targetMastery: number | null; priority: string | null; devGoal: string;
  methods: string[]; activity: string; measure: string; targetQuarter: number | null; resources: string;
}
interface Form {
  record: { id: number; state: string; levelCode: string; specialCase: string | null; planVersion: number; autoApproved: boolean; maxGoals: number | null; noMinGoals: boolean };
  employee: { fullName: string; employeeNo: string; jobTitle: string; gradeCode: string; managerName: string; execDeptName: string; departmentName: string };
  level: { code: string; name: string; hasGoals: boolean; hasStandards: boolean; isLeader: boolean } | null;
  elements: { code: string; name: string; weight: number }[];
  competencies: { id: number; kind: string; name: string; definition: string; mastery: number; elements: { id: number; name: string; indicator: string }[] }[];
  standards: { id: number; name: string; levels: { level: number; text: string }[] }[] | null;
  qualBank: { id: number; axis: string; title: string; description: string; isInterim: boolean }[] | null;
  kpis: { id: number; code: string; name: string; kind: string; unit: string; target: number | null }[];
  goals: Goal[]; devPlan: DevItem[];
  comments: { id: number; kind: string; text: string; createdAt: string; author: string }[];
  log: { id: number; action: string; fromState: string; toState: string; note: string; at: string; actor: string; onBehalfOf: string | null }[];
  issues: Issue[]; consentDeadline: string | null; planningClosesOn: string | null;
  can: { edit: boolean; submit: boolean; approve: boolean; return: boolean; consent: boolean; comment: boolean; nextLevel: boolean; reopen: boolean; actingFor: number | null };
}

const MASTERY = ['', 'مبتدئ', 'متوسط', 'متقن', 'متقدم'];

@Component({
  selector: 'app-plan',
  imports: [FormsModule],
  template: `
@if (f(); as f) {
<section>
  <div class="page-head">
    <div>
      <h1>نموذج تخطيط الأداء — {{ f.employee.fullName }}</h1>
      <p class="sub">{{ f.employee.jobTitle }} · {{ f.employee.execDeptName }}@if (f.employee.departmentName) { / {{ f.employee.departmentName }} } · المدير المباشر: {{ f.employee.managerName || '—' }}</p>
    </div>
    <span class="badge {{ badge(f.record.state) }}">{{ s.stateName(f.record.state) }}</span>
  </div>

  <article class="card">
    <div class="grid3">
      <div class="kv"><span>الرقم الوظيفي</span><b>{{ f.employee.employeeNo }}</b></div>
      <div class="kv"><span>الدرجة</span><b>{{ f.employee.gradeCode || '—' }}</b></div>
      <div class="kv"><span>المستوى الوظيفي</span><b>{{ f.level?.name ?? 'غير محدد' }}</b></div>
      <div class="kv"><span>عناصر التقييم</span><b>@for (e of f.elements; track e.code) { {{ e.name }} {{ e.weight }}%@if (!$last) {، } }</b></div>
      <div class="kv"><span>آخر موعد للتخطيط</span><b>{{ date(f.planningClosesOn) }}</b></div>
      @if (f.record.specialCase) { <div class="kv"><span>حالة خاصة</span><b>{{ f.record.specialCase }}</b></div> }
      @if (f.consentDeadline) { <div class="kv"><span>يُعتمد باعتماد المدير إن لم توافق بحلول</span><b>{{ date(f.consentDeadline) }}</b></div> }
    </div>
  </article>

  @if (shownIssues().length) {
    <div class="issues" [class.soft]="!hasBlocking()" role="alert">
      <b style="direction:rtl">{{ hasBlocking() ? 'ما يمنع الإرسال أو الاعتماد:' : 'ملاحظات:' }}</b>
      @for (i of shownIssues(); track $index) { <div><b>{{ i.rule }}</b>{{ i.message }}</div> }
    </div>
  }

  <!-- الأهداف -->
  @if (f.level?.hasGoals) {
    <article class="card">
      <header class="row-head"><h2>أولاً: الأهداف</h2>
        <div class="weights" style="flex:1;justify-content:flex-end">
          <span class="muted">{{ goals.length }} أهداف · المجموع {{ total() }}%</span>
          <div class="weight-bar" [class.over]="total() > 100" style="max-width:220px"><i [style.width.%]="total() > 100 ? 100 : total()"></i></div>
        </div>
      </header>
      @for (g of goals; track $index; let i = $index) {
        <div class="goal-card" [class.qual]="g.kind === 'qual'" [class.smart]="g.kind === 'smart'">
          <div class="goal-head">
            <span class="num">{{ i + 1 }}</span>
            <b class="grow">{{ g.kind === 'qual' ? 'هدف نوعي' : 'هدف ذكي' }}</b>
            <label class="field" style="width:110px">الوزن %<input type="number" min="0" max="100" [(ngModel)]="g.weight" [disabled]="!f.can.edit" (ngModelChange)="touch()"></label>
            @if (f.can.edit) { <button class="btn sm danger" (click)="remove(i)">حذف</button> }
          </div>
          @if (g.kind === 'qual') {
            <label class="field">الهدف من البنك
              <select [(ngModel)]="g.qualGoalId" [disabled]="!f.can.edit" (ngModelChange)="touch()">
                <option [ngValue]="null">اختر من بنك الأهداف النوعية…</option>
                @for (q of f.qualBank ?? []; track q.id) { <option [ngValue]="q.id">{{ q.axis }} — {{ q.title }}{{ q.isInterim ? ' (مؤقت)' : '' }}</option> }
              </select>
            </label>
            @if (qual(g.qualGoalId); as q) { <p class="body">{{ q.description || 'يُقيَّم بالمقياس الوصفي للسلوك القيادي.' }}</p> }
          } @else {
            <label class="field">نص الهدف <small>(يبدأ بفعل، 100 حرف بحد أقصى)</small><input maxlength="100" [(ngModel)]="g.text" [disabled]="!f.can.edit" (ngModelChange)="touch()"></label>
            <div class="grid3">
              <label class="field">المؤشر المرتبط
                <select [(ngModel)]="g.kpiId" [disabled]="!f.can.edit">
                  <option [ngValue]="null">بلا مؤشر</option>
                  @for (k of f.kpis; track k.id) { <option [ngValue]="k.id">{{ k.code ? k.code + ' · ' : '' }}{{ k.name }}</option> }
                </select>
              </label>
              <label class="field">نوع المستهدف
                <select [(ngModel)]="g.targetType" [disabled]="!f.can.edit" (ngModelChange)="touch()">
                  <option [ngValue]="null">اختر…</option>
                  @for (t of s.list('target_type'); track t.code) { <option [ngValue]="t.code">{{ t.name }}</option> }
                </select>
              </label>
              @if (g.targetType !== 'binary') {
                <label class="field">القيمة المستهدفة<input type="number" [(ngModel)]="g.targetValue" [disabled]="!f.can.edit" (ngModelChange)="touch()"></label>
                <label class="field">اتجاه المؤشر
                  <select [(ngModel)]="g.direction" [disabled]="!f.can.edit">
                    <option [ngValue]="null">اختر…</option><option value="up">الأعلى أفضل</option><option value="down">الأقل أفضل</option><option value="change">نسبة تغيير</option>
                  </select>
                </label>
              }
              <label class="field">تاريخ البداية<input type="date" [(ngModel)]="g.startDate" [disabled]="!f.can.edit"></label>
              <label class="field">تاريخ النهاية<input type="date" [(ngModel)]="g.endDate" [disabled]="!f.can.edit"></label>
            </div>
            <div class="grid2">
              @if (g.targetType !== 'binary') { <label class="field">معادلة القياس<input [(ngModel)]="g.formula" [disabled]="!f.can.edit"></label> }
              <label class="field">مصدر البيانات<input [(ngModel)]="g.dataSource" [disabled]="!f.can.edit"></label>
            </div>
            @if (g.targetType === 'binary' || g.targetValue === 0) {
              <div class="stack">
                <span class="hint">هدف ثنائي أو مستهدفه صفر: عرّف جدولاً يربط النتيجة بالمستوى (BR-CAL-03).</span>
                @for (o of g.outcomes; track $index; let j = $index) {
                  <div class="inline">
                    <input [(ngModel)]="o.outcome" placeholder="النتيجة" [disabled]="!f.can.edit">
                    <select class="mini" [(ngModel)]="o.level" [disabled]="!f.can.edit">@for (l of [1,2,3,4,5]; track l) { <option [ngValue]="l">{{ l }} — {{ label('goal', l) }}</option> }</select>
                    @if (f.can.edit) { <button class="btn sm" (click)="g.outcomes.splice(j, 1)">حذف</button> }
                  </div>
                }
                @if (f.can.edit) { <div><button class="btn sm ghost" (click)="g.outcomes.push({ outcome: '', level: 3 })">إضافة نتيجة</button></div> }
              </div>
            }
            <label class="field">تفاصيل (اختياري): الموارد والدعم وطرق التحقيق<textarea rows="2" [(ngModel)]="g.details" [disabled]="!f.can.edit"></textarea></label>
          }
        </div>
      } @empty { <p class="empty">لا أهداف بعد.</p> }
      @if (f.can.edit) {
        <footer>
          <button class="btn ghost" (click)="addSmart()">إضافة هدف ذكي</button>
          @if (f.level?.isLeader) { <button class="btn ghost" (click)="addQual()">إضافة هدف نوعي من البنك</button> }
        </footer>
      }
    </article>
  }

  @if (f.standards) {
    <article class="card">
      <header><h2>أولاً: معايير الأداء</h2></header>
      <p class="sub">هذه الوظيفة لا تُسقط عليها الأهداف، فتُقيَّم بالمعايير الأربعة بأوزان متساوية، ولا يُدخل فيها شيء في مرحلة التخطيط.</p>
      @for (st of f.standards; track st.id) {
        <div class="comp"><b>{{ st.name }}</b>
          <div class="comp-elems">@for (l of st.levels; track l.level) { <div class="comp-elem"><b>{{ l.level }} — {{ label('standard', l.level) }}</b><span>{{ l.text }}</span></div> }</div>
        </div>
      }
    </article>
  }

  <!-- الجدارات -->
  <article class="card">
    <header><h2>ثانياً: الجدارات ومستوى الإتقان المستهدف</h2></header>
    <p class="sub">تُحمَّل آلياً من مصفوفة الجدارات حسب المسمى، ولا يغيّرها المدير (BR-CFG-07). يظهر بجانب كل عنصر مؤشره السلوكي في المستوى المستهدف.</p>
    @for (c of f.competencies; track c.id) {
      <div class="comp">
        <div class="goal-head"><b class="grow">{{ c.name }}</b><span class="badge" [class.warn]="c.kind === 'leadership'">{{ c.kind === 'leadership' ? 'قيادية' : 'أساسية' }}</span><span class="mastery">{{ mastery(c.mastery) }}</span></div>
        <p class="hint">{{ c.definition }}</p>
        <div class="comp-elems">@for (e of c.elements; track e.id) { <div class="comp-elem"><b>{{ e.name }}</b><span>{{ e.indicator }}</span></div> }</div>
      </div>
    } @empty { <p class="empty">لم تُسند جدارات؛ راجع مختص إدارة الأداء.</p> }
  </article>

  <!-- خطة التطوير -->
  <article class="card">
    <header><h2>ثالثاً: خطة التطوير الفردية</h2></header>
    @for (d of dev; track $index; let i = $index) {
      <div class="goal-card">
        <div class="goal-head"><span class="num">{{ i + 1 }}</span><b class="grow">بند تطوير</b>@if (f.can.edit) { <button class="btn sm danger" (click)="dev.splice(i, 1); touch()">حذف</button> }</div>
        <div class="grid3">
          <label class="field">الجدارة
            <select [(ngModel)]="d.competencyId" (ngModelChange)="d.elementId = null; touch()" [disabled]="!f.can.edit">
              <option [ngValue]="null">اختر…</option>@for (c of f.competencies; track c.id) { <option [ngValue]="c.id">{{ c.name }}</option> }
            </select>
          </label>
          <label class="field">العنصر
            <select [(ngModel)]="d.elementId" [disabled]="!f.can.edit">
              <option [ngValue]="null">اختر…</option>@for (e of elementsOf(d.competencyId); track e.id) { <option [ngValue]="e.id">{{ e.name }}</option> }
            </select>
          </label>
          <label class="field">الأولوية
            <select [(ngModel)]="d.priority" [disabled]="!f.can.edit"><option [ngValue]="null">اختر…</option>@for (p of s.list('dev_priority'); track p.code) { <option [ngValue]="p.code">{{ p.name }}</option> }</select>
          </label>
          <label class="field">الإتقان الحالي
            <select [(ngModel)]="d.currentMastery" [disabled]="!f.can.edit"><option [ngValue]="null">اختر…</option>@for (m of [1,2,3,4]; track m) { <option [ngValue]="m">{{ mastery(m) }}</option> }</select>
          </label>
          <label class="field">الإتقان المستهدف
            <select [(ngModel)]="d.targetMastery" [disabled]="!f.can.edit"><option [ngValue]="null">اختر…</option>@for (m of [1,2,3,4]; track m) { <option [ngValue]="m">{{ mastery(m) }}</option> }</select>
          </label>
          <label class="field">الربع المستهدف
            <select [(ngModel)]="d.targetQuarter" [disabled]="!f.can.edit"><option [ngValue]="null">اختر…</option>@for (q of [1,2,3,4]; track q) { <option [ngValue]="q">الربع {{ q }}</option> }</select>
          </label>
        </div>
        <label class="field">الهدف التطويري <small>(100 حرف بحد أقصى)</small><input maxlength="100" [(ngModel)]="d.devGoal" [disabled]="!f.can.edit"></label>
        <fieldset class="field" style="border:0;padding:0;margin:0"><legend>طرق التطوير <small>(3 بحد أقصى)</small></legend>
          <div class="chips">@for (m of s.list('dev_method'); track m.code) {
            <label class="check chip"><input type="checkbox" [checked]="d.methods.includes(m.code)" [disabled]="!f.can.edit || (!d.methods.includes(m.code) && d.methods.length >= 3)" (change)="toggle(d, m.code)">{{ m.name }}</label>
          }</div>
        </fieldset>
        <div class="grid2">
          <label class="field">النشاط<input [(ngModel)]="d.activity" [disabled]="!f.can.edit"></label>
          <label class="field">مقياس الإنجاز<input [(ngModel)]="d.measure" [disabled]="!f.can.edit"></label>
          <label class="field">الموارد المطلوبة (اختياري)<input [(ngModel)]="d.resources" [disabled]="!f.can.edit"></label>
        </div>
      </div>
    } @empty { <p class="empty">لا بنود تطوير بعد.</p> }
    @if (f.can.edit) { <footer><button class="btn ghost" (click)="addDev()">إضافة بند تطوير</button></footer> }
  </article>

  @if (f.can.approve) {
    <article class="card">
      <header><h2>قائمة تحقق SMART قبل الاعتماد</h2></header>
      <div class="stack">
        @for (c of smart; track c) { <label class="check"><input type="checkbox">{{ c }}</label> }
      </div>
    </article>
  }

  <!-- الملاحظات والسجل -->
  <div class="grid2">
    <article class="card">
      <header><h2>الملاحظات</h2></header>
      <ul class="timeline">
        @for (c of f.comments; track c.id) { <li><b>{{ c.author }}@if (c.kind === 'next_level') { <span class="badge warn">مدير المدير</span> }</b><span>{{ c.text }}</span><span class="muted">{{ date(c.createdAt) }}</span></li> }
        @empty { <li class="muted">لا ملاحظات.</li> }
      </ul>
      @if (f.can.comment) {
        <label class="field">{{ f.can.nextLevel ? 'ملاحظتك على أهداف الموظف (تصل للمدير المباشر)' : 'إضافة ملاحظة' }}<textarea rows="2" [(ngModel)]="note"></textarea></label>
        <div><button class="btn" (click)="comment()" [disabled]="busy() || !note.trim()">إرسال الملاحظة</button></div>
      }
    </article>
    <article class="card">
      <header><h2>سجل الإجراءات</h2></header>
      <ul class="timeline">
        @for (l of f.log; track l.id) {
          <li><b>{{ s.stateName(l.toState) }}</b><span>{{ l.actor }}@if (l.onBehalfOf) { نيابةً عن {{ l.onBehalfOf }} }@if (l.note) { — {{ l.note }} }</span><span class="muted">{{ date(l.at) }}</span></li>
        } @empty { <li class="muted">لا إجراءات بعد.</li> }
      </ul>
    </article>
  </div>

  @if (f.can.edit || f.can.approve || f.can.consent || f.can.reopen) {
    <div class="actions-bar">
      <span class="grow">@if (dirty()) { توجد تعديلات غير محفوظة. } @else if (f.can.actingFor) { تعمل بتفويض نيابةً عن المدير المباشر. }</span>
      @if (f.can.edit) { <button class="btn" (click)="save(false)" [disabled]="busy()">حفظ مسودة</button> }
      @if (f.can.submit) { <button class="btn primary" (click)="save(true)" [disabled]="busy()">إرسال للمدير</button> }
      @if (f.can.return) { <button class="btn" (click)="returnBack()" [disabled]="busy()">إعادة للموظف</button> }
      @if (f.can.approve) { <button class="btn primary" (click)="approve()" [disabled]="busy()">اعتماد الأهداف</button> }
      @if (f.can.consent) { <button class="btn primary" (click)="act('consent')" [disabled]="busy()">أوافق على الأهداف وخطة التطوير</button> }
      @if (f.can.reopen) { <button class="btn" (click)="reopen()" [disabled]="busy()">إعادة فتح السجل</button> }
    </div>
  }
</section>
} @else if (err()) { <p class="form-error">{{ err() }}</p> } @else { <p class="empty">جارٍ التحميل…</p> }
`,
})
export class PlanPage {
  readonly recordId = input<number | null>(null);
  readonly s = inject(State);
  private api = inject(Api);
  readonly f = signal<Form | null>(null);
  readonly err = signal('');
  readonly busy = signal(false);
  readonly dirty = signal(false);
  readonly lastIssues = signal<Issue[] | null>(null);
  readonly rev = signal(0);
  goals: Goal[] = [];
  dev: DevItem[] = [];
  note = '';
  readonly date = fmtDate;
  readonly smart = ['محدد: واضح ويبدأ بفعل', 'قابل للقياس: له مؤشر ومعادلة ومصدر بيانات', 'قابل للتحقيق: صعب لكن في المتناول', 'ذو صلة: مرتبط بأهداف الإدارة والهيئة', 'مقيد بزمن: مدته لا تقل عن 3 أشهر داخل الدورة'];
  readonly total = computed(() => { this.rev(); return Math.round(this.goals.reduce((a, g) => a + (+g.weight || 0), 0) * 100) / 100; });
  readonly shownIssues = computed(() => this.lastIssues() ?? this.f()?.issues ?? []);
  readonly hasBlocking = computed(() => this.shownIssues().some(i => i.blocking));

  constructor() {
    effect(() => { const id = this.recordId(); if (id) this.load(id); });
  }

  badge(st: string) { return STATE_BADGE[st] ?? ''; }
  mastery(m: number | null) { return m ? `${m} ${MASTERY[m]}` : ''; }
  label(scale: string, l: number) { return this.s.scale(scale).find(x => x.level === l)?.name ?? ''; }
  qual(id: number | null) { return this.f()?.qualBank?.find(q => q.id === id) ?? null; }
  elementsOf(cid: number | null) { return this.f()?.competencies.find(c => c.id === cid)?.elements ?? []; }
  touch() { this.dirty.set(true); this.rev.update(v => v + 1); }

  async load(id: number) {
    try {
      const f = await this.api.get<Form>(`/api/planning/records/${id}`);
      this.goals = f.goals.map(g => ({ ...g, startDate: g.startDate?.slice(0, 10) ?? null, endDate: g.endDate?.slice(0, 10) ?? null, outcomes: g.outcomes ?? [] }));
      this.dev = f.devPlan.map(d => ({ ...d, methods: [...(d.methods ?? [])] }));
      this.f.set(f); this.dirty.set(false); this.lastIssues.set(null); this.rev.update(v => v + 1);
    } catch (e) { this.err.set(e instanceof Error ? e.message : 'تعذّر فتح السجل.'); }
  }

  addSmart() {
    const y = this.s.cycle()?.year ?? new Date().getFullYear();
    this.goals.push({ kind: 'smart', text: '', kpiId: null, qualGoalId: null, targetType: null, targetValue: null, direction: null, formula: '', dataSource: '', startDate: `${y}-01-01`, endDate: `${y}-12-31`, weight: 0, details: '', outcomes: [] });
    this.touch();
  }
  addQual() {
    this.goals.push({ kind: 'qual', text: '', kpiId: null, qualGoalId: null, targetType: null, targetValue: null, direction: null, formula: '', dataSource: '', startDate: null, endDate: null, weight: 0, details: '', outcomes: [] });
    this.touch();
  }
  remove(i: number) { this.goals.splice(i, 1); this.touch(); }
  addDev() {
    this.dev.push({ competencyId: null, elementId: null, currentMastery: null, targetMastery: null, priority: null, devGoal: '', methods: [], activity: '', measure: '', targetQuarter: null, resources: '' });
    this.touch();
  }
  toggle(d: DevItem, code: string) { d.methods = d.methods.includes(code) ? d.methods.filter(m => m !== code) : [...d.methods, code]; this.touch(); }

  private payload(submit: boolean) {
    return { goals: this.goals.map(g => ({ ...g, weight: +g.weight || 0, targetValue: g.targetValue === null || (g.targetValue as unknown) === '' ? null : +g.targetValue })), devPlan: this.dev, submit };
  }

  async save(submit: boolean) {
    const id = this.recordId()!;
    this.busy.set(true);
    try {
      const r = await this.api.put<{ state: string; issues: Issue[] }>(`/api/planning/records/${id}`, this.payload(submit));
      this.s.say(submit ? 'أُرسلت الأهداف إلى المدير المباشر.' : 'حُفظت المسودة.');
      await this.load(id);
      if (!submit) this.lastIssues.set(r.issues);
    } catch (e) { this.handle(e); } finally { this.busy.set(false); }
  }

  async approve() {
    if (this.dirty()) { await this.save(false); if (this.hasBlocking()) return; }
    await this.act('approve');
  }

  async act(action: string, body: unknown = {}) {
    const id = this.recordId()!;
    this.busy.set(true);
    try {
      await this.api.post(`/api/planning/records/${id}/${action}`, body);
      this.s.say({ approve: 'اعتُمدت الأهداف وأُرسلت للموظف للموافقة.', consent: 'اعتُمد تخطيط أدائك.', return: 'أُعيدت الأهداف للموظف.', reopen: 'أُعيد فتح السجل.' }[action] ?? 'تم.');
      await this.load(id);
    } catch (e) { this.handle(e); } finally { this.busy.set(false); }
  }

  returnBack() { const reason = prompt('سبب الإعادة (إلزامي):'); if (reason?.trim()) this.act('return', { reason }); }
  reopen() { const reason = prompt('سبب إعادة فتح السجل (إلزامي):'); if (reason?.trim()) this.act('reopen', { reason }); }

  async comment() {
    this.busy.set(true);
    try { await this.api.post(`/api/planning/records/${this.recordId()}/comments`, { text: this.note }); this.note = ''; this.s.say('أُرسلت الملاحظة.'); await this.load(this.recordId()!); }
    catch (e) { this.handle(e); } finally { this.busy.set(false); }
  }

  private handle(e: unknown) {
    if (e instanceof ApiError && e.issues.length) { this.lastIssues.set(e.issues); this.s.say('لم يُرسل: صحّح المخالفات المعروضة أعلى النموذج.', true); window.scrollTo({ top: 0, behavior: 'smooth' }); }
    else this.s.fail(e);
  }
}
