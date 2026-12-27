#include <ntddk.h>
#pragma warning(push)
#pragma warning(disable: 4324)
#include <wdf.h>
#pragma warning(pop)
#include <wdmsec.h>
#include <vhf.h>

#include "Ioctl.h"
#include "HidDescriptor.h"

// Compile-time layout assertions to guarantee binary ABI parity with C# P/Invoke.
C_ASSERT(sizeof(MMF_MOUSE_INPUT_REPORT) == 10);
C_ASSERT(sizeof(MMF_MOUSE_DRIVER_STATE) == 16);

typedef struct _DEVICE_CONTEXT {
    VHFHANDLE   VhfHandle;
    WDFSPINLOCK Lock;
    UCHAR       ResMultV;
    UCHAR       ResMultH;
    UCHAR       ResMultRawByte;
    UCHAR       ActiveButtons;
    LONG        SubmittedReports;
    LONG        FailedReports;
    LONG        ResetCount;
} DEVICE_CONTEXT, *PDEVICE_CONTEXT;

WDF_DECLARE_CONTEXT_TYPE_WITH_NAME(DEVICE_CONTEXT, GetDeviceContext)

DRIVER_INITIALIZE DriverEntry;
EVT_WDF_DRIVER_DEVICE_ADD MmfMouseEvtDeviceAdd;
EVT_WDF_DEVICE_PREPARE_HARDWARE MmfMouseEvtPrepareHardware;
EVT_WDF_DEVICE_RELEASE_HARDWARE MmfMouseEvtReleaseHardware;
EVT_WDF_DEVICE_D0_EXIT MmfMouseEvtDeviceD0Exit;
EVT_WDF_FILE_CLEANUP MmfMouseEvtFileCleanup;
EVT_WDF_IO_QUEUE_IO_DEVICE_CONTROL MmfMouseEvtIoDeviceControl;

EVT_VHF_ASYNC_OPERATION MmfMouseEvtVhfGetFeature;
EVT_VHF_ASYNC_OPERATION MmfMouseEvtVhfSetFeature;

static NTSTATUS
MmfMouseSubmitInputReport(
    _In_ PDEVICE_CONTEXT         Ctx,
    _In_ const MMF_MOUSE_INPUT_REPORT* InputReport
)
{
    MMF_MOUSE_INPUT_REPORT localReport;
    HID_XFER_PACKET packet;
    NTSTATUS status;

    RtlCopyMemory(&localReport, InputReport, sizeof(localReport));
    localReport.ReportId = MMF_MOUSE_REPORT_ID_INPUT;
    localReport.Buttons = (UCHAR)(localReport.Buttons & MMF_MOUSE_BTN_MASK);

    packet.reportId = MMF_MOUSE_REPORT_ID_INPUT;
    packet.reportBuffer = (PUCHAR)&localReport;
    packet.reportBufferLen = sizeof(localReport);

    // VhfReadReportSubmit is documented safe at IRQL <= DISPATCH_LEVEL.
    // Guarding with Lock prevents racing against VhfDelete in ReleaseHardware.
    WdfSpinLockAcquire(Ctx->Lock);
    if (Ctx->VhfHandle == WDF_NO_HANDLE) {
        WdfSpinLockRelease(Ctx->Lock);
        return STATUS_DEVICE_NOT_READY;
    }

    status = VhfReadReportSubmit(Ctx->VhfHandle, &packet);
    if (NT_SUCCESS(status)) {
        Ctx->ActiveButtons = localReport.Buttons;
    }
    WdfSpinLockRelease(Ctx->Lock);

    if (NT_SUCCESS(status)) {
        InterlockedIncrement(&Ctx->SubmittedReports);
    } else {
        InterlockedIncrement(&Ctx->FailedReports);
    }
    return status;
}

static NTSTATUS
MmfMouseSubmitNeutralReport(
    _In_ PDEVICE_CONTEXT Ctx
)
{
    MMF_MOUSE_INPUT_REPORT neutral;
    NTSTATUS status;

    RtlZeroMemory(&neutral, sizeof(neutral));
    neutral.ReportId = MMF_MOUSE_REPORT_ID_INPUT;

    status = MmfMouseSubmitInputReport(Ctx, &neutral);
    if (NT_SUCCESS(status)) {
        InterlockedIncrement(&Ctx->ResetCount);
    }
    return status;
}

