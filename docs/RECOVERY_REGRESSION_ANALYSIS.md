# Why `SAV.Recovery` keeps regressing

> **Historical record, written during the 1.0.0 work.** Kept as it was written.
> The present tense below is that moment's, not today's.

Written after the fifth independent audit of this area was commissioned, because
four rounds have now produced the same shape of failure and patching each
instance has not stopped the next one.

This is not a list of defects. Those are in the commit messages and
`FINAL_SECURITY_AUDIT.md`. This asks why a *correct-looking* fix in this one
component keeps being wrong, and what to change so that it stops.

## The record

| Round | Found | What the fix did |
|---|---|---|
| 2 | 1 defect in the failed-restore report | **Did not close it.** The guard `copied && quarantined is not null` excluded `PrimaryMissingBackupPresent`, the commonest trigger |
| 3 | That, plus 13 more | One fix (a single `catch` returning `Continue: true`) **would have overturned a deliberate refusal to start**. Caught internally before commit |
| 4 | That pattern again, plus 5 | Two of round 3's fixes were **regressions strictly worse than the defect they replaced** |
| 5 | in progress | — |

Three rounds running, the fix has been defective. That is a property of the
component, not of any one change.

## A correction, written after the fifth audit

This document originally named four causes. A fifth independent audit tested
them against the code and **rejected one of them**: boolean returns conflating
outcomes is now largely fixed (`RestoreResult`, `Judgement`, `CouldNotAsk`) and
is not what is still going wrong. It confirmed causes 1, 3 and 4, and it found
a fifth that is stronger than any of them, now recorded as cause 0.

It also falsified this document's own proposed remedy for cause 1. The fix I
had queued was a gatekeeper that re-asserted the refresh-while-owed invariant
at a single exit — and the audit could construct no path that violates it, so
emptying that gatekeeper would have turned no test red. **A guard whose
revert-check stays green is a comment with semicolons.** The single exit was
kept and pointed at the invariant that actually broke instead.

### 0. The oracles share the implementation's vocabulary

The strongest cause, and the one that explains why the gate kept passing.

