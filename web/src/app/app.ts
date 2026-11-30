import { Component, computed, effect, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api } from './core/api';
import { State } from './core/state';
import { Icon } from './shared/icon';
import { HomePage } from './pages/home';
import { PlanPage } from './pages/plan';
import { TeamPage } from './pages/team';
import { CompliancePage } from './pages/compliance';
import { CyclePage } from './pages/cycle';
import { RosterPage } from './pages/roster';
import { ImportPage } from './pages/import';
import { UsersPage } from './pages/users';
import { AuditPage } from './pages/audit';
import { ChangesPage } from './pages/changes';
import { MidyearPage } from './pages/midyear';
import { LowPerfPage } from './pages/lowperf';
import { YearendPage } from './pages/yearend';
import { CalibrationPage } from './pages/calibration';
import { ReleasePage } from './pages/release';
import { GrievancesPage } from './pages/grievances';
import { SpecialPage } from './pages/special';
import { ReportsPage } from './pages/reports';

interface NavItem { key: string; label: string; icon: string; show: () => boolean; }

@Component({
  selector: 'app-root',
  imports: [FormsModule, Icon, HomePage, PlanPage, TeamPage, CompliancePage, CyclePage, RosterPage, ImportPage, UsersPage, AuditPage, ChangesPage, MidyearPage, LowPerfPage, YearendPage, CalibrationPage, ReleasePage, GrievancesPage, SpecialPage, ReportsPage],
  template: `
@if (!api.token()) {
  <main class="login">
    <section class="login-brand">
      <img src="logo-white.png" alt="الهيئة العامة للمنافسة">
      <h1>نظام الأداء السنوي</h1>
      <p>تخطيط الأداء وتقييمه واعتماده في دورة واحدة</p>
    </section>
    <section class="login-panel">
      <form class="login-form" (ngSubmit)="login()">
        <h2>تسجيل الدخول</h2>
        <label class="field">البريد الإلكتروني<input name="email" type="email" dir="ltr" autocomplete="username" [(ngModel)]="email" required></label>
        <label class="field">كلمة المرور<input name="password" type="password" dir="ltr" autocomplete="current-password" [(ngModel)]="password" required></label>
        @if (error()) { <p class="form-error" role="alert">{{ error() }}</p> }
        <button class="btn primary block" type="submit" [disabled]="busy()">دخول</button>
      </form>
    </section>
  </main>
} @else if (!s.boot()) {
  <p class="empty">جارٍ التحميل…</p>
} @else if (s.me()?.mustChangePassword) {
  <main class="login">
    <section class="login-brand"><img src="logo-white.png" alt="الهيئة العامة للمنافسة"><h1>نظام الأداء السنوي</h1></section>
    <section class="login-panel">
      <form class="login-form" (ngSubmit)="changePassword()">
        <h2>غيّر كلمة المرور المؤقتة</h2>
        <p class="sub">هذا أول دخول لك، فاختر كلمة مرور جديدة من ثمانية أحرف على الأقل.</p>
        <label class="field">كلمة المرور الحالية<input name="current" type="password" dir="ltr" [(ngModel)]="password"></label>
        <label class="field">كلمة المرور الجديدة<input name="next" type="password" dir="ltr" autocomplete="new-password" [(ngModel)]="next"></label>
        @if (error()) { <p class="form-error" role="alert">{{ error() }}</p> }
        <button class="btn primary block" type="submit" [disabled]="busy()">حفظ</button>
      </form>
    </section>
  </main>
} @else {
  <a class="skip" href="#main">انتقل إلى المحتوى</a>
  <div class="shell" [class.open]="menuOpen()">
    <aside class="side">
      <div class="side-brand"><img src="logo-white.png" alt="الهيئة العامة للمنافسة"><span>نظام الأداء السنوي</span></div>
      <nav aria-label="القائمة الرئيسية">
        @for (n of nav(); track n.key) {
          <button class="nav-item" [class.on]="page() === n.key" (click)="s.go(n.key); menuOpen.set(false)"><app-icon [name]="n.icon"/>{{ n.label }}</button>
        }
      </nav>
      <button class="nav-item logout" (click)="logout()"><app-icon name="logout"/>تسجيل الخروج</button>
    </aside>
    <div class="main">
      <header class="top">
        <button class="icon-btn menu" aria-label="القائمة" (click)="menuOpen.set(!menuOpen())"><app-icon name="menu"/></button>
        <div class="period">
          <label class="sr" for="cycle">الدورة</label>
          <select id="cycle" [ngModel]="s.cycleId()" (ngModelChange)="s.cycleId.set(+$event)">
            @for (c of s.boot()!.cycles; track c.id) { <option [ngValue]="c.id">{{ c.name }}</option> }
          </select>
          @if (s.cycle(); as c) { <span class="badge" [class.ok]="c.status === 'open'">{{ c.status === 'open' ? 'مطلقة' : c.status === 'draft' ? 'مسودة' : 'مغلقة' }}</span> }
        </div>
        <div class="top-end">
          <button class="icon-btn bell" aria-label="الإشعارات" (click)="toggleNotes()"><app-icon name="bell"/>@if (s.boot()!.unread) { <span class="dot-count">{{ s.boot()!.unread }}</span> }</button>
          <div class="user-chip"><app-icon name="user"/><span><b>{{ s.me()!.displayName }}</b><small>{{ roleLabel() }}</small></span></div>
        </div>
        @if (notesOpen()) {
          <div class="notes-pop" role="dialog" aria-label="الإشعارات">
            @for (n of notes(); track n.id) {
              <button class="note-row" [class.unread]="!n.readAt" (click)="openNote(n)"><b>{{ n.title }}</b><span>{{ n.body }}</span></button>
            } @empty { <p class="empty">لا إشعارات.</p> }
          </div>
        }
      </header>
      <main class="content" id="main">
        @switch (page()) {
          @case ('home') { <app-home/> }
          @case ('plan') { <app-plan [recordId]="arg()"/> }
          @case ('team') { <app-team/> }
          @case ('compliance') { <app-compliance/> }
          @case ('cycle') { <app-cycle/> }
          @case ('roster') { <app-roster/> }
          @case ('import') { <app-import/> }
          @case ('users') { <app-users/> }
          @case ('audit') { <app-audit/> }
          @case ('changes') { <app-changes [requestId]="arg()"/> }
          @case ('midyear') { <app-midyear/> }
          @case ('lowperf') { <app-lowperf [fileId]="arg()"/> }
          @case ('yearend') { <app-yearend/> }
          @case ('calibration') { <app-calibration [unitId]="arg()"/> }
          @case ('release') { <app-release/> }
          @case ('grievances') { <app-grievances [grievanceId]="arg()"/> }
          @case ('special') { <app-special/> }
          @case ('reports') { <app-reports [code]="argText()"/> }
          @default { <app-home/> }
        }
      </main>
    </div>
  </div>
}
@if (s.toast(); as t) { <div class="toast" [class.err]="t.err" role="status">{{ t.text }}</div> }
`,
})
export class App {
  readonly api = inject(Api);
  readonly s = inject(State);
  email = ''; password = ''; next = '';
  readonly error = signal('');
  readonly busy = signal(false);
  readonly menuOpen = signal(false);
  readonly notesOpen = signal(false);
  readonly notes = signal<{ id: number; title: string; body: string; readAt: string | null; cycleEmployeeId: number | null }[]>([]);
  readonly page = computed(() => this.s.route()[0]);
  readonly argText = computed(() => this.s.route()[1] ?? null);
  readonly arg = computed(() => Number(this.s.route()[1] ?? 0) || null);

