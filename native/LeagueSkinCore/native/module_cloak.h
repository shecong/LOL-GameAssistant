#pragma once
#include <windows.h>
#include <winternl.h>

// Best-effort removal of this DLL from the target process' PEB module lists. The host
// process is left untouched; only an injected copy inside the game process is cloaked.
// Entries are relinked in DllMain(PROCESS_DETACH) so FreeLibrary/unhook keeps working.
// Layouts below match the 64-bit PEB_LDR_DATA / LDR_DATA_TABLE_ENTRY prefix used by Windows.
struct CloakLdrEntry {
	LIST_ENTRY InLoadOrderLinks;
	LIST_ENTRY InMemoryOrderLinks;
	LIST_ENTRY InInitializationOrderLinks;
	PVOID DllBase;
	PVOID EntryPoint;
	ULONG SizeOfImage;
	UNICODE_STRING FullDllName;
	UNICODE_STRING BaseDllName;
};

struct CloakLdrData {
	ULONG Length;
	BOOLEAN Initialized;
	PVOID SsHandle;
	LIST_ENTRY InLoadOrderModuleList;
	LIST_ENTRY InMemoryOrderModuleList;
	LIST_ENTRY InInitializationOrderModuleList;
};

static CloakLdrEntry* g_cloakEntry = nullptr;
static LIST_ENTRY* g_cloakHeads[3] = { nullptr, nullptr, nullptr };
static bool g_cloakTried = false;

static void cloakUnlink(LIST_ENTRY* entry) {
	entry->Blink->Flink = entry->Flink;
	entry->Flink->Blink = entry->Blink;
	entry->Flink = entry->Blink = entry;
}

static void cloakInsertTail(LIST_ENTRY* head, LIST_ENTRY* entry) {
	entry->Flink = head;
	entry->Blink = head->Blink;
	head->Blink->Flink = entry;
	head->Blink = entry;
}

static bool cloakInGameProcess() {
	wchar_t image[32768];
	DWORD n = GetModuleFileNameW(nullptr, image, 32768);
	if (!n || n >= 32768) return false;
	const wchar_t* name = wcsrchr(image, L'\\');
	name = name ? name + 1 : image;
	return _wcsicmp(name, L"League of Legends.exe") == 0;
}

static CloakLdrData* cloakLdr() {
	auto peb = (PEB*)NtCurrentTeb()->ProcessEnvironmentBlock;
	if (!peb) return nullptr;
	return (CloakLdrData*)peb->Ldr;
}

static CloakLdrEntry* cloakFindEntry(CloakLdrData* ldr, HMODULE module) {
	LIST_ENTRY* head = &ldr->InLoadOrderModuleList;
	for (LIST_ENTRY* current = head->Flink; current && current != head; current = current->Flink) {
		CloakLdrEntry* candidate = CONTAINING_RECORD(current, CloakLdrEntry, InLoadOrderLinks);
		if (candidate->DllBase == module) return candidate;
	}
	return nullptr;
}

static void cloakCurrentModule() {
	if (g_cloakTried || !cloakInGameProcess()) return;
	g_cloakTried = true;
	HMODULE module = nullptr;
	if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
		(LPCWSTR)&cloakCurrentModule, &module)) return;
	// Pin the in-game copy so unhooking does not race the unload path with the hidden
	// module entry. The host's own copy is never cloaked and still unloads normally.
	HMODULE pinned = nullptr;
	GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
		(LPCWSTR)&cloakCurrentModule, &pinned);
	CloakLdrData* ldr = cloakLdr();
	if (!ldr) return;
	CloakLdrEntry* found = cloakFindEntry(ldr, module);
	if (!found) return;
	g_cloakHeads[0] = &ldr->InLoadOrderModuleList;
	g_cloakHeads[1] = &ldr->InMemoryOrderModuleList;
	g_cloakHeads[2] = &ldr->InInitializationOrderModuleList;
	cloakUnlink(&found->InLoadOrderLinks);
	cloakUnlink(&found->InMemoryOrderLinks);
	cloakUnlink(&found->InInitializationOrderLinks);
	g_cloakEntry = found;
}

static void uncloakCurrentModule() {
	if (!g_cloakEntry) return;
	CloakLdrEntry* entry = g_cloakEntry;
	g_cloakEntry = nullptr;
	if (!cloakInGameProcess()) return;
	if (g_cloakHeads[0]) cloakInsertTail(g_cloakHeads[0], &entry->InLoadOrderLinks);
	if (g_cloakHeads[1]) cloakInsertTail(g_cloakHeads[1], &entry->InMemoryOrderLinks);
	if (g_cloakHeads[2]) cloakInsertTail(g_cloakHeads[2], &entry->InInitializationOrderLinks);
}

static DWORD WINAPI cloakWorker(LPVOID) {
	cloakCurrentModule();
	return 0;
}
