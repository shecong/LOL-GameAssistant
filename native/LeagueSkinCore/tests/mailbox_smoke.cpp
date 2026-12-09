// mailbox_smoke.cpp — proves the self-driven delivery path without a game window:
// loads league-skin-core.dll in this process, posts a request through the mailbox and
// waits for the result event. The DLL should claim, execute (status will fail without a
// game) and signal — the point is that no window hook was ever installed.
#include <windows.h>
#include <cstdio>
#include <cstdint>

constexpr DWORD Protocol = 2, Magic = 0x4c53434b, MailboxMagic = 0x4c53434d;

constexpr size_t ReplySize = 1024 * 1024;
struct Request {
	DWORD magic, version, command, pid;
	uint64_t nonce, deadline;
	volatile LONG phase;
	int index, gear;
	char session[32], result[ReplySize];
};

struct Mailbox { DWORD magic, version, pid, reserved; uint64_t nonce; };

static void RequestNames(DWORD pid, uint64_t nonce, wchar_t* mapping, wchar_t* event) {
	swprintf_s(mapping, 128, L"Local\\LeagueSkinCore.Auto.v1.Request.%lu.%016llx", pid, nonce);
	swprintf_s(event, 128, L"Local\\LeagueSkinCore.Auto.v1.Result.%lu.%016llx", pid, nonce);
}
static void MailboxNames(DWORD pid, wchar_t* mapping, wchar_t* event) {
	swprintf_s(mapping, 128, L"Local\\LeagueSkinCore.Auto.v1.MailboxData.%lu", pid);
	swprintf_s(event, 128, L"Local\\LeagueSkinCore.Auto.v1.Mailbox.%lu", pid);
}

int main(int argc, char** argv) {
	const wchar_t* dllPath = argc > 1 ? nullptr : L"league-skin-core.dll";
	wchar_t widePath[MAX_PATH];
	if (argc > 1) MultiByteToWideChar(CP_ACP, 0, argv[1], -1, widePath, MAX_PATH);
	if (argc > 1) dllPath = widePath;

	HMODULE dll = LoadLibraryW(dllPath);
	if (!dll) { printf("load failed %lu\n", GetLastError()); return 2; }

	DWORD pid = GetCurrentProcessId();
	uint64_t nonce = 0x1122334455667788ull;
	wchar_t mappingName[128], eventName[128], boxMap[128], boxEvent[128];
	RequestNames(pid, nonce, mappingName, eventName);
	MailboxNames(pid, boxMap, boxEvent);

	HANDLE file = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, sizeof(Request), mappingName);
	HANDLE signal = CreateEventW(nullptr, TRUE, FALSE, eventName);
	if (!file || !signal) { printf("channel failed %lu\n", GetLastError()); return 3; }
	auto r = (Request*)MapViewOfFile(file, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(Request));
	if (!r) { printf("map failed %lu\n", GetLastError()); return 4; }
	r->magic = Magic; r->version = Protocol; r->command = 6; r->pid = pid; r->nonce = nonce;
	r->deadline = GetTickCount64() + 5000; r->index = -1; r->gear = -1; r->phase = 0; r->result[0] = 0;

	// Wait for the DLL worker to publish its mailbox (it starts in DllMain).
	HANDLE boxSignal = nullptr;
	for (int attempt = 0; attempt < 40 && !boxSignal; attempt++) {
		boxSignal = OpenEventW(EVENT_MODIFY_STATE, FALSE, boxEvent);
		if (!boxSignal) Sleep(50);
	}
	if (!boxSignal) { printf("mailbox event missing (worker not started)\n"); return 5; }
	HANDLE boxFile = OpenFileMappingW(FILE_MAP_ALL_ACCESS, FALSE, boxMap);
	if (!boxFile) { printf("mailbox mapping missing\n"); return 6; }
	auto box = (Mailbox*)MapViewOfFile(boxFile, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(Mailbox));
	if (!box || box->magic != MailboxMagic || box->pid != pid) { printf("mailbox invalid\n"); return 7; }
	box->nonce = nonce;
	if (!SetEvent(boxSignal)) { printf("mailbox signal failed %lu\n", GetLastError()); return 8; }

	DWORD wait = WaitForSingleObject(signal, 4000);
	printf("wait=%lu phase=%ld head=%.120s\n", wait, r->phase, r->result);
	bool delivered = wait == WAIT_OBJECT_0 && r->phase == 2 && r->result[0] != 0;
	printf(delivered ? "{\"ok\":true,\"mailbox_delivery\":true}\n" : "{\"ok\":false,\"mailbox_delivery\":false}\n");
	return delivered ? 0 : 9;
}
