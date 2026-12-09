#pragma once
#include "public.h"

#ifdef _KERNEL_MODE

// KernelCallbackTable injection stages, reported back to user mode for diagnostics.
typedef enum _KCT_STAGE {
	KctStageNone = 0,
	KctStageLookup = 1,
	KctStageIdentity = 2,
	KctStageReadFile = 3,
	KctStageValidatePe = 4,
	KctStageAllocate = 5,
	KctStageCopyImage = 6,
	KctStageReadPeb = 7,
	KctStageReadTable = 8,
	KctStageWriteShell = 9,
	KctStagePatchPeb = 10,
	KctStageDone = 11
} KCT_STAGE;

NTSTATUS KctInjectDll(ULONG processId, ULONG tableIndex, PCWSTR dllPath,
	ULONGLONG userLoadLibraryA, SKIN_RELAY_INJECT_RESULT* result);

NTSTATUS KctRestoreCallbackTable(ULONG processId, ULONGLONG originalTable);

#endif
