#pragma once

#ifdef _KERNEL_MODE
#include <ntddk.h>
#else
#include <windows.h>
#include <winioctl.h>
#endif

// Device interface path for user-mode bridge
#define MMF_PTP_DOS_DEVICE_NAME   L"\\DosDevices\\MmfVhfPtp"
#define MMF_PTP_NT_DEVICE_NAME    L"\\Device\\MmfVhfPtp"
#define MMF_PTP_USER_PATH         L"\\\\.\\MmfVhfPtp"

#define MMF_PTP_MAX_CONTACTS      5
#define MMF_PTP_LOGICAL_MAX_X     32000
#define MMF_PTP_LOGICAL_MAX_Y     32000
#define MMF_PTP_PHYSICAL_MAX_X    20000  // 2000 mm (unit cm, exponent -2: 20000 * 10^-2 cm, 16 counts/mm = 406.4 DPI)
#define MMF_PTP_PHYSICAL_MAX_Y    20000  // 2000 mm (unit cm, exponent -2: 20000 * 10^-2 cm, 16 counts/mm = 406.4 DPI)

#define MMF_PTP_REPORT_ID_INPUT       0x01
#define MMF_PTP_REPORT_ID_MAX_COUNT   0x02
#define MMF_PTP_REPORT_ID_INPUT_MODE  0x03
#define MMF_PTP_REPORT_ID_SELECTIVE   0x04
#define MMF_PTP_REPORT_ID_CERT        0x05

#define FILE_DEVICE_MMF_PTP 0x8042

#define IOCTL_MMF_PTP_SUBMIT_REPORT \
    CTL_CODE(FILE_DEVICE_MMF_PTP, 0x800, METHOD_BUFFERED, FILE_WRITE_ACCESS)

#define IOCTL_MMF_PTP_GET_STATE \
    CTL_CODE(FILE_DEVICE_MMF_PTP, 0x801, METHOD_BUFFERED, FILE_READ_ACCESS)

#pragma pack(push, 1)

typedef struct _MMF_PTP_CONTACT {
    UCHAR  Flags;      // bit 0: Confidence, bit 1: TipSwitch
    UCHAR  ContactId;  // 0..4
    USHORT X;          // 0..MMF_PTP_LOGICAL_MAX_X
    USHORT Y;          // 0..MMF_PTP_LOGICAL_MAX_Y
} MMF_PTP_CONTACT, *PMMF_PTP_CONTACT;

typedef struct _MMF_PTP_INPUT_REPORT {
    UCHAR           ReportId;                        // Must be MMF_PTP_REPORT_ID_INPUT (0x01)
    MMF_PTP_CONTACT Contacts[MMF_PTP_MAX_CONTACTS];  // 5 * 6 = 30 bytes
    USHORT          ScanTime;                        // 100 us ticks, wraps at 65535
    UCHAR           ContactCount;                    // Number of valid contacts in this frame
    UCHAR           Buttons;                         // bit 0: physical click button
} MMF_PTP_INPUT_REPORT, *PMMF_PTP_INPUT_REPORT;

typedef struct _MMF_PTP_DRIVER_STATE {
    UCHAR InputMode;          // 0x00 = mouse, 0x03 = Windows Precision Touchpad
    UCHAR SelectiveReporting; // bit 0: surface switch, bit 1: button switch
    ULONG SubmittedReports;
    ULONG FailedReports;
} MMF_PTP_DRIVER_STATE;

#pragma pack(pop)
