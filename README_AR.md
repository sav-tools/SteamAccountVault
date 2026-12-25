<div dir="rtl" lang="ar">

# خزنة حسابات ستيم (<span dir="ltr">SAV</span>)

<span dir="ltr">[English](README.md)</span>

إدارة حسابات ستيم المتعددة والتبديل بينها باستخدام **الجلسات المحفوظة في عميل <span dir="ltr">Steam</span> نفسه**، دون أن يطلب البرنامج كلمات المرور أو رموز المصادقة أو رموز <span dir="ltr">Steam Guard</span>.

> **الإصدار <span dir="ltr">1.0.4</span> — إصدار صيانة أمنية.** يحدّث بيئة <span dir="ltr">.NET</span> ومحرك <span dir="ltr">SQLite</span> داخل
> <span dir="ltr">SAV</span> ولا يغيّر أي ميزة. ومنذ الإصدار <span dir="ltr">1.0.3</span> توجد تحديثات موقَّعة من داخل
> البرنامج، مصدرها إصدارات هذا المشروع على <span dir="ltr">GitHub</span> (راجع
> [تصميم التحديث](docs/UPDATE_SECURITY_DESIGN.md)). تبديل الحسابات مبنيّ ومُتحقَّق منه مع عميل <span dir="ltr">Steam</span> الحقيقي —
> للحسابات المتصلة وغير المتصلة، وبعد إعادة تشغيل <span dir="ltr">Windows</span> وبعد إيقاف التشغيل
> الكامل، ومع حسابات جديدة أُضيفت عبر عميل <span dir="ltr">Steam</span> الرسمي أثناء عمل <span dir="ltr">SAV</span>. قيس ذلك
> كلّه على جهاز واحد؛ وما لم يُتحقَّق منه والقيود المتبقية موجودة في
> [القيود المعروفة](docs/KNOWN_LIMITATIONS.md). المثبّت والملف التنفيذي **لا يحملان توقيع <span dir="ltr">Authenticode</span> الخاص بويندوز**. تحقّق من <span dir="ltr">`SHA256SUMS.txt`</span> قبل تشغيلهما. أما ملفات وصف التحديث فتحمل توقيع المشروع.

---

![جميع الحسابات، بالعربية](docs/screenshots/main-ar.png)

كل لقطات الشاشة في هذا المستودع يرسمها <span dir="ltr">SAV</span> نفسه من بيانات تجريبية مدمجة
(<span dir="ltr">`--mock`</span>)؛ ولا تعرض أي لقطة حسابًا حقيقيًا. بطاقة التحديث بكل حالاتها موجودة في
<span dir="ltr">[docs/screenshots](docs/screenshots/README.md)</span>.

## ما يفعله البرنامج فعليًا

تسجّل الدخول إلى كل حساب **مرة واحدة** داخل عميل <span dir="ltr">Steam</span> الرسمي. بعد ذلك يستطيع
<span dir="ltr">SAV</span> التبديل بينها: يطلب من <span dir="ltr">Steam</span> الإغلاق بطريقة آمنة، ثم يوجّه <span dir="ltr">Steam</span> إلى الحساب
الذي اخترته، ثم يشغّل <span dir="ltr">Steam</span> من جديد، ثم **يتحقق** من الحساب الذي أصبح نشطًا
فعلًا.

قياس حقيقي على جهاز فعلي بتاريخ <span dir="ltr">2026-12-06</span>: **نحو 9 إلى 10 ثوانٍ لكل عملية
تبديل**، ودون أي مطالبة بـ <span dir="ltr">Steam Guard</span>، لأن <span dir="ltr">Steam</span> يعيد استخدام جلسته المحفوظة.

## ما لن يفعله أبدًا

لا يحتوي <span dir="ltr">SAV</span> على **أي حقل لكلمة المرور في أي مكان**. لا يستطيع تخزين كلمة مرور
<span dir="ltr">Steam</span> ولا رمز <span dir="ltr">Steam Guard</span> ولا رمز مصادقة، لأنه لا يوجد مكان في التطبيق لذلك.
وتحديدًا، لا يقوم إطلاقًا بما يلي:

