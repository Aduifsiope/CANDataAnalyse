# M22B ZLG USB CAN adapter implementation

## SDK baseline

- Vendor archive: `assets/vendor/zlg-usbcan-ii/CAN_lib-1.21.zip`
- SHA-256: `5CF5900CDB5CC0C4D304D9DCAD5F593268859112F9AA77D008FC88EC093FDAB6`
- API: ZLGCAN 1.21, `zlgcan.dll`
- Process architecture: x64
- Supported device types: `ZCAN_USBCAN2` (`4`) and `ZCAN_USBCANFD_200U` (`41`)
- Controlled-hardware target: `USBCANFD-200U` (`VID_3068`, `PID_0009`)
- Runtime dependencies: the vendor `kerneldlls` tree remains adjacent to `zlgcan.dll`

The supplied archive does not install the USB driver. It also contains a PE32
`CANDevCore.dll` inside the `zlgcan_x64` tree, but `dll_cfg.ini` maps
`ZCAN_USBCAN2` directly to the x64 `USBCAN.dll` and `ZCAN_USBCANFD_200U` to
the x64 `USBCANFD.dll`; preloading `CANDevCore.dll` would
therefore create a false `BadImageFormatException` in the x64 application. The
adapter preloads only the two mapped x64 components and converts genuine
native-load failures into stable `DriverUnavailable` diagnostics.

This adapter does not load or substitute CANalyst-II's `ControlCAN.dll`. Both
providers are registered through `ICanDeviceProvider`, and the application chooses
the provider from the selected device descriptor.

## Verified from the SDK package

- Two channels; M22B exposes Classic CAN only even on the CAN FD capable 200U.
- Normal and listen-only channel modes.
- USBCAN-II fixed bitrates: 10, 20, 50, 100, 125, 250, 500, 800, and 1000 kbit/s.
- USBCANFD-200U Classic arbitration bitrates: 50, 100, 125, 250, 500, 800,
  and 1000 kbit/s.
- USBCAN-II uses `n/baud_rate` and `can_type=0`; USBCANFD-200U uses
  `n/canfd_abit_baud_rate` and `can_type=1`. The latter is required even when the
  application intentionally consumes only Classic CAN frames.
- `ZCAN_Receive_Data.timestamp` is an unsigned 64-bit value documented in microseconds.
- The Classic CAN transmit API does not return a device timestamp.
- Standard, extended, data, and remote frame flags use the `can_id` bit layout from
  `canframe.h`.
- `ZCAN_IsDeviceOnLine` returns `STATUS_ONLINE` (`2`) for an online USB device;
  `STATUS_OK` (`1`) is not an online indication.
- `ZCAN_Receive` returns the actual frame count and `ZCAN_CloseDevice` uses
  `STATUS_OK`/`STATUS_ERR`.

The vendor runtime resolves `kerneldlls` through a relative path. The adapter changes
the process working directory only around SDK loading, device opening, and channel
configuration, serializes those short operations, and restores the original directory
before returning. Continuous receive and transmit do not change the process directory.

## Deliberately unverified until controlled hardware testing

- Whether CAN1 and CAN2 share one timestamp counter.
- Timestamp reset behavior after channel reset, device reopen, and power cycle.
- Timestamp accuracy and jitter; 1 microsecond is only the declared resolution.
- Software periodic-transmit jitter and minimum safe period.
- Standard-only and extended-only acceptance-filter behavior.

The adapter reports unknown timestamp scope and reset behavior. Periodic transmission
keeps `VerifiedMaximumJitter = null`, so the UI cannot enable a capability that has not
been measured. Unverified frame-format filters are rejected rather than silently
falling back to accept-all.

## Implementation slices

1. Bind and validate the x64 StdCall ABI from the supplied headers.
2. Probe device indexes, read version information, and preserve device ownership.
3. Configure and independently start/stop CAN1 and CAN2.
4. Continuously receive frames with their original per-frame device timestamp.
5. Send Classic CAN data and remote frames without inventing a device send timestamp.
6. Register the provider beside CANalyst-II without brand checks in the workspace.
7. Cover the native boundary and lifecycle with a fake API, then run gated hardware
   tests and controlled-bus timestamp/pressure acceptance.

The connected USBCANFD-200U has passed gated enumeration, model/type verification,
open, device-info read, 500 kbit/s listen-only channel initialization/start/stop, and
close. Controlled-bus receive, transmit, timestamp-domain, and pressure acceptance
remain separate required evidence.
