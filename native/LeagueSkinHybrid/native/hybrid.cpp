// Reuse the existing game executor; no game function runs in kernel mode.
// The foreign path keeps the self-driven delivery (mailbox + remote-thread fallback);
// the classic build must not define this or ACE terminates the game.
#define SKIN_CORE_SELF_DRIVEN 1
#ifdef BUILD_HOST
#define main classic_host_main
#endif
#include "../../LeagueSkinCore/native/core.cpp"
#ifdef BUILD_HOST
#undef main
#endif
#include "../../SkinCoreRelay/public.h"
constexpr UINT KernelMessage = WM_APP + 0x53a;
#include "kernel_channel.h"
#ifdef BUILD_HOST
#include <vector>
// Wide command line parsing: the assistant may live under a non-ASCII path, so the
// DLL path must not round-trip through the ANSI argv conversion.
static const wchar_t* wideArgument(int index)
{
	static const wchar_t* pointers[16];
	static int parsed = 0, count = 0;
	if (!parsed) {
		const wchar_t* cursor = GetCommandLineW();
		while (*cursor && count < 16) {
			while (*cursor == L' ' || *cursor == L'\t') cursor++;
			if (!*cursor) break;
			bool quoted = *cursor == L'"';
			if (quoted) cursor++;
			pointers[count++] = cursor;
			if (quoted) { while (*cursor && *cursor != L'"') cursor++; if (*cursor) cursor++; }
			else { while (*cursor && *cursor != L' ' && *cursor != L'\t') cursor++; if (*cursor) cursor++; }
		}
		parsed = 1;
	}
	return index < count ? pointers[index] : nullptr;
}

// KernelCallbackTable injection: the driver maps KctLoader.dll into the game and rewrites
// the target PEB; this process only submits the request and posts the trigger message.
// LoadLibraryA's address is stable across processes on the same boot, so the value
// resolved here is valid inside the game.
static int kctInject()
{
	const wchar_t* dllPath = wideArgument(2);
	if (dllPath == nullptr || *dllPath == 0) return error("invalid_path", ERROR_INVALID_PARAMETER);
	size_t chars = wcslen(dllPath) + 1;
	if (chars < 2 || chars > SKIN_KCT_MAX_PATH_CHARS) return error("invalid_path", ERROR_FILENAME_EXCED_RANGE);
	// Device first: on machines without the signed driver this reports the actionable error.
	HANDLE device = CreateFileW(lgaRelayDevicePath(), GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, 0, nullptr);
	if (device == INVALID_HANDLE_VALUE) return error("kernel_driver_unavailable", GetLastError());
	if (!discoverGameWindow()) { CloseHandle(device); return error("game_window_not_found", ERROR_NOT_FOUND, "window_discovery"); }
	DWORD pid = windowDiscovery.selected.pid;
	HMODULE kernel32Module = GetModuleHandleW(L"kernel32.dll");
	FARPROC loadLibraryA = kernel32Module ? GetProcAddress(kernel32Module, "LoadLibraryA") : nullptr;
	if (!loadLibraryA) { CloseHandle(device); return error("loadlibrary_unavailable", ERROR_NOT_FOUND); }

	size_t inputSize = sizeof(SKIN_RELAY_INJECT_REQUEST) + chars * sizeof(wchar_t);
	std::vector<char> input(inputSize, 0);
	SKIN_RELAY_INJECT_REQUEST* request = reinterpret_cast<SKIN_RELAY_INJECT_REQUEST*>(input.data());
	request->Size = sizeof(*request);
	request->Version = SKIN_RELAY_VERSION;
	request->ProcessId = pid;
	request->TableIndex = 0;	// fnCOPYDATA: dispatched by WM_COPYDATA
	request->PathChars = (ULONG)chars;
	request->LoadLibraryA = (ULONGLONG)loadLibraryA;
	memcpy(input.data() + sizeof(*request), dllPath, chars * sizeof(wchar_t));

	SKIN_RELAY_INJECT_RESULT result{};
	DWORD returned = 0;
	BOOL ok = DeviceIoControl(device, SKIN_RELAY_KCT_INJECT, input.data(), (DWORD)inputSize,
		&result, sizeof(result), &returned, nullptr);
	DWORD lastError = GetLastError();
	CloseHandle(device);
	if (!ok) return error("kct_inject_failed", lastError);

	COPYDATASTRUCT payload{ 0x4C534B43u, 0, nullptr };
	DWORD_PTR messageResult = 0;
	DWORD_PTR sent = SendMessageTimeoutW(windowDiscovery.selected.window, WM_COPYDATA, 0,
		(LPARAM)&payload, SMTO_ABORTIFHUNG | SMTO_BLOCK, 2000, &messageResult);
	printf("{\"ok\":true,\"independent\":true,\"original_required\":false,\"backend\":\"kernel_callback_table\","
		"\"stage\":%lu,\"pid\":%lu,\"dll_base\":%llu,\"shell_block\":%llu,\"new_table\":%llu,"
		"\"original_table\":%llu,\"stub\":%llu,\"triggered\":%s}\n",
		result.Stage, (unsigned long)pid, (unsigned long long)result.DllBase,
		(unsigned long long)result.ShellBlock, (unsigned long long)result.NewTable,
		(unsigned long long)result.OriginalTable, (unsigned long long)result.StubAddress,
		sent ? "true" : "false");
	return 0;
}

