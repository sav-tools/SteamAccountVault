using System.Globalization;

namespace SAV.Localization;

public enum AppLanguage { English, Arabic }

/// <summary>
/// Localized strings for English and Arabic.
///
/// Held as a dictionary rather than RESX so the UI can switch language live
/// without restarting, which matters for a two-language app where the layout
/// direction flips as well as the text.
/// </summary>
public static class Strings
{
    private static readonly Dictionary<string, (string En, string Ar)> Table = new(StringComparer.Ordinal)
    {
        // shell / navigation
        ["App.Name"] = ("Steam Account Vault", "خزنة حسابات ستيم"),
        ["App.ShortName"] = ("SAV", "SAV"),
        ["Nav.AllAccounts"] = ("All Accounts", "جميع الحسابات"),
        ["Nav.Favorites"] = ("Favorites", "المفضلة"),
        ["Nav.Groups"] = ("Groups", "المجموعات"),
        ["Nav.SwitchAccount"] = ("Switch Account", "تبديل الحساب"),
        ["Nav.Activity"] = ("Account Activity", "نشاط الحسابات"),
        ["Nav.Diagnostics"] = ("Diagnostics", "التشخيص"),
        ["Nav.Settings"] = ("Settings", "الإعدادات"),
        ["Nav.About"] = ("About", "حول البرنامج"),

        // all accounts
        ["Accounts.Title"] = ("All Accounts", "جميع الحسابات"),
        ["Accounts.Subtitle"] = ("Manage your Steam accounts and switch between them easily and securely.",
                                 "أدر حسابات Steam وبدّل بينها بسهولة وأمان."),
        ["Accounts.Total"] = ("Total Accounts", "إجمالي الحسابات"),
        ["Accounts.Active"] = ("Active Account", "الحساب النشط"),
        ["Accounts.Remembered"] = ("Remembered by Steam", "محفوظة في Steam"),
        ["Accounts.NeedsAuth"] = ("Need Authentication", "تحتاج مصادقة"),
        ["Accounts.OfflineMode"] = ("Start Offline", "تبدأ دون اتصال"),
        ["Diag.Export"] = ("Export report…", "تصدير التقرير…"),
        ["Diag.ExportTitle"] = ("Save the diagnostic report", "حفظ تقرير التشخيص"),
        ["Diag.ExportDone"] = ("Diagnostic report saved to", "تم حفظ تقرير التشخيص في"),
        ["Diag.ExportFailed"] = ("The diagnostic report could not be saved.", "تعذّر حفظ تقرير التشخيص."),

        // recovery (startup, before the shell exists)
        ["Recovery.Title"] = ("Steam Account Vault — your data", "Steam Account Vault — بياناتك"),
        ["Recovery.RestoreQuestion"] = ("Restore the backup now?", "هل تريد استعادة النسخة الاحتياطية الآن؟"),
        ["Recovery.ContinueQuestion"] = ("Start SAV anyway?", "هل تريد تشغيل البرنامج على أي حال؟"),
        ["Recovery.BackupTaken"] = ("The backup was taken on", "تاريخ النسخة الاحتياطية"),
        ["Recovery.KeptAt"] = ("The damaged file was kept here:", "تم الاحتفاظ بالملف التالف هنا:"),

        // Kept apart from Recovery.KeptAt on purpose. That one is for a
        // SUCCESSFUL restore, where the single named file genuinely is the
        // damaged original. After a FAILED one the named files are whatever SAV
        // could not put back -- a write-ahead log stranded in quarantine, or a
        // copy of the backup left sitting where the database goes -- and
        // calling those "the damaged file" would be wrong about every one of
        // them. The first version of this fix reused the success label, which
        // would have told the user their intact write-ahead log was damaged.
        // The copy SAV owed has been made, so the records are safe; the only
        // thing stuck is SAV's own note. It still pauses backups, because it
        // cannot prove the obligation is discharged while the note is there --
        // and the alternative, measured by a fourth audit, was a dialog and a
        // full database copy on every launch for the life of the install.
        ["Recovery.NoteStuck"] = ("SAV keeps one small note file to remember it owed a copy of your accounts, and cannot delete the note — usually because a file-sync or antivirus tool has it open, or because the file is marked read-only. Until the note is gone SAV will not refresh its backups, so the copies it already has are safe — but accounts you add meanwhile are not backed up. Deleting this file resumes them:",
                                  "يحفظ البرنامج ملف ملاحظة صغيرًا ليتذكّر أنه كان مَدينًا بنسخة من حساباتك، وتعذّر عليه حذف هذه الملاحظة — غالبًا لأن أداة مزامنة ملفات أو مكافحة فيروسات تفتحه، أو لأن الملف للقراءة فقط. وإلى أن تُحذف الملاحظة لن يُحدّث البرنامج نسخه الاحتياطية، فالنسخ الموجودة لديه آمنة، لكن الحسابات التي تضيفها في هذه الأثناء لا تُنسخ احتياطيًا. حذف هذا الملف يُعيد تشغيلها:"),

        // A LABEL, not a sentence. The engine's own Explanation already ends
        // "SAV also could not put everything back. These files were kept, not
        // deleted." -- so the first version of this string made the user read
        // that same sentence twice, back to back, which a fourth audit caught.
        ["Recovery.LeftBehind"] =("These files are not where they were:",
                                   "هذه الملفات ليست في مواضعها الأصلية:"),
        ["Recovery.RestoreFailed"] = ("The restore could not be completed. Nothing was changed.",
                                      "تعذّر إتمام الاستعادة. لم يتغيّر أي شيء."),
        ["Recovery.CheckFailed"] = ("SAV could not check its own data files, so it is starting without that check.",
                                    "تعذّر على البرنامج فحص ملفات بياناته، وسيبدأ من دون هذا الفحص."),
        // This used to end "you can restart SAV and restore it at any time",
        // which was false twice over. The startup backup overwrote the backup
        // with the new empty database on that very start; and once that was
        // fixed, a later start still rotated it away after the user added an
        // account. The text now promises only what the code guarantees: a copy
        // set aside under a name nothing in SAV ever writes to.
        ["Recovery.DeclinedMissing"] = ("SAV will start with an empty account list and create a new data file. Your Steam accounts are not affected.",
                                        "سيبدأ البرنامج بقائمة حسابات فارغة وسيُنشئ ملف بيانات جديدًا. ولا تتأثر حسابات Steam لديك."),
        // "A copy of your backup" rather than "your backup has been copied":
        // SetAside copies when it can and renames when it cannot, so after a
        // rename the file named here IS the backup rather than a copy of it,
        // and accounts.db.bak is no longer where it was. The data is safe
        // either way, which is what the sentence has to be true about.
        ["Recovery.KeptAside"] = ("A copy of your accounts has been set aside here. SAV never overwrites or rotates this file:",
                                  "حُفظت نسخة من حساباتك جانبًا هنا. لا يستبدل البرنامج هذا الملف ولا يدوّره أبدًا:"),
        // The hand-restore instruction used to stop at "rename this file to
        // accounts.db". An audit pointed out that this walks the user straight
        // into the -wal replay hazard RecoveryEngine spends twelve lines
        // guarding against: after an unclean exit the empty database's
        // write-ahead log is still sitting there, and SQLite matches frames by
        // checksum and page number with nothing tying them to a file, so it
        // replays them into whatever is renamed into place.
        // The honest heading for the other case. SAV keeps a file it could not
        // open BECAUSE it cannot tell what is in it, so the KeptAside wording
        // above -- "a copy of your accounts" -- inverts the reason it was
        // kept. A re-verification found that heading printed over exactly such
        // a file, on the path taken when the validator threw.
        ["Recovery.KeptAsideUnread"] = ("SAV could not read these files, so it does not know what is in them. They have been set aside in case one holds your account list. SAV never overwrites or rotates them:",
                                        "تعذّر على البرنامج قراءة هذه الملفات، لذا لا يعرف ما تحتوي عليه. وقد حُفظت جانبًا في حال كان أحدها يحتوي على قائمة حساباتك. ولا يستبدل البرنامج هذه الملفات ولا يدوّرها أبدًا:"),
        ["Recovery.RestoreByHand"] = ("To use it later: close SAV, delete accounts.db and any accounts.db-wal and accounts.db-shm beside it, then rename this file to accounts.db in the same folder and start SAV again.",
                                      "لاستخدامها لاحقًا: أغلق البرنامج، واحذف الملف accounts.db وأي ملفين accounts.db-wal و accounts.db-shm بجواره، ثم أعد تسمية هذا الملف إلى accounts.db في المجلد نفسه وشغّل البرنامج من جديد."),
        // "will not overwrite those copies" was false until the code was fixed
        // to set them aside before saying it. It overwrote them two startups
        // later, via the backup rotation. The text is unchanged because it is
        // now true; what changed is that it is now earned.
        // "older copies of one are present" was a claim SAV could not support.
        // This branch finds files by NAME and never opens them, so with a
        // damaged file sitting there it announced a copy of the user's accounts
        // that held none. Validating here was the wrong fix: the validator
        // opens the database, which leaves a WAL sidecar beside every archived
        // copy. So the message says only what SAV knows -- that these files may
        // be copies -- and still moves every one of them out of harm's way.
        // Keeps a folder that has somehow accumulated kept copies from
        // producing a message box nobody can read. {0} is the number not shown.
        ["Recovery.AndMoreCopies"] = ("... and {0} more in the same folder.",
                                      "... و{0} أخرى في المجلد نفسه."),
        ["Recovery.CopiesExist"] = ("SAV found no account database, but its data folder holds files that may be older copies of one. This is not a fresh installation. SAV has set them aside and will not overwrite them. If your account list is empty, one of these may hold it:",
                                     "لم يجد البرنامج قاعدة بيانات للحسابات، لكن مجلد بياناته يحتوي على ملفات قد تكون نسخًا أقدم منها. هذه ليست عملية تثبيت جديدة. وقد حفظ البرنامج تلك الملفات جانبًا ولن يستبدلها. إن كانت قائمة حساباتك فارغة فقد تكون إحداها تحتوي عليها:"),
        // Covers both ways a copy is made: the live backup is copied so it
        // stays where the next start looks for it, and copies already in the
        // rotation namespace are moved out of it. "Put somewhere safe" is true
        // of both; "move" was true of only one.
        // The remedy used to be "copy them somewhere safe yourself", which asks
        // the user to do the thing SAV has just failed at without telling them
        // why it failed. SAV could not move these files because something has
        // them open -- another copy of SAV, a backup or sync tool, an antivirus
        // scan -- and a plain copy will usually fail for the same reason. A
        // re-verification pointed out that the refusal itself is right and
        // load-bearing, and only the advice was wrong.
        ["Recovery.CannotProtect"] = ("SAV could not move these files somewhere safe, and starting would leave them at risk of being overwritten. One of them may hold your account list. SAV will close instead. Something is probably holding them open: close any other copy of SAV, and any backup, file-sync or antivirus tool that scans this folder. Then copy these files somewhere safe yourself and delete them from this folder, and start SAV again:",
                                       "تعذّر على البرنامج نقل هذه الملفات إلى مكان آمن، وقد يؤدي التشغيل إلى استبدالها. وقد يحتوي أحدها على قائمة حساباتك. سيُغلق البرنامج الآن. من المرجّح أن برنامجًا آخر يفتح هذه الملفات: أغلق أي نسخة أخرى من البرنامج، وأي أداة نسخ احتياطي أو مزامنة ملفات أو مكافحة فيروسات تفحص هذا المجلد. ثم انسخ هذه الملفات بنفسك إلى مكان آمن واحذفها من هذا المجلد، وشغّل البرنامج من جديد:"),

        // The same situation as CannotProtect, with the opposite ending,
        // because the stakes are not the same. Here the user's records are
        // already safe -- a restore has just put them back -- and the only file
        // in the rotation's way is the generation behind the backup. SAV can
        // simply stop refreshing its backups until it can move it, which costs
        // nothing, so closing the application would be a worse answer than
        // carrying on. It says that it is holding the backups back, because a
        // user who is not told will reasonably assume backups are running.
        // "copy it somewhere safe and delete it" is deliberate about the ORDER,
        // and an audit is the reason. This sentence and the note SAV writes
        // beside the database used to point in opposite directions -- the note
        // said delete the note, this said delete the file -- and a user who
        // deleted the file without copying it first destroyed the only copy of
        // the records it held, after which SAV quietly resumed its rotation
        // because there was nothing left to protect. The instruction has to
        // carry its own consequence.
        ["Recovery.ProtectionDeferred"] = ("Your accounts have been restored. One older backup file is still in the way of SAV's own backup rotation, and SAV could not move it, so SAV has paused its backups until it can. The copies SAV already has are safe meanwhile — but accounts you add are not backed up until this is sorted out. SAV will try again each time it starts. Something is probably holding the file open: close any other copy of SAV, and any backup, file-sync or antivirus tool that scans this folder. You can also sort it out yourself: copy this file somewhere safe first, and only then delete it — deleting it without copying it throws away the records it holds:",
                                            "تمت استعادة حساباتك. لا يزال أحد ملفات النسخ الاحتياطي القديمة يعترض دورة النسخ الاحتياطي الخاصة بالبرنامج، وتعذّر على البرنامج نقله، لذلك أوقف البرنامج النسخ الاحتياطي مؤقتًا حتى يتمكن من ذلك. النسخ الموجودة لدى البرنامج آمنة في أثناء ذلك — لكن الحسابات التي تضيفها لن تُنسخ احتياطيًا حتى تُعالج هذه المسألة. وسيحاول البرنامج من جديد في كل مرة يبدأ فيها. من المرجّح أن برنامجًا آخر يفتح هذا الملف: أغلق أي نسخة أخرى من البرنامج، وأي أداة نسخ احتياطي أو مزامنة ملفات أو مكافحة فيروسات تفحص هذا المجلد. ويمكنك أيضًا معالجة الأمر بنفسك: انسخ هذا الملف إلى مكان آمن أولًا، ثم احذفه بعد ذلك فقط — فحذفه دون نسخه يضيّع السجلات التي يحتويها:"),

        ["Accounts.ListUnavailableTitle"] =("Steam's remembered-account list could not be read, so this list may be incomplete.",
                                             "تعذّر قراءة قائمة الحسابات المحفوظة في Steam، لذا قد تكون هذه القائمة غير مكتملة."),
        // Whose data is at fault decides the headline: a damaged row in SAV's own
        // database used to be announced as Steam's list. "May be missing",
        // because an account Steam still remembers stays on the list and loses
        // only what SAV had saved about it.
        ["Accounts.OwnRecordsUnreadableTitle"] = ("Some of SAV's own saved records could not be read, so some names, groups or accounts may be missing.",
                                                  "تعذّرت قراءة بعض السجلات المحفوظة في البرنامج نفسه، لذا قد تنقص بعض الأسماء أو المجموعات أو الحسابات."),
        ["Accounts.BothUnreadableTitle"] = ("Steam's remembered-account list and some of SAV's own saved records could not be read, so some accounts, names or groups may be missing.",
                                            "تعذّرت قراءة قائمة الحسابات المحفوظة في Steam وبعض السجلات المحفوظة في البرنامج نفسه، لذا قد تنقص بعض الحسابات أو الأسماء أو المجموعات."),
        ["Accounts.UnreadableRows"] = ("{0} saved record(s) in SAV's own database could not be read. An account that Steam still remembers is shown without the name, group and notes saved in SAV.",
                                        "تعذّرت قراءة {0} من السجلات في قاعدة بيانات البرنامج. الحساب الذي ما زال محفوظًا في Steam يظهر دون الاسم والمجموعة والملاحظات المحفوظة في البرنامج."),
        // The banner that replaced a silent lie. After three handled failures
        // SAV stops polling, and the window used to go on showing an account as
        // active with nothing saying it had stopped checking.
        ["Shell.PollingStoppedTitle"] = ("SAV has stopped checking which account is signed in.",
                                          "أوقف البرنامج التحقق من الحساب الذي تم تسجيل الدخول به."),
        ["Shell.PollingStoppedDetail"] = ("The account shown as active may be out of date. Restart SAV to resume checking.",
                                           "قد يكون الحساب الظاهر كنشط غير محدَّث. أعد تشغيل البرنامج لاستئناف التحقق."),
        ["Accounts.Search"] = ("Search accounts (name, account, group)…", "ابحث في الحسابات (الاسم، الحساب، المجموعة)…"),
        ["Accounts.AllStatuses"] = ("All Statuses", "كل الحالات"),
        ["Accounts.AllGroups"] = ("All Groups", "كل المجموعات"),
        ["Accounts.SortName"] = ("Name (A–Z)", "الاسم (أ–ي)"),
        ["Accounts.SortRecent"] = ("Most recent", "الأحدث"),
        ["Accounts.Add"] = ("Add Account", "إضافة حساب"),
        ["Accounts.Switch"] = ("Switch", "تبديل"),
        ["Accounts.OpenSteam"] = ("Open Steam", "فتح Steam"),
        ["Accounts.LastLogin"] = ("Last login", "آخر دخول"),
        ["Accounts.Group"] = ("Group", "المجموعة"),
        ["Accounts.SteamId"] = ("Steam ID", "معرّف Steam"),
        ["Accounts.None"] = ("No accounts found.", "لا توجد حسابات."),
        ["Accounts.Showing"] = ("Showing {0} of {1} accounts", "عرض {0} من {1} حسابًا"),

        // table view
        ["Table.Name"] = ("Name", "الاسم"),
        ["Table.Account"] = ("Steam account", "حساب Steam"),
        ["Table.Status"] = ("Status", "الحالة"),
        ["Table.Action"] = ("Action", "إجراء"),

        // statuses
        ["Status.Active"] = ("Active \u2014 Online", "\u0646\u0634\u0637 \u2014 \u0645\u062a\u0635\u0644"),
        ["Status.Remembered"] = ("Remembered", "محفوظ"),
        ["Status.AuthRequired"] = ("Auth Required", "يحتاج مصادقة"),
        ["Status.Offline"] = ("Starts Offline", "يبدأ دون اتصال"),
        ["Status.Unknown"] = ("Unknown", "غير معروف"),
        ["Status.Switching"] = ("Switching…", "جارٍ التبديل…"),
        ["Status.Error"] = ("Error", "خطأ"),
        ["Status.PreviouslyRemembered"] = ("Previously Remembered", "كان محفوظًا"),
        ["Status.Archived"] = ("Archived", "مؤرشف"),
        // 1.0.1. A record that names no Steam account. Not "Previously
        // Remembered": nothing shows Steam ever remembered it.
        ["Status.Unlinked"] = ("Unlinked", "غير مرتبط"),

        // Account management
        ["Edit.Title"] = ("Edit account", "تعديل الحساب"),
        ["Edit.Alias"] = ("Name", "الاسم"),
        ["Edit.AliasHint"] = ("Your own name for this account", "اسمك الخاص لهذا الحساب"),
        ["Edit.Group"] = ("Group", "المجموعة"),
        ["Edit.GroupHint"] = ("Leave empty for no group", "اتركه فارغًا بلا مجموعة"),
        ["Edit.Notes"] = ("Notes", "ملاحظات"),
        ["Edit.NotesHint"] = ("Only you can see these. Never include a password.",
                              "لا يراها أحد غيرك. لا تضع فيها كلمة مرور أبدًا."),
        ["Edit.Color"] = ("Colour", "اللون"),
        ["Edit.ColorDefault"] = ("Default", "الافتراضي"),
        ["Edit.Save"] = ("Save", "حفظ"),
        ["Edit.Cancel"] = ("Cancel", "إلغاء"),
        ["Edit.Archive"] = ("Archive", "أرشفة"),
        ["Edit.Unarchive"] = ("Restore from archive", "استعادة من الأرشيف"),
        ["Edit.Edit"] = ("Edit…", "تعديل…"),
        ["Edit.AliasTaken"] = ("Another account already uses that name.",
                               "هناك حساب آخر يستخدم هذا الاسم."),
        ["Edit.SaveFailed"] = ("That change could not be saved, so nothing was changed.",
                               "تعذّر حفظ هذا التغيير، فلم يتغيّر شيء."),

        // Groups
        ["Groups.Title"] = ("Groups", "المجموعات"),
        ["Groups.Manage"] = ("Manage groups", "إدارة المجموعات"),
        // Arabic counts nouns in four forms, so a single "{0} حساب" would be
        // wrong for every number except the ones it happens to fit. English
        // needs two. AccountCount picks between them.
        ["Groups.CountOne"] = ("1 account", "حساب واحد"),
        ["Groups.CountTwo"] = ("2 accounts", "حسابان"),
        ["Groups.CountFew"] = ("{0} accounts", "{0} حسابات"),
        ["Groups.CountMany"] = ("{0} accounts", "{0} حسابًا"),
        // CLDR's sixth Arabic form, for counts whose last two digits are 00,
        // 01 or 02 -- 100, 101, 102, 200, 1000. Without it those fell to the
        // 11-to-99 accusative form and read as "100 حسابًا".
        ["Groups.CountOther"] = ("{0} accounts", "{0} حساب"),
        ["Groups.CountZero"] = ("No accounts", "لا حسابات"),
        ["Groups.All"] = ("All Groups", "كل المجموعات"),
        ["Groups.None"] = ("No group", "بلا مجموعة"),
        ["Groups.Rename"] = ("Rename group", "إعادة تسمية المجموعة"),
        ["Groups.Delete"] = ("Delete group", "حذف المجموعة"),
        ["Groups.DeleteExplain"] = (
            "Rename a group, or remove it. Removing a group keeps its accounts — they simply stop being grouped.",
            "أعد تسمية مجموعة أو احذفها. حذف المجموعة يُبقي حساباتها، وتصبح فقط بلا مجموعة."),

        // Accounts Steam has forgotten
        ["Forgotten.Explain"] = (
            "Steam no longer remembers this account, so SAV cannot switch to it. Sign in once in the Steam client and it will come back.",
            "لم يعد Steam يتذكّر هذا الحساب، فلا يستطيع SAV التبديل إليه. سجّل الدخول مرة واحدة في تطبيق Steam ليعود."),
        ["Forgotten.SignIn"] = ("Open Steam to sign in", "افتح Steam لتسجيل الدخول"),

        // Records that name no Steam account (1.0.1)
        ["Accounts.SteamAccounts"] = ("Steam Accounts", "حسابات Steam"),
        ["Accounts.UnlinkedRecords"] = ("Unlinked Records", "سجلات غير مرتبطة"),
        ["Accounts.FooterSteam"] = ("Steam accounts", "حسابات Steam"),
        ["Accounts.FooterUnlinked"] = ("Unlinked records", "سجلات غير مرتبطة"),
        ["Accounts.FooterForgotten"] = ("Previously remembered", "كانت محفوظة"),
        ["Unlinked.Explain"] = (
            "This record does not say which Steam account it belongs to, so SAV cannot switch to it. Steam did not remove it. Link it to an account, merge it with that account's record, or delete it.",
            "هذا السجل لا يحدّد حساب Steam الذي ينتمي إليه، فلا يستطيع SAV التبديل إليه. لم يحذفه Steam. اربطه بحساب، أو ادمجه مع سجل ذلك الحساب، أو احذفه."),
        ["Unlinked.Link"] = ("Link…", "ربط…"),
        ["Unlinked.Delete"] = ("Delete…", "حذف…"),
        ["Unlinked.DeleteTitle"] = ("Delete unlinked record", "حذف سجل غير مرتبط"),
        ["Unlinked.DeleteConfirm"] = (
            "Delete the unlinked record \"{0}\" from SAV?\n\nIts name, group, notes and colour will be removed from SAV. No Steam account, session or file is touched. This cannot be undone.",
            "هل تريد حذف السجل غير المرتبط «{0}» من SAV؟\n\nسيُحذف اسمه ومجموعته وملاحظاته ولونه من SAV. لن يُمسّ أي حساب أو جلسة أو ملف في Steam. لا يمكن التراجع عن ذلك."),
        ["Unlinked.Locked"] = (
            "This record's details cannot be decrypted here, so it cannot be linked, merged or deleted from this Windows account.",
            "لا يمكن فك تشفير تفاصيل هذا السجل هنا، لذا لا يمكن ربطه أو دمجه أو حذفه من حساب Windows هذا."),
        ["Unlinked.Refused"] = (
            "The records changed since you opened this, so nothing was changed. Close it and try again.",
            "تغيّرت السجلات منذ فتحت هذه النافذة، فلم يتغيّر شيء. أغلقها وحاول مرة أخرى."),
        ["Unlinked.AccountHasRecord"] = (
            "That Steam account already has a record, so the two must be merged rather than linked. Nothing was changed.",
            "لحساب Steam هذا سجل بالفعل، لذا يجب دمج السجلّين لا ربطهما. لم يتغيّر شيء."),

        ["Link.Title"] = ("Link to a Steam account", "ربط بحساب Steam"),
        ["Link.Intro"] = (
            "Choose the Steam account this record belongs to. SAV only changes its own records: no Steam file, session or setting is touched.",
            "اختر حساب Steam الذي ينتمي إليه هذا السجل. يغيّر SAV سجلاته فقط: لا يُمسّ أي ملف أو جلسة أو إعداد في Steam."),
        ["Link.Suggested"] = ("Possible match", "تطابق محتمل"),
        ["Link.SuggestHint"] = (
            "Suggestions are based on similar names only. Check before you confirm; nothing is linked until you do.",
            "الاقتراحات مبنية على تشابه الأسماء فقط. تحقّق قبل التأكيد؛ لا يُربط شيء حتى تؤكّد."),
        ["Link.Reason.AliasIsAccountName"] = ("same as the Steam login name", "مطابق لاسم تسجيل الدخول"),
        ["Link.Reason.AliasIsPersonaName"] = ("same as the Steam profile name", "مطابق لاسم الملف الشخصي"),
        ["Link.Reason.AliasOverlapsAccountName"] = ("similar to the Steam login name", "مشابه لاسم تسجيل الدخول"),
        ["Link.Reason.AliasOverlapsPersonaName"] = ("similar to the Steam profile name", "مشابه لاسم الملف الشخصي"),
        ["Link.WillLink"] = (
            "This account has no SAV record yet. This record will be linked to it, keeping its name, group, notes, colour, favourite and archive setting.",
            "ليس لهذا الحساب سجل في SAV بعد. سيُربط به هذا السجل مع الاحتفاظ باسمه ومجموعته وملاحظاته ولونه وتفضيله وحالة أرشفته."),
        ["Link.WillMerge"] = (
            "This account already has a SAV record. The two will be merged into one. Anything only one of them has is kept.",
            "لهذا الحساب سجل في SAV بالفعل. سيُدمج السجلّان في سجل واحد، ويُحتفظ بكل ما يوجد في أحدهما فقط."),
        ["Link.NoConflicts"] = ("The two records do not disagree on anything.", "لا يختلف السجلّان في أي شيء."),
        ["Link.Conflicts"] = ("These details differ. Choose which to keep:", "هذه التفاصيل مختلفة. اختر ما تريد الاحتفاظ به:"),
        ["Link.KeepAccount"] = ("Account's record", "سجل الحساب"),
        ["Link.KeepThis"] = ("This record", "هذا السجل"),
        ["Link.KeepBoth"] = ("Keep both", "الاحتفاظ بكليهما"),
        ["Link.ChooseAll"] = ("Choose a value for every difference first.", "اختر قيمة لكل اختلاف أولًا."),
        ["Link.Confirm"] = ("Link", "ربط"),
        ["Link.ConfirmMerge"] = ("Merge", "دمج"),
        ["Link.Empty"] = ("(empty)", "(فارغ)"),
        ["Merge.Field.Alias"] = ("Name", "الاسم"),
        ["Merge.Field.Group"] = ("Group", "المجموعة"),
        ["Merge.Field.Notes"] = ("Notes", "الملاحظات"),
        ["Merge.Field.Color"] = ("Colour", "اللون"),
        ["Merge.Field.Favorite"] = ("Favourite", "المفضلة"),
        ["Merge.Field.Archived"] = ("Archived", "الأرشفة"),

        // Filters
        ["Filter.AllStatuses"] = ("All Statuses", "كل الحالات"),
        ["Filter.ShowArchived"] = ("Show archived", "إظهار المؤرشفة"),

        // switching
        ["Switch.Title"] = ("Switch Accounts", "تبديل الحسابات"),
        ["Switch.Subtitle"] = ("Switching to the selected Steam account safely.", "جاري التبديل إلى حساب Steam محدد بأمان."),
        ["Switch.Current"] = ("Current Account", "الحساب الحالي"),
        ["Switch.Target"] = ("Target Account", "الحساب المستهدف"),
        ["Switch.ActiveNow"] = ("Active now", "نشط حاليًا"),
        ["Switch.ReadyToSwitch"] = ("Selected", "محدد للتبديل"),
        ["Switch.InProgress"] = ("Switching between accounts…", "جاري التبديل بين الحسابات…"),
        ["Switch.Step.Checking"] = ("Checking Steam Status", "التحقق من حالة Steam"),
        ["Switch.Step.CheckingSub"] = ("Checking Steam state and running games…", "التحقق من حالة Steam والألعاب النشطة…"),
        ["Switch.Step.Closing"] = ("Closing Steam Safely", "إغلاق Steam بأمان"),
        ["Switch.Step.ClosingSub"] = ("Asking Steam to shut down gracefully…", "طلب إغلاق Steam بطريقة آمنة…"),
        ["Switch.Step.Starting"] = ("Starting Steam", "تشغيل Steam"),
        ["Switch.Step.StartingSub"] = ("Starting Steam with the selected account…", "تشغيل Steam باستخدام الحساب المستهدف…"),
        ["Switch.Step.Verifying"] = ("Verifying Active Account", "التحقق من الحساب النشط"),
        ["Switch.Step.VerifyingSub"] = ("Confirming the requested account became active…", "تأكيد أن الحساب المطلوب أصبح نشطًا…"),
        ["Switch.State.Pending"] = ("Waiting", "في الانتظار"),
        ["Switch.State.Running"] = ("In progress", "جاري التنفيذ"),
        ["Switch.State.Done"] = ("Complete", "مكتمل"),
        ["Switch.State.Failed"] = ("Failed", "فشل"),
        ["Switch.Cancel"] = ("Cancel", "إلغاء العملية"),
        ["Switch.Retry"] = ("Retry", "إعادة المحاولة"),
        ["Switch.Recent"] = ("Recent switches", "آخر عمليات التبديل"),
        ["Switch.ViewFullLog"] = ("View full history", "عرض السجل الكامل"),
        ["Switch.Estimated"] = ("Typically ~10 seconds", "عادةً ~10 ثوانٍ"),
        ["Switch.NoHistory"] = ("No switches yet.", "لا توجد عمليات تبديل بعد."),

        // outcomes
        ["Outcome.Completed"] = ("Verified — the account is signed in and active.",
                                 "تم التحقق — الحساب مسجّل الدخول ونشط."),
        ["Outcome.NotSignedIn"] = ("Steam selected the account but no session exists, so this is UNVERIFIED. Expected for an account that starts offline.",
                                   "اختار Steam الحساب لكن لا توجد جلسة، لذلك النتيجة غير مؤكدة. هذا متوقع لحساب يبدأ دون اتصال."),
        ["Outcome.AuthRequired"] = ("Steam is asking for authentication. Complete it in Steam — SAV never handles credentials.",
                                    "يطلب Steam المصادقة. أكملها داخل Steam — لا يتعامل SAV مع بيانات الدخول إطلاقًا."),
        ["Outcome.Mismatch"] = ("A different account became active.", "أصبح حساب مختلف هو النشط."),
        ["Outcome.DidNotStart"] = ("Steam did not come back up. Open Steam manually and choose your account.",
                                   "لم يعد Steam للعمل. افتح Steam يدويًا واختر حسابك."),
        ["Outcome.Unverified"] = ("Could not verify the active account.", "تعذّر التحقق من الحساب النشط."),
        ["Outcome.CancelledUnchanged"] = (
            "Cancelled. The account selection was not changed. If Steam was closed, open it when you are ready.",
            "تم الإلغاء. لم يتغيّر اختيار الحساب. إذا أُغلق Steam فافتحه عندما تكون جاهزًا."),
        ["Outcome.CancelledRestored"] = (
            "Cancelled before Steam was started. Your previous account selection was put back. If Steam was closed, open it when you are ready.",
            "تم الإلغاء قبل تشغيل Steam. أُعيد اختيار حسابك السابق. إذا أُغلق Steam فافتحه عندما تكون جاهزًا."),
        ["Outcome.CancelledAfterStart"] = (
            "You cancelled while SAV was checking the result. Steam had already been started for this account, so the switch is UNVERIFIED. Look at Steam to see which account is signed in.",
            "ألغيت أثناء تحقق SAV من النتيجة. كان Steam قد بدأ بالفعل لهذا الحساب، لذلك النتيجة غير مؤكدة. انظر إلى Steam لمعرفة الحساب المسجّل."),
        ["Outcome.StoppedUnchanged"] = (
            "The switch stopped because of an error, before Steam was started. The account selection was not changed. If Steam was closed, open it when you are ready.",
            "توقف التبديل بسبب خطأ قبل تشغيل Steam. لم يتغيّر اختيار الحساب. إذا أُغلق Steam فافتحه عندما تكون جاهزًا."),
        ["Outcome.StoppedRestored"] = (
            "The switch stopped because of an error, before Steam was started. Your previous account selection was put back. If Steam was closed, open it when you are ready.",
            "توقف التبديل بسبب خطأ قبل تشغيل Steam. أُعيد اختيار حسابك السابق. إذا أُغلق Steam فافتحه عندما تكون جاهزًا."),
        ["Outcome.RestoreFailed"] = (
            "The switch stopped before Steam was started, and your previous account selection could NOT be put back. Open Steam and choose your account yourself.",
            "توقف التبديل قبل تشغيل Steam، وتعذّرت إعادة اختيار حسابك السابق. افتح Steam واختر حسابك بنفسك."),
        ["Outcome.GameRunning"] = ("A game is running. SAV never interrupts a running game.",
                                   "هناك لعبة قيد التشغيل. لا يقاطع SAV لعبة جارية أبدًا."),

        // diagnostics
        ["Diag.Title"] = ("Diagnostics", "التشخيص"),
        ["Diag.SteamState"] = ("Steam state", "حالة Steam"),
        ["Diag.SteamProcesses"] = ("Steam processes", "عمليات Steam"),
        ["Diag.SteamPath"] = ("Steam path", "مسار Steam"),
        ["Diag.ClientBuild"] = ("Steam client build", "إصدار عميل Steam"),
        ["Diag.Storage"] = ("Local storage (SAV)", "التخزين المحلي (SAV)"),
        ["Diag.LastCheck"] = ("Last check", "آخر فحص"),
        ["Diag.RunFull"] = ("Run full diagnostics", "تشغيل التشخيص الكامل"),
        ["Diag.Copy"] = ("Copy report", "نسخ التقرير"),
        ["Diag.Running"] = ("Running", "قيد التشغيل"),
        ["Diag.NotRunning"] = ("Not running", "غير قيد التشغيل"),
        ["Diag.Healthy"] = ("Healthy", "سليم"),
        ["Diag.NoneActive"] = ("No active switch", "لا توجد عمليات نشطة"),

        // security banner
        ["Security.Title"] = ("Security and privacy", "الأمان والخصوصية"),
        ["Security.Body"] = ("SAV never stores Steam passwords or Steam Guard codes, and never reads Steam's authentication files. It uses only Steam's own supported mechanisms and the local data you authorise on this device.",
                             "لا يخزّن SAV كلمات مرور Steam أو رموز Steam Guard، ولا يقرأ ملفات المصادقة الخاصة بـ Steam. يستخدم فقط آليات Steam الرسمية والبيانات المحلية المصرّح بها على جهازك."),
        ["Security.Badge"] = ("High protection", "حماية عالية"),
        ["Security.BadgeLimited"] = ("Limited protection", "حماية محدودة"),

        // Shown only when ProtectedData actually succeeded. The Arabic
        // reference image carried a DPAPI claim in its footer long before any
        // DPAPI existed in the source; the rule in CLAUDE.md is that this
        // sentence appears when the code does and not one commit sooner, and
        // that it says what is protected and what is not.
        ["Security.BadgeSub"] = (
            "Your names and notes are encrypted for this Windows account",
            "أسماؤك وملاحظاتك مشفَّرة لحساب Windows هذا"),
        ["Security.BadgeSubUnprotected"] = (
            "Windows encryption is unavailable, so your names and notes are stored as plain text",
            "تشفير Windows غير متاح، لذا تُخزَّن أسماؤك وملاحظاتك كنص عادي"),

        // Encrypted, but the file's old free pages could not be rewritten.
        // The new values ARE protected, so this must not say plain text.
        ["Security.BadgeSubStale"] = (
            "Encrypted, but older copies of your text may remain inside the database file",
            "مشفَّرة، لكن قد تبقى نسخ قديمة من نصوصك داخل ملف قاعدة البيانات"),

        // The data IS encrypted here. Saying it is unprotected would be the
        // opposite of the truth, and would invite the user to retype
        // everything over records that are perfectly intact.
        // Neutral about the cause: the same state is reached by a database
        // from another Windows account and by one restored on another
        // computer, and the code cannot tell which.
        // Encrypted, but unopenable here because Windows protection itself
        // is broken. Deliberately does NOT say "plain text" -- the data on
        // disk is ciphertext, and Unavailable's wording would be the exact
        // wrong-direction claim the state enum exists to prevent.
        ["Security.BadgeBrokenHere"] = ("Cannot be unlocked", "\u062a\u0639\u0630\u0651\u0631 \u0641\u062a\u062d\u0647\u0627"),
        ["Security.BadgeSubBrokenHere"] = (
            "Your names and notes are encrypted, but Windows protection is not working on this computer, so they cannot be read",
            "\u0623\u0633\u0645\u0627\u0624\u0643 \u0648\u0645\u0644\u0627\u062d\u0638\u0627\u062a\u0643 \u0645\u0634\u0641\u0651\u0631\u0629\u060c \u0644\u0643\u0646 \u062d\u0645\u0627\u064a\u0629 Windows \u0644\u0627 \u062a\u0639\u0645\u0644 \u0639\u0644\u0649 \u0647\u0630\u0627 \u0627\u0644\u0643\u0645\u0628\u064a\u0648\u062a\u0631\u060c \u0644\u0630\u0627 \u0644\u0627 \u064a\u0645\u0643\u0646 \u0642\u0631\u0627\u0621\u062a\u0647\u0627"),

        // Used when the state could not be determined at all -- asking the
        // store threw. It says so, rather than guessing in either direction.
        // Offline mode is a CHOICE, not a fault, so this says what happened
        // and what it means without suggesting anything needs fixing.
        // "Active - Offline": a real, confirmed session with no network.
        ["Status.ActiveOffline"] = (
            "Active \u2014 Offline",
            "\u0646\u0634\u0637 \u2014 \u063a\u064a\u0631 \u0645\u062a\u0635\u0644"),

        // Not a failure, and worded so it does not read as one.
        ["Status.Unverified"] = (
            "Unverified",
            "\u063a\u064a\u0631 \u0645\u0624\u0643\u0651\u062f"),

        ["Outcome.OfflineVerified"] = (
            "Switched. This account starts in offline mode, and Steam signed it in offline \u2014 confirmed from Steam\u2019s own login record. Features that need the internet stay unavailable until you choose Go Online in Steam.",
            "\u062a\u0645 \u0627\u0644\u062a\u0628\u062f\u064a\u0644. \u064a\u0628\u062f\u0623 \u0647\u0630\u0627 \u0627\u0644\u062d\u0633\u0627\u0628 \u0641\u064a \u0648\u0636\u0639 \u0639\u062f\u0645 \u0627\u0644\u0627\u062a\u0635\u0627\u0644\u060c \u0648\u0642\u062f \u0633\u062c\u0651\u0644 Steam \u062f\u062e\u0648\u0644\u0647 \u062f\u0648\u0646 \u0627\u062a\u0635\u0627\u0644 \u2014 \u062a\u0645 \u0627\u0644\u062a\u0623\u0643\u062f \u0645\u0646 \u0633\u062c\u0644\u0651 \u062f\u062e\u0648\u0644 Steam \u0646\u0641\u0633\u0647. \u062a\u0628\u0642\u0649 \u0627\u0644\u0645\u064a\u0632\u0627\u062a \u0627\u0644\u062a\u064a \u062a\u062d\u062a\u0627\u062c \u0625\u0644\u0649 \u0627\u0644\u0625\u0646\u062a\u0631\u0646\u062a \u063a\u064a\u0631 \u0645\u062a\u0627\u062d\u0629 \u062d\u062a\u0649 \u062a\u062e\u062a\u0627\u0631 \u0627\u0644\u0627\u062a\u0635\u0627\u0644 \u0641\u064a Steam."),

        ["Security.BadgeSubUnknown"] = (
            "SAV could not check how your names and notes are stored on this computer",
            "\u062a\u0639\u0630\u0651\u0631 \u0639\u0644\u0649 SAV \u0627\u0644\u062a\u062d\u0642\u0642 \u0645\u0646 \u0643\u064a\u0641\u064a\u0629 \u062a\u062e\u0632\u064a\u0646 \u0623\u0633\u0645\u0627\u0626\u0643 \u0648\u0645\u0644\u0627\u062d\u0638\u0627\u062a\u0643 \u0639\u0644\u0649 \u0647\u0630\u0627 \u0627\u0644\u0643\u0645\u0628\u064a\u0648\u062a\u0631"),

        // Its own wording, not a neighbour's. "High protection" would be a
        // lie and "stored as plain text" would be wrong about the records
        // that ARE encrypted -- this state is precisely the mixture.
        ["Security.BadgeStillPlain"] = ("Partly unprotected", "حماية جزئية"),
        ["Security.BadgeSubStillPlain"] = (
            "Most of your names and notes are encrypted, but at least one record is still "
            + "stored as plain text and could not be encrypted automatically.",
            "معظم أسمائك وملاحظاتك مشفّرة، لكن سجلاً واحداً على الأقل ما زال مخزّناً كنص عادي "
            + "ولم يتمكن التطبيق من تشفيره تلقائياً."),

        ["Security.BadgeAnotherUser"] = ("Locked", "مقفلة"),
        ["Security.BadgeSubAnotherUser"] = (
            "Your names and notes are encrypted and cannot be read by this Windows account",
            "أسماؤك وملاحظاتك مشفَّرة ولا يمكن لحساب Windows هذا قراءتها"),

        // Shown on a row whose own fields could not be decrypted.
        ["Rekey.Title"] = ("Locked private details", "تفاصيل خاصة مقفلة"),
        ["Rekey.Explain"] = (
            "Your account names and notes cannot be decrypted by this Windows account, usually because the database was created under a different Windows account or on another computer. Your accounts, their Steam names and your favourites are all intact. Opening it from the Windows account that created it will show everything again.",
            "تتعذّر قراءة أسماء حساباتك وملاحظاتك بواسطة حساب Windows هذا، غالبًا لأن قاعدة البيانات أُنشئت ضمن حساب Windows مختلف أو على كمبيوتر آخر. حساباتك وأسماؤها في Steam ومفضلاتك كلها سليمة. سيؤدي فتحها من حساب Windows الذي أنشأها إلى إظهار كل شيء مرة أخرى."),
        ["Rekey.Button"] = ("Start again on this machine", "ابدأ من جديد على هذا الجهاز"),
        ["Rekey.Confirm"] = (
            "This clears the names, groups and notes that cannot be read, and keeps every account. A backup is saved first. Press again to go ahead.",
            "سيؤدي هذا إلى مسح الأسماء والمجموعات والملاحظات التي يتعذر قراءتها، مع الاحتفاظ بكل حساب. يتم حفظ نسخة احتياطية أولاً. اضغط مرة أخرى للمتابعة."),
        // {1} is the backup path. It is NOT in the .bak rotation and nothing
        // ever deletes it, so the user has to be told where it is -- it is
        // the only copy of the original Windows account's encrypted names
        // and notes.
        ["Rekey.Done"] = ("Done. {0} accounts were kept; their unreadable names and notes were replaced. A copy of the database as it was is saved at {1} - nothing will delete it, so move or remove it yourself when you no longer need it.",
                          "تم. تم الاحتفاظ بـ {0} حساب؛ وتم استبدال الأسماء والملاحظات غير المقروءة. تم حفظ نسخة من قاعدة البيانات كما كانت في {1} - لن يحذفها شيء، لذا انقلها أو احذفها بنفسك عندما لا تعود بحاجة إليها."),
        // {0} is the backup path. "Nothing was changed" is true of the
        // database and false of the folder: the backup is taken before the
        // transaction, so a full copy is left behind even when the re-key
        // fails. Nothing rotates or deletes it, so it must be named.
        ["Rekey.Failed"] = ("Could not start again on this machine. Your details were not changed, but a copy of the database was saved to {0} and nothing will remove it.",
                            "تعذّر البدء من جديد على هذا الجهاز. لم تتغير تفاصيلك، لكن تم حفظ نسخة من قاعدة البيانات في {0} ولن يقوم أي شيء بإزالتها."),

        ["Security.BadgeDamaged"] = ("Some records unreadable", "بعض السجلات غير قابلة للقراءة"),
        ["Security.BadgeSubDamaged"] = (
            "Some of your names and notes cannot be decrypted on this computer",
            "تتعذّر قراءة بعض أسمائك وملاحظاتك على هذا الكمبيوتر"),

        ["Edit.NewerVersion"] = (
            "This database was created by a newer version of Steam Account Vault, so it cannot be changed here. Your accounts are safe.",
            "\u062a\u0645 \u0625\u0646\u0634\u0627\u0621 \u0642\u0627\u0639\u062f\u0629 \u0627\u0644\u0628\u064a\u0627\u0646\u0627\u062a \u0647\u0630\u0647 \u0628\u0648\u0627\u0633\u0637\u0629 \u0625\u0635\u062f\u0627\u0631 \u0623\u062d\u062f\u062b \u0645\u0646 Steam Account Vault\u060c \u0644\u0630\u0627 \u0644\u0627 \u064a\u0645\u0643\u0646 \u062a\u063a\u064a\u064a\u0631\u0647\u0627 \u0647\u0646\u0627. \u062d\u0633\u0627\u0628\u0627\u062a\u0643 \u0622\u0645\u0646\u0629."),

        ["Edit.CannotProtect"] = (
            "This database is encrypted and its key cannot be opened by this Windows account, so new details cannot be saved. Your existing accounts are intact.",
            "قاعدة البيانات هذه مشفَّرة ولا يمكن لحساب Windows هذا فتح مفتاحها، لذا يتعذّر حفظ تفاصيل جديدة. حساباتك الحالية سليمة."),

        ["Account.Locked"] = ("Locked", "مقفل"),
        // Deliberately neutral about the cause. These are reached both when
        // the database belongs to another Windows account and when a single
        // stored value is damaged, and naming the wrong cause is worse than
        // naming none: it tells the user to go and find a Windows account
        // that has nothing to do with it.
        ["Account.LockedHint"] = (
            "The name and notes for this account cannot be decrypted by this Windows account, so they cannot be shown or changed here. The account itself is intact.",
            "تتعذّر قراءة اسم هذا الحساب وملاحظاته بواسطة حساب Windows هذا، لذا لا يمكن عرضها أو تغييرها هنا. الحساب نفسه سليم."),
        ["Edit.Locked"] = (
            "This account's name and notes cannot be decrypted by this Windows account, so they cannot be changed here.",
            "تتعذّر قراءة اسم هذا الحساب وملاحظاته بواسطة حساب Windows هذا، لذا لا يمكن تغييرها هنا."),

        // add-account wizard
        ["Wizard.Title"] = ("Add a Steam account", "إضافة حساب Steam"),
        ["Wizard.Subtitle"] = ("SAV never asks for your Steam password. You sign in through the official Steam client, and SAV picks the account up from Steam's own remembered list.",
                               "لا يطلب SAV كلمة مرور Steam أبدًا. تسجّل الدخول عبر عميل Steam الرسمي، ثم يلتقط SAV الحساب من قائمة Steam المحفوظة."),
        ["Wizard.Step1"] = ("Open the official Steam client", "افتح عميل Steam الرسمي"),
        ["Wizard.Step1Sub"] = ("SAV will close its own window out of your way if you need it to.",
                               "يمكن إبعاد نافذة SAV إن احتجت ذلك."),
        ["Wizard.Step2"] = ("Sign in and complete Steam Guard", "سجّل الدخول وأكمل Steam Guard"),
        ["Wizard.Step2Sub"] = ("Do this inside Steam, and tick \"Remember my password\" so Steam keeps the session. SAV never sees any of it.",
                               "أكمل ذلك داخل Steam، وفعّل \"تذكّر كلمة المرور\" ليحتفظ Steam بالجلسة. لا يرى SAV أيًا من ذلك."),
        ["Wizard.Step3"] = ("Come back and refresh", "عُد وحدّث القائمة"),
        ["Wizard.Step3Sub"] = ("SAV reads Steam's remembered-account list and registers the non-sensitive details only.",
                               "يقرأ SAV قائمة الحسابات المحفوظة في Steam ويسجّل البيانات غير الحسّاسة فقط."),
        ["Wizard.Found"] = ("Accounts Steam currently remembers", "الحسابات المحفوظة حاليًا في Steam"),
        ["Wizard.NoPassword"] = ("SAV has no password field, anywhere. It cannot store a Steam password, a Steam Guard code or an authentication token, because there is nowhere in the application to put one.",
                                 "لا يحتوي SAV على أي حقل لكلمة المرور إطلاقًا. لا يمكنه تخزين كلمة مرور Steam أو رمز Steam Guard أو رمز مصادقة، لأنه لا يوجد مكان في التطبيق لذلك."),

        // lock
        ["Lock.Title"] = ("SAV is locked", "SAV مُقفل"),
        ["Lock.Body"] = ("Unlock to see and switch your accounts.", "افتح القفل لعرض حساباتك والتبديل بينها."),
        ["Lock.Unlock"] = ("Unlock", "فتح القفل"),
        ["Lock.Lock"] = ("Lock SAV", "قفل SAV"),
        ["Lock.Checking"] = ("Asking Windows to verify you…", "جارٍ التحقق منك عبر Windows…"),
        ["Lock.HelloPrompt"] = ("Unlock Steam Account Vault", "فتح قفل خزنة حسابات ستيم"),
        ["Lock.NoHello"] = ("Windows Hello is not set up on this PC, so SAV cannot use it. The lock now opens without it.",
                            "لم يتم إعداد Windows Hello على هذا الجهاز، لذا لا يستطيع SAV استخدامه. يُفتح القفل الآن بدونه."),
        ["Lock.Refused"] = ("Windows did not verify you. Try again.", "لم يتحقق Windows منك. حاول مرة أخرى."),
        ["Lock.HelloError"] = ("Windows Hello could not be reached. The lock opened without it.",
                               "تعذّر الوصول إلى Windows Hello. فُتح القفل بدونه."),
        ["Lock.UseHello"] = ("Require Windows Hello to unlock", "اطلب Windows Hello لفتح القفل"),
        ["Lock.HelloUnavailable"] = ("Not set up on this PC", "غير مُعد على هذا الجهاز"),
        ["Lock.Hint"] = ("This lock hides the window. It is not encryption, and it does not protect your Steam accounts — Steam holds those credentials, not SAV.",
                         "هذا القفل يخفي النافذة فقط. إنه ليس تشفيرًا ولا يحمي حسابات Steam — فبيانات الدخول لدى Steam وليست لدى SAV."),

        // tray
        ["Tray.Open"] = ("Open SAV", "فتح SAV"),
        ["Tray.SwitchAccount"] = ("Switch Account", "تبديل الحساب"),
        ["Tray.Favorites"] = ("Favorites", "المفضلة"),
        ["Tray.AddAccount"] = ("Add Account…", "إضافة حساب…"),
        ["Tray.Exit"] = ("Exit", "خروج"),
        ["Tray.ActivePrefix"] = ("Active:", "النشط:"),

        // settings
        ["Settings.Title"] = ("Settings", "الإعدادات"),
        ["Settings.Language"] = ("Language", "اللغة"),
        ["Settings.Theme"] = ("Theme", "المظهر"),
        ["Settings.ThemeDark"] = ("Dark", "داكن"),
        ["Settings.ThemeLight"] = ("Light", "فاتح"),
        ["Settings.ConfirmSwitch"] = ("Ask before switching", "التأكيد قبل التبديل"),

        ["Storage.SaveFailed"] = ("Could not save that change. Your accounts are unaffected.",
                                  "تعذّر حفظ هذا التغيير. لم تتأثر حساباتك."),

        // common
        ["Common.Refresh"] = ("Refresh", "تحديث"),
        ["Common.Close"] = ("Close", "إغلاق"),
        ["Common.Dismiss"] = ("Dismiss", "تجاهل"),
        ["Common.Unknown"] = ("Unknown", "غير معروف"),
        ["Common.Never"] = ("Never", "أبدًا"),
        ["Common.Yes"] = ("Yes", "نعم"),
        ["Common.No"] = ("No", "لا"),

        ["Settings.LanguageHint"] = ("Arabic switches the whole interface to a right-to-left layout.",
            "تحوّل العربية الواجهة بأكملها إلى تخطيط من اليمين إلى اليسار."),

        // Updates (1.0.3). Every sentence here is a claim the updater can
        // stand behind: "verified" only after the signature, length and
        // SHA-256 checks, "updated" only when the NEW version is running.
        ["Update.Title"] = ("Updates", "التحديثات"),
        ["Update.Installed"] = ("Installed version: {0}", "الإصدار المثبّت: {0}"),
        ["Update.LastCheck"] = ("Last checked: {0}", "آخر تحقق: {0}"),
        ["Update.Check"] = ("Check for updates", "التحقق من وجود تحديثات"),
        ["Update.Daily"] = ("Check once a day in the background", "التحقق مرة واحدة يوميًا في الخلفية"),
        ["Update.DailyHint"] = (
            "Off unless you turn it on. A check only asks the release server which versions exist: it sends no account details and never downloads or installs anything by itself.",
            "متوقف ما لم تقم بتشغيله. يقتصر التحقق على سؤال خادم الإصدارات عن الإصدارات المتاحة: لا يرسل أي تفاصيل عن الحسابات، ولا ينزّل أو يثبّت أي شيء من تلقاء نفسه."),
        ["Update.Trust"] = (
            "Downloads are accepted only if they match a release description signed with the key built into SAV. The installer itself is not Authenticode-signed, so Windows SmartScreen may still warn about it.",
            "لا تُقبل التنزيلات إلا إذا طابقت وصف إصدار موقّعًا بالمفتاح المضمَّن في SAV. المثبّت نفسه غير موقّع بتوقيع Authenticode، لذا قد يحذّر منه Windows SmartScreen."),
        ["Update.State.Never"] = ("Not checked yet.", "لم يتم التحقق بعد."),
        ["Update.State.Checking"] = ("Checking for updates...", "جارٍ التحقق من وجود تحديثات..."),
        ["Update.State.UpToDate"] = ("SAV is up to date.", "SAV محدَّث."),
        ["Update.State.Available"] = ("Version {0} is available.", "الإصدار {0} متاح."),
        ["Update.State.LinkOnly"] = (
            "Version {0} is available. This build cannot verify downloads yet, so it only offers the release page.",
            "الإصدار {0} متاح. لا يستطيع هذا الإصدار التحقق من التنزيلات بعد، لذا يكتفي بعرض صفحة الإصدار."),
        ["Update.State.NotConfigured"] = (
            "Updates are not set up in this build: no release source has been approved yet. Nothing is checked.",
            "التحديثات غير مُعدّة في هذا الإصدار: لم تتم الموافقة على مصدر للإصدارات بعد. لا يتم التحقق من أي شيء."),
        ["Update.State.Offline"] = (
            "Could not reach the release server. Nothing was changed.",
            "تعذّر الوصول إلى خادم الإصدارات. لم يتغيّر شيء."),
        ["Update.State.Invalid"] = (
            "A new release was found but failed verification, so nothing from it was used.",
            "تم العثور على إصدار جديد لكنه لم يجتز التحقق، لذا لم يُستخدم منه شيء."),
        ["Update.State.Error"] = (
            "The release server answered with an error. Try again later.",
            "أجاب خادم الإصدارات بخطأ. حاول مرة أخرى لاحقًا."),
        ["Update.State.Downloading"] = ("Downloading version {0}...", "جارٍ تنزيل الإصدار {0}..."),
        ["Update.State.Progress"] = ("{0} of {1}", "{0} من {1}"),
        ["Update.State.Downloaded"] = (
            "Version {0} is downloaded and verified.",
            "تم تنزيل الإصدار {0} والتحقق منه."),
        ["Update.State.DownloadFailed"] = (
            "The download failed or did not match its signed description. It was deleted and nothing was installed.",
            "فشل التنزيل أو لم يطابق وصفه الموقّع. تم حذفه ولم يُثبَّت أي شيء."),
        ["Update.State.Cancelled"] = ("Cancelled. Nothing was installed.", "تم الإلغاء. لم يُثبَّت أي شيء."),
        ["Update.State.Confirm"] = (
            "SAV will close, install version {0} and start again. Steam, your games and Steam Cloud are not touched, and your accounts, groups, settings and backups are kept.",
            "سيُغلق SAV ويثبّت الإصدار {0} ثم يعمل من جديد. لن يتأثر Steam ولا ألعابك ولا Steam Cloud، وستبقى حساباتك ومجموعاتك وإعداداتك ونسخك الاحتياطية كما هي."),
        ["Update.State.BlockedSwitch"] = (
            "An account switch is running. Install after it finishes.",
            "يجري تبديل حساب الآن. ثبّت التحديث بعد انتهائه."),
        ["Update.State.BlockedStorage"] = (
            "SAV is working on your database. Install after it finishes.",
            "يعمل SAV على قاعدة بياناتك. ثبّت التحديث بعد انتهائه."),
        ["Update.State.Portable"] = (
            "This is a portable copy, so SAV does not install over it. The verified zip for version {0} is in SAV's updates folder: close SAV and extract it over this copy.",
            "هذه نسخة محمولة، لذا لا يثبّت SAV فوقها. ملف zip الذي تم التحقق منه للإصدار {0} موجود في مجلد التحديثات الخاص بـ SAV: أغلق SAV واستخرجه فوق هذه النسخة."),
        ["Update.State.HandingOff"] = ("Starting the installer. SAV is closing.", "جارٍ تشغيل المثبّت. يتم إغلاق SAV."),
        ["Update.State.HandoffFailed"] = (
            "The installer could not be started. Nothing was changed.",
            "تعذّر تشغيل المثبّت. لم يتغيّر شيء."),
        ["Update.Outcome.Succeeded"] = ("Updated to version {0}.", "تم التحديث إلى الإصدار {0}."),
        ["Update.Outcome.NotApplied"] = (
            "The update to version {0} was not installed. Version {1} is still in place.",
            "لم يُثبَّت التحديث إلى الإصدار {0}. لا يزال الإصدار {1} قائمًا."),
        ["Update.Outcome.Unknown"] = (
            "An update was started, but its result could not be confirmed. This is version {0}.",
            "بدأ تحديث، لكن تعذّر التأكد من نتيجته. هذا هو الإصدار {0}."),
        ["Update.Size"] = ("Download size: {0}", "حجم التنزيل: {0}"),
        ["Update.Megabytes"] = ("{0:0.0} MB", "{0:0.0} ميغابايت"),
        ["Update.Notes"] = ("What's new", "الجديد"),
        ["Update.HistoryLost"] = (
            "SAV's record of earlier releases was damaged and has been started again. Before installing, compare the version shown here with the project's release page.",
            "تلف سجل SAV للإصدارات السابقة وبدأ من جديد. قبل التثبيت، قارن الإصدار المعروض هنا بصفحة إصدارات المشروع."),
        ["Update.Code"] = ("Verification code: {0}", "رمز التحقق: {0}"),
        ["Update.Download"] = ("Download and install", "تنزيل وتثبيت"),
        ["Update.DownloadPortable"] = ("Download", "تنزيل"),
        ["Update.Install"] = ("Install now", "تثبيت الآن"),
        ["Update.ConfirmInstall"] = ("Close SAV and install", "إغلاق SAV والتثبيت"),
        ["Update.Later"] = ("Later", "لاحقًا"),
        ["Update.Cancel"] = ("Cancel", "إلغاء"),
        ["Update.Retry"] = ("Retry", "إعادة المحاولة"),
        ["Update.ReleasePage"] = ("Open the release page", "فتح صفحة الإصدار"),
        ["Update.ShowFile"] = ("Show the downloaded file", "إظهار الملف الذي تم تنزيله"),
        ["Update.Indicator"] = ("Update available", "يتوفر تحديث"),
    };

