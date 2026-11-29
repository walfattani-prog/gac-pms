"""
يولّد db/seed.sql: البيانات المرجعية التي يحتاجها النظام عند أول تشغيل.
المصادر: وثيقة متطلبات الأعمال، ومستند النقاط المحسومة (29 نوفمبر 2026)، وعرض ورشة المدراء (library.json)، ونماذج Excel لعام 2027.
الاستخدام: python3 -I build_seed.py <library.json> <db/seed.sql>
لا يُعدَّل seed.sql يدوياً؛ يُعدَّل هذا الملف ثم يُعاد التوليد.
"""
import json, sys

lib = json.load(open(sys.argv[1], encoding='utf-8'))
out = []
w = out.append


def q(s):
    return "N'" + str(s).replace("'", "''") + "'"


def b(x):
    return '1' if x else '0'


w('-- مولَّد آلياً من tools/library/build_seed.py — لا يُعدَّل يدوياً.')
w('SET NOCOUNT ON;')

# ---------------------------------------------------------------- الهيكل (مطابق للمنصة الربعية)
w("INSERT INTO dbo.Sectors (Id, Name) VALUES (1, N'قطاع الدعم المؤسسي');")
for i, (name, short) in enumerate([
    ('الإدارة التنفيذية لتقنية المعلومات والتحول الرقمي', 'تقنية المعلومات والتحول الرقمي'),
    ('الإدارة التنفيذية للموارد البشرية', 'الموارد البشرية'),
    ('الإدارة التنفيذية للشؤون المالية', 'الشؤون المالية'),
    ('الإدارة التنفيذية للخدمات المساندة', 'الخدمات المساندة'),
    ('الإدارة التنفيذية للتواصل المؤسسي', 'التواصل المؤسسي'),
], 1):
    w(f'INSERT INTO dbo.ExecDepts (Id, SectorId, Name, ShortName, SortOrder) VALUES ({i}, 1, {q(name)}, {q(short)}, {i});')

# ---------------------------------------------------------------- الأدوار المسندة
for i, (code, name, desc) in enumerate([
    ('admin', 'مدير النظام', 'المستخدمون والهيكل والاستيراد والتفويض وسجل التدقيق'),
    ('specialist', 'مختص إدارة الأداء', 'إعدادات الدورة والبنوك، فتح المراحل وإغلاقها، مراجعة المشمولين، تمديد المهل'),
    ('hr_exec', 'المدير التنفيذي للموارد البشرية', 'مراجعة المعايير ونسب التصنيف قبل رفعها'),
    ('deputy', 'نائب الرئيس التنفيذي', 'الاطلاع على نتائج قطاعه وتوزيع مقاعد التصنيف'),
    ('ceo', 'الرئيس التنفيذي', 'اعتماد الأوزان والبنوك والنتائج النهائية'),
    ('committee', 'لجنة التظلمات', 'النظر في التظلمات المحالة'),
], 1):
    w(f'INSERT INTO dbo.Roles (Code, Name, Description, SortOrder) VALUES ({q(code)}, {q(name)}, {q(desc)}, {i});')

# ---------------------------------------------------------------- مكتبة الجدارات
for ci, c in enumerate(lib['competencies'], 1):
    w(f"INSERT INTO dbo.Competencies (Kind, Name, Definition, SortOrder) VALUES ({q(c['kind'])}, {q(c['name'])}, {q(c['definition'])}, {ci});")
    w('DECLARE @c' + str(ci) + ' INT = SCOPE_IDENTITY();')
    for ei, e in enumerate(c['elements'], 1):
        w(f"INSERT INTO dbo.CompetencyElements (CompetencyId, Name, SortOrder) VALUES (@c{ci}, {q(e['name'])}, {ei});")
        w(f'DECLARE @e{ci}_{ei} INT = SCOPE_IDENTITY();')
        for m, t in enumerate(e['levels'], 1):
            w(f'INSERT INTO dbo.ElementIndicators (ElementId, Mastery, [Text]) VALUES (@e{ci}_{ei}, {m}, {q(t)});')

for si, s in enumerate(lib['standards'], 1):
    w(f"INSERT INTO dbo.PerfStandards (Name, SortOrder) VALUES ({q(s['name'])}, {si});")
    w(f'DECLARE @s{si} INT = SCOPE_IDENTITY();')
    for l, t in enumerate(s['levels'], 1):
        w(f'INSERT INTO dbo.PerfStandardLevels (StandardId, [Level], [Text]) VALUES (@s{si}, {l}, {q(t)});')

