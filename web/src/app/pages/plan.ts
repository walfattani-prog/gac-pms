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
  log: { id: number; stage: string; action: string; fromState: string; toState: string; note: string; at: string; actor: string; onBehalfOf: string | null }[];
  issues: Issue[]; consentDeadline: string | null; planningClosesOn: string | null;
  change: {
    mode: 'direct' | 'request' | 'closed'; why: string | null; directUntil: string; exception: boolean; exceptionUntil: string | null;
    openRequest: { id: number; state: string; submittedAt: string; reason: string; decisionNote: string } | null; requests: number;
    asEmployee: boolean; canChange: boolean; canUpdate: boolean; canReview: boolean; canGrantException: boolean;
  };
  versions: { versionNo: number; kind: string; reason: string; createdAt: string; approvedBy: string | null; requestedBy: string | null; changeRequestId: number | null;
    changes: { goal: number; field: string; before: string | null; after: string | null }[] }[];
  checkIns: { phase: string; name: string; opensOn: string; closesOn: string; started: boolean; canEdit: boolean;
    note: { meetingDate: string | null; progress: string; note: string; updatedAt: string; author: string } | null }[];
  midyear: Midyear | null;
  yearend: Yearend | null;
  grievance: { available: boolean; editable: boolean; until: string; daysLeft: number | null; grievanceId: number | null; state: string | null; returnNote: string | null;
    decidedRating: number | null; decidedAt: string | null; choices: { itemType: string; itemKey: number; title: string }[] } | null;
  special: { specialCase: string | null; sickLeaveDays: number | null; workedDays: number | null; frozen: boolean; rewardEligible: string; canManage: boolean };
  can: { edit: boolean; submit: boolean; approve: boolean; return: boolean; consent: boolean; comment: boolean; nextLevel: boolean; reopen: boolean; actingFor: number | null };
}

