# Windows KMDF + Virtual HID Framework (VHF) Reference Notes

## Why consider VHF vs `CreateSyntheticPointerDevice2`?
- **User-mode synthetic PTP (`CreateSyntheticPointerDevice2` with `PT_TOUCHPAD`)** requires Windows 11 24H2+/supported builds (verify export presence and `GetLastError()` on target Windows builds) and is subject to UIPI (cannot inject into elevated windows unless signed with `uiAccess=true` or running elevated).
- **Virtual HID Framework (VHF)** creates a genuine OS-recognized HID Precision Touchpad device visible system-wide, including lock screen, UAC prompts (if driver-level), and elevated apps, without requiring a per-process synthetic handle.

## Key Constraints
1. **KMDF-only (`VhfKm.lib`)**: There is **no** user-mode VHF library (`VhfUm.lib` does not exist). Microsoft requires a Kernel-Mode Driver Framework (KMDF) driver that calls `VhfCreate` / `VhfStart` / `VhfReadReportSubmit`.
2. **Driver Signing**:
   - **Development**: Requires Windows Test Signing (`bcdedit /set testsigning on`) and a self-signed test certificate installed in the Trusted Root / Trusted Publishers store.
   - **Production / Shipping**: Requires an EV Code Signing Certificate (or Trusted Signing eligibility as applicable) + Microsoft Hardware Dev Center / Partner Center **Attestation Signing** or **WHQL** (HLK) certification.
3. **Architecture Sketch**:
   ```
   [User-mode MMF Windows Daemon]
      |-- WH_MOUSE_LL / Raw Input hook (captures mouse deltas & middle-drag / gesture triggers)
      |-- IOCTL (DeviceIoControl) -> [KMDF + VHF Mini-Driver (VhfKm.lib)]
                                         |-- HID Report Descriptor (Usage Page 0x0D Digitizer, Usage 0x05 Touch Pad)
                                         |-- Input Report: Contact ID, Tip Switch, Confidence, X/Y, Scan Time, Contact Count
                                         |-- Feature Reports: Contact Count Maximum (0x55), Certification Status (0xC5), Input Mode (0x52)
                                         v
                                     [Windows PTP Stack / Precision Touchpad gestures]
   ```
4. **Minimal PTP HID Descriptor Requirements**:
   - Usage Page `0x0D` (Digitizers), Usage `0x05` (Touch Pad)
   - At least 1–5 logical Finger collections (`0x22`)
   - Confidence (`0x47`), Tip Switch (`0x42`), Contact Identifier (`0x51`), X/Y (`0x30`, `0x31`) with valid Logical & Physical min/max
   - Contact Count (`0x54`) and Scan Time (`0x56`)
   - Feature reports for Contact Count Maximum (`0x55`), Button Type (`0x59`), Input Mode (`0x52` — Windows switches from mouse to PTP mode), and Selective Reporting (`0x57`).
   - Optionally a valid 256-byte PTP THQA certification blob feature report (`0xC5`) so Windows treats the device identically to a certified Precision Touchpad.
