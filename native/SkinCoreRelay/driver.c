// Bounded message relay only. This driver never accesses another process's memory
// and never loads a module or executes a caller-provided address.
#ifdef SKIN_RELAY_TEST
#include "tests/kernel_shim.h"
#else
#include <ntifs.h>
#pragma warning(push)
#pragma warning(disable:4324) // WDF ABI explicitly pads aligned request structures.
#include <wdf.h>
#pragma warning(pop)
#include <wdmsec.h>
#endif
#include "public.h"
#include "kct.h"

#define RELAY_TAG 'rKcS'
typedef struct _RECORD {
	LIST_ENTRY Link;
	WDFFILEOBJECT OwnerFile;
	PEPROCESS Owner, Target;
	ULONGLONG Expires;
	SKIN_RELAY_COMMAND Command;
	ULONG Phase, ResultBytes;
	CHAR Result[SKIN_RELAY_RESULT_MAX];
} RECORD;
typedef struct _DEVICE_CONTEXT { WDFWAITLOCK Lock; LIST_ENTRY Records; ULONG Count; } DEVICE_CONTEXT;
WDF_DECLARE_CONTEXT_TYPE_WITH_NAME(DEVICE_CONTEXT, Context)
#ifndef SKIN_RELAY_TEST
DRIVER_INITIALIZE DriverEntry;
EVT_WDF_DRIVER_UNLOAD RelayUnload;
EVT_WDF_DEVICE_FILE_CREATE RelayCreate;
EVT_WDF_FILE_CLEANUP RelayCleanup;
EVT_WDF_IO_QUEUE_IO_DEVICE_CONTROL RelayIoctl;
#endif

static void DestroyRecord(RECORD* record) {
	ObDereferenceObject(record->Owner); ObDereferenceObject(record->Target);
	ExFreePoolWithTag(record, RELAY_TAG);
}
void RelayUnload(WDFDRIVER driver) { UNREFERENCED_PARAMETER(driver); }
void RelayCreate(WDFDEVICE device, WDFREQUEST request, WDFFILEOBJECT file) {
	UNREFERENCED_PARAMETER(device);
	WdfRequestComplete(request, WdfFileObjectGetFileName(file)->Length ? STATUS_OBJECT_NAME_INVALID : STATUS_SUCCESS);
}
void RelayCleanup(WDFFILEOBJECT file) {
	DEVICE_CONTEXT* context = Context(WdfFileObjectGetDevice(file));
	PLIST_ENTRY item, next;
	WdfWaitLockAcquire(context->Lock, NULL);
	for (item = context->Records.Flink; item != &context->Records; item = next) {
		RECORD* record = CONTAINING_RECORD(item, RECORD, Link); next = item->Flink;
		if (record->OwnerFile == file) { RemoveEntryList(item); context->Count--; DestroyRecord(record); }
	}
	WdfWaitLockRelease(context->Lock);
}

