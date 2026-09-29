# ZLG USBCAN-II SDK

- Source archive: `CAN_lib-1.21.zip`
- SHA-256: `5CF5900CDB5CC0C4D304D9DCAD5F593268859112F9AA77D008FC88EC093FDAB6`
- API manual: `sdk-1.21/ZLGCAN_API_Manual_V1.21.pdf`
- Native API: `zlgcan.dll`, `zlgcan.h` version 1.21
- Target device type: `ZCAN_USBCAN2` (`4`)
- Application runtime: x64

The vendor archive is retained unchanged. The extracted PDF was renamed because the
ZIP entry name did not decode correctly with the Windows ZIP reader. Runtime files
are copied from `sdk-1.21/zlgcan_x64` into the adapter-specific output directory;
they must not be substituted for the CANalyst-II native library.

The archive does not install the USB device driver. Install the matching official
ZLG x64 driver/runtime package before hardware testing. The `zlgcan_x64` directory
contains a PE32 `CANDevCore.dll`, but device type `ZCAN_USBCAN2` is mapped directly
to the x64 `USBCAN.dll` by `kerneldlls/dll_cfg.ini`; the adapter intentionally does
not preload the unrelated PE32 component. Genuine native-load failures are reported
as stable `DriverUnavailable` diagnostics before device enumeration.

The SDK looks up `kerneldlls` by relative path. The application scopes and restores
the process working directory around the small set of native calls that load or
configure the runtime; it does not leave the application working directory changed.