# ---------------------------------------------------------------- المقاييس (تسميات الإطار — D-10، BR-CFG-10)
LABELS = ['لم يحقق التوقعات', 'حقق التوقعات جزئياً', 'حقق التوقعات', 'تجاوز التوقعات', 'استثنائي']
GOAL_DESC = ['نسبة الإنجاز أقل من 80%', 'من 80% إلى أقل من 95%', 'من 95% إلى 105%', 'أكثر من 105% وأقل من 115%', '115% فأكثر']
QUAL_DESC = [
    'غياب واضح للسلوكيات القيادية المطلوبة طوال فترة التقييم يتسبب في مشكلات متكررة تستلزم تدخل الإدارة العليا بشكل مستمر',
    'يُظهر بعض السلوكيات القيادية بشكل غير منتظم أو يحتاج إلى توجيه متكرر',
    'يُظهر السلوكيات القيادية المطلوبة بشكل ثابت ومُرضٍ في معظم المواقف ويلبي توقعات الدور القيادي',
    'يُظهر السلوكيات القيادية المطلوبة بانتظام مع مبادرات تطويرية واضحة، ويتعامل مع المواقف الصعبة بكفاءة ويتجاوز التحديات دون تصعيدها للإدارة العليا',
    'يُظهر السلوكيات القيادية المطلوبة بشكل متميز ومستمر طوال فترة التقييم، ويقود مبادرات قيادية لافتة تتجاوز نطاق إدارته وتؤثر إيجاباً على إدارات أخرى، ويُستشهد به نموذجاً قيادياً على مستوى الهيئة',
]
FINAL_DESC = [
    'الموظف لا يحقق النتائج المتوقعة و/أو ينتج جودة عمل أقل، ويُطلب تحسين ودعم إضافي لتلبية توقعات الأداء',
    'الموظف أنجز جزئياً مستويات الأداء المتفق عليها، ويتطلب المراقبة والدعم النشط من المدير',
    'الموظف يقدّم النتائج المتفق عليها والمتوقعة ويعتبر مساهماً قيّماً',
    'الموظف يتجاوز توقعات الأداء و/أو يقدم مساهمة معترفاً بها على نطاق واسع',
    'الموظف يقدّم باستمرار مستويات أعلى بكثير من الأداء المتوقع منه، مع أثر إيجابي على الهيئة',
]
for l in range(5):
    w(f"INSERT INTO dbo.ScaleLabels (ScaleCode, [Level], Name, Description) VALUES ('goal', {l + 1}, {q(LABELS[l])}, {q(GOAL_DESC[l])});")
    w(f"INSERT INTO dbo.ScaleLabels (ScaleCode, [Level], Name, Description) VALUES ('qual', {l + 1}, {q(LABELS[l])}, {q(QUAL_DESC[l])});")
    w(f"INSERT INTO dbo.ScaleLabels (ScaleCode, [Level], Name, Description) VALUES ('standard', {l + 1}, {q(LABELS[l])}, N'حسب المعيار في قاموس الأوصاف');")
    w(f"INSERT INTO dbo.ScaleLabels (ScaleCode, [Level], Name, Description) VALUES ('final', {l + 1}, {q(LABELS[l])}, {q(FINAL_DESC[l])});")
for l, (n, d) in enumerate([
    ('لم يحقق التوقعات', 'لا يوضح بشكل كامل مستوى الجدارة المطلوب لشغل الوظيفة الحالية'),
    ('حقق التوقعات', 'يوضح باستمرار مستوى الجدارة المطلوب لشغل الوظيفة الحالية'),
    ('تجاوز التوقعات', 'يوضح باستمرار السلوكيات أو يطبق المعرفة والمهارات بمستوى أعلى من المطلوب لشغل الوظيفة الحالية'),
], 1):
    w(f"INSERT INTO dbo.ScaleLabels (ScaleCode, [Level], Name, Description) VALUES ('competency', {l}, {q(n)}, {q(d)});")