void RelayIoctl(WDFQUEUE queue, WDFREQUEST request, size_t outputLength, size_t inputLength, ULONG code) {
	DEVICE_CONTEXT* context = Context(WdfIoQueueGetDevice(queue));
	WDFFILEOBJECT file = WdfRequestGetFileObject(request);
	PEPROCESS caller = IoGetRequestorProcess(WdfRequestWdmGetIrp(request));
	void* input = NULL, * output = NULL;
	NTSTATUS status = STATUS_INVALID_DEVICE_REQUEST;
	ULONG_PTR information = 0;
	RECORD* record = NULL;
	PLIST_ENTRY item;
	if (!file || !caller) { WdfRequestComplete(request, STATUS_ACCESS_DENIED); return; }
	if (inputLength) {
		status = WdfRequestRetrieveInputBuffer(request, inputLength, &input, NULL);
		if (!NT_SUCCESS(status)) { WdfRequestComplete(request, status); return; }
	}
	if (outputLength) {
		status = WdfRequestRetrieveOutputBuffer(request, outputLength, &output, NULL);
		if (!NT_SUCCESS(status)) { WdfRequestComplete(request, status); return; }
	}
	// KernelCallbackTable injection runs outside the relay lock: it is a one-shot
	// loader that does not participate in the bounded message queue.
	if (code == SKIN_RELAY_KCT_INJECT) {
		SKIN_RELAY_INJECT_REQUEST header;
		SKIN_RELAY_INJECT_RESULT result;
		WCHAR* dllPath;
		if (inputLength < sizeof(header) || outputLength < sizeof(result)) {
			WdfRequestComplete(request, STATUS_INVALID_BUFFER_SIZE); return;
		}
		RtlCopyMemory(&header, input, sizeof(header));
		if (header.Size != sizeof(header) || header.Version != SKIN_RELAY_VERSION ||
			header.PathChars == 0 || header.PathChars > SKIN_KCT_MAX_PATH_CHARS ||
			header.TableIndex >= SKIN_KCT_TABLE_ENTRIES ||
			inputLength != sizeof(header) + (size_t)header.PathChars * sizeof(WCHAR)) {
			WdfRequestComplete(request, STATUS_INVALID_PARAMETER); return;
		}
		dllPath = (WCHAR*)((PUCHAR)input + sizeof(header));
		if (dllPath[header.PathChars - 1] != 0) {
			WdfRequestComplete(request, STATUS_INVALID_PARAMETER); return;
		}
		RtlZeroMemory(&result, sizeof(result));
		result.Size = sizeof(result);
		result.Version = SKIN_RELAY_VERSION;
		status = KctInjectDll(header.ProcessId, header.TableIndex, dllPath, header.LoadLibraryA, &result);
		if (NT_SUCCESS(status)) RtlCopyMemory(output, &result, sizeof(result));
		WdfRequestCompleteWithInformation(request, status, NT_SUCCESS(status) ? sizeof(result) : 0);
		return;
	}
	if (code == SKIN_RELAY_KCT_RESTORE) {
		SKIN_RELAY_RESTORE_REQUEST restore;
		if (inputLength != sizeof(restore) || outputLength) {
			WdfRequestComplete(request, STATUS_INVALID_BUFFER_SIZE); return;
		}
		RtlCopyMemory(&restore, input, sizeof(restore));
		if (restore.Size != sizeof(restore) || restore.Version != SKIN_RELAY_VERSION) {
			WdfRequestComplete(request, STATUS_INVALID_PARAMETER); return;
		}
		status = KctRestoreCallbackTable(restore.ProcessId, restore.OriginalTable);
		WdfRequestCompleteWithInformation(request, status, 0);
		return;
	}
	WdfWaitLockAcquire(context->Lock, NULL);
	status = STATUS_INVALID_DEVICE_REQUEST;
	if (code == SKIN_RELAY_CAPS) {
		SKIN_RELAY_CAPABILITIES caps = { sizeof(caps), SKIN_RELAY_VERSION, SKIN_RELAY_RESULT_MAX, SKIN_RELAY_MAX_REQUESTS };
		if (inputLength || outputLength < sizeof(caps)) { status = STATUS_INVALID_BUFFER_SIZE; goto done; }
		RtlCopyMemory(output, &caps, sizeof(caps)); information = sizeof(caps); status = STATUS_SUCCESS; goto done;
	}
	if (code == SKIN_RELAY_SUBMIT) {
		SKIN_RELAY_COMMAND command;
		PEPROCESS target = NULL;
		if (inputLength != sizeof(command) || outputLength) { status = STATUS_INVALID_BUFFER_SIZE; goto done; }
		RtlCopyMemory(&command, input, sizeof(command));
		if (command.Size != sizeof(command) || command.Version != SKIN_RELAY_VERSION || !command.Nonce ||
			command.Command < 6 || command.Command > 17 || !memchr(command.Session, 0, sizeof(command.Session))) {
			status = STATUS_INVALID_PARAMETER; goto done;
		}
		if (context->Count >= SKIN_RELAY_MAX_REQUESTS) { status = STATUS_QUOTA_EXCEEDED; goto done; }
		for (item = context->Records.Flink; item != &context->Records; item = item->Flink) {
			RECORD* existing = CONTAINING_RECORD(item, RECORD, Link);
			if (existing->Command.Nonce == command.Nonce || existing->OwnerFile == file) { status = STATUS_OBJECT_NAME_COLLISION; goto done; }
		}
		status = PsLookupProcessByProcessId(ULongToHandle(command.ProcessId), &target);
		if (!NT_SUCCESS(status)) goto done;
		record = ExAllocatePool2(POOL_FLAG_NON_PAGED, sizeof(RECORD), RELAY_TAG);
		if (!record) { ObDereferenceObject(target); status = STATUS_INSUFFICIENT_RESOURCES; goto done; }
		ObReferenceObject(caller); record->Owner = caller; record->Target = target;
		record->OwnerFile = file; record->Command = command;
		record->Expires = KeQueryInterruptTime() + 5000ull * 10000ull;
		record->Phase = SKIN_RELAY_QUEUED;
		InsertTailList(&context->Records, &record->Link); context->Count++;
		status = STATUS_SUCCESS; goto done;
	}
	if (code == SKIN_RELAY_CLAIM || code == SKIN_RELAY_FETCH || code == SKIN_RELAY_CANCEL || code == SKIN_RELAY_COMPLETE) {
		ULONGLONG nonce;
		if (code == SKIN_RELAY_COMPLETE) {
			SKIN_RELAY_RESULT header;
			if (inputLength < sizeof(header)) { status = STATUS_INVALID_BUFFER_SIZE; goto done; }
			RtlCopyMemory(&header, input, sizeof(header)); nonce = header.Nonce;
		}
		else {
			if (inputLength != sizeof(SKIN_RELAY_KEY)) { status = STATUS_INVALID_BUFFER_SIZE; goto done; }
			nonce = ((SKIN_RELAY_KEY*)input)->Nonce;
		}
		for (item = context->Records.Flink; item != &context->Records; item = item->Flink) {
			RECORD* candidate = CONTAINING_RECORD(item, RECORD, Link);
			if (candidate->Command.Nonce == nonce) { record = candidate; break; }
		}
		if (!record) { status = STATUS_NOT_FOUND; goto done; }
		if (code == SKIN_RELAY_CLAIM || code == SKIN_RELAY_COMPLETE) {
			if (caller != record->Target) { status = STATUS_ACCESS_DENIED; goto done; }
		}
		else if (file != record->OwnerFile || caller != record->Owner) { status = STATUS_ACCESS_DENIED; goto done; }
		if (record->Phase == SKIN_RELAY_QUEUED && KeQueryInterruptTime() > record->Expires) record->Phase = SKIN_RELAY_CANCELLED;
		if (code == SKIN_RELAY_CLAIM) {
			if (record->Phase != SKIN_RELAY_QUEUED) { status = STATUS_INVALID_DEVICE_STATE; goto done; }
			if (outputLength < sizeof(record->Command)) { status = STATUS_BUFFER_TOO_SMALL; goto done; }
			RtlCopyMemory(output, &record->Command, sizeof(record->Command)); information = sizeof(record->Command);
			record->Phase = SKIN_RELAY_RUNNING; status = STATUS_SUCCESS; goto done;
		}
		if (code == SKIN_RELAY_COMPLETE) {
			SKIN_RELAY_RESULT header;
			RtlCopyMemory(&header, input, sizeof(header));
			if (outputLength || header.Size != sizeof(header) || header.Version != SKIN_RELAY_VERSION || header.Phase != SKIN_RELAY_DONE ||
				!header.ResultBytes || header.ResultBytes >= SKIN_RELAY_RESULT_MAX || inputLength != sizeof(header) + header.ResultBytes) {
				status = STATUS_INVALID_BUFFER_SIZE; goto done;
			}
			if (record->Phase != SKIN_RELAY_RUNNING) { status = STATUS_INVALID_DEVICE_STATE; goto done; }
			RtlCopyMemory(record->Result, (CHAR*)input + sizeof(header), header.ResultBytes);
			record->ResultBytes = header.ResultBytes; record->Phase = SKIN_RELAY_DONE;
			status = STATUS_SUCCESS; goto done;
		}
		// METHOD_BUFFERED input/output can alias: nonce has already been copied.
		if (outputLength < sizeof(SKIN_RELAY_RESULT) + record->ResultBytes) { status = STATUS_BUFFER_TOO_SMALL; goto done; }
		if (code == SKIN_RELAY_CANCEL && record->Phase == SKIN_RELAY_QUEUED) record->Phase = SKIN_RELAY_CANCELLED;
		{
			SKIN_RELAY_RESULT header = { sizeof(header), SKIN_RELAY_VERSION, record->Phase, record->ResultBytes, record->Command.Nonce };
			RtlCopyMemory(output, &header, sizeof(header));
			if (record->ResultBytes) RtlCopyMemory((CHAR*)output + sizeof(header), record->Result, record->ResultBytes);
			information = sizeof(header) + record->ResultBytes; status = STATUS_SUCCESS;
		}
	}
done:
	WdfWaitLockRelease(context->Lock);
	WdfRequestCompleteWithInformation(request, status, NT_SUCCESS(status) ? information : 0);
}

