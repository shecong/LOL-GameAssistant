// KctLoader.dll — payload bootstrapper for the KernelCallbackTable path.
//
// The kernel maps this DLL into League of Legends.exe and the WM_COPYDATA dispatch runs
// a stub that calls LoadLibraryA on this file. DllMain then loads the real executor
// (league-skin-core.dll, same directory) and installs its WH_GETMESSAGE hook on the
// thread that performed the load, which is the game's UI/dispatch thread.
//
// A single-instance named event prevents a second WM_COPYDATA from double-hooking.
#include <windows.h>
#include <stdio.h>
#include <wchar.h>
#include <string.h>

#define LOADER_LOG_MAX 512

static HINSTANCE g_self;
static HMODULE g_core;
static HHOOK g_hook;
static HANDLE g_instance;
static DWORD g_attachThread;

// The staged runtime directory carries scope.txt with the per-install DLL file name.
// Fall back to the build name for direct Tools/ usage.
static void LoaderCoreName(wchar_t* name, size_t chars)
{
	wcscpy_s(name, chars, L"league-skin-core.dll");
	wchar_t path[MAX_PATH];
	DWORD length = GetModuleFileNameW(g_self, path, MAX_PATH);
	if (length == 0 || length >= MAX_PATH) return;
	wchar_t* slash = wcsrchr(path, L'\\');
	if (slash == NULL) return;
	slash[1] = 0;
	if (wcslen(path) + 12 >= MAX_PATH) return;
	wcscat_s(path, MAX_PATH, L"scope.txt");
	HANDLE file = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
	if (file == INVALID_HANDLE_VALUE) return;
	char text[2048] = { 0 };
	DWORD read = 0;
	if (ReadFile(file, text, sizeof(text) - 1, &read, NULL) && read > 0)
	{
		char* line = text;
		while (line && *line)
		{
			char* next = strchr(line, '\n');
			if (next) *next++ = 0;
			char* cr = strchr(line, '\r');
			if (cr) *cr = 0;
			if (strncmp(line, "dll=", 4) == 0 && line[4] != 0)
			{
				if (MultiByteToWideChar(CP_UTF8, 0, line + 4, -1, name, (int)chars) <= 0)
					wcscpy_s(name, chars, L"league-skin-core.dll");
				break;
			}
			line = next;
		}
	}
	CloseHandle(file);
}

static void LoaderLog(const wchar_t* stage, DWORD code)
{
	wchar_t path[MAX_PATH];
	DWORD length = GetTempPathW(MAX_PATH, path);
	if (length == 0 || length + 20 >= MAX_PATH) return;
	wcscat_s(path, MAX_PATH, L"kct-loader.log");
	HANDLE file = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ, NULL, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
	if (file == INVALID_HANDLE_VALUE) return;
	wchar_t line[LOADER_LOG_MAX];
	int written = _snwprintf_s(line, LOADER_LOG_MAX, _TRUNCATE, L"%lu %s err=%lu thread=%lu\r\n",
		GetTickCount(), stage, code, g_attachThread);
	if (written > 0)
	{
		DWORD bytes = 0;
		WriteFile(file, line, (DWORD)written * sizeof(wchar_t), &bytes, NULL);
	}
	CloseHandle(file);
}

static void LoaderInstall(void)
{
	wchar_t corePath[MAX_PATH];
	DWORD length = GetModuleFileNameW(g_self, corePath, MAX_PATH);
	if (length == 0 || length >= MAX_PATH) { LoaderLog(L"module_path_failed", GetLastError()); return; }
	wchar_t* slash = wcsrchr(corePath, L'\\');
	if (slash == NULL) { LoaderLog(L"module_path_invalid", 0); return; }
	slash[1] = 0;
	wchar_t coreName[260];
	LoaderCoreName(coreName, 260);
	if (wcslen(corePath) + wcslen(coreName) >= MAX_PATH) { LoaderLog(L"core_path_too_long", 0); return; }
	wcscat_s(corePath, MAX_PATH, coreName);

	g_core = LoadLibraryW(corePath);
	if (g_core == NULL) { LoaderLog(L"core_load_failed", GetLastError()); return; }

	HOOKPROC procedure = (HOOKPROC)GetProcAddress(g_core, (LPCSTR)1);
	if (procedure == NULL) { LoaderLog(L"core_export_missing", GetLastError()); return; }

	g_hook = SetWindowsHookExW(WH_GETMESSAGE, procedure, g_core, g_attachThread);
	if (g_hook == NULL) { LoaderLog(L"hook_install_failed", GetLastError()); return; }
	LoaderLog(L"hook_installed", 0);
}

static DWORD WINAPI LoaderThread(LPVOID parameter)
{
	UNREFERENCED_PARAMETER(parameter);
	LoaderInstall();
	return 0;
}

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID reserved)
{
	UNREFERENCED_PARAMETER(reserved);
	if (reason == DLL_PROCESS_ATTACH)
	{
		g_self = instance;
		g_attachThread = GetCurrentThreadId();
		DisableThreadLibraryCalls(instance);
		g_instance = CreateEventW(NULL, TRUE, FALSE, L"Local\\LeagueSkinKctLoader.v1");
		if (g_instance != NULL && GetLastError() == ERROR_ALREADY_EXISTS)
		{
			LoaderLog(L"already_loaded", 0);
			CloseHandle(g_instance);
			g_instance = NULL;
			return TRUE;	// another load already owns the hook
		}
		// Work must leave DllMain: the loader lock forbids waiting inside hook install.
		HANDLE thread = CreateThread(NULL, 0, LoaderThread, NULL, 0, NULL);
		if (thread != NULL) CloseHandle(thread);
		else LoaderLog(L"thread_create_failed", GetLastError());
	}
	else if (reason == DLL_PROCESS_DETACH)
	{
		if (g_hook != NULL) { UnhookWindowsHookEx(g_hook); g_hook = NULL; }
		if (g_instance != NULL) { CloseHandle(g_instance); g_instance = NULL; }
	}
	return TRUE;
}
