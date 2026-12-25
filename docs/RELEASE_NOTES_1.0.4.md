# SAV 1.0.4 -- release notes

## English

**A security maintenance release.** It replaces two outdated components inside
SAV, makes installing and removing it clearer, and fixes a few faults.
Everything else in SAV looks and works as before.

- **.NET runtime 10.0.16** (was 10.0.15). The runtime ships inside SAV, so
  Windows Update does not update it. This version closes six published security
  advisories that name it.
- **SQLite 3.55.0** (was 3.53.4), the library that stores your account list.
  Version 3.54.0 fixed ten published security problems.
- **Desktop shortcut.** The installer offers one, ticked by default. The Start
  menu entry stays.
- **Your choice when uninstalling.** The uninstaller asks whether to keep your
  SAV data or delete it. It keeps it unless you choose and confirm otherwise.
  Steam is never touched. If a file of SAV's cannot be deleted, it says so.
- **Cleaner upgrades.** An upgrade now removes program files that the new
  version no longer has. Files you put in the folder yourself are left alone.
- **Safer failed upgrades.** If an upgrade fails part-way or you cancel it, SAV's
  setup puts the old version back, whether you ran it by hand or SAV did. Before,
  running the setup by hand had no way back, and an update from inside SAV could
  leave one language folder on the new version. If a file cannot be put back, SAV is
  not started, and the setup says how to repair it.
- **Links in the program folder.** If SAV's program folder, or a file or folder
  of SAV's in it, is a link to somewhere else, setup and uninstall stop and
  change nothing.
- **Damaged Steam files.** A badly damaged Steam settings file could freeze
  SAV's window. It no longer can.
- **A clearer warning.** If a record in SAV's own database is damaged, the
  warning now says so. Before, it blamed Steam's account list.
- **Long group names.** On an account card, a long group name could cut off the
  button below it. The card now grows to fit.

No attack on SAV through these components is known. They were found by an
outside review before 1.0.3 was published, so 1.0.3 was signed but never
released.

**Your data stays put.** Accounts, groups, notes, settings and Steam's own
remembered sessions are not touched. The database format is unchanged.

**How far this has been tested.** Everything was built and tested on one Windows
11 machine; no second machine and no Windows 10 system have run it, so Windows
11 is the only system this version is known to work on. Three real Steam switches
and two Steam restarts were made with a build of 1.0.4 just before its last
changes, and all were confirmed. Those last changes are in the installer, in
saving settings and in the tests, not in the code that switches accounts.
Details: `docs/TEST_REPORT_1.0.4.md`.

SAV has been able to update itself since 1.0.3. From 1.0.2 or earlier, install
1.0.4 by hand over it. The installer is not Authenticode-signed, so Windows
SmartScreen may warn. Verify `SHA256SUMS.txt`. On a PC with Smart App Control
on, Windows blocks SAV and offers no way round it.

What 1.0.3 added -- in-app updates and the fixes from two independent reviews --
is in `docs/RELEASE_NOTES_1.0.3.md`.

<div dir="rtl" lang="ar">

## العربية

**إصدار صيانة أمنية.** يستبدل مكوّنين قديمين داخل <span dir="ltr">SAV</span>، ويجعل تثبيته وإزالته أوضح، ويُصلح بضعة أعطال.
أما بقية البرنامج فيبقى شكلها وعملها كما كانا.

- **بيئة تشغيل <span dir="ltr">.NET 10.0.16</span>** (كانت <span dir="ltr">10.0.15</span>). تأتي هذه البيئة داخل <span dir="ltr">SAV</span>، لذلك لا
  يحدّثها <span dir="ltr">Windows Update</span>. يغلق هذا الإصدار ستة تنبيهات أمنية منشورة تخصّها.
- **<span dir="ltr">SQLite 3.55.0</span>** (كانت <span dir="ltr">3.53.4</span>)، وهي المكتبة التي تحفظ قائمة حساباتك. أصلح
  إصدارها <span dir="ltr">3.54.0</span> عشر مشكلات أمنية منشورة.
- **اختصار على سطح المكتب.** يعرضه المثبّت، وهو مفعّل افتراضيًا. ويبقى اختصار قائمة ابدأ.
- **القرار لك عند إلغاء التثبيت.** يسألك برنامج الإزالة هل تحتفظ ببيانات <span dir="ltr">SAV</span> أم تحذفها.
  ويحتفظ بها ما لم تختر الحذف وتؤكّده. ولا يُمسّ <span dir="ltr">Steam</span> أبدًا. وإذا تعذّر حذف ملف من ملفات <span dir="ltr">SAV</span> فإنه يخبرك بذلك.
