; Every file SAV itself creates beside one of its databases, one name per line.
; ${BASE} is "accounts" or "demo". The uninstaller deletes exactly these, and
; only after the user chose "Delete my SAV data" and confirmed it.
;
; Exact names. DeleteDated takes the names SAV puts a date in, and only those: the
; date and time in digits, then nothing but SAV's own counter and SQLite's
; endings. UninstallDataListTests runs the store and the recovery
; code and fails when they leave a file that is not named here.
;
; "accounts.db" itself is not here: it goes first, before any backup.

!insertmacro DeleteOwned "${BASE}.db-wal"
!insertmacro DeleteOwned "${BASE}.db-shm"
!insertmacro DeleteOwned "${BASE}.db-journal"
!insertmacro DeleteOwned "${BASE}.db.owed"
!insertmacro DeleteDated "${BASE}.db.kept-" ""
!insertmacro DeleteDated "${BASE}.db.damaged-" ""
!insertmacro DeleteOwned "${BASE}.db.tmp"
!insertmacro DeleteOwned "${BASE}.db.new"

; The backup, the one before it, and the names a backup has while it is
; being written. A start that finds a complete one under a working name sets it
; aside as .kept-<date>.
!insertmacro DeleteOwned "${BASE}.db.bak"
!insertmacro DeleteOwned "${BASE}.db.bak-wal"
!insertmacro DeleteOwned "${BASE}.db.bak-shm"
!insertmacro DeleteOwned "${BASE}.db.bak-journal"
!insertmacro DeleteDated "${BASE}.db.bak.kept-" ""
!insertmacro DeleteOwned "${BASE}.db.bak.tmp"
!insertmacro DeleteOwned "${BASE}.db.bak.tmp-wal"
!insertmacro DeleteOwned "${BASE}.db.bak.tmp-shm"
!insertmacro DeleteOwned "${BASE}.db.bak.tmp-journal"
!insertmacro DeleteDated "${BASE}.db.bak.tmp.kept-" ""
!insertmacro DeleteOwned "${BASE}.db.bak.new"
!insertmacro DeleteOwned "${BASE}.db.bak.new-wal"
!insertmacro DeleteOwned "${BASE}.db.bak.new-shm"
!insertmacro DeleteOwned "${BASE}.db.bak.new-journal"
!insertmacro DeleteDated "${BASE}.db.bak.new.kept-" ""
!insertmacro DeleteOwned "${BASE}.db.bak.new.tmp"
!insertmacro DeleteOwned "${BASE}.db.bak.new.tmp-wal"
!insertmacro DeleteOwned "${BASE}.db.bak.new.tmp-shm"
!insertmacro DeleteOwned "${BASE}.db.bak.new.tmp-journal"
!insertmacro DeleteDated "${BASE}.db.bak.new.tmp.kept-" ""
!insertmacro DeleteOwned "${BASE}.db.bak.1"
!insertmacro DeleteOwned "${BASE}.db.bak.1-wal"
!insertmacro DeleteOwned "${BASE}.db.bak.1-shm"
!insertmacro DeleteOwned "${BASE}.db.bak.1-journal"
!insertmacro DeleteDated "${BASE}.db.bak.1.kept-" ""
!insertmacro DeleteOwned "${BASE}.db.bak.1.tmp"
!insertmacro DeleteOwned "${BASE}.db.bak.1.tmp-wal"
!insertmacro DeleteOwned "${BASE}.db.bak.1.tmp-shm"
!insertmacro DeleteOwned "${BASE}.db.bak.1.tmp-journal"
!insertmacro DeleteDated "${BASE}.db.bak.1.tmp.kept-" ""
; The note's name before 1.0.0.
!insertmacro DeleteOwned "${BASE}.db.bak.1.owed"

!insertmacro DeleteOwned "${BASE}.settings.json"
!insertmacro DeleteOwned "${BASE}.settings.json.tmp"