- قراءة ملفات مصادقة <span dir="ltr">Steam</span> أو نسخها أو فك تشفيرها (<span dir="ltr">`ssfn*`</span>، مخازن الرموز)؛
- قراءة ذاكرة عملية <span dir="ltr">Steam</span>، أو حقن شيفرة، أو اعتراض حركة الشبكة؛
- الكتابة في <span dir="ltr">`config.vdf`</span>، أو تعطيل <span dir="ltr">Steam Guard</span>؛
- إرسال بيانات الحسابات أو جمع بيانات التتبّع والتحليلات. يتصل البرنامج بخدمة الإصدارات للتحقق من التحديثات عند طلبك، أو وفق الإعداد الاختياري.

عند تبديل الحساب، يغيّر البرنامج **قيمتين فقط في سجل ويندوز**، وكلتاهما ضمن المفتاح <span dir="ltr">`HKCU\Software\Valve\Steam`</span>:

- <span dir="ltr">`AutoLoginUser`</span> — اسم الحساب الذي اخترته. وهو اسم مستخدم، وليس كلمة مرور.
- <span dir="ltr">`RememberPassword`</span> — تُضبط على <span dir="ltr">1</span>. وهي خيار تشغيل أو إيقاف يتيح لعميل <span dir="ltr">Steam</span> استخدام جلسته المحفوظة، ولا تحتوي على أي كلمة مرور.

