// اختبار شامل في المتصفح على الخادم الحقيقي ببيانات تجريبية: يطلق الدورة، ثم يملأ موظف نموذج التخطيط من الواجهة
// ويرسله، ويعتمده مشرفه، ويوافق عليه الموظف؛ ويلتقط صوراً للصفحات الرئيسية في مجلد shots.
import { chromium } from 'playwright';
import { mkdirSync } from 'node:fs';

const URL = process.env.E2E_URL ?? 'http://localhost:5080';
const ADMIN = [process.env.E2E_ADMIN_EMAIL, process.env.E2E_ADMIN_PASSWORD];
const DEMO = process.env.E2E_DEMO_PASSWORD;
mkdirSync('shots', { recursive: true });
const fail = (m) => { console.error('::error title=e2e::' + m); process.exit(1); };

async function api(token, method, path, body) {
  const r = await fetch(URL + path, { method, headers: { 'Content-Type': 'application/json', ...(token ? { Authorization: 'Bearer ' + token } : {}) }, body: body ? JSON.stringify(body) : undefined });
  const t = await r.text();
  if (!r.ok) fail(`${method} ${path} → ${r.status} ${t}`);
  return t ? JSON.parse(t) : null;
}
const token = async (email, password) => (await api(null, 'POST', '/api/auth/login', { email, password })).token;

// تهيئة: إطلاق دورة 2027
const admin = await token(...ADMIN);
const cycles = await api(admin, 'GET', '/api/cycles');
const cycle = cycles.find(c => c.year === 2027);
await api(admin, 'POST', `/api/cycles/${cycle.id}/sync`);
// الإطلاق وفتح المراحل بطلب من مدير النظام يعتمده المدير التنفيذي للموارد البشرية
const hrExec = await token('h001@demo.gac', DEMO);
const approved = async (path) => { const r = await api(admin, 'POST', path, { reason: 'e2e' }); await api(hrExec, 'POST', `/api/cycles/requests/${r.requestId}/decide`, { decision: 'approve' }); };
await approved(`/api/cycles/${cycle.id}/launch`);

const browser = await chromium.launch();
const ctx = await browser.newContext({ locale: 'ar-SA', viewport: { width: 1360, height: 900 } });
const page = await ctx.newPage();
const errors = [];
page.on('pageerror', e => errors.push(e.message));
page.on('console', m => { if (m.type() === 'error' && !m.text().includes('fonts.g')) errors.push(m.text()); });
page.on('dialog', d => d.accept());
const shot = (name) => page.screenshot({ path: `shots/${name}.png`, fullPage: true });

async function login(email, password) {
  await page.goto(URL + '/#/home');
  await page.evaluate(() => sessionStorage.clear());
  await page.reload();
  await page.getByLabel('البريد الإلكتروني').fill(email);
  await page.getByLabel('كلمة المرور').fill(password);
  await page.getByRole('button', { name: 'دخول' }).click();
  await page.getByRole('navigation').waitFor();
}
const toast = async (text) => { await page.locator('.toast', { hasText: text }).waitFor({ timeout: 10000 }); };

await page.goto(URL);
await shot('01-login');

// الموظف يملأ النموذج من الواجهة
await login('t005@demo.gac', DEMO);
await page.getByRole('button', { name: 'فتح النموذج' }).waitFor();
await shot('02-home-employee');
await page.getByRole('button', { name: 'فتح النموذج' }).click();
await page.getByRole('heading', { name: /نموذج تخطيط الأداء/ }).waitFor();
for (let i = 0; i < 4; i++) {
  await page.getByRole('button', { name: 'إضافة هدف ذكي' }).click();
  const g = page.locator('.goal-card.smart').nth(i);
  await g.getByLabel('نص الهدف').fill(`رفع نسبة إنجاز طلبات التطوير ${i + 1}`);
  await g.getByLabel('نوع المستهدف').selectOption({ label: 'نسبة' });
  await g.getByLabel('القيمة المستهدفة').fill('90');
  await g.getByLabel('اتجاه المؤشر').selectOption({ label: 'الأعلى أفضل' });
  await g.getByLabel('معادلة القياس').fill('المنجز ÷ المستهدف');
  await g.getByLabel('مصدر البيانات').fill('نظام إدارة الطلبات');
  await g.getByLabel('الوزن %').fill('25');
}
await page.getByRole('button', { name: 'إضافة بند تطوير' }).click();
const d = page.locator('.goal-card:not(.smart):not(.qual)').first();
await d.getByLabel(/^الجدارة/).selectOption({ index: 1 });
await d.getByLabel('العنصر').selectOption({ index: 1 });
await d.getByLabel('الأولوية').selectOption({ label: 'عالية' });
await d.getByLabel('الإتقان الحالي').selectOption({ index: 1 });
await d.getByLabel('الإتقان المستهدف').selectOption({ index: 2 });
await d.getByLabel('الربع المستهدف').selectOption({ index: 2 });
await d.getByLabel('الهدف التطويري').fill('تحسين مهارة الإنصات الفعّال');
await d.getByLabel('تدريب داخلي').check();
await d.getByLabel('قراءة').check();
await d.getByLabel('النشاط').fill('حضور برنامج التواصل الداخلي');
await d.getByLabel('مقياس الإنجاز').fill('إكمال البرنامج بنجاح');
await shot('03-plan-filled');
await page.getByRole('button', { name: 'إرسال للمدير' }).click();
await toast('أُرسلت الأهداف');
const recordId = Number(page.url().split('/').pop());
await shot('04-plan-submitted');

