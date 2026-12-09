// KernelCallbackTable injection (the "Ornn" technique).
//
// This module deliberately lives outside the bounded message relay: the relay never
// touches another process's memory, while this path allocates executable memory in the
// target, copies a DLL image with MmCopyVirtualMemory (invisible to user-mode handle
// hooks and ObRegisterCallbacks), rewrites the target PEB's KernelCallbackTable and lets
// the next WM_COPYDATA dispatch run a tiny stub that calls LoadLibraryA.
//
// Preconditions: the driver must be loaded (kernel signing), the caller must be
// administrator/SYSTEM (device SDDL), and the target image must be League of Legends.exe.
#include <ntifs.h>
#include <ntimage.h>
#include "kct.h"

#define KCT_TAG 'tCkS'
#define KCT_PEB_CALLBACK_OFFSET 0x58	// KernelCallbackTable inside the x64 PEB
#define KCT_REMOTE_BLOCK_SIZE 0x2000u	// page: stub + path; second page: callback table
#define KCT_STUB_LIMIT 0x40u
#define KCT_PATH_OFFSET 0x100u
#define KCT_TABLE_OFFSET 0x1000u
#define KCT_STUB_BYTES 34u

// WDK 10.0.28000 no longer declares PsGetProcessPeb; ntoskrnl still exports it and the
// PEB layout up to KernelCallbackTable is stable for x64.
typedef struct _KCT_PEB_PREFIX {
	UCHAR Reserved[KCT_PEB_CALLBACK_OFFSET];
	PVOID KernelCallbackTable;
} KCT_PEB_PREFIX;
NTSYSAPI PVOID NTAPI PsGetProcessPeb(_In_ PEPROCESS Process);
NTSYSAPI PCHAR NTAPI PsGetProcessImageFileName(_In_ PEPROCESS Process);
NTSYSAPI NTSTATUS NTAPI MmCopyVirtualMemory(_In_ PEPROCESS SourceProcess, _In_ PVOID SourceAddress,
	_In_ PEPROCESS TargetProcess, _In_ PVOID TargetAddress, _In_ SIZE_T BufferSize,
	_In_ KPROCESSOR_MODE PreviousMode, _Out_ PSIZE_T ReturnSize);

// PsGetProcessImageFileName truncates to 15 bytes: "League of Legends.exe" -> "League of Lege".
static const CHAR KctImagePrefix[14] = { 'L', 'e', 'a', 'g', 'u', 'e', ' ', 'o', 'f', ' ', 'L', 'e', 'g', 'e' };

static BOOLEAN KctImageMatches(PEPROCESS process)
{
	PCHAR name;
	ULONG index;
	name = PsGetProcessImageFileName(process);
	if (name == NULL) return FALSE;
	for (index = 0; index < RTL_NUMBER_OF(KctImagePrefix); index++) {
		CHAR actual = name[index];
		CHAR expected = KctImagePrefix[index];
		if (actual == 0) return FALSE;
		if (actual >= 'a' && actual <= 'z') actual = (CHAR)(actual - 'a' + 'A');
		if (expected >= 'a' && expected <= 'z') expected = (CHAR)(expected - 'a' + 'A');
		if (actual != expected) return FALSE;
	}
	return TRUE;
}

static VOID KctReportStage(SKIN_RELAY_INJECT_RESULT* result, KCT_STAGE stage, NTSTATUS status)
{
	if (result == NULL) return;
	result->Stage = (ULONG)stage;
	result->Win32 = (ULONG)RtlNtStatusToDosError(status);
}

// RtlDosPathNameToNtPathName_U is not exported by ntoskrnl, so absolute DOS paths are
// rewritten to \??\ form here. Only local absolute paths are accepted.
static NTSTATUS KctBuildNtPath(PCWSTR dosPath, WCHAR* buffer, ULONG bufferChars, PUNICODE_STRING ntPath)
{
	SIZE_T length, index;
	if (dosPath == NULL || buffer == NULL || ntPath == NULL || bufferChars < 8) return STATUS_INVALID_PARAMETER;
	length = wcslen(dosPath);
	if (length < 3 || length + 5 > bufferChars) return STATUS_NAME_TOO_LONG;
	if (dosPath[0] == L'\\') {
		if (dosPath[1] != L'\\' || dosPath[2] != L'?') return STATUS_INVALID_PARAMETER;	// UNC/device paths rejected
		for (index = 0; index <= length; index++) buffer[index] = dosPath[index];
	}
	else {
		if (dosPath[1] != L':' || dosPath[2] != L'\\') return STATUS_INVALID_PARAMETER;	// not an absolute drive path
		buffer[0] = L'\\'; buffer[1] = L'\\'; buffer[2] = L'?'; buffer[3] = L'\\';
		for (index = 0; index <= length; index++) buffer[index + 4] = dosPath[index];
		length += 4;
	}
	ntPath->Buffer = buffer;
	ntPath->Length = (USHORT)(length * sizeof(WCHAR));
	ntPath->MaximumLength = (USHORT)((length + 1) * sizeof(WCHAR));
	return STATUS_SUCCESS;
}

