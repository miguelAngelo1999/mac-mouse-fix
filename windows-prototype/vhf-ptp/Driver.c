#include <ntddk.h>
#include <wdf.h>
#include <vhf.h>

#include "Ioctl.h"
#include "HidDescriptor.h"

typedef struct _DEVICE_CONTEXT {
    VHFHANDLE VhfHandle;
    UCHAR     InputMode;
    UCHAR     SelectiveReporting;
    LONG      SubmittedReports;
    LONG      FailedReports;
} DEVICE_CONTEXT, *PDEVICE_CONTEXT;

WDF_DECLARE_CONTEXT_TYPE_WITH_NAME(DEVICE_CONTEXT, GetDeviceContext)

DRIVER_INITIALIZE DriverEntry;
EVT_WDF_DRIVER_DEVICE_ADD MmfPtpEvtDeviceAdd;
EVT_WDF_DEVICE_PREPARE_HARDWARE MmfPtpEvtPrepareHardware;
EVT_WDF_DEVICE_RELEASE_HARDWARE MmfPtpEvtReleaseHardware;
EVT_WDF_IO_QUEUE_IO_DEVICE_CONTROL MmfPtpEvtIoDeviceControl;

EVT_VHF_ASYNC_OPERATION MmfPtpEvtVhfGetFeature;
EVT_VHF_ASYNC_OPERATION MmfPtpEvtVhfSetFeature;

// Standard PTP THQA 256-byte blob (Windows checks presence & report length)
static const UCHAR g_MmfPtpCertBlob[256] = {
    0xFC, 0x28, 0xFE, 0x84, 0x40, 0xCB, 0x9A, 0x87,
    0x0D, 0xBE, 0x57, 0x3C, 0xB6, 0x70, 0x09, 0x88,
    0x07, 0x97, 0x2D, 0x2B, 0xE3, 0x38, 0x34, 0xB6,
    0x6C, 0xED, 0xB0, 0xF7, 0xE5, 0x9C, 0xF6, 0xC2,
    0x2E, 0x84, 0x1B, 0xE8, 0xB4, 0x51, 0x78, 0x43,
    0x1F, 0x28, 0x4B, 0x7C, 0x2D, 0x53, 0xAF, 0xFC,
    0x47, 0x70, 0x1B, 0x59, 0x6F, 0x74, 0x43, 0xC4,
    0xF3, 0x47, 0x18, 0x53, 0x1A, 0xA2, 0xA1, 0x71,
    0xC7, 0x95, 0x0E, 0x31, 0x55, 0x21, 0xD3, 0xB5,
    0x1E, 0xE9, 0x0C, 0xBA, 0xEC, 0xB8, 0x89, 0x19,
    0x3E, 0xB3, 0xAF, 0x75, 0x81, 0x9D, 0x53, 0xB9,
    0x41, 0x57, 0xF4, 0x6D, 0x39, 0x25, 0x29, 0x7C,
    0x87, 0xD9, 0xB4, 0x98, 0x45, 0x7D, 0xA7, 0x26,
    0x9C, 0x65, 0x3B, 0x85, 0x68, 0x89, 0xD7, 0x3B,
    0xBD, 0xFF, 0x14, 0x67, 0xF2, 0x2B, 0xF0, 0x2A,
    0x41, 0x54, 0xF0, 0xFD, 0x2C, 0x66, 0x7C, 0xF8,
    0xC0, 0x8F, 0x33, 0x13, 0x03, 0xF1, 0xD3, 0xC1,
    0x0B, 0x89, 0xD9, 0x1B, 0x62, 0xCD, 0x51, 0xB7,
    0x80, 0xB8, 0xAF, 0x3A, 0x10, 0xC1, 0x8A, 0x5B,
    0xE8, 0x8A, 0x56, 0xF0, 0x8C, 0xAA, 0xFA, 0x35,
    0xE9, 0x42, 0xC4, 0xD8, 0x55, 0xC3, 0x38, 0xCC,
    0x2B, 0x53, 0x5C, 0x69, 0x52, 0xD5, 0xC8, 0x73,
    0x02, 0x38, 0x7C, 0x73, 0xB6, 0x41, 0xE7, 0xFF,
    0x05, 0xD8, 0x2B, 0x79, 0x9A, 0xE2, 0x34, 0x60,
    0x8F, 0xA3, 0x32, 0x1F, 0x09, 0x78, 0x62, 0xBC,
    0x80, 0xE3, 0x0F, 0xBD, 0x65, 0x20, 0x08, 0x13,
    0xC1, 0xE2, 0xEE, 0x53, 0x2D, 0x86, 0x7E, 0xA7,
    0x5A, 0xC5, 0xD3, 0x7D, 0x98, 0xBE, 0x31, 0x48,
    0x1F, 0xFB, 0xDA, 0xAF, 0xA2, 0xA8, 0x6A, 0x89,
    0xD6, 0xBF, 0xF2, 0xD3, 0x32, 0x2A, 0x9A, 0xE4,
    0xCF, 0x17, 0xB7, 0xB8, 0xF4, 0xE1, 0x33, 0x08,
    0x24, 0x8B, 0xC4, 0x43, 0xA5, 0xE5, 0x24, 0xC2
};

