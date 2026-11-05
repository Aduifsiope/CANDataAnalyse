# Protocol Test Case Authoring Specification (M24 / M25, FormatVersion 1)

> M26 scope change, 2026-11-04: protocol test execution will be online only, with parameter injection and live rule evaluation available together. Offline execution is retired. This guide documents the implemented V1 format and historical M24/M25 behavior, not a requirement to retain offline execution. See the [M26 online injection case design](m26-online-injection-case-design.md). The new format is not finalized; do not insert draft fields into V1 JSON.

Scope: shared cases for offline ASC/CSV replay and M25 online passive testing. This specifies the production editor and runner, not a new engine. AI-authored and manually authored cases use the same execution path. Online channels and run duration are run configuration, not extra case JSON fields.

## Contents

1. Workflow and required inputs
2. File structure and identity
3. Signals, comparisons, and validity
4. Triggers, debounce, and preconditions
5. Four assertion modes and retriggering
6. Named parameters and run overrides
7. Results, evidence, and current limits
8. Complete validated example
9. Independent boundary checks and deliverables

## 1. Workflow and required inputs

1. Obtain the actual DBC, protocol clauses, and log format. Do not infer signal definitions from screenshots.
2. Write a rule table: requirement source, trigger A, preconditions, target B, comparison and units, mode, durations, validity, and expected outcomes.
3. List ambiguities before generating rules. Do not invent requirements such as A remaining true throughout. Use documented product defaults only when appropriate, recording assumptions.
4. After review, generate `.cantest.json` and independent synthetic logs with manually defined expected outcomes.
5. Open, validate, and run in the production editor. Review instance evidence and original lines. Static inspection is not proof of execution.

## 2. File structure and identity

- UTF-8 JSON; BOM is allowed. Comments, trailing commas, duplicate keys, and unknown fields are rejected. Keys and enum codes are case-sensitive. Enums use the exact strings below, not integers or translated UI labels.
- Explicit semantic fields are recommended for review rather than relying on omitted defaults.

| Field | Type / default | Constraint and meaning |
| --- | --- | --- |
| `FormatVersion` | Required integer `1` | File format, not user version |
| `Id` | Required GUID string | Nonempty case identity |
| `Name` | String | Nonblank case name |
| `Description` | String, `""` | Requirement source and notes; no execution effect |
| `UserVersion` | String, `"1.0"` | Nonblank user-maintained version |
| `Dbc` | Object | Must be valid for execution; see below |
| `EvidenceBeforeMilliseconds` / `EvidenceAfterMilliseconds` | Number, `0` | Nonnegative ms; evidence context only, not assertion timing |
| `Parameters` | Array, `[]` | Named parameter definitions |
| `Rules` | Array, `[]` | At least one enabled rule for execution |

`Dbc`: `FileName` is the DBC filename; `Sha256` is the 64-digit hexadecimal SHA-256 of original file bytes. Optional `RelativePath` is relative to the case directory and cannot be absolute. Hashing a filename, parsed content, or normalized text does not establish the original file identity. Confirm binding again after DBC changes.

Rule fields:

| Field | Default / purpose |
| --- | --- |
| `Id`, `Name`, `Description`, `Enabled` | Required nonempty Id, unique among rules; nonblank name; empty description; Enabled defaults true |
| `Trigger`, `Target` | Bindable signal conditions, defined in section 3 |
| `TriggerMode` | Only `ConditionEntry` |
| `InitialCondition` | `RequireExitThenEntry` by default; alternative `TriggerIfAlreadyTrue` |
| `HoldMilliseconds` | Operand, defaults to `{ "Number": 0 }`; trigger debounce |
| `Preconditions` | Condition array, defaults `[]`; AND semantics |
| `AssertionMode` | Defaults `ImmediateState`; other modes in section 5 |
| `ContinuousMilliseconds` | Positive duration operand for ContinuousHold only |
| `ResponseMilliseconds` | Nonnegative duration operand for TimedResponse only |
| `ResponseSatisfaction`, `RetriggerPolicy` | String codes for TimedResponse only |