for l, (n, d) in enumerate([
    ('مبتدئ', 'لديه مستوى مبدئي من الوعي والفهم للمفاهيم والأدوات والأساليب المستخدمة، وينجز المهام الروتينية تحت الإشراف والتوجيه.'),
    ('متوسط', 'لديه معرفة متوسطة بالجدارة وقادر على تطبيقها بشكل مستمر ومستقل، ويقدم الحلول للمشاكل اليومية والروتينية.'),
    ('متقن', 'لديه معرفة متقنة بالجدارة وقادر على تقديم المشورة والتوجيه للآخرين، ويتعامل مع المشاكل بدرجة عالية من الاستقلال.'),
    ('متقدم', 'لديه معرفة متقدمة بتطبيق الجدارة بمستوى عالٍ من النضج والخبرة، ويكون نموذجاً يُحتذى به.'),
], 1):
    w(f"INSERT INTO dbo.ScaleLabels (ScaleCode, [Level], Name, Description) VALUES ('mastery', {l}, {q(n)}, {q(d)});")

# ---------------------------------------------------------------- القوائم (القسم 3.5، ومطابقة لنماذج 2027)
LISTS = {
    'dev_method': [('reading', 'قراءة'), ('internal', 'تدريب داخلي'), ('local', 'تدريب محلي'), ('abroad', 'تدريب في الخارج'),
                   ('leadership', 'برامج تدريب قيادية'), ('competency', 'برامج التعلم والتطوير القائمة على الجدارات'),
                   ('assignment', 'مهمة في نطاق العمل'), ('rotation', 'التناوب الوظيفي المؤقت'), ('secondment', 'الإعارة'),
                   ('elearning', 'التعلم الإلكتروني')],
    'dev_priority': [('critical', 'حرجة'), ('high', 'عالية'), ('medium', 'متوسطة'), ('low', 'منخفضة')],
    'dev_status': [('ongoing', 'العمل جارٍ'), ('done', 'مكتمل'), ('not_done', 'غير مكتمل')],
    'action': [('none', 'لم يتم اتخاذ أي إجراء'), ('promotion', 'ترقية'), ('demotion', 'خفض الرتبة'), ('raise', 'زيادة راتب'),
               ('bonus', 'مكافأة سنوية'), ('job_change', 'تغيير الوظيفة'), ('rotation', 'تناوب وظيفي مؤقت'), ('training', 'تدريب')],
    'tiebreak': [('commitment', 'الالتزام'), ('contributions', 'الإسهامات النوعية'), ('committees', 'اللجان الدائمة'),
                 ('projects', 'المشاريع ونقل المعرفة'), ('supervision', 'التكليف الإشرافي'), ('behavior', 'السلوك'),
                 ('learning', 'التعلم الذاتي')],
    'target_type': [('pct', 'نسبة'), ('count', 'عدد'), ('amount', 'مبلغ'), ('time', 'وقت'), ('binary', 'تم أو لم يتم')],
}
for code, items in LISTS.items():
    for i, (c, n) in enumerate(items, 1):
        w(f'INSERT INTO dbo.ListItems (ListCode, Code, Name, SortOrder) VALUES ({q(code)}, {q(c)}, {q(n)}, {i});')

# ---------------------------------------------------------------- سير عمل التخطيط (القسم 7.1، والنقطتان 4 و26)
for i, (code, name, owner) in enumerate([
    ('not_started', 'لم يبدأ', 'employee'),
    ('draft', 'مسودة الموظف', 'employee'),
    ('returned', 'مُعاد للموظف', 'employee'),
    ('awaiting_manager', 'بانتظار المدير المباشر', 'manager'),
    ('awaiting_consent', 'بانتظار موافقة الموظف', 'employee'),
    ('approved', 'تخطيط معتمد', None),
], 1):
    w(f"INSERT INTO dbo.WfStates (Stage, Code, Name, Owner, SortOrder) VALUES ('planning', {q(code)}, {q(name)}, {q(owner) if owner else 'NULL'}, {i});")
