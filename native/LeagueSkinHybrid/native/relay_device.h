#pragma once
// User-mode device path resolution.
//
// Order: LGA_RELAY_DEVICE environment variable -> relay-device.txt next to the executable
// -> compiled-in default. The installer writes the file so a per-install service name
// (Service\Parameters\DeviceName) and the host stay in sync without a rebuild.
#include <windows.h>
#include <stdio.h>
#include <wchar.h>

#define LGA_RELAY_DEFAULT_DEVICE L"SkinCoreRelay"
#define LGA_RELAY_DEVICE_FILE L"relay-device.txt"

static wchar_t g_lgaRelayDevicePath[260];

static void lgaRelayReadDeviceFile(wchar_t* name, size_t chars)
{
	wchar_t path[MAX_PATH];
	DWORD length = GetModuleFileNameW(nullptr, path, MAX_PATH);
	if (length == 0 || length >= MAX_PATH) return;
	wchar_t* slash = wcsrchr(path, L'\\');
	if (slash == nullptr) return;
	slash[1] = 0;
	if (wcslen(path) + wcslen(LGA_RELAY_DEVICE_FILE) + 1 >= MAX_PATH) return;
	wcscat_s(path, MAX_PATH, LGA_RELAY_DEVICE_FILE);
	HANDLE file = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
	if (file == INVALID_HANDLE_VALUE) return;
	char text[128] = {0};
	DWORD read = 0;
	if (ReadFile(file, text, sizeof(text) - 1, &read, nullptr) && read > 0)
	{
		for (DWORD index = 0; index < read; index++)
		{
			if (text[index] == '\r' || text[index] == '\n') { text[index] = 0; break; }
		}
		if (text[0] != 0 && MultiByteToWideChar(CP_UTF8, 0, text, -1, name, (int)chars) <= 0)
			wcscpy_s(name, chars, LGA_RELAY_DEFAULT_DEVICE);
	}
	CloseHandle(file);
}

static const wchar_t* lgaRelayDevicePath(void)
{
	if (g_lgaRelayDevicePath[0] != 0) return g_lgaRelayDevicePath;
	wchar_t name[128];
	DWORD length = GetEnvironmentVariableW(L"LGA_RELAY_DEVICE", name, 128);
	if (length == 0 || length >= 128)
	{
		wcscpy_s(name, LGA_RELAY_DEFAULT_DEVICE);
		lgaRelayReadDeviceFile(name, 128);
	}
	_snwprintf_s(g_lgaRelayDevicePath, 260, _TRUNCATE, L"\\\\.\\%s", name);
	return g_lgaRelayDevicePath;
}
