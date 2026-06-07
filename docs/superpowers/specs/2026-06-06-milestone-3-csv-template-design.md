# Milestone 3 CSV Template Module Design

## 1. Goal

Milestone 3 delivers a configurable CSV template module and a usable WPF
template editor. The milestone is validated against the existing
`assets/temp.csv` sample only.

The implementation must:

- define a serializable CSV template model;
- save and load `.cantemplate.json` files;
- parse a configurable number of CSV rows into preview `CanFrame` values;
- report row-level and field-level preview diagnostics;
- provide a WPF editor for configuring, testing, and saving templates.

The design implements both single-column and multi-column Data mappings.
The existing GBK sample remains the primary real-file acceptance asset;
additional formats are covered with focused test fixtures.

## 2. Confirmed Scope

### 2.1 Supported sample

The current sample has these properties:

- file: `assets/temp.csv`;
- encoding: GBK;
- delimiter: comma;
- header rows: one;
- mapping mode: one-based column indexes;
- timestamp column: 3;
- CAN ID column: 4;
- frame format column: 5;
- frame kind column: 6;
- DLC column: 7;
- Data column: 8;
- direction column: 2;
- Data layout: one field containing space-separated hexadecimal bytes.

### 2.2 Explicitly deferred

The following capabilities remain outside this milestone:

- mapping columns by header name;
- Vector-specific CSV rules;
- automatic encoding detection;
- regular-expression extraction and expression rules;
- full-file streaming import, progress, and cancellation;
- integrating CSV parsing into curve generation.

Those concerns belong to later CSV compatibility work or milestone 4.

## 3. Architecture

The feature is divided between the Core project and the WPF App project.

### 3.1 Core responsibilities

`CanDataAnalyse.Core/CsvTemplates` owns:

- template configuration types;
- template validation;
- JSON persistence;
- CSV preview parsing;
- field conversion;
- preview result and diagnostic models.

Core has no dependency on WPF or file dialogs. Its public API accepts file
paths, template values, and preview limits, and returns data-only results.

### 3.2 App responsibilities

`CanDataAnalyse.App` owns:

- the CSV template editor window;
- file selection and save dialogs;
- binding editor values to a template;
- invoking preview parsing;
- rendering preview frames and diagnostics;
- presenting blocking errors.

The App must not duplicate parsing rules. All field interpretation and
validation are delegated to Core.

## 4. Template Model

The root `CsvTemplate` stores:

- `Name`;
- `Encoding`, limited to `Utf8` and `Gbk`;
- `Delimiter`;
- `HeaderRowCount`;
- `ColumnMappings`;
- `TimestampFormat`;
- `TimeUnit`;
- optional `TimestampPattern`;
- `CanIdFormat`;
- `DlcFormat`;
- `DataFormat`.

Column mappings use one-based indexes because that is how users identify CSV
columns in the editor. A template maps timestamp, CAN ID, DLC, optional
channel/direction/frame fields, and either one Data column or Data0 through
Data7 columns.

Template validation rejects:

- an empty name;
- an empty delimiter;
- negative header row counts;
- required column indexes below one;
- duplicate semantic mappings that would make the template ambiguous;
- unsupported enum values loaded from JSON.

The JSON serializer uses `System.Text.Json`, writes indented JSON, and uses
stable enum names rather than numeric enum values. Loading malformed JSON or
an invalid template returns a clear exception suitable for a blocking UI
message.

## 5. Preview Parsing

`CsvPreviewParser` accepts:

- a CSV file path;
- a validated `CsvTemplate`;
- a row limit of 100, 1000, or 5000.

It reads the configured encoding and skips the configured header rows. The
preview limit counts data rows, not header rows.

CSV fields are parsed with a structured CSV reader that respects quoted
fields and escaped delimiters. The implementation must not split rows with
plain `string.Split`.

### 5.1 Timestamp

The current format is `HH:mm:ss.fff.0`. The final dot-separated segment is
ignored, so `13:01:27.906.0` is interpreted as `13:01:27.906`.

Templates can also select relative numeric time, date-time text, time-only
text, or Unix timestamps. Numeric timestamps use a configurable seconds,
milliseconds, or microseconds unit. Text formats may supply an explicit .NET
format pattern.

The first successfully parsed frame establishes zero seconds. Later frames
store elapsed seconds relative to that timestamp. Duplicate timestamps are
valid. A timestamp earlier than the first valid timestamp remains parseable
and may produce a negative preview time; ordering diagnostics belong to
milestone 4.

### 5.2 CAN ID

