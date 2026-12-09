#pragma once
// Opt-in code-branch fallbacks. The primary camera path writes game data fields; this
// path only flips single conditional branches when the data path is unavailable or the
// operator explicitly enables the fallback. All targets are resolved by AOB scan at
// runtime; no RVA is committed to the profile.
struct VisibilityPatch {
	BYTE* target = nullptr;
	BYTE original = 0;
	BYTE patched = 0;
	bool active = false;
};
static VisibilityPatch visibilityVision, visibilityTower;
static BYTE* visibilityAttack = nullptr;
static bool visibilityAttackEnabled = false;
static volatile LONG visibilityAttackDone = 0;
static volatile LONG visibilityAttackResult = 0;
static volatile LONG visibilityAttackEnable = 0;
static HHOOK visibilityAttackHook = nullptr;
static HWND visibilityAttackWindow = nullptr;
static UINT visibilityAttackMessage = 0;
static BYTE* visibilityAttackAddress = nullptr;

// 75 0E 48 8B 83 ?? ?? ?? ?? F3 0F 10 40 28
static const BYTE VisibilityVisionBytes[] = { 0x75,0x0E,0x48,0x8B,0x83,0,0,0,0,0xF3,0x0F,0x10,0x40,0x28 };
static const BYTE VisibilityVisionMask[] = { 1,1,1,1,1,0,0,0,0,1,1,1,1,1 };
// 75 ?? 85 C9 0F 85 ?? ?? ?? ?? E9 ?? ?? ?? ?? 85 C9 0F 84 ?? ?? ?? ?? 83 E9 01
static const BYTE VisibilityTowerBytes[] = { 0x75,0,0x85,0xC9,0x0F,0x85,0,0,0,0,0xE9,0,0,0,0,0x85,0xC9,0x0F,0x84,0,0,0,0,0x83,0xE9,0x01 };
static const BYTE VisibilityTowerMask[] = { 1,0,1,1,1,1,0,0,0,0,1,0,0,0,0,1,1,1,1,0,0,0,0,1,1,1 };
// 74 05 45 32 C9 EB 03 41 B1 01 BA 0C 00 00 00
static const BYTE VisibilityAttackBytes[] = { 0x74,0x05,0x45,0x32,0xC9,0xEB,0x03,0x41,0xB1,0x01,0xBA,0x0C,0x00,0x00,0x00 };
static const BYTE VisibilityAttackMask[] = { 1,1,1,1,1,1,1,1,1,1,1,1,1,1,1 };