for action, frm, to, actor, reason, name in [
    ('save', 'not_started', 'draft', 'employee', 0, 'حفظ المسودة'),
    ('save', 'draft', 'draft', 'employee', 0, 'حفظ المسودة'),
    ('save', 'returned', 'returned', 'employee', 0, 'حفظ المسودة'),
    ('submit', 'not_started', 'awaiting_manager', 'employee', 0, 'إرسال للمدير'),
    ('submit', 'draft', 'awaiting_manager', 'employee', 0, 'إرسال للمدير'),
    ('submit', 'returned', 'awaiting_manager', 'employee', 0, 'إرسال للمدير'),
    ('manager_save', 'awaiting_manager', 'awaiting_manager', 'manager', 0, 'تعديل المدير'),
    ('manager_save', 'not_started', 'awaiting_manager', 'manager', 0, 'إدخال المدير نيابةً عن الموظف'),
    ('manager_save', 'draft', 'awaiting_manager', 'manager', 0, 'إدخال المدير نيابةً عن الموظف'),
    ('manager_save', 'returned', 'awaiting_manager', 'manager', 0, 'إدخال المدير نيابةً عن الموظف'),
    ('return', 'awaiting_manager', 'returned', 'manager', 1, 'إعادة للموظف'),
    ('approve', 'awaiting_manager', 'awaiting_consent', 'manager', 0, 'اعتماد المدير'),
    ('consent', 'awaiting_consent', 'approved', 'employee', 0, 'موافقة الموظف'),
    ('auto_approve', 'awaiting_consent', 'approved', 'system', 0, 'اعتماد بانقضاء مهلة الموافقة'),
    ('reopen', 'approved', 'awaiting_manager', 'specialist', 1, 'إعادة فتح السجل'),
    ('reopen', 'awaiting_consent', 'awaiting_manager', 'specialist', 1, 'إعادة فتح السجل'),
]:
    w(f"INSERT INTO dbo.WfTransitions (Stage, Action, FromState, ToState, Actor, RequiresReason, Name) VALUES ('planning', {q(action)}, {q(frm)}, {q(to)}, {q(actor)}, {reason}, {q(name)});")

# ---------------------------------------------------------------- الإشعارات (القسم 7.2) — النصوص قابلة للتعديل
for code, title, body in [
    ('NT-01', 'فُتحت مرحلة تخطيط الأداء', 'فُتحت مرحلة تخطيط الأداء لدورة {cycle}، وآخر موعد لاعتمادها {due}.'),
    ('NT-01R', 'تذكير بموعد إغلاق التخطيط', 'تُغلق مرحلة تخطيط الأداء في {due}، وسجلك ما زال في حالة «{state}».'),
    ('NT-02M', 'أهداف بانتظار مراجعتك', 'أرسل {employee} أهدافه وخطة تطويره، وهي بانتظار مراجعتك.'),
    ('NT-02E', 'أهدافك بانتظار موافقتك', 'اعتمد مديرك أهدافك وخطة تطويرك، وهي بانتظار موافقتك. تُعتمد باعتماد المدير إذا لم توافق خلال {days} أيام عمل.'),
    ('NT-02R', 'أُعيدت أهدافك إليك', 'أعاد مديرك أهدافك مع الملاحظة: {note}'),
    ('NT-02A', 'اعتُمد تخطيط أدائك', 'اعتُمدت أهدافك وخطة تطويرك لدورة {cycle}.'),
    ('NT-02X', 'تذكير: إجراء معلَّق', 'سجل {employee} بانتظار إجرائك منذ {days} أيام عمل.'),
    ('NT-NL', 'ملاحظة من مدير المدير', 'أضاف {author} ملاحظة على أهداف {employee}: {note}'),
]:
    w(f'INSERT INTO dbo.NotificationTemplates (Code, Title, Body) VALUES ({q(code)}, {q(title)}, {q(body)});')

# ---------------------------------------------------------------- دورة 2027 (مسودة جاهزة للضبط والإطلاق)
w("INSERT INTO dbo.Cycles ([Year], Name, StartDate, EndDate) VALUES (2027, N'دورة الأداء 2027', '2027-01-01', '2028-01-31');")
w('DECLARE @cy INT = SCOPE_IDENTITY();')
w("INSERT INTO dbo.CycleSettings (CycleId, MinGoals, MaxGoals, MinGoalWeight, MinQualGoals, MinGoalMonths, ConsentDays, ConsentReminderDay, ActionReminderDays, NewHirePlanDays, DirectChangeUntil, GoalTextMax, DevGoalMax, DevMethodsMax) "
  "VALUES (@cy, 4, 6, 15, 3, 3, 5, 3, 3, 30, '2027-03-31', 100, 100, 3);")
