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

#define LOADER_CORE_NAME L"league-skin-core.dll"
#define LOADER_HOOK_EXPORT "StudioHookProc"
#define LOADER_LOG_MAX 512

static HINSTANCE g_self;
static HMODULE g_core;
static HHOOK g_hook;
static HANDLE g_instance;
static DWORD g_attachThread;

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
	if (wcslen(corePath) + wcslen(LOADER_CORE_NAME) >= MAX_PATH) { LoaderLog(L"core_path_too_long", 0); return; }
	wcscat_s(corePath, MAX_PATH, LOADER_CORE_NAME);

	g_core = LoadLibraryW(corePath);
	if (g_core == NULL) { LoaderLog(L"core_load_failed", GetLastError()); return; }

	HOOKPROC procedure = (HOOKPROC)GetProcAddress(g_core, LOADER_HOOK_EXPORT);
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