NTSTATUS
DriverEntry(
    _In_ PDRIVER_OBJECT  DriverObject,
    _In_ PUNICODE_STRING RegistryPath
)
{
    WDF_DRIVER_CONFIG config;
    WDF_DRIVER_CONFIG_INIT(&config, MmfMouseEvtDeviceAdd);
    return WdfDriverCreate(DriverObject, RegistryPath, WDF_NO_OBJECT_ATTRIBUTES, &config, WDF_NO_HANDLE);
}

NTSTATUS
MmfMouseEvtDeviceAdd(
    _In_    WDFDRIVER       Driver,
    _Inout_ PWDFDEVICE_INIT DeviceInit
)
{
    UNREFERENCED_PARAMETER(Driver);

    NTSTATUS status;
    WDF_OBJECT_ATTRIBUTES deviceAttributes;
    WDF_OBJECT_ATTRIBUTES lockAttributes;
    WDF_PNPPOWER_EVENT_CALLBACKS pnpCallbacks;
    WDF_FILEOBJECT_CONFIG fileConfig;
    WDF_IO_QUEUE_CONFIG queueConfig;
    WDFDEVICE device;
    PDEVICE_CONTEXT ctx;
    UNICODE_STRING devName;
    UNICODE_STRING symLink;

    // Assign a device name BEFORE calling WdfDeviceInitAssignSDDLString
    // (KMDF requires a named or auto-named device object to attach an SDDL).
    // Grant World R/W so non-elevated Session 1 QA harness can open \\.\MmfVhfMouse.
    RtlInitUnicodeString(&devName, MMF_MOUSE_NT_DEVICE_NAME);
    status = WdfDeviceInitAssignName(DeviceInit, &devName);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    status = WdfDeviceInitAssignSDDLString(DeviceInit, &SDDL_DEVOBJ_SYS_ALL_ADM_RWX_WORLD_RW_RES_R);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    WDF_PNPPOWER_EVENT_CALLBACKS_INIT(&pnpCallbacks);
    pnpCallbacks.EvtDevicePrepareHardware = MmfMouseEvtPrepareHardware;
    pnpCallbacks.EvtDeviceReleaseHardware = MmfMouseEvtReleaseHardware;
    pnpCallbacks.EvtDeviceD0Exit = MmfMouseEvtDeviceD0Exit;
    WdfDeviceInitSetPnpPowerEventCallbacks(DeviceInit, &pnpCallbacks);

    // Register EvtFileCleanup so if a user-mode QA harness exits or crashes
    // while holding any virtual button down, the kernel driver immediately
    // injects a neutral release report and no button can ever stay stuck.
    WDF_FILEOBJECT_CONFIG_INIT(
        &fileConfig,
        WDF_NO_EVENT_CALLBACK,
        WDF_NO_EVENT_CALLBACK,
        MmfMouseEvtFileCleanup);
    fileConfig.AutoForwardCleanupClose = WdfFalse;
    WdfDeviceInitSetFileObjectConfig(DeviceInit, &fileConfig, WDF_NO_OBJECT_ATTRIBUTES);

    WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&deviceAttributes, DEVICE_CONTEXT);
    status = WdfDeviceCreate(&DeviceInit, &deviceAttributes, &device);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    ctx = GetDeviceContext(device);
    ctx->VhfHandle = WDF_NO_HANDLE;
    ctx->Lock = WDF_NO_HANDLE;
    ctx->ResMultV = 0;
    ctx->ResMultH = 0;
    ctx->ResMultRawByte = 0;
    ctx->ActiveButtons = 0;
    ctx->SubmittedReports = 0;
    ctx->FailedReports = 0;
    ctx->ResetCount = 0;

    WDF_OBJECT_ATTRIBUTES_INIT(&lockAttributes);
    lockAttributes.ParentObject = device;
    status = WdfSpinLockCreate(&lockAttributes, &ctx->Lock);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    RtlInitUnicodeString(&symLink, MMF_MOUSE_DOS_DEVICE_NAME);
    status = WdfDeviceCreateSymbolicLink(device, &symLink);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    WDF_IO_QUEUE_CONFIG_INIT_DEFAULT_QUEUE(&queueConfig, WdfIoQueueDispatchSequential);
    queueConfig.EvtIoDeviceControl = MmfMouseEvtIoDeviceControl;
    status = WdfIoQueueCreate(device, &queueConfig, WDF_NO_OBJECT_ATTRIBUTES, WDF_NO_HANDLE);
    return status;
}

