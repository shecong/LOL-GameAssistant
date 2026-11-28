#pragma once
// Read-only Regalia (rank border) diagnostics for the 16.23.840 layout.
// Only reads this image's own data and private heap; never calls game code.
static bool regaliaProbeExecutable(BYTE* base, uintptr_t rva) {
	auto dos = (IMAGE_DOS_HEADER*)base;auto nt = (IMAGE_NT_HEADERS64*)(base + dos->e_lfanew);auto sections = IMAGE_FIRST_SECTION(nt);
	for (int s = 0;s < nt->FileHeader.NumberOfSections;s++) {
		auto& section = sections[s];
		if ((section.Characteristics & IMAGE_SCN_MEM_EXECUTE) && rva >= section.VirtualAddress && rva < section.VirtualAddress + section.Misc.VirtualSize)return true;
	}
	return false;
}
static bool regaliaProbeWritable(BYTE* base, uintptr_t rva) {
	auto dos = (IMAGE_DOS_HEADER*)base;auto nt = (IMAGE_NT_HEADERS64*)(base + dos->e_lfanew);auto sections = IMAGE_FIRST_SECTION(nt);
	for (int s = 0;s < nt->FileHeader.NumberOfSections;s++) {
		auto& section = sections[s];
		if ((section.Characteristics & IMAGE_SCN_MEM_WRITE) && !(section.Characteristics & IMAGE_SCN_MEM_EXECUTE) &&
			rva >= section.VirtualAddress && rva + 8 <= section.VirtualAddress + section.Misc.VirtualSize)return true;
	}
	return false;
}
// Wait-free diagnostic scan of the image's writable data for a global that points
// to a small struct holding a 1..31 player slot at +0x423 (the old 0x1c7be80).
static void regaliaProbeSlotGlobals(Writer* writer, BYTE* base) {
	auto dos = (IMAGE_DOS_HEADER*)base;auto nt = (IMAGE_NT_HEADERS64*)(base + dos->e_lfanew);auto sections = IMAGE_FIRST_SECTION(nt);
	append(writer, ",\"slot_globals\":[");int emitted = 0;
	const ULONGLONG deadline = GetTickCount64() + 400;
	for (int s = 0;s < nt->FileHeader.NumberOfSections && emitted < 32;s++) {
		auto& section = sections[s];
		if (!(section.Characteristics & IMAGE_SCN_MEM_WRITE) || (section.Characteristics & IMAGE_SCN_MEM_EXECUTE))continue;
		uintptr_t lo = section.VirtualAddress, hi = lo + section.Misc.VirtualSize;
		if (hi > runtimeGame.image_size)hi = runtimeGame.image_size;
		for (uintptr_t at = lo;at + 8 <= hi && emitted < 32;at += 8) {
			if ((at & 0xffff) == 0 && GetTickCount64() > deadline)return;
			uint64_t value = 0;memcpy(&value, base + at, 8);
			if (value < 0x10000 || value>0x7fffffffffull)continue;
			BYTE* target = (BYTE*)(uintptr_t)value;
			if (!borderReadable(target + 0x423, 1))continue;
			unsigned slot = target[0x423];
			if (slot < 1 || slot>31)continue;
			if (emitted++)append(writer, ",");
			append(writer, "{\"rva\":%llu,\"target\":\"%016llx\",\"slot\":%u}", (uint64_t)at, (uint64_t)value, slot);
		}
	}
	append(writer, "]");
}
// Wait-free scan for loading-card objects: vtable in the image's read-only data,
// byte +0x10 is a player slot, and vtable +0x148 points at executable code.
struct RegaliaVtableHit { uint64_t vtable;int count;unsigned slots[12];uintptr_t refresh;int playerRef[12]; };
static void regaliaProbeCards(Writer* writer, BYTE* base, IndependentContext* c) {
	const uint64_t wrapperVtable = (uint64_t)(uintptr_t)(base + 0x18be188);
	RegaliaVtableHit hits[8]{};
	int hitCount = 0;size_t scanned = 0;uintptr_t at = 0;
	const ULONGLONG deadline = GetTickCount64() + 2200;
	while (at < 0x100000000ull && scanned < 512ull * 1024 * 1024 && GetTickCount64() < deadline) {
		MEMORY_BASIC_INFORMATION region{};
		if (!VirtualQuery((void*)at, &region, sizeof(region)))break;
		uintptr_t end = (uintptr_t)region.BaseAddress + region.RegionSize;
		if (end <= at)break;
		if (region.State == MEM_COMMIT && region.Type == MEM_PRIVATE && !(region.Protect & (PAGE_NOACCESS | PAGE_GUARD)) &&
			(region.Protect & (PAGE_READWRITE | PAGE_WRITECOPY))) {
			uintptr_t lo = (at + 7) & ~7ull, hi = end < 0x100000000ull ? end : 0x100000000ull;
			scanned += hi - lo;
			for (uintptr_t current = lo;current + 0x2c0 <= hi;current += 8) {
				BYTE* object = (BYTE*)current;
				uint64_t vtable = 0;memcpy(&vtable, object, 8);
				uint64_t baseAddress = (uint64_t)(uintptr_t)base;
				if (vtable < baseAddress + 0x1000 || vtable >= baseAddress + runtimeGame.image_size)continue;
				int slot = object[0x10];
				if (slot < 1 || slot>31)continue;
				if (*(uint64_t*)(object + 0x1f0) != wrapperVtable && *(uint64_t*)(object + 0xf8) != wrapperVtable)continue;
				uintptr_t vtableRva = (uintptr_t)(vtable - baseAddress);
				if (regaliaProbeExecutable(base, vtableRva))continue;
				uintptr_t refreshRva = 0;
				if (borderReadable(base + vtableRva + 0x150, 8)) {
					uint64_t refresh = 0;memcpy(&refresh, base + vtableRva + 0x148, 8);
					if (refresh >= baseAddress && refresh - baseAddress < runtimeGame.image_size)refreshRva = (uintptr_t)(refresh - baseAddress);
				}
				int playerRef = -1;
				for (int offset = 0;offset + 8 <= 0x2c0;offset += 8) {
					uint64_t value = 0;memcpy(&value, object + offset, 8);
					if (value == (uint64_t)c->player) { playerRef = offset;break; }
				}
				int index = -1;
				for (int n = 0;n < hitCount;n++)if (hits[n].vtable == vtable) { index = n;break; }
				if (index < 0) {
					if (hitCount >= 8)continue;
					index = hitCount++;hits[index].vtable = vtable;hits[index].refresh = refreshRva;
				}
				if (hits[index].count < 12) { hits[index].slots[hits[index].count] = (unsigned)slot;hits[index].playerRef[hits[index].count] = playerRef; }
				hits[index].count++;
			}
		}
		at = end;
	}
	append(writer, ",\"card_vtables\":[");int emitted = 0;
	for (int n = 0;n < hitCount;n++) {
		if (hits[n].count < 1)continue;
		if (emitted++)append(writer, ",");
		append(writer, "{\"vtable_rva\":%llu,\"count\":%d,\"refresh_rva\":%llu,\"slots\":[", (uint64_t)hits[n].vtable, hits[n].count, (uint64_t)hits[n].refresh);
		for (int j = 0;j < hits[n].count && j < 12;j++) { if (j)append(writer, ",");append(writer, "%u", hits[n].slots[j]); }
		append(writer, "],\"player_ref_offsets\":[");
		for (int j = 0;j < hits[n].count && j < 12;j++) { if (j)append(writer, ",");append(writer, "%d", hits[n].playerRef[j]); }
		append(writer, "]}");
	}
	append(writer, "],\"card_scan_bytes\":%llu", (uint64_t)scanned);
}
// Dump the per-slot Regalia entities with the resolved addresses.
static void regaliaProbeEntities(Writer* writer, BYTE* base, IndependentContext* c) {
	const uintptr_t entryType = 0x1ce8bf0, entities = 0x1d16ca0;
	append(writer, ",\"player_offset_0x423\":%u,\"player\":\"%016llx\",\"entities\":[", c->player[0x423], (uint64_t)c->player);
	int emitted = 0;
	for (int slot = 1;slot < 32;slot++) {
		BYTE* entity = base + entities + (uintptr_t)slot * 0x120;
		if (!borderReadable(entity, 0x120))continue;
		uint64_t vtable = 0;memcpy(&vtable, entity, 8);
		uint64_t baseAddress = (uint64_t)(uintptr_t)base;
		if (vtable < baseAddress || vtable >= baseAddress + runtimeGame.image_size)continue;
		int playerRef = -1;
		for (int offset = 0;offset + 8 <= 0x120;offset += 8) {
			uint64_t value = 0;memcpy(&value, entity + offset, 8);
			if (value == (uint64_t)c->player) { playerRef = offset;break; }
		}
		uintptr_t getter = 0;memcpy(&getter, entity + vtable - (uintptr_t)base + 0x10, 8);
		getter -= (uintptr_t)base;
		BYTE* entries = *(BYTE**)(entity + 8);int count = *(int*)(entity + 0x10);
		if (emitted++)append(writer, ",");
		append(writer, "{\"slot\":%d,\"vtable_rva\":%llu,\"getter_rva\":%lld,\"count\":%d,\"player_ref_offset\":%d",
			slot, (uint64_t)(vtable - baseAddress), (long long)getter, count, playerRef);
		if (entries && count > 0 && count <= 128 && borderReadable(entries, (size_t)count * 24))for (int n = 0;n < count;n++) {
			BYTE* entry = entries + n * 24;uint64_t key = 0;memcpy(&key, entry, 8);
			if (key != (uint64_t)(uintptr_t)(base + entryType))continue;
			BYTE* handle = *(BYTE**)(entry + 8);
			if (!handle || !borderReadable(handle, 8))break;
			BYTE* box = *(BYTE**)handle;
			if (!box || !borderReadable(box + 0x10, 8))break;
			BYTE* component = *(BYTE**)(box + 0x10);
			if (!component || !borderReadable(component, 0xa0))break;
			append(writer, ",\"component_vtable_rva\":%lld,\"tier\":", (long long)(*(BYTE**)component - (uintptr_t)base));
			char text[64]{};
			auto readString = [&](BYTE* field, char* out, size_t capacity)->bool {
				const char* data = *(const char**)field;unsigned size = *(unsigned*)(field + 8);
				if (!data || size >= capacity)return false;
				if (!borderReadable((BYTE*)data, size + 1) || data[size])return false;
				memcpy(out, data, size);out[size] = 0;return true;
				};
			if (!readString(component + 0x48, text, sizeof(text)))append(writer, "null");else quoted(writer, text);
			append(writer, ",\"division\":");if (!readString(component + 0x58, text, sizeof(text)))append(writer, "null");else quoted(writer, text);
			append(writer, ",\"mode\":");if (!readString(component + 0x78, text, sizeof(text)))append(writer, "null");else quoted(writer, text);
			append(writer, ",\"caption\":");if (!readString(component + 0x68, text, sizeof(text)))append(writer, "null");else quoted(writer, text);
			append(writer, ",\"resources\":[");for (int j = 0;j < 7;j++) { if (j)append(writer, ",");append(writer, "\"%016llx\"", *(uint64_t*)(component + 0x10 + j * 8)); }append(writer, "]");
			break;
		}
		append(writer, "}");
	}
	append(writer, "]");
}
static void regaliaProbe(Request* r) {
	__try {
		BYTE* base = (BYTE*)GetModuleHandleW(nullptr);
		IndependentContext c{};c.entries = (IndependentEntry*)calloc(IndependentMaxEntries, sizeof(IndependentEntry));
		if (!c.entries) { fail(r, "independent_allocation_failed");return; }
		__try {
			if (!independentContext(&c, r))__leave;
			Writer w{ r->result,0,sizeof(r->result),false };
			append(&w, "{\"ok\":true,\"probe_only\":true,\"independent\":true,\"read_only\":true,\"pid\":%lu,\"profile\":\"cn16.23.840.regalia\"", GetCurrentProcessId());
			if (r->index == -2)regaliaProbeEntities(&w, base, &c);
			else if (r->index == -3)regaliaProbeSlotGlobals(&w, base);
			else if (r->index == -4)regaliaProbeCards(&w, base, &c);
			else fail(r, "invalid_request", "regalia_mode");
			if (w.failed)fail(r, "reply_too_large");
			else { append(&w, "}"); }
		}
		__except (EXCEPTION_EXECUTE_HANDLER) { char stage[32];sprintf_s(stage, "exception_%08lx", GetExceptionCode());fail(r, "regalia_probe_read_failed", stage); }
		free(c.entries);
	}
	__except (EXCEPTION_EXECUTE_HANDLER) { char stage[32];sprintf_s(stage, "outer_%08lx", GetExceptionCode());fail(r, "regalia_probe_read_failed", stage); }
}