Omit inapplicable nullable mode fields or set them to `null`; do not retain fields copied from another mode. Case files contain no log input path, channel filter, direction filter, or run output directory field.

## 3. Signals, comparisons, and validity

### 3.1 Signal reference

Complete form: `{ "MessageId": 257, "Format": "Standard", "RequiredProtocol": null, "MessageName": "Status", "SignalName": "Voltage", "Unit": "V" }`.

- `MessageId` is a decimal JSON integer: hexadecimal `0x101` is `257`; JSON cannot contain `0x101`.
- `Format`: `Standard` / `Extended`; maximum IDs are 2047 / 536870911 respectively.
- `RequiredProtocol`: `null` / `ClassicCan` / `CanFd`, exactly matching the parsed DBC requirement. An unspecified compatibility binding uses `null`, not a protocol guessed from the log.
- Message name, signal name, unit, enum label, and raw code must match the actual DBC. A signal name alone is not a binding. Do not use VECTOR__INDEPENDENT_SIG_MSG signals.

### 3.2 Conditions and operands

A condition contains `Signal`, `Comparison`, `Value`, optional `UpperValue`, `Tolerance`, and `DataValidity`.

Exactly one operand form must be active. Omit unused properties or set them to null, without populating multiple forms:

- Fixed number: `{ "Number": 60 }`. Finite physical value `raw * factor + offset`, not raw bits.
- Parameter reference: `{ "Parameter": "MinimumVoltage" }`. Case-sensitive name, no formulas or recursive parameter references.
- Enum: `{ "Enumeration": { "RawValue": 1, "Name": "On" } }`. Match both DBC raw code and label; no physical scaling or invented entries.

| Comparison code | Decision for physical x | Value / UpperValue / Tolerance |
| --- | --- | --- |
| `Equal` | abs(x - expected) <= tolerance | Value; Tolerance defaults to numeric 0 and must be nonnegative |
| `NotEqual` | abs(x - expected) > tolerance | Same |
| `Greater` / `GreaterOrEqual` | x > / >= expected | Value only; no tolerance |
| `Less` / `LessOrEqual` | x < / <= expected | Value only; no tolerance |
| `Inside` | lower <= x <= upper | Value is lower, UpperValue is upper; no tolerance |
| `Outside` | x < lower or x > upper | Same; endpoints are not outside |

Equal bounds are valid; reversed bounds are rejected. Enums support only Equal / NotEqual using raw enum codes, without tolerance or interval comparisons.

### 3.3 Validity (not response deadline)

- `{ "Mode": "Automatic" }`: default; one valid DBC message cycle, or 100 ms if no valid cycle exists.
- `{ "Mode": "Manual", "ManualMilliseconds": 100 }`: nonnegative ms, within the TimeSpan range.
- Age = (evaluation time - sample time) * 1000 ms. Age exactly equal to validity is valid; greater age is expired.
- Manual 0 ms permits age zero only, not historical positive-age values. It means neither infinite validity nor automatic fallback.
- Every condition has independent validity. Missing, expired, or undecodable evidence is unknown, not true or false. Carry only prior valid evidence; no interpolation or future frames.
- Example: factor=2, offset=3, raw=5 means physical expected value 13. A B sample at 1 s with validity 100 ms is valid at 1.1 s and expired at 1.1001 s.

## 4. Triggers, debounce, and preconditions

1. Condition entry means valid false -> valid true, producing original t0. It is not every matching frame. Persistent true does not retrigger; unknown or expired evidence is not a definite exit.
2. `RequireExitThenEntry` (default): first valid true does not trigger; observe valid false before entry. `TriggerIfAlreadyTrue`: first valid true is t0, still subject to debounce and preconditions.
3. `HoldMilliseconds` defaults 0 ms and adds no implicit A hold. Explicit 20 ms requires A valid and true through the debounce interval. Confirmation does not move t0. An exit exactly when debounce becomes due can confirm the elapsed hold; earlier exit is a short pulse.
4. During nonzero debounce, check B from original t0 and retain qualifying responses, mismatches, and evidence gaps. Submit target outcomes only after A confirms. An early exit or unconfirmed candidate creates a candidate audit, not a fabricated B violation.
5. Freeze `Preconditions` at t0, using AND. All valid matches admit the instance. Any valid mismatch means NotApplicable, even if another entry is unknown. Without a definite mismatch, any unknown means Indeterminate. Later changes do not reevaluate admission.
6. After confirmation, ImmediateState, TimedResponse, and ContinuousHold do not require A to remain true. ContinuousConstraint explicitly checks B throughout A's true interval.
7. Decode a whole source frame before evaluation. Separate equal-timestamp frames retain source order; a later frame cannot retroactively supply immediate evidence. Offline execution does not filter channel/direction, but retains their metadata as evidence.