NTSTATUS
MmfMouseEvtPrepareHardware(
    _In_ WDFDEVICE    Device,
    _In_ WDFCMRESLIST ResourcesRaw,
    _In_ WDFCMRESLIST ResourcesTranslated
)
{
    UNREFERENCED_PARAMETER(ResourcesRaw);
    UNREFERENCED_PARAMETER(ResourcesTranslated);

    PDEVICE_CONTEXT ctx = GetDeviceContext(Device);
    VHF_CONFIG vhfConfig;
    VHFHANDLE vhfHandle = WDF_NO_HANDLE;
    NTSTATUS status;

    VHF_CONFIG_INIT(
        &vhfConfig,
        WdfDeviceWdmGetDeviceObject(Device),
        (USHORT)sizeof(g_MmfMouseHidReportDescriptor),
        (PUCHAR)g_MmfMouseHidReportDescriptor);

    vhfConfig.VendorID = 0x1209;   // pid.codes open-source VID
    vhfConfig.ProductID = 0x4D4E;  // "MN" Mac Mouse Fix Virtual Mouse (distinct from PTP 0x4D4D)
    vhfConfig.VersionNumber = 0x0100;
    vhfConfig.VhfClientContext = ctx;
    vhfConfig.EvtVhfAsyncOperationGetFeature = MmfMouseEvtVhfGetFeature;
    vhfConfig.EvtVhfAsyncOperationSetFeature = MmfMouseEvtVhfSetFeature;

    status = VhfCreate(&vhfConfig, &vhfHandle);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    WdfSpinLockAcquire(ctx->Lock);
    ctx->VhfHandle = vhfHandle;
    WdfSpinLockRelease(ctx->Lock);

    status = VhfStart(vhfHandle);
    if (!NT_SUCCESS(status)) {
        WdfSpinLockAcquire(ctx->Lock);
        ctx->VhfHandle = WDF_NO_HANDLE;
        WdfSpinLockRelease(ctx->Lock);
        VhfDelete(vhfHandle, TRUE);
        return status;
    }

    return STATUS_SUCCESS;
}

NTSTATUS
MmfMouseEvtDeviceD0Exit(
    _In_ WDFDEVICE              Device,
    _In_ WDF_POWER_DEVICE_STATE TargetState
)
{
    UNREFERENCED_PARAMETER(TargetState);
    PDEVICE_CONTEXT ctx = GetDeviceContext(Device);

    (VOID)MmfMouseSubmitNeutralReport(ctx);
    return STATUS_SUCCESS;
}

NTSTATUS
MmfMouseEvtReleaseHardware(
    _In_ WDFDEVICE    Device,
    _In_ WDFCMRESLIST ResourcesTranslated
)
{
    UNREFERENCED_PARAMETER(ResourcesTranslated);
    PDEVICE_CONTEXT ctx = GetDeviceContext(Device);
    VHFHANDLE vhfHandle;

    (VOID)MmfMouseSubmitNeutralReport(ctx);

    WdfSpinLockAcquire(ctx->Lock);
    vhfHandle = ctx->VhfHandle;
    ctx->VhfHandle = WDF_NO_HANDLE;
    ctx->ActiveButtons = 0;
    WdfSpinLockRelease(ctx->Lock);

    if (vhfHandle != WDF_NO_HANDLE) {
        VhfDelete(vhfHandle, TRUE);
    }
    return STATUS_SUCCESS;
}

VOID
MmfMouseEvtFileCleanup(
    _In_ WDFFILEOBJECT FileObject
)
{
    WDFDEVICE device = WdfFileObjectGetDevice(FileObject);
    if (device != NULL) {
        PDEVICE_CONTEXT ctx = GetDeviceContext(device);
        (VOID)MmfMouseSubmitNeutralReport(ctx);
    }
}

VOID
MmfMouseEvtVhfGetFeature(
    _In_     PVOID              VhfClientContext,
    _In_     VHFOPERATIONHANDLE VhfOperationHandle,
    _In_opt_ PVOID              VhfOperationContext,
    _In_     PHID_XFER_PACKET   HidTransferPacket
)
{
    UNREFERENCED_PARAMETER(VhfOperationContext);
    PDEVICE_CONTEXT ctx = (PDEVICE_CONTEXT)VhfClientContext;
    NTSTATUS status = STATUS_INVALID_PARAMETER;

    if (HidTransferPacket == NULL || HidTransferPacket->reportBuffer == NULL ||
        HidTransferPacket->reportBufferLen < 2) {
        VhfAsyncOperationComplete(VhfOperationHandle, STATUS_BUFFER_TOO_SMALL);
        return;
    }

    if (HidTransferPacket->reportId == MMF_MOUSE_REPORT_ID_RES_MULT) {
        UCHAR payload;
        WdfSpinLockAcquire(ctx->Lock);
        payload = (UCHAR)((ctx->ResMultV & 0x03) | ((ctx->ResMultH & 0x03) << 2));
        WdfSpinLockRelease(ctx->Lock);

        HidTransferPacket->reportBuffer[0] = MMF_MOUSE_REPORT_ID_RES_MULT;
        HidTransferPacket->reportBuffer[1] = payload;
        status = STATUS_SUCCESS;
    }

    VhfAsyncOperationComplete(VhfOperationHandle, status);
}