for i, (code, name, o, c, m) in enumerate([
    ('planning', 'تخطيط الأداء', '2027-01-01', '2027-01-31', 1),
    ('checkin1', 'المراجعة الدورية الأولى', '2027-03-01', '2027-03-31', 0),
    ('midyear', 'المراجعة نصف السنوية', '2027-06-01', '2027-06-30', 1),
    ('checkin2', 'المراجعة الدورية الثانية', '2027-09-01', '2027-09-30', 0),
    ('yearend', 'تقييم نهاية العام', '2027-12-01', '2027-12-31', 1),
    ('calibration', 'المعايرة', '2027-12-01', '2027-12-31', 1),
    ('release', 'اعتماد النتائج وإبلاغها', '2028-01-01', '2028-01-31', 1),
], 1):
    w(f"INSERT INTO dbo.CyclePhases (CycleId, Code, Name, OpensOn, ClosesOn, Mandatory, SortOrder) VALUES (@cy, {q(code)}, {q(name)}, '{o}', '{c}', {m}, {i});")

LEVELS = [
    # code, name, hasGoals, hasStandards, isLeader, elements[(code, name, weight)]
    ('exec', 'تنفيذيون', 1, 0, 1, [('goals', 'الأهداف', 70), ('competencies', 'الجدارات', 30)]),
    ('manager', 'مدراء', 1, 0, 1, [('goals', 'الأهداف', 70), ('competencies', 'الجدارات', 30)]),
    ('supervisor', 'مشرفون', 1, 0, 0, [('goals', 'الأهداف', 60), ('competencies', 'الجدارات', 40)]),
    ('pro', 'احترافيون', 1, 0, 0, [('goals', 'الأهداف', 60), ('competencies', 'الجدارات', 40)]),
    ('support_goals', 'مساندة يمكن إسقاط الأهداف عليها', 1, 0, 0, [('goals', 'الأهداف', 50), ('competencies', 'الجدارات', 50)]),
    ('support_std', 'مساندة لا يمكن إسقاط الأهداف عليها', 0, 1, 0, [('standards', 'معايير الأداء', 50), ('competencies', 'الجدارات', 50)]),
]
for i, (code, name, g, s, ld, els) in enumerate(LEVELS, 1):
    w(f'INSERT INTO dbo.JobLevels (CycleId, Code, Name, HasGoals, HasStandards, IsLeader, SortOrder) VALUES (@cy, {q(code)}, {q(name)}, {g}, {s}, {ld}, {i});')
    for j, (ec, en, wt) in enumerate(els, 1):
        mx = 3 if ec == 'competencies' else 5
        w(f'INSERT INTO dbo.LevelElements (CycleId, LevelCode, Code, Name, Weight, MaxScore, SortOrder) VALUES (@cy, {q(code)}, {q(ec)}, {q(en)}, {wt}, {mx}, {j});')

