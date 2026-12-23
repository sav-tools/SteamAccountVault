# SAV 1.0.3 -- release notes

## English

**1.0.3 was signed but never published; 1.0.4 replaces it.** The .NET runtime
and SQLite inside it were out of date. The notes below were written before that
was found, so they call 1.0.3 the first public release. See
`docs/RELEASE_NOTES_1.0.4.md`.

**In-app updates, on your terms.** Settings has a new **Updates** card, and the
sidebar shows a small marker when a new version is available.

- **You decide.** SAV checks only when you press **Check for updates**, or once
  a day if you turn that on (it is off by default). Nothing is downloaded until
  you press **Download and install**, and nothing is installed until you press
  **Close SAV and install**.
- **Only genuine releases.** Every release carries a description signed with
  the project's release key, which is built into SAV. SAV checks the signature
  before reading anything else, then checks the exact file name, size and
  SHA-256 of the download, twice. Drafts, pre-releases, older versions and
  anything from an unapproved server are refused.
- **Safe to interrupt.** If installing fails, the previous version is put back
  and started again. At the next start SAV tells you plainly whether the update
  was installed, not installed, or could not be confirmed.
- **Your data stays put.** Accounts, groups, notes, settings and Steam's own
  remembered sessions are not touched by an update.
- **Portable copies** download and verify the new zip and show it to you; they
  are never installed over.
- **Privacy:** the check sends no account, name or identifier -- see
  `docs/PRIVACY_POLICY.md`.

**Fixed after an independent security review.** Old, unencrypted copies of
names and notes that earlier versions could leave inside the database file are
cleared at the first start. Switches are verified more strictly, so an offline
switch that cannot be proven is now shown as unverified. If you cancel a switch
before Steam starts, SAV tries to put your previous account selection back and
tells you if it could not. Details: `docs/AUDIT_REPORT_1.0.3.md`.

**How far this has been tested.** This is the first public release. Everything
was built and tested on one Windows 11 machine; no second machine and no
Windows 10 system have run it. On 2026-12-21 the released installer upgraded a
real 1.0.2 installation with all its data unchanged, and three real switches
were verified: online to online, online to offline, and offline to online.
Cancelling a switch and a failed write of the account selection were tested with
a simulated Steam only. (These notes were completed after the release files were
built, so the copy inside the archives still says that the stricter checks were
only simulated.) SAV switches between sessions that Steam itself remembers. Steam decides how long
those last, and an account may at any time need you to sign in again in the
official Steam client; SAV cannot prevent that. See
`docs/KNOWN_LIMITATIONS.md`.

Releases come from https://github.com/sav-tools/SteamAccountVault/releases and are signed with release key
`08ea01b6ca098fca6ed502b754d901ba` (backup key
`32c4c41d592db29d2e4eba8610a86bbf`). This is the first version with the
updater: to get it, install 1.0.3 by hand over 1.0.2; later versions can then
be installed from inside SAV. The installer is not Authenticode-signed; Windows SmartScreen may warn. Verify
`SHA256SUMS.txt`.

Unchanged: how SAV switches accounts, Steam sessions, online/offline
preferences, the encryption itself and recovery. The database format is
unchanged; 1.0.0 to 1.0.3 read each other's files.

<div dir="rtl" lang="ar">

## العربية

**وُقِّع الإصدار <span dir="ltr">1.0.3</span> ولم يُنشر، ويحلّ محله <span dir="ltr">1.0.4</span>.** كانت بيئة <span dir="ltr">.NET</span> ومكتبة <span dir="ltr">SQLite</span>
داخله قديمتين. كُتبت الملاحظات أدناه قبل اكتشاف ذلك، لذلك تصفه بأنه أول إصدار عام.
راجع <span dir="ltr">`docs/RELEASE_NOTES_1.0.4.md`</span>.

**تحديثات من داخل البرنامج، بقرارك أنت.** في الإعدادات بطاقة جديدة باسم
**التحديثات**، ويعرض الشريط الجانبي علامة صغيرة عند توفّر إصدار جديد.

- **القرار لك.** لا يتحقق <span dir="ltr">SAV</span> إلا عندما تضغط **التحقق من وجود تحديثات**، أو مرة
  يوميًا إن فعّلت ذلك (وهو مُعطَّل افتراضيًا). لا يُنزَّل شيء قبل أن تضغط
  **تنزيل وتثبيت**، ولا يُثبَّت شيء قبل أن تضغط **إغلاق <span dir="ltr">SAV</span> والتثبيت**.
