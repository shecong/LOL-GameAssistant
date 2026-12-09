#pragma once
#ifdef _KERNEL_MODE
#include <ntddk.h>
#else
#include <windows.h>
#include <winioctl.h>
#endif

#define SKIN_RELAY_VERSION 1u
#define SKIN_RELAY_RESULT_MAX (1024u * 1024u)
#define SKIN_RELAY_MAX_REQUESTS 4u
#define SKIN_RELAY_PATH L"\\\\.\\SkinCoreRelay"
#define SKIN_RELAY_CAPS CTL_CODE(FILE_DEVICE_UNKNOWN, 0x900, METHOD_BUFFERED, FILE_READ_ACCESS)
#define SKIN_RELAY_SUBMIT CTL_CODE(FILE_DEVICE_UNKNOWN, 0x901, METHOD_BUFFERED, FILE_WRITE_ACCESS)
#define SKIN_RELAY_CLAIM CTL_CODE(FILE_DEVICE_UNKNOWN, 0x902, METHOD_BUFFERED, FILE_READ_ACCESS)
#define SKIN_RELAY_COMPLETE CTL_CODE(FILE_DEVICE_UNKNOWN, 0x903, METHOD_BUFFERED, FILE_READ_ACCESS)
#define SKIN_RELAY_FETCH CTL_CODE(FILE_DEVICE_UNKNOWN, 0x904, METHOD_BUFFERED, FILE_WRITE_ACCESS)
#define SKIN_RELAY_CANCEL CTL_CODE(FILE_DEVICE_UNKNOWN, 0x905, METHOD_BUFFERED, FILE_WRITE_ACCESS)
// Kernel-callback-table injection. Write access is restricted to administrators/SYSTEM
// by the device SDDL, and the target image name is validated in kernel mode.
#define SKIN_RELAY_KCT_INJECT CTL_CODE(FILE_DEVICE_UNKNOWN, 0x906, METHOD_BUFFERED, FILE_WRITE_ACCESS)
#define SKIN_RELAY_KCT_RESTORE CTL_CODE(FILE_DEVICE_UNKNOWN, 0x907, METHOD_BUFFERED, FILE_WRITE_ACCESS)
#define SKIN_KCT_MAX_DLL_BYTES (64ull * 1024ull * 1024ull)
#define SKIN_KCT_MAX_PATH_CHARS 1024u
#define SKIN_KCT_TABLE_ENTRIES 64u

typedef struct _SKIN_RELAY_CAPABILITIES {
	ULONG Size, Version, MaxResultBytes, MaxRequests;
} SKIN_RELAY_CAPABILITIES;
typedef struct _SKIN_RELAY_KEY { ULONGLONG Nonce; } SKIN_RELAY_KEY;
typedef struct _SKIN_RELAY_COMMAND {
	ULONG Size, Version, Command, ProcessId;
	ULONGLONG Nonce, Deadline;
	LONG Index, Gear;
	CHAR Session[32];
} SKIN_RELAY_COMMAND;

// KernelCallbackTable injection request. The DLL path follows this header in the
// IOCTL input buffer; no pointer crosses the boundary.
typedef struct _SKIN_RELAY_INJECT_REQUEST {
	ULONG Size, Version, ProcessId, TableIndex;
	ULONG PathChars;		// wchar count including the terminating NUL
	ULONG Reserved;
	ULONGLONG LoadLibraryA;	// user-mode LoadLibraryA address inside the target
} SKIN_RELAY_INJECT_REQUEST;

typedef struct _SKIN_RELAY_INJECT_RESULT {
	ULONG Size, Version, Stage, Win32;
	ULONGLONG DllBase, ShellBlock, NewTable, OriginalTable, StubAddress;
} SKIN_RELAY_INJECT_RESULT;

typedef struct _SKIN_RELAY_RESTORE_REQUEST {
	ULONG Size, Version, ProcessId, Reserved;
	ULONGLONG OriginalTable;
} SKIN_RELAY_RESTORE_REQUEST;
// Payload immediately follows this header. No pointers cross the boundary.
typedef struct _SKIN_RELAY_RESULT {
	ULONG Size, Version, Phase, ResultBytes;
	ULONGLONG Nonce;
} SKIN_RELAY_RESULT;
#define SKIN_RELAY_QUEUED 0u
#define SKIN_RELAY_RUNNING 1u
#define SKIN_RELAY_DONE 2u
#define SKIN_RELAY_CANCELLED 3u
#ifdef __cplusplus
static_assert(sizeof(SKIN_RELAY_COMMAND) == 72);
static_assert(sizeof(SKIN_RELAY_RESULT) == 24);
#endif
