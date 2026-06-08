# Milestone 5 Signal Decoding Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Decode only user-selected DBC signals from a streaming CAN frame source into time/value arrays with missing-signal, decode-failure, and unknown-ID diagnostics.

**Architecture:** Extend the existing Classic CAN scalar decoder with DBC Motorola bit traversal. Add a stateful Core-only frame consumer that indexes the database and selected signals once, processes frames sequentially without retaining them, and returns immutable series and summary snapshots.

**Tech Stack:** .NET 8, C# 12, NUnit, existing Core DBC/domain models.

---

### Task 1: Motorola Classic CAN decoding

**Files:**
- Modify: `code/src/CanDataAnalyse.Core/Dbc/ClassicCanSignalDecoder.cs`
- Modify: `code/tests/CanDataAnalyse.Core.Tests/Dbc/ClassicCanSignalDecoderTests.cs`

- [ ] Add failing tests for Motorola single-byte, cross-byte, signed, and payload-overflow signals.
- [ ] Run the focused decoder tests and confirm the Motorola cases fail.
- [ ] Implement DBC sawtooth traversal: decrement within a byte and jump from bit 0 to bit 15.
- [ ] Apply existing sign extension, factor, and offset handling to the extracted raw value.
- [ ] Run focused and complete Core tests.

### Task 2: Time-series and diagnostic contracts

**Files:**
- Create: `code/src/CanDataAnalyse.Core/SignalDecoding/SignalTimeSeries.cs`
- Create: `code/src/CanDataAnalyse.Core/SignalDecoding/SignalDecodingSummary.cs`
- Create: `code/src/CanDataAnalyse.Core/SignalDecoding/SignalDecodingResult.cs`
- Test: `code/tests/CanDataAnalyse.Core.Tests/SignalDecoding/SelectedSignalFrameDecoderTests.cs`

- [ ] Add failing contract tests for immutable selected-signal metadata, timestamp/value arrays,
  unknown frame count, sorted unique unknown IDs, decode failures, and missing signals.
- [ ] Implement compact immutable result records that copy caller-owned collections.
- [ ] Run the focused contract tests.

### Task 3: Selected-signal streaming decoder

**Files:**
- Create: `code/src/CanDataAnalyse.Core/SignalDecoding/SelectedSignalFrameDecoder.cs`
- Test: `code/tests/CanDataAnalyse.Core.Tests/SignalDecoding/SelectedSignalFrameDecoderTests.cs`

- [ ] Add failing tests proving only selected signals are decoded and frame order is preserved.
- [ ] Add failing tests for ID plus frame-format matching and frames known to the DBC but unselected.
- [ ] Build message and selected-signal indexes once in the constructor.
- [ ] Process each frame without retaining it and append only successful finite physical values.
- [ ] Add failing tests for unresolved selections, short payloads, unsupported definitions, and missing signals.
- [ ] Count each attempted decode failure and return every zero-point selection in `MissingSignals`.
- [ ] Add failing tests for unknown frame occurrences and sorted unique unknown IDs.
- [ ] Implement unknown diagnostics and immutable `BuildResult` snapshots.
- [ ] Run focused and complete Core tests.

### Task 4: Real sample integration

**Files:**
- Create: `code/tests/CanDataAnalyse.Core.Tests/SignalDecoding/SignalDecodingIntegrationTests.cs`

- [ ] Parse `assets/temp.dbc`, select representative signed and unsigned signals from IDs present in
  `assets/temp.asc`, and feed the ASC parser directly into `SelectedSignalFrameDecoder.ProcessFrame`.
- [ ] Assert non-empty aligned timestamp/value arrays, finite values, missing-signal behavior, and
  unknown-ID diagnostics.
- [ ] Mark the full 205 MiB integration test explicit if needed for normal test speed.
- [ ] Run normal tests, explicit integration test, solution build, and `git diff --check`.

