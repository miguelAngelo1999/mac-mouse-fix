#pragma once

#ifdef _KERNEL_MODE
#include <ntddk.h>
#else
#include <windows.h>
#include <winioctl.h>
#endif

// Device paths for user-mode QA harness / virtual mouse controller.
// Distinct from MmfVhfPtp (FILE_DEVICE 0x8042, \\.\MmfVhfPtp).
#define MMF_MOUSE_DOS_DEVICE_NAME     L"\\DosDevices\\MmfVhfMouse"
#define MMF_MOUSE_NT_DEVICE_NAME      L"\\Device\\MmfVhfMouse"
#define MMF_MOUSE_USER_PATH           L"\\\\.\\MmfVhfMouse"

// HID Report IDs
#define MMF_MOUSE_REPORT_ID_INPUT     0x01
#define MMF_MOUSE_REPORT_ID_RES_MULT  0x02

// Button bitmasks for MMF_MOUSE_INPUT_REPORT.Buttons
#define MMF_MOUSE_BTN_LEFT            0x01
#define MMF_MOUSE_BTN_RIGHT           0x02
#define MMF_MOUSE_BTN_MIDDLE          0x04
#define MMF_MOUSE_BTN_X1              0x08
#define MMF_MOUSE_BTN_X2              0x10
#define MMF_MOUSE_BTN_MASK            0x1F

// High-resolution wheel physical multiplier (120 counts = 1 standard WHEEL_DELTA notch,
// so each HID wheel count maps 1:1 to Windows raw WM_MOUSEWHEEL / WM_MOUSEHWHEEL delta).
#define MMF_MOUSE_RES_MULT_PHYSICAL_MAX 120

// Distinct custom device type (vhf-ptp uses 0x8042).
#define FILE_DEVICE_MMF_MOUSE         0x8043

#define IOCTL_MMF_MOUSE_SUBMIT_REPORT \
    CTL_CODE(FILE_DEVICE_MMF_MOUSE, 0x800, METHOD_BUFFERED, FILE_WRITE_ACCESS)

#define IOCTL_MMF_MOUSE_GET_STATE \
    CTL_CODE(FILE_DEVICE_MMF_MOUSE, 0x801, METHOD_BUFFERED, FILE_READ_ACCESS)

#define IOCTL_MMF_MOUSE_RESET \
    CTL_CODE(FILE_DEVICE_MMF_MOUSE, 0x802, METHOD_BUFFERED, FILE_WRITE_ACCESS)

#pragma pack(push, 1)

// 10-byte HID Input Report (Report ID 0x01).
// Matches g_MmfMouseHidReportDescriptor bit-for-bit.
typedef struct _MMF_MOUSE_INPUT_REPORT {
    UCHAR ReportId; // Must be MMF_MOUSE_REPORT_ID_INPUT (0x01)
    UCHAR Buttons;  // bit0=L, bit1=R, bit2=M, bit3=X1(Back), bit4=X2(Fwd), bits5..7=0
    SHORT RelX;     // Relative X movement (-32767..32767)
    SHORT RelY;     // Relative Y movement (-32767..32767)
    SHORT Wheel;    // Vertical wheel delta (-32767..32767); 1:1 raw WM_MOUSEWHEEL when ResMultV==1
    SHORT HWheel;   // Horizontal AC Pan delta (-32767..32767); 1:1 raw WM_MOUSEHWHEEL when ResMultH==1
} MMF_MOUSE_INPUT_REPORT, *PMMF_MOUSE_INPUT_REPORT;

// 16-byte driver diagnostic state returned by IOCTL_MMF_MOUSE_GET_STATE.
typedef struct _MMF_MOUSE_DRIVER_STATE {
    UCHAR ResMultV;         // Host-set Resolution Multiplier logical value for Vertical Wheel (0 or 1)
    UCHAR ResMultH;         // Host-set Resolution Multiplier logical value for Horizontal AC Pan (0 or 1)
    UCHAR ActiveButtons;    // Last submitted button mask (0x00..0x1F)
    UCHAR ResMultRawByte;   // Raw Feature Report ID 2 payload byte last written by host
    ULONG SubmittedReports; // Total successful VhfReadReportSubmit calls
    ULONG FailedReports;    // Total failed VhfReadReportSubmit calls
    ULONG ResetCount;       // Total neutral-release resets (IOCTL_RESET + cleanup + D0Exit)
} MMF_MOUSE_DRIVER_STATE, *PMMF_MOUSE_DRIVER_STATE;

#pragma pack(pop)
