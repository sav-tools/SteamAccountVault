# SAV 1.0.3 -- release notes

## English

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
switch that cannot be proven is now shown as unverified. Cancelling a switch
before Steam starts puts your previous account selection back. Details:
`docs/AUDIT_REPORT_1.0.3.md`.

**How far this has been tested.** This is the first public release. Everything
was built and tested on one Windows 11 machine, including real switches between
the accounts on it (made with earlier versions; the stricter checks in 1.0.3
have been tested with a simulated Steam only); no second machine and no Windows 10 system have run it. SAV
switches between sessions that Steam itself remembers. Steam decides how long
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

## العربية

**تحديثات من داخل البرنامج، بقرارك أنت.** في الإعدادات بطاقة جديدة باسم
**التحديثات**، ويعرض الشريط الجانبي علامة صغيرة عند توفّر إصدار جديد.

- **القرار لك.** لا يتحقق SAV إلا عندما تضغط **التحقق من وجود تحديثات**، أو مرة
  يوميًا إن فعّلت ذلك (وهو مُعطَّل افتراضيًا). لا يُنزَّل شيء قبل أن تضغط
  **تنزيل وتثبيت**، ولا يُثبَّت شيء قبل أن تضغط **إغلاق SAV والتثبيت**.
- **الإصدارات الأصلية فقط.** يحمل كل إصدار وصفًا موقَّعًا بمفتاح الإصدار الخاص
  بالمشروع والمضمَّن في SAV. يتحقق SAV من التوقيع قبل قراءة أي شيء آخر، ثم
  يتحقق من اسم الملف وحجمه وبصمة SHA-256 للتنزيل مرتين. وتُرفض المسودات والإصدارات
  التجريبية والإصدارات الأقدم وأي شيء من خادم غير معتمد.
- **آمن عند الانقطاع.** إذا فشل التثبيت أُعيد الإصدار السابق وشُغِّل من جديد.
  وفي التشغيل التالي يخبرك SAV بوضوح هل ثُبِّت التحديث أم لم يُثبَّت أم تعذّر
  التأكد من نتيجته.
- **بياناتك في مكانها.** لا يمسّ التحديث الحسابات أو المجموعات أو الملاحظات أو
  الإعدادات أو جلسات Steam المحفوظة.
- **النسخ المحمولة** تنزّل الملف المضغوط الجديد وتتحقق منه وتعرضه لك، ولا
  يُثبَّت فوقها أبدًا.
- **الخصوصية:** لا يرسل التحقق أي حساب أو اسم أو مُعرِّف -- راجع
  `docs/PRIVACY_POLICY.md`.

**إصلاحات بعد مراجعة أمنية مستقلة.** تُمحى عند أول تشغيل النسخ القديمة غير
المشفّرة من الأسماء والملاحظات التي قد تكون الإصدارات السابقة تركتها داخل ملف
قاعدة البيانات. وأصبح التحقق من التبديل أدق، لذلك يظهر التبديل دون اتصال الذي لا
يمكن إثباته على أنه غير مؤكد. وإلغاء التبديل قبل تشغيل Steam يعيد اختيار حسابك
السابق. التفاصيل في `docs/AUDIT_REPORT_1.0.3.md`.

**مدى الاختبار.** هذا أول إصدار عام. بُني كل شيء واختُبر على جهاز واحد يعمل بنظام
Windows 11، بما في ذلك عمليات تبديل حقيقية بين الحسابات الموجودة عليه (أُجريت بإصدارات سابقة؛
أما الفحوص الأدق في 1.0.3 فاختُبرت مع Steam محاكى فقط)؛ ولم يُشغَّل
على جهاز ثانٍ ولا على Windows 10. يبدّل SAV بين جلسات يحفظها Steam نفسه، وSteam هو
من يحدد مدة صلاحيتها، وقد يحتاج أي حساب في أي وقت إلى أن تسجّل الدخول إليه من جديد
في عميل Steam الرسمي؛ ولا يستطيع SAV منع ذلك. راجع `docs/KNOWN_LIMITATIONS.md`.

تأتي الإصدارات من https://github.com/sav-tools/SteamAccountVault/releases وهي موقَّعة بمفتاح الإصدار
`08ea01b6ca098fca6ed502b754d901ba` (والمفتاح الاحتياطي
`32c4c41d592db29d2e4eba8610a86bbf`). هذا أول إصدار يتضمن التحديث من داخل البرنامج:
ثبّت 1.0.3 يدويًا فوق 1.0.2، وبعدها يمكن تثبيت الإصدارات اللاحقة من داخل SAV. المثبّت غير موقَّع
بتوقيع Authenticode، وقد يظهر تحذير SmartScreen. تحقّق من `SHA256SUMS.txt`.

دون تغيير: طريقة تبديل الحسابات، وجلسات Steam، وتفضيلات الاتصال وعدم الاتصال، والتشفير
والاسترداد. صيغة قاعدة البيانات لم تتغيّر.