- **الإصدارات الأصلية فقط.** يحمل كل إصدار وصفًا موقَّعًا بمفتاح الإصدار الخاص
  بالمشروع والمضمَّن في <span dir="ltr">SAV</span>. يتحقق <span dir="ltr">SAV</span> من التوقيع قبل قراءة أي شيء آخر، ثم
  يتحقق من اسم الملف وحجمه وبصمة <span dir="ltr">SHA-256</span> للتنزيل مرتين. وتُرفض المسودات والإصدارات
  التجريبية والإصدارات الأقدم وأي شيء من خادم غير معتمد.
- **آمن عند الانقطاع.** إذا فشل التثبيت أُعيد الإصدار السابق وشُغِّل من جديد.
  وفي التشغيل التالي يخبرك <span dir="ltr">SAV</span> بوضوح هل ثُبِّت التحديث أم لم يُثبَّت أم تعذّر
  التأكد من نتيجته.
- **بياناتك في مكانها.** لا يمسّ التحديث الحسابات أو المجموعات أو الملاحظات أو
  الإعدادات أو جلسات <span dir="ltr">Steam</span> المحفوظة.
- **النسخ المحمولة** تنزّل الملف المضغوط الجديد وتتحقق منه وتعرضه لك، ولا
  يُثبَّت فوقها أبدًا.
- **الخصوصية:** لا يرسل التحقق أي حساب أو اسم أو مُعرِّف -- راجع
  <span dir="ltr">`docs/PRIVACY_POLICY.md`</span>.

**إصلاحات بعد مراجعة أمنية مستقلة.** تُمحى عند أول تشغيل النسخ القديمة غير
المشفّرة من الأسماء والملاحظات التي قد تكون الإصدارات السابقة تركتها داخل ملف
قاعدة البيانات. وأصبح التحقق من التبديل أدق، لذلك يظهر التبديل دون اتصال الذي لا
يمكن إثباته على أنه غير مؤكد. وعند إلغاء التبديل قبل تشغيل <span dir="ltr">Steam</span> يحاول البرنامج إعادة اختيار حسابك السابق ويبلّغك إن تعذّرت الاستعادة. التفاصيل في <span dir="ltr">`docs/AUDIT_REPORT_1.0.3.md`</span>.

**مدى الاختبار.** هذا أول إصدار عام. بُني كل شيء واختُبر على جهاز واحد يعمل بنظام
<span dir="ltr">Windows 11</span>؛ ولم يُشغَّل على جهاز ثانٍ ولا على <span dir="ltr">Windows 10</span>. في <span dir="ltr">2026-12-21</span> حدّث
المثبّت المنشور نسخة حقيقية من <span dir="ltr">1.0.2</span> دون تغيير أي من بياناتها، وتم التحقق من ثلاث عمليات تبديل
حقيقية: من متصل إلى متصل، ومن متصل إلى غير متصل، ومن غير متصل إلى متصل. أما إلغاء التبديل
وفشل حفظ اختيار الحساب فاختُبرا مع <span dir="ltr">Steam</span> محاكى فقط. (اكتملت هذه الملاحظات بعد بناء ملفات
الإصدار، لذلك لا تزال النسخة الموجودة داخل الأرشيفات تقول إن الفحوص الأدق اختُبرت بالمحاكاة فقط.) يبدّل <span dir="ltr">SAV</span> بين جلسات يحفظها <span dir="ltr">Steam</span> نفسه، وSteam هو
من يحدد مدة صلاحيتها، وقد يحتاج أي حساب في أي وقت إلى أن تسجّل الدخول إليه من جديد
في عميل <span dir="ltr">Steam</span> الرسمي؛ ولا يستطيع <span dir="ltr">SAV</span> منع ذلك. راجع <span dir="ltr">`docs/KNOWN_LIMITATIONS.md`</span>.

تُنشر الحزم عبر [صفحة الإصدارات](https://github.com/sav-tools/SteamAccountVault/releases) ويحمل وصف كل تحديث توقيع مفتاح الإصدار
<span dir="ltr">`08ea01b6ca098fca6ed502b754d901ba`</span> (والمفتاح الاحتياطي
<span dir="ltr">`32c4c41d592db29d2e4eba8610a86bbf`</span>). هذا أول إصدار يتضمن التحديث من داخل البرنامج:
ثبّت <span dir="ltr">1.0.3</span> يدويًا فوق <span dir="ltr">1.0.2</span>، وبعدها يمكن تثبيت الإصدارات اللاحقة من داخل <span dir="ltr">SAV</span>. المثبّت غير موقَّع
بتوقيع <span dir="ltr">Authenticode</span>، وقد يظهر تحذير <span dir="ltr">SmartScreen</span>. تحقّق من <span dir="ltr">`SHA256SUMS.txt`</span>.

دون تغيير: طريقة تبديل الحسابات، وجلسات <span dir="ltr">Steam</span>، وتفضيلات الاتصال وعدم الاتصال، والتشفير
والاسترداد. صيغة قاعدة البيانات لم تتغيّر.

</div>