const MASTERY = ['', 'مبتدئ', 'متوسط', 'متقن', 'متقدم'];
const PROGRESS = [{ code: 'on_track', name: 'على المسار', badge: 'ok' }, { code: 'at_risk', name: 'معرّض للتأخر', badge: 'warn' }, { code: 'off_track', name: 'متأخر', badge: 'lock' }];
const CHANGE_ACTIONS: Record<string, string> = {
  direct: 'تعديل مباشر على الأهداف', submit: 'رفع طلب تغيير', resubmit: 'إعادة رفع طلب التغيير', approve: 'اعتماد طلب التغيير',
  reject: 'رفض طلب التغيير', return: 'إعادة طلب التغيير للمدير', withdraw: 'سحب طلب التغيير',
};
interface MidyearItem { itemType: string; itemKey: number; title: string; group: string; progress: string | null; rating: number | null; }
interface MidyearDev { devSortOrder: number; title: string; status: string | null; scheduleChange: string | null; justification: string | null; }
interface Midyear {
  phase: { name: string; opensOn: string; closesOn: string; isOpen: boolean; noticeUntil: string; started: boolean };
  state: string; documentedBy: string | null; documentedAt: string | null; acknowledgedAt: string | null; employeeComment: string | null; noticeAt: string | null;
  meetingDate: string | null; gaps: string | null; correctivePlan: string | null; overallPrelim: number | null;
  items: MidyearItem[]; dev: MidyearDev[]; lowPerf: { id: number; state: string; triggerRating: number } | null;
  can: { edit: boolean; acknowledge: boolean; notice: boolean; reopen: boolean };
}
interface YItem {
  itemType: string; itemKey: number; title: string; group: string; kind: string; weight: number | null; targetType: string | null; targetValue: number | null; direction: string | null;
  outcomes: { outcome: string; level: number }[]; competencyId: number | null; competencyName: string | null; maxRating: number;
  selfRating: number | null; selfNote: string | null; actual: number | null; outcome: string | null; evidence: string | null; rating: number | null; achievement: number | null;
  justification: string | null; originalRating: number | null; adjustedBy: string | null; adjustReason: string | null;
}
interface YCalc {
  levels: Record<string, number | null>; achievements: Record<string, number | null>; competencies: Record<string, number>;
  elements: { code: string; name: string; weight: number; ratio: number | null }[]; score: number | null; calcRating: number | null; rating: number | null; capReason: string;
  rated: number; total: number; issues: Issue[];
}
interface Yearend {
  phase: { name: string; opensOn: string; closesOn: string; isOpen: boolean; selfUntil: string; started: boolean };
  state: string; selfState: string; selfSubmittedAt: string | null; submittedAt: string | null; approvedAt: string | null; selfSummary: string | null;
  items: YItem[]; competencyNotes: Record<string, string> | null; devAssessment: string | null; nextSteps: string | null; recommendedAction: string | null;
  calc: YCalc | null; cap: { cap: number; reason: string } | null; internalOnly: boolean; sickLeaveDays: number | null;
  attachments: { id: number; owner: string; itemType: string | null; itemKey: number | null; fileName: string; sizeBytes: number }[];
  final: { finalRating: number | null; preliminary: number | null; calibratedRating: number | null; calibReason: string | null; calibCriterion: string | null; approvedAt: string | null;
    notifiedAt: string | null; meetingDate: string | null; meetingDiffReason: string | null; meetingDevSummary: string | null; meetingAt: string | null; ackAt: string | null } | null;
  can: { self: boolean; edit: boolean; review: boolean; reopen: boolean; sickLeave: boolean; meeting: boolean; ackResult: boolean };
}
interface YAttach { itemType: string | null; itemKey: number | null; fileName: string; contentType: string; base64: string; }
const SCALE_OF: Record<string, string> = { goal: 'goal', standard: 'standard', competency: 'competency' };
interface Attachment { fileName: string; contentType: string; base64: string; }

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
            <label class="field" style="width:110px">الوزن %<input type="number" min="0" max="100" [(ngModel)]="g.weight" [disabled]="!goalsEditable()" (ngModelChange)="touch()"></label>
            @if (goalsEditable()) { <button class="btn sm danger" (click)="remove(i)">حذف</button> }
          </div>
          @if (g.kind === 'qual') {
            <label class="field">الهدف من البنك
              <select [(ngModel)]="g.qualGoalId" [disabled]="!goalsEditable()" (ngModelChange)="touch()">
                <option [ngValue]="null">اختر من بنك الأهداف النوعية…</option>
                @for (q of f.qualBank ?? []; track q.id) { <option [ngValue]="q.id">{{ q.axis }} — {{ q.title }}{{ q.isInterim ? ' (مؤقت)' : '' }}</option> }
              </select>
            </label>
            @if (qual(g.qualGoalId); as q) { <p class="body">{{ q.description || 'يُقيَّم بالمقياس الوصفي للسلوك القيادي.' }}</p> }
          } @else {
            <label class="field">نص الهدف <small>(يبدأ بفعل)</small><textarea rows="2" [(ngModel)]="g.text" [disabled]="!goalsEditable()" (ngModelChange)="touch()"></textarea></label>
            <div class="grid3">
              <label class="field">المؤشر المرتبط
                <select [(ngModel)]="g.kpiId" [disabled]="!goalsEditable()">
                  <option [ngValue]="null">بلا مؤشر</option>
                  @for (k of f.kpis; track k.id) { <option [ngValue]="k.id">{{ k.code ? k.code + ' · ' : '' }}{{ k.name }}</option> }
                </select>
              </label>
              <label class="field">نوع المستهدف
                <select [(ngModel)]="g.targetType" [disabled]="!goalsEditable()" (ngModelChange)="touch()">
                  <option [ngValue]="null">اختر…</option>
                  @for (t of s.list('target_type'); track t.code) { <option [ngValue]="t.code">{{ t.name }}</option> }
                </select>
              </label>
              @if (g.targetType !== 'binary') {
                <label class="field">القيمة المستهدفة<input type="number" [(ngModel)]="g.targetValue" [disabled]="!goalsEditable()" (ngModelChange)="touch()"></label>
                <label class="field">اتجاه المؤشر
                  <select [(ngModel)]="g.direction" [disabled]="!goalsEditable()">
                    <option [ngValue]="null">اختر…</option><option value="up">الأعلى أفضل</option><option value="down">الأقل أفضل</option><option value="change">نسبة تغيير</option>
                  </select>
                </label>
              }
              <label class="field">تاريخ البداية<input type="date" [(ngModel)]="g.startDate" [disabled]="!goalsEditable()"></label>
              <label class="field">تاريخ النهاية<input type="date" [(ngModel)]="g.endDate" [disabled]="!goalsEditable()"></label>
            </div>
            <div class="grid2">
              @if (g.targetType !== 'binary') { <label class="field">معادلة القياس<input [(ngModel)]="g.formula" [disabled]="!goalsEditable()"></label> }
              <label class="field">مصدر البيانات<input [(ngModel)]="g.dataSource" [disabled]="!goalsEditable()"></label>
            </div>
            @if (g.targetType === 'binary' || g.targetValue === 0) {
              <div class="stack">
                <span class="hint">هدف ثنائي أو مستهدفه صفر: عرّف جدولاً يربط النتيجة بالمستوى (<bdi>BR-CAL-03</bdi>).</span>
                @for (o of g.outcomes; track $index; let j = $index) {
                  <div class="inline">
                    <input [(ngModel)]="o.outcome" placeholder="النتيجة" [disabled]="!goalsEditable()">
                    <select class="mini" [(ngModel)]="o.level" [disabled]="!goalsEditable()">@for (l of [1,2,3,4,5]; track l) { <option [ngValue]="l">{{ l }} — {{ label('goal', l) }}</option> }</select>
                    @if (goalsEditable()) { <button class="btn sm" (click)="g.outcomes.splice(j, 1)">حذف</button> }
                  </div>
                }
                @if (goalsEditable()) { <div><button class="btn sm ghost" (click)="g.outcomes.push({ outcome: '', level: 3 })">إضافة نتيجة</button></div> }
              </div>
            }
            <label class="field">تفاصيل (اختياري): الموارد والدعم وطرق التحقيق<textarea rows="2" [(ngModel)]="g.details" [disabled]="!goalsEditable()"></textarea></label>
          }
        </div>
      } @empty { <p class="empty">لا أهداف بعد.</p> }
      @if (goalsEditable()) {
        <footer>
          <button class="btn ghost" (click)="addSmart()">إضافة هدف ذكي</button>
          @if (f.level?.isLeader) { <button class="btn ghost" (click)="addQual()">إضافة هدف نوعي من البنك</button> }
        </footer>
      }
    </article>
  }

  <!-- تغيير الأهداف بعد اعتمادها (PR-04) -->
  @if (f.level?.hasGoals && f.record.state === 'approved') {
    <article class="card" id="change">
      <header class="row-head"><h2>تغيير الأهداف</h2>
        @if (f.change.openRequest; as q) { <button class="btn sm" (click)="s.go('changes', q.id)">طلب #{{ q.id }} — {{ s.stageStateName('change', q.state) }}</button> }
      </header>
      @if (f.change.asEmployee && f.change.mode !== 'closed') {
        <p class="sub">يمكنك طلب تغيير أهدافك المعتمدة: عدّلها واكتب السبب، فيُرفع الطلب لمديرك المباشر.@if (f.change.mode === 'direct') { يعتمده المدير مباشرة حتى {{ date(f.change.directUntil) }}. } @else { وبعد تأييده يعتمده مختص إدارة الأداء. } وتبقى أهدافك الحالية نافذة حتى الاعتماد.</p>
      } @else if (f.change.mode === 'direct') {
        <p class="sub">حتى {{ date(f.change.directUntil) }} يعدّل المدير المباشر الأهداف مباشرة، ويتحقق النظام من القواعد ويُبلَّغ الموظف، ويُحفظ إصدار جديد (<bdi>BR-CHG-01</bdi>).</p>
      } @else if (f.change.mode === 'request') {
        <p class="sub">انتهت فترة التعديل المباشر في {{ date(f.change.directUntil) }}. يُرفع التغيير طلباً بالأسباب والمرفقات يعتمده مختص إدارة الأداء، وتبقى الأهداف الحالية نافذة حتى الاعتماد (<bdi>BR-CHG-02</bdi>).@if (f.change.exception) { <b> استثناء من الموارد البشرية حتى {{ date(f.change.exceptionUntil) }}.</b> }</p>
      } @else { <p class="sub">{{ f.change.why }}</p> }
      @if (f.change.openRequest?.state === 'returned' || f.change.openRequest?.state === 'returned_emp') {
        <div class="issues soft"><b>أُعيد الطلب للتعديل:</b> {{ f.change.openRequest?.decisionNote }}</div>
      }
      @if (changing()) {
        <label class="field">سبب التغيير ومبرراته (إلزامي)<textarea rows="3" [(ngModel)]="changeReason"></textarea></label>
        @if (f.change.mode === 'request' || f.change.asEmployee || changing() === 'update') {
          <label class="field">المرفقات <small>(PDF أو Word أو Excel أو PowerPoint أو صور، 5 ميجابايت للملف، 5 ملفات بحد أقصى)</small>
            <input type="file" multiple accept=".pdf,.docx,.xlsx,.pptx,.png,.jpg,.jpeg" (change)="pickFiles($event)"></label>
          @if (files.length) { <p class="muted">@for (x of files; track x.fileName) { {{ x.fileName }}@if (!$last) {، } }</p> }
        }
        <div class="inline">
          <button class="btn primary" (click)="submitChange()" [disabled]="busy() || !changeReason.trim()">{{ f.change.asEmployee && changing() === 'new' ? 'رفع الطلب لمديري' : f.change.mode === 'direct' && changing() === 'new' ? 'حفظ التعديل وإبلاغ الموظف' : changing() === 'update' ? 'إعادة رفع الطلب' : 'رفع طلب التغيير' }}</button>
          <button class="btn" (click)="cancelChange()" [disabled]="busy()">إلغاء</button>
        </div>
      } @else {
        <div class="inline">
          @if (f.change.canChange) { <button class="btn primary" (click)="startChange()">{{ f.change.asEmployee ? 'طلب تغيير أهدافي' : f.change.mode === 'direct' ? 'تعديل الأهداف' : 'طلب تغيير الأهداف' }}</button> }
          @if (f.change.canReview) { <button class="btn primary" (click)="s.go('changes', f.change.openRequest!.id)">مراجعة طلب الموظف</button> }
          @if (f.change.canUpdate) { <button class="btn primary" (click)="startUpdate()">تحديث الطلب المُعاد</button> }
          @if (f.change.canGrantException) { <button class="btn" (click)="grantException()">منح استثناء لرفع طلب تغيير</button> }
        </div>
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
    <p class="sub">تُحمَّل آلياً من مصفوفة الجدارات حسب المسمى، ولا يغيّرها المدير (<bdi>BR-CFG-07</bdi>). يظهر بجانب كل عنصر مؤشره السلوكي في المستوى المستهدف.</p>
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

  <!-- المراجعة نصف السنوية (PR-05) -->
  @if (f.midyear; as m) { @if (m.phase.started || m.state !== 'not_started' || m.can.notice || m.noticeAt) {
    <article class="card" id="midyear">
      <header class="row-head"><h2>المراجعة نصف السنوية</h2>
        <span class="badge {{ m.state === 'acknowledged' ? 'ok' : m.state === 'documented' ? 'info' : '' }}">{{ myStateName(m.state) }}</span></header>
      <p class="sub">{{ date(m.phase.opensOn) }} – {{ date(m.phase.closesOn) }}. التوثيق إلزامي ويتولاه المدير المباشر، ولا تقييم ذاتي ولا نتيجة شاملة في هذه المرحلة (<bdi>BR-MID-01</bdi>، <bdi>BR-MID-02</bdi>).</p>
      @if (m.lowPerf) { <div class="issues soft"><b>ملف متابعة أداء منخفض:</b> <button class="btn sm" (click)="s.go('lowperf', m.lowPerf.id)">فتح الملف #{{ m.lowPerf.id }} — {{ s.stageStateName('lowperf', m.lowPerf.state) }}</button></div> }
      @if (m.noticeAt) { <div class="issues soft"><b>أخطر الموظف بعدم إجراء المراجعة في {{ date(m.noticeAt) }}.</b></div> }

      @if (m.can.edit && my) {
        <div class="grid2">
          <label class="field">تاريخ اجتماع المراجعة<input type="date" [(ngModel)]="my.meetingDate"></label>
        </div>
        @for (g of myGroups(); track g.name) {
          <h3 class="sub-h">{{ g.name }}</h3>
          @for (i of g.items; track i.itemType + i.itemKey) {
            <div class="goal-card">
              <div class="goal-head"><b class="grow">{{ i.title }}</b>
                <label class="field" style="width:240px">التقييم المبدئي
                  <select [(ngModel)]="i.rating"><option [ngValue]="null">اختر…</option>@for (l of scaleOf(i.itemType); track l.level) { <option [ngValue]="l.level">{{ l.level }} — {{ l.name }}</option> }</select>
                </label>
              </div>
              <label class="field">{{ i.itemType === 'competency' ? 'ملاحظة (اختيارية)' : 'الإنجاز حتى تاريخه' }}<textarea rows="2" [(ngModel)]="i.progress"></textarea></label>
            </div>
          }
        }
        @if (my.dev.length) {
          <h3 class="sub-h">خطة التطوير</h3>
          @for (d of my.dev; track d.devSortOrder) {
            <div class="goal-card">
              <div class="goal-head"><b class="grow">{{ d.title }}</b>
                <label class="field" style="width:200px">الحالة<select [(ngModel)]="d.status">@for (x of s.list('dev_status'); track x.code) { <option [value]="x.code">{{ x.name }}</option> }</select></label></div>
              <div class="grid2">
                <label class="field">التغيير في الجدول أو الموارد (إن وُجد)<input [(ngModel)]="d.scheduleChange"></label>
                <label class="field">التبرير<input [(ngModel)]="d.justification"></label>
              </div>
            </div>
          }
        }
        <label class="field">الفجوات<textarea rows="3" [(ngModel)]="my.gaps"></textarea></label>
        <label class="field">الخطة التصحيحية<textarea rows="3" [(ngModel)]="my.correctivePlan"></textarea></label>
        <label class="field" style="max-width:420px">التقدير المبدئي العام <small>(تقديرك لا يُحتسب ولا يظهر للموظف؛ 1 أو 2 يفتح ملف متابعة أداء منخفض — <bdi>BR-MID-04</bdi>)</small>
          <select [(ngModel)]="my.overallPrelim"><option [ngValue]="null">اختر…</option>@for (l of s.scale('final'); track l.level) { <option [ngValue]="l.level">{{ l.level }} — {{ l.name }}</option> }</select>
        </label>
        <div class="inline">
          @if (m.state !== 'documented') { <button class="btn" (click)="saveMidyear(false)" [disabled]="busy()">حفظ مسودة</button> }
          <button class="btn primary" (click)="saveMidyear(true)" [disabled]="busy()">{{ m.state === 'documented' ? 'تحديث المراجعة الموثقة' : 'توثيق المراجعة' }}</button>
        </div>
      } @else if (m.state === 'documented' || m.state === 'acknowledged' || (m.state === 'draft' && m.gaps !== null)) {
        <div class="kv-row">
          <div class="kv"><span>تاريخ الاجتماع</span><b>{{ date(m.meetingDate) || '—' }}</b></div>
          <div class="kv"><span>وثّقها</span><b>{{ m.documentedBy || '—' }}@if (m.documentedAt) { · {{ date(m.documentedAt) }} }</b></div>
          @if (m.overallPrelim) { <div class="kv"><span>التقدير المبدئي العام (لا يظهر للموظف)</span><b>{{ ratingLabel('final', m.overallPrelim) }}</b></div> }
        </div>
        <div class="table-wrap"><table class="review">
          <thead><tr><th>البند</th><th>الإنجاز حتى تاريخه</th><th>التقييم المبدئي</th></tr></thead>
          <tbody>@for (i of m.items; track i.itemType + i.itemKey) { <tr><td>{{ i.title }}</td><td>{{ i.progress || '—' }}</td><td>{{ ratingLabel(i.itemType, i.rating) }}</td></tr> }</tbody>
        </table></div>
        @if (m.dev.length) {
          <div class="table-wrap"><table class="review">
            <thead><tr><th>نشاط التطوير</th><th>الحالة</th><th>التغيير</th><th>التبرير</th></tr></thead>
            <tbody>@for (d of m.dev; track d.devSortOrder) { <tr><td>{{ d.title }}</td><td>{{ s.listName('dev_status', d.status) }}</td><td>{{ d.scheduleChange || '—' }}</td><td>{{ d.justification || '—' }}</td></tr> }</tbody>
          </table></div>
        }
        <div class="grid2">
          <div><b>الفجوات</b><p style="white-space:pre-line">{{ m.gaps }}</p></div>
          <div><b>الخطة التصحيحية</b><p style="white-space:pre-line">{{ m.correctivePlan }}</p></div>
        </div>
        @if (m.acknowledgedAt) { <p class="muted">اطّلع الموظف في {{ date(m.acknowledgedAt) }}@if (m.employeeComment) { — تعليقه: {{ m.employeeComment }} }</p> }
      } @else {
        <p class="muted">لم تُوثَّق المراجعة بعد.@if (m.can.notice) { إن لم تُجرَ مراجعتك يحق لك الإخطار حتى {{ date(m.phase.noticeUntil) }} (<bdi>BR-MID-03</bdi>). }</p>
      }

      @if (m.can.acknowledge) {
        <label class="field">تعليقك (اختياري)<textarea rows="2" [(ngModel)]="ackComment"></textarea></label>
        <div><button class="btn primary" (click)="acknowledge()" [disabled]="busy()">أؤكد الاطلاع على المراجعة</button></div>
      }
      <div class="inline">
        @if (m.can.notice) { <button class="btn danger" (click)="notice()">إخطار بعدم إجراء المراجعة</button> }
        @if (m.can.reopen) { <button class="btn" (click)="reopenMidyear()">إعادة فتح المراجعة</button> }
      </div>
    </article>
  } }

  <!-- تقييم نهاية العام (PR-06) -->
  @if (f.yearend; as y) { @if (y.phase.started && ye) {
    <article class="card" id="yearend">
      <header class="row-head"><h2>تقييم نهاية العام</h2>
        <span class="badge {{ y.state === 'approved' ? 'ok' : y.state === 'awaiting_next_level' ? 'lock' : y.state === 'returned' ? 'warn' : '' }}">{{ s.stageStateName('yearend', y.state) }}</span></header>
      <p class="sub">{{ date(y.phase.opensOn) }} – {{ date(y.phase.closesOn) }}. التقييم الذاتي اختياري حتى {{ date(y.phase.selfUntil) }} ولا يدخل في الاحتساب (<bdi>BR-YE-01</bdi>). لا تظهر أي نتيجة للموظف قبل اعتماد النتائج النهائية (<bdi>BR-YE-07</bdi>).</p>
      @if (y.internalOnly) { <div class="issues soft"><b>SC-03:</b> تقييم داخلي بين الموظف والمدير، لا يُرفع للمعايرة ولا يُعتمد نتيجة رسمية.</div> }
      @if (y.cap) { <div class="issues soft"><b>قيد:</b> {{ y.cap.reason }}</div> }

      <!-- الموظف: التقييم الذاتي -->
      @if (y.can.self) {
        <h3 class="sub-h">تقييمك الذاتي</h3>
        @for (i of ye.items; track yKey(i)) { @if (i.kind !== 'extra') {
          <div class="goal-card">
            <div class="goal-head"><b class="grow">{{ i.itemType === 'element' ? i.competencyName + ' — ' : '' }}{{ i.title }}</b>
              <label class="field" style="width:220px">تقييمك
                <select [(ngModel)]="i.selfRating"><option [ngValue]="null">اختر…</option>@for (l of yScale(i); track l.level) { <option [ngValue]="l.level">{{ l.level }} — {{ l.name }}</option> }</select></label></div>
            @if (i.itemType !== 'element') { <label class="field">الإنجازات<textarea rows="2" [(ngModel)]="i.selfNote"></textarea></label> }
          </div>
        } }
        <label class="field">ملخص عام (اختياري)<textarea rows="2" [(ngModel)]="ye.summary"></textarea></label>
        <label class="field">مرفقات الإنجازات<input type="file" multiple accept=".pdf,.docx,.xlsx,.pptx,.png,.jpg,.jpeg" (change)="yPickFiles($event, null)"></label>
        <div class="inline"><button class="btn" (click)="ySelf(false)" [disabled]="busy()">حفظ مسودة</button><button class="btn primary" (click)="ySelf(true)" [disabled]="busy()">تقديم التقييم الذاتي</button></div>
      } @else if (y.selfState === 'submitted' && !y.can.edit && !y.can.review && !y.calc) {
        <p class="muted">قدّمت تقييمك الذاتي في {{ date(y.selfSubmittedAt) }}. @if (y.state !== 'approved') { يقيّمك مديرك المباشر الآن. }</p>
      }

      <!-- المدير المباشر: التقييم -->
      @if (y.can.edit) {
        @for (g of yGroups(); track g.name) {
          <h3 class="sub-h">{{ g.name }}@if (g.comp !== null && compValue(g.comp)) { <span class="muted"> · {{ compValue(g.comp) }} من 3</span> }</h3>
          @for (i of g.items; track yKey(i)) {
            <div class="goal-card">
              <div class="goal-head"><b class="grow">{{ i.title }}</b>@if (i.weight !== null && i.itemType === 'goal') { <span class="muted">{{ i.weight }}%</span> }
                @if (i.kind !== 'extra') { <span class="badge info">{{ yLabel(i, yLevel(i)) }}</span> }</div>
              @if (i.selfRating !== null || i.selfNote) { <p class="hint">التقييم الذاتي: {{ yLabel(i, i.selfRating) }}@if (i.selfNote) { — {{ i.selfNote }} }</p> }
              @if (i.kind === 'smart') {
                <div class="grid3">
                  <div class="kv"><span>المستهدف</span><b>{{ i.targetValue }} · {{ i.direction === 'down' ? 'الأقل أفضل' : i.direction === 'change' ? 'نسبة تغيير' : 'الأعلى أفضل' }}</b></div>
                  <label class="field">المنجز الفعلي<input type="number" [(ngModel)]="i.actual" (ngModelChange)="yTouch()"></label>
                  <div class="kv"><span>نسبة الإنجاز</span><b>{{ yAch(i) || '—' }}</b></div>
                </div>
              } @else if (i.kind === 'binary') {
                <label class="field">النتيجة<select [(ngModel)]="i.outcome" (ngModelChange)="yTouch()"><option [ngValue]="null">اختر…</option>@for (o of i.outcomes; track o.outcome) { <option [ngValue]="o.outcome">{{ o.outcome }} ← {{ o.level }}</option> }</select></label>
              } @else if (i.kind === 'extra') {
                <p class="muted">النسبة: {{ yAch(i) || 'لم تُستقبل نتيجته بعد (BR-YE-08)' }}</p>
              } @else {
                <label class="field" style="max-width:320px">المستوى<select [(ngModel)]="i.rating" (ngModelChange)="yTouch()"><option [ngValue]="null">اختر…</option>@for (l of yScale(i); track l.level) { <option [ngValue]="l.level">{{ l.level }} — {{ l.name }}</option> }</select></label>
              }
              @if (i.kind === 'smart' || i.kind === 'binary') {
                <div class="grid2">
                  <label class="field">الدليل: مرجع البيانات<input [(ngModel)]="i.evidence" (ngModelChange)="yTouch()"></label>
                  <label class="field">أو مرفق<input type="file" accept=".pdf,.docx,.xlsx,.pptx,.png,.jpg,.jpeg" (change)="yPickFiles($event, i)"></label>
                </div>
                @for (a of yFiles(i, 'manager'); track a.id) { <button class="btn sm ghost" (click)="yDownload(a)">{{ a.fileName }}</button> }
              }
              @if (i.itemType === 'goal' || i.itemType === 'standard') { <label class="field">المبررات <small>(إلزامية للتقييم 1 أو 2 أو 4 أو 5)</small><textarea rows="2" [(ngModel)]="i.justification" (ngModelChange)="yTouch()"></textarea></label> }
              @if (i.adjustedBy) { <p class="hint">عدّله {{ i.adjustedBy }} من {{ i.originalRating }}: {{ i.adjustReason }}</p> }
            </div>
          }
          @if (g.comp !== null) { <label class="field">مبرر الجدارة <small>(إلزامي إذا قُيّم أي عنصر 1 أو 3)</small><textarea rows="2" [(ngModel)]="ye.comps[g.comp]" (ngModelChange)="yTouch()"></textarea></label> }
        }
        <h3 class="sub-h">خطة التطوير والإجراء</h3>
        <label class="field">تقييم إنجاز خطة التطوير<textarea rows="2" [(ngModel)]="ye.dev"></textarea></label>
        <label class="field">الخطوات القادمة<textarea rows="2" [(ngModel)]="ye.next"></textarea></label>
        <label class="field" style="max-width:320px">الإجراء الموصى به<select [(ngModel)]="ye.action"><option value="">اختر…</option>@for (a of s.list('action'); track a.code) { <option [value]="a.code">{{ a.name }}</option> }</select></label>
      }

      <!-- عرض التقييم لمدير المدير والموارد البشرية وللمدير بعد الرفع -->
      @if (!y.can.edit && y.calc) {
        <div class="table-wrap"><table class="review">
          <thead><tr><th>البند</th><th>المنجز / النسبة</th><th>المستوى</th><th>المبررات</th>@if (y.can.review) { <th></th> }</tr></thead>
          <tbody>@for (i of y.items; track yKey(i)) {
            <tr><td>{{ i.itemType === 'element' ? i.competencyName + ' — ' : '' }}{{ i.title }}</td>
              <td>@if (i.kind === 'smart') { {{ i.actual }} ({{ yAch(i) }}) } @else if (i.kind === 'binary') { {{ i.outcome }} } @else if (i.kind === 'extra') { {{ yAch(i) }} } @else { — }</td>
              <td>{{ i.kind === 'extra' ? '—' : yLabel(i, yLevel(i)) }}@if (i.adjustedBy) { <br><span class="hint">عدّله {{ i.adjustedBy }} من {{ i.originalRating }}: {{ i.adjustReason }}</span> }</td>
              <td>{{ i.justification || '—' }}@if (i.evidence) { <br><span class="muted">الدليل: {{ i.evidence }}</span> }</td>
              @if (y.can.review) { <td class="tools">@if (i.kind !== 'extra') { <button class="btn sm" (click)="yAdjust(i)">تعديل</button> }</td> }
            </tr>
          }</tbody>
        </table></div>
        <div class="grid2">
          <div><b>تقييم إنجاز خطة التطوير</b><p>{{ y.devAssessment || '—' }}</p></div>
          <div><b>الخطوات القادمة</b><p>{{ y.nextSteps || '—' }} · الإجراء: {{ s.listName('action', y.recommendedAction) || '—' }}</p></div>
        </div>
      }

      <!-- الاحتساب اللحظي (BR-YE-05) -->
      @if (yeCalc(); as c) { @if (y.can.edit || y.calc) {
        <div class="calc">
          @for (e of c.elements; track e.code) { <div class="kv"><span>{{ e.name }} ({{ e.weight }}%)</span><b>{{ pct(e.ratio) }}</b></div> }
          <div class="kv"><span>النتيجة F</span><b>{{ pct(c.score) }}</b></div>
          <div class="kv"><span>التقييم</span><b>{{ finalLabel(c.rating) }}</b></div>
          @if (c.capReason) { <div class="kv"><span>قبل القيد</span><b>{{ finalLabel(c.calcRating) }}</b></div> }
          <div class="kv"><span>المقيَّم</span><b>{{ c.rated }} من {{ c.total }}</b></div>
        </div>
        @if (y.can.edit && c.issues.length) { <div class="issues soft">@for (i of c.issues; track $index) { <div><b>{{ i.rule }}</b>{{ i.message }}</div> }</div> }
      } }

      <!-- النتيجة النهائية واجتماع النتيجة (PR-08) -->
      @if (y.final; as fn) {
        <div class="final-box">
          <div class="kv"><span>النتيجة النهائية</span><b>{{ fn.finalRating ? finalLabel(fn.finalRating) : 'لم تُعتمد بعد' }}</b></div>
          <div class="kv"><span>التقييم الأولي</span><b>{{ finalLabel(fn.preliminary) }}</b></div>
          @if (fn.calibratedRating !== null && fn.calibratedRating !== undefined) { <div class="kv"><span>بعد المعايرة</span><b>{{ finalLabel(fn.calibratedRating) }}</b></div> }
          @if (fn.calibReason) { <div class="kv"><span>سبب المعايرة</span><b>{{ fn.calibReason }} · {{ s.listName('tiebreak', fn.calibCriterion) }}</b></div> }
          @if (fn.notifiedAt) { <div class="kv"><span>تاريخ الإبلاغ (بداية مهلة التظلم)</span><b>{{ date(fn.notifiedAt) }}</b></div> }
        </div>
        @if (fn.meetingAt) { <p class="muted">اجتماع النتيجة في {{ date(fn.meetingDate) }}@if (fn.meetingDiffReason) { — سبب الفرق: {{ fn.meetingDiffReason }} } — خطة التطوير: {{ fn.meetingDevSummary }}</p> }
        @if (y.can.meeting) {
          <h3 class="sub-h">اجتماع النتيجة</h3>
          <div class="grid2"><label class="field">تاريخ الاجتماع<input type="date" [(ngModel)]="meet.date"></label></div>
          @if (fn.finalRating !== fn.preliminary) { <label class="field">سبب الفرق عن التقييم الأولي<textarea rows="2" [(ngModel)]="meet.diff"></textarea></label> }
          <label class="field">ملخص مناقشة خطة التطوير وفرص التحسين<textarea rows="2" [(ngModel)]="meet.dev"></textarea></label>
          <div><button class="btn" (click)="saveMeeting()" [disabled]="busy()">{{ fn.meetingAt ? 'تحديث الاجتماع' : 'توثيق الاجتماع' }}</button></div>
        }
        @if (y.can.ackResult) { <div><button class="btn primary" (click)="ackResult()">أؤكد الاطلاع على نتيجتي (الاطلاع لا يعني الموافقة)</button></div> }
        @if (fn.ackAt) { <p class="muted">اطّلع الموظف في {{ date(fn.ackAt) }}.</p> }
      }

      <div class="inline">
        @if (y.can.edit) {
          <button class="btn" (click)="ySave(false)" [disabled]="busy()">حفظ مسودة</button>
          <button class="btn primary" (click)="ySave(true)" [disabled]="busy()">رفع التقييم لمدير المدير</button>
        }
        @if (y.can.review) {
          <button class="btn primary" (click)="yDecide('approve')">اعتماد التقييم الأولي</button>
          <button class="btn" (click)="yDecide('return')">إعادة للمدير</button>
        }
        @if (y.can.reopen) { <button class="btn" (click)="yDecide('reopen')">إعادة فتح التقييم</button> }
        @if (y.can.sickLeave) { <button class="btn ghost" (click)="ySickLeave()">أيام الإجازة المرضية: {{ y.sickLeaveDays ?? '—' }}</button> }
      </div>
    </article>
  } }

  <!-- التظلم (PR-09، US-31) -->
  @if (f.grievance; as g) {
    <article class="card" id="grievance">
      <header class="row-head"><h2>التظلم على النتيجة النهائية</h2>@if (g.state) { <span class="badge">{{ s.stageStateName('grievance', g.state) }}</span> }</header>
      @if (g.available || g.editable) {
        <p class="sub">مهلة التظلم حتى {{ date(g.until) }} (متبقٍ {{ g.daysLeft }} يوم عمل). لك طلب واحد في الدورة؛ حدّد العناصر محل التظلم مع مبرر كل عنصر، وأرفق دليلاً أو اكتب مثالاً (<bdi>BR-GRV-01</bdi>، <bdi>BR-GRV-02</bdi>).</p>
        @if (g.returnNote) { <div class="issues soft"><b>أُعيد الطلب للاستكمال: {{ g.returnNote }}</b></div> }
        @for (c of g.choices; track c.itemType + c.itemKey) {
          <div class="note-block">
            <label class="check"><input type="checkbox" [checked]="!!grv[c.itemType + c.itemKey]" (change)="grvToggle(c.itemType + c.itemKey)">{{ grvType(c.itemType) }}: {{ c.title }}</label>
            @if (grv[c.itemType + c.itemKey]; as it) {
              <label class="field">المبرر<textarea rows="2" [(ngModel)]="it.justification"></textarea></label>
              <label class="field">مثال أو واقعة تدعم التظلم<textarea rows="2" [(ngModel)]="it.example"></textarea></label>
            }
          </div>
        }
        <label class="field">الأدلة (اختيارية إذا كتبت مثالاً)<input type="file" multiple accept=".pdf,.docx,.xlsx,.png,.jpg,.jpeg" (change)="pickFiles($event)"></label>
        <label class="check"><input type="checkbox" [(ngModel)]="grvDeclare">أُقرّ بوجود خطأ واضح وصريح في تقييمي، وأن ما قدمته صحيح.</label>
        <div><button class="btn primary" (click)="grvSubmit(g)" [disabled]="busy()">{{ g.editable ? 'إعادة تقديم الطلب' : 'تقديم التظلم' }}</button></div>
      } @else if (g.decidedAt) {
        <p>{{ g.state === 'accepted' ? 'قُبل تظلمك وعُدّلت النتيجة النهائية إلى ' + finalLabel(g.decidedRating) : 'رُفض تظلمك وتبقى النتيجة كما هي' }} — {{ date(g.decidedAt) }}.</p>
      } @else if (g.grievanceId) {
        <p>قُدّم طلبك ويتابعه مختص إدارة الأداء ثم لجنة التظلمات، وتُبلَّغ بالقرار بعد اعتماد الرئيس التنفيذي.</p>
      } @else {
        <p class="muted">انتهت مهلة التظلم في {{ date(g.until) }}.</p>
      }
    </article>
  }

  <!-- الحالات الخاصة (PR-11): للمختص -->
  @if (f.special.canManage) {
    <article class="card" id="special">
      <header class="row-head"><h2>الحالات الخاصة</h2>@if (f.special.specialCase) { <span class="badge info">{{ f.special.specialCase }}</span> }</header>
      <p class="sub">الإجازة المرضية: {{ f.special.sickLeaveDays ?? '—' }} يوماً · العمل الفعلي: {{ f.special.workedDays ?? '—' }} يوماً · الاستحقاق: {{ eligible(f.special.rewardEligible) }}@if (f.special.frozen) { · <b>بلا تقييم في هذه الدورة (أقل من 6 أشهر عمل فعلي)</b> }</p>
      <div class="grid3">
        <label class="field">الواقعة<select [(ngModel)]="sc.code">
          <option value="sick">إجازة مرضية</option><option value="SC-04">تغيير الوظيفة أو المدير (SC-04)</option><option value="SC-07">إجازة مدفوعة طويلة (SC-07)</option>
          <option value="SC-08">إجازة بدون أجر (SC-08)</option><option value="SC-11">تفرغ للدراسة (SC-11)</option><option value="SC-09">إعارة (SC-09)</option>
          <option value="SC-10">استعارة (SC-10)</option><option value="SC-12">متدرب (SC-12)</option><option value="SC-14">مسار قيادي خاص (SC-14)</option></select></label>
        <label class="field">رقم القرار أو المرجع<input [(ngModel)]="sc.decisionNo"></label>
        @if (sc.code === 'SC-04') { <label class="field">الرقم الوظيفي للمدير الجديد<input dir="ltr" [(ngModel)]="sc.newManagerNo"></label> }
        @if (sc.code === 'sick' || sc.code === 'SC-08' || sc.code === 'SC-11' || sc.code === 'SC-07') {
          <label class="field">من<input type="date" [(ngModel)]="sc.start"></label><label class="field">إلى<input type="date" [(ngModel)]="sc.end"></label>
        }
      </div>
      <label class="field">ملاحظة<input [(ngModel)]="sc.note"></label>
      <div class="inline"><button class="btn" (click)="scSave()" [disabled]="busy()">تسجيل الواقعة</button>
        @if (f.special.specialCase === 'SC-09') { <button class="btn ghost" (click)="scEquivalent()">إدخال التقييم المعادل من الجهة المستعيرة</button> }</div>
    </article>
  }

  <!-- المراجعات الدورية (PR-03) -->
  @if (f.checkIns.length && f.record.state !== 'not_required') {
    <article class="card">
      <header><h2>المراجعات الدورية</h2></header>
      <p class="sub">موصى بها ولا توقف أي مرحلة: يناقش المدير التقدم مع الموظف في مارس وسبتمبر ويسجّل ملاحظة اختيارية (<bdi>BR-CHK-01</bdi>). وإن ظهرت حاجة لتعديل الأهداف فمن «تغيير الأهداف».</p>
      <div class="grid2">
        @for (c of f.checkIns; track c.phase) {
          <div class="goal-card">
            <div class="goal-head"><b class="grow">{{ c.name }}</b><span class="muted">{{ date(c.opensOn) }} – {{ date(c.closesOn) }}</span>
              @if (c.note) { <span class="badge {{ progressBadge(c.note.progress) }}">{{ progressName(c.note.progress) }}</span> }</div>
            @if (c.canEdit) {
              <div class="grid2">
                <label class="field">تاريخ الاجتماع<input type="date" [(ngModel)]="ck[c.phase].meetingDate"></label>
                <label class="field">تقدير التقدم
                  <select [(ngModel)]="ck[c.phase].progress"><option value="">اختر…</option>@for (p of progresses; track p.code) { <option [value]="p.code">{{ p.name }}</option> }</select>
                </label>
              </div>
              <label class="field">الملاحظة<textarea rows="3" [(ngModel)]="ck[c.phase].note"></textarea></label>
              <div><button class="btn" (click)="saveCheckin(c.phase)" [disabled]="busy() || !ck[c.phase].note.trim() || !ck[c.phase].progress">{{ c.note ? 'تحديث الملاحظة' : 'حفظ الملاحظة' }}</button></div>
            } @else if (c.note) {
              <p>{{ c.note.note }}</p>
              <p class="muted">{{ c.note.author }}@if (c.note.meetingDate) { · الاجتماع {{ date(c.note.meetingDate) }} } · {{ date(c.note.updatedAt) }}</p>
            } @else { <p class="muted">{{ c.started ? 'لم تُسجَّل ملاحظة.' : 'لم يبدأ موعدها.' }}</p> }
          </div>
        }
      </div>
    </article>
  }

  <!-- سجل إصدارات الأهداف (<bdi>BR-CHG-04</bdi>) -->
  @if (f.versions.length) {
    <article class="card">
      <header><h2>سجل إصدارات الأهداف</h2></header>
      <ul class="timeline">
        @for (v of f.versions; track v.versionNo) {
          <li>
            <b>الإصدار {{ v.versionNo }} — {{ versionKind(v.kind) }}</b>
            <span>{{ v.reason }}</span>
            <span class="muted">طلبه {{ v.requestedBy || '—' }} · اعتمده {{ v.approvedBy || '—' }} · {{ date(v.createdAt) }}@if (v.changeRequestId) { · <a href="#/changes/{{ v.changeRequestId }}">طلب #{{ v.changeRequestId }}</a> }</span>
            @if (v.changes.length) {
              <div class="table-wrap"><table class="diff">
                <thead><tr><th>الهدف</th><th>الحقل</th><th>قبل</th><th>بعد</th></tr></thead>
                <tbody>@for (c of v.changes; track $index) { <tr><td>{{ c.goal }}</td><td>{{ c.field }}</td><td class="muted">{{ c.before ?? '—' }}</td><td>{{ c.after ?? '—' }}</td></tr> }</tbody>
              </table></div>
            }
          </li>
        }
      </ul>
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
          <li><b>{{ l.stage === 'change' ? changeLabel(l.action) : l.stage === 'planning' ? s.stateName(l.toState) : s.stageStateName(l.stage, l.toState) }}</b><span>{{ l.actor }}@if (l.onBehalfOf) { نيابةً عن {{ l.onBehalfOf }} }@if (l.note) { — {{ l.note }} }</span><span class="muted">{{ date(l.at) }}</span></li>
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
  readonly changing = signal<'new' | 'update' | null>(null);
  changeReason = '';
  files: Attachment[] = [];
  ck: Record<string, { meetingDate: string; progress: string; note: string }> = {};
  my: { meetingDate: string; gaps: string; correctivePlan: string; overallPrelim: number | null; items: MidyearItem[]; dev: MidyearDev[] } | null = null;
  ackComment = '';
  ye: { items: YItem[]; comps: Record<number, string>; summary: string; dev: string; next: string; action: string; files: YAttach[] } | null = null;
  readonly yeCalc = signal<YCalc | null>(null);
  private previewTimer: ReturnType<typeof setTimeout> | undefined;
  meet = { date: '', diff: '', dev: '' };
  grv: Record<string, { itemType: string; itemKey: number; justification: string; example: string }> = {};
  grvDeclare = false;
  sc = { code: 'sick', decisionNo: '', newManagerNo: '', start: '', end: '', note: '' };
  readonly progresses = PROGRESS;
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
  goalsEditable() { return !!this.f()?.can.edit || this.changing() !== null; }
  progressName(c: string) { return PROGRESS.find(p => p.code === c)?.name ?? c; }
  progressBadge(c: string) { return PROGRESS.find(p => p.code === c)?.badge ?? ''; }
  versionKind(k: string) { return k === 'direct' ? 'تعديل مباشر من المدير' : k === 'request' ? 'طلب تغيير معتمد' : 'اعتماد التخطيط'; }
  changeLabel(a: string) { return CHANGE_ACTIONS[a] ?? a; }

  async load(id: number) {
    try {
      const f = await this.api.get<Form>(`/api/planning/records/${id}`);
      this.goals = f.goals.map(g => ({ ...g, startDate: g.startDate?.slice(0, 10) ?? null, endDate: g.endDate?.slice(0, 10) ?? null, outcomes: g.outcomes ?? [] }));
      this.dev = f.devPlan.map(d => ({ ...d, methods: [...(d.methods ?? [])] }));
      this.ck = Object.fromEntries(f.checkIns.map(c => [c.phase, { meetingDate: c.note?.meetingDate?.slice(0, 10) ?? '', progress: c.note?.progress ?? '', note: c.note?.note ?? '' }]));
      this.changing.set(null); this.changeReason = ''; this.files = [];
      const m = f.midyear;
      this.my = m ? { meetingDate: m.meetingDate?.slice(0, 10) ?? '', gaps: m.gaps ?? '', correctivePlan: m.correctivePlan ?? '', overallPrelim: m.overallPrelim,
        items: m.items.map(i => ({ ...i, progress: i.progress ?? '' })), dev: m.dev.map(d => ({ ...d, status: d.status ?? 'ongoing', scheduleChange: d.scheduleChange ?? '', justification: d.justification ?? '' })) } : null;
      const y = f.yearend;
      this.ye = y ? { items: y.items.map(i => ({ ...i, evidence: i.evidence ?? '', justification: i.justification ?? '', selfNote: i.selfNote ?? '' })),
        comps: Object.fromEntries(Object.entries(y.competencyNotes ?? {}).map(([k, v]) => [Number(k), v])), summary: y.selfSummary ?? '',
        dev: y.devAssessment ?? '', next: y.nextSteps ?? '', action: y.recommendedAction ?? '', files: [] } : null;
      this.yeCalc.set(y?.calc ?? null);
      this.meet = { date: y?.final?.meetingDate?.slice(0, 10) ?? '', diff: y?.final?.meetingDiffReason ?? '', dev: y?.final?.meetingDevSummary ?? '' };
      this.grv = {}; this.grvDeclare = false;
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

  // ---------------------------------------------------------------- تغيير الأهداف (PR-04)
  startChange() { this.changing.set('new'); this.changeReason = ''; this.files = []; this.lastIssues.set(null); }

  async startUpdate() {
    const rid = this.f()?.change.openRequest?.id;
    if (!rid) return;
    try {
      const q = await this.api.get<{ proposed: Goal[]; reason: string }>(`/api/changes/${rid}`);
      this.goals = q.proposed.map(g => ({ ...g, startDate: g.startDate?.slice(0, 10) ?? null, endDate: g.endDate?.slice(0, 10) ?? null, outcomes: g.outcomes ?? [] }));
      this.changeReason = q.reason; this.files = [];
      this.changing.set('update'); this.rev.update(v => v + 1);
    } catch (e) { this.s.fail(e); }
  }

  grvType(t: string) { return t === 'goal' ? 'هدف' : t === 'standard' ? 'معيار' : 'جدارة'; }
  grvToggle(key: string) {
    const c = this.f()?.grievance?.choices.find(x => x.itemType + x.itemKey === key); if (!c) return;
    if (this.grv[key]) delete this.grv[key]; else this.grv[key] = { itemType: c.itemType, itemKey: c.itemKey, justification: '', example: '' };
    this.rev.update(v => v + 1);
  }
  async grvSubmit(g: { editable: boolean }) {
    if (!g.editable && !confirm('لك طلب تظلم واحد في الدورة. هل تقدّمه الآن؟')) return;
    this.busy.set(true);
    try {
      await this.api.put(`/api/planning/records/${this.recordId()}/grievance`, { items: Object.values(this.grv), declaration: this.grvDeclare, attachments: this.files });
      this.s.say('قُدّم طلب التظلم.'); await this.load(this.recordId()!);
    } catch (e) { this.handle(e); } finally { this.busy.set(false); }
  }
  eligible(c: string) { return ({ yes: 'يستحق', no: 'لا يستحق', prorata: 'نسبي', agreement: 'حسب الاتفاق' } as Record<string, string>)[c] ?? c; }
  async scSave() {
    this.busy.set(true);
    try {
      await this.api.post(`/api/planning/records/${this.recordId()}/special-cases`, { code: this.sc.code, decisionNo: this.sc.decisionNo, newManagerNo: this.sc.newManagerNo || null,
        startDate: this.sc.start || null, endDate: this.sc.end || null, note: this.sc.note });
      this.s.say('سُجّلت الواقعة وطُبّقت قاعدتها.'); this.sc = { code: this.sc.code, decisionNo: '', newManagerNo: '', start: '', end: '', note: '' }; await this.load(this.recordId()!);
    } catch (e) { this.s.fail(e); } finally { this.busy.set(false); }
  }
  async scEquivalent() {
    const r = prompt('التقييم المعادل من تقرير الجهة المستعيرة (1 إلى 5):'); if (!r) return;
    const ref = prompt('مرجع تقرير الجهة المستعيرة:'); if (!ref) return;
    try { await this.api.put(`/api/planning/records/${this.recordId()}/equivalent-rating`, { rating: Number(r), decisionNo: ref }); this.s.say('أُدخل التقييم المعادل.'); await this.load(this.recordId()!); }
    catch (e) { this.s.fail(e); }
  }

  cancelChange() { this.load(this.recordId()!); }

  async pickFiles(ev: Event) {
    const input = ev.target as HTMLInputElement;
    const list = Array.from(input.files ?? []);
    const read = (f: File) => new Promise<Attachment>((ok, bad) => {
      const r = new FileReader();
      r.onload = () => ok({ fileName: f.name, contentType: f.type, base64: String(r.result).split(',')[1] ?? '' });
      r.onerror = () => bad(r.error);
      r.readAsDataURL(f);
    });
    try {
      if (list.some(f => f.size > 5 * 1024 * 1024)) { this.s.say('حجم الملف يتجاوز 5 ميجابايت.', true); input.value = ''; return; }
      this.files = await Promise.all(list.map(read));
      this.rev.update(v => v + 1);
    } catch { this.s.say('تعذّرت قراءة الملف.', true); }
  }

  async submitChange() {
    const f = this.f()!;
    const body = { goals: this.payload(false).goals, reason: this.changeReason, attachments: this.files };
    this.busy.set(true);
    try {
      if (this.changing() === 'update') {
        await this.api.put(`/api/changes/${f.change.openRequest!.id}`, body);
        this.s.say(f.change.openRequest?.state === 'returned_emp' ? 'أُعيد رفع الطلب لمديرك المباشر.' : 'أُعيد رفع الطلب إلى مختص إدارة الأداء.');
      } else {
        const r = await this.api.post<{ mode: string }>(`/api/planning/records/${f.record.id}/changes`, body);
        this.s.say(r.mode === 'employee' ? 'رُفع طلبك لمديرك المباشر، وأهدافك الحالية نافذة حتى اعتماده.' : r.mode === 'direct' ? 'عُدّلت الأهداف وأُبلغ الموظف.' : 'رُفع الطلب إلى مختص إدارة الأداء، والأهداف الحالية نافذة حتى اعتماده.');
      }
      await this.load(f.record.id);
    } catch (e) { this.handle(e); } finally { this.busy.set(false); }
  }

  async grantException() {
    const reason = prompt('سبب الاستثناء (إلزامي):');
    if (!reason?.trim()) return;
    try { await this.api.post(`/api/planning/records/${this.recordId()}/change-exception`, { reason }); this.s.say('مُنح استثناء لخمسة أيام عمل.'); await this.load(this.recordId()!); }
    catch (e) { this.s.fail(e); }
  }

  // ---------------------------------------------------------------- المراجعة نصف السنوية (PR-05)
  myGroups() { const g: { name: string; items: MidyearItem[] }[] = []; for (const i of this.my?.items ?? []) { let x = g.find(y => y.name === i.group); if (!x) g.push(x = { name: i.group, items: [] }); x.items.push(i); } return g; }
  scaleOf(t: string) { return this.s.scale(SCALE_OF[t] ?? 'goal'); }
  ratingLabel(t: string, l: number | null) { return l ? `${l} — ${this.scaleOf(t).find(x => x.level === l)?.name ?? ''}` : '—'; }
  myStateName(st: string) { return this.s.stageStateName('midyear', st); }

  async saveMidyear(document: boolean) {
    const m = this.my!;
    if (document && !confirm('بعد التوثيق يُبلَّغ الموظف ليطّلع. والتقدير المبدئي العام 1 أو 2 يفتح ملف متابعة أداء منخفض آلياً. هل تتابع؟')) return;
    this.busy.set(true); this.lastIssues.set(null);
    try {
      await this.api.put(`/api/planning/records/${this.recordId()}/midyear`, {
        document, meetingDate: m.meetingDate || null, gaps: m.gaps, correctivePlan: m.correctivePlan, overallPrelim: m.overallPrelim,
        items: m.items.map(i => ({ itemType: i.itemType, itemKey: i.itemKey, progress: i.progress, rating: i.rating })),
        devUpdates: m.dev.map(d => ({ devSortOrder: d.devSortOrder, status: d.status, scheduleChange: d.scheduleChange, justification: d.justification })),
      });
      this.s.say(document ? 'وُثّقت المراجعة وأُبلغ الموظف.' : 'حُفظت مسودة المراجعة.');
      await this.load(this.recordId()!);
    } catch (e) { this.handle(e); } finally { this.busy.set(false); }
  }

  async acknowledge() {
    this.busy.set(true);
    try { await this.api.post(`/api/planning/records/${this.recordId()}/midyear/acknowledge`, { text: this.ackComment }); this.ackComment = ''; this.s.say('أكّدت الاطلاع على المراجعة.'); await this.load(this.recordId()!); }
    catch (e) { this.s.fail(e); } finally { this.busy.set(false); }
  }

  async notice() {
    const text = prompt('إخطار بعدم إجراء المراجعة نصف السنوية. يصل للمدير ومختص إدارة الأداء. تعليق اختياري:');
    if (text === null) return;
    try { await this.api.post(`/api/planning/records/${this.recordId()}/midyear/notice`, { text }); this.s.say('أُرسل الإخطار.'); await this.load(this.recordId()!); }
    catch (e) { this.s.fail(e); }
  }

  async reopenMidyear() {
    const reason = prompt('سبب إعادة فتح المراجعة (إلزامي):');
    if (!reason?.trim()) return;
    try { await this.api.post(`/api/planning/records/${this.recordId()}/midyear/reopen`, { reason }); this.s.say('أُعيد فتح المراجعة.'); await this.load(this.recordId()!); }
    catch (e) { this.s.fail(e); }
  }

  // ---------------------------------------------------------------- تقييم نهاية العام (PR-06)
  yKey(i: { itemType: string; itemKey: number }) { return `${i.itemType}:${i.itemKey}`; }
  yScale(i: YItem) { return this.s.scale(i.itemType === 'element' ? 'competency' : i.itemType === 'standard' ? 'standard' : i.kind === 'qual' ? 'qual' : 'goal'); }
  yLabel(i: YItem, l: number | null | undefined) { return l ? `${l} — ${this.yScale(i).find(x => x.level === l)?.name ?? ''}` : '—'; }
  yLevel(i: YItem) { return this.yeCalc()?.levels[this.yKey(i)] ?? (i.kind === 'smart' || i.kind === 'binary' ? null : i.rating); }
  yAch(i: YItem) { const a = this.yeCalc()?.achievements[this.yKey(i)]; return a === null || a === undefined ? '' : (a * 100).toFixed(2) + '%'; }
  yGroups() {
    const out: { name: string; comp: number | null; items: YItem[] }[] = [];
    for (const i of this.ye?.items ?? []) {
      const name = i.itemType === 'element' ? `الجدارات — ${i.competencyName}` : i.group;
      let g = out.find(x => x.name === name); if (!g) out.push(g = { name, comp: i.competencyId, items: [] }); g.items.push(i);
    }
    return out;
  }
  compValue(id: number | null) { const v = id === null ? undefined : this.yeCalc()?.competencies[String(id)]; return v === undefined ? '' : v.toFixed(2); }
  pct(x: number | null | undefined) { return x === null || x === undefined ? '—' : (x * 100).toFixed(2) + '%'; }
  finalLabel(l: number | null | undefined) { return l ? `${l} — ${this.s.scale('final').find(x => x.level === l)?.name ?? ''}` : '—'; }
  yFiles(i: YItem | null, owner: string) { return (this.f()?.yearend?.attachments ?? []).filter(a => a.owner === owner && (i === null ? a.itemType === null : a.itemType === i.itemType && a.itemKey === i.itemKey)); }

  private yBody(submit: boolean) {
    const y = this.ye!;
    return {
      submit,
      items: y.items.map(i => ({ itemType: i.itemType, itemKey: i.itemKey, actual: i.actual === null || (i.actual as unknown) === '' ? null : +i.actual, outcome: i.outcome, evidence: i.evidence, rating: i.rating, justification: i.justification })),
      competencies: Object.entries(y.comps).map(([k, v]) => ({ competencyId: +k, justification: v })),
      devAssessment: y.dev, nextSteps: y.next, recommendedAction: y.action || null, attachments: y.files,
    };
  }

  yTouch() {
    clearTimeout(this.previewTimer);
    this.previewTimer = setTimeout(async () => {
      try { this.yeCalc.set(await this.api.post<YCalc>(`/api/planning/records/${this.recordId()}/yearend/preview`, this.yBody(false))); } catch { /* المعاينة اختيارية */ }
    }, 350);
  }

  async yPickFiles(ev: Event, i: YItem | null) {
    const input = ev.target as HTMLInputElement;
    const list = Array.from(input.files ?? []);
    if (list.some(f => f.size > 5 * 1024 * 1024)) { this.s.say('حجم الملف يتجاوز 5 ميجابايت.', true); input.value = ''; return; }
    const read = (f: File) => new Promise<YAttach>((ok, bad) => {
      const r = new FileReader();
      r.onload = () => ok({ itemType: i?.itemType ?? null, itemKey: i?.itemKey ?? null, fileName: f.name, contentType: f.type, base64: String(r.result).split(',')[1] ?? '' });
      r.onerror = () => bad(r.error); r.readAsDataURL(f);
    });
    try { this.ye!.files.push(...await Promise.all(list.map(read))); this.yTouch(); this.rev.update(v => v + 1); } catch { this.s.say('تعذّرت قراءة الملف.', true); }
  }

  async ySave(submit: boolean) {
    if (submit && !confirm('بعد الرفع يراجع مدير المدير التقييم، ولا تعدّله إلا إذا أُعيد إليك. هل تتابع؟')) return;
    this.busy.set(true); this.lastIssues.set(null);
    try {
      await this.api.put(`/api/planning/records/${this.recordId()}/yearend`, this.yBody(submit));
      this.s.say(submit ? 'رُفع التقييم لمدير المدير.' : 'حُفظت مسودة التقييم.');
      await this.load(this.recordId()!);
    } catch (e) { this.handle(e); } finally { this.busy.set(false); }
  }

  async ySelf(submit: boolean) {
    const y = this.ye!;
    if (submit && !confirm('بعد التقديم لا يُعدَّل التقييم الذاتي. هل تتابع؟')) return;
    this.busy.set(true);
    try {
      await this.api.put(`/api/planning/records/${this.recordId()}/yearend/self`, {
        submit, summary: y.summary, items: y.items.filter(i => i.kind !== 'extra').map(i => ({ itemType: i.itemType, itemKey: i.itemKey, selfRating: i.selfRating, selfNote: i.selfNote })),
        attachments: y.files.map(a => ({ ...a, itemType: null, itemKey: null })),
      });
      this.s.say(submit ? 'قُدّم تقييمك الذاتي.' : 'حُفظت المسودة.');
      await this.load(this.recordId()!);
    } catch (e) { this.s.fail(e); } finally { this.busy.set(false); }
  }

  async yAdjust(i: YItem) {
    const v = prompt(`المستوى الجديد لـ «${i.title}» (1 إلى ${i.maxRating}):`);
    if (!v) return;
    const reason = prompt('سبب التعديل (إلزامي، ويراه المدير المباشر):');
    if (!reason?.trim()) return;
    try { await this.api.post(`/api/planning/records/${this.recordId()}/yearend/adjust`, { itemType: i.itemType, itemKey: i.itemKey, rating: +v, reason }); this.s.say('عُدّل البند وأُبلغ المدير.'); await this.load(this.recordId()!); }
    catch (e) { this.s.fail(e); }
  }

  async yDecide(action: 'approve' | 'return' | 'reopen') {
    let reason: string | null = '';
    if (action !== 'approve') { reason = prompt(action === 'return' ? 'سبب الإعادة للمدير (إلزامي):' : 'سبب إعادة الفتح (إلزامي):'); if (!reason?.trim()) return; }
    else if (!confirm('اعتماد التقييم الأولي ومضيّه إلى المعايرة؟')) return;
    try { await this.api.post(`/api/planning/records/${this.recordId()}/yearend/${action}`, { reason }); this.s.say({ approve: 'اعتُمد التقييم الأولي.', return: 'أُعيد التقييم للمدير.', reopen: 'أُعيد فتح التقييم.' }[action]); await this.load(this.recordId()!); }
    catch (e) { this.handle(e); }
  }

  async ySickLeave() {
    const d = prompt('أيام الإجازة المرضية في الدورة (SC-05، SC-06):', String(this.f()?.yearend?.sickLeaveDays ?? ''));
    if (d === null) return;
    const reason = prompt('المرجع (رقم القرار أو مصدر البيانات):');
    if (!reason?.trim()) return;
    try { await this.api.put(`/api/planning/records/${this.recordId()}/sick-leave`, { days: d === '' ? null : +d, reason }); this.s.say('سُجّلت أيام الإجازة.'); await this.load(this.recordId()!); }
    catch (e) { this.s.fail(e); }
  }

  async saveMeeting() {
    this.busy.set(true);
    try { await this.api.put(`/api/planning/records/${this.recordId()}/result-meeting`, { meetingDate: this.meet.date || null, diffReason: this.meet.diff, devSummary: this.meet.dev }); this.s.say('وُثّق اجتماع النتيجة.'); await this.load(this.recordId()!); }
    catch (e) { this.s.fail(e); } finally { this.busy.set(false); }
  }

  async ackResult() {
    try { await this.api.post(`/api/planning/records/${this.recordId()}/result/acknowledge`); this.s.say('أكّدت الاطلاع على نتيجتك.'); await this.load(this.recordId()!); }
    catch (e) { this.s.fail(e); }
  }

  async yDownload(a: { id: number; fileName: string }) { try { await this.api.download(`/api/yearend/attachments/${a.id}`, a.fileName); } catch (e) { this.s.fail(e); } }

  // ---------------------------------------------------------------- المراجعات الدورية (PR-03)
  async saveCheckin(phase: string) {
    const c = this.ck[phase];
    this.busy.set(true);
    try {
      await this.api.put(`/api/planning/records/${this.recordId()}/checkins/${phase}`, { meetingDate: c.meetingDate || null, progress: c.progress, note: c.note });
      this.s.say('حُفظت ملاحظة المراجعة.');
      await this.load(this.recordId()!);
    } catch (e) { this.s.fail(e); } finally { this.busy.set(false); }
  }

  private handle(e: unknown) {
    if (e instanceof ApiError && e.issues.length) { this.lastIssues.set(e.issues); this.s.say('لم يُرسل: صحّح المخالفات المعروضة أعلى النموذج.', true); window.scrollTo({ top: 0, behavior: 'smooth' }); }
    else this.s.fail(e);
  }
}
