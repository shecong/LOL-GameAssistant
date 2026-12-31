#pragma once
#include <windows.h>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <cstdlib>
#include <cwchar>

// Per-install runtime namespace and protocol constants. The desktop app writes scope.txt next
// to the staged host/DLL; both native sides read the same values so the channel names and
// message constants are not compiled-in signatures.
struct SkinRuntimeScope {
	wchar_t ns[48];
	wchar_t dll[260];
	DWORD magic, message, mailbox;
};

static SkinRuntimeScope g_skinScopeValues{};
static HMODULE g_skinScopeModule = nullptr;
static bool g_skinScopeLoaded = false;

static uint64_t skinScopeHash(const wchar_t* text) {
	uint64_t h = 0xcbf29ce484222325ULL;
	for (const wchar_t* p = text; p && *p; ++p) { h ^= (uint16_t)*p; h *= 0x100000001b3ULL; }
	return h;
}

static void skinScopeDir(wchar_t* dir, size_t chars) {
	wchar_t path[32768];
	DWORD n = GetModuleFileNameW(g_skinScopeModule, path, 32768);
	if (!n || n >= 32768) { wcscpy_s(dir, chars, L"."); return; }
	wchar_t* slash = wcsrchr(path, L'\\');
	if (slash) *(slash + 1) = 0; else path[0] = 0;
	wcscpy_s(dir, chars, path);
}

static bool skinScopeReadFile(const wchar_t* dir, SkinRuntimeScope* out) {
	wchar_t path[32768];
	swprintf_s(path, L"%sscope.txt", dir);
	HANDLE file = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
		nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
	if (file == INVALID_HANDLE_VALUE) return false;
	char text[2048]{};
	DWORD read = 0;
	bool ok = ReadFile(file, text, sizeof(text) - 1, &read, nullptr) != FALSE;
	CloseHandle(file);
	if (!ok) return false;
	bool haveNs = false, haveDll = false, haveMagic = false, haveMessage = false, haveMailbox = false;
	for (char* line = text; line && *line;) {
		char* next = strchr(line, '\n');
		if (next) *next++ = 0;
		char* cr = strchr(line, '\r');
		if (cr) *cr = 0;
		char* eq = strchr(line, '=');
		if (!eq) { line = next; continue; }
		*eq = 0;
		char* key = line;
		char* value = eq + 1;
		if (!strcmp(key, "namespace") && *value) {
			if (MultiByteToWideChar(CP_UTF8, 0, value, -1, out->ns, 48) > 0) haveNs = true;
		} else if (!strcmp(key, "dll") && *value) {
			if (MultiByteToWideChar(CP_UTF8, 0, value, -1, out->dll, 260) > 0) haveDll = true;
		} else if (!strcmp(key, "magic")) {
			out->magic = (DWORD)strtoul(value, nullptr, 16);
			haveMagic = out->magic != 0;
		} else if (!strcmp(key, "message")) {
			out->message = (DWORD)strtoul(value, nullptr, 16);
			haveMessage = out->message != 0;
		} else if (!strcmp(key, "mailbox")) {
			out->mailbox = (DWORD)strtoul(value, nullptr, 16);
			haveMailbox = out->mailbox != 0;
		}
		line = next;
	}
	return haveNs && haveDll && haveMagic && haveMessage && haveMailbox;
}

static const SkinRuntimeScope& skinScope() {
	if (g_skinScopeLoaded) return g_skinScopeValues;
	g_skinScopeLoaded = true;
	wchar_t dir[32768];
	skinScopeDir(dir, 32768);
	if (skinScopeReadFile(dir, &g_skinScopeValues)) return g_skinScopeValues;
	// Deterministic fallback from the module directory: no fixed channel or protocol names.
	uint64_t h = skinScopeHash(dir);
	swprintf_s(g_skinScopeValues.ns, L"%08x", (unsigned)(h & 0xffffffffu));
	wcscpy_s(g_skinScopeValues.dll, L"league-skin-core.dll");
	g_skinScopeValues.magic = (DWORD)(h ^ (h >> 32)) | 1u;
	g_skinScopeValues.message = 0x8000u + (DWORD)((h >> 7) & 0x3ffu);
	g_skinScopeValues.mailbox = (DWORD)((h * 0x9e3779b97f4a7c15ULL) >> 32) | 1u;
	return g_skinScopeValues;
}

static const wchar_t* skinNamespace() { return skinScope().ns; }
static const wchar_t* skinCoreDllName() { return skinScope().dll; }
static DWORD skinMagic() { return skinScope().magic; }
static UINT skinBridgeMessage() { return (UINT)skinScope().message; }
static DWORD skinMailboxMagic() { return skinScope().mailbox; }