## 5. Four assertion modes and retriggering

| AssertionMode | Required mode fields | Check |
| --- | --- | --- |
| `ImmediateState` | None | Latest valid B at t0, including current frame: match passes, valid mismatch violates, unknown is indeterminate; no waiting for recovery |
| `TimedResponse` | ResponseMilliseconds, ResponseSatisfaction, RetriggerPolicy | New qualifying response in closed interval [t0, t0 + deadline]; deadline may be 0 |
| `ContinuousHold` | ContinuousMilliseconds > 0 | B throughout closed interval [t0, t0 + duration], including both endpoints; one bad value ends the instance as a violation |
| `ContinuousConstraint` | None | B valid and matching while A is valid and true; A's definite exit ends normally |

### 5.1 Timed response

- `ReceiveExpectedValue`: a real matching sample in the window suffices without a prior mismatch. A matching pre-trigger cache alone is not a response.
- `EnterExpectedValue`: requires a valid mismatch -> match transition. A still-valid pre-trigger mismatch can establish a baseline. Missing/expired baseline or repeated matches do not prove entry.
- Process all deadline-timestamp frames before deciding timeout. Complete observation through the deadline without a qualifying response violates. Gaps, input errors, or early EOF cannot fabricate definite timeout; the actual cause may make it indeterminate.
- `Independent` (recommended): every valid trigger gets its own window; one response may satisfy several pending instances.
- `IgnoreOverlap`: if an old wait exists, audit the new trigger as ignored; keep the original deadline.
- `Restart`: start from new t0, mark old pending wait Replaced, and leave already final outcomes unchanged.
- **Nonzero debounce supports Independent only**; the other two combinations are rejected before execution. A new trigger with inapplicable/unknown preconditions does not replace an old wait.

### 5.2 Continuous checks

- Continuous hold includes its endpoint: a bad sample exactly there violates. Process all source frames at that timestamp before passing.
- Carry values between samples only within validity. Gaps are indeterminate, not interpolated success. Recovery cannot erase a final outcome.
- Constraint: A exits and B becomes bad in one frame -> normal exit; B was already bad in an earlier frame -> preserve violation.
- Normal EOF before response/hold deadline -> indeterminate. Constraint may produce a finite observed-range pass, not proof about the future. User cancellation marks pending instances Canceled while preserving final results.

## 6. Named parameters and run overrides

A parameter contains `Name`, `Type`, `DefaultValue`, `Unit`, optional `Minimum` / `Maximum` / `EnumSignal`, and `Description`.

| Type | Unit and binding | Defaults and ranges |
| --- | --- | --- |
| `Number` | Exact unit of the referenced signal, including case or empty unit | Fixed Number; optional finite inclusive bounds |
| `Duration` | Unit must be `ms` | Nonnegative Number; each consuming field additionally checks positivity and precision |
| `DbcEnum` | Full EnumSignal reference, Unit must be empty | Fixed Enumeration; omit Minimum / Maximum |

Names are unique and case-sensitive. DefaultValue cannot reference another parameter. Numeric parameters apply only to matching-unit numeric fields, duration parameters to durations, and enum parameters to the same bound signal.

Checked run overrides affect this run only; unchecked fields use defaults. Defaults and overrides must each be valid; an override cannot hide an invalid default. Record final values and sources without changing case defaults or the case snapshot hash.

## 7. Results, evidence, and current limits