إذا توقّف التبديل قبل تشغيل <span dir="ltr">Steam</span> من جديد، يحاول البرنامج إعادة القيمتين كما كانتا، ويخبرك إن تعذّر ذلك. ولا يكتب في ملفات <span dir="ltr">Steam</span> نفسها إطلاقًا. أما بياناته فتبقى في مجلده الخاص (راجع [أين تُحفظ بياناتك](#أين-تُحفظ-بياناتك))، ويسجّل المثبّت البرنامج في ويندوز مثل أي برنامج آخر.

## حالات الحسابات والتحقق من التبديل

**لا يعرض <span dir="ltr">SAV</span> حالة «جاهز».** معرفة ما إذا كان الحساب المحفوظ لا يزال يملك جلسة
صالحة لا تتم إلا بالمحاولة — وسجلات <span dir="ltr">Steam</span> نفسها تُظهر رموزًا رُفضت ومُسحت دون
أي إنذار. لذلك تُعرض الحسابات بحالة **محفوظ** أو **يبدأ دون اتصال** أو
**يحتاج مصادقة** أو **نشط**، ولا تُوصف عملية التبديل بأنها *مؤكَّدة* إلا عندما
يتعرّف <span dir="ltr">SAV</span> فعليًا على الحساب بوصفه مسجّل الدخول. وما عدا ذلك يُقال صراحةً.

الحسابات المضبوطة لتبدأ دون اتصال مدعومة كما هي — ولا يطلب منك <span dir="ltr">SAV</span> أبدًا
تحويل أيٍّ منها إلى الاتصال. لا يُبلغ <span dir="ltr">Steam</span> عن مستخدم مسجّل الدخول في الجلسة
غير المتصلة، لذلك يتعرّف <span dir="ltr">SAV</span> عليها من سجل الدخول الخاص بـ <span dir="ltr">Steam</span> نفسه، ولا يعرضها
بحالة **نشط — غير متصل** إلا عندما يذكر ذلك السجل الحساب ويكون أحدث من عميل
<span dir="ltr">Steam</span> الجاري. وحين لا يستطيع التحقق يُبلغ عن التبديل بأنه **«غير مؤكَّد»** بدل
أن يدّعي النجاح.

---

## المتطلبات

- ويندوز 11 (بُني واختُبر على <span dir="ltr">10.0.26300</span>)؛ ويندوز 10 يُرجَّح أن يعمل لكنه غير مُختبَر.
- عميل <span dir="ltr">Steam</span> الرسمي.
- تسجيل دخول كل حساب عبر <span dir="ltr">Steam</span> مرة واحدة على الأقل مع تفعيل «تذكّر كلمة المرور».

## التنزيل والتثبيت

تُنشر الإصدارات في [صفحة الإصدارات](https://github.com/sav-tools/SteamAccountVault/releases)، ومع كل إصدار:

| الملف | ما هو |
|---|---|
| <span dir="ltr">`SAV_v<version>_Setup.exe`</span> | المثبّت. يثبّت البرنامج لمستخدم <span dir="ltr">Windows</span> الحالي فقط، في <span dir="ltr">`%LOCALAPPDATA%\Programs\SteamAccountVault`</span>، دون صلاحيات المسؤول. |
| <span dir="ltr">`SAV_v<version>_Portable_win-x64.zip`</span> | البرنامج نفسه دون تثبيت. |
| <span dir="ltr">`SAV_v<version>_Source.zip`</span> و<span dir="ltr">`SAV_v<version>_Documentation.zip`</span> | المصدر والوثائق لهذا الإصدار. |
| <span dir="ltr">`SHA256SUMS.txt`</span> | قيمة <span dir="ltr">SHA-256</span> لكل ملف مما سبق. |

تحقّق من الملف قبل تشغيله، وقارن النتيجة بالسطر الخاص به في <span dir="ltr">`SHA256SUMS.txt`</span>:

<div dir="ltr">

```powershell
Get-FileHash .\SAV_v1.0.4_Setup.exe -Algorithm SHA256
```

</div>

ويحمل كل إصدار أيضًا الملف <span dir="ltr">`sav-release.json`</span> وتوقيعه <span dir="ltr">`sav-release.json.sig`</span>،
ويتحقق منهما <span dir="ltr">SAV</span> بنفسه قبل أن يعرض أي تحديث. معرّف مفتاح الإصدار هو
<span dir="ltr">`08ea01b6ca098fca6ed502b754d901ba`</span> ومعرّف المفتاح الاحتياطي هو
<span dir="ltr">`32c4c41d592db29d2e4eba8610a86bbf`</span>. المفتاحان العامّان كاملين في
<span dir="ltr">[ShippedTrust.cs](src/SAV.Updates/ShippedTrust.cs)</span>، ويشرح
<span dir="ltr">[RELEASE_SIGNING.md](docs/RELEASE_SIGNING.md)</span> (بالإنجليزية) كيف تتحقق من التوقيع بنفسك.

## التشغيل

**النسخة المثبّتة:** شغّل *<span dir="ltr">Steam Account Vault</span>* من أيقونة سطح المكتب، إن أبقيت هذا الخيار
في المثبّت، أو من قائمة ابدأ. ولإزالته استخدم إعدادات <span dir="ltr">Windows</span> > التطبيقات. يسألك برنامج
الإزالة هل تحتفظ ببياناتك في <span dir="ltr">`%LOCALAPPDATA%\SteamAccountVault`</span> أم تحذفها، ويحتفظ بها ما لم تختر
غير ذلك. ولا يُمسّ <span dir="ltr">Steam</span> في الحالتين.

**النسخة المحمولة:** فُكّ الضغط في أي مجلد وشغّل <span dir="ltr">`SteamAccountVault.exe`</span> دون تثبيت. تُحفظ بيانات البرنامج المحلية في <span dir="ltr">`%LOCALAPPDATA%\SteamAccountVault`</span>.

**وضع العرض التجريبي:** <span dir="ltr">`SteamAccountVault.exe --mock`</span> يعمل على اثني عشر حسابًا
وهميًا ولا يلمس <span dir="ltr">Steam</span> إطلاقًا. مفيد للاطلاع قبل الوثوق به.

خيارات أخرى: <span dir="ltr">`--ar`</span> لبدء الواجهة بالعربية، و<span dir="ltr">`--screenshot <path>`</span> لحفظ صورة
للنافذة ثم الخروج.

## طريقة الاستخدام

1. **إضافة حساب** — اضغط *إضافة حساب*. يفتح <span dir="ltr">SAV</span> برنامج <span dir="ltr">Steam</span>، وتسجّل الدخول هناك
   وتكمل <span dir="ltr">Steam Guard</span>. ثم تعود وتضغط *تحديث*.
2. **التبديل** — اضغط *تبديل* على أي بطاقة. تابع الخطوات الأربع؛ وتخبرك النتيجة
   بما إذا جرى التحقق.
3. **شريط المهام** — يبقى <span dir="ltr">SAV</span> في منطقة الإشعارات. بالزر الأيمن تظهر قائمة بالحساب
   الحالي والمفضلة والتبديل السريع. وإغلاق النافذة يخفيها هناك.

يرفض <span dir="ltr">SAV</span> التبديل أثناء تشغيل لعبة، ولا يغلق أي شيء قسرًا أبدًا.

## التحديثات

صفحة الإعدادات > التحديثات تتحقق من إصدارات هذا المستودع عندما تضغط *التحقق من
وجود تحديثات*، أو مرة يوميًا إذا فعّلت ذلك (وهو متوقف افتراضيًا). لا يرسل التحقق
أي تفاصيل عن الحسابات. لا يستخدم <span dir="ltr">SAV</span> إصدارًا إلا إذا كان وصفه موقّعًا بالمفتاح
المضمَّن في <span dir="ltr">SAV</span> وطابق الملف المنزَّل الحجم وقيمة <span dir="ltr">SHA-256</span> الموقّعين؛ وأي شيء آخر
يُرفض ولا يُستخدم منه شيء. لا يُنزَّل شيء ولا يُثبَّت قبل أن تؤكد. وإذا فشل التثبيت
يعيد المثبّت الإصدار السابق، ولا يقول <span dir="ltr">SAV</span> إن التحديث نجح إلا إذا كان الإصدار الجديد
يعمل وسجّل المثبّت أنه أنهى عمله. التفاصيل في [تصميم التحديث](docs/UPDATE_SECURITY_DESIGN.md).

## اللغات

الإنجليزية والعربية، مع التبديل الفوري من أعلى النافذة. والعربية تقلب الواجهة
بالكامل إلى اتجاه من اليمين إلى اليسار.

## أين تُحفظ بياناتك

| ماذا | أين |
|---|---|
| تسمياتك ومجموعاتك ومفضلاتك وسجل التبديل | <span dir="ltr">`%LOCALAPPDATA%\SteamAccountVault\accounts.db`</span> |
| نسخة احتياطية من قاعدة البيانات، تُحدَّث عند كل تشغيل | <span dir="ltr">`%LOCALAPPDATA%\SteamAccountVault\accounts.db.bak`</span> |
| النسخة الاحتياطية السابقة لها | <span dir="ltr">`%LOCALAPPDATA%\SteamAccountVault\accounts.db.bak.1`</span> |
| بيانات دخولك إلى <span dir="ltr">Steam</span> | **لدى <span dir="ltr">Steam</span>. وليست لدى <span dir="ltr">SAV</span> إطلاقًا.** |

الأسماء والمجموعات والملاحظات التي تكتبها مشفّرة بتقنية <span dir="ltr">DPAPI</span> في <span dir="ltr">Windows</span> لحساب
<span dir="ltr">Windows</span> الخاص بك. أما أسماء حسابات <span dir="ltr">Steam</span> ومعرّفاتها فتُحفظ كما يحفظها <span dir="ltr">Steam</span> نفسه
في <span dir="ltr">`loginusers.vdf`</span>: دون تشفير.

لا يستطيع <span dir="ltr">SAV</span> حذف حساب <span dir="ltr">Steam</span>. ويمكنك **أرشفة** حساب لا تريد رؤيته، وهذا يخفيه داخل <span dir="ltr">SAV</span> فقط. والسجلات الوحيدة التي يستطيع <span dir="ltr">SAV</span> حذفها هي السجلات *غير المرتبطة*، وهي لا تخص أي حساب <span dir="ltr">Steam</span>.

## حل المشكلات

- **يحذّر <span dir="ltr">Windows SmartScreen</span> من الملف.** قد يظهر هذا التحذير لأن المثبّت والملف التنفيذي لا يحملان توقيع <span dir="ltr">Authenticode</span>
  (راجع قسم توقيع التحديثات أدناه). تحقّق من قيمة <span dir="ltr">SHA-256</span> أولًا.
- **تحظر ميزة <span dir="ltr">Smart App Control</span> البرنامج.** تكون هذه الحماية مفعّلة على بعض أجهزة <span dir="ltr">Windows 11</span>. وهي تحظر البرامج
  غير الموقّعة التي لا تعرفها، ولا تتيح خيار التشغيل رغم ذلك، لذلك لا يمكن تثبيت <span dir="ltr">SAV</span> أو تشغيله عليها.
- **«يطلب <span dir="ltr">Steam</span> المصادقة».** لم تعد لدى <span dir="ltr">Steam</span> جلسة محفوظة صالحة لهذا الحساب.
  سجّل الدخول إليه بنفسك في عميل <span dir="ltr">Steam</span> الرسمي مع تفعيل «تذكّر كلمة المرور». لا يطلب
  <span dir="ltr">SAV</span> كلمة مرورك ولا رموز <span dir="ltr">Steam Guard</span>، ولا يراها ولا يحفظها.
- **تنتهي عملية التبديل بنتيجة غير مؤكدة.** اختار <span dir="ltr">Steam</span> الحساب، لكن <span dir="ltr">SAV</span> لم يجد
  جلسة يستطيع تأكيدها. قد يكون هذا متوقعًا لحساب مضبوط على البدء دون اتصال؛ راجع
  [القيود المعروفة](docs/KNOWN_LIMITATIONS.md).
- **«لم يعد <span dir="ltr">Steam</span> للعمل».** افتح <span dir="ltr">Steam</span> بنفسك واختر الحساب. لا يغيّر <span dir="ltr">SAV</span> إلا الحساب
  المحفوظ الذي يبدأ به <span dir="ltr">Steam</span>.
- **يرفض <span dir="ltr">SAV</span> التبديل.** هناك لعبة تعمل. أغلقها أولًا؛ لا يغلق <span dir="ltr">SAV</span> أي شيء قسرًا.
- **يظهر حساب بحالة *كان محفوظًا*.** لم يعد <span dir="ltr">Steam</span> يعرضه حسابًا محفوظًا. سجّل الدخول
  إليه مرة في <span dir="ltr">Steam</span> ثم اضغط *تحديث*.
- **يظهر سجل بحالة *غير مرتبط*.** هو سجل في <span dir="ltr">SAV</span> غير مرتبط بأي حساب <span dir="ltr">Steam</span>. استخدم
  *ربط…* أو *حذف…* عليه؛ وربطه بحساب له سجل بالفعل يعرض دمج السجلين.
- **تظهر صفوف بحالة *مقفل*.** هذه التفاصيل مشفّرة لحساب <span dir="ltr">Windows</span> آخر، أو لا يمكن فك
  تشفيرها هنا. راجع [القيود المعروفة](docs/KNOWN_LIMITATIONS.md).
- **أي مشكلة أخرى.** تستطيع صفحة التشخيص تصدير تقرير منقّح (دون بيانات مصادقة، ومع
  اختصار معرّفات الحسابات إلى آخر أربعة أرقام). اقرأه قبل إرفاقه ببلاغ خطأ.

## البناء من المصدر

يلزم <span dir="ltr">.NET 10 SDK</span> بالإصدار <span dir="ltr">10.0.405</span> أو أحدث. إن كان مُثبَّتًا لحساب المستخدم فقط فلن يكون <span dir="ltr">`dotnet`</span> ضمن
<span dir="ltr">`PATH`</span>:

<div dir="ltr">

```powershell
powershell -ExecutionPolicy Bypass -File tools\build.ps1 build
powershell -ExecutionPolicy Bypass -File tools\build.ps1 test
```

</div>

اختبارات التكامل التي تلمس عميل <span dir="ltr">Steam</span> الحقيقي **تُتخطّى** ما لم تضبط
<span dir="ltr">`SAV_RUN_REAL_STEAM_TESTS=1`</span>، وهي للقراءة فقط.

## توقيع التحديثات وتحذير ويندوز

هذان توقيعان مختلفان. لدى <span dir="ltr">SAV</span> الأول، وليس لديه الثاني.

| | توقيع المشروع للتحديثات | توقيع <span dir="ltr">Authenticode</span> في ويندوز |
|---|---|---|
| هل هو موجود؟ | **نعم** | **لا** |
| ما هو | الملف <span dir="ltr">`sav-release.json.sig`</span>، ويُنشأ بمفتاح الإصدار الخاص بالمشروع | شهادة داخل ملف <span dir="ltr">`.exe`</span> تعرّف ويندوز بالناشر |
| من يتحقق منه | <span dir="ltr">SAV</span>، قبل أن يعرض أي تحديث | ويندوز، ومنه <span dir="ltr">SmartScreen</span> |
| ما الذي يغطيه | وصف الإصدار، وفيه الاسم والحجم وبصمة <span dir="ltr">SHA-256</span> للمثبّت وللنسخة المحمولة | ملف <span dir="ltr">`.exe`</span> نفسه |

لذلك لا يعرض ويندوز ناشرًا موثّقًا، وقد يظهر تحذير <span dir="ltr">SmartScreen</span>. وتوقيع التحديث لا يغيّر ذلك.

لا يستطيع <span dir="ltr">SAV</span> التحقق من النسخة الأولى التي تنزّلها بنفسك. قارن بصمتها <span dir="ltr">SHA-256</span> مع <span dir="ltr">`SHA256SUMS.txt`</span>. وهذا الملف نفسه غير موقَّع؛ وللتحقق بصورة أقوى، تحقّق من توقيع الإصدار كما يشرح <span dir="ltr">[RELEASE_SIGNING.md](docs/RELEASE_SIGNING.md)</span> (بالإنجليزية).

## الوثائق

- [القيود المعروفة](docs/KNOWN_LIMITATIONS.md) — اقرأ هذه تحديدًا
- [ملاحظات الإصدار 1.0.4](docs/RELEASE_NOTES_1.0.4.md)، و[تقرير اختبار 1.0.4](docs/TEST_REPORT_1.0.4.md) (بالإنجليزية)
- للإصدار 1.0.3: [ملاحظات الإصدار](docs/RELEASE_NOTES_1.0.3.md)، و[تقرير الاختبار](docs/TEST_REPORT_1.0.3.md)، و[تدقيق أمان التحديث](docs/AUDIT_REPORT_1.0.3.md)، و[تقرير الخصوصية](docs/PRIVACY_REPORT_1.0.3.md) (بالإنجليزية)
- [دليل المستخدم بالعربية](docs/USER_GUIDE_AR.md) — خطوات التثبيت والتشغيل والتبديل
- [لقطات الشاشة](docs/screenshots/README.md) — مرسومة من بيانات تجريبية
- [تحليل السبب الجذري](docs/ROOT_CAUSE_ANALYSIS.md) — لماذا لم تنجح المحاولات السابقة
- [بحث التوافق مع Steam](docs/STEAM_COMPATIBILITY_RESEARCH.md)
- [تقرير الجدوى](docs/FEASIBILITY_REPORT.md) — النتائج المحاكاة
- [نتائج الاختبار الحقيقي](docs/REAL_TEST_RESULTS.md) — نتائج <span dir="ltr">Steam</span> الحقيقي، منفصلة دائمًا

## الترخيص

<span dir="ltr">MIT</span>. لم يُنسخ أي كود من <span dir="ltr">TcNo Account Switcher</span> (رخصة <span dir="ltr">GPLv3</span>) ولا من أي مشروع آخر.

</div>
