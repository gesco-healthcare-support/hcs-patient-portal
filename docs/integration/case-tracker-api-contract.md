# Appointment Portal -> Case Tracker: FINAL API contract

Definitive, buildable contract for the portal -> Case Tracker document integration.

STATUS 2026-07-28: Case Tracker's receiving endpoints (intake, document-update, health) are BUILT +
verified locally to this contract but NOT yet deployed to `192.168.101.35` - their team is holding
deploys so in-progress staff testing is not interrupted (the server itself is up and reachable). So
LIVE TESTING IS HELD until they deploy. The portal OUTBOUND side is now BUILT and merged for
everything except the reconcile GET (§F) and failure visibility (§I2) - see section J for the current
built/remaining split. It ships DISABLED behind the `CaseTrackerPushEnabled` setting.

STATUS NOTE 2026-09-24: the status lines above, in section J and in Coordination predate the September
thread and have NOT been re-checked since. The Case Tracker side reports its endpoints deployed
(2026-09-24). What changed in September is in the REVISION 2026-09-24 block below.

Decisions folded in (2026-07-23, all FINAL):

- Intake waits for the packet set to settle, then pushes ONCE with packets + accepted docs (§H).
  REVISED 2026-07-30; it previously pushed immediately with an empty `documents` array.
- Retention + soft-delete guarantee, scoped to appointment documents + packets (§C).
- Appointment-lifecycle re-push on cancel / reschedule / rejection+info-requested, NOT field edits (§E2).
  (SUPERSEDED 2026-07-28 -- field edits ARE pushed; see the revision block below.)
- Reconcile GET returns the FULL appointment payload + documents, authenticated by a portal-issued
  static integration token (§F). (Its original purpose -- carrying field edits by pull -- was
  SUPERSEDED 2026-07-28; it is now a backstop.)
- Re-eval linking: persisted `EvaluationKind` + `previousAppointmentId` + `previousConfirmationNumber`.
  We do NOT send a patient identifier at all - see the note under §A.
- Ordering via `updatedAt` (§G); TLS required (§A, §I).

REVISION 2026-07-28 (supersedes where it conflicts with the text below):