    public static AppLanguage Current { get; private set; } = AppLanguage.English;

    /// <summary>
    /// "3 accounts", in a form the current language actually uses.
    ///
    /// <para>English has two forms and Arabic has four — singular, dual, a
    /// few (3–10) and many (11 and up) — so formatting one string with a
    /// number is wrong in Arabic for most numbers. The 11-and-up form also
    /// takes the singular noun, which is why it is not the same as "few".</para>
    /// </summary>
    public static string AccountCount(int count)
    {
        if (count == 0) return Get("Groups.CountZero");
        if (count == 1) return Get("Groups.CountOne");
        if (count == 2) return Get("Groups.CountTwo");

        if (!IsRightToLeft) return string.Format(Culture, Get("Groups.CountFew"), count);

        // Arabic has six plural forms in CLDR and this reached four of them.
        // "Many" was used as the catch-all, which is right for 11 to 99 and
        // wrong above that: count % 100 is 0, 1 or 2 for 100, 101, 102, 200,
        // 1000 and so on, and those take the sixth form, not the accusative.
        var key = (count % 100) switch
        {
            >= 3 and <= 10 => "Groups.CountFew",
            >= 11 and <= 99 => "Groups.CountMany",
            _ => "Groups.CountOther",
        };
        return string.Format(Culture, Get(key), count);
    }

    public static event EventHandler? LanguageChanged;

    public static bool IsRightToLeft => Current == AppLanguage.Arabic;

    public static CultureInfo Culture => Current == AppLanguage.Arabic
        ? CultureInfo.GetCultureInfo("ar")
        : CultureInfo.GetCultureInfo("en");

    public static void SetLanguage(AppLanguage language)
    {
        if (Current == language) return;
        Current = language;
        LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    public static string Get(string key)
    {
        if (!Table.TryGetValue(key, out var pair)) return key;
        return Current == AppLanguage.Arabic ? pair.Ar : pair.En;
    }

    public static string Format(string key, params object[] args) =>
        string.Format(Culture, Get(key), args);

    /// <summary>Every key, so a test can assert both languages are complete.</summary>
    public static IReadOnlyCollection<string> Keys => Table.Keys;

    public static (string En, string Ar) Both(string key) => Table[key];
}