The grid's no-silent-stops assertion asked whether `prompt.Said` contained
`"CannotProtect"`. But `Said` recorded what SAV *attempted to say*, not what
reached the user — the identical assumption the shipping caller stated in a
comment ("every other refusal has already been explained by a dialog from the
recovery prompt"). Both were wrong in the same way, so **the gate ratified the
bug instead of catching it**.

The same shape twice more: `FALSE-UNCHANGED` and `NAMED-MISSING` compare a
result against fields derived from that result's own list, so they ask the
object to contradict itself; and an earlier test asserted `Continue` but not
`BackupIsSafeToRefresh`, watching the violation and reporting success.

The grid's power has always come from the one assertion phrased in nobody's
vocabulary but the user's: `LOST <alias>`, computed from the row's inputs and
the bytes on disk. Every assertion phrased in terms of what the policy *said*
has found nothing.

**Change made:** the grid fake now records only what it DELIVERED, and a sixth
pass makes every message fail. With the fix reverted that pass reports 126
`SILENT-STOP` failures; with it in place, zero. The defect class is visible to
the gate for the first time.

## The four structural causes

### 1. Invariants enforced by convention at many exits, not by construction at one

`StartupRecoveryPolicy` constructs a `RecoveryDecision` at **16 sites**, four of
which carry `BackupIsSafeToRefresh: true`. `Decide`'s own comment states an
invariant in prose:

> One invariant, enforced in one place: the refresh is never allowed while a
> protection is owed.

It was not enforced in one place. It was enforced by *routing* refresh-true
decisions through `Settle`, and then `Settle` itself returned a decision with
the refresh still allowed when `OwedProtection.Clear` failed. The invariant was
a sentence, and the code had sixteen chances to break it.

Audit 4 found exactly that, and the grid asserts the same property in its
`REFRESH-WHILE-OWED` fault — which can never fire, because no grid row starts
with a note. So the property was claimed in a comment, asserted by a gate that
could not reach it, and false in production.

**The same shape produced the `CouldNotAsk` coupling.** Nothing stops a caller
constructing `(Continue: true, CouldNotAsk: true)`, which is incoherent: SAV
cannot both have failed to ask and have permission to carry on.

> **Change, as actually shipped:** every decision leaves this class through ONE
> exit, `Delivered`. It does **not** re-assert the refresh-while-owed invariant,
> which is what this block said before the fix was written. A fifth audit could
> construct no path that violates that invariant, so a gatekeeper re-asserting
> it would have been unable to go red — and a guard whose revert-check stays
> green is a comment with semicolons. The single exit was pointed at the
> invariant that *had* broken instead: it attaches what SAV tried to say and
> could not, so a refusal nobody heard is a fact the caller can act on rather
> than an assumption. `A_refusal_nobody_heard_is_reported_as_unexplained` fails
> if the attachment is dropped, and the grid's `SaysFailOnce` pass reports 126
> failures.
>
> Still true of the original diagnosis, and still unfixed: nothing stops
> `(Continue: true, CouldNotAsk: true)` being constructed. It is incoherent and
> no path produces it.

### 2. Booleans that conflate outcomes the caller must distinguish

`SAV.Recovery` has **12 bool-returning predicates**. The defects cluster on the
ones where `false` means two different things:

- `AccountStore.IsIntactDatabase` answers `false` both for *malformed* and for
  *could not open it* — which is why `Judge` had to be given a readability check
  and a held handle.
- `PutBack` returned one bool for "the undo was complete", which could not
  express "the primary went back but its write-ahead log did not". That cost a
  dialog naming a file that was not on disk, and a stranded `-wal` named by
  nothing.
- `Asked` (audit 4) returned `false` for "the user declined" **and** for "the
  dialog failed". Those two have opposite correct responses, and collapsing them
  manufactured an empty database over the user's missing one.
- `OwedProtection.Clear` returns a bool the caller ignored. C# will not warn.

Every one of these was fixed by *splitting the outcome*: `Judgement`
(Intact/Corrupt/Unknown), `FilesLeftBehind`, `PromptUnavailableException`,
`Discharge`. The pattern is identifiable in advance.

> **Change:** in this component, a predicate whose `false` has more than one
> cause returns a named outcome, not a bool. Reviewing a new bool here means
> asking what its `false` conflates.

### 3. Comments that assert reasoning instead of testing it

Every defective fix shipped with a confident comment explaining why it was
right. The comments are the clearest marker of the defect:

- *"A note that will not delete costs one redundant pass next start, by which
  point the file it names is gone"* — both halves false; the refresh recreated
  the file, so it repeated forever.
- *"A question that cannot be asked answers NO, and that is the conservative
  direction in both cases"* — it was conservative in neither.
- *"The delete above uses the same reasoning"* — it did not.
- *"`copied` is deliberately NOT a term here"* — it still was, one line up.

In each case the comment stated a reachability or equivalence claim that no test
checked. The project already treats a false comment as a defect; the stronger
rule is that a comment making a *behavioural* claim is a test that has not been
written yet.

> **Change:** a comment asserting that some state is unreachable, or that two
> paths are equivalent, is only allowed with a test or a measured count next to
> it. `CLAUDE.md`'s traps table now carries this; it needs mechanical backing
> (see 4).

### 4. Reachability argued ad hoc, so "unreachable" claims keep being wrong

Three separate claims of the form *"no path/row/case reaches X"* have been
written and have been wrong, the third while correcting the second. A fourth
followed in the commit that added the traps-table row forbidding exactly this:

1. "The backstop alone stops both VDF routes" — reproduced red, 20 cases.
2. "The two new grid faults are unreached because no row reaches a failed
   restore" — 16 of 40 restore outcomes in one pass are failed restores.
3. Each was asserted in prose after reading the code, never by counting.

The grid is the only thing in this project that knows what is actually reached,
and it was not asked. It already has the mechanism — hollow-pass floors exist
precisely so a pass cannot quietly stop reaching the state it exists for.

> **Change, partly shipped.** What was done: the grid's fake now records only
> what it DELIVERED, and a sixth pass makes every message fail, so the
> silent-refusal class is measured rather than assumed. What was NOT done: no
> counter yet exists for the states `CLAUDE.md` names as unreached — rows
> reaching `PutBack`, `RecoveryState.Locked`, `Unsafe`, a `.bak.tmp` state, or
> a failed `OwedProtection.Record`. Those claims are still prose, and this
> section is the reason to distrust prose. Outstanding.

## What this does not blame

Not the test discipline: the suite caught one of my own regressions before an
audit could (`Restore_puts_the_companions_back_when_the_backup_is_also_bad`),
and every new guard in the last three commits was confirmed red with its own fix
reverted. Not the grid either — every real defect in this area was found by a
grid row or an audit probe, and none by a hand-written test written at the same
time as the code it covers.

The failure is narrower and more specific: **this component expresses its safety
properties as prose and its outcomes as booleans, so neither the compiler nor
the gate can tell when a change breaks one.** Both are fixable by construction,
and that is worth more than the next patch.