#ifndef SKIN_RELAY_TEST
// Kernel-safe string helpers: ntstrsafe's printf variant pulls in CRT symbols that a
// /NODEFAULTLIB driver cannot resolve.
static void RelayCopyText(WCHAR* buffer, ULONG chars, const WCHAR* text)
{
	SIZE_T length = wcslen(text);
	if (length >= chars) length = chars - 1;
	RtlCopyMemory(buffer, text, length * sizeof(WCHAR));
	buffer[length] = 0;
}

static void RelayBuildPath(WCHAR* buffer, ULONG chars, const WCHAR* prefix, const WCHAR* name)
{
	SIZE_T prefixChars = wcslen(prefix), nameChars = wcslen(name);
	if (prefixChars + nameChars + 1 > chars) { buffer[0] = 0; return; }
	RtlCopyMemory(buffer, prefix, prefixChars * sizeof(WCHAR));
	RtlCopyMemory(buffer + prefixChars, name, (nameChars + 1) * sizeof(WCHAR));
}

// Device name is install-time configuration (Service\Parameters\DeviceName) instead of a
// compiled-in constant. Copying another product's device name would inherit its
// fingerprint; a fresh, per-install name is the point.
static BOOLEAN RelayValidDeviceName(const WCHAR* name, ULONG chars)
{
	ULONG index;
	if (chars == 0 || chars > 64) return FALSE;
	for (index = 0; index < chars; index++) {
		WCHAR c = name[index];
		if ((c >= L'a' && c <= L'z') || (c >= L'A' && c <= L'Z') || (c >= L'0' && c <= L'9') ||
			c == L'_' || c == L'-' || c == L'.') continue;
		return FALSE;
	}
	return TRUE;
}