- `Pass`: adequate matching evidence. `Violation`: valid evidence contradicts the requirement. `Indeterminate`: missing, expired, or otherwise insufficient evidence. `NotApplicable`: definite precondition mismatch.
- `Canceled`: pending at user stop. `Replaced`: an old wait replaced by restart. NotTriggered is a rule state, not a pass.
- Candidate audits are separate from target assertions: ShortPulse, HoldIndeterminate, HoldCanceled, and OverlapIgnored must not masquerade as target pass/violation.
- Distinguish t0, debounce confirmation, deadline, observation, sample time, and age. Preserve source filename/lines, run ID, rule ID, and parameter sources.
- Source case byte SHA-256 and execution snapshot hash are separate. BOM, formatting, and line endings can make them different.
- Default case directory: `ProtocolTests\Cases` beneath the executable. Existing cases keep their path. Result directories are separate.
- Limits: 512 enabled rules, 4096 enabled conditions including triggers/targets/preconditions, 1024 unique signals, and 1024 pending instances/candidates. Exceeding limits fails explicitly rather than silently truncating.
- Online testing freezes one already running channel and evaluates only its Rx frames; offline replay still does not filter channel/direction. The default no-frame timeout is 5 seconds. PC monotonic time monitors health, not device-time business deadlines. Tests do not create or stop transmission tasks.
- After stopping, Curves and Frame Evidence verifies saved raw records and opens curves, frames and real line locations, independently of live display caches and without rerunning rules. Online context defaults to 5 seconds on each side, is configurable and reports unavailable ranges. Manual recordings are reviewed only through their frozen byte prefixes.
- Reopened JSON results still need corresponding raw files. Locate missing recording folders/DBC/templates and verify hashes. New runs save DBC and CSV template snapshots; older runs require matching versions, not merely matching filenames.
- One interactive review supports 100,000 raw frames and 1,000,000 related samples. Larger requests fail explicitly, without decimation or silent loss of core evidence. Raw context includes other channels/Tx; only the selected online channel's Rx enters decoding. Unaligned activity retains original sequence and unknown time.
- Independently select Excel/PDF from saved or reopened results; unselected formats are not generated. Report language is independently Chinese/English without switching the UI or translating user/DBC text. Passed assertions default to summaries/references and expand only when selected; violations/indeterminate assertions expand by default.
- Every export creates a new directory, adding a suffix on conflict. Cancellation/failure never overwrites previous results/reports. Start, end, save and export times are separate; absent legacy metadata is marked not recorded, never guessed. Reports reference raw files and do not package logs.
- Excel separates summaries, rules/conditions, parameters, assertions, statistics, references and expanded data. Row overflow continues on another sheet; numbers exceeding 15-digit precision are exact text. Very long PDF evidence may use labeled separate views within 250 ms of trigger/decision/deadline, never joining gaps or omitting full ranges/references. PDF is limited to 10000 pages; overflow is rejected, not silently truncated.
- Unsupported: every-matching-sample triggers, arbitrary expressions/scripts, active CAN stimulation, and nonzero debounce with IgnoreOverlap/Restart. No one-click raw-evidence package is generated.

## 8. Complete validated example

Synthetic teaching requirement, not customer protocol: after Request changes 0 -> 1, receive Voltage >= 60 V within 100 ms. No preconditions or debounce; independent windows.

### 8.1 `example.dbc`

Save the code block as UTF-8 **without BOM, with LF endings and a final newline**. The JSON digest matches these exact bytes. Any byte change requires recalculation and binding confirmation.

```dbc
BO_ 256 Control: 8 ECU
 SG_ Request : 0|8@1+ (1,0) [0|1] "" ECU
BO_ 257 Status: 8 ECU
 SG_ Voltage : 0|16@1+ (0.1,0) [0|6553.5] "V" ECU
```

### 8.2 `example.cantest.json`

