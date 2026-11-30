import { Injectable, computed, inject, signal } from '@angular/core';
import { Api, ApiError } from './api';

export interface Named { id: number; name: string; }
export interface ExecDept { id: number; name: string; shortName: string; sortOrder: number; }
export interface Department { id: number; execDeptId: number; name: string; isActive: boolean; }
export interface Cycle { id: number; year: number; name: string; status: 'draft' | 'open' | 'closed'; startDate: string; endDate: string; isArchive: boolean; launchedAt: string | null; }
export interface ListItem { listCode: string; code: string; name: string; }
export interface Scale { scaleCode: string; level: number; name: string; description: string; }
export interface WfState { stage: string; code: string; name: string; owner: string | null; }
export interface Me { userId: number; displayName: string; email: string; employeeId: number | null; roles: string[]; mustChangePassword: boolean; seesAll: boolean; }
export interface Bootstrap {
  me: Me; sector: { id: number; name: string }; execDepts: ExecDept[]; departments: Department[];
  roles: { code: string; name: string; description: string }[]; lists: ListItem[]; scales: Scale[]; states: WfState[];
  cycles: Cycle[]; unread: number; employee: { id: number; employeeNo: string; fullName: string; jobTitle: string; execDeptId: number | null } | null;
  directReports: number; nextLevelReports: number; calibrationUnits: number; grievanceCommittee: number; openTasks: number;
}

/** حالة التطبيق المشتركة: بيانات البدء، والدورة المختارة، والتنقل، والتنبيهات. */
@Injectable({ providedIn: 'root' })
export class State {
  private api = inject(Api);
  readonly boot = signal<Bootstrap | null>(null);
  readonly cycleId = signal<number | null>(null);
  readonly route = signal<string[]>(this.parse());
  readonly toast = signal<{ text: string; err: boolean } | null>(null);
  private toastTimer: ReturnType<typeof setTimeout> | undefined;

  readonly me = computed(() => this.boot()?.me ?? null);
  readonly cycle = computed(() => this.boot()?.cycles.find(c => c.id === this.cycleId()) ?? null);
  has(...roles: string[]) { return roles.some(r => this.me()?.roles.includes(r)); }

  constructor() {
    window.addEventListener('hashchange', () => this.route.set(this.parse()));
  }

  private parse() { return (location.hash.replace(/^#\/?/, '') || 'home').split('/'); }
  go(...parts: (string | number)[]) { location.hash = '/' + parts.join('/'); }

  async load() {
    const b = await this.api.get<Bootstrap>('/api/bootstrap');
    this.boot.set(b);
    if (!this.cycleId() || !b.cycles.some(c => c.id === this.cycleId())) {
      const open = b.cycles.find(c => c.status === 'open') ?? b.cycles.find(c => !c.isArchive) ?? b.cycles[0];
      this.cycleId.set(open?.id ?? null);
    }
  }

  list(code: string) { return (this.boot()?.lists ?? []).filter(l => l.listCode === code); }
  listName(code: string, item: string | null | undefined) { return this.list(code).find(l => l.code === item)?.name ?? item ?? ''; }
  scale(code: string) { return (this.boot()?.scales ?? []).filter(s => s.scaleCode === code); }
  stageStateName(stage: string, code: string) { return this.boot()?.states.find(s => s.stage === stage && s.code === code)?.name ?? code; }
  stateName(code: string) { return this.boot()?.states.find(s => s.stage === 'planning' && s.code === code)?.name ?? code; }
  execName(id: number | null | undefined) { return this.boot()?.execDepts.find(e => e.id === id)?.shortName ?? ''; }
  deptName(id: number | null | undefined) { return this.boot()?.departments.find(d => d.id === id)?.name ?? ''; }

  say(text: string, err = false) {
    this.toast.set({ text, err });
    clearTimeout(this.toastTimer);
    this.toastTimer = setTimeout(() => this.toast.set(null), err ? 7000 : 3500);
  }
  fail(e: unknown) { this.say(e instanceof ApiError || e instanceof Error ? e.message : 'حدث خطأ غير متوقع.', true); }
}

export const STATE_BADGE: Record<string, string> = {
  awaiting_hr: 'lock', rejected: 'warn', withdrawn: '',
  not_started: '', draft: 'info', returned: 'warn', awaiting_manager: 'lock', awaiting_consent: 'info', approved: 'ok', not_required: '',
};

export function fmtDate(s: string | null | undefined) {
  if (!s) return '';
  const d = new Date(s);
  return isNaN(+d) ? s : d.toLocaleDateString('ar-SA-u-ca-gregory-nu-latn', { year: 'numeric', month: 'short', day: 'numeric' });
}