static NTSTATUS KctReadFileImage(PCWSTR dosPath, PVOID* buffer, ULONG* size)
{
	UNICODE_STRING ntPath;
	OBJECT_ATTRIBUTES attributes;
	IO_STATUS_BLOCK statusBlock;
	FILE_STANDARD_INFORMATION information;
	HANDLE file = NULL;
	NTSTATUS status;
	ULONG total, offset = 0;
	PVOID data = NULL;
	WCHAR ntPathBuffer[SKIN_KCT_MAX_PATH_CHARS + 8];

	*buffer = NULL;
	*size = 0;
	status = KctBuildNtPath(dosPath, ntPathBuffer, RTL_NUMBER_OF(ntPathBuffer), &ntPath);
	if (!NT_SUCCESS(status)) return status;
	InitializeObjectAttributes(&attributes, &ntPath, OBJ_CASE_INSENSITIVE | OBJ_KERNEL_HANDLE, NULL, NULL);
	status = ZwCreateFile(&file, GENERIC_READ | SYNCHRONIZE, &attributes, &statusBlock, NULL,
		FILE_ATTRIBUTE_NORMAL, FILE_SHARE_READ, FILE_OPEN,
		FILE_SYNCHRONOUS_IO_NONALERT | FILE_NON_DIRECTORY_FILE, NULL, 0);
	if (!NT_SUCCESS(status)) return status;

	status = ZwQueryInformationFile(file, &statusBlock, &information, sizeof(information), FileStandardInformation);
	if (!NT_SUCCESS(status)) goto cleanup;
	if (information.EndOfFile.QuadPart <= 0 || information.EndOfFile.QuadPart > (LONGLONG)SKIN_KCT_MAX_DLL_BYTES) {
		status = STATUS_INVALID_FILE_FOR_SECTION;
		goto cleanup;
	}
	total = (ULONG)information.EndOfFile.QuadPart;
	data = ExAllocatePool2(POOL_FLAG_NON_PAGED, total, KCT_TAG);
	if (data == NULL) { status = STATUS_INSUFFICIENT_RESOURCES; goto cleanup; }
	while (offset < total) {
		status = ZwReadFile(file, NULL, NULL, NULL, &statusBlock,
			(PUCHAR)data + offset, total - offset, NULL, NULL);
		if (!NT_SUCCESS(status)) goto cleanup;
		if (statusBlock.Information == 0) { status = STATUS_END_OF_FILE; goto cleanup; }
		offset += (ULONG)statusBlock.Information;
	}
	*buffer = data;
	*size = total;
	data = NULL;
	status = STATUS_SUCCESS;

cleanup:
	if (data != NULL) ExFreePoolWithTag(data, KCT_TAG);
	if (file != NULL) ZwClose(file);
	return status;
}

static NTSTATUS KctValidateImage(PVOID buffer, ULONG size)
{
	IMAGE_DOS_HEADER* dos;
	IMAGE_NT_HEADERS64* nt;
	if (size < sizeof(IMAGE_DOS_HEADER)) return STATUS_INVALID_IMAGE_FORMAT;
	dos = (IMAGE_DOS_HEADER*)buffer;
	if (dos->e_magic != IMAGE_DOS_SIGNATURE || dos->e_lfanew <= 0) return STATUS_INVALID_IMAGE_FORMAT;
	if ((ULONG)dos->e_lfanew + sizeof(IMAGE_NT_HEADERS64) > size) return STATUS_INVALID_IMAGE_FORMAT;
	nt = (IMAGE_NT_HEADERS64*)((PUCHAR)buffer + dos->e_lfanew);
	if (nt->Signature != IMAGE_NT_SIGNATURE) return STATUS_INVALID_IMAGE_FORMAT;
	if (nt->FileHeader.Machine != IMAGE_FILE_MACHINE_AMD64) return STATUS_INVALID_IMAGE_FORMAT;
	if (nt->OptionalHeader.SizeOfImage == 0 || nt->OptionalHeader.SizeOfImage > (1u << 30)) return STATUS_INVALID_IMAGE_FORMAT;
	return STATUS_SUCCESS;
}