CAN IDs are parsed using the configured hexadecimal or decimal mode.
Hexadecimal values may include a `0x` prefix. Values up to `0x7FF` produce
`CanFrameFormat.Standard`; larger valid Classic CAN values produce
`CanFrameFormat.Extended`.

If the optional frame-format field contains a recognized value such as
`标准帧`, it is used as the authoritative format. A conflict between the
declared format and numeric ID is a field error.

### 5.3 Frame kind

The current `数据帧` value produces `CanFrameKind.Data`. Remote and error frame
values are represented as preview failures in this milestone because the
existing `CanFrame` factory only creates data frames. Broader frame handling
is deferred to milestone 4.

### 5.4 DLC and Data

DLC accepts decimal or hexadecimal text, including `0x08`. It must be in the
Classic CAN range 0 through 8.

Single-column Data accepts both whitespace-separated and compact hexadecimal
bytes. Multi-column Data maps Data0 through Data7 independently. The parsed
byte count must equal DLC. Any invalid byte or length mismatch is reported
against the Data or DLC field and does not stop other rows from being parsed.

## 6. Preview Results and Diagnostics

`CsvPreviewResult` contains:

- total attempted data rows;
- successful row count;
- failed row count;
- successful preview rows;
- up to 20 detailed failures.

Each successful preview row contains:

- source line number;
- relative timestamp;
- CAN ID;
- frame format;
- frame kind;
- DLC;
- Data bytes;
- optional direction text.

Each failure contains:

- source line number;
- semantic field name;
- raw field value;
- human-readable reason;
- original row text.

Row failures are non-blocking. File access errors, unsupported encodings,
invalid templates, and unrecoverable CSV reader failures are blocking and are
reported to the App as exceptions.

## 7. WPF Template Editor

The editor is a separate `CsvTemplateEditorWindow` opened from the existing
`CSV 模板` toolbar command.

The window uses the approved two-column layout:

- left: template configuration;
- right top: CSV selection and preview controls;
- right center: parsed frame table;
- right bottom: diagnostic summary and detailed failures.

The toolbar provides New, Open Template, Copy Built-in Template, Save As, and
Save Template commands. The first milestone implementation may expose one
built-in read-only template for `assets/temp.csv`; editing it requires making
a copy.

Configuration changes never trigger parsing automatically. The user must
select a CSV and click `测试解析`. Preview row count is selected from 100,
1000, or 5000, defaulting to 100.

Saving validates the template configuration but does not require a successful
preview. Preview failures remain visible until another preview starts or the
selected CSV changes.

Blocking errors use a dialog. Preview row failures are displayed in the
diagnostic area and do not generate repeated dialogs.

## 8. Data Flow

1. The user opens the template editor.
2. The App loads a built-in or external template into editable state.
3. The user selects a CSV and chooses the preview row count.
4. The user clicks `测试解析`.
5. The App validates the editor state and creates a `CsvTemplate`.
6. Core reads the requested rows and parses each row independently.
7. Core returns successful frames and detailed failures.
8. The App replaces the preview table and diagnostic area with the result.
9. The user saves the validated template as `.cantemplate.json`.

## 9. Testing Strategy

NUnit tests in `CanDataAnalyse.Core.Tests` cover:

- valid and invalid template validation;
- JSON save/load round trips;
- GBK file reading;
- one-based column mapping;
- ignoring the final timestamp segment;
- first-valid-frame relative time normalization;
- hexadecimal CAN ID parsing;
- declared standard and extended frame formats;
- hexadecimal and decimal DLC parsing;
- space-separated Data bytes;
- DLC/Data length mismatch;
- field-level timestamp, ID, DLC, and Data diagnostics;
- failure detail limit of 20;
- parsing the first rows of `assets/temp.csv`.

WPF behavior is verified by building the solution and by a manual editor
smoke test:

1. open the editor from the main toolbar;
2. load the built-in current-sample template;
3. select `assets/temp.csv`;
4. preview 100 rows;
5. verify parsed columns and success/failure summary;
6. save and reopen a `.cantemplate.json` file.

## 10. Acceptance Criteria

Milestone 3 is accepted when:

- `assets/temp.csv` can be previewed using an explicit GBK template;
- timestamp `13:01:27.906.0` is displayed as millisecond-precision relative
  time with the trailing segment ignored;
- preview rows expose the expected `CanFrame` fields;
- invalid fields produce line and field-specific diagnostics;
- templates can be saved and loaded without losing configuration;
- the WPF template editor implements the approved two-column workflow;
- all Core NUnit tests pass;
- the full solution builds successfully.