NTSTATUS
DriverEntry(
    _In_ PDRIVER_OBJECT  DriverObject,
    _In_ PUNICODE_STRING RegistryPath
)
{
    WDF_DRIVER_CONFIG config;
    WDF_DRIVER_CONFIG_INIT(&config, MmfPtpEvtDeviceAdd);
    return WdfDriverCreate(DriverObject, RegistryPath, WDF_NO_OBJECT_ATTRIBUTES, &config, WDF_NO_HANDLE);
}

NTSTATUS
MmfPtpEvtDeviceAdd(
    _In_    WDFDRIVER       Driver,
    _Inout_ PWDFDEVICE_INIT DeviceInit
)
{
    UNREFERENCED_PARAMETER(Driver);
    NTSTATUS status;
    WDF_OBJECT_ATTRIBUTES deviceAttributes;
    WDF_PNPPOWER_EVENT_CALLBACKS pnpCallbacks;
    WDF_IO_QUEUE_CONFIG queueConfig;
    WDFDEVICE device;
    PDEVICE_CONTEXT ctx;
    UNICODE_STRING symLink;

    WDF_PNPPOWER_EVENT_CALLBACKS_INIT(&pnpCallbacks);
    pnpCallbacks.EvtDevicePrepareHardware = MmfPtpEvtPrepareHardware;
    pnpCallbacks.EvtDeviceReleaseHardware = MmfPtpEvtReleaseHardware;
    WdfDeviceInitSetPnpPowerEventCallbacks(DeviceInit, &pnpCallbacks);

    WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&deviceAttributes, DEVICE_CONTEXT);
    status = WdfDeviceCreate(&DeviceInit, &deviceAttributes, &device);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    ctx = GetDeviceContext(device);
    ctx->VhfHandle = WDF_NO_HANDLE;
    ctx->InputMode = 0x03;          // Default to PTP mode
    ctx->SelectiveReporting = 0x03; // Surface + button enabled
    ctx->SubmittedReports = 0;
    ctx->FailedReports = 0;

    RtlInitUnicodeString(&symLink, MMF_PTP_DOS_DEVICE_NAME);
    status = WdfDeviceCreateSymbolicLink(device, &symLink);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    WDF_IO_QUEUE_CONFIG_INIT_DEFAULT_QUEUE(&queueConfig, WdfIoQueueDispatchSequential);
    queueConfig.EvtIoDeviceControl = MmfPtpEvtIoDeviceControl;
    status = WdfIoQueueCreate(device, &queueConfig, WDF_NO_OBJECT_ATTRIBUTES, WDF_NO_HANDLE);
    return status;
}