static BYTE* visibilityScan(BYTE* start, size_t size, const BYTE* bytes, const BYTE* mask, size_t count) {
	if (!start || size < count) return nullptr;
	for (size_t n = 0;n + count <= size;n++) {
		if (mask[0] && start[n] != bytes[0]) continue;
		bool match = true;
		for (size_t k = 1;k < count;k++) {
			if (mask[k] && start[n + k] != bytes[k]) { match = false;break; }
		}
		if (match) return start + n;
	}
	return nullptr;
}
static bool visibilityFind(const BYTE* bytes, const BYTE* mask, size_t count, BYTE** hit) {
	BYTE* base = (BYTE*)GetModuleHandleW(nullptr);
	if (!base) return false;
	auto dos = (IMAGE_DOS_HEADER*)base;
	if (dos->e_magic != IMAGE_DOS_SIGNATURE) return false;
	auto nt = (IMAGE_NT_HEADERS64*)(base + dos->e_lfanew);
	if (nt->Signature != IMAGE_NT_SIGNATURE) return false;
	auto section = IMAGE_FIRST_SECTION(nt);
	for (int n = 0;n < nt->FileHeader.NumberOfSections;n++) {
		if (!(section[n].Characteristics & IMAGE_SCN_MEM_EXECUTE) || !section[n].Misc.VirtualSize) continue;
		BYTE* found = visibilityScan(base + section[n].VirtualAddress, section[n].Misc.VirtualSize, bytes, mask, count);
		if (found) { *hit = found;return true; }
	}
	return false;
}
static bool visibilityWriteByte(BYTE* address, BYTE expected, BYTE value) {
	if (!address || *address != expected) return false;
	DWORD old = 0;
	if (!VirtualProtect(address, 1, PAGE_EXECUTE_READWRITE, &old)) return false;
	*address = value;
	FlushInstructionCache(GetCurrentProcess(), address, 1);
	VirtualProtect(address, 1, old, &old);
	return true;
}
static bool visibilityWriteWord(BYTE* address, BYTE expected0, BYTE expected1, BYTE value0, BYTE value1) {
	if (!address || address[0] != expected0 || address[1] != expected1) return false;
	DWORD old = 0;
	if (!VirtualProtect(address, 2, PAGE_EXECUTE_READWRITE, &old)) return false;
	address[0] = value0;address[1] = value1;
	FlushInstructionCache(GetCurrentProcess(), address, 2);
	VirtualProtect(address, 2, old, &old);
	return true;
}
static BOOL CALLBACK visibilityWindowProc(HWND window, LPARAM context) {
	DWORD pid = 0;GetWindowThreadProcessId(window, &pid);
	if (pid != GetCurrentProcessId()) return TRUE;
	wchar_t name[64]{};
	if (!GetClassNameW(window, name, 64) || _wcsicmp(name, L"RiotWindowClass")) return TRUE;
	*(HWND*)context = window;
	return FALSE;
}
static LRESULT CALLBACK visibilityAttackProc(int code, WPARAM wParam, LPARAM lParam) {
	if (code == HC_ACTION && visibilityAttackAddress) {
		BYTE value = visibilityAttackEnable ? 0x05 : 0x00;
		if (visibilityWriteWord(visibilityAttackAddress, 0x74, 0x05, 0xEB, value)) {
			PostMessageW(visibilityAttackWindow, visibilityAttackMessage, 0, 0);
			visibilityWriteWord(visibilityAttackAddress, 0xEB, value, 0x74, 0x05);
			InterlockedExchange(&visibilityAttackResult, 1);
		}
		else InterlockedExchange(&visibilityAttackResult, -1);
		InterlockedExchange(&visibilityAttackDone, 1);
	}
	return CallNextHookEx(visibilityAttackHook, code, wParam, lParam);
}
static bool visibilitySetAttack(bool enable) {
	if (!visibilityAttack) return false;
	HWND window = nullptr;
	EnumWindows(visibilityWindowProc, (LPARAM)&window);
	if (!window) return false;
	DWORD thread = GetWindowThreadProcessId(window, nullptr);
	if (!thread) return false;
	visibilityAttackWindow = window;
	visibilityAttackMessage = RegisterWindowMessageW(L"evtToggleShowOverlayAttackRange");
	if (!visibilityAttackMessage) return false;
	visibilityAttackAddress = visibilityAttack;
	visibilityAttackEnable = enable ? 1 : 0;
	InterlockedExchange(&visibilityAttackDone, 0);
	InterlockedExchange(&visibilityAttackResult, 0);
	visibilityAttackHook = SetWindowsHookExW(WH_GETMESSAGE, visibilityAttackProc, nullptr, thread);
	if (!visibilityAttackHook) return false;
	PostMessageW(window, WM_NULL, 0, 0);
	for (int n = 0;n < 200 && InterlockedCompareExchange(&visibilityAttackDone, 0, 0) == 0;n++) Sleep(5);
	UnhookWindowsHookEx(visibilityAttackHook);
	visibilityAttackHook = nullptr;
	bool done = InterlockedCompareExchange(&visibilityAttackResult, 0, 0) == 1;
	if (done) visibilityAttackEnabled = enable;
	return done;
}
static bool visibilityEnsure(Request* r) {
	if (visibilityVision.target && visibilityTower.target && visibilityAttack) return true;
	if (!visibilityVision.target) {
		BYTE* hit = nullptr;
		if (!visibilityFind(VisibilityVisionBytes, VisibilityVisionMask, sizeof(VisibilityVisionBytes), &hit) || hit[0] != 0x75) { fail(r, "vision_signature_not_found", "scan");return false; }
		visibilityVision.target = hit;visibilityVision.original = 0x75;visibilityVision.patched = 0x74;
	}
	if (!visibilityTower.target) {
		BYTE* hit = nullptr;
		if (!visibilityFind(VisibilityTowerBytes, VisibilityTowerMask, sizeof(VisibilityTowerBytes), &hit) || hit[0] != 0x75) { fail(r, "tower_signature_not_found", "scan");return false; }
		visibilityTower.target = hit;visibilityTower.original = 0x75;visibilityTower.patched = 0xEB;
	}
	if (!visibilityAttack) {
		BYTE* hit = nullptr;
		if (!visibilityFind(VisibilityAttackBytes, VisibilityAttackMask, sizeof(VisibilityAttackBytes), &hit) || hit[0] != 0x74 || hit[1] != 0x05) { fail(r, "attack_signature_not_found", "scan");return false; }
		visibilityAttack = hit;
	}
	return true;
}
static bool visibilityApply(VisibilityPatch* patch, bool enable) {
	if (!patch->target) return false;
	if (enable == patch->active) return true;
	if (enable) {
		if (!visibilityWriteByte(patch->target, patch->original, patch->patched)) return false;
		patch->active = true;
	}
	else {
		if (!visibilityWriteByte(patch->target, patch->patched, patch->original)) return false;
		patch->active = false;
	}
	return true;
}
static void visibilityStatus(Writer* writer) {
	append(writer, "{\"ok\":true,\"independent\":true,\"original_required\":false,\"visibility_status\":true");
	append(writer, ",\"vision_fallback\":%s,\"tower_range\":%s,\"attack_range\":%s",
		visibilityVision.active ? "true" : "false", visibilityTower.active ? "true" : "false",
		visibilityAttackEnabled ? "true" : "false");
	if (visibilityVision.target) append(writer, ",\"vision_target\":\"0x%llX\"", (unsigned long long)(uintptr_t)visibilityVision.target);
	else append(writer, ",\"vision_target\":\"\"");
	if (visibilityTower.target) append(writer, ",\"tower_target\":\"0x%llX\"", (unsigned long long)(uintptr_t)visibilityTower.target);
	else append(writer, ",\"tower_target\":\"\"");
	if (visibilityAttack) append(writer, ",\"attack_target\":\"0x%llX\"", (unsigned long long)(uintptr_t)visibilityAttack);
	else append(writer, ",\"attack_target\":\"\"");
	append(writer, ",\"state_verified\":true}");
}
static void visibilityCommand(Request* r) {
	Writer writer{ r->result,0,sizeof(r->result),false };
	if (r->command == 24) { visibilityStatus(&writer);if (writer.failed)fail(r, "reply_too_large");return; }
	bool enable = r->index != 0;
	__try {
		if (!visibilityEnsure(r))return;
		bool ok = false;
		if (r->command == 25) ok = visibilityApply(&visibilityVision, enable);
		else if (r->command == 26) ok = visibilityApply(&visibilityTower, enable);
		else if (r->command == 27) ok = visibilitySetAttack(enable);
		if (!ok) { fail(r, "range_patch_not_verified", "call", false);return; }
		append(&writer, "{\"ok\":true,\"independent\":true,\"original_required\":false,\"invoked\":true,\"state_verified\":true");
		append(&writer, ",\"vision_fallback\":%s,\"tower_range\":%s,\"attack_range\":%s",
			visibilityVision.active ? "true" : "false", visibilityTower.active ? "true" : "false",
			visibilityAttackEnabled ? "true" : "false");
		if (visibilityVision.target) append(&writer, ",\"vision_target\":\"0x%llX\"", (unsigned long long)(uintptr_t)visibilityVision.target);
		if (visibilityTower.target) append(&writer, ",\"tower_target\":\"0x%llX\"", (unsigned long long)(uintptr_t)visibilityTower.target);
		if (visibilityAttack) append(&writer, ",\"attack_target\":\"0x%llX\"", (unsigned long long)(uintptr_t)visibilityAttack);
		append(&writer, "}");
		if (writer.failed)fail(r, "reply_too_large");
	}
	__except (EXCEPTION_EXECUTE_HANDLER) { fail(r, "range_access_failed", "read", false); }
}