  private readonly items: NavItem[] = [
    { key: 'home', label: 'الرئيسية', icon: 'home', show: () => true },
    { key: 'team', label: 'فريقي', icon: 'users', show: () => (this.s.boot()?.directReports ?? 0) + (this.s.boot()?.nextLevelReports ?? 0) > 0 },
    { key: 'compliance', label: 'الالتزام بالتخطيط', icon: 'chart', show: () => this.s.has('admin', 'specialist', 'hr_exec', 'deputy', 'ceo') || (this.s.boot()?.nextLevelReports ?? 0) > 0 },
    { key: 'midyear', label: 'المراجعة نصف السنوية', icon: 'report', show: () => this.s.has('admin', 'specialist', 'hr_exec', 'deputy', 'ceo') || (this.s.boot()?.nextLevelReports ?? 0) > 0 },
    { key: 'yearend', label: 'تقييم نهاية العام', icon: 'chart', show: () => this.s.has('admin', 'specialist', 'hr_exec') || (this.s.boot()?.nextLevelReports ?? 0) > 0 },
    { key: 'calibration', label: 'المعايرة', icon: 'target', show: () => this.s.has('admin', 'specialist', 'hr_exec', 'deputy', 'ceo') || (this.s.boot()?.calibrationUnits ?? 0) > 0 },
    { key: 'release', label: 'اعتماد النتائج', icon: 'check', show: () => this.s.has('admin', 'specialist', 'hr_exec', 'deputy', 'ceo') },
    { key: 'grievances', label: 'التظلمات', icon: 'report', show: () => this.s.has('admin', 'specialist', 'hr_exec', 'ceo') || (this.s.boot()?.grievanceCommittee ?? 0) > 0 },
    { key: 'special', label: 'الحالات الخاصة', icon: 'log', show: () => this.s.has('admin', 'specialist', 'hr_exec') },
    { key: 'reports', label: 'التقارير', icon: 'chart', show: () => true },
    { key: 'lowperf', label: 'متابعة الأداء المنخفض', icon: 'goal', show: () => this.s.has('admin', 'specialist', 'hr_exec') || (this.s.boot()?.directReports ?? 0) + (this.s.boot()?.nextLevelReports ?? 0) > 0 },
    { key: 'changes', label: 'طلبات تغيير الأهداف', icon: 'edit', show: () => this.s.has('admin', 'specialist', 'hr_exec') || (this.s.boot()?.directReports ?? 0) > 0 },
    { key: 'cycle', label: 'إعدادات الدورة', icon: 'target', show: () => this.s.has('admin', 'specialist') },
    { key: 'roster', label: 'المشمولون', icon: 'table', show: () => this.s.has('admin', 'specialist', 'hr_exec', 'ceo') },
    { key: 'import', label: 'استيراد الموظفين', icon: 'tree', show: () => this.s.has('admin', 'specialist') },
    { key: 'users', label: 'الحسابات والتفويض', icon: 'lock', show: () => true },
    { key: 'audit', label: 'سجل التدقيق', icon: 'log', show: () => this.s.has('admin', 'specialist') },
  ];
  readonly nav = computed(() => { this.s.boot(); return this.items.filter(i => i.show()); });
  readonly roleLabel = computed(() => {
    const b = this.s.boot();
    const r = b?.roles.filter(x => b.me.roles.includes(x.code)).map(x => x.name) ?? [];
    return r.length ? r.join('، ') : b?.employee?.jobTitle ?? '';
  });