VOID
MmfMouseEvtVhfSetFeature(
    _In_     PVOID              VhfClientContext,
    _In_     VHFOPERATIONHANDLE VhfOperationHandle,
    _In_opt_ PVOID              VhfOperationContext,
    _In_     PHID_XFER_PACKET   HidTransferPacket
)
{
    UNREFERENCED_PARAMETER(VhfOperationContext);
    PDEVICE_CONTEXT ctx = (PDEVICE_CONTEXT)VhfClientContext;
    NTSTATUS status = STATUS_INVALID_PARAMETER;

    if (HidTransferPacket == NULL || HidTransferPacket->reportBuffer == NULL ||
        HidTransferPacket->reportBufferLen < 2) {
        VhfAsyncOperationComplete(VhfOperationHandle, STATUS_BUFFER_TOO_SMALL);
        return;
    }

    if (HidTransferPacket->reportId == MMF_MOUSE_REPORT_ID_RES_MULT) {
        UCHAR rawVal = HidTransferPacket->reportBuffer[1];
        WdfSpinLockAcquire(ctx->Lock);
        ctx->ResMultRawByte = rawVal;
        ctx->ResMultV = (UCHAR)(rawVal & 0x03);
        ctx->ResMultH = (UCHAR)((rawVal >> 2) & 0x03);
        WdfSpinLockRelease(ctx->Lock);
        status = STATUS_SUCCESS;
    }

    VhfAsyncOperationComplete(VhfOperationHandle, status);
}

VOID
MmfMouseEvtIoDeviceControl(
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
    case IOCTL_MMF_MOUSE_SUBMIT_REPORT: {
        PMMF_MOUSE_INPUT_REPORT report = NULL;

        if (InputBufferLength < sizeof(MMF_MOUSE_INPUT_REPORT)) {
            status = STATUS_BUFFER_TOO_SMALL;
            break;
        }

        status = WdfRequestRetrieveInputBuffer(
            Request,
            sizeof(MMF_MOUSE_INPUT_REPORT),
            (PVOID*)&report,
            NULL);
        if (!NT_SUCCESS(status)) {
            break;
        }

        status = MmfMouseSubmitInputReport(ctx, report);
        break;
    }

    case IOCTL_MMF_MOUSE_GET_STATE: {
        PMMF_MOUSE_DRIVER_STATE outState = NULL;

        if (OutputBufferLength < sizeof(MMF_MOUSE_DRIVER_STATE)) {
            status = STATUS_BUFFER_TOO_SMALL;
            break;
        }

        status = WdfRequestRetrieveOutputBuffer(
            Request,
            sizeof(MMF_MOUSE_DRIVER_STATE),
            (PVOID*)&outState,
            NULL);
        if (!NT_SUCCESS(status)) {
            break;
        }

        WdfSpinLockAcquire(ctx->Lock);
        outState->ResMultV = ctx->ResMultV;
        outState->ResMultH = ctx->ResMultH;
        outState->ActiveButtons = ctx->ActiveButtons;
        outState->ResMultRawByte = ctx->ResMultRawByte;
        WdfSpinLockRelease(ctx->Lock);

        outState->SubmittedReports = (ULONG)ctx->SubmittedReports;
        outState->FailedReports = (ULONG)ctx->FailedReports;
        outState->ResetCount = (ULONG)ctx->ResetCount;

        bytesReturned = sizeof(MMF_MOUSE_DRIVER_STATE);
        status = STATUS_SUCCESS;
        break;
    }

    case IOCTL_MMF_MOUSE_RESET: {
        status = MmfMouseSubmitNeutralReport(ctx);
        break;
    }

    default:
        status = STATUS_INVALID_DEVICE_REQUEST;
        break;
    }

    WdfRequestCompleteWithInformation(Request, status, bytesReturned);
}