// المشرف (المدير المباشر) يراجع ويعتمد
await login('t003@demo.gac', DEMO);
await page.getByRole('button', { name: 'فريقي' }).click();
await page.getByRole('heading', { name: 'موظفوك المباشرون' }).waitFor();
await shot('05-team');
await page.goto(URL + '/#/plan/' + recordId);
await page.getByRole('button', { name: 'اعتماد الأهداف' }).waitFor();
await shot('06-manager-review');
await page.getByRole('button', { name: 'اعتماد الأهداف' }).click();
await toast('اعتُمدت الأهداف');

// مدير المدير يطّلع ويبدي ملاحظة
await login('t002@demo.gac', DEMO);
await page.goto(URL + '/#/plan/' + recordId);
await page.getByLabel(/ملاحظتك على أهداف الموظف/).fill('اربط الهدف الأول بمؤشر رضا المستفيدين.');
await page.getByRole('button', { name: 'إرسال الملاحظة' }).click();
await toast('أُرسلت الملاحظة');

// الموظف يوافق
await login('t005@demo.gac', DEMO);
await page.goto(URL + '/#/plan/' + recordId);
await page.getByRole('button', { name: /أوافق على الأهداف/ }).click();
await toast('اعتُمد تخطيط أدائك');
await shot('07-plan-approved');
const f = await api(await token('t005@demo.gac', DEMO), 'GET', `/api/planning/records/${recordId}`);
if (f.record.state !== 'approved') fail('expected approved, got ' + f.record.state);

// المرحلة الثانية: المشرف يعدّل الأهداف المعتمدة مباشرة خلال الربع الأول، فيُحفظ إصدار جديد ويُبلَّغ الموظف
await login('t003@demo.gac', DEMO);
await page.goto(URL + '/#/plan/' + recordId);
await page.getByRole('button', { name: 'تعديل الأهداف' }).click();
const first = page.locator('.goal-card.smart').first();
await first.getByLabel('نص الهدف').fill('رفع نسبة إنجاز طلبات التطوير في وقتها المحدد مع توثيق أسباب أي تأخير ومعالجتها مع الجهة الطالبة قبل نهاية كل ربع');
await page.getByLabel(/سبب التغيير/).fill('توسيع نطاق الهدف ليشمل معالجة أسباب التأخير.');
await shot('16-direct-change');
await page.getByRole('button', { name: 'حفظ التعديل وإبلاغ الموظف' }).click();
await toast('عُدّلت الأهداف');
await page.getByRole('heading', { name: 'سجل إصدارات الأهداف' }).waitFor();
await page.getByRole('heading', { name: 'المراجعات الدورية' }).scrollIntoViewIfNeeded();
await shot('17-versions');
const f2 = await api(await token('t005@demo.gac', DEMO), 'GET', `/api/planning/records/${recordId}`);
if (f2.record.planVersion !== 2 || f2.versions[0].kind !== 'direct') fail('expected version 2 from a direct change');

// المرحلة الثالثة: فتح المراجعة نصف السنوية، فيوثّقها المشرف من الواجهة، ويطّلع الموظف ويؤكد
await approved(`/api/cycles/${cycle.id}/phases/midyear/open`);
await login('t003@demo.gac', DEMO);
await page.goto(URL + '/#/plan/' + recordId);
const my = page.locator('#midyear');
await my.getByLabel('تاريخ اجتماع المراجعة').fill(new Date().toISOString().slice(0, 10));
for (const sel of await my.getByLabel(/^التقييم المبدئي/).all()) await sel.selectOption({ index: 3 });
for (const t of await my.getByLabel('الإنجاز حتى تاريخه').all()) await t.fill('أُنجز نحو نصف المستهدف في موعده.');
await my.getByLabel('الفجوات').fill('تأخر طفيف في الهدف الثاني بسبب تغيّر الأولويات.');
await my.getByLabel('الخطة التصحيحية').fill('مراجعة أسبوعية للهدف الثاني حتى نهاية الربع الثالث.');
await my.getByLabel(/التقدير المبدئي العام/).selectOption({ index: 3 });
await shot('19-midyear-form');
await my.getByRole('button', { name: 'توثيق المراجعة' }).click();
await toast('وُثّقت المراجعة');
await login('t005@demo.gac', DEMO);
await page.goto(URL + '/#/plan/' + recordId);
await page.locator('#midyear').getByRole('button', { name: /أؤكد الاطلاع/ }).click();
await toast('أكّدت الاطلاع');
await page.locator('#midyear').scrollIntoViewIfNeeded();
await shot('20-midyear-employee');
const f3 = await api(await token('t005@demo.gac', DEMO), 'GET', `/api/planning/records/${recordId}`);
if (f3.midyear.state !== 'acknowledged' || f3.midyear.overallPrelim !== null) fail('midyear: expected acknowledged and hidden overall rating');

