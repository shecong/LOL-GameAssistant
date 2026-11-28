#pragma once
// Regalia (rank border) layout for LOL 16.23.840.6595.
// Derived by matching the saved 16.21 Regalia function dumps against the
// captured image of this build (see docs/段位边框适配状态.md). Every address is
// an image RVA. The hero-skin resolver validates the image itself, and the
// Regalia accessors below still verify the component vtable before writing.
constexpr char Regalia_profileId[] = "cn16.23.840.regalia.v1";
// Code
constexpr uintptr_t Regalia_build = 0x4005d0;         // builds component resources into +0x20/+0x28
constexpr uintptr_t Regalia_hash = 0xfa3910;          // asset path hash
constexpr uintptr_t Regalia_find = 0xfa0990;          // database lookup
constexpr uintptr_t Regalia_cast = 0xf9bf20;          // resource cast
constexpr uintptr_t Regalia_assign = 0xf9b660;        // string field assign
constexpr uintptr_t Regalia_bind = 0xa1d770;          // card display binding
constexpr uintptr_t Regalia_unwrap = 0x11cec30;       // display wrapper unwrap
constexpr uintptr_t Regalia_release = 0x114b0f0;      // resource reference release
constexpr uintptr_t Regalia_rules = 0x4bbfe0;         // runtime rule table
constexpr uintptr_t Regalia_override = 0xfacab0;      // rule override
constexpr uintptr_t Regalia_blankImage = 0x11503b0;   // empty image singleton
// Data
constexpr uintptr_t Regalia_database = 0x1cdaf48;     // asset database singleton slot
constexpr uintptr_t Regalia_entities = 0x1d16ca0;     // per-slot Regalia entity array (stride 0x120)
constexpr uintptr_t Regalia_entryType = 0x1ce8bf0;    // entity entry key (type descriptor)
constexpr uintptr_t Regalia_componentVtable = 0x18f38d0;
constexpr uintptr_t Regalia_typeId = 0x1ce8c08;
constexpr uintptr_t Regalia_castArg = 0x1ce8ed0;
constexpr uintptr_t Regalia_displayWrapperVtable = 0x18be188;
// Structure
constexpr uintptr_t Regalia_entityStride = 0x120;
constexpr size_t Regalia_componentTier = 0x48;
constexpr size_t Regalia_componentDivision = 0x58;
constexpr size_t Regalia_componentCaption = 0x68;
constexpr size_t Regalia_componentMode = 0x78;
constexpr size_t Regalia_componentResources = 0x10;
constexpr size_t Regalia_componentCrest = 0x20;
constexpr size_t Regalia_componentDivisionAsset = 0x28;