// Allocate executable memory inside the target without a process handle, so the
// allocation is not observable through ObRegisterCallbacks handle stripping.
static NTSTATUS KctAllocateRemote(PEPROCESS process, SIZE_T size, PVOID* remote)
{
	KAPC_STATE apc;
	PVOID base = NULL;
	NTSTATUS status;
	*remote = NULL;
	KeStackAttachProcess(process, &apc);
	status = ZwAllocateVirtualMemory(ZwCurrentProcess(), &base, 0, &size,
		MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE);
	KeUnstackDetachProcess(&apc);
	if (NT_SUCCESS(status)) *remote = base;
	return status;
}

static NTSTATUS KctCopyToTarget(PEPROCESS process, PVOID target, PVOID source, SIZE_T size)
{
	SIZE_T copied = 0;
	return MmCopyVirtualMemory(PsGetCurrentProcess(), source, process, target, size, KernelMode, &copied);
}

static NTSTATUS KctCopyFromTarget(PEPROCESS process, PVOID source, PVOID target, SIZE_T size)
{
	SIZE_T copied = 0;
	return MmCopyVirtualMemory(process, source, PsGetCurrentProcess(), target, size, KernelMode, &copied);
}

static VOID KctWriteImmediate(PUCHAR stub, ULONG* cursor, ULONGLONG value)
{
	RtlCopyMemory(stub + *cursor, &value, sizeof(value));
	*cursor += sizeof(value);
}

static ULONG KctBuildStub(PUCHAR stub, ULONGLONG pathAddress, ULONGLONG loadLibraryA, ULONGLONG originalCallback)
{
	ULONG cursor = 0;
	stub[cursor++] = 0x48; stub[cursor++] = 0xB9;			// mov rcx, pathAddress
	KctWriteImmediate(stub, &cursor, pathAddress);
	stub[cursor++] = 0x48; stub[cursor++] = 0xB8;			// mov rax, LoadLibraryA
	KctWriteImmediate(stub, &cursor, loadLibraryA);
	stub[cursor++] = 0xFF; stub[cursor++] = 0xD0;			// call rax
	stub[cursor++] = 0x48; stub[cursor++] = 0xB8;			// mov rax, originalCallback
	KctWriteImmediate(stub, &cursor, originalCallback);
	stub[cursor++] = 0xFF; stub[cursor++] = 0xE0;			// jmp rax
	return cursor;
}