// المرحلة الرابعة: فتح تقييم نهاية العام؛ الموظف يقدّم تقييمه الذاتي، والمشرف يقيّم من الواجهة، ومدير المدير يعتمد
await approved(`/api/cycles/${cycle.id}/phases/yearend/open`);
await login('t005@demo.gac', DEMO);
await page.goto(URL + '/#/plan/' + recordId);
await page.locator('#yearend').getByRole('button', { name: 'تقديم التقييم الذاتي' }).click();
await toast('قُدّم تقييمك الذاتي');
await login('t003@demo.gac', DEMO);
await page.goto(URL + '/#/plan/' + recordId);
const ye = page.locator('#yearend');
await ye.getByLabel('المنجز الفعلي').first().waitFor();
for (const i of await ye.getByLabel('المنجز الفعلي').all()) await i.fill('90');
for (const i of await ye.getByLabel('الدليل: مرجع البيانات').all()) await i.fill('تقرير نظام إدارة الطلبات');
for (const sel of await ye.getByLabel(/^المستوى/).all()) await sel.selectOption({ index: 2 });
await ye.getByLabel('تقييم إنجاز خطة التطوير').fill('أكمل برنامج التواصل الداخلي.');
await ye.getByLabel('الخطوات القادمة').fill('برنامج متقدم في تحليل البيانات.');
await ye.getByLabel(/الإجراء الموصى به/).selectOption({ index: 1 });
await page.waitForTimeout(800);
await ye.locator('.calc').waitFor();
await ye.scrollIntoViewIfNeeded();
await shot('23-yearend-manager');
await ye.getByRole('button', { name: 'رفع التقييم لمدير المدير' }).click();
await toast('رُفع التقييم');
await login('t002@demo.gac', DEMO);
await page.getByRole('button', { name: 'تقييم نهاية العام' }).click();
await page.waitForTimeout(800);
await shot('24-yearend-next-level');
await page.goto(URL + '/#/plan/' + recordId);
await page.locator('#yearend').getByRole('button', { name: 'اعتماد التقييم الأولي' }).click();
await toast('اعتُمد التقييم الأولي');
const f4 = await api(await token('t005@demo.gac', DEMO), 'GET', `/api/planning/records/${recordId}`);
if (f4.yearend.state !== 'approved' || f4.yearend.calc !== null || f4.yearend.items.some(i => i.rating !== null)) fail('yearend: expected approved and hidden from the employee');

// RP-03: تصدير سجل تغيير الأهداف ملف Excel (يُحفظ مع الصور للفحص)
{
  const r = await fetch(URL + `/api/changes/export?cycleId=${cycle.id}`, { headers: { Authorization: 'Bearer ' + admin } });
  if (!r.ok) fail('export ' + r.status);
  const { writeFileSync } = await import('node:fs');
  writeFileSync('shots/rp03.xlsx', Buffer.from(await r.arrayBuffer()));
}

// صفحات الإدارة
await login(...ADMIN);
for (const [p, n] of [['compliance', '08-compliance'], ['roster', '09-roster'], ['cycle', '10-cycle-settings'], ['import', '11-import'], ['users', '12-users'], ['audit', '13-audit'], ['changes', '18-changes'], ['midyear', '21-midyear-compliance'], ['lowperf', '22-lowperf'], ['yearend', '25-yearend-hr'], ['calibration', '26-calibration'], ['release', '27-release'], ['grievances', '28-grievances'], ['special', '29-special-cases'], ['reports', '30-reports'], ['reports/RP-01', '31-rp01-compliance'], ['reports/RP-02', '32-rp02-goal-quality']]) {
  await page.goto(URL + '/#/' + p);
  await page.waitForTimeout(800);
  await shot(n);
}
// المختص يسجّل حالة خاصة من نموذج الموظف (PR-11)
await page.goto(URL + '/#/plan/' + recordId);
await page.waitForTimeout(800);
if (await page.locator('#special').count()) await page.locator('#special').scrollIntoViewIfNeeded();
await shot('33-special-case-form');

await page.goto(URL + '/#/cycle');
await page.getByRole('tab', { name: 'مصفوفة الجدارات' }).click();
await shot('14-matrix');

// النائب يرى لوحة الالتزام
await login('d001@demo.gac', DEMO);
await page.getByRole('button', { name: 'الالتزام بالتخطيط' }).click();
await page.waitForTimeout(800);
await shot('15-deputy-compliance');

await browser.close();
if (errors.length) fail('browser errors: ' + errors.join(' | '));
console.log('e2e passed; record', recordId);