- **ترقية أنظف.** تزيل الترقية الآن ملفات البرنامج التي لم يعد الإصدار الجديد
  يحتويها. أما الملفات التي وضعتها أنت في المجلد فتبقى كما هي.
- **ترقية فاشلة أكثر أمانًا.** إذا فشلت الترقية في منتصفها أو ألغيتها يعيد المثبّت
  الإصدار القديم، سواء شغّلته أنت أو شغّله <span dir="ltr">SAV</span>. لم يكن هناك سابقًا رجوع عند تشغيل المثبّت
  يدويًا، وكان التحديث من داخل <span dir="ltr">SAV</span> قد يترك مجلد لغة واحدًا على الإصدار الجديد. وإذا تعذّرت
  إعادة ملف فلن يُشغَّل <span dir="ltr">SAV</span>، ويخبرك المثبّت بطريقة الإصلاح.
- **الروابط داخل مجلد البرنامج.** إذا كان مجلد <span dir="ltr">SAV</span> أو أحد ملفاته أو مجلداته رابطًا إلى مكان
  آخر، يتوقف التثبيت أو الإزالة ولا يتغيّر شيء.
- **ملفات <span dir="ltr">Steam</span> التالفة.** كان ملف إعدادات شديد التلف من <span dir="ltr">Steam</span> قد يجمّد نافذة <span dir="ltr">SAV</span>، ولم يعد
  ذلك ممكنًا.
- **تحذير أوضح.** إذا تلف سجل في قاعدة بيانات <span dir="ltr">SAV</span> نفسه فإن التحذير يذكر ذلك الآن. وكان
  سابقًا ينسب المشكلة إلى قائمة حسابات <span dir="ltr">Steam</span>.
- **أسماء المجموعات الطويلة.** كان اسم المجموعة الطويل في بطاقة الحساب قد يقطع الزر
  الذي تحته. أصبحت البطاقة الآن تتسع له.

لا يُعرف أي هجوم على <span dir="ltr">SAV</span> عبر هذين المكوّنين. اكتشفتهما مراجعة خارجية قبل نشر
<span dir="ltr">1.0.3</span>، لذلك وُقِّع ذلك الإصدار ولم يُنشر.

**بياناتك في مكانها.** لا تُمسّ الحسابات أو المجموعات أو الملاحظات أو الإعدادات أو
جلسات <span dir="ltr">Steam</span> المحفوظة. وصيغة قاعدة البيانات لم تتغيّر.

**مدى الاختبار.** بُني كل شيء واختُبر على جهاز واحد يعمل بنظام <span dir="ltr">Windows 11</span>؛ ولم يُشغَّل
على جهاز ثانٍ ولا على <span dir="ltr">Windows 10</span>، لذلك <span dir="ltr">Windows 11</span> هو النظام الوحيد الذي ثبت أن هذا الإصدار
يعمل عليه. أُجريت ثلاث عمليات تبديل حقيقية في <span dir="ltr">Steam</span> وإعادتا تشغيل له بنسخة من <span dir="ltr">1.0.4</span> بُنيت
قبل آخر التغييرات مباشرة، وتأكّد نجاحها كلها. وتلك التغييرات الأخيرة في المثبّت وحفظ الإعدادات
والاختبارات، وليست في الشيفرة التي تبدّل الحسابات. التفاصيل في
<span dir="ltr">`docs/TEST_REPORT_1.0.4.md`</span>.

يستطيع <span dir="ltr">SAV</span> تحديث نفسه منذ الإصدار <span dir="ltr">1.0.3</span>. إن كان لديك <span dir="ltr">1.0.2</span> أو أقدم فثبّت
<span dir="ltr">1.0.4</span> يدويًا فوقه. المثبّت غير موقَّع بتوقيع <span dir="ltr">Authenticode</span>، وقد يظهر تحذير
<span dir="ltr">SmartScreen</span>. تحقّق من <span dir="ltr">`SHA256SUMS.txt`</span>. وإذا كانت ميزة <span dir="ltr">Smart App Control</span> مفعّلة
على الجهاز فإن ويندوز يحظر <span dir="ltr">SAV</span> ولا يتيح تجاوز الحظر.

ما أضافه الإصدار <span dir="ltr">1.0.3</span> موجود في <span dir="ltr">`docs/RELEASE_NOTES_1.0.3.md`</span>.

</div>
