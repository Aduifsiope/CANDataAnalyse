# Milestone 12: Realtime Log Following Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use `superpowers:executing-plans` and TDD. Implement M12A, M12B, M12C, and M12D as separate reviewable batches. Do not commit implementation code before review passes.

**Goal:** Add quasi-realtime following for ASC/CSV log files that are being appended by another program, without connecting to CAN hardware or changing the existing offline generation workflow.

**Architecture:** Reuse the existing DBC, CSV template, frame parsing, signal decoding, and chart rendering pipeline. Add a small incremental tail-reading layer that reads only newly appended text, parses complete lines into `CanFrame` objects, appends decoded samples to the current generated series, and requests throttled chart refreshes.

**Tech Stack:** .NET 8, WPF, NUnit, existing Core/App projects, ScottPlot.WPF 5.1.58.

---

## Scope

M12 implements:

- Start following the currently selected ASC/CSV log.
- Initial parse of existing file content, then incremental parsing of appended content.
- Shared-read file access so external log software can continue writing.
- Start, pause, resume, stop, and "follow latest" behavior.
- Poll intervals: 100 ms, 200 ms, 500 ms, 1000 ms.
- Follow window options: 10 s, 30 s, 60 s, 5 min, full.
- Incomplete trailing line buffering.
- No task pile-up if the previous read/parse cycle is still running.
- Export PNG during following by briefly pausing chart refresh and resuming afterward.

M12 does not implement:

- CAN hardware connection or realtime CAN receive.
- Log file rollover to a new file.
- Automatic recovery if the file is truncated or overwritten.
- Changing DBC, selected signals, log path, or CSV template while keeping the same follow session alive.
- Project save/open.

## Branch And Versioning

- Finish and commit the outstanding M11 clickable legend-row fix before starting M12 implementation.
- Fast-forward merge accepted M11 into local `master`.
- Create branch: `codex/milestone-12-realtime-log-following`.
- Commit this plan first: `milestone 12: define realtime log following plan`.
- Implementation code remains uncommitted until review passes.
- Local Git only; do not push GitHub.

## File Structure

Core additions:

- Create `code/src/CanDataAnalyse.Core/LogParsing/IncrementalLogLineParseResult.cs`
  - Represents one incremental line parse result: data frame, skipped/ignored classification, or parse error.
- Create `code/src/CanDataAnalyse.Core/LogParsing/IIncrementalLogLineParser.cs`
  - Shared interface for parsing one complete log line without owning file IO.
- Create `code/src/CanDataAnalyse.Core/LogParsing/AscIncrementalLogLineParser.cs`
  - Extracts the current ASC line parsing logic from `AscLogFrameParser`.
- Create `code/src/CanDataAnalyse.Core/LogParsing/CsvIncrementalLogLineParser.cs`
  - Wraps `CsvFrameRowParser.Parse(...)` and current CSV classification rules.
- Create `code/src/CanDataAnalyse.Core/LogParsing/LogTailReader.cs`
  - Opens a file with `FileShare.ReadWrite | FileShare.Delete`, seeks to a known byte offset, reads new bytes, buffers incomplete trailing text, and returns complete lines.
- Create `code/src/CanDataAnalyse.Core/LogParsing/LogFollowRequest.cs`
  - File path, CSV template, poll interval, follow window.
- Create `code/src/CanDataAnalyse.Core/LogParsing/LogFollowStatus.cs`
  - `Stopped`, `InitialLoading`, `Following`, `Paused`, `WaitingForData`, `Canceled`, `Faulted`.
- Create `code/src/CanDataAnalyse.Core/LogParsing/LogFollowProgress.cs`
  - Status, total processed bytes, total lines, appended line count, appended frame count, message.
- Create `code/src/CanDataAnalyse.Core/Charting/LiveChartLogSeriesSession.cs`
  - Owns selected-signal decoder state and exposes updated `ChartSeriesSource` snapshots after appending frames.

App additions:

- Create `code/src/CanDataAnalyse.App/Workspace/LogFollowController.cs`
  - Coordinates start/pause/resume/stop, polling loop, stale workspace revision checks, and status exposed to the main window.
- Create `code/src/CanDataAnalyse.App/Workspace/LogFollowOptions.cs`
  - UI-facing poll interval and follow window settings.
- Modify `code/src/CanDataAnalyse.App/Workspace/MainWorkspaceController.cs`
  - Validate follow prerequisites.
  - Stop existing follow session when DBC/log/template/selection changes.
  - Expose current workspace revision for follow result staleness checks.
- Modify `code/src/CanDataAnalyse.App/MainWindow.xaml`
  - Add compact follow controls to the toolbar/status area: `开始跟随`, `暂停`, `继续`, `停止`, poll interval, window length, `继续跟随最新`.
- Modify `code/src/CanDataAnalyse.App/MainWindow.xaml.cs`
  - Wire follow controls, status text, cancellation, export coordination, and drag/open gating.
- Modify `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml.cs`
  - Add API to apply a follow-latest X window without resetting Y ranges.

Tests:

