#pragma once

#include "Ioctl.h"

// Finger logical collection macro (6 bytes per contact):
//   byte 0: bit 0 = Confidence (0x47), bit 1 = Tip Switch (0x42), bits 2..7 = padding
//   byte 1: Contact Identifier (0x51)
//   byte 2..3: X (0x30) 0..32000 (2000 mm @ 16 counts/mm = 406.4 DPI, signed-16-bit safe)
//   byte 4..5: Y (0x31) 0..32000 (2000 mm @ 16 counts/mm = 406.4 DPI, signed-16-bit safe)
#define MMF_PTP_FINGER_COLLECTION \
    0x05, 0x0D,                    /* Usage Page (Digitizers) */ \
    0x09, 0x22,                    /* Usage (Finger) */ \
    0xA1, 0x02,                    /* Collection (Logical) */ \
    0x09, 0x47,                    /*   Usage (Confidence) */ \
    0x09, 0x42,                    /*   Usage (Tip Switch) */ \
    0x15, 0x00,                    /*   Logical Minimum (0) */ \
    0x25, 0x01,                    /*   Logical Maximum (1) */ \
    0x75, 0x01,                    /*   Report Size (1) */ \
    0x95, 0x02,                    /*   Report Count (2) */ \
    0x81, 0x02,                    /*   Input (Data,Var,Abs) */ \
    0x95, 0x06,                    /*   Report Count (6) padding */ \
    0x81, 0x03,                    /*   Input (Const,Var,Abs) */ \
    0x09, 0x51,                    /*   Usage (Contact Identifier) */ \
    0x15, 0x00,                    /*   Logical Minimum (0) */ \
    0x25, 0x0F,                    /*   Logical Maximum (15) */ \
    0x75, 0x08,                    /*   Report Size (8) */ \
    0x95, 0x01,                    /*   Report Count (1) */ \
    0x81, 0x02,                    /*   Input (Data,Var,Abs) */ \
    0x05, 0x01,                    /*   Usage Page (Generic Desktop) */ \
    0x09, 0x30,                    /*   Usage (X) */ \
    0x15, 0x00,                    /*   Logical Minimum (0) */ \
    0x26, 0x00, 0x7D,              /*   Logical Maximum (32000) - strictly <= 32767 signed-16-bit safe */ \
    0x35, 0x00,                    /*   Physical Minimum (0) */ \
    0x46, 0x20, 0x4E,              /*   Physical Maximum (20000 counts) */ \
    0x55, 0x0E,                    /*   Unit Exponent (-2): 20000 * 10^-2 cm = 200 cm = 2000 mm */ \
    0x65, 0x11,                    /*   Unit (SI Linear: cm length) */ \
    0x75, 0x10,                    /*   Report Size (16) */ \
    0x95, 0x01,                    /*   Report Count (1) */ \
    0x81, 0x02,                    /*   Input (Data,Var,Abs) */ \
    0x09, 0x31,                    /*   Usage (Y) */ \
    0x15, 0x00,                    /*   Logical Minimum (0) */ \
    0x26, 0x00, 0x7D,              /*   Logical Maximum (32000) - strictly <= 32767 signed-16-bit safe */ \
    0x35, 0x00,                    /*   Physical Minimum (0) */ \
    0x46, 0x20, 0x4E,              /*   Physical Maximum (20000 counts) */ \
    0x55, 0x0E,                    /*   Unit Exponent (-2): 20000 * 10^-2 cm = 200 cm = 2000 mm */ \
    0x65, 0x11,                    /*   Unit (SI Linear: cm length) */ \
    0x75, 0x10,                    /*   Report Size (16) */ \
    0x95, 0x01,                    /*   Report Count (1) */ \
    0x81, 0x02,                    /*   Input (Data,Var,Abs) */ \
    0x35, 0x00,                    /*   Physical Minimum (0) - reset */ \
    0x45, 0x00,                    /*   Physical Maximum (0) - reset */ \
    0x55, 0x00,                    /*   Unit Exponent (0) - reset */ \
    0x65, 0x00,                    /*   Unit (None) - reset so later items aren't cm */ \
    0xC0                           /* End Collection */

