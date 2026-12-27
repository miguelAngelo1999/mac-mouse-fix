#pragma once

#include "Ioctl.h"

// HID 1.11 / Windows 11 High-Resolution Scroll + 5-Button + Relative X/Y +
// Horizontal AC Pan (Tilt) Virtual Mouse Report Descriptor.
//
// Report Layouts:
//   Input Report ID 1 (10 bytes total = MMF_MOUSE_INPUT_REPORT):
//     byte 0    : Report ID (0x01)
//     byte 1    : 5 buttons (L/R/M/X1/X2, bits 0..4) + 3 const padding bits
//     bytes 2..3: Relative X (int16, -32767..32767)
//     bytes 4..5: Relative Y (int16, -32767..32767)
//     bytes 6..7: Vertical Wheel (Usage 0x01/0x38, int16, -32767..32767)
//     bytes 8..9: Horizontal AC Pan (Usage 0x0C/0x0238, int16, -32767..32767)
//
//   Feature Report ID 2 (2 bytes total):
//     byte 0    : Report ID (0x02)
//     byte 1    : bits 0..1 = Vertical Wheel Resolution Multiplier (Logical 0..1, Physical 1..120)
//                 bits 2..3 = Horizontal AC Pan Resolution Multiplier (Logical 0..1, Physical 1..120)
//                 bits 4..7 = 4 const padding bits
//
// Per Microsoft "Enhanced Wheel Support in Windows":
//   Wrapping each Resolution Multiplier Feature item (Usage 0x48) in the same
//   Logical Collection as its corresponding scroll axis (Wheel 0x38 or AC Pan
//   0x0238) causes Windows mouhid.sys to write Feature Report ID 2 with
//   ResMultV=1, ResMultH=1 (payload 0x05), enabling 120x high-resolution mode
//   where 1 HID report unit = 120 / 120 = 1 raw WM_MOUSEWHEEL / WM_MOUSEHWHEEL unit
//   and all events arrive via hardware mouclass/RIT with LLMHF_INJECTED == 0.
static const UCHAR g_MmfMouseHidReportDescriptor[] = {
    0x05, 0x01,                    // Usage Page (Generic Desktop)
    0x09, 0x02,                    // Usage (Mouse)
    0xA1, 0x01,                    // Collection (Application)
    0x09, 0x01,                    //   Usage (Pointer)
    0xA1, 0x00,                    //   Collection (Physical)

    // ---- Input Report ID 1: 5 Buttons + 3-bit padding (byte 1) ----
    0x85, MMF_MOUSE_REPORT_ID_INPUT, //   Report ID (1)
    0x05, 0x09,                    //     Usage Page (Button)
    0x19, 0x01,                    //     Usage Minimum (Button 1 - Left)
    0x29, 0x05,                    //     Usage Maximum (Button 5 - X2/Forward)
    0x15, 0x00,                    //     Logical Minimum (0)
    0x25, 0x01,                    //     Logical Maximum (1)
    0x75, 0x01,                    //     Report Size (1)
    0x95, 0x05,                    //     Report Count (5)
    0x81, 0x02,                    //     Input (Data,Var,Abs)
    0x95, 0x03,                    //     Report Count (3) padding
    0x81, 0x03,                    //     Input (Const,Var,Abs)

    // ---- Input Report ID 1: Relative X and Y (bytes 2..5, int16) ----
    0x05, 0x01,                    //     Usage Page (Generic Desktop)
    0x09, 0x30,                    //     Usage (X)
    0x09, 0x31,                    //     Usage (Y)
    0x16, 0x01, 0x80,              //     Logical Minimum (-32767)
    0x26, 0xFF, 0x7F,              //     Logical Maximum (32767)
    0x75, 0x10,                    //     Report Size (16)
    0x95, 0x02,                    //     Report Count (2)
    0x81, 0x06,                    //     Input (Data,Var,Rel)

    // ---- Logical Collection: Vertical Wheel + Resolution Multiplier ----
    0xA1, 0x02,                    //     Collection (Logical)
    0x85, MMF_MOUSE_REPORT_ID_RES_MULT, // Report ID (2)
    0x05, 0x01,                    //       Usage Page (Generic Desktop)
    0x09, 0x48,                    //       Usage (Resolution Multiplier)
    0x15, 0x00,                    //       Logical Minimum (0)
    0x25, 0x01,                    //       Logical Maximum (1)
    0x35, 0x01,                    //       Physical Minimum (1)
    0x45, MMF_MOUSE_RES_MULT_PHYSICAL_MAX, // Physical Maximum (120 = 0x78)
    0x75, 0x02,                    //       Report Size (2)
    0x95, 0x01,                    //       Report Count (1)
    0xB1, 0x02,                    //       Feature (Data,Var,Abs) - bits 0..1 of Feature byte 1

    0x35, 0x00,                    //       Physical Minimum (0) - reset
    0x45, 0x00,                    //       Physical Maximum (0) - reset
    0x85, MMF_MOUSE_REPORT_ID_INPUT, //     Report ID (1)
    0x09, 0x38,                    //       Usage (Wheel)
    0x16, 0x01, 0x80,              //       Logical Minimum (-32767)
    0x26, 0xFF, 0x7F,              //       Logical Maximum (32767)
    0x75, 0x10,                    //       Report Size (16)
    0x95, 0x01,                    //       Report Count (1)
    0x81, 0x06,                    //       Input (Data,Var,Rel) - bytes 6..7 of Input report
    0xC0,                          //     End Collection (Logical)

    // ---- Logical Collection: Horizontal AC Pan + Resolution Multiplier ----
    0xA1, 0x02,                    //     Collection (Logical)
    0x85, MMF_MOUSE_REPORT_ID_RES_MULT, // Report ID (2)
    0x05, 0x01,                    //       Usage Page (Generic Desktop)
    0x09, 0x48,                    //       Usage (Resolution Multiplier)
    0x15, 0x00,                    //       Logical Minimum (0)
    0x25, 0x01,                    //       Logical Maximum (1)
    0x35, 0x01,                    //       Physical Minimum (1)
    0x45, MMF_MOUSE_RES_MULT_PHYSICAL_MAX, // Physical Maximum (120 = 0x78)
    0x75, 0x02,                    //       Report Size (2)
    0x95, 0x01,                    //       Report Count (1)
    0xB1, 0x02,                    //       Feature (Data,Var,Abs) - bits 2..3 of Feature byte 1
    0x75, 0x04,                    //       Report Size (4) padding
    0x95, 0x01,                    //       Report Count (1)
    0xB1, 0x03,                    //       Feature (Const,Var,Abs) - bits 4..7 of Feature byte 1

    0x35, 0x00,                    //       Physical Minimum (0) - reset
    0x45, 0x00,                    //       Physical Maximum (0) - reset
    0x85, MMF_MOUSE_REPORT_ID_INPUT, //     Report ID (1)
    0x05, 0x0C,                    //       Usage Page (Consumer)
    0x0A, 0x38, 0x02,              //       Usage (AC Pan 0x0238)
    0x16, 0x01, 0x80,              //       Logical Minimum (-32767)
    0x26, 0xFF, 0x7F,              //       Logical Maximum (32767)
    0x75, 0x10,                    //       Report Size (16)
    0x95, 0x01,                    //       Report Count (1)
    0x81, 0x06,                    //       Input (Data,Var,Rel) - bytes 8..9 of Input report
    0xC0,                          //     End Collection (Logical)

    0xC0,                          //   End Collection (Physical)
    0xC0                           // End Collection (Application)
};
