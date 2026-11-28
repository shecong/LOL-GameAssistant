#pragma once
#include "regalia_profile.h"
constexpr char BorderProfile[] = "cn16.23.840.regalia.v1";
struct BorderTier { const char* id;const char* name; };
static const BorderTier BorderTiers[] = { { "IRON","黑铁" },{ "BRONZE","青铜" },{ "SILVER","白银" },{ "GOLD","黄金" },{ "PLATINUM","铂金" },{ "EMERALD","翡翠" },{ "DIAMOND","钻石" },{ "MASTER","超凡大师" },{ "GRANDMASTER","傲世宗师" },{ "CHALLENGER","最强王者" } };
struct BorderContext { BYTE* base;BYTE* component;int slot;char session[32], tier[32], division[16], mode[32]; };
struct BorderOriginal { bool captured = false;char session[32]{}, tier[32]{}, division[16]{}, mode[32]{}, caption[128]{};BYTE* resources[7]{}; };
static BorderOriginal borderOriginal;
static bool borderDivisionValid(int value) { return value >= 1 && value <= 4; }
static bool borderText(BYTE* object, char* text, size_t capacity) {
	if (!borderReadable(object, 16))return false;
	const char* data = *(const char**)object;unsigned size = *(unsigned*)(object + 8);
	if (size >= capacity || !data || !borderReadable((BYTE*)data, size + 1) || data[size])return false;
	return readText(data, size, text, capacity);
}
static bool borderContext(BorderContext* context, Request* request) {
	auto base = (BYTE*)GetModuleHandleW(nullptr);context->base = base;
	if (!independentImage(base)) { fail(request, runtimeGame.error, runtimeGame.stage);return false; }
	// Regalia is version-bound: the profile below was derived for one build and
	// its structure offsets are not validated by the hero-skin resolver.
	if (runtimeGame.timestamp != Game_timestamp || runtimeGame.image_size != Game_image_size) {
		fail(request, "rank_border_profile_not_supported", "regalia_schema");return false;
	}
	const BYTE buildPrefix[] = { 0x40,0x53,0x56,0x57,0x41,0x54,0x41,0x55,0x41,0x56,0x41,0x57,0x48,0x81,0xec,0x60,0x01,0x00,0x00 };
	if (!borderReadable(base + Regalia_build, sizeof(buildPrefix)) || memcmp(base + Regalia_build, buildPrefix, sizeof(buildPrefix))) {
		fail(request, "rank_border_profile_mismatch", "border_function_signatures");return false;
	}
	// 16.23.840 moved the local-slot global, so recover the slot from the entity
	// array: only entity slots that carry this build's Regalia component count,
	// and more than one candidate is refused rather than guessed.
	int slot = 0;BYTE* component = nullptr;
	const BYTE mapGetter[] = { 0x48,0x8d,0x41,0x08,0xc3 };
	for (int candidate = 1;candidate < 32;candidate++) {
		BYTE* entity = base + Regalia_entities + (uintptr_t)candidate * Regalia_entityStride;
		if (!borderReadable(entity, Regalia_entityStride))continue;
		BYTE** table = *(BYTE***)entity;
		if (!table || !borderReadable((BYTE*)(table + 2), 8))continue;
		BYTE* getter = table[2];
		if (!getter || getter < (BYTE*)base || getter >= (BYTE*)base + runtimeGame.image_size)continue;
		if (!borderReadable(getter, sizeof(mapGetter)) || memcmp(getter, mapGetter, sizeof(mapGetter)))continue;
		BYTE* entries = *(BYTE**)(entity + 8);int count = *(int*)(entity + 0x10);
		if (!entries || count < 0 || count>128 || !borderReadable(entries, (size_t)count * 24))continue;
		for (int n = 0;n < count;n++) {
			BYTE* entry = entries + n * 24;
			if (*(BYTE**)entry != base + Regalia_entryType || !*(uint64_t*)(entry + 0x10))continue;
			BYTE* handle = *(BYTE**)(entry + 8);if (!handle || !borderReadable(handle, 8))continue;
			BYTE* box = *(BYTE**)handle;if (!box || !borderReadable(box + 0x10, 8))continue;
			BYTE* found = *(BYTE**)(box + 0x10);
			if (!found || !borderReadable(found, 0xa0) || *(BYTE**)found != base + Regalia_componentVtable)continue;
			if (component) { fail(request, "rank_border_slot_ambiguous", "regalia_slot");return false; }
			component = found;slot = candidate;break;
		}
	}
	if (!component || slot < 1 || slot>31) { fail(request, "rank_border_not_ready", "regalia_entity");return false; }
	context->slot = slot;context->component = component;
	BYTE* component2 = context->component;
	if (!borderText(component2 + Regalia_componentTier, context->tier, sizeof(context->tier)) ||
		!borderText(component2 + Regalia_componentDivision, context->division, sizeof(context->division)) ||
		!borderText(component2 + Regalia_componentMode, context->mode, sizeof(context->mode)) || !context->mode[0]) {
		fail(request, "rank_border_not_ready");return false;
	}
	FILETIME created, exited, kernel, user;if (!GetProcessTimes(GetCurrentProcess(), &created, &exited, &kernel, &user)) { fail(request, "rank_border_not_ready");return false; }
	uint64_t session = modelHash(BorderProfile);session = digest(session, &created, sizeof(created));session = digest(session, &component, sizeof(component));session = digest(session, &slot, sizeof(slot));
	sprintf_s(context->session, "%016llx", session);return true;
}
static BYTE* borderLookup(BYTE* base) {
	using Hash = uint32_t(__fastcall*)(const char*, size_t);using Find = BYTE * (__fastcall*)(BYTE*, uint32_t*, int);using Cast = BYTE * (__fastcall*)(BYTE*, BYTE*, BYTE*);
	const char* path = "Loadouts/Regalia/Crests/Ranked/RankedCrestLookup";uint32_t key = ((Hash)(base + Regalia_hash))(path, strlen(path));
	BYTE* database = *(BYTE**)(base + Regalia_database);BYTE* resource = database ? ((Find)(base + Regalia_find))(database, &key, 0) : nullptr;
	BYTE* lookup = resource ? ((Cast)(base + Regalia_cast))(*(BYTE**)(resource + 8), *(BYTE**)resource, base + Regalia_castArg) : nullptr;
	using Rules = BYTE * (__fastcall*)();using Override = BYTE * (__fastcall*)(BYTE*, BYTE*);
	BYTE* rules = ((Rules)(base + Regalia_rules))();
	if (rules && borderReadable(rules + 0x30, 16)) {
		BYTE* entries = *(BYTE**)(rules + 0x30);int count = *(int*)(rules + 0x38);uint32_t type = *(uint32_t*)(base + Regalia_typeId);
		if (count >= 0 && count <= 1024 && entries && borderReadable(entries, count * 16))for (int n = 0;n < count;n++)if (*(uint32_t*)(entries + n * 16) == type) {
			BYTE* value = *(BYTE**)(entries + n * 16 + 8);if (value && borderReadable(value + 8, 16))lookup = ((Override)(base + Regalia_override))(value + 8, base + Regalia_castArg);break;
		}
	}
	return lookup;
}
static const char* borderCurrentId(BorderContext* context) {
	if (!strcmp(context->mode, "rank"))for (auto& tier : BorderTiers)if (!strcmp(tier.id, context->tier))return tier.id;
	return "original";
}
static void borderReply(Request* request, Writer* writer, BorderContext* context, bool invoked, bool verified, bool available, bool restored = false, int cards = 0, bool displayVerified = false) {
	append(writer, "{\"ok\":true,\"independent\":true,\"original_required\":false,\"invoked\":%s,\"state_verified\":%s,\"rank_border_supported\":true,\"rank_border_loading_ready\":%s,\"rank_border_profile\":\"%s\",\"rank_border_id\":\"%s\",\"session\":\"%s\",\"pid\":%lu,\"request_id\":\"%016llx\",\"reference_sha256\":\"%s\",\"rank_border_entries\":[{\"id\":\"original\",\"name\":\"原始边框 / 当前等级装饰\"}",
		invoked ? "true" : "false", verified ? "true" : "false", available && cards > 0 ? "true" : "false", BorderProfile, borderCurrentId(context), context->session, GetCurrentProcessId(), request->nonce, runtimeGame.sha);
	for (auto& tier : BorderTiers) { append(writer, ",{\"id\":\"%s\",\"name\":", tier.id);quoted(writer, tier.name);append(writer, "}"); }
	const char* baseline = borderCurrentId(context);
	if (borderOriginal.captured && !strcmp(borderOriginal.session, context->session) && !strcmp(borderOriginal.mode, "rank"))for (auto& tier : BorderTiers)if (!strcmp(tier.id, borderOriginal.tier))baseline = tier.id;
	if (borderOriginal.captured && !strcmp(borderOriginal.session, context->session) && strcmp(borderOriginal.mode, "rank"))baseline = "original";
	append(writer, "],\"rank_border_baseline_id\":\"%s\",\"rank_border_baseline_available\":%s,\"rank_border_restore_verified\":%s,\"rank_border_display_count\":%d,\"rank_border_display_verified\":%s,\"rank_border_display_state\":\"%s\"}", baseline, borderOriginal.captured && !strcmp(borderOriginal.session, context->session) ? "true" : "false", restored ? (verified ? "true" : "false") : "null", cards, cards ? (displayVerified ? "true" : "false") : "null", cards ? (displayVerified ? "resources_bound" : "not_verified") : (available ? "waiting_for_card" : "not_present"));
}
static bool borderRefValid(BYTE* value) {
	if (!value)return true;
	MEMORY_BASIC_INFORMATION info{};
	return borderReadable(value + 0x1c, 4) && VirtualQuery(value + 0x1c, &info, sizeof(info)) &&
		(info.Protect & (PAGE_READWRITE | PAGE_WRITECOPY | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY)) &&
		*(unsigned*)(value + 0x1c) > 0 && *(unsigned*)(value + 0x1c) < 0x1000000;
}
static void borderSetRef(BYTE* base, BYTE** field, BYTE* value) {
	if (value)InterlockedIncrement((LONG*)(value + 0x1c));
	BYTE* previous = *field;if (previous)((void(__fastcall*)(BYTE*))(base + Regalia_release))(previous);*field = value;
}
static bool borderCapture(BorderContext* context) {
	if (borderOriginal.captured && !strcmp(borderOriginal.session, context->session))return true;
	if (borderOriginal.captured)return false;
	char caption[128];if (!borderText(context->component + Regalia_componentCaption, caption, sizeof(caption)))return false;
	for (int j = 0;j < 7;j++)if (!borderRefValid(*(BYTE**)(context->component + Regalia_componentResources + j * 8)))return false;
	strcpy_s(borderOriginal.session, context->session);strcpy_s(borderOriginal.tier, context->tier);strcpy_s(borderOriginal.division, context->division);strcpy_s(borderOriginal.mode, context->mode);strcpy_s(borderOriginal.caption, caption);
	for (int j = 0;j < 7;j++) { BYTE* value = *(BYTE**)(context->component + Regalia_componentResources + j * 8);if (value)InterlockedIncrement((LONG*)(value + 0x1c));borderOriginal.resources[j] = value; }
	borderOriginal.captured = true;return true;
}
static void independentRankBorder(Request* request, Writer* writer, bool* invoked) {
	BorderContext context{};if (!borderContext(&context, request))return;
	BYTE* lookup = borderLookup(context.base);
	BorderCard cards[16]{};int cardCount = 0;
	if (lookup) {
		if (!borderDisplaySignatures(context.base) || !borderEmptySlot(context.base)) { fail(request, "rank_border_profile_mismatch", "border_display_signatures");return; }
		HMODULE pinned = nullptr;if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN, (LPCWSTR)&independentRankBorder, &pinned)) { fail(request, "rank_border_lifetime_failed");return; }
		cardCount = borderFindCards(context.base, context.slot, cards);
	}
	if (request->command == 19) { borderReply(request, writer, &context, false, false, lookup != nullptr, false, cardCount);return; }
	if (request->command != 21 && strcmp(request->session, context.session)) { fail(request, "stale_session");return; }
	if (GetTickCount64() > request->deadline) { fail(request, "request_expired");return; }
	using Text = void(__fastcall*)(BYTE*, const char*);auto assign = (Text)(context.base + Regalia_assign);
	if (request->index < 0) {
		if (!borderOriginal.captured || strcmp(borderOriginal.session, context.session)) { fail(request, "rank_border_baseline_unavailable");return; }
		if (lookup && !cardCount) { fail(request, "rank_border_not_ready", "waiting_for_loading_card");return; }
		for (int j = 0;j < 7;j++)if (!borderRefValid(borderOriginal.resources[j]) || !borderRefValid(*(BYTE**)(context.component + Regalia_componentResources + j * 8))) { fail(request, "rank_border_profile_mismatch");return; }
		*invoked = true;
		assign(context.component + Regalia_componentTier, borderOriginal.tier);assign(context.component + Regalia_componentDivision, borderOriginal.division);
		assign(context.component + Regalia_componentMode, borderOriginal.mode);assign(context.component + Regalia_componentCaption, borderOriginal.caption);
		for (int j = 0;j < 7;j++)borderSetRef(context.base, (BYTE**)(context.component + Regalia_componentResources + j * 8), borderOriginal.resources[j]);
		BorderContext after{};bool verified = borderContext(&after, request) && !strcmp(after.tier, borderOriginal.tier) && !strcmp(after.division, borderOriginal.division) && !strcmp(after.mode, borderOriginal.mode);
		for (int j = 0;verified && j < 7;j++)verified = *(BYTE**)(after.component + Regalia_componentResources + j * 8) == borderOriginal.resources[j];
		bool displayVerified = cardCount && borderRefreshCards(context.base, context.slot, cards, cardCount, *(BYTE**)(context.component + Regalia_componentCrest), !strcmp(after.mode, "rank"));
		if (cardCount)verified = verified && displayVerified;
		borderReply(request, writer, &after, true, verified, lookup != nullptr, true, cardCount, displayVerified);return;
	}
	if (request->index >= sizeof(BorderTiers) / sizeof(BorderTiers[0])) { fail(request, "invalid_rank_border_entry");return; }
	if (!lookup || !borderReadable(lookup, 16)) { fail(request, "rank_border_loading_assets_unavailable");return; }
	if (!cardCount) { fail(request, "rank_border_not_ready", "waiting_for_loading_card");return; }
	BYTE* entries = *(BYTE**)lookup;int count = *(int*)(lookup + 8), division = -1;bool found = false;BYTE* expectedCrest = nullptr;BYTE* expectedDivision = nullptr;
	if (entries && count > 0 && count <= 32 && borderReadable(entries, count * 0x38))for (int n = 0;n < count;n++) {
		BYTE* entry = entries + n * 0x38;char name[32];const char* tierName = *(const char**)entry;
		if (!tierName || !borderReadable((BYTE*)tierName, strlen(BorderTiers[request->index].id) + 1) || !cstring(tierName, name, sizeof(name)) || strcmp(name, BorderTiers[request->index].id))continue;
		BYTE* divisions = *(BYTE**)(entry + 0x18);int size = *(int*)(entry + 0x20);
		if (!divisions || size < 1 || size>8 || !borderReadable(divisions, size * 16))break;
		BYTE* crest = *(BYTE**)(entry + 0x10);
		if (!crest || !borderReadable(crest + 0x98, 8))break;expectedCrest = *(BYTE**)(crest + 0x98);
		for (int j = 0;j < size;j++) {
			int value = *(int*)(divisions + j * 16);
			// The game's ranked-display predicate requires a non-empty division.
			// Key 0 is a placeholder and would select the prestige display branch.
			if (borderDivisionValid(value) && (division < 0 || value < division)) {
				BYTE* asset = *(BYTE**)(divisions + j * 16 + 8);if (!asset || !borderReadable(asset + 0x98, 8))continue;
				division = value;expectedDivision = *(BYTE**)(asset + 0x98);
			}
		}
		found = division >= 0 && expectedCrest && expectedDivision && borderRefValid(expectedCrest) && borderRefValid(expectedDivision);break;
	}
	if (!found) { fail(request, "invalid_rank_border_entry");return; }
	HMODULE pinned = nullptr;if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN, (LPCWSTR)&independentRankBorder, &pinned)) { fail(request, "rank_border_lifetime_failed");return; }
	if (!borderCapture(&context)) { fail(request, "rank_border_baseline_unavailable");return; }
	const char* roman[] = { "","I","II","III","IV" };
	*invoked = true;assign(context.component + Regalia_componentTier, BorderTiers[request->index].id);assign(context.component + Regalia_componentDivision, roman[division]);assign(context.component + Regalia_componentMode, "rank");
	for (int j = 0;j < 3;j++)borderSetRef(context.base, (BYTE**)(context.component + Regalia_componentCrest + j * 8), nullptr);
	// The game's builder retains the selected assets and releases the old crest references.
	using Build = void(__fastcall*)(BYTE*, BYTE*, int, int);((Build)(context.base + Regalia_build))(context.component, context.component + Regalia_componentTier, division, 0);
	BorderContext after{};bool verified = borderContext(&after, request) && !strcmp(after.tier, BorderTiers[request->index].id) && !strcmp(after.mode, "rank") && !strcmp(after.division, roman[division]) &&
		*(BYTE**)(context.component + Regalia_componentCrest) == expectedCrest && *(BYTE**)(context.component + Regalia_componentDivisionAsset) == expectedDivision;
	bool displayVerified = borderRefreshCards(context.base, context.slot, cards, cardCount, expectedCrest, true);
	borderReply(request, writer, &after, true, verified && displayVerified, true, false, cardCount, displayVerified);
}