static const UCHAR g_MmfPtpHidReportDescriptor[] = {
    0x05, 0x0D,                    // Usage Page (Digitizers)
    0x09, 0x05,                    // Usage (Touch Pad)
    0xA1, 0x01,                    // Collection (Application)
    0x85, MMF_PTP_REPORT_ID_INPUT, //   Report ID (1)

    // 5 finger logical collections (30 bytes total)
    MMF_PTP_FINGER_COLLECTION,
    MMF_PTP_FINGER_COLLECTION,
    MMF_PTP_FINGER_COLLECTION,
    MMF_PTP_FINGER_COLLECTION,
    MMF_PTP_FINGER_COLLECTION,

    // Scan Time (2 bytes, 100 us units)
    0x05, 0x0D,                    //   Usage Page (Digitizers)
    0x09, 0x56,                    //   Usage (Scan Time)
    0x55, 0x0C,                    //   Unit Exponent (-4 -> 100 us)
    0x66, 0x01, 0x10,              //   Unit (Seconds)
    0x15, 0x00,                    //   Logical Minimum (0)
    0x27, 0xFF, 0xFF, 0x00, 0x00,  //   Logical Maximum (65535)
    0x35, 0x00,                    //   Physical Minimum (0)
    0x47, 0xFF, 0xFF, 0x00, 0x00,  //   Physical Maximum (65535)
    0x75, 0x10,                    //   Report Size (16)
    0x95, 0x01,                    //   Report Count (1)
    0x81, 0x02,                    //   Input (Data,Var,Abs)
    0x55, 0x00,                    //   Unit Exponent (0) - reset after Scan Time
    0x65, 0x00,                    //   Unit (None) - reset so later items aren't Seconds
    0x35, 0x00,                    //   Physical Minimum (0) - reset
    0x45, 0x00,                    //   Physical Maximum (0) - reset

    // Contact Count (1 byte)
    0x09, 0x54,                    //   Usage (Contact Count)
    0x15, 0x00,                    //   Logical Minimum (0)
    0x25, MMF_PTP_MAX_CONTACTS,    //   Logical Maximum (5)
    0x75, 0x08,                    //   Report Size (8)
    0x95, 0x01,                    //   Report Count (1)
    0x81, 0x02,                    //   Input (Data,Var,Abs)

    // Clickpad button (1 byte: bit 0 button, bits 1..7 padding)
    0x05, 0x09,                    //   Usage Page (Button)
    0x09, 0x01,                    //   Usage (Button 1)
    0x15, 0x00,                    //   Logical Minimum (0)
    0x25, 0x01,                    //   Logical Maximum (1)
    0x75, 0x01,                    //   Report Size (1)
    0x95, 0x01,                    //   Report Count (1)
    0x81, 0x02,                    //   Input (Data,Var,Abs)
    0x95, 0x07,                    //   Report Count (7) padding
    0x81, 0x03,                    //   Input (Const,Var,Abs)

    // Feature Report ID 2: Contact Count Maximum (0x55) + Button Type (0x59)
    0x85, MMF_PTP_REPORT_ID_MAX_COUNT,
    0x05, 0x0D,                    //   Usage Page (Digitizers)
    0x09, 0x55,                    //   Usage (Contact Count Maximum)
    0x15, 0x00,                    //   Logical Minimum (0)
    0x25, MMF_PTP_MAX_CONTACTS,    //   Logical Maximum (5)
    0x75, 0x04,                    //   Report Size (4)
    0x95, 0x01,                    //   Report Count (1)
    0xB1, 0x02,                    //   Feature (Data,Var,Abs)
    0x09, 0x59,                    //   Usage (Touch Pad Button Type)
    0x15, 0x00,                    //   Logical Minimum (0) - Clickpad
    0x25, 0x01,                    //   Logical Maximum (1)
    0x75, 0x04,                    //   Report Size (4)
    0x95, 0x01,                    //   Report Count (1)
    0xB1, 0x02,                    //   Feature (Data,Var,Abs)

    // Feature Report ID 3: Input Mode (0x52) - Windows writes 0x03 to enable PTP mode
    0x85, MMF_PTP_REPORT_ID_INPUT_MODE,
    0x05, 0x0D,                    //   Usage Page (Digitizers)
    0x09, 0x52,                    //   Usage (Input Mode)
    0x15, 0x00,                    //   Logical Minimum (0)
    0x25, 0x03,                    //   Logical Maximum (3)
    0x75, 0x08,                    //   Report Size (8)
    0x95, 0x01,                    //   Report Count (1)
    0xB1, 0x02,                    //   Feature (Data,Var,Abs)

    // Feature Report ID 4: Selective Reporting (0x57)
    0x85, MMF_PTP_REPORT_ID_SELECTIVE,
    0x05, 0x0D,                    //   Usage Page (Digitizers)
    0x09, 0x57,                    //   Usage (Surface Switch)
    0x09, 0x58,                    //   Usage (Button Switch)
    0x15, 0x00,                    //   Logical Minimum (0)
    0x25, 0x01,                    //   Logical Maximum (1)
    0x75, 0x01,                    //   Report Size (1)
    0x95, 0x02,                    //   Report Count (2)
    0xB1, 0x02,                    //   Feature (Data,Var,Abs)
    0x95, 0x06,                    //   Report Count (6) padding
    0xB1, 0x03,                    //   Feature (Const,Var,Abs)

    // Feature Report ID 5: 256-byte THQA Certification Status Blob (0xC5)
    0x85, MMF_PTP_REPORT_ID_CERT,
    0x06, 0x00, 0xFF,              //   Usage Page (Vendor Defined 0xFF00)
    0x09, 0xC5,                    //   Usage (0xC5 - PTP Certification Status)
    0x15, 0x00,                    //   Logical Minimum (0)
    0x26, 0xFF, 0x00,              //   Logical Maximum (255)
    0x75, 0x08,                    //   Report Size (8)
    0x96, 0x00, 0x01,              //   Report Count (256)
    0xB1, 0x02,                    //   Feature (Data,Var,Abs)

    0xC0                           // End Collection (Application)
};