int main(int argc, char** argv) {
	if (argc == 2 && !strcmp(argv[1], "driver-status")) {
		HANDLE device = CreateFileW(lgaRelayDevicePath(), GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, 0, nullptr);
		if (device == INVALID_HANDLE_VALUE) return error("kernel_driver_unavailable", GetLastError());
		bool ready = relayCaps(device); CloseHandle(device);
		if (!ready) return error("kernel_protocol_mismatch", ERROR_REVISION_MISMATCH);
		puts("{\"ok\":true,\"independent\":true,\"original_required\":false,\"backend\":\"kernel_relay\",\"driver_ready\":true}"); return 0;
	}
	if (argc == 3 && !strcmp(argv[1], "module-state")) {
		int pid = 0; if (!integer(argv[2], 1, 2147483647, &pid)) return error("invalid_process", ERROR_INVALID_PARAMETER);
		return moduleState((DWORD)pid);
	}
	if (argc == 3 && !strcmp(argv[1], "kct-inject")) return kctInject();
	DWORD command = 99;int index = -1, gear = -1;const char* session = "";
	if (argc == 2 && !strcmp(argv[1], "status")) command = 6;
	if (argc == 2 && !strcmp(argv[1], "catalog")) command = 7;
	if (argc == 2 && !strcmp(argv[1], "inventory")) command = 10;
	if (argc == 2 && !strcmp(argv[1], "object-probe")) command = 11;
	if (argc == 2 && !strcmp(argv[1], "object-catalog")) command = 12;
	if (argc == 2 && !strcmp(argv[1], "camera-status")) command = 15;
	if (argc == 4 && !strcmp(argv[1], "camera-view")) {
		command = 17;session = argv[2];char* end = nullptr;float selected = strtof(argv[3], &end);
		if (end == argv[3] || *end || !validCameraView(selected))return error("invalid_camera_distance", ERROR_INVALID_PARAMETER);
		index = cameraBits(selected);
	}
	if (argc == 5 && !strcmp(argv[1], "camera")) {
		command = 16;session = argv[2];char* end1 = nullptr, * end2 = nullptr;
		float selected = strtof(argv[3], &end1), expected = strtof(argv[4], &end2);
		if (end1 == argv[3] || *end1 || end2 == argv[4] || *end2 || !cameraDistance(selected) || !cameraDistance(expected))return error("invalid_camera_distance", ERROR_INVALID_PARAMETER);
		index = cameraBits(selected);gear = cameraBits(expected);
	}
	if (argc == 5 && (!strcmp(argv[1], "objects") || !strcmp(argv[1], "objects-restore"))) { command = !strcmp(argv[1], "objects") ? 13 : 14;session = argv[2];if (!integer(argv[3], -1, command == 13 ? 10 : 10000, &index) || !integer(argv[4], -1, 1000, &gear))return error("invalid_object_selection", ERROR_INVALID_PARAMETER); }
	if (argc == 3 && !strcmp(argv[1], "inventory")) { command = 10;if (!integer(argv[2], 0, 9999, &index))return error("invalid_entry", ERROR_INVALID_PARAMETER); }
	if (argc == 5 && !strcmp(argv[1], "entry")) { command = 8;session = argv[2];if (!integer(argv[3], 0, 999, &index) || !integer(argv[4], -1, 127, &gear))return error("invalid_entry", ERROR_INVALID_PARAMETER); }
	if (argc == 3 && !strcmp(argv[1], "restore")) { command = 9;session = argv[2]; }
	if (command == 99 || strlen(session) >= 32) return error("invalid_request", ERROR_INVALID_PARAMETER);
	if (command == 8 || command == 9 || command == 13 || command == 14 || command == 16 || command == 17) {
		if (strlen(session) != 16) return error("invalid_session", ERROR_INVALID_PARAMETER);
		for (const char* p = session;*p;p++) if (!((*p >= '0' && *p <= '9') || (*p >= 'a' && *p <= 'f'))) return error("invalid_session", ERROR_INVALID_PARAMETER);
	}
	if (!discoverGameWindow())return error("game_window_not_found", ERROR_NOT_FOUND, "window_discovery");
	if (!gameWindowReady() && !waitReadyGameWindow(12, 250))return error("game_window_not_ready", ERROR_INVALID_WINDOW_HANDLE, "window_discovery");
	DWORD pid = windowDiscovery.selected.pid, thread = windowDiscovery.selected.thread;uint64_t nonce = 0;
	if (BCryptGenRandom(nullptr, (PUCHAR)&nonce, sizeof(nonce), BCRYPT_USE_SYSTEM_PREFERRED_RNG) < 0) return error("nonce_failed", ERROR_INVALID_DATA);
	diagnosticPid = pid;diagnosticThread = thread;diagnosticNonce = nonce;
	SKIN_RELAY_COMMAND request{};
	request.Size = sizeof(request); request.Version = SKIN_RELAY_VERSION; request.Command = command; request.ProcessId = pid;
	request.Nonce = nonce; request.Deadline = GetTickCount64() + 5000; request.Index = index; request.Gear = gear;
	strcpy_s(request.Session, session);
	return kernelHost(request, thread, windowDiscovery.selected.window);
}
#endif