NTSTATUS
MmfPtpEvtPrepareHardware(
    _In_ WDFDEVICE    Device,
    _In_ WDFCMRESLIST ResourcesRaw,
    _In_ WDFCMRESLIST ResourcesTranslated
)
{
    UNREFERENCED_PARAMETER(ResourcesRaw);
    UNREFERENCED_PARAMETER(ResourcesTranslated);

    PDEVICE_CONTEXT ctx = GetDeviceContext(Device);
    VHF_CONFIG vhfConfig;
    NTSTATUS status;

    VHF_CONFIG_INIT(
        &vhfConfig,
        WdfDeviceWdmGetDeviceObject(Device),
        (USHORT)sizeof(g_MmfPtpHidReportDescriptor),
        (PUCHAR)g_MmfPtpHidReportDescriptor);

    vhfConfig.VendorID = 0x1209;   // pid.codes open-source VID
    vhfConfig.ProductID = 0x4D4D;  // "MM" Mac Mouse Fix Virtual PTP
    vhfConfig.VersionNumber = 0x0100;
    vhfConfig.VhfClientContext = ctx;
    vhfConfig.EvtVhfAsyncOperationGetFeature = MmfPtpEvtVhfGetFeature;
    vhfConfig.EvtVhfAsyncOperationSetFeature = MmfPtpEvtVhfSetFeature;

    status = VhfCreate(&vhfConfig, &ctx->VhfHandle);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    status = VhfStart(ctx->VhfHandle);
    if (!NT_SUCCESS(status)) {
        VhfDelete(ctx->VhfHandle, TRUE);
        ctx->VhfHandle = WDF_NO_HANDLE;
        return status;
    }

    return STATUS_SUCCESS;
}

NTSTATUS
MmfPtpEvtReleaseHardware(
    _In_ WDFDEVICE    Device,
    _In_ WDFCMRESLIST ResourcesTranslated
)
{
    UNREFERENCED_PARAMETER(ResourcesTranslated);
    PDEVICE_CONTEXT ctx = GetDeviceContext(Device);

    if (ctx->VhfHandle != WDF_NO_HANDLE) {
        VhfDelete(ctx->VhfHandle, TRUE);
        ctx->VhfHandle = WDF_NO_HANDLE;
    }
    return STATUS_SUCCESS;
}

VOID
MmfPtpEvtVhfGetFeature(
    _In_     PVOID           VhfClientContext,
    _In_     VHFOPERATIONHANDLE VhfOperationHandle,
    _In_opt_ PVOID           VhfOperationContext,
    _In_     PHID_XFER_PACKET HidTransferPacket
)
{
    UNREFERENCED_PARAMETER(VhfOperationContext);
    PDEVICE_CONTEXT ctx = (PDEVICE_CONTEXT)VhfClientContext;
    NTSTATUS status = STATUS_INVALID_PARAMETER;

    if (HidTransferPacket->reportBufferLen < 2) {
        VhfAsyncOperationComplete(VhfOperationHandle, STATUS_BUFFER_TOO_SMALL);
        return;
    }

    switch (HidTransferPacket->reportId) {
    case MMF_PTP_REPORT_ID_MAX_COUNT:
        HidTransferPacket->reportBuffer[0] = MMF_PTP_REPORT_ID_MAX_COUNT;
        // low nibble = max contacts (5), high nibble = button type (0 = clickpad)
        HidTransferPacket->reportBuffer[1] = MMF_PTP_MAX_CONTACTS & 0x0F;
        status = STATUS_SUCCESS;
        break;

    case MMF_PTP_REPORT_ID_INPUT_MODE:
        HidTransferPacket->reportBuffer[0] = MMF_PTP_REPORT_ID_INPUT_MODE;
        HidTransferPacket->reportBuffer[1] = ctx->InputMode;
        status = STATUS_SUCCESS;
        break;

    case MMF_PTP_REPORT_ID_SELECTIVE:
        HidTransferPacket->reportBuffer[0] = MMF_PTP_REPORT_ID_SELECTIVE;
        HidTransferPacket->reportBuffer[1] = ctx->SelectiveReporting;
        status = STATUS_SUCCESS;
        break;

    case MMF_PTP_REPORT_ID_CERT:
        if (HidTransferPacket->reportBufferLen >= 1 + sizeof(g_MmfPtpCertBlob)) {
            HidTransferPacket->reportBuffer[0] = MMF_PTP_REPORT_ID_CERT;
            RtlCopyMemory(&HidTransferPacket->reportBuffer[1], g_MmfPtpCertBlob, sizeof(g_MmfPtpCertBlob));
            status = STATUS_SUCCESS;
        } else {
            status = STATUS_BUFFER_TOO_SMALL;
        }
        break;

    default:
        status = STATUS_INVALID_PARAMETER;
        break;
    }

    VhfAsyncOperationComplete(VhfOperationHandle, status);
}