  constructor() {
    effect(() => { if (this.api.token() && !this.s.boot()) this.s.load().catch(e => this.s.fail(e)); });
    effect(() => { if (!this.api.token()) this.s.boot.set(null); });
  }

  async login() {
    this.error.set(''); this.busy.set(true);
    try { await this.api.login(this.email.trim(), this.password); await this.s.load(); }
    catch (e) { this.error.set(e instanceof Error ? e.message : 'تعذّر الدخول.'); }
    finally { this.busy.set(false); }
  }

  async changePassword() {
    this.error.set(''); this.busy.set(true);
    try { await this.api.post('/api/auth/password', { current: this.password, next: this.next }); this.password = this.next = ''; await this.s.load(); this.s.say('تغيّرت كلمة المرور.'); }
    catch (e) { this.error.set(e instanceof Error ? e.message : 'تعذّر الحفظ.'); }
    finally { this.busy.set(false); }
  }

  async toggleNotes() {
    this.notesOpen.set(!this.notesOpen());
    if (this.notesOpen()) {
      this.notes.set(await this.api.get('/api/notifications'));
      if (this.s.boot()!.unread) { await this.api.post('/api/notifications/read'); this.s.boot.update(b => b && { ...b, unread: 0 }); }
    }
  }

  openNote(n: { cycleEmployeeId: number | null }) {
    this.notesOpen.set(false);
    if (n.cycleEmployeeId) this.s.go('plan', n.cycleEmployeeId);
  }

  logout() { this.api.setToken(null); this.email = this.password = ''; this.s.go('home'); }
}