- Create `code/tests/CanDataAnalyse.Core.Tests/LogParsing/IncrementalLogLineParserTests.cs`.
- Create `code/tests/CanDataAnalyse.Core.Tests/LogParsing/LogTailReaderTests.cs`.
- Create `code/tests/CanDataAnalyse.Core.Tests/Charting/LiveChartLogSeriesSessionTests.cs`.
- Create `code/tests/CanDataAnalyse.App.Tests/Workspace/LogFollowControllerTests.cs`.
- Extend `code/tests/CanDataAnalyse.App.Tests/MainWindowLayoutTests.cs`.
- Extend `code/tests/CanDataAnalyse.App.Tests/Exporting/PngExportOptionsTests.cs` or chart export tests if export-pause behavior is testable at control level.

## M12A: Incremental Line Parsing

Acceptance:

- ASC and CSV batch parsers and incremental parsers classify the same complete line consistently.
- Incremental ASC supports the existing Vector ASC data-frame subset, remote frames, error frames, ignored header/comment lines, invalid frame lines, and non-finite timestamps.
- Incremental CSV requires a valid template and reuses `CsvFrameRowParser` for time, ID, DLC, format, frame kind, and data conversion.
- Relative time still uses first valid data frame as zero in each follow session.
- Incomplete lines are not sent to line parsers.

Tasks:

- [ ] Write failing tests in `IncrementalLogLineParserTests.cs`:
  - `Asc_incremental_parser_matches_batch_classification_for_data_remote_error_and_invalid_lines`
  - `Csv_incremental_parser_matches_batch_parser_for_template_rows`
  - `Incremental_parser_rejects_nan_and_infinity_timestamps`
- [ ] Extract ASC `ParseLine(...)` behavior into `AscIncrementalLogLineParser`.
- [ ] Update `AscLogFrameParser` to use `AscIncrementalLogLineParser` internally.
- [ ] Implement `CsvIncrementalLogLineParser` using `CsvFrameRowParser.Parse(...)`.
- [ ] Run:

```powershell
dotnet test code\tests\CanDataAnalyse.Core.Tests\CanDataAnalyse.Core.Tests.csproj --no-restore --filter "FullyQualifiedName~IncrementalLogLineParser|FullyQualifiedName~AscLogFrameParser|FullyQualifiedName~CsvLogFrameParser"
```

Expected: all selected tests pass.

Review gate:

```powershell
dotnet build code\CANDataAnalyse.sln --no-restore
git diff --check
```

## M12B: Tail Reader And Follow Loop

Acceptance:

- Log files are opened with shared read/write access.
- The initial phase parses existing file content once and records the byte offset.
- Follow polling reads only appended bytes after the last committed offset.
- If a read ends in a partial line, the partial text is buffered and not counted as an error.
- If the file length shrinks, following stops with a Chinese message that the log may have been replaced or overwritten.
- If a poll is still running, the next tick is skipped rather than queued.
- Temporary read failures do not clear existing chart data and show `等待新数据`.

Tasks:

- [ ] Write failing tests in `LogTailReaderTests.cs`:
  - `Reads_only_appended_complete_lines`
  - `Buffers_incomplete_trailing_line_until_next_append`
  - `Detects_file_truncation`
  - `Uses_shared_read_write_file_access`
- [ ] Implement `LogTailReader`.
- [ ] Write failing tests in `LogFollowControllerTests.cs`:
  - `Skips_poll_when_previous_poll_is_running`
  - `Pause_stops_polling_without_clearing_sources`
  - `Stop_cancels_polling_and_keeps_current_loaded_files`
- [ ] Implement `LogFollowController` polling lifecycle.
- [ ] Run:

```powershell
dotnet test code\tests\CanDataAnalyse.Core.Tests\CanDataAnalyse.Core.Tests.csproj --no-restore --filter "FullyQualifiedName~LogTailReader"
dotnet test code\tests\CanDataAnalyse.App.Tests\CanDataAnalyse.App.Tests.csproj --no-restore --filter "FullyQualifiedName~LogFollowController"
```

Expected: all selected tests pass.

Review gate:

```powershell
dotnet build code\CANDataAnalyse.sln --no-restore
git diff --check
```

## M12C: Live Decode, Append, And Follow-Latest Viewport

Acceptance:

- Start following validates: DBC loaded, log loaded, at least one selected signal, and CSV template match passed when log is CSV.
- Existing file content produces the same initial chart data as offline generation for the same DBC/log/template/selection.
- Appended frames add samples to existing selected signal series without clearing prior samples.
- Unknown IDs, remote frames, error frames, decode failures, skipped lines, and timestamp warnings update cumulative diagnostics.
- Default follow-latest window is 60 seconds.
- Window options are 10 s, 30 s, 60 s, 5 min, full.
- Manual pan/zoom disables auto-follow and displays `继续跟随最新`.
- Clicking `继续跟随最新` restores auto-follow to the selected latest window.
- Follow refreshes are throttled and do not rebuild original data more often than needed.

Tasks:

- [ ] Write failing tests in `LiveChartLogSeriesSessionTests.cs`:
  - `Initial_load_matches_offline_generation_sources`
  - `Append_frames_adds_samples_without_replacing_existing_samples`
  - `Append_updates_unknown_id_and_decode_failure_diagnostics`
  - `Csv_follow_requires_passed_template_match`
- [ ] Implement `LiveChartLogSeriesSession`.
- [ ] Add `ApplyFollowLatestWindow(...)` to `ChartWorkspaceControl` and controller if needed.
- [ ] Write UI/controller tests:
  - `Manual_pan_disables_auto_follow`
  - `Resume_follow_latest_restores_latest_window`
  - `Changing_signal_selection_requires_stopping_follow_session`
- [ ] Run:

```powershell
dotnet test code\tests\CanDataAnalyse.Core.Tests\CanDataAnalyse.Core.Tests.csproj --no-restore --filter "FullyQualifiedName~LiveChartLogSeriesSession"
dotnet test code\tests\CanDataAnalyse.App.Tests\CanDataAnalyse.App.Tests.csproj --no-restore --filter "FullyQualifiedName~LogFollowController|FullyQualifiedName~ChartWorkspace"
```

Expected: all selected tests pass.

Review gate:

```powershell
dotnet build code\CANDataAnalyse.sln --no-restore
git diff --check
```

## M12D: Main Window Integration And Export Coordination

Acceptance:

- Toolbar/status area exposes start, pause, resume, stop, poll interval, follow window, and `继续跟随最新`.
- `开始跟随` is disabled when prerequisites are not met.
- During following, opening DBC/log/template or changing selected signals prompts the user to stop following first; no stale follow task may write into a newer workspace.
- Stop following leaves the currently loaded DBC/log/template and current chart visible.
- Pause following keeps current chart visible and stops polling.
- Resume following continues from the last committed byte offset.
- Export PNG during following pauses chart refresh once, exports the current view, then resumes following if it was active.
- Existing offline `生成曲线` remains available when not following and keeps its previous behavior.
- Status area shows follow status, processed bytes, processed lines, appended frames, waiting state, and truncation/fault messages.

Tasks:

- [ ] Write failing tests in `MainWindowLayoutTests.cs`:
  - `Main_toolbar_contains_follow_controls`
  - `Follow_controls_are_disabled_until_prerequisites_are_met`
  - `Csv_follow_requires_template_match_passed`
- [ ] Implement WPF toolbar/status controls in `MainWindow.xaml`.
- [ ] Wire commands in `MainWindow.xaml.cs`.
- [ ] Add stale revision checks so old follow callbacks cannot update a replaced workspace.
- [ ] Add export coordination test if practical; otherwise cover via controller fake and manual verification.
- [ ] Run:

```powershell
dotnet test code\tests\CanDataAnalyse.App.Tests\CanDataAnalyse.App.Tests.csproj --no-restore --filter "FullyQualifiedName~MainWindowLayout|FullyQualifiedName~LogFollowController|FullyQualifiedName~Export"
```

Expected: all selected tests pass.

Review gate:

```powershell
dotnet build code\CANDataAnalyse.sln --no-restore
git diff --check
```

## Sample Data And Manual Verification

Add deterministic append simulation scripts:

- Create `scripts/following/write-asc-follow-sample.ps1`
  - Copies an initial ASC fixture to a temp output file, then appends lines every 200 ms.
- Create `scripts/following/write-csv-follow-sample.ps1`
  - Uses an existing valid CSV template and appends complete plus intentionally partial CSV lines.

Manual checks:

- Start following ASC, confirm initial curve appears, then appended data extends the curve.
- Start following CSV only after template match passes.
- Verify 100/200/500/1000 ms poll interval choices.
- Verify 10 s, 30 s, 60 s, 5 min, full follow windows.
- Verify manual pan/zoom pauses auto-follow and `继续跟随最新` resumes it.
- Verify pause, resume, and stop.
- Verify file no-growth displays `等待新数据` without popup.
- Verify partial line is not counted as an error until completed.
- Verify truncation stops following with a Chinese message.
- Verify PNG export during following succeeds and following continues afterward.
- Verify UI remains movable and responsive while following.

## Final Acceptance

Run after all batches pass their review gates:

```powershell
dotnet test D:\aTemporaryProject\CANDataAnalyse\code\CANDataAnalyse.sln --no-restore
dotnet build D:\aTemporaryProject\CANDataAnalyse\code\CANDataAnalyse.sln --no-restore
git diff --check
```

Manual acceptance uses the follow simulation scripts plus the existing `assets/chart-samples` DBC/ASC/CSV data.

## Open Risks

- Existing parsers currently own file IO; M12 must extract line parsing carefully so offline parsing behavior does not regress.
- Incremental decoding needs bounded refresh frequency. Appending samples is acceptable, but chart display arrays must still be generated from viewport-sized data.
- Realtime following of very long sessions can grow selected signal arrays over time. M12 keeps this behavior because selected decoded signal data is the product being analyzed; it does not store unselected frames.
- Windows file sharing behavior must be tested with a writer process, not only with closed files.

