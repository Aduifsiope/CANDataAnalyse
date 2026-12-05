# M22C Guangcheng GC USBCAN adapter

## Scope

- Add a separate provider for SDK device types 3 (USBCAN-I) and 4 (USBCAN-II).
- Ship the supplied x64 `ECanVci64.dll` and `CHUSBDLL64.dll` in `Devices/GC-USBCAN` without replacing other vendors' runtimes.
- Reuse the existing online device lifecycle and console. Expose Classic CAN only.
- Support bounded device probing, board information, standard/extended data and remote frames, channel configuration, receive, single transmit, stop, and retryable close.
- Report valid receive timestamps as 32-bit counters. Use 1 microsecond per tick for USBCAN-II (SDK type 4) and retain 0.1 ms for USBCAN-I (SDK type 3). Keep counter scope and reset semantics unknown. Do not claim a device timestamp for Tx.
- Keep periodic transmit disabled until controlled-bus capability and jitter verification.

## SDK provenance

- `assets/vendor/gc-usbcan/csharp-example-x64.zip`: SHA-256 `F19DE4A8F9FAFCF66332E899B5B49AA4241F6DC4286BCA530A1D36D3EB67927E`.
- `assets/vendor/gc-usbcan/sdk-dlls.zip`: SHA-256 `BFE2FCC9BEC9546155EF585658A6266738E94335D4F7C9EBBBBFE1B478A375B4`.
- `assets/vendor/gc-usbcan/sdk/ECanVci.h` and the English interface manual define the native ABI. The C# example uses device type 1, which conflicts with the SDK header and manual; use documented types 3 and 4 and verify with hardware.
- On the connected GCAN USBCAN-II (`VID_0C66`, `PID_000C`), `OpenDevice` accepted types 1-4, so the return status alone cannot identify the model. `ReadBoardInfo.can_Num` returned ASCII `'2'` (`0x32`) instead of numeric `2`; normalize ASCII 1/2 at the adapter boundary and require the board channel count to match the documented device type.

## Verification

1. Verify native struct sizes, offsets, exports, and x64 dependency loading.
2. Unit-test probing, model isolation, configuration, Rx/Tx conversion, invalid frame rejection, close/retry, and timestamps with a fake SDK.
3. Build and run automated tests; do not treat an absent device as hardware validation.
4. On a GC device, record model, serial, hardware/firmware/driver versions, both channel behavior, raw timestamp sequences, remote frames, disconnect behavior, and send/receive results. Repeat with both models where available.

## Hardware evidence on 2026-09-23

- Windows PnP reported a started `GCAN USBCAN Device` at `VID_0C66`, `PID_000C`, using `oem213.inf`.
- The supplied x64 libraries loaded, and the physical USBCAN-II was discovered as `gc-usbcan:4:0:GC221111441` with two channels and firmware `1.03`.
- The device opened, returned status, and closed successfully.
- CAN1 and CAN2 both configured at 500 kbit/s in listen-only mode, started, completed a receive poll, stopped, and closed without transmitting. Both polls returned zero frames because no bus traffic was available in this test.
- Type values 1-4 all returned `OpenDevice=1` for this unit; the adapter relies on board channel count plus documented type 3/4 rather than the open result alone.
- Still unverified: reception of actual bus frames and raw timestamp continuity, data/remote transmission, disconnect/reconnect, USBCAN-I hardware, and periodic jitter. These remain M22C acceptance gates.

## 2026-11-25 时间戳修正

- 实物 USBCAN-II 的 CAN2 历史记录中，两帧周期为 200 ms 的报文原始计数相差 196288。旧换算得 19.6288 秒，按每计数 1 微秒换算为 196.288 毫秒，与主机观测一致。
- 只修正适配器的计数单位；不修改原始计数、计数位宽或其他设备的时间基准。在线曲线、录制和响应判定使用在线会话的统一换算。已有结果和录制文件不重写。