- **Part 1 is MERGED** (PR #393 -> main `6208a0cd`): the outbound push, outbox, intake trigger and
  manual push all exist. Still DISABLED by default; never tested live.
- **Parts 2 + 3 are MERGED** (PR #395 -> main `8a1568eb`): the document-update feed (accept /
  reject / delete / packet batch), the blob-retention change, the stalled-packet release, and the
  re-push-on-any-change trigger. Everything below marked "SUPERSEDED 2026-07-28" is now the BUILT
  behaviour, not a plan. Still disabled by default; still never tested live.
- **The portal now pushes on ANY change to an approved appointment**, not just cancel/reschedule.
  Field edits (patient / attorney / injury) are PUSHED, reversing the earlier
  "field edits are pull-only" decision. Consequence: Case Tracker does NOT need a periodic sweep
  for freshness; the reconcile GET is a BACKSTOP for a dead-lettered push, not the delivery path.
  (Still true of reconcile. From each office's cutover the delivery path is the changes feed, which
  the Case Tracker polls -- see section L.)
- **Uploaded documents publish only when staff ACCEPT them.** Upload no longer triggers a push, so
  Case Tracker never receives `Pending` or `Uploaded` rows -- only staff-vetted documents.
- **Reject-after-Accept is sent as `{ id, deleted: true }`**, not as a status change.
- **Packets publish as one batch once all three kinds are `Generated`** (with a timeout path if one
  kind stays `Failed`), rather than one message per packet.
- **Retention narrowed**: only the IT-Admin DELETE path retains its blob. A re-upload deletes the
  superseded blob and publishes the new `objectKey` (there is always a replacement, so nothing we
  published can be left pointing at nothing).
- Delivery: ~~FAIL-FAST retry (few attempts, then dead-letter)~~ + email alert + an admin dead-letter
  screen with retry, plus a manual "Push to Case Tracker" action (§I, §I2).
  **SUPERSEDED 2026-09-24 -- the retry is now a 24-hour window; see section I.**

REVISION 2026-07-28 (Part 6 -- claim and party data):

- **`data.injuries[]` added**, carrying date of injury, claim number, WCAB ADJ, cumulative flag, body
  parts and WCAB office per injury, PLUS normalised claim/ADJ variants for grouping. Added because the
  receiver's staff had only name and date of birth to choose between a patient's claims and were filing
  records against the wrong one.
- **`data.patient.samePersonGroupKey` added** -- an office-salted hash, equality-only, never a patient
  identifier. See the note under `data.patient`.
- **`data.applicantAttorney` / `data.defenseAttorney` added** with the full address block.
- **`data.primaryInsurances[]` / `data.claimExaminers[]` added as TOP-LEVEL arrays.** They are
  appointment-level and carry NO link to a specific injury -- see their section.
- Every one of these appears in the reconcile GET (§F) too, since both share one payload builder.

REVISION 2026-07-29 (reconcile hostname + rate limit -- BOTH CHANGE WHAT THE RECEIVER BUILDS):

- **The reconcile GET host is `admin.api.<base>`, not `api.<base>`.** Full URL below in §F. The
  obvious guess does not work: the portal's reverse proxy routes `api.<base>` to the Angular
  container, because that host matches the catch-all `*.<base>` block and NOT `*.api.<base>` (an
  nginx wildcard label cannot be empty). The `admin` label is the reserved slug that puts the
  request in the portal's shared host context, which is what this endpoint needs since it carries
  the office id in the path instead.
- **The reconcile GET is now rate limited: 300 requests per hour per source IP**, reversing the
  "no rate limit" statements in §F below. On 429 the response carries `Retry-After` in seconds.
  Reason: the endpoint is anonymous with a shared token as its only barrier, and since the Part 6
  payload landed it returns claim numbers, injury dates, body parts, employer (since 2026-11-23)/insurer details and
  attorney contacts. 300/hour was chosen to leave a post-outage catch-up sweep plenty of room --
  if a planned sweep needs more, say so and it is a one-line change.
- Portal-side only, no contract impact: the API now honours `X-Forwarded-For`, so per-IP limits
  partition on the real caller rather than on the portal's own proxy.

REVISION 2026-08-06 (RESCHEDULE BECOMES TWO CASES -- the biggest semantic change in this document):

- **A finalized reschedule no longer moves one appointment.** The original CLOSES to
  `RescheduledNoBill` / `RescheduledLate` with its billing status, and a REPLACEMENT is pushed under
  a NEW `appointmentId`. One claim, two cases. This REVERSES the §E2 statement that the portal
  "never creates a second one" and the RESCHEDULE TRAP note that a reschedule is signalled by a
  changed date rather than a status change -- both are now false and are struck through in place.
- **No receiver code change is required.** The case key is `appointmentId` and you upsert on it
  (§G), so a new id opens a second case by itself. Everything below is additive and ignorable.
- **Four new link fields** (§A): `rescheduledFromAppointmentId` + `rescheduledFromConfirmationNumber`
  on the replacement, `supersededByAppointmentId` + `supersededReason` on the appointment it
  replaced. Deliberately SEPARATE from the re-eval `previous*` pair -- a re-evaluated appointment
  happened and is followed up; a rescheduled one did not happen and is replaced.
- **`RescheduledNoBill` / `RescheduledLate` moved out of "NEVER sent"** and into the received-status
  table. They now arrive on every reschedule and carry the billing signal for the old date.
- **One object can appear under two document ids** (§C): the replacement's document rows are copies
  sharing the original's `objectKey`.

REVISION 2026-09-24 (the September thread, the retry change #917 and the changes feed #927 -- READ THIS
FIRST if you built against an earlier version):

- **Delivery becomes a feed the Case Tracker pulls, office by office, at cutover** (#927, new section L). Once
  the portal is internet-facing it cannot reach the Case Tracker on the office network, so the Case
  Tracker polls `GET .../offices/{tenantId}/feed` once a minute instead of receiving pushes. The push
  (sections A-H) stays the delivery path for every office until that office is cut over, and again if it is
  returned to push. Decision 4 is REVERSED accordingly (Coordination).
- **Retry is no longer fail-fast** (#917, section I). A failing push retries for 24 hours from its first
  failure, on waits of 5, 10 and 20 minutes and then every 30, with a drain every 5 minutes. Staff get an
  early-warning email after the second failure, a batched email when a push finally dead-letters, and a
  per-office bulk retry (section I2). A `403` from you is now retried like a `5xx`.
- **Your proxy answers `5xx`, not `4xx`, while your backend boots** (8-15 seconds per deploy), as your
  side offered (section I).
- **Refusals the portal returns** (new section I3): an allowlist or edge refusal must be `403`, never `401`,
  preferably not `429`, and must answer rather than drop. The feed uses `403` and `409` only. Reconcile
  and attendance answer a bad token with `403` (the Gesco envelope, `errors[0].code` `forbidden`) since
  #1068; their shared limit still answers `429`, which is unchanged.
- **Pausing an office** (new section I4): under 96 hours without notice; longer needs telling your side first.
- **The volume guard binds the push only** (section H). Under the feed your consumer sets the pace; whether the
  portal should also cap the feed is issue #1069, not decided.
- **Reconcile on case-open** is being switched on as the backstop on your side (section F). It shares the
  300/hour allowance with attendance; the feed has its own.

Grounding: every field value maps to real portal source (branch `main` @ `100a617c`), cited inline;
MinIO facts verified live. The JSON key NAMES/envelope were locked here first and the portal emitter
was then built to match; as of `8a1568eb` the emitter exists and this document describes what it
actually sends.

Serialization conventions:

- GUIDs: canonical dashed strings ("D" format).
- Timestamps: ISO-8601 UTC with `Z` (e.g. `2026-07-22T18:30:00Z`).
- Enums: serialized as their NAME string. Case Tracker stores enum-like fields verbatim (any casing).
- Nullability: "No" = always present; "Yes" = may be null or omitted. Unknown fields are ignored by
  Case Tracker (extra fields will not 400).

---

## A. Intake payload

`POST {base}/api/intake/appointments`, header `Content-Type: application/json` (REQUIRED; missing or
incompatible -> 415), body `{ "data": { ... }, "meta": { ... }, "errors": [] }`. Case Tracker reads
`data`. Only `appointmentId` is hard-required; every other field is optional on their side.

TLS REQUIRED: the payload is ePHI, so the endpoint MUST be HTTPS (or mTLS) before real data flows.
The `http://192.168.101.35:7272/evaluators-api-service` base seen today is the frozen pre-integration
build; the deployed integration base must be `https://...` (`:7272` = API, `:80` = frontend).

### `data` (top level)

| Key                                 | Type   | Format                                                                                      | Nullable                                                  | Source                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                |
| ----------------------------------- | ------ | ------------------------------------------------------------------------------------------- | --------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `appointmentId`                     | string | GUID                                                                                        | No                                                        | `Appointment.Id` (`Domain/Appointments/Appointment.cs:21`)                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                            |
| `confirmationNumber`                | string | `A`+5 digits, e.g. `A00065`                                                                 | No (per-office, mutable - NOT a key)                      | `Appointment.RequestConfirmationNumber` (`Appointment.cs:33`); format `AppointmentBookingValidators.cs:29`                                                                                                                                                                                                                                                                                                                                                                                                                                                            |
| `status`                            | string | enum name; at intake `"Approved"` (later re-pushes may carry cancel/reschedule states, §E2) | No                                                        | `Appointment.AppointmentStatus` (`Appointment.cs:42`); `AppointmentStatusType` (`Domain.Shared/Enums/AppointmentStatusType.cs`)                                                                                                                                                                                                                                                                                                                                                                                                                                       |
| `billingStatus`                     | string | `"NO_BILL"`, `"LATE"` or `"NONE"`                                                           | No (ALWAYS present)                                       | ADDED 2026-07-31. Derived from `Appointment.AppointmentStatus` by `BillingStatusWire.ToWire` (`Domain/Integration/CaseTracker/Payload/BillingStatusWire.cs`): `Cancelled/RescheduledNoBill` -> `NO_BILL`, `Cancelled/RescheduledLate` -> `LATE`, everything else -> `NONE`. Explicit rather than implicit so you never string-match `status` to decide whether to bill; an enum rename cannot change the wire value. `status` remains authoritative for LIFECYCLE - this answers only "bill or not".                                                                  |
| `cancellationReason`                | string | free text                                                                                   | Yes (present only when cancelled)                         | ADDED 2026-07-31. `Appointment.CancellationReason` (`Appointment.cs:165`), copied from the change request when a supervisor approves a cancellation, or set to a fixed sentence by the joint-declaration auto-cancel job (which has no change request). **USER-AUTHORED FREE TEXT, unbounded length, not validated beyond being non-empty at submit** - treat as untrusted display data, escape it before rendering, and do not log it. `null` (not `""`) when no reason was recorded, so absence is distinguishable from a blank reason.                             |
| `approvedAtUtc`                     | string | ISO-8601 UTC `Z`                                                                            | No at intake                                              | `Appointment.AppointmentApproveDate` (`Appointment.cs:40`); `= DateTime.UtcNow` (`AppointmentManager.cs:344`)                                                                                                                                                                                                                                                                                                                                                                                                                                                         |
| `submittedAtUtc`                    | string | ISO-8601 UTC `Z`                                                                            | No                                                        | `Appointment.CreationTime` (ABP `FullAuditedAggregateRoot`, UTC)                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                      |
| `updatedAt`                         | string | ISO-8601 UTC `Z`                                                                            | No                                                        | appointment `LastModificationTime ?? CreationTime`. Monotonic per appointment; Case Tracker's skip-if-older guard (they are last-write-wins, no version column).                                                                                                                                                                                                                                                                                                                                                                                                      |
| `evaluationKind`                    | string | `"EVAL"` or `"RE_EVAL"`                                                                     | No                                                        | NEW persisted column `Appointment.EvaluationKind` (DECIDED 2026-07-23), set at booking from the lifecycle flow (`AppointmentLifecycleFlow.Reval` -> `RE_EVAL`, else `EVAL`; `AppointmentsAppService.cs:686`). Persisted rather than derived from `OriginalAppointmentId` because that field is still documented as a reschedule-chain link, so a future change could silently mislabel; the dual-context EF migration is happening anyway for the outbox table, so this rides along. Backfill: all existing rows = `EVAL` (verified: 0 re-evals exist in production). |
| `previousAppointmentId`             | string | GUID                                                                                        | Yes (present only on re-eval)                             | `Appointment.OriginalAppointmentId`, set to the source appointment on a reval (`AppointmentsAppService.cs:882-884`). THE machine link from a re-eval to its original; null for first evaluations.                                                                                                                                                                                                                                                                                                                                                                     |
| `previousConfirmationNumber`        | string | `A`+5 digits                                                                                | Yes (present only on re-eval)                             | The SOURCE appointment's `RequestConfirmationNumber`. Human-readable aid for Case Tracker staff only - NOT a key (a re-eval gets its OWN fresh confirmation number, and the value is per-office sequential so it repeats across offices). Match on `previousAppointmentId`.                                                                                                                                                                                                                                                                                           |
| `rescheduledFromAppointmentId`      | string | GUID                                                                                        | Yes (present on a reschedule REPLACEMENT or a RE-BOOK)   | ADDED 2026-08-06, WIDENED 2026-08-17. `Appointment.RescheduledFromAppointmentId` (`Appointment.cs`), set when a reschedule is finalized. THE machine link from a replacement back to the appointment it replaced. **A SEPARATE FIELD FROM `previousAppointmentId` ON PURPOSE**: that one means RE-EVALUATION, and the two relationships differ -- a re-evaluated appointment HAPPENED and is followed up, a rescheduled one did NOT happen and is replaced. Conflating them is what `evaluationKind` was introduced to prevent. WIDENED 2026-08-17: the RE-BOOK flow (a new booking made from an appointment that was cancelled, no-showed or not-seen) also links back on this field, and deliberately so -- like a reschedule and unlike a re-evaluation, its source did NOT happen and IS being replaced. A re-book carries `evaluationKind: EVAL`, because it is a first evaluation that finally takes place. Nothing changes on your side: this is the field your patient matching already keys on.                                                           |
| `rescheduledFromConfirmationNumber` | string | `A`+5 digits                                                                                | Yes (present only on a reschedule REPLACEMENT)            | ADDED 2026-08-06. The REPLACED appointment's `RequestConfirmationNumber`. Display aid only, exactly like `previousConfirmationNumber` - a replacement gets its own fresh number and the value is per-office sequential. Match on `rescheduledFromAppointmentId`.                                                                                                                                                                                                                                                                                                      |
| `supersededByAppointmentId`         | string | GUID                                                                                        | Yes (present only on an appointment that WAS replaced)    | ADDED 2026-08-06. The forward half of the pair: the appointment that replaced this one. Resolved by looking up the appointment whose `rescheduledFromAppointmentId` is this one. Sent so a closed case is not a dead end - without it the old case says it was rescheduled but not to where.                                                                                                                                                                                                                                                                          |
| `supersededReason`                  | string | `"RESCHEDULED"`                                                                             | Yes (present exactly when `supersededByAppointmentId` is) | ADDED 2026-08-06. WHY the case was superseded, derived from the terminal status by `SupersededReasonWire` (`Domain/Integration/CaseTracker/Payload/SupersededReasonWire.cs`). Explicit rather than inferred, because the id alone cannot say what kind of successor it is, and inferring it would require the successor's own message to have already arrived. EXTENDED 2026-08-17 by the re-book flow, which is the "future no-show replacement flow" this note anticipated. Values are now `RESCHEDULED` (the appointment was rescheduled), `NO_SHOW` (the patient did not arrive), `NOT_SEEN` (the patient arrived but was not evaluated) and `CANCELLED` (the appointment was cancelled), in each case followed by a NEW booking made from it. Both cancellation outcomes collapse to `CANCELLED` exactly as both reschedule outcomes collapse to `RESCHEDULED`: this field explains WHY a case closed, not what it cost -- the billing split travels on `billingStatus`. Still an open value set; store it verbatim.                                                          |
| `changeRequestedBySide`             | string | `"SIDE_A"` / `"SIDE_B"`                                                                     | Yes                                                       | ADDED 2026-08-08. Which side asked for the most recent change. Side A = patient + applicant attorney; Side B = defense attorney + claim examiner. NULL means STAFF initiated the change, so no party requested it -- do not read null as "unknown".                                                                                                                                                                                                                                                                                                                   |
| `changeRequestType`                 | string | `"CANCEL"` / `"RESCHEDULE"`                                                                 | Yes                                                       | ADDED 2026-08-08. What was asked for. Null only when the appointment has never had a change request.                                                                                                                                                                                                                                                                                                                                                                                                                                                                  |
| `changeRequestedAtUtc`              | string | ISO-8601 UTC                                                                                | Yes                                                       | ADDED 2026-08-08. When the change was REQUESTED.                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                      |
| `changeFinalizedAtUtc`              | string | ISO-8601 UTC                                                                                | Yes                                                       | ADDED 2026-08-08. When staff DECIDED it (accepted or rejected). Null while the request is still pending -- a real state, not missing data. Sourced from a dedicated decision column, never from last-modified, so a later edit to the row cannot silently relabel when the decision was made.                                                                                                                                                                                                                                                                         |

STATUS VALUES CASE TRACKER CAN RECEIVE (verified 2026-07-27 against the state machine
`AppointmentManager.BuildMachine:380-419` and the change-request approval paths). A case only exists
from `Approved` onward, so this is the reachable set from there:

| `status` string         | When                                                   | Notes                                                                                                           |
| ----------------------- | ------------------------------------------------------ | --------------------------------------------------------------------------------------------------------------- |
| `Approved`              | intake, AND on the REPLACEMENT created by a reschedule | on a replacement it is a NEW `appointmentId`, i.e. a second case -- see §E2                                     |
| `RescheduleRequested`   | a reschedule was requested, awaiting staff decision    | date/time still the OLD slot                                                                                    |
| `RescheduledNoBill`     | reschedule finalized, old date not billable (terminal) | CHANGED 2026-08-06. Carries `supersededByAppointmentId` -- close the case, do not bill                          |
| `RescheduledLate`       | reschedule finalized, old date billable (terminal)     | CHANGED 2026-08-06. Same, but `billingStatus` = `LATE`                                                          |
| `CancellationRequested` | a cancellation was requested, awaiting staff decision  | not yet cancelled                                                                                               |
| `CancelledNoBill`       | cancellation approved (terminal)                       | also set with NO staff action by `JointDeclarationAutoCancelJob:159` (AME joint-declaration cutoff auto-cancel) |
| `CancelledLate`         | cancellation approved, late/billable (terminal)        |                                                                                                                 |

**EVERY PUSH IS A FULL SNAPSHOT (stated explicitly 2026-08-08).** Each message carries the appointment's
COMPLETE current state -- every field in this section, every party, every document -- not a delta of what
changed. Two consequences for your receiver: you may overwrite your copy wholesale rather than merging
field by field, and a field's ABSENCE means it is genuinely absent now, not that it was omitted because it
did not change. This was always how the payload was built; it had simply never been written down, so
nobody could rely on it.

NEVER sent (do not build logic for these):

- `Rejected`, `InfoRequested` - reachable ONLY from `Pending` (i.e. BEFORE approval;
  `BuildMachine:386-396`). Since the portal pushes only at/after approval, an already-approved
  appointment can never become Rejected or InfoRequested. (This CORRECTS an earlier statement that
  rejection / info-requested would re-push.)
- `Pending` - pre-approval only.
- ~~`NoShow`, `CheckedIn`, `CheckedOut`, `Billed` - present in the state machine but have NO API
  surface today (verified: no app-service exposes those triggers), so unreachable.~~
  **CHANGED 2026-08-07 for `NoShow`; `NotSeen` (= 15) is new.** Both are now reachable, but the
  REASON they are never SENT has changed: it is no longer "no API surface", it is that the portal
  deliberately SUPPRESSES them. You author both (section K), so echoing them back would carry
  nothing you did not already tell us. `CheckedIn` / `CheckedOut` / `Billed` remain unreachable
  exactly as originally stated.

  Accepted consequence, stated here so it is not discovered in production: once an appointment is
  `NoShow` or `NotSeen`, **no further update about it reaches you at all** -- not a demographic
  correction, not a document, not a packet. Its case is closed on both sides.

- ~~`RescheduledNoBill`, `RescheduledLate` - NOT set on the appointment by the current in-place
  reschedule; that outcome is recorded on the change-request row.~~ **MOVED INTO THE RECEIVED TABLE
  ABOVE, 2026-08-06.** They are now the normal terminal statuses of a rescheduled appointment and
  arrive on EVERY reschedule. Any logic built on their being unreachable is now wrong.

Recommendation for Case Tracker: store the status string verbatim and treat only `CancelledNoBill` /
`CancelledLate` as terminal-cancelled; treat `*Requested` as "change pending, still active".

BILLING INTENT IS NOW EXPLICIT (ADDED 2026-07-31). Branch on the new `billingStatus` field rather
than parsing the status string: `NO_BILL` / `LATE` / `NONE`. Both fields ship together and agree by
construction (one is derived from the other), so nothing about the existing status handling has to
change. Both additions are ADDITIVE and OPTIONAL on your side -- a receiver that ignores
`billingStatus` and `cancellationReason` stays exactly as correct as it is today, so this needs no
coordinated release. `billingStatus` is always present (`NONE` when there is nothing to bill), so it
never requires a null check; `cancellationReason` is present only for a cancelled appointment.

NO PATIENT IDENTIFIER IS SENT (DECIDED 2026-07-23). The portal is database-per-office, so the same
human booking at two offices produces two unrelated `Patient` rows with different GUIDs - the portal
has no cross-office patient identity. CalMed additionally mints a NEW patient ID per claim, so the
portal's internal id matches neither CalMed's nor Case Tracker's grain and could be mistaken for an
authoritative key. Patient identity and patient-folder routing are owned entirely by CalMed +
Case Tracker (their staff enter the Cal-Med ID). The portal guarantees exactly one linking fact:
within an office, which re-eval belongs to which original appointment (`previousAppointmentId`).
Consequence for Case Tracker: nothing the portal sends can unify a patient ACROSS offices or claims -
only the Cal-Med ID they enter can do that.

### `data.tenant`

| Key          | Type           | Nullable                  | Source                                                                                                              |
| ------------ | -------------- | ------------------------- | ------------------------------------------------------------------------------------------------------------------- |
| `tenantId`   | string (GUID)  | No                        | `Appointment.TenantId` (`Appointment.cs:23`)                                                                        |
| `facilityId` | string, max 50 | Can be `""` (legacy rows) | `Location.FacilityId` (`Domain/Locations/Location.cs:38-39`) via `Appointment.LocationId`; the clinic's external id |
| `officeName` | string         | Effectively no            | SaaS `Tenant.Name` (Volo.Saas via `ITenantStore`; `DoctorProfileDataSeedContributor.cs:68`)                         |

### `data.location` (the clinic for this appointment)

| Key       | Type   | Format  | Nullable | Source                                |
| --------- | ------ | ------- | -------- | ------------------------------------- |
| `name`    | string | max 50  | No       | `Location.Name` (`Location.cs:23`)    |
| `address` | string | max 100 | Yes      | `Location.Address` (`Location.cs:26`) |
| `city`    | string | max 50  | Yes      | `Location.City` (`Location.cs:29`)    |
| `zipCode` | string | max 15  | Yes      | `Location.ZipCode` (`Location.cs:32`) |

### `data.office` (the office's own letterhead) (ADDED 2026-11-15)

The office's letterhead facts, so you can print the same address on your letters. Each value is
the EFFECTIVE one the patient packet prints (`OfficeLetterheadResolver.ResolveAsync()` in
`Domain/Branding/`), so the packet and your letters cannot disagree. A blank value is `null`, never
`""`. Intake bodies only: a document update never carries `office`.

| Key                     | Type   | Nullable       | Source                                                                                                                                        |
| ----------------------- | ------ | -------------- | --------------------------------------------------------------------------------------------------------------------------------------------- |
| `practiceName`          | string | Effectively no | Letterhead practice name; when unset, the office display name, then "Dr. {First} {Last}" from its doctor (`OfficeLetterhead.Compose`)         |
| `recordsReleaseAddress` | string | Yes            | Letterhead records-release address. Several rows, separated by `"\n"` (never `"\r\n"`); print each row on its own line                        |
| `phone`                 | string | Yes            | Letterhead phone, as the office entered it (not reformatted)                                                                                  |
| `fax`                   | string | Yes            | Letterhead fax, as the office entered it (not reformatted)                                                                                    |

**A letterhead edit by itself re-sends nothing.** Each intake body carries the letterhead as it was
when that body was built. The appointment's NEXT intake (any change that pushes it) carries the new
values. The reconcile GET (section F) builds live, so it always shows the current letterhead. The
intake idempotency key is the `data` content (section G), so after an edit an otherwise unchanged
intake for an appointment goes out once as a fresh push rather than collapsing onto the old one.

### `data.appointmentType` + `panelNumber`

| Key                    | Type               | Nullable | Source                                                                                                 |
| ---------------------- | ------------------ | -------- | ------------------------------------------------------------------------------------------------------ |
| `appointmentType.id`   | string (GUID)      | No       | `Appointment.AppointmentTypeId` (`Appointment.cs:48`)                                                  |
| `appointmentType.name` | string (free text) | No       | `AppointmentType.Name` (`AppointmentType.cs:21`); seeded AME/IME/PQME, admin-editable - branch on `id` |
| `panelNumber`          | string, max 50     | Yes      | `Appointment.PanelNumber` (`Appointment.cs:26`)                                                        |

### Schedule

| Key                    | Type   | Format                      | Nullable | Source                                                                                                 |
| ---------------------- | ------ | --------------------------- | -------- | ------------------------------------------------------------------------------------------------------ |
| `appointmentDateLocal` | string | `yyyy-MM-dd`                | No       | `DoctorAvailability.AvailableDate` (`DoctorAvailability.cs:18`) via `Appointment.DoctorAvailabilityId` |
| `appointmentTimeLocal` | string | `HH:mm` (24h)               | No       | `DoctorAvailability.FromTime` (`DoctorAvailability.cs:20`, `TimeOnly`)                                 |
| `timeZone`             | string | IANA, `America/Los_Angeles` | No       | CONSTANT the emitter sets - no stored offset.                                                          |
| `durationMinutes`      | int    | minutes                     | No       | DERIVED = `ToTime - FromTime` (`DoctorAvailability.cs:20-22`). No stored duration.                     |

### `data.patient`

**BOOKED-TIME, not current (2026-08-14).** Every field in this section reflects the patient AS THEY
WERE when the appointment was booked. Editing the patient record afterwards does NOT change what an
already-pushed appointment reports, and does not generate a push.

Before this change these fields were read live, so a single correction to a patient silently
rewrote what every one of their PRIOR appointments reported -- a past appointment would start
claiming an address that was not the one it was served at. Appointments are a legal trail, so they
now carry their own copy.

Two consequences worth planning around:

- A demographic correction reaches you only on appointments booked AFTER it, or on an existing
  appointment that our staff subsequently edit (editing the appointment refreshes its copy). It is
  therefore normal and correct for two appointments for the same person to carry different
  addresses.
- Appointments booked before 2026-08-14 were deliberately NOT backfilled -- we cannot know what a
  patient's details were at the time, and stamping today's values onto a legal record would assert
  a history we cannot support. Those keep reading live, so they behave as they always have.

`samePersonGroupKey` is deliberately NOT frozen: it must keep identifying the same person across
claims, so it is still computed from the current patient identity.

| Key                  | Type   | Nullable                 | Source                                                                                         |
| -------------------- | ------ | ------------------------ | ---------------------------------------------------------------------------------------------- |
| `firstName`          | string | No                       | `Patient.FirstName` (`Patient.cs:29`)                                                          |
| `middleName`         | string | Yes                      | `Patient.MiddleName` (`Patient.cs:35`)                                                         |
| `lastName`           | string | No                       | `Patient.LastName` (`Patient.cs:32`)                                                           |
| `email`              | string | No                       | `Patient.Email` (`Patient.cs:38`)                                                              |
| `phoneNumber`        | string | Yes                      | `Patient.PhoneNumber` (`Patient.cs:45`)                                                        |
| `phoneNumberType`    | string | No                       | enum name `Home` or `Work` (`Patient.cs:62`; `Work=28`, `Home=29`)                             |
| `cellPhoneNumber`    | string | Yes                      | `Patient.CellPhoneNumber` (`Patient.cs:60`)                                                    |
| `dateOfBirth`        | string (`yyyy-MM-dd`, date only) | No                                                                                             | `Patient.DateOfBirth` (`Patient.cs:42`, `DateTime`, not null). ADDED 2026-07-27 at Case Tracker's request - for STAFF EYEBALL CROSS-CHECK only (name + DOB, to catch a mistyped Cal-Med ID before it creates an orphan folder). Explicitly NOT a key and not for automated matching. |
| `street`             | string | Yes                      | ADDED 2026-08-08. Street address LINE 1. `Patient.Street`.                                     |
| `unit`               | string | Yes                      | ADDED 2026-08-08. Apartment / suite number. SOURCE CORRECTED 2026-08-13 - see the note below.  |
| `city`               | string | Yes                      | ADDED 2026-08-08. `Patient.City`.                                                              |
| `state`              | string | Yes                      | ADDED 2026-08-08. State NAME (e.g. `California`), not an id - same as the attorney sections.   |
| `zipCode`            | string | Yes                      | ADDED 2026-08-08. `Patient.ZipCode`.                                                           |
| `samePersonGroupKey` | string | No                       | 64-char lowercase hex. ADDED 2026-07-28 (Part 6). See below - read it before using this field. |

**Patient address - read this before mapping it.** The portal's column names are MISLEADING and the
wire names are the truth:

- `street` is street line 1. It is backed by `Patient.Street`, the field the booking form labels
  "Street" and fills through address autocomplete.
- `unit` is the apartment / suite number, the field every portal screen labels **"Unit #"**.

We publish these as `street` / `unit` rather than mirroring our column names precisely so that a bare
`"4B"` cannot be mistaken for a street address. An earlier draft of this section described the two
fields as ambiguous and claimed there was no unit field; both statements were WRONG and are corrected
here. There is no line-2 field beyond the unit.

**`unit` correction 2026-08-13, worth one paragraph because it changes what you can trust.** Until
this release the unit was stored in two different places depending on which screen captured it, and
we sent only one of them -- the one our staff never write to. The effect was that a unit entered when
the appointment was booked reached you, and a unit later CORRECTED by our staff did not; you kept
receiving the original. Both paths now write the same field and we send that, so a correction reaches
you like any other demographic change.

Two consequences. A `unit` you already hold for an older appointment may be a value our staff have
since corrected, so treat the next push for that appointment as authoritative rather than assuming
nothing changed. And appointments booked before this release that never had a unit recorded will
continue to send none -- we did not retro-fit historical records, because distinguishing a genuine
unit from a mis-keyed street line is guesswork and this data ends up in proof-of-service documents.

**`samePersonGroupKey` - what it is and is not.** Two appointments carrying the SAME value belong to the
same person as far as the portal's booking deduplication is concerned, so your staff can be shown "these
two claims are the same person". That is its only purpose: EQUALITY.

- It is NOT a patient identifier. Yours comes from CalMed. This is a salted hash of the portal's own
  `Patient` table row key, which means nothing outside the portal's database. Deliberately not named
  `portalPatientId` so it cannot be mistaken for CalMed's id, and deliberately opaque so nothing
  downstream can store or display it as one.
- It is OFFICE-SCOPED BY CONSTRUCTION. The office is mixed into the digest, so the same human at two
  different offices produces two different values. A cross-office false match is therefore impossible
  rather than merely discouraged. Never compare values across offices.
- It is deterministic and stable, so equality holds across pushes indefinitely.
- The portal's patient deduplication is a 3-of-6 match on last name, date of birth, phone, email, SSN and
  claim number. If a key ever disagrees with what your staff can plainly see -- same key, obviously
  different people, or the reverse -- trust the humans and tell us, because that means the match was
  wrong.

### `data.doctor`

| Key         | Type   | Nullable                                      | Source                              |
| ----------- | ------ | --------------------------------------------- | ----------------------------------- |
| `id`        | GUID   | YES -- null when the office has no Doctor row | `Doctor.Id`                         |
| `firstName` | string | Can be `""`                                   | `Doctor.FirstName` (`Doctor.cs:19`) |
| `lastName`  | string | No                                            | `Doctor.LastName` (`Doctor.cs:22`)  |

Office's single Doctor row (tenant = doctor; `IX_AppEntity_Doctors_TenantId_Unique`). Not an
appointment field.

ADDED 2026-07-31: `id`, at the Case Tracker team's request. Their matcher keyed on first + last name,
which found no match on the first live push (A00005) and left staff selecting the doctor manually on
every intake. MATCH ON `id`, NOT ON THE NAME -- two systems cannot be relied on to spell a name
identically forever, and the name is admin-editable.

`id` is the portal's OWN row key, stable for the life of that Doctor record. It is NOT a licence
number and NOT an externally-minted identifier; do not expect it to correspond to anything outside the
portal. It is null rather than an empty GUID when no Doctor row exists, so a missing doctor is
distinguishable from a real one.

### `data.storage`

| Key      | Value                         | Source                            |
| -------- | ----------------------------- | --------------------------------- |
| `bucket` | `"case-evaluation-documents"` | verified live on the portal MinIO |

Only `bucket` is sent. Case Tracker takes endpoint, region, credentials from ITS OWN config.

---

### `data.injuries[]` (ADDED 2026-07-28, Part 6)

The claim data your staff use to decide which of a patient's records a case files under. An ARRAY
because an appointment genuinely supports several injuries -- a specific plus a cumulative-trauma
injury -- and there is no primary flag, so flattening would make the portal choose a primary claim with
less information than your staff have.

| Key                     | Nullable | Notes                                                                                   |
| ----------------------- | -------- | --------------------------------------------------------------------------------------- |
| `id`                    | No       | The injury row's own stable id. Line entries up across pushes with it; NOT a claim key  |
| `dateOfInjury`          | No       | `yyyy-MM-dd`. Mandatory at booking                                                      |
| `toDateOfInjury`        | Yes      | `yyyy-MM-dd`. END of the exposure period on a cumulative injury; null on a specific one |
| `isCumulativeInjury`    | No       | True means the two dates are a PERIOD, not an incident date                             |
| `claimNumber`           | No       | Exactly as typed. Mandatory at booking                                                  |
| `claimNumberNormalized` | Yes      | Uppercased alphanumerics only, for GROUPING. Null if nothing alphanumeric remains       |
| `wcabAdj`               | No       | WCAB ADJ number as typed. Mandatory at booking                                          |
| `wcabAdjNormalized`     | Yes      | Same rule as the claim number                                                           |
| `bodyPartsSummary`      | No       | Free text as typed                                                                      |
| `wcabOffice`            | Yes      | `{ name, abbreviation }`. Genuinely per-injury. Never the id                            |

Three things to build for:

- **The array can be empty.** Booking blocks submit without at least one injury (OLD parity), but that
  guard is CLIENT-side and injury rows are written separately, so render "no claim information recorded"
  rather than reaching for `injuries[0]`.
- **Ordering carries no meaning.** There is no primary injury.
- **`claimNumber` and `wcabAdj` are FREE TEXT.** The portal validates them for presence and 50
  characters only -- no pattern, no trim, no case rule. So one claim can arrive as `WC-4417` at one
  booking and `WC4417` at the next. Group on the `*Normalized` variants; display the raw ones.
  NOTE the trade-off in normalising: all punctuation is stripped, so two genuinely different identifiers
  differing ONLY in punctuation would collapse to the same value. Group for human confirmation, never
  treat a normalised value as a key.
- **A re-evaluation's claim numbers are not validated against its original.** They are entered
  independently, so compare rather than assume.

### `data.applicantAttorney` / `data.defenseAttorney` (ADDED 2026-07-28, Part 6)

Both objects nullable -- null means none recorded, rather than an object of nulls. Keys: `firstName`,
`lastName`, `firmName`, `email`, `phoneNumber`, `faxNumber`, `webAddress`, `street`, `city`, `state`,
`zipCode`. All individually nullable. `state` is the resolved state NAME, never its id.

Read from the appointment's own columns rather than the master attorney list, so they reflect what was
recorded for THIS appointment.

### `data.primaryInsurances[]` / `data.claimExaminers[]` (ADDED 2026-07-28, Part 6)

**READ THIS BEFORE DESIGNING A SCREEN.** These are attached to the APPOINTMENT, not to a specific
injury. The booking UI collects them through the injury modal, so a booker experiences them as belonging
to an injury, but neither entity stores an injury foreign key. On a two-injury appointment the portal
therefore does NOT record which carrier covers which claim, and that link cannot be inferred from
ordering or any other field. Show them as appointment-level parties.

Only rows the office has left ACTIVE are published.

Insurance keys: `name`, `suite`, `phoneNumber`, `faxNumber`, `street`, `city`, `state`, `zipCode`.
Claim examiner keys: the same plus `email`. All nullable; `state` is a resolved name.

### `data.employer` (ADDED 2026-11-23)

The patient's employer as recorded on the appointment: one per appointment, not per injury.

**The key is ALWAYS present on every intake body, including `"employer": null`.** Null means "none on
record": clear what you hold. The key is never omitted. Every intake body stays a FULL snapshot of the
appointment (all party blocks, not just the employer), as everywhere else in section A.

| Key           | Type   | Nullable | Source                                                                       |
| ------------- | ------ | -------- | ---------------------------------------------------------------------------- |
| `name`        | string | No       | `AppointmentEmployerDetail.EmployerName`, as stored                          |
| `occupation`  | string | No       | `AppointmentEmployerDetail.Occupation`, as stored                            |
| `phoneNumber` | string | Yes      | `AppointmentEmployerDetail.PhoneNumber`                                      |
| `street`      | string | Yes      | `AppointmentEmployerDetail.Street`                                           |
| `city`        | string | Yes      | `AppointmentEmployerDetail.City`                                             |
| `state`       | string | Yes      | The State's NAME (e.g. `California`), never its id, as in the other blocks   |
| `zipCode`     | string | Yes      | `AppointmentEmployerDetail.ZipCode`                                          |

- `name` and `occupation` are required on the row. A blank one is sent as it is stored, never invented.
- The optional keys are `null` when blank or whitespace, never `""`. Values are raw, never upper-cased.
- If an appointment somehow has more than one employer row, the NEWEST is sent (by creation time). It is the
  one the portal's edit screens show and save.
- **An employer edit on a published appointment re-sends it** (created, updated or deleted; a delete sends
  `"employer": null`), under the same rules as any other edit (section E2).
- The key names are fixed. A rename, an added key or a moved key is a contract change agreed with you first.
  A portal test pins this exact set.
- Implementation: `IntakeEmployerSection` and `EmployerResolver` in `Domain/Integration/CaseTracker/Payload/`.

---

## B. `documents[]` entry

| Key            | Type                  | Nullable                       | Source / notes                                                                                                                             |
| -------------- | --------------------- | ------------------------------ | ------------------------------------------------------------------------------------------------------------------------------------------ |
| `id`           | string (GUID)         | No                             | `AppointmentDocument.Id` or `AppointmentPacket.Id`. Per-file dedup key. Every entry MUST have one.                                         |
| `source`       | string                | No                             | `"document"` (uploaded) or `"packet"` (generated).                                                                                         |
| `kind`         | string                | packets only (null for docs)   | `PacketKind`: `Patient` / `Doctor` / `AttorneyClaimExaminer`                                                                               |
| `documentName` | string                | No                             | docs: `AppointmentDocument.DocumentName`. packets: emitter label (synthesized).                                                            |
| `fileName`     | string                | No                             | docs: `AppointmentDocument.FileName` (original). packets: SYNTHESIZED, always `.pdf`.                                                      |
| `contentType`  | string                | Yes                            | docs: `AppointmentDocument.ContentType` (nullable) - `application/pdf`, `image/jpeg`, `image/png`, and the other types in §D. packets: ALWAYS `application/pdf`. |
| `fileSize`     | number (int64 bytes)  | packets: YES (null)            | docs: `AppointmentDocument.FileSize`. packets: NOT STORED - emitter stats MinIO or sends null.                                             |
| `sha256`       | string (64 hex chars) | Yes                            | docs: lower-case hex SHA-256 of the exact stored bytes, computed at scan time as the file is stored. A NEW value after a replacement. null for documents stored before this field existed, and for packets (not hashed). Optional: a receiver that does not verify downloads may ignore it. |
| `status`       | string                | No                             | docs: ALWAYS `Accepted` in an upsert (not-accepted uploads are omitted, below). packets: `Generating` / `Generated` / `Failed`.            |
| `objectKey`    | string                | No (omitted entries have none) | fully-qualified within `bucket` = `tenants/{tenantId}/` + row `BlobName`. OPAQUE - use verbatim.                                           |
| `createdAtUtc` | string (ISO-8601 UTC) | No                             | docs: `CreationTime`. packets: `AppointmentPacket.GeneratedAt`.                                                                            |
| `documentType` | string                | uploaded docs only, Yes        | DERIVED from `AppointmentDocumentTypeId` -> name, else `OtherDocumentTypeName`, else null.                                                 |
| `updatedAt`    | string (ISO-8601 UTC) | No                             | the row's `LastModificationTime ?? CreationTime`. Per-document skip-if-older guard. Also on deletion entries.                              |

Confirmed: status enums as above (stored verbatim); non-fetchable entries OMITTED (`Pending` docs
carry `(pending-upload)` and have no object; packets not `Generated` have no object); `objectKey`
opaque; packets are ALWAYS `application/pdf` (two portal read paths mislabel them DOCX -
`AppointmentDocumentsAppService.cs:811`, `AppointmentPacketsAppService.cs:183` - portal bugs the
emitter avoids); `fileSize` may be null for packets.

ONLY ACCEPTED UPLOADS ARE LISTED (CORRECTED 2026-12-06). An uploaded document appears in a `documents[]`
array -- an intake, the reconcile read (§F) or a document update (§E) -- only once staff have accepted it:

- `Uploaded` (waiting for staff review) is omitted. It first reaches you in the document update its
  acceptance writes.
- `Rejected` is omitted. The rejection itself reached you as a removal (§C), so a later intake does not
  bring it back. If staff later accept a replacement file under the same `id`, it comes back as `Accepted`.
- `Pending` (a required-document placeholder with no file yet) is omitted, as before.

This is what the revision note at the top of this file already promised ("only staff-vetted documents").
Before this correction, intake and reconcile bodies also listed `Uploaded` and `Rejected` uploads.

A file uploaded by STAFF is accepted as it is stored, so it arrives in an intake re-push (§E2) sent at once,
not in a document update. That holds for all three ways staff add a file: a new upload, a file for a required document,
and a replacement of a rejected file (which brings back a document you were told to remove).

---

## C. Deletions + retention (DECIDED 2026-07-23)

ONE OBJECT CAN NOW APPEAR UNDER TWO DOCUMENT IDs (ADDED 2026-08-06). Finalizing a reschedule copies
the original appointment's document ROWS onto the replacement, and a copied row keeps the SAME
`objectKey` -- the blob is shared, not duplicated. So the same file arrives on both cases with two
different `id`s.

This is deliberate and already safe under the §G rule you follow ("upsert by `id`; `objectKey` is
mutable and is never an identity"): two rows pointing at one object is exactly that rule's premise.
It is called out only so a reader auditing storage, or de-duplicating files across cases, does not
read it as a fault. The retention guarantee below covers the shared object, so neither case can end
up pointing at a deleted blob.

Retention guarantee (portal commitment): the portal does NOT purge document blobs, and document
deletion becomes SOFT-DELETE ONLY - the row is hidden (ABP `ISoftDelete`) but the MinIO object is
RETAINED. So Case Tracker's read-in-place references (including a re-eval folder pointing at the
original evaluation's documents) survive the retention window (>= 18 months). This is a CHANGE from
today's `DeleteAsync` (`AppointmentDocumentsAppService.cs:689`), which currently HARD-deletes the
blob; that physical delete is being removed.

SCOPE (DECIDED 2026-07-23): the no-hard-delete guarantee covers ONLY the containers Case Tracker
references - `AppointmentDocumentsContainer` and `AppointmentPacketsContainer`. Other containers
(office logos, user signatures, etc.) keep deleting on replace, where retaining superseded copies has
no value. Packets are included because a regenerated packet gets a NEW `objectKey`, so an old Case
Tracker reference would break if the previous object were removed.

Delete propagation (BUILT, PR #395):

- When a document is deleted on the portal, the document-update feed (§E) carries a removal entry
  `{ "id": "<guid>", "deleted": true, "updatedAt": "<iso-utc>" }` so Case Tracker drops it from the
  active view. The blob is retained on the portal side regardless.
- Shared-reference semantic: because Case Tracker references (does not copy), a delete of an original
  document propagates to EVERY case/folder that references that object id, including a re-eval folder.
  A case needing a snapshot frozen against later deletes would need its own copy; under this model it
  is reference-only.
- Backstop: the reconcile list (§F) omits soft-deleted docs.

STATUS: BUILT (PR #395 -> main `8a1568eb`). `DeleteAsync` soft-deletes the row and retains the blob,
publishes `AppointmentDocumentDeletedEto`, and the handler propagates `{id, deleted:true}`. NOTE the
narrowing: retention applies to the IT-Admin DELETE path. A re-upload still deletes the superseded
blob, because it always writes a replacement key onto the SAME row, so nothing published is left
pointing at nothing.

---

## D. File types and content types

Portal uploads are TYPE-RESTRICTED (server-side, `UploadFileTypes` in the Application layer; the
Angular `accept` list mirrors it), 10 MB cap (`AppointmentDocumentConsts.MaxFileSizeBytes`;
`AppointmentDocumentManager.CreateAsync:44`). Accepted types and the `contentType` the portal stores
for each (it is set by the portal from the file's type, never from what the browser claimed, so it
is no longer null for an upload; still trust the `fileName` extension if you want to be defensive):

| Extension(s)    | `contentType`                                                              |
| --------------- | -------------------------------------------------------------------------- |
| `.pdf`          | `application/pdf`                                                          |
| `.jpg`, `.jpeg` | `image/jpeg`                                                               |
| `.png`          | `image/png`                                                                |
| `.tif`, `.tiff` | `image/tiff`                                                               |
| `.heic`         | `image/heic`                                                               |
| `.docx`         | `application/vnd.openxmlformats-officedocument.wordprocessingml.document`  |
| `.xlsx`         | `application/vnd.openxmlformats-officedocument.spreadsheetml.sheet`        |
| `.doc`          | `application/msword`                                                       |
| `.txt`          | `text/plain`                                                               |

Not accepted: `.xls`, `.zip`, macro-enabled Office files (`.docm`, `.xlsm`), scripts, programs,
archives, HTML / SVG, and anything with no extension. `documentType` (the category) is unchanged.
Older rows keep the `contentType` they were stored with (`application/pdf`, `image/jpeg` or
`image/png`, client-supplied, possibly null). Generated packets are always `application/pdf`.

---

## E. Document-update endpoint (post-approval deltas)

- URL: `POST {base}/api/intake/appointments/{appointmentId}/documents` (same `{base}`, TLS),
  `Content-Type: application/json`.
- Body: a BARE JSON array `[ {...} ]` (NOT wrapped) of `documents[]` entries (§B) for upsert, plus
  removal entries (`{ id, deleted: true, updatedAt }`, §C). Upsert by `id`; delete by `id` on
  `deleted:true`. Each entry MUST carry an `id` (id-less entries skipped, not a 400).
- Ordering / 404: `{appointmentId}` must already be a known intake or the call returns 404. So the
  outbox MUST deliver the intake before any doc-update for that appointment, and treat a 404 here as
  RETRYABLE (intake not processed yet), distinct from a fatal 401.
- Partial re-push is safe: upserts the listed entries, does NOT drop others; removal only via `deleted:true`.
- Triggering events (portal domain events EXIST; the push wiring does NOT - §J):
  - upload -> `AppointmentDocumentUploadedEto` (`AppointmentDocumentsAppService.cs:383,431,514,557`)
  - accept/reject -> `AppointmentDocumentAcceptedEto` (`:716`) / `AppointmentDocumentRejectedEto` (`:748`)
  - packet generated -> `PacketGeneratedEto` (`GenerateAppointmentPacketJob.cs:221`)
  - delete -> a NEW delete event (does not exist yet; §C/§J)
- ~~A `Pending` doc becoming `Uploaded`, or a packet reaching `Generated`, first appears here with a
  real `objectKey` - your signal it is fetchable.~~ **CORRECTED 2026-12-06:** a party's upload (into a
  `Pending` placeholder or not) first appears here when staff ACCEPT it, with status `Accepted` and a real
  `objectKey`. A packet first appears here when it reaches `Generated`. See "Only accepted uploads are
  listed" under §B.

---

## E2. Appointment-update channel (DECIDED 2026-07-23)

Documents are not the only thing that changes after a case is created - the appointment itself can
change. The portal RE-PUSHES intake (`POST /api/intake/appointments`, same envelope, same
`appointmentId`) carrying the updated `status`, schedule, and `updatedAt`.

Trigger set (DECIDED 2026-07-23, CORRECTED 2026-07-27 after verifying the state machine) - PUSHED:

- Cancellation, both stages: `CancellationRequested` (awaiting decision) then `CancelledNoBill` /
  `CancelledLate` (terminal). Critical: a cancelled appointment must not sit in Case Tracker as an
  active case. Note a cancellation can also occur with NO staff action via
  `JointDeclarationAutoCancelJob:159`.
- Reschedule, both stages: `RescheduleRequested` (old date/time), then the appointment CLOSES to
  `RescheduledNoBill` / `RescheduledLate` and a SECOND appointment is pushed for the agreed date.
  ~~The portal moves the SAME appointment in place rather than cloning a row, so the `appointmentId`
  is unchanged and this UPDATES the existing case - it never creates a second one.~~
  **SUPERSEDED 2026-08-06 -- see "Reschedule is now two cases" below.**
- REMOVED from this list: "rejection or info-requested after approval" - VERIFIED IMPOSSIBLE.
  `Rejected` and `InfoRequested` are reachable only from `Pending` (`AppointmentManager.BuildMachine:386-396`),
  i.e. before approval, and the portal only pushes at/after approval.

### RESCHEDULE IS NOW TWO CASES (CHANGED 2026-08-06)

Finalizing a reschedule no longer moves one appointment. It CLOSES the original and CREATES a
replacement on the agreed date, so one claim produces TWO cases:

- the ORIGINAL is pushed with `status` = `RescheduledNoBill` or `RescheduledLate`, its matching
  `billingStatus` (`NO_BILL` / `LATE`), and `supersededByAppointmentId` + `supersededReason`
  pointing at the replacement. This is the signal to close or bill the old date -- the thing the
  in-place design had nowhere to put.
- the REPLACEMENT arrives under a NEW `appointmentId`, carrying `rescheduledFromAppointmentId` +
  `rescheduledFromConfirmationNumber` back to the original. Its `status` is `Approved`: both parties
  consented to the date before it was booked, so there is no second approval to wait for.

**NO RECEIVER CHANGE IS REQUIRED for this to work.** The case key is `appointmentId` and you upsert
on it (§G), so a new id opens a second case by itself. The four link fields are additive and safely
ignorable -- read them to join the two cases and to show your staff what happened.

Why it changed: staff need to bill or close the old date while tracking the new one separately, and
a single row moving in place cannot express that.

~~RESCHEDULE TRAP: when a reschedule is finalized the appointment status returns to `Approved` - it
does NOT become a "Rescheduled" status, so the signal that an appointment MOVED is the changed
`appointmentDateLocal` / `appointmentTimeLocal` + `updatedAt`, NOT a status change.~~
**REVERSED 2026-08-06 -- this is now exactly backwards.** A reschedule IS a status change, and the
original appointment's date NEVER changes again. A receiver still keying "case moved" off a changed
date will watch a case that never moves and will miss the close entirely.

SUPERSEDED 2026-07-28 -- field edits ARE now pushed. The trigger is ANY change to an approved
appointment, including patient / attorney / injury field edits. Re-pushing costs almost nothing
because it reuses the single idempotent `EnqueueIntakeAsync` path: the idempotency key is versioned by
the appointment's `updatedAt`, so a save that changed nothing collapses onto the existing outbox row
instead of sending a duplicate. Consequence for the receiver: no periodic sweep is needed to stay
fresh, and the reconcile GET (§F) is a backstop rather than the delivery path for edits.

Receiver requirement: Case Tracker must let a re-push CHANGE a case's `status` (e.g. to a cancelled /
rescheduled state), not only accept the first `Approved`. `updatedAt` guards ordering as for documents.

CORRECTED 2026-11-23: the intake idempotency key is the `data` CONTENT (section G), not `updatedAt`.
A save that changes nothing in `data` still collapses onto the existing row. A change that only touches
a child row (for example the employer) still goes out, because the content differs.

STATUS: BUILT (PR #395 -> main `8a1568eb`). `AppointmentChangedHandler` watches `Appointment` and
`Patient` updates. Since 2026-11-23, a change to a row the appointment owns -- its EMPLOYER, an
INJURY, a PRIMARY INSURANCE or a CLAIM EXAMINER (created, updated or deleted) -- explicitly re-sends
that appointment, through the same publishing rules. (Injury, insurance and examiner edits were
already re-sent before that, through a framework default; they no longer depend on it.) NOT watched,
deliberately:
`Location`, `Doctor` and `AppointmentType` edits. They
appear in the payload but are rare admin actions that would fan out to every appointment at a
location, so they reach you via reconcile-on-open instead. Practical consequence: renaming a clinic
will not immediately refresh cases you already hold.

---

## F. Reconcile GET (portal-exposed backstop)

SCOPE CHANGE (DECIDED 2026-07-23): the reconcile endpoint returns the FULL appointment payload, not
just documents.

Its ORIGINAL rationale -- that field edits were not pushed, so the pull was how they reached Case
Tracker -- was SUPERSEDED 2026-07-28. Field edits are now pushed (§E2), so this endpoint is a
BACKSTOP: it recovers a push that dead-lettered, and it is the clean way to refresh on case-open. The
full-payload shape is kept regardless, because the portal reuses one payload builder for both and a
documents-only variant would cost the same to build while giving you less.

- URL (**CHANGED 2026-07-28 -- note the office segment; hostname PINNED 2026-07-29**):
  `GET https://admin.api.<portal-base-domain>/api/integration/offices/{tenantId}/appointments/{appointmentId}` ->

  The `admin.api.` prefix is required and is not decorative. ~~`api.<base>` reaches the portal's Angular
  container, not the API, because the reverse proxy's `*.api.<base>` block cannot match an empty
  wildcard label while the catch-all `*.<base>` block can.~~ **CHANGED 2026-09-24 (#921): a bare
  `api.<base>` now answers `404` with a JSON body whose code is `missing_office_label`, rather than `200`
  with the app's HTML. It still does not reach the API.** `admin` is the portal's reserved slug for
  its shared host context, which is the right context here precisely because this request identifies
  the office by the path segment rather than by hostname. Adrian confirms the exact base domain at
  deploy.

  `{ "data": { <the complete §A intake payload, including the documents[] array> }, "meta": {...}, "errors": [] }`.
  `{tenantId}` is exactly the `data.tenant.tenantId` you already receive in every push, so no new
  lookup is needed on your side. It is REQUIRED, and here is why: the portal is database-per-office,
  and this call carries no other signal of which office to read. There is no signed-in user, and the
  portal resolves offices from the request host name -- so without the id in the path the request
  resolves to the shared host context, where the appointment does not exist. Supplying it as a path
  segment is also deliberately narrower than a tenant header, which the portal blocks globally so that
  no URL can be overridden by a header.
  Byte-identical in shape to what the push sends, so Case Tracker can reuse the SAME deserializer and
  upsert path for both push and pull. (The portal reuses the same payload builder, so exposing the
  full payload costs essentially nothing over a documents-only version.)

- Returns CURRENT truth: latest appointment/patient/attorney/location fields + the fetchable document
  list (all packet kinds when generated; excludes soft-deleted and non-fetchable entries).
- Recommended Case Tracker usage (REVISED 2026-07-28): call it on case-open, and otherwise only as a
  BACKSTOP. A periodic sweep is no longer needed for freshness now that every appointment change is
  pushed; its remaining value is recovering a push that dead-lettered. An hourly sweep is harmless if
  you want one (each call is ~8-10 indexed reads on one office database, and the 300/hour limit leaves
  room for it), but it is no longer load-bearing.
- ADDED 2026-09-24: your side is switching reconcile on case-open ON as the backstop, whichever
  transport delivers (agreed 2026-09-15). By your figures it is staff-triggered and throttled to one
  fetch per appointment per five minutes. It shares the 300/hour allowance below with attendance
  (section K); the changes feed (section L) has an allowance of its own and does not draw on it.

Answers to the receiver's reconcile questions (2026-07-28):

- **Same clock as the push?** Yes, and stronger than that: reconcile runs the SAME
  `IIntakePayloadBuilder` over the same columns, so `updatedAt` is the same value from the same source
  (`LastModificationTime ?? CreationTime`, formatted by one helper). Reconcile can therefore never
  return an OLDER stamp than a push for the same data -- it can only be equal or newer, because a push
  carries a snapshot rendered at enqueue time while reconcile always reads live. A skip-if-older guard
  is safe. Do NOT compare `meta.timestamp`: that is when the response was generated, not a data
  version.
- **Cancelled appointment?** `200` with the current data, carrying the cancelled status
  (`CancelledNoBill` / `CancelledLate`). Cancellations are exactly what reconcile should be able to
  recover, so they are never hidden behind a 404. `404` means only "no such appointment here" -- treat
  that as terminal and stop sweeping it. (Rejected never occurs: rejection is only reachable
  pre-approval, so it can never apply to an appointment you hold.)
- **Are deleted documents listed?** No -- and the array is GUARANTEED to be the complete, current,
  never-paginated set for that appointment. So absence is authoritative: anything you hold that is
  absent should be dropped. That is semantically right, because absence covers deleted,
  rejected-after-accept and never-accepted alike, and all three mean "do not show this".
- **Can `objectKey` change for a stable `id`?** YES, for both kinds. A packet regeneration reuses its
  row (composite unique on tenant + appointment + kind) and writes a new blob; a document re-upload
  mutates the same row (`document.BlobName = newBlobName`). Treat `id` as stable and `objectKey` as
  MUTABLE -- always overwrite the stored key on upsert, never key off it.
- Auth (DECIDED 2026-07-23): a portal-issued STATIC integration token in a header
  (`X-Integration-Token`), constant-time compared, stored as a secret on both sides - the mirror image
  of their `X-Intake-Token`. Chosen over OpenIddict client-credentials (which the portal already
  supports) because it is symmetric with their inbound design and needs no token-fetch/refresh cycle
  on their side. Portal issues the token out of band.
- Response codes (FINAL): `200` with the payload; `403` when `X-Integration-Token` is missing, empty or
  wrong (Gesco envelope, `errors[0].code` `forbidden`) -- rejected before any office database is opened; `404` for an unknown appointment. `404` ALSO
  covers an office whose integration is switched off, and the two are deliberately indistinguishable so
  the endpoint cannot be used to discover which appointments or offices exist. Treat `404` as terminal
  and stop sweeping that id, exactly as previously agreed.
  NOTE: this was `401` until #1068. It is `403` because your deployed client latches on a `401`; see
  section I3.
- The token is compared in constant time and is never logged. If the portal has no token configured the
  endpoint rejects EVERY request rather than allowing them through, so a misconfigured deploy fails
  closed rather than serving PHI.

**A NON-200 RESPONSE CARRIES NO DOCUMENT INFORMATION -- NEVER PRUNE ON IT (D1, written down 2026-08-08).**
Any response other than `200` -- `401`, `404`, a timeout, a `5xx` -- tells you NOTHING about which
documents the appointment has. It must never be read as "this appointment has no documents" and must
never drive deleting or hiding your copies.

This matters because the `404` above is DELIBERATELY ambiguous: unknown appointment, unknown office and
integration-switched-off all return the same `404`, so a token holder cannot probe what exists. That
ambiguity is a security property we are keeping (you have already accepted this and are not asking us to
weaken it) -- but the price is that a `404` cannot distinguish "gone" from "not visible to you right
now". Only a `200` body is evidence about document state; its `documents` array is the complete,
never-paginated set at that moment.

Practical rule: on a non-200, leave your existing copy untouched and retry later. The endpoint is a
BACKSTOP for a dead-lettered push, not a source of truth about deletion -- deletions arrive explicitly
through the document-update channel (section C), never by inference from a failed read.

- Rate limiting (CHANGED 2026-07-29 -- was "none, as agreed"): **300 requests per hour per source IP.**
  A 429 carries `Retry-After` in seconds, so back off for that long rather than retrying immediately.
  The value is `3600` -- the whole window, not the remaining time, which is what the fixed-window
  limiter reports. Treat it as an upper bound (verified live, not inferred).
  The change is because the shared token is the only barrier and the payload now carries claim numbers,
  injury dates, body parts, employer (since 2026-11-23)/insurer details and attorney contacts -- unthrottled, a leaked
  token would allow all of that to be enumerated. Treat the token as a secret of the same weight as
  your `X-Intake-Token`. If a planned sweep needs more than 300/hour, tell us the shape of it; the
  limit is one constant.
  NOTE 2026-09-24: the `429` is unchanged, although your backoff is process-wide and pauses attendance
  too; see section I3 and issue #1068.
- STATUS: BUILT (Part 4). Portal config key `CaseTracker:IntegrationToken`, supplied per environment as
  a secret and never committed; Adrian issues the value out of band.
- Distinct from Case Tracker's own `GET /api/intake/health` (§I), which we call to check
  connectivity to THEM.

---

## G. Keys and idempotency

- Case dedup key: `appointmentId` = `Appointment.Id` (stable, globally unique GUID). Upsert on it.
- Per-file dedup key: `id` = `AppointmentDocument.Id` / `AppointmentPacket.Id`.
- `objectKey` is MUTABLE for a stable `id`, in BOTH directions (confirmed 2026-07-28):
  - a packet regeneration reuses its row (composite unique `(TenantId, AppointmentId, Kind)`) and
    writes a new blob;
  - a document re-upload mutates the same row (`AppointmentDocumentsAppService.cs:617`,
    `document.BlobName = newBlobName`) and the superseded blob is deleted.
    Always upsert by `id` and OVERWRITE the stored `objectKey`. Never treat the key as an identity.
- Ordering guard (AGREED): the portal sends `updatedAt` per appointment and per document (incl.
  deletions); Case Tracker skips stale writes. Correctness is independent of delivery order.
- Portal-side outbox key (for reference, not something you key on): an intake row's idempotency key
  is a hash of the message type, the appointment and the serialized `data`. A re-send whose `data` is
  identical collapses onto the newest row while that row is pending or sent; any change in `data`
  (including a child row such as the employer) is a new row, served at a new feed cursor.

---

## H. Timing

REVISED 2026-07-30: the intake WAITS for the appointment's packet set to settle, then pushes ONCE
carrying the packets and every already-accepted uploaded document. This SUPERSEDES the 2026-07-23
"push immediately, do not wait for packets" decision recorded below.

- Trigger: the packet set settling, not the approval. Settled means every kind has rendered, OR the
  set has sat unchanged for 30 minutes (a stuck or failed template must not withhold the appointment
  forever -- the appointment itself is the news).
- Consequence for Case Tracker: **one** intake per approval instead of two, and its `documents` array
  is normally already populated. Expect the intake seconds-to-minutes AFTER approval rather than
  instantly.
- A permanently failed template still produces an intake, just with fewer (or zero) packet entries.
  Nothing is withheld indefinitely.
- Packets that settle a SECOND time -- a regenerated packet, or a stalled kind that finally renders
  after the intake went -- arrive on the document-update feed (§E), not as another intake.
- Appointment changes still re-push intake (§E2), but only once the packet set has settled; field
  edits are pulled (§F).

A RESCHEDULE NOW COSTS TWO MESSAGES, not one (added 2026-08-06): the closing push for the original
and the intake for the replacement, each waiting on its own packet set. The replacement's packets
are REGENERATED (its date differs), so its intake arrives seconds-to-minutes after finalize, on the
same settle rule as any approval. Nowhere near the cap below -- an office runs about a dozen slots a
day and only a fraction are rescheduled.

VOLUME CAP (added 2026-07-31): the portal sends at most 100 messages per office per rolling hour.
Beyond that, delivery is HELD -- rows stay queued and resume automatically as the window slides. There
is no trip state and nothing to reset.

SCOPE, ADDED 2026-09-24: the cap is enforced by the portal's PUSH drain, so it binds the push only. For
an office on the changes feed (section L) the portal does not throttle what it serves: your consumer sets
the pace, up to 200 rows a page within the feed's 240 requests an hour. The reasons below for not
flooding your staff queue now apply to how fast your consumer takes rows. Whether the portal should also
cap the feed is open as issue #1069; nothing is agreed.

What this means for Case Tracker: a large burst arrives spread over hours rather than all at once, and
a gap in delivery is not necessarily a fault. Normal traffic is nowhere near the cap -- an office runs
about a dozen appointment slots a day, so organic approvals are single digits per hour. The cap exists
because three paths could otherwise produce an unbounded burst: releasing an office's accumulated
backlog the first time its switch is turned on, a patient edit fanning out across all of that
patient's appointments, and any deliberate backfill. Since each intake becomes a case your staff must
handle, we would rather deliver slowly than fill your queue with work to unpick.

Why this reversed, measured rather than theorised: the first live approval (falkinstein A00004,
2026-07-30) queued TWO intakes ten seconds apart. The first carried no packets; the second was
identical but for a populated `documents` array, because packet generation modifies the appointment
and the change trigger legitimately re-pushed. The idempotency key behaved correctly -- the two
states genuinely differed -- so this was never a dedup fault, just a wasted message. The original
rationale (below) argued waiting "bought Case Tracker nothing they need"; in practice it buys them
one complete message instead of one stale message plus a correction.

Superseded rationale, kept because it records what was traded away: the previous design avoided a
stateful aggregator and a Failed-kind timeout. The current design needs neither -- `PacketSetPolicy`
already provided the completeness and stalled-set rules for the document feed, so the intake reuses
them and shares ONE 30-minute constant with it. The cost paid is latency: an approved appointment now
reaches the Case Tracker seconds-to-minutes later than it used to.

---

## I. Auth, response, and outbox status handling

- Transport: HTTPS/TLS REQUIRED before real PHI (mTLS acceptable). Do NOT POST PHI over plain http.
- Auth: header `X-Intake-Token`, raw token OR `Bearer <token>` (they strip `Bearer `), constant-time
  compared. Otherwise open server-to-server: CSRF disabled, stateless, intake paths in
  `web.ignoring()`. Portal sends the RAW token, stored as a secret. Token shared out of band at deploy.
- `Content-Type: application/json` REQUIRED (else 415).
- Response: 2xx no body on accept; no case id returned (portal keys on `appointmentId`).
- ~~Outbox status handling (portal): 2xx -> done; 401 -> FATAL, no retry (dead-letter + alert);
  400/415 -> fatal (build bug); 404 on doc-update -> RETRYABLE (intake not processed yet); 5xx /
  timeout / connection -> retryable with backoff.~~ **SUPERSEDED 2026-09-24 -- see the status matrix
  below.**
- ~~Retry policy (DECIDED 2026-07-23) - FAIL FAST: a small number of attempts (default 3, short backoff,
  dead-lettered within roughly 20 minutes), then terminal + alert a human. Rationale: appointment and
  case timelines are legally significant, so a case must never sit silently in a retry queue for hours -
  it is better to notify staff early so they can inspect the problem or use the manual push. Attempt
  count and backoff are config-tunable. Deliberately NOT a long (24h) window.~~ **SUPERSEDED
  2026-09-24 -- see the retry policy below.**
- Outbox status handling (portal), REVISED 2026-09-24 (#917):

  | Response from you                                       | Portal does                                         |
  | ------------------------------------------------------- | --------------------------------------------------- |
  | `2xx`                                                   | Done.                                               |
  | `403`, `404`, `408`, `429`, any `5xx`                   | Retries within the 24-hour window below.            |
  | No response at all (refused, DNS, TLS failure, timeout) | Retries within the 24-hour window below.            |
  | `401`, `400`, `415`, and any status not listed here     | Dead-letters at once and alerts staff (section I2). |

  `404` retries because a document update can arrive before you have processed its intake. `403`
  retries since #917 because a proxy in front of your API can answer `403` while your backend restarts.
  `401`, `400` and `415` cannot be fixed by retrying: a wrong token or a malformed request. An unexpected
  status is treated as permanent so it cannot drive a retry storm.
- Retry policy, REVISED 2026-09-24 (#917, agreed 2026-09-15/16): a push that fails retries for 24 hours
  from its FIRST failure, then dead-letters. The waits after the first, second and third failures are 5,
  10 and 20 minutes, then every 30 minutes. A drain runs every 5 minutes, so a retry goes out within about
  5 minutes of its wait ending. A cap of 100 attempts exists only as a backstop; the schedule allows about
  50 in the window.
  - The legal-timeline reason for failing fast is kept by an early-warning email (section I2): after the
    SECOND failed attempt the next 15-minute alert run emails staff, so they hear of a problem at most
    about 25 minutes after the first failure (a 5-minute wait, up to 5 minutes for the next drain, up to 15
    for the alert run) while the push keeps trying.
  - Why it changed: three attempts dead-lettered every queued change during any outage longer than a few
    minutes, and recovery was one row at a time.
  - What the old rule actually did: pushes queued before #917 keep their limit of 3 attempts. Those took
    20-30 minutes to dead-letter, because each retry waited for the 15-minute reconciliation sweep. Neither
    the "roughly 20 minutes" once stated here nor the "roughly 10 minutes" a code comment once gave
    described that.
- Planned versus unplanned, ADDED 2026-09-24: an office whose `CaseTrackerPushEnabled` switch is off is
  a PLANNED pause. The drain does not attempt its rows, so no attempts are spent and the rows wait. The
  24-hour window covers UNPLANNED outages on your side. The window does not pause while the switch is off:
  a push that had already failed before a pause longer than 24 hours gets one attempt when the office is
  switched back on, and dead-letters if that attempt fails. Pausing is bounded by section I4.
- Your proxy while your backend boots, ADDED 2026-09-24: your side has offered to configure its proxy to
  answer `5xx`, not `4xx`, while your API is down. By your figures a deploy restarts the API for 8-15
  seconds. The portal retries a `403` as well, so a proxy that answers `403` during a restart delays a
  push rather than dead-lettering it.
- Health check (no side effects): `GET {base}/api/intake/health` -> no token `200 {tokenProvided:false}`,
  valid `200 {tokenValid:true}`, invalid `401`.

---

## I2. Failure visibility (DECIDED 2026-07-23)

A permanently failed push means a case silently never reaches Case Tracker - the worst failure mode of
this integration, because nothing in either UI would show it. ~~Combined with the fail-fast retry policy
(§I), a failure surfaces to a human within minutes.~~ **REVISED 2026-09-24 (#917): with the 24-hour
retry window (section I), the early-warning email below is what tells a human within minutes.** STATUS: BUILT
(Part 5). Phase 1 includes ALL of:

- Email alert to internal staff when an outbox row reaches terminal `Failed` (reuses the portal's
  existing email infrastructure; note `OutboxDrainJob` today only logs counts, so this is new).
  **REVISED 2026-07-28 -- BATCHED, not one email per failure.** The most likely cause of a dead letter
  is systemic (a wrong token, or the receiver being down), which fails every queued row at once, so a
  strict per-failure alert would send dozens of emails and get itself muted or filtered. Built as at
  most one email per office per 15-minute run, listing the affected appointments and reporting the true
  total even when the list is truncated. An `AlertedAt` stamp on each row makes a batch send exactly
  once, and survives restarts.
- **ADDED 2026-07-28: a completeness sweep** (hourly) for published appointments with NO outbox row at
  all. Every other safety net here assumes a row exists; the approval handler deliberately swallows its
  own errors so an integration fault can never fail a staff member's approval, which means a throw
  during enqueue leaves nothing to retry, dead-letter or alert on. That case was invisible in both
  systems. The sweep enqueues the missing intake; a duplicate is harmless because the idempotency key
  collapses it.
- An admin dead-letter SCREEN (net-new Angular; no outbox UI exists today) listing failed pushes with
  the appointment, message type, target, attempt count, and last error, plus a MANUAL RETRY action.
- A manual "Push to Case Tracker" action on an appointment, reusing the same code path - covers
  recovery, pre-enablement appointments, and any case that dead-lettered.
- Alerts and screens must never include PHI in the notification body - reference the appointment by
  `appointmentId` / confirmation number only.
- **ADDED 2026-09-24 (#917): an early-warning email.** A push that has failed twice and is STILL
  retrying is listed in an email to internal staff by the next 15-minute alert run, once per push, so
  staff hear of a problem early while the push keeps trying.
- **ADDED 2026-09-24 (#917): a bulk retry.** The dead-letter screen retries an office's dead letters
  oldest first, up to 100 per action, so recovering from an outage is no longer one row at a time.
- **ADDED 2026-09-24 (#927): under the feed this list goes quiet.** For an office on the changes feed the
  portal no longer sends, so nothing dead-letters and the screen shows nothing about rows waiting for you.
  The feed's own alerts (section L) cover that instead.
- **ADDED 2026-09-24 (#944): a missing-intake report.** Every other net here needs an outbox row, and the
  completeness sweep only looks back 7 days. So the portal also lists, with no date limit, approved
  appointments that have no intake row: on demand on the host's Case Tracker failures page, and in a
  weekly email to the technical list when any is likely lost. It only reports. It never queues anything,
  so it cannot resend history your staff already entered by hand.

---

## I3. Refusals the portal returns (inbound calls) (ADDED 2026-09-24)

Why the status code matters, by your side's account (2026-09-16): reconcile and attendance share one
HTTP client on your side. It treats a `403` and every transport failure (refused, reset, TCP timeout, TLS
failure) as transient: logged, retried, nothing latched. A `401` latches it and stops BOTH features until
your service restarts. Its rate-limit backoff is process-wide, so a `429` from either call pauses both for
up to five minutes.

The rule for any allowlist or edge refusal in front of the portal (agreed 2026-09-16):

- `403`, never `401`, and preferably not `429`.
- ANSWER, do not drop. A refused connection surfaces on your side in under two seconds; a silently
  dropped one costs up to two minutes of retries. So the restriction must be enforced somewhere that
  answers, not by a network rule that discards the packet.
- Never `200` with an HTML error page: your JSON deserialisation then fails with no detail.

The office address allowlist itself is not built yet.

What each inbound endpoint returns today:

| Endpoint            | Bad or missing token | Over its allowance                                           | Office or item not available |
| ------------------- | -------------------- | ------------------------------------------------------------ | ---------------------------- |
| Changes feed (L)    | `403` `forbidden`    | `403` `allowance_exceeded` (240 an hour per office)          | `403` `feed_not_enabled`     |
| Reconcile GET (F)   | `403` `forbidden`    | `429`, `Retry-After: 3600` (300 an hour per address, shared) | `404`                        |
| Attendance POST (K) | `403` `forbidden`    | `429`, `Retry-After: 3600` (the same shared 300)             | `404`                        |

A feed request WITHOUT a valid token is also capped at 60 an hour per address, and refused with `403`
`forbidden`.

Reconcile and attendance answer a bad token with `403` since #1068, so on a wrong token your client retries
quietly instead of latching; a persistent `403` from either means a token mismatch that needs an operator.
Their shared limit still answers `429`; that is unchanged.

---

## I4. Pausing an office (ADDED 2026-09-24, agreed 2026-09-15)

An office is paused by switching its `CaseTrackerPushEnabled` off. While it is off:

- nothing is pushed and no retry attempts are spent (section I);
- the changes feed answers `403` `feed_not_enabled` (section L);
- reconcile and attendance answer `404` (sections F and K).

Your side measured what that does (2026-09-15). Reconcile shrugs off a `404`: a non-200 never reaches
your persist path. Attendance retries a `404` until 96 hours after the outcome was recorded, then fails
it permanently with no alert and no recovery except manual database work. Attendance is the only route
by which a `NoShow` or `NotSeen` reaches the portal.

**The rule: the portal may pause an office for UNDER 96 hours without telling you. A longer pause needs
telling your side first.** We have also asked for an alert on your 96-hour give-up, because an outcome
lost there is otherwise invisible to both sides.

---

## J. Built vs. not-built

NOTE 2026-09-24: this section predates the September thread and has NOT been re-checked. See the
REVISION 2026-09-24 block at the top for what changed; the retry change (#917) and the changes feed
(#927) are built.

Case Tracker side: intake + document-update + health BUILT + verified locally; NOT deployed to
`192.168.101.35` yet. Live testing held until their deploy. Network path portal -> `.35` is open
(`:7272`, `:80` reachable).

Portal side - BUILT and merged (as of `8a1568eb`, 2026-07-28). All of it ships DISABLED behind the
`CaseTrackerPushEnabled` setting, and NONE of it has been exercised against a live Case Tracker:

- Outbound push client + a NEW transactional outbox entity (`IntegrationOutboxItem`). PR #393.
  `NotificationOutboxItem` could not be reused - its fields are email-shaped - but its mechanics were
  mirrored: per-tenant, written in the same transaction as the state change, lease/visibility-timeout
  claim (`TryClaim`), idempotent `MarkSent`, `MarkFailed` with backoff, terminal dead-letter via
  `MarkFatal`, `IdempotencyKey`, `MaxAttempts`, and the §I status matrix.
- Intake trigger firing on approval, no aggregator (§H). PR #393.
- Persisted `Appointment.EvaluationKind`, in a dual-context EF migration (host + Tenant sets), all
  existing rows defaulting to `EVAL` (§A). PR #393.
- Payload builder for `evaluationKind`, `previousAppointmentId`, `previousConfirmationNumber`,
  `updatedAt`, and the fully-qualified `objectKey`s, with NO patient identifier (§A). PR #393.
- Manual "Push to Case Tracker" action (§I2). PR #393.
- Document-update feed (§E): `IntegrationMessageType.DocumentUpdate`, the bare-array body, and one
  enqueue path shared by every trigger. PR #395.
- Event -> push wiring for documents. Accept publishes the document; reject and delete publish
  `{id, deleted:true}` tombstones (§C); packets publish as ONE batch once all kinds are `Generated`,
  with a 30-minute release for a set stalled by a permanently failed kind. PR #395.
  NOTE the narrowing versus the original plan: UPLOAD does not trigger a push -- only staff ACCEPT.
- DELETE domain event (`AppointmentDocumentDeletedEto`) + retention change: `DeleteAsync` no longer
  removes the blob, so a key you hold stays fetchable (§C). PR #395.
- Re-push on ANY change to a published appointment (§E2), superseding the narrower
  cancel/reschedule-only trigger. PR #395.
- Packet-mislabeled-as-DOCX fix (§B): filename and content type are both derived from the stored
  blob. PR #395.

- Reconcile GET returning the FULL appointment payload (§F), gated by a constant-time
  `X-Integration-Token` check that fails closed when unconfigured. Part 4. NOTE the URL gained an
  `/offices/{tenantId}/` segment -- see §F for why database-per-office forces it.

- Failure visibility (§I2): batched terminal-failure alert to internal staff, the hourly completeness
  sweep, and the host-scoped admin dead-letter screen whose Retry re-sends from CURRENT data and marks
  the old row resolved. Part 5.

- `data.office` on every intake body (§A, ADDED 2026-11-15): practice name, records-release address,
  phone and fax, as the patient packet prints them. Additive; intake bodies only.

Portal side - still NOT built:

- TLS/mTLS on the transport (coordinate with Case Tracker). Note: if their service requires CLIENT
  certificates this becomes a small code change to the push client's handler; if it only needs us to
  trust their internal CA it is box configuration. They have not said which.
- Infra: expose MinIO to the CT VM over TLS; mint a scoped key (read-only on
  `case-evaluation-documents`, read/write + delete on a new `case-tracker-documents`); create that
  bucket. (Capacity fine: MinIO ~3.3 MB; disk 28% after build-cache reclaim.)
  **CORRECTED 2026-07-28: this needs NO IT involvement, contrary to what was said earlier.** There is
  already a WILDCARD DNS record for `*.appointment-portal.pfd.tbc.local` pointing at the portal server
  (verified by resolving an invented hostname), and the existing `*.appointment-portal.pfd.tbc.local`
  TLS wildcard covers `minio.appointment-portal...` because a wildcard matches exactly one label. So the
  hostname already resolves and is already certified. The only outstanding work is a reverse-proxy rule:
  `minio.` currently falls through the `*.${BASE_DOMAIN}` catch-all to the Angular app, and the MinIO
  container publishes 9000 on the docker network with no host port mapping.
- Data prerequisite: `Location.FacilityId` is still EMPTY on both production clinics.

Known gap in what IS built: the blob-retention change has no automated test. The tombstone half is
covered; that `DeleteAsync` leaves the object in place is verified by code review only.

Already EXISTS (reused): all field VALUES incl. `LastModificationTime`; upload/accept/reject/
packet-generated events; byte retrieval by key; the MinIO store + ability to mint scoped users.

---

## K. Attendance report POST (INBOUND -- you call us) (ADDED 2026-08-07, phase 5)

The FIRST inbound write in this integration. Everything else is either a portal push or the portal
answering a read (section F); this is the one channel where the Case Tracker changes portal state.

**Why it exists.** Intake staff mark a patient as no-show or not-seen in the CASE TRACKER, so the
portal has no way to learn it. Without this the portal keeps showing the appointment as `Approved`
forever and a re-evaluation cannot be booked against it.

- **NoShow** -- the patient did not arrive.
- **NotSeen** -- the patient arrived but was not evaluated (missing or incorrect interpreter, the
  patient leaving before being called, and similar).

There is **NO replacement appointment.** The portal records the outcome and stops. If the client
still wants an appointment they submit a new request; that applies to re-evaluations too.

### Endpoint

`POST https://admin.api.<portal-base-domain>/api/integration/offices/{tenantId}/appointments/{appointmentId}/attendance`

The `admin.api.` prefix and the `{tenantId}` path segment work exactly as in section F, and for the
same reasons -- the portal is database-per-office and this request carries no other tenant signal.
`{tenantId}` is the same `tenant.tenantId` you receive in every push.

### Auth

Header `X-Integration-Token`, the SAME secret as the reconcile GET (section F), not the outbound
`X-Intake-Token`. Checked before any database work, so a wrong token cannot be used to probe which
offices or appointments exist.

### Body

```json
{ "outcome": "NO_SHOW" }
```

`outcome` is required and must be exactly `NO_SHOW` or `NOT_SEEN`. Case-sensitive, untrimmed, and no
other status is accepted -- deliberately, so this endpoint cannot become a general-purpose status
setter. Anything else is a 400.

### Status codes

| Code  | Meaning                                                                                                   |
| ----- | --------------------------------------------------------------------------------------------------------- |
| `200` | Applied. ALSO returned when the appointment already carried this outcome -- see idempotency below.        |
| `400` | `outcome` missing or not one of the two accepted values.                                                  |
| `403` | Missing or incorrect `X-Integration-Token` (Gesco envelope, `errors[0].code` `forbidden`).                |
| `404` | Unknown office, unknown appointment, or an office with the integration switched off -- indistinguishable. |
| `409` | The appointment exists but cannot take this outcome from its current status.                              |

No response body on success.

NOTE: this was `401` until #1068; see section I3.

### Idempotency

Keyed on the appointment's CURRENT status, not on a request id. A retry carrying the same outcome
for an appointment already in that status returns `200` and changes nothing -- no second status
change, so no duplicate staff notification. Retry freely.

### Conflicts (`409`)

**CORRECTED 2026-08-14.** This section previously said a `409` was safe to log and stop because
retrying would not help. That is wrong for two of the causes, and it contradicted the separate
MinIO reply which said to retry with backoff. **Retry with backoff is correct**; the paragraphs
below replace both statements and are the position to build against.

**CORRECTED AGAIN 2026-08-18**, in the direction that strands a case, so re-read the two lists if
you classified against the 14 August version. `RescheduleRequested` was listed as permanent on the
grounds that it has no transition back to `Approved`. It has one: rejecting a reschedule request
returns the appointment to `Approved`. The claim was read off our internal status graph, which
genuinely has no such edge -- the rejection path sets the status directly rather than going through
that graph, so the edge exists in behaviour but not in the diagram. `CancellationRequested` was also
listed, and is unreachable: a pending cancellation request leaves the appointment at `Approved`, so
it produces a `200` and not a `409`. Both entries are corrected below.

`409` means the portal did not apply the outcome and nothing changed. `Approved` is the ONLY status
an attendance outcome may be recorded from, so a `409` always means the appointment was in some
other status when you called.

**CORRECTED 2026-09-08 -- THE TEXT THIS REPLACES WAS FALSE, AND THE RECEIVER BUILT AGAINST IT.** It
said "the response deliberately does not tell you which -- hence a bounded retry rather than a
decision at the call site". That stopped being true on 2026-08-18, when the conflict body was agreed
and shipped, but this document was never updated to match. The receiver therefore built a blanket
96-hour retry and discards the `409` body unread. The `409` DOES tell you which:

```json
{ "status": "RescheduleRequested", "retryable": true }
```

- `status` -- the appointment's current `AppointmentStatusType` NAME. For your logs and for a human
  reading a stuck case. Do NOT branch on it.
- `retryable` -- **the single field to branch on.** The portal computes it in
  `AttendanceConflictPolicy`, beside the lifecycle it describes, so the rule can change without
  renegotiating this contract.

`retryable: false` means the same call can NEVER succeed: stop immediately and log with the
appointment id. Do not run a time budget out against it. On a shared 300/hour allowance a permanent
conflict retried every 15 minutes across a 96-hour budget is about 384 wasted requests for ONE
appointment, and roughly 75 such appointments would exhaust the entire per-IP budget -- which the
reconcile GET shares. That is the concrete cost of the paragraph above having been wrong.

`retryable: true` means the report arrived ahead of our staff. Retry with backoff bounded on ELAPSED
TIME rather than attempt count, because the window is "until our staff approve" and that is
wall-clock.

The two lists below are what `retryable` is computed from. They remain accurate, and are now
reference for a human rather than something the caller must re-derive.

A `404` stays BODYLESS: its ambiguity is what stops a token holder enumerating offices and
appointments. Only the `409` carries a body.

**Transient -- a retry WILL eventually succeed:**

- **Pending** -- not approved yet. Once our staff approve it, the same call succeeds.
- **InfoRequested** -- our staff asked the requester for more information. It returns to `Pending`,
  then to `Approved`.
- **RescheduleRequested** -- a reschedule is in flight. If our staff REJECT it the appointment
  returns to `Approved` and the same call succeeds; if they approve it, the appointment reaches
  `RescheduledNoBill` / `RescheduledLate` and the entry below applies instead. You cannot tell which
  way it will go at the time of the `409`, which is why this is transient rather than a special case.

The first two mean your report simply arrived ahead of our staff, which is a race rather than a data
error. Under the old "log and stop" advice a no-show reported in that window was dropped silently
and never reached us -- that is the defect the first correction fixes.

**Permanent -- a retry will NEVER succeed:**

- The appointment already carries the OTHER attendance outcome.
- **Cancelled**, **Rescheduled**, **Rejected** -- terminal, or only able to reach a terminal status.
  On a finalized reschedule, the NEW appointment is the one that can no-show.
- **CheckedIn**, **CheckedOut**, **Billed** -- the patient did attend.

`CancellationRequested` is deliberately absent: an appointment with a cancellation request still
pending stays `Approved` on our side, so an attendance report against it applies and returns `200`.
Do not model it as a conflict cause.

**What to do.** Retry with backoff, bounded on ELAPSED TIME rather than attempt count, because the
transient window is "until our staff approve" and that is wall-clock. Retrying costs nothing: the
idempotency rule above makes a repeat of the same outcome a `200` no-op, and a permanent `409`
simply keeps answering `409` until your bound expires. Log at that point, with the appointment id.

`409` is the one failure the portal reports distinguishably. Everything else collapses to `404` so a
token holder cannot enumerate offices or appointments; by the time a `409` is possible you have
already authenticated, and staying silent would defeat the log this endpoint exists to create.

### Rate limit

Shares the `/api/integration` allowance with the reconcile GET: 300 requests/hour, partitioned by
client IP. Attendance reports are one call per appointment per day, so they are negligible beside a
reconcile repair sweep -- but the budget is SHARED, so a sweep and a burst of reports draw on the
same 300. Tell us if you ever see a `429` and the cap can be raised.

ADDED 2026-09-24: the changes feed (section L) has its own allowance, 240 requests an hour per office,
and does not draw on this one. See section I3 for what a `429` here does to your client.

### What comes back the other way

Nothing. The portal does NOT push these statuses to you (section A, NEVER-sent) -- you authored
them. Note the accepted consequence recorded there: once an appointment is `NoShow` or `NotSeen`, no
further update about it reaches you at all.

---

## L. Changes feed (PULL -- you call us) (ADDED 2026-09-24, #927)

**Why.** Once the portal is internet-facing it cannot reach the Case Tracker on the office network, so
delivery turns round: instead of the portal pushing each change, the Case Tracker pulls each office's
changes from the portal. Agreed 2026-09-16 (#927).

**Status.** BUILT (#927). Not live for any office until that office is cut over (below; the runbook
is #968). Until then, and again after a Return to push, the push in sections A-H is the delivery path.
Going live also waits on #915 merging.

### Endpoint

`GET https://admin.api.<portal-base-domain>/api/integration/offices/{tenantId}/feed`

- `admin.api.` and `{tenantId}` work exactly as in section F: the same host, and the same
  `tenant.tenantId` you receive in every push.
- Query `cursor` (optional): the cursor you last received, exactly as received.
- Query `skipped` (optional, may repeat): the cursor of a row you have abandoned (see Skips below).

### Auth

- Header `X-Feed-Token`. It has its OWN secret, not the `X-Integration-Token` that reconcile and
  attendance use, so either can be rotated alone and the feed's credential cannot close appointments.
- Portal config `CaseTracker:FeedToken` (environment variable `CASE_TRACKER_FEED_TOKEN`), supplied per
  environment and issued out of band. Compared in constant time and never logged. If the portal has no
  token configured it refuses every request.
- The token is checked before any office or database is touched.

### Polling

- A timed poll: one request per office per minute (agreed 2026-09-16), not a held connection.
- While a response says `hasMore: true`, you may ask for the next page straight away with the new
  cursor. Every request counts against the allowance.
- Allowance: 240 requests an hour per office, counted only for requests carrying the valid token, in a
  fixed one-hour window. One a minute uses 60, which leaves room for catch-up pages. Once it is spent,
  the office's requests are refused until the window ends, which can be up to an hour.

### Response (`200`)

The Gesco envelope. An example with synthetic ids and the bodies abridged:

```json
{
  "data": {
    "rows": [
      {
        "cursor": "00000000000007D1",
        "messageType": "intake",
        "appointmentId": "22222222-2222-2222-2222-222222222222",
        "body": "{\"data\":{\"appointmentId\":\"22222222-2222-2222-2222-222222222222\", ...},\"meta\":{...},\"errors\":[]}"
      },
      {
        "cursor": "00000000000007D5",
        "messageType": "documentUpdate",
        "appointmentId": "22222222-2222-2222-2222-222222222222",
        "body": "[{\"id\":\"33333333-3333-3333-3333-333333333333\", ...}]"
      }
    ],
    "nextCursor": "00000000000007D5",
    "hasMore": false
  },
  "meta": { "requestId": "44444444-4444-4444-4444-444444444444", "timestamp": "2026-09-24T18:30:00Z" },
  "errors": []
}
```

- `rows`: at most 200, in commit order. May be empty.
- `messageType`: `intake` or `documentUpdate`.
- `body`: a JSON STRING holding exactly the bytes the push would have sent. For `intake` that is the
  section A envelope (`POST /api/intake/appointments`); for `documentUpdate` it is the section E bare
  array for `appointmentId` (`POST /api/intake/appointments/{appointmentId}/documents`). Parse it and hand
  it to the same code that handles those POSTs today. An `intake` body carries `data.office` (section A,
  ADDED 2026-11-15) as of when that row was written; a `documentUpdate` body never does.
- `nextCursor`: send it on your next request. On an empty page it is the cursor you sent (or your
  acknowledged position if you sent none), so an empty page never moves you.
- `hasMore`: `true` when more rows were ready than fit on the page.

### The cursor is your acknowledgement

- 16 upper-case hex digits, opaque. Send it back exactly as received; never construct or edit one.
- The cursor you send tells the portal "everything up to here is committed on my side", and the portal
  records it as delivered. Send a cursor only after you have persisted every row up to it.
- No cursor means "from where I last acknowledged". A new feed starts at the office's floor (see
  Cutover), so a consumer that has lost its state can omit the cursor and resume without pulling history.

### Ordering, duplicates and in-flight writes

- Process rows in the order served. They come in the order their transactions committed, and the portal
  queues an appointment's intake before its document updates (#931).
- The same appointment can appear many times, and each `intake` row is a full snapshot. Apply them in
  order and keep the `updatedAt` guard (section G); a repeat is harmless.
- A row written by a transaction that is still open is WITHHELD until it commits, never skipped. An
  empty page, or a short one, while the portal is busy is normal: poll again.

### Skips (a row you cannot process)

- If you abandon a row, report it: add `skipped=<that row's cursor>` to the request whose cursor moves
  past it. The parameter can repeat.
- A skip must be the cursor of a row you received, above the office's floor and at or below the cursor
  sent with it. Otherwise the whole request is refused with `409` `skip_invalid` and nothing moves.
- The portal logs every reported skip and emails its technical list. A skip repeated on a retried
  request (because the response was lost) is accepted and not emailed again.

### Status codes

Every response, success or refusal, is the Gesco envelope. A refusal has `data: null` and one entry in
`errors`, whose `code` says why. The feed never answers `401` or `429`. A `409` is not transient:
repeating the same request gets the same `409`, and each one needs a person to look.

CHANGED 2026-09-24: the four cursor and skip refusals were `400`. Your client acts on the status alone: it halts
the office where an operator sees it on a `409`, and retries anything else it does not know every minute, silently.
None of the four can be fixed by retrying, so they are `409`. The codes in `errors[0].code` are unchanged.

| Status | `errors[0].code`     | Meaning                                                                                                   |
| ------ | -------------------- | --------------------------------------------------------------------------------------------------------- |
| `200`  | -                    | A page, possibly empty.                                                                                   |
| `409`  | `cursor_invalid`     | The cursor is not 16 hex digits.                                                                          |
| `409`  | `cursor_below_floor` | The cursor is from before this office's feed began. No cursor resumes from your last acknowledgement.     |
| `409`  | `cursor_ahead`       | The cursor is beyond anything this feed has issued. The portal emails its list once per incident.         |
| `409`  | `skip_invalid`       | A `skipped` value does not name a row this request acknowledges. Nothing moved.                           |
| `403`  | `forbidden`          | Missing or wrong `X-Feed-Token`; or more than 60 requests this hour from your address without it.         |
| `403`  | `allowance_exceeded` | This office's 240 requests for the current hour are spent.                                                |
| `403`  | `feed_not_enabled`   | The office is not on the feed, is paused (section I4), or does not exist. Deliberately indistinguishable. |

### Alerts on the portal side

Emailed to a technical list (`CaseTracker:FeedAlertRecipients`), checked every 5 minutes, with one email
when a problem starts and one when it clears. Offices whose push switch is off are not checked.

- SILENT: no request from an office on the feed for 15 minutes.
- STALLED: a row waiting 30 minutes while the office's position does not move. A long-running
  transaction on the portal also shows as a stall, and the email names that as a possible cause.
- Also emailed: a cursor beyond anything issued (once per incident), and each reported skip.

Alerts carry office ids, appointment ids, cursors and counts only, never a payload.

### Cutover and rollback (per office; the runbook is #968)

- **Start feed** (the portal's Case Tracker offices screen) sets the office's floor just below the oldest
  change still owed to you, so anything still retrying at that moment is carried by the feed. It stops the
  push for that office in the same step. The office's `CaseTrackerPushEnabled` stays ON, because
  reconcile and attendance read it too. Start feed is refused for an office whose switch is off.
- Your consumer then polls that office with no cursor and starts at the floor.
- **Order, ADDED 2026-09-24.** Start the feed for an office BEFORE your polling turns on for it, and stop your
  polling for an office BEFORE Return to push. In between, every poll is answered `403` `feed_not_enabled`, which
  your client currently retries without surfacing anything (section I3).
- **Return to push** (the rollback) puts the office back on the push, which re-sends everything still
  waiting, INCLUDING changes the feed already delivered to you. Your upsert and `updatedAt` guard
  (section G) absorb them.

### Volume

The portal does not cap what the feed serves; the section H cap binds the push only. Your consumer sets
the pace, up to 200 rows a page within 240 requests an hour. Issue #1069 asks whether the portal should
also cap the feed; nothing is agreed.

---

## M. Blank forms and the office list (PULL -- you call us) (ADDED 2026-11-19)

Three read-only routes for setting up an iPad intake: the offices, and a blank, reusable copy of the patient packet and
of the doctor packet for each office. They sit beside the changes feed, in the same controller family, with the same
token and the same answers.

| Route | Answers |
| --- | --- |
| `GET /api/integration/offices` | `{ data: { offices: [{ id, practiceName, doctorName }] }, meta, errors }`. Every office, nothing else: no address, no login, no setting. The practice name is the letterhead's (the practice, else the doctor, else the web-address slug), so it is never blank. |
| `GET /api/integration/offices/{officeId}/forms/patient-packet` | The blank patient packet, `application/pdf`. |
| `GET /api/integration/offices/{officeId}/forms/doctor-packet` | The blank doctor packet, `application/pdf`. |

**Auth.** The feed's `X-Feed-Token` header, checked first, before any office or database is touched. A bad or absent
token is `403` with `errors[0].code = "forbidden"`, never 401. The integration token does not open these routes.

**Office gate.** The office must exist and its Case Tracker switch must be on. An unknown office, a failed lookup, an
unreadable switch and one that is switched off all answer `403` with `errors[0].code = "feed_not_enabled"`, so the answer cannot be used to discover
offices. The feed also needs an active feed record; these routes do not.

**Limits.** Their own buckets, so they never spend the feed's 240 an hour: 30 form downloads an hour per office (both
forms together) and 30 office-list requests an hour for the whole portal. A spent allowance is `403` with
`errors[0].code = "allowance_exceeded"`. They are counted after the token check, so a caller without the token spends
nothing. A request without the token is capped per source address like the feed's (403 `forbidden`), and nginx's edge limit for the API host still applies.

**ETag and 304.** Each form carries a strong `ETag`. Send it back as `If-None-Match` and an unchanged form answers
`304` with no body (and the `ETag`). The ETag changes exactly when a render could change: the template or its
post-processing changed (a renderer deploy), or the office's letterhead changed. It is computed without rendering, so
a `304` is cheap. Poll about once a day and replace your copy only on a `200`. `Cache-Control: private, no-cache`; the
file name is neutral (`patient-packet-blank.pdf`, `doctor-packet-blank.pdf`).

**What is in the blank.** The same layout, letterhead and existing field names as the packet the portal sends. The
office's own letterhead is printed as usual. Every value that is per case (name, dates, confirmation number, SSN,
employer and claim details on the doctor's return-to-work page) is an EMPTY text field instead of printed text, each
with a unique name. Text fields use a standard Helvetica, so any filler can draw any Latin text. No case data and no
signature image is ever in a blank.

**Errors and appearances.** The renderer sidecar is called on every request, including one that ends in a 304 (it supplies the version the ETag is built from), so a 5xx means retry later. The text fields carry no appearance stream (/AP) and NeedAppearances is false, so the filler must generate appearances; the blank forms' text fields use the standard Helvetica (/Helv), so any filler can draw any Latin text.

**Field names.** Dotted, as the sent packets: `packet.patient.<page>.<field>` and `packet.doctor.<page>.<field>`. The new
ones are `packet.patient.{adl,release,pregnancy,privacyack,complaints,ama3}.{patient_name,exam_date,account,dob,ssn,date_of_injury}`
(17 fields) and `packet.doctor.{hdr,fee,rtw}.*` (19 fields), for example `packet.doctor.fee.patient_name`,
`packet.doctor.rtw.employer_zip`. Every name of the sent packet is kept in the blank. The full list, pinned in CI so a
name cannot change or disappear unnoticed, is `tests/packet-render/field-names.txt` (one `template<TAB>name` per line).

### The sent patient packet with the DEU questionnaire (ADDED 2026-11-24)

**When.** A Panel QME appointment (a first evaluation or a re-evaluation) whose patient has NO applicant attorney (no
attorney link and no typed attorney email) gets a 14-page patient packet: the usual 12 pages, then the DWC Employee's
Disability Questionnaire (DEU form 100) as pages 13 and 14. Decided when the packet is generated; a packet already sent
is not re-sent if an attorney is added or removed later. Only new approvals get it.

**Same document entry.** It is still the Patient packet: `source = "packet"`, `kind = "Patient"`, the same file name
and the same object-key shape. Nothing in the feed tells the two apart; only the page count and the field names do.

**The blank is unchanged.** The DEU pages are never in the blank patient packet (`.../forms/patient-packet`).

**Field names: 32 on the two pages, all `packet.patient.deu1.*` or `packet.patient.deu2.*`.**

- 13 are ALWAYS fillable: `deu1.intl_address`, `deu1.nature_business`, `deu2.doctor_selected#from_list`,
  `deu2.doctor_selected#other`, `deu2.doctor_other`, `deu2.job_duties`, `deu2.disability`, `deu2.work_effect`,
  `deu2.prior_disability`, `deu2.prior_when`, `deu2.describe_disability`, `deu2.date`, `deu2.signature`.
- 19 are PRINTED WHEN KNOWN, FILLABLE WHEN EMPTY: `deu1.first_name`, `deu1.mi`, `deu1.last_name`, `deu1.ssn` (digits
  only), `deu1.street1`, `deu1.street2`, `deu1.city`, `deu1.state` (the state's name), `deu1.zip`, `deu1.dob`,
  `deu1.doi`, `deu1.employer`, `deu2.claim1` .. `deu2.claim5`, `deu2.doctor_name`, `deu2.exam_scheduled`. When the
  portal knows the value it is printed text and the field does NOT exist in the PDF; when it does not, an empty
  fillable field of exactly that name is there instead. So `deu1.mi`, `deu1.street2` and `deu2.claim2` .. `claim5` are
  usually fields: treat all 19 as optional.
- `deu2.doctor_selected#from_list` arrives already SELECTED (the doctor of a Panel QME came from the State's list); the
  patient can clear it.

**Value formats.** Dates `MM/DD/YYYY`. A cumulative injury is a range: the start date, a space, an EN DASH (U+2013),
a space, the end date. Several injuries are joined with `; `. The claim lines follow the injuries ordered by date of injury, then
by when they were entered; claim numbers are distinct, and the fifth line carries every claim after the fourth, joined
with `, `. The exam is `MM/DD/YYYY at h:mm AM`. Values are upper case except the doctor's name, which is the office's
letterhead text.

### Yes/No questions on doctor packet page 1 (ADDED 2026-12-04)

**Where.** Page 1 of the doctor packet, in a "History" table beside Vitals. They are in the emailed doctor packet AND
in the blank doctor packet (`.../forms/doctor-packet`), with the same names. They arrive unanswered. Doctor packets
already sent are not re-rendered; only packets generated after the release have them.

| Printed question | Field (one radio group each) |
| --- | --- |
| MRI done for this injury? | `packet.doctor.history.mri_done` |
| Surgery for this injury? | `packet.doctor.history.surgery` |
| Currently treating? | `packet.doctor.history.currently_treating` |
| Currently working? | `packet.doctor.history.currently_working` |

**Values.** Each group is a radio field (`/FT /Btn`, radio flag set) with `/Opt ["Yes", "No"]`, in that order. Its two
buttons' on-states are POSITIONS, not words: the Yes button is `/0` and the No button is `/1`, as on the existing page-1
groups (`packet.doctor.obs.limps_side` is `/Opt ["R", "L"]` with `/0` and `/1`). To answer Yes, set the field's `/V`
to `/0`, the Yes button's `/AS` to `/0` and the No button's `/AS` to `/Off`; for No, use `/1` and the other button. A
filler library that resolves through `/Opt` can pass "Yes" or "No". An answer can be cleared again (`/Off`).

**ETag.** The blank doctor packet's ETag changes once with this release (its template changed); replace your copy on
the next `200`. The blank patient packet is unchanged.

## Coordination

NOTE 2026-09-24: the two "provides" lists below predate the September thread and have NOT been
re-checked. The feed adds one item on the portal side: the `X-Feed-Token` value, out of band (section L).

Portal provides (pending): MinIO endpoint reachable from `192.168.101.35` over TLS; the
`case-tracker-documents` bucket; a scoped MinIO key (read-only on `case-evaluation-documents`,
read/write + delete on `case-tracker-documents`, out of band); the reconcile GET URL + auth.

Case Tracker provides (confirmed endpoints): intake `POST /api/intake/appointments`; doc-update
`POST /api/intake/appointments/{appointmentId}/documents` (bare array); health `GET /api/intake/health`;
base at deploy `https://192.168.101.35:7272/evaluators-api-service` (TLS required); the `X-Intake-Token`
out of band at deploy.

Agreed decisions (2026-07-23), all FINAL:

1. Documents are read IN PLACE from the shared portal MinIO - never copied app-to-app.
2. The portal guarantees retention: no purge, and soft-delete-only (blob retained) for appointment
   documents + packets. So Case Tracker does NOT need a copy-into-own-bucket safety net for the
   18-month re-eval window.
3. ~~Intake pushes immediately on approval (0 packets expected initially); packets/docs follow via the
   update feed.~~ SUPERSEDED 2026-07-30 -- the intake now waits for the packet set to settle and
   arrives once, with packets and accepted documents already in `documents`. See §H.
4. REVISED 2026-07-28: the portal re-pushes on ANY change to a published appointment, field edits
   included, so no periodic pull is needed for freshness. (Was: lifecycle-only, with field edits
   pulled. "Rejection+info-requested" was also dropped as impossible - both are reachable only
   pre-approval.) Excluded from the trigger: `Location`, `Doctor` and `AppointmentType` edits.
   REVISED AGAIN 2026-08-06: a finalized reschedule now produces TWO messages -- the original
   closing to `RescheduledNoBill` / `RescheduledLate`, and an intake for the replacement under a new
   `appointmentId`. Both halves re-push on later edits like any other appointment.
   **REVERSED 2026-09-24 (#927): "no periodic pull is needed" no longer holds.** Once the portal is
   internet-facing, delivery becomes a changes feed the Case Tracker polls, office by office from each
   office's cutover (section L). Until an office is cut over, and after a Return to push, the re-push
   described here is still how changes reach you, and it is still what the feed serves.
5. Reconcile GET returns the full appointment payload + documents (same shape as the push), now as a
   BACKSTOP for a dead-lettered push and for refreshing on case-open.
6. Ordering: `updatedAt` per appointment + per document; Case Tracker skips stale writes.
7. Re-eval linking: persisted `EvaluationKind` + `previousAppointmentId` (machine link) +
   `previousConfirmationNumber` (human aid). NO patient identifier is sent - patient identity and
   folder routing belong to CalMed + Case Tracker.
   ADDED 2026-08-06 -- RESCHEDULE linking is a SEPARATE pair, not an extension of this one:
   `rescheduledFromAppointmentId` + `rescheduledFromConfirmationNumber` on the replacement, and
   `supersededByAppointmentId` + `supersededReason` on the appointment it replaced. Kept apart
   because a re-evaluated appointment HAPPENED and is followed up, while a rescheduled one did NOT
   happen and is replaced - the same distinction `evaluationKind` was introduced to protect.
8. TLS required before real PHI flows. ~~Delivery fails fast (few attempts, then dead-letter) and raises
   an email alert + an admin dead-letter screen with retry, plus a manual push action.~~
   **REVISED 2026-09-24 (#917):** a failing push retries for 24 hours with an early-warning email, then
   dead-letters with a batched email; the dead-letter screen has per-row and per-office retry, plus the
   manual push action. See sections I and I2.
9. Reconcile GET is authenticated by a portal-issued static `X-Integration-Token`.
10. Go-live: only appointments approved after enablement push automatically; the manual push action
    covers anything earlier. `Location.FacilityId` must be populated first (blank on both production
    clinics today; the app already enforces it for new/edited locations).
11. Live testing held until Case Tracker deploys the endpoints to `.35`.

Agreed in the September thread (2026-09-15/16), ADDED 2026-09-24:

12. Retry: 24 hours from the first failure, waits of 5, 10 and 20 then 30 minutes, a drain every 5
    minutes, an early-warning and a dead-letter email, and a per-office bulk retry (#917; sections I, I2).
    A planned pause spends no attempts; the 24 hours covers an unplanned outage.
13. Refusals: an allowlist or edge refusal is `403`, never `401`, preferably not `429`, and answers
    rather than drops (section I3). Reconcile and attendance answer a bad token with `403` since #1068.
14. Your proxy answers `5xx`, not `4xx`, while your backend boots (8-15 seconds); the portal retries a
    `403` anyway (section I).
15. Pausing an office: under 96 hours without notice; longer needs telling your side first (section I4).
16. Delivery at cutover is a changes feed you poll once a minute per office: 200-row pages, its own
    `X-Feed-Token`, its own 240 requests an hour, the cursor as the acknowledgement, reported skips, and a
    per-office cutover with a Return to push rollback (#927; section L).
17. Reconcile on case-open is switched on as the backstop, whichever transport delivers. It shares the
    300 requests an hour with attendance; the feed has its own allowance (section F).