```json
{
  "FormatVersion": 1,
  "Id": "ce455c6b-9195-41f5-8782-c12f13bcf503",
  "Name": "Request voltage response",
  "Description": "Synthetic authoring example, not a customer requirement",
  "UserVersion": "1.0",
  "Dbc": {
    "FileName": "example.dbc",
    "Sha256": "e8cf2dce15ac078e35dea384978705737ebc9949cb5d52412e2e7ec47631a2c9",
    "RelativePath": "example.dbc"
  },
  "EvidenceBeforeMilliseconds": 10,
  "EvidenceAfterMilliseconds": 10,
  "Parameters": [
    {
      "Name": "MinimumVoltage",
      "Type": "Number",
      "DefaultValue": { "Number": 60 },
      "Unit": "V",
      "Minimum": 0,
      "Maximum": 100,
      "Description": "Required physical voltage"
    },
    {
      "Name": "ResponseMs",
      "Type": "Duration",
      "DefaultValue": { "Number": 100 },
      "Unit": "ms",
      "Minimum": 0,
      "Maximum": 500,
      "Description": "Response deadline from original t0"
    }
  ],
  "Rules": [
    {
      "Id": "5b41bb0f-cd4a-44d5-8bae-cf79bd5bbc89",
      "Name": "Request to voltage within 100 ms",
      "Description": "Receive a new matching sample, including the endpoint",
      "Enabled": true,
      "Trigger": {
        "Signal": { "MessageId": 256, "Format": "Standard", "RequiredProtocol": null, "MessageName": "Control", "SignalName": "Request", "Unit": "" },
        "Comparison": "Equal",
        "Value": { "Number": 1 },
        "Tolerance": { "Number": 0 },
        "DataValidity": { "Mode": "Automatic" }
      },
      "TriggerMode": "ConditionEntry",
      "InitialCondition": "RequireExitThenEntry",
      "HoldMilliseconds": { "Number": 0 },
      "Preconditions": [],
      "Target": {
        "Signal": { "MessageId": 257, "Format": "Standard", "RequiredProtocol": null, "MessageName": "Status", "SignalName": "Voltage", "Unit": "V" },
        "Comparison": "GreaterOrEqual",
        "Value": { "Parameter": "MinimumVoltage" },
        "Tolerance": { "Number": 0 },
        "DataValidity": { "Mode": "Automatic" }
      },
      "AssertionMode": "TimedResponse",
      "ResponseMilliseconds": { "Parameter": "ResponseMs" },
      "ResponseSatisfaction": "ReceiveExpectedValue",
      "RetriggerPolicy": "Independent"
    }
  ]
}
```

### 8.3 `example.asc` and expected outcomes

```asc
date Wed Oct 28 10:00:00.000 2026
base hex timestamps absolute
internal events logged
0.000000 1 100 Rx d 8 00 00 00 00 00 00 00 00
0.000000 1 101 Rx d 8 57 02 00 00 00 00 00 00
0.010000 1 100 Rx d 8 01 00 00 00 00 00 00 00
0.090000 1 101 Rx d 8 57 02 00 00 00 00 00 00
0.110000 1 101 Rx d 8 58 02 00 00 00 00 00 00
```

Expected: one trigger, one pass, no violation; t0 = 0.01 s, deadline = 0.11 s, response = 100 ms, physical voltage = 60 V (little-endian raw 600). Trigger source line 6, target line 8. No DBC cycle exists, so automatic validity is 100 ms. Moving the last frame to 0.110001 s must produce a timeout violation, not a pass.

## 9. Independent boundary checks and deliverables

- Per rule: pass, valid mismatch, missing/expired data, and no trigger. Write expectations before execution; never edit them merely to match the software.
- Per threshold: equal, just below, just above. Per interval: both endpoints, inside/outside, equal bounds, and reversed-bound rejection.
- Per time field: zero when allowed, exact endpoint, just after. Manual 0 ms: same frame, later equal-timestamp frame, and positive age.
- Debounce: short pulse, exact completion, early response/mismatch/gap, and two independent triggers. Distinguish confirmation from t0.
- Continuous checks: bad start, middle, endpoint, later bad frame at the same endpoint timestamp, early EOF, cancellation, and recovery not reversing final outcomes.
- Constraint: same-frame A exit/B mismatch versus earlier-frame B mismatch. Timed response: both satisfaction modes and all three supported retrigger policies.
- Deliver case, DBC identity, requirement mapping, parameter notes, assumptions/unsupported combinations, synthetic logs, manual expectations, actual result directories, and differences. Example success is not customer protocol acceptance.