# ملفات المسميات (القسم 3.3 مع النقاط 1 و2 و12 و36). بادئة المسمى ← المستوى والجدارات.
CORE = [c['name'] for c in lib['competencies'] if c['kind'] == 'core']
THREE = ['التواصل الفعّال', 'العمل بروح الفريق', 'الالتزام والمسؤولية']
LEAD4 = [c['name'] for c in lib['competencies'] if c['kind'] == 'leadership']
TWO = ['قيادة التغيير', 'بناء العلاقات والتأثير']
ONE = ['القيادة بالتأثير']  # النقطة 1: المعتمد «القيادة بالتأثير» للمشرف
PROFILES = [
    # (patterns, label, level, core list, core mastery, leadership list, leadership mastery, active, note)
    (['نائب الرئيس'], 'نائب الرئيس', 'exec', CORE, 4, LEAD4, 4, 1, ''),
    (['مدير تنفيذي', 'المدير التنفيذي'], 'مدير تنفيذي (C-level)', 'exec', CORE, 4, LEAD4, 3, 1, ''),
    (['مدير عام', 'المدير العام'], 'مدير عام', 'exec', CORE, 4, LEAD4, 3, 1, 'النقطة 2: يعامل معاملة المدير التنفيذي'),
    (['كبير المستشارين', 'مستشار'], 'كبير المستشارين / مستشار', 'pro', CORE, 4, [], None, 0, 'غير مفعّل'),
    (['مدير إدارة أول'], 'مدير إدارة أول', 'manager', CORE, 3, LEAD4, 2, 1, ''),
    (['مدير إدارة'], 'مدير إدارة', 'manager', CORE, 3, LEAD4, 2, 1, 'النقطة 2: يعامل معاملة مدير الإدارة الأول'),
    (['خبير أول', 'خبير'], 'خبير أول / خبير', 'pro', CORE, 3, [], None, 1, ''),
    (['مدير'], 'مدير', 'manager', CORE, 2, TWO, 1, 0, 'غير مفعّل'),
    (['مشرف', 'كبير المحللين', 'كبير الباحثين', 'كبير المحاسبين', 'قائد فريق'], 'مشرف / كبير المحللين / كبير الباحثين / كبير المحاسبين', 'supervisor', CORE, 2, ONE, 1, 1, ''),
    (['أخصائي أول', 'محلل أول', 'باحث أول', 'محاسب أول'], 'أخصائي أول / محلل أول / باحث أول / محاسب أول', 'pro', CORE, 2, [], None, 1, ''),
    (['أخصائي', 'محلل', 'باحث', 'محاسب'], 'أخصائي / محلل / باحث / محاسب', 'pro', CORE, 1, [], None, 1, ''),
    (['مسؤول أول', 'مساعد تنفيذي', 'مساعد محاسب'], 'مسؤول أول / مساعد تنفيذي / مساعد محاسب', 'support_goals', CORE, 1, [], None, 1, ''),
    (['سكرتير تنفيذي'], 'سكرتير تنفيذي', 'support_std', CORE, 1, [], None, 1, 'النقطة 12: لا تُسقط عليه الأهداف'),
    (['مساعد إداري'], 'مساعد إداري', 'support_std', CORE, 1, [], None, 1, 'النقطة 12؛ الجدارات مقترحة (النقطة 36)'),
    (['منسق أول أرشفة', 'منسّق أول أرشفة'], 'منسق أول أرشفة إلكترونية', 'support_std', THREE, 1, [], None, 1, 'النقطة 12؛ 3 جدارات (BR-CFG-08)'),
    (['مسؤول', 'سكرتير', 'منسق أول', 'منسّق أول'], 'مسؤول / سكرتير / منسّق أول', 'support_goals', THREE, 1, [], None, 1, 'BR-CFG-08'),
    (['منسق', 'منسّق', 'موظف السنترال', 'موظف استقبال', 'مراسل', 'سائق'], 'منسّق / موظف السنترال / موظف استقبال / مراسل / سائق', 'support_goals', THREE, 1, [], None, 1, 'BR-CFG-08'),
]
ci_of = {c['name']: i for i, c in enumerate(lib['competencies'], 1)}
n = 0
for pats, label, level, core, cm, lead, lm, active, note in PROFILES:
    for p in pats:
        n += 1
        w(f'INSERT INTO dbo.TitleProfiles (CycleId, Pattern, Label, LevelCode, IsActive, Note) VALUES (@cy, {q(p)}, {q(label)}, {q(level)}, {active}, {q(note)});')
        w(f'DECLARE @tp{n} INT = SCOPE_IDENTITY();')
        for name in core:
            w(f'INSERT INTO dbo.TitleCompetencies (TitleProfileId, CompetencyId, Mastery) VALUES (@tp{n}, @c{ci_of[name]}, {cm});')
        for name in lead:
            w(f'INSERT INTO dbo.TitleCompetencies (TitleProfileId, CompetencyId, Mastery) VALUES (@tp{n}, @c{ci_of[name]}, {lm});')

# بنك الأهداف النوعية المؤقت: محاور الوثيقة الأربعة (النقطتان 33 و34) حتى يصل البنك المعتمد.
for i, (axis, title, desc) in enumerate([
    ('بيئة العمل', 'بناء بيئة عمل إيجابية', 'ترسيخ ثقافة عمل قائمة على الاحترام المتبادل والأمان النفسي وروح التعاون، يشعر فيها أعضاء الفريق بالتقدير والقدرة على التعبير عن أفكارهم بحرية، مع تعزيز الانتماء والتعامل البنّاء مع الخلافات وضغوط العمل.'),
    ('التمكين', 'تمكين الفريق', ''),
    ('التعاون', 'التعاون بين الفرق', ''),
    ('التواصل', 'تشجيع التواصل', ''),
], 1):
    w(f'INSERT INTO dbo.QualGoals (CycleId, Axis, Title, Description, IsInterim, SortOrder) VALUES (@cy, {q(axis)}, {q(title)}, {q(desc)}, 1, {i});')

open(sys.argv[2], 'w', encoding='utf-8').write('\n'.join(out) + '\n')
print(len(out), 'lines;', n, 'title patterns')