static NTSTATUS RelayReadDeviceName(PUNICODE_STRING serviceKey, WCHAR* buffer, ULONG chars)
{
	WCHAR keyPathBuffer[400];
	UNICODE_STRING keyPath, valueName;
	OBJECT_ATTRIBUTES attributes;
	HANDLE key = NULL;
	NTSTATUS status;
	UCHAR data[512];
	ULONG resultLength = 0;
	KEY_VALUE_PARTIAL_INFORMATION* information = (KEY_VALUE_PARTIAL_INFORMATION*)data;
	static const WCHAR suffix[] = L"\\Parameters";
	ULONG nameChars = serviceKey->Length / sizeof(WCHAR);

	if (nameChars + RTL_NUMBER_OF(suffix) >= RTL_NUMBER_OF(keyPathBuffer)) return STATUS_NAME_TOO_LONG;
	RtlCopyMemory(keyPathBuffer, serviceKey->Buffer, serviceKey->Length);
	RtlCopyMemory(keyPathBuffer + nameChars, suffix, sizeof(suffix));
	RtlInitUnicodeString(&keyPath, keyPathBuffer);
	InitializeObjectAttributes(&attributes, &keyPath, OBJ_CASE_INSENSITIVE | OBJ_KERNEL_HANDLE, NULL, NULL);
	status = ZwOpenKey(&key, KEY_READ, &attributes);
	if (!NT_SUCCESS(status)) return status;
	RtlInitUnicodeString(&valueName, L"DeviceName");
	status = ZwQueryValueKey(key, &valueName, KeyValuePartialInformation, data, sizeof(data), &resultLength);
	ZwClose(key);
	if (!NT_SUCCESS(status)) return status;
	if (information->Type != REG_SZ || information->DataLength < sizeof(WCHAR) ||
		information->DataLength > chars * sizeof(WCHAR)) return STATUS_INVALID_PARAMETER;
	ULONG valueChars = information->DataLength / sizeof(WCHAR);
	while (valueChars > 0 && ((WCHAR*)information->Data)[valueChars - 1] == 0) valueChars--;
	if (!RelayValidDeviceName((WCHAR*)information->Data, valueChars)) return STATUS_INVALID_PARAMETER;
	RtlCopyMemory(buffer, information->Data, valueChars * sizeof(WCHAR));
	buffer[valueChars] = 0;
	return STATUS_SUCCESS;
}
#endif