VOID
MmfPtpEvtVhfSetFeature(
    _In_     PVOID           VhfClientContext,
    _In_     VHFOPERATIONHANDLE VhfOperationHandle,
    _In_opt_ PVOID           VhfOperationContext,
    _In_     PHID_XFER_PACKET HidTransferPacket
)
{
    UNREFERENCED_PARAMETER(VhfOperationContext);
    PDEVICE_CONTEXT ctx = (PDEVICE_CONTEXT)VhfClientContext;
    NTSTATUS status = STATUS_INVALID_PARAMETER;

    if (HidTransferPacket->reportBufferLen < 2) {
        VhfAsyncOperationComplete(VhfOperationHandle, STATUS_BUFFER_TOO_SMALL);
        return;
    }

    switch (HidTransferPacket->reportId) {
    case MMF_PTP_REPORT_ID_INPUT_MODE:
        ctx->InputMode = HidTransferPacket->reportBuffer[1];
        status = STATUS_SUCCESS;
        break;

    case MMF_PTP_REPORT_ID_SELECTIVE:
        ctx->SelectiveReporting = HidTransferPacket->reportBuffer[1] & 0x03;
        status = STATUS_SUCCESS;
        break;

    default:
        status = STATUS_INVALID_PARAMETER;
        break;
    }

    VhfAsyncOperationComplete(VhfOperationHandle, status);
}

VOID
MmfPtpEvtIoDeviceControl(
    _In_ WDFQUEUE   Queue,
    _In_ WDFREQUEST Request,
    _In_ size_t     OutputBufferLength,
    _In_ size_t     InputBufferLength,
    _In_ ULONG      IoControlCode
)
{
    WDFDEVICE device = WdfIoQueueGetDevice(Queue);
    PDEVICE_CONTEXT ctx = GetDeviceContext(device);
    NTSTATUS status = STATUS_INVALID_DEVICE_REQUEST;
    size_t bytesReturned = 0;

    switch (IoControlCode) {
    case IOCTL_MMF_PTP_SUBMIT_REPORT: {
        PMMF_PTP_INPUT_REPORT report = NULL;
        HID_XFER_PACKET packet;

        if (InputBufferLength < sizeof(MMF_PTP_INPUT_REPORT)) {
            status = STATUS_BUFFER_TOO_SMALL;
            break;
        }

        status = WdfRequestRetrieveInputBuffer(Request, sizeof(MMF_PTP_INPUT_REPORT), (PVOID*)&report, NULL);
        if (!NT_SUCCESS(status)) {
            break;
        }

        if (ctx->VhfHandle == WDF_NO_HANDLE) {
            status = STATUS_DEVICE_NOT_READY;
            break;
        }

        report->ReportId = MMF_PTP_REPORT_ID_INPUT;

        packet.reportId = MMF_PTP_REPORT_ID_INPUT;
        packet.reportBuffer = (PUCHAR)report;
        packet.reportBufferLen = sizeof(MMF_PTP_INPUT_REPORT);

        status = VhfReadReportSubmit(ctx->VhfHandle, &packet);
        if (NT_SUCCESS(status)) {
            InterlockedIncrement(&ctx->SubmittedReports);
        } else {
            InterlockedIncrement(&ctx->FailedReports);
        }
        break;
    }

    case IOCTL_MMF_PTP_GET_STATE: {
        MMF_PTP_DRIVER_STATE* outState = NULL;
        if (OutputBufferLength < sizeof(MMF_PTP_DRIVER_STATE)) {
            status = STATUS_BUFFER_TOO_SMALL;
            break;
        }
        status = WdfRequestRetrieveOutputBuffer(Request, sizeof(MMF_PTP_DRIVER_STATE), (PVOID*)&outState, NULL);
        if (!NT_SUCCESS(status)) {
            break;
        }
        outState->InputMode = ctx->InputMode;
        outState->SelectiveReporting = ctx->SelectiveReporting;
        outState->SubmittedReports = (ULONG)ctx->SubmittedReports;
        outState->FailedReports = (ULONG)ctx->FailedReports;
        bytesReturned = sizeof(MMF_PTP_DRIVER_STATE);
        status = STATUS_SUCCESS;
        break;
    }

    default:
        status = STATUS_INVALID_DEVICE_REQUEST;
        break;
    }

    WdfRequestCompleteWithInformation(Request, status, bytesReturned);
}