NTSTATUS KctInjectDll(ULONG processId, ULONG tableIndex, PCWSTR dllPath,
	ULONGLONG userLoadLibraryA, SKIN_RELAY_INJECT_RESULT* result)
{
	PEPROCESS process = NULL;
	PVOID image = NULL, remoteImage = NULL, remoteBlock = NULL;
	PVOID peb;
	ULONG imageSize = 0, pathBytes;
	ULONG_PTR originalTable = 0;
	SIZE_T remoteImageSize;
	UCHAR stub[KCT_STUB_LIMIT];
	ULONGLONG table[SKIN_KCT_TABLE_ENTRIES];
	PUCHAR shellBuffer = NULL;
	ULONGLONG newTableAddress, stubAddress, pathAddress;
	ULONG stubLength;
	NTSTATUS status;

	if (result == NULL || processId == 0 || tableIndex >= SKIN_KCT_TABLE_ENTRIES || dllPath == NULL) return STATUS_INVALID_PARAMETER;
	if (userLoadLibraryA == 0 || userLoadLibraryA >= (ULONGLONG)MmUserProbeAddress) return STATUS_INVALID_PARAMETER;
	if (result->Size < sizeof(*result)) return STATUS_INVALID_PARAMETER;

	status = PsLookupProcessByProcessId(ULongToHandle(processId), &process);
	if (!NT_SUCCESS(status)) { KctReportStage(result, KctStageLookup, status); return status; }

	if (!KctImageMatches(process)) {
		status = STATUS_ACCESS_DENIED;
		KctReportStage(result, KctStageIdentity, status);
		goto done;
	}

	status = KctReadFileImage(dllPath, &image, &imageSize);
	if (!NT_SUCCESS(status)) { KctReportStage(result, KctStageReadFile, status); goto done; }
	status = KctValidateImage(image, imageSize);
	if (!NT_SUCCESS(status)) { KctReportStage(result, KctStageValidatePe, status); goto done; }

	remoteImageSize = imageSize;
	status = KctAllocateRemote(process, remoteImageSize, &remoteImage);
	if (!NT_SUCCESS(status)) { KctReportStage(result, KctStageAllocate, status); goto done; }
	status = KctCopyToTarget(process, remoteImage, image, imageSize);
	if (!NT_SUCCESS(status)) { KctReportStage(result, KctStageCopyImage, status); goto done; }

	status = KctAllocateRemote(process, KCT_REMOTE_BLOCK_SIZE, &remoteBlock);
	if (!NT_SUCCESS(status)) { KctReportStage(result, KctStageAllocate, status); goto done; }

	peb = PsGetProcessPeb(process);
	if (peb == NULL) { status = STATUS_NOT_FOUND; KctReportStage(result, KctStageReadPeb, status); goto done; }
	status = KctCopyFromTarget(process, (PUCHAR)peb + KCT_PEB_CALLBACK_OFFSET, &originalTable, sizeof(originalTable));
	if (!NT_SUCCESS(status)) { KctReportStage(result, KctStageReadPeb, status); goto done; }
	if (originalTable == 0) { status = STATUS_INVALID_ADDRESS; KctReportStage(result, KctStageReadTable, status); goto done; }

	status = KctCopyFromTarget(process, (PVOID)originalTable, table, sizeof(table));
	if (!NT_SUCCESS(status)) { KctReportStage(result, KctStageReadTable, status); goto done; }
	if (table[tableIndex] == 0) { status = STATUS_INVALID_ADDRESS; KctReportStage(result, KctStageReadTable, status); goto done; }

	pathBytes = (ULONG)((wcslen(dllPath) + 1) * sizeof(WCHAR));
	if (pathBytes > SKIN_KCT_MAX_PATH_CHARS * sizeof(WCHAR)) { status = STATUS_NAME_TOO_LONG; KctReportStage(result, KctStageWriteShell, status); goto done; }

	shellBuffer = ExAllocatePool2(POOL_FLAG_NON_PAGED, KCT_REMOTE_BLOCK_SIZE, KCT_TAG);
	if (shellBuffer == NULL) { status = STATUS_INSUFFICIENT_RESOURCES; KctReportStage(result, KctStageWriteShell, status); goto done; }
	RtlZeroMemory(shellBuffer, KCT_REMOTE_BLOCK_SIZE);

	stubAddress = (ULONGLONG)remoteBlock;
	pathAddress = (ULONGLONG)((PUCHAR)remoteBlock + KCT_PATH_OFFSET);
	newTableAddress = (ULONGLONG)((PUCHAR)remoteBlock + KCT_TABLE_OFFSET);
	stubLength = KctBuildStub(stub, pathAddress, userLoadLibraryA, table[tableIndex]);
	if (stubLength > KCT_STUB_LIMIT) { status = STATUS_INVALID_PARAMETER; KctReportStage(result, KctStageWriteShell, status); goto done; }
	RtlCopyMemory(shellBuffer, stub, stubLength);
	RtlCopyMemory(shellBuffer + KCT_PATH_OFFSET, dllPath, pathBytes);
	table[tableIndex] = stubAddress;
	RtlCopyMemory(shellBuffer + KCT_TABLE_OFFSET, table, sizeof(table));

	status = KctCopyToTarget(process, remoteBlock, shellBuffer, KCT_REMOTE_BLOCK_SIZE);
	if (!NT_SUCCESS(status)) { KctReportStage(result, KctStageWriteShell, status); goto done; }

	// Publish the new table only after the shell block is fully written.
	status = KctCopyToTarget(process, (PUCHAR)peb + KCT_PEB_CALLBACK_OFFSET, &newTableAddress, sizeof(newTableAddress));
	if (!NT_SUCCESS(status)) { KctReportStage(result, KctStagePatchPeb, status); goto done; }

	result->DllBase = (ULONGLONG)remoteImage;
	result->ShellBlock = (ULONGLONG)remoteBlock;
	result->NewTable = newTableAddress;
	result->OriginalTable = (ULONGLONG)originalTable;
	result->StubAddress = stubAddress;
	KctReportStage(result, KctStageDone, STATUS_SUCCESS);
	status = STATUS_SUCCESS;

done:
	if (shellBuffer != NULL) ExFreePoolWithTag(shellBuffer, KCT_TAG);
	if (image != NULL) ExFreePoolWithTag(image, KCT_TAG);
	ObDereferenceObject(process);
	return status;
}

NTSTATUS KctRestoreCallbackTable(ULONG processId, ULONGLONG originalTable)
{
	PEPROCESS process = NULL;
	PVOID peb;
	NTSTATUS status;

	if (processId == 0 || originalTable == 0) return STATUS_INVALID_PARAMETER;
	status = PsLookupProcessByProcessId(ULongToHandle(processId), &process);
	if (!NT_SUCCESS(status)) return status;
	if (!KctImageMatches(process)) { ObDereferenceObject(process); return STATUS_ACCESS_DENIED; }
	peb = PsGetProcessPeb(process);
	if (peb == NULL) { ObDereferenceObject(process); return STATUS_NOT_FOUND; }
	status = KctCopyToTarget(process, (PUCHAR)peb + KCT_PEB_CALLBACK_OFFSET, &originalTable, sizeof(originalTable));
	ObDereferenceObject(process);
	return status;
}