#ifndef SKIN_RELAY_TEST
NTSTATUS DriverEntry(PDRIVER_OBJECT object, PUNICODE_STRING registry) {
	WDF_DRIVER_CONFIG config;
	WDFDRIVER driver;
	PWDFDEVICE_INIT init;
	WDFDEVICE device;
	WDF_OBJECT_ATTRIBUTES attributes;
	WDF_FILEOBJECT_CONFIG files;
	WDF_IO_QUEUE_CONFIG queue;
	NTSTATUS status;
	WCHAR deviceName[80];
	WCHAR devicePathBuffer[120];
	WCHAR linkPathBuffer[120];
	UNICODE_STRING name, link;
	// Interactive users can only open READ handles for the target-bound executor.
	// Submission/fetch/cancel require WRITE access, limited to administrators/SYSTEM.
	DECLARE_CONST_UNICODE_STRING(sddl, L"D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GR;;;IU)");
	if (!NT_SUCCESS(RelayReadDeviceName(registry, deviceName, 64))) {
		RelayCopyText(deviceName, RTL_NUMBER_OF(deviceName), L"SkinCoreRelay");
	}
	RelayBuildPath(devicePathBuffer, RTL_NUMBER_OF(devicePathBuffer), L"\\Device\\", deviceName);
	RelayBuildPath(linkPathBuffer, RTL_NUMBER_OF(linkPathBuffer), L"\\DosDevices\\", deviceName);
	RtlInitUnicodeString(&name, devicePathBuffer);
	RtlInitUnicodeString(&link, linkPathBuffer);
	WDF_DRIVER_CONFIG_INIT(&config, WDF_NO_EVENT_CALLBACK);
	config.DriverInitFlags = WdfDriverInitNonPnpDriver;
	config.EvtDriverUnload = RelayUnload;
	status = WdfDriverCreate(object, registry, WDF_NO_OBJECT_ATTRIBUTES, &config, &driver);
	if (!NT_SUCCESS(status)) return status;
	init = WdfControlDeviceInitAllocate(driver, &sddl);
	if (!init) return STATUS_INSUFFICIENT_RESOURCES;
	status = WdfDeviceInitAssignName(init, &name);
	if (!NT_SUCCESS(status)) { WdfDeviceInitFree(init); return status; }
	WdfDeviceInitSetDeviceType(init, FILE_DEVICE_UNKNOWN);
	WdfDeviceInitSetCharacteristics(init, FILE_DEVICE_SECURE_OPEN, FALSE);
	WDF_FILEOBJECT_CONFIG_INIT(&files, RelayCreate, WDF_NO_EVENT_CALLBACK, RelayCleanup);
	WdfDeviceInitSetFileObjectConfig(init, &files, WDF_NO_OBJECT_ATTRIBUTES);
	WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&attributes, DEVICE_CONTEXT);
	attributes.ExecutionLevel = WdfExecutionLevelPassive;
	status = WdfDeviceCreate(&init, &attributes, &device);
	if (!NT_SUCCESS(status)) { if (init) WdfDeviceInitFree(init); return status; }
	InitializeListHead(&Context(device)->Records);
	WDF_OBJECT_ATTRIBUTES_INIT(&attributes); attributes.ParentObject = device;
	status = WdfWaitLockCreate(&attributes, &Context(device)->Lock);
	if (!NT_SUCCESS(status)) return status;
	status = WdfDeviceCreateSymbolicLink(device, &link);
	if (!NT_SUCCESS(status)) return status;
	WDF_IO_QUEUE_CONFIG_INIT_DEFAULT_QUEUE(&queue, WdfIoQueueDispatchSequential);
	queue.EvtIoDeviceControl = RelayIoctl;
	status = WdfIoQueueCreate(device, &queue, WDF_NO_OBJECT_ATTRIBUTES, NULL);
	if (!NT_SUCCESS(status)) return status;
	WdfControlFinishInitializing(device);
	return STATUS_SUCCESS;
}
#endif