#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <tlhelp32.h>
#include <bcrypt.h>
#include <commctrl.h>
#include <filesystem>
#include <fstream>
#include <sstream>
#include <vector>
#include <set>
#include <map>
#include <array>
#include <algorithm>
#include <thread>
#include <stdexcept>

namespace updater {
namespace fs = std::filesystem;
struct Handle {
    HANDLE value = nullptr;
    explicit Handle(HANDLE h = nullptr) : value(h) {}
    ~Handle() { if (value && value != INVALID_HANDLE_VALUE) CloseHandle(value); }
    Handle(const Handle&) = delete;
    Handle& operator=(const Handle&) = delete;
};
HWND statusWindow = nullptr;
std::string Utf8(const std::wstring& value) {
    int size = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, value.data(), (int)value.size(), nullptr, 0, nullptr, nullptr);
    if (!size && !value.empty()) throw std::runtime_error("Invalid UTF-16");
    std::string result(size, 0);
    WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, value.data(), (int)value.size(), result.data(), size, nullptr, nullptr);
    return result;
}
std::wstring Wide(const std::string& value) {
    int size = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, value.data(), (int)value.size(), nullptr, 0);
    if (!size && !value.empty()) throw std::runtime_error("Invalid UTF-8");
    std::wstring result(size, 0);
    MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, value.data(), (int)value.size(), result.data(), size);
    return result;
}
void Require(bool condition, const std::string& message) {
    if (!condition) throw std::runtime_error(message + " (Win32=" + std::to_string(GetLastError()) + ")");
}
std::wstring Lower(std::wstring text) {
    std::transform(text.begin(), text.end(), text.begin(), towlower);
    return text;
}
void Status(const wchar_t* text) { if (statusWindow) SetWindowTextW(statusWindow, text); }
// 临时后缀和备份层级会把原本合法的文件名推过 MAX_PATH。只在文件系统边界使用扩展路径，
// 避免改变清单相对路径、任务归属以及进程路径的比较结果。扩展路径必须用反斜杠。
fs::path DiskPath(const fs::path& path) {
    if (path.native().size() < 240) return path;
    auto full = fs::absolute(path).lexically_normal().make_preferred().wstring();
    if (full.starts_with(L"\\\\?\\")) return full;
    if (full.starts_with(L"\\\\")) return L"\\\\?\\UNC\\" + full.substr(2);
    return L"\\\\?\\" + full;
}
void Guard(const fs::path& path) {
    fs::path current = fs::absolute(path).lexically_normal();
    for (;;) {
        DWORD flags = GetFileAttributesW(DiskPath(current).c_str());
        Require(flags == INVALID_FILE_ATTRIBUTES || !(flags & FILE_ATTRIBUTE_REPARSE_POINT), "Reparse points are not allowed");
        fs::path parent = current.parent_path();
        if (parent == current || parent.empty()) break;
        current = parent;
    }
}
bool IsHex(const std::wstring& text, size_t count) {
    return text.size() == count && std::all_of(text.begin(), text.end(), [](wchar_t c) {
        return (c >= L'0' && c <= L'9') || (c >= L'a' && c <= L'f') || (c >= L'A' && c <= L'F');
    });
}
fs::path Relative(const std::wstring& text) {
    Require(!text.empty() && text.size() <= 220 && text.find(L'\\') == text.npos, "Invalid update path");
    std::wstringstream stream(text);
    std::wstring part;
    std::vector<std::wstring> parts;
    while (std::getline(stream, part, L'/')) {
        Require(!part.empty() && part != L"." && part != L".." && part.back() != L'.' && part.back() != L' ', "Invalid path component");
        Require(std::none_of(part.begin(), part.end(), [](wchar_t c) { return c < 32 || wcschr(L"<>:\"|?*", c); }), "Invalid path character");
        std::wstring stem = Lower(part.substr(0, part.find(L'.')));
        Require(stem != L"con" && stem != L"prn" && stem != L"aux" && stem != L"nul", "Reserved path");
        Require(!(stem.size() == 4 && (stem.substr(0, 3) == L"com" || stem.substr(0, 3) == L"lpt") && stem[3] >= L'1' && stem[3] <= L'9'), "Reserved device path");
        parts.push_back(part);
    }
    Require(!parts.empty() && text.back() != L'/', "Invalid relative path");
    std::wstring first = Lower(parts.front());
    Require(first != L".update" && first != L"logs" && first != L"cache" && first != L"userdata" && Lower(parts.back()) != L"settings.json", "User data cannot be updated");
    return fs::path(text);
}
std::wstring Hash(const fs::path& path) {
    Guard(path);
    BCRYPT_ALG_HANDLE algorithm = nullptr;
    Require(BCryptOpenAlgorithmProvider(&algorithm, BCRYPT_SHA256_ALGORITHM, nullptr, 0) >= 0, "SHA256 provider unavailable");
    struct AlgorithmGuard { BCRYPT_ALG_HANDLE h; ~AlgorithmGuard() { BCryptCloseAlgorithmProvider(h, 0); } } algorithmGuard{algorithm};
    DWORD size = 0, returned = 0;
    Require(BCryptGetProperty(algorithm, BCRYPT_OBJECT_LENGTH, (PUCHAR)&size, sizeof(size), &returned, 0) >= 0, "SHA256 property failed");
    std::vector<UCHAR> object(size);
    BCRYPT_HASH_HANDLE hash = nullptr;
    Require(BCryptCreateHash(algorithm, &hash, object.data(), size, nullptr, 0, 0) >= 0, "SHA256 initialization failed");
    struct HashGuard { BCRYPT_HASH_HANDLE h; ~HashGuard() { BCryptDestroyHash(h); } } hashGuard{hash};
    Handle input(CreateFileW(DiskPath(path).c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, FILE_FLAG_SEQUENTIAL_SCAN, nullptr));
    Require(input.value != INVALID_HANDLE_VALUE, "Cannot open file for verification: " + Utf8(path.wstring()));
    std::array<UCHAR, 65536> buffer;
    DWORD read = 0;
    for (;;) {
        Require(ReadFile(input.value, buffer.data(), (DWORD)buffer.size(), &read, nullptr), "Cannot read update file");
        if (!read) break;
        Require(BCryptHashData(hash, buffer.data(), read, 0) >= 0, "SHA256 update failed");
    }
    std::array<UCHAR, 32> digest;
    Require(BCryptFinishHash(hash, digest.data(), (ULONG)digest.size(), 0) >= 0, "SHA256 failed");
    const wchar_t* hex = L"0123456789abcdef";
    std::wstring result;
    for (UCHAR byte : digest) { result += hex[byte >> 4]; result += hex[byte & 15]; }
    return result;
}
std::string ReadText(const fs::path& path, size_t limit = 8 * 1024 * 1024) {
    Guard(path);
    auto length = fs::file_size(DiskPath(path));
    Require(length <= limit, "Update metadata is too large");
    std::ifstream input(DiskPath(path), std::ios::binary);
    std::string text(static_cast<size_t>(length), '\0');
    Require(input.good() && input.read(text.data(), static_cast<std::streamsize>(length)) &&
        input.peek() == std::char_traits<char>::eof() && !input.bad(), "Cannot read complete update metadata");
    return text;
}
void DurableWrite(const fs::path& path, const std::string& text) {
    Guard(path);
    fs::path temp = path; temp += L".tmp";
    Guard(temp);
    {
        Handle file(CreateFileW(DiskPath(temp).c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr));
        Require(file.value != INVALID_HANDLE_VALUE, "Cannot write update state");
        DWORD written = 0;
        Require(WriteFile(file.value, text.data(), (DWORD)text.size(), &written, nullptr) && written == text.size(), "Cannot save update state");
        Require(FlushFileBuffers(file.value), "Cannot flush update state");
    }
    Require(MoveFileExW(DiskPath(temp).c_str(), DiskPath(path).c_str(), MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH), "Cannot commit update state");
}
struct File { std::wstring hash; fs::path relative; };
std::vector<File> ReadList(const fs::path& path, bool journal = false) {
    // 回滚日志是新旧清单的并集，另含 update-files.txt 本身。
    std::istringstream input(ReadText(path, journal ? 17 * 1024 * 1024 : 8 * 1024 * 1024));
    std::string line;
    std::vector<File> result;
    std::set<std::wstring> seen;
    while (std::getline(input, line)) {
        if (!line.empty() && line.back() == '\r') line.pop_back();
        size_t tab = line.find('\t');
        Require(tab != std::string::npos, "Invalid file list");
        std::wstring hash = Lower(Wide(line.substr(0, tab)));
        Require(IsHex(hash, 64) || (journal && hash == L"-"), "Invalid file hash");
        fs::path relative = Relative(Wide(line.substr(tab + 1)));
        Require(seen.insert(Lower(relative.wstring())).second, "Duplicate update path");
        result.push_back({ hash, relative });
        Require(result.size() <= (journal ? 40001u : 20000u), "Too many update files");
    }
    Require(!result.empty(), "Empty file list");
    return result;
}
struct Job {
    fs::path path, root, install, stage, backup;
    std::wstring token, entry, manifestHash;
    DWORD parentPid = 0;
    ULONGLONG parentStart = 0;
};
std::wstring Value(const fs::path& path, const wchar_t* key) {
    std::array<wchar_t, 32768> buffer;
    DWORD length = GetPrivateProfileStringW(L"update", key, L"", buffer.data(), (DWORD)buffer.size(), DiskPath(path).c_str());
    Require(length < buffer.size() - 1, "Update parameter too long");
    return std::wstring(buffer.data(), length);
}
Job Load(const fs::path& path) {
    Job job;
    job.path = fs::absolute(path).lexically_normal();
    Guard(job.path);
    job.root = job.path.parent_path();
    job.token = Value(job.path, L"Token");
    Require(Value(job.path, L"Schema") == L"1" && IsHex(job.token, 32), "Unsupported update job");
    Require(job.path.filename() == L"job.ini" && job.root.filename() == job.token && job.root.parent_path().filename() == L".update", "Unexpected update job directory");
    job.install = job.root.parent_path().parent_path();
    job.stage = job.root / L"stage";
    job.backup = job.root / L"backup";
    job.entry = Value(job.path, L"Entry");
    Require(job.entry == L"sc助手.exe", "Unexpected application executable");
    job.manifestHash = Lower(Value(job.path, L"ManifestSha256"));
    Require(IsHex(job.manifestHash, 64), "Missing manifest hash");
    job.parentPid = std::stoul(Value(job.path, L"ParentPid"));
    job.parentStart = std::stoull(Value(job.path, L"ParentStart"));
    Require(job.parentPid != 0, "Missing parent process");
    return job;
}
void State(const Job& job, const std::string& value) { DurableWrite(job.root / L"state.txt", value); }
void Log(const Job& job, const std::string& value) {
    std::ofstream log(DiskPath(job.root / L"updater.log"), std::ios::app);
    log << GetTickCount64() << " " << value << "\n";
    log.flush();
}
void ClearActive(const Job& job) {
    fs::path active = job.install / L".update" / L"active-job.txt";
    Require(ReadText(active, 32) == Utf8(job.token), "Active update task changed; preserve the recovery marker");
    Require(fs::remove(DiskPath(active)), "Cannot clear active update marker");
}
void AtomicCopy(const fs::path& source, const fs::path& target, const std::wstring& token,
        const std::wstring& expectedHash = {}) {
    Guard(source); Guard(target);
    fs::create_directories(DiskPath(target.parent_path()));
    fs::path temp = target; temp += L".updating-" + token;
    Guard(temp);
    const auto temporary = DiskPath(temp);
    const auto destination = DiskPath(target);
    Require(CopyFileW(DiskPath(source).c_str(), temporary.c_str(), FALSE), "Cannot prepare replacement: " + Utf8(target.wstring()));
    {
        Handle file(CreateFileW(temporary.c_str(), GENERIC_WRITE, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr));
        Require(file.value != INVALID_HANDLE_VALUE && FlushFileBuffers(file.value), "Cannot flush replacement file");
    }
    // 首次校验后仍有备份耗时。替换前核实将提交的副本，防止源文件中途变化。
    if (!expectedHash.empty()) Require(Hash(temp) == expectedHash, "Replacement verification failed: " + Utf8(target.wstring()));
    for (int attempt = 0; attempt < 100; ++attempt) {
        if (MoveFileExW(temporary.c_str(), destination.c_str(), MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)) return;
        DWORD error = GetLastError();
        if (error != ERROR_SHARING_VIOLATION && error != ERROR_ACCESS_DENIED) break;
        Sleep(100);
    }
    throw std::runtime_error("Replacement blocked. Close programs using: " + Utf8(target.wstring()));
}
void Verify(const Job& job, const std::vector<File>& files) {
    Require(Hash(job.stage / L"update-files.txt") == job.manifestHash, "File list hash mismatch");
    bool main = false, updater = false;
    for (const auto& file : files) {
        Require(Hash(job.stage / file.relative) == file.hash, "Staged file verification failed: " + Utf8(file.relative.wstring()));
        Guard(job.install / file.relative);
        main |= file.relative == job.entry;
        updater |= file.relative == L"Updater.exe";
    }
    Require(main && updater, "Package is missing application or updater");
}
std::vector<File> Backup(const Job& job, const std::vector<File>& files) {
    std::map<std::wstring, fs::path> paths;
    for (const auto& file : files) paths.emplace(Lower(file.relative.wstring()), file.relative);
    if (fs::exists(DiskPath(job.install / L"update-files.txt"))) {
        for (const auto& file : ReadList(job.install / L"update-files.txt"))
            paths.emplace(Lower(file.relative.wstring()), file.relative);
    }
    paths.emplace(L"update-files.txt", L"update-files.txt");
    std::vector<File> journal;
    std::string text;
    for (const auto& item : paths) {
        const auto& relative = item.second;
        fs::path target = job.install / relative;
        Guard(target);
        std::wstring hash = L"-";
        if (fs::exists(DiskPath(target))) {
            Require(fs::is_regular_file(DiskPath(target)), "Target is not a regular file");
            hash = Hash(target);
            fs::path backup = job.backup / relative;
            Guard(backup);
            AtomicCopy(target, backup, job.token);
            Require(Hash(backup) == hash, "Backup verification failed");
        }
        journal.push_back({ hash, relative });
        text += Utf8(hash) + "\t" + Utf8(relative.generic_wstring()) + "\n";
    }
    Require(text.size() <= 17 * 1024 * 1024, "Rollback journal too large; no installed files were changed");
    DurableWrite(job.root / L"rollback.tsv", text);
    DurableWrite(job.root / L"rollback.sha256", Utf8(Hash(job.root / L"rollback.tsv")));
    return journal;
}
void Apply(const Job& job, const std::vector<File>& files, const std::vector<File>& journal) {
    std::set<std::wstring> keep{ L"update-files.txt" };
    for (const auto& file : files) {
        AtomicCopy(job.stage / file.relative, job.install / file.relative, job.token, file.hash);
        keep.insert(Lower(file.relative.wstring()));
    }
    // 仅删除上个安装清单管理的旧文件，绝不清空目录或删除用户自行添加的文件。
    for (const auto& old : journal) {
        if (!keep.count(Lower(old.relative.wstring()))) {
            fs::path path = job.install / old.relative;
            Guard(path);
            if (fs::exists(DiskPath(path))) Require(DeleteFileW(DiskPath(path).c_str()), "Cannot remove obsolete managed file");
        }
    }
    AtomicCopy(job.stage / L"update-files.txt", job.install / L"update-files.txt", job.token, job.manifestHash);
}
void Rollback(const Job& job) {
    Status(L"正在恢复旧版本，请勿关闭…");
    // 不能只检查逐行格式。丢失了后半部分的日志也可能恰好在完整的记录处结束。
    Require(ReadText(job.root / L"rollback.sha256", 64) == Utf8(Hash(job.root / L"rollback.tsv")),
        "Rollback journal is damaged; keep .update and restore the installation manually");
    const auto files = ReadList(job.root / L"rollback.tsv", true);
    // 先验证所有备份再动文件，损坏或缺失时保留现场。
    for (const auto& file : files)
        if (file.hash != L"-") Require(Hash(job.backup / file.relative) == file.hash, "Backup is missing or damaged; manual recovery required");
    for (const auto& file : files) {
        fs::path target = job.install / file.relative;
        Guard(target);
        if (file.hash == L"-") {
            if (fs::exists(DiskPath(target))) Require(DeleteFileW(DiskPath(target).c_str()), "Cannot remove newly installed file during recovery");
        } else if (!fs::exists(DiskPath(target)) || Hash(target) != file.hash) {
            AtomicCopy(job.backup / file.relative, target, job.token, file.hash);
        }
        fs::path temp = target; temp += L".updating-" + job.token;
        Guard(temp);
        if (fs::exists(DiskPath(temp))) fs::remove(DiskPath(temp));
    }
}
bool IsRuntimeCopyPath(const std::wstring& path) {
    // Staged copies live under the user's LocalAppData runtime folder; their exe name is
    // per-install, so the image path is the reliable way to recognize them.
    return Lower(path).find(L"\\lol-gameassistant\\runtime\\") != std::wstring::npos;
}

bool ApplicationRunning(const Job& job) {
    Handle snapshot(CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0));
    Require(snapshot.value != INVALID_HANDLE_VALUE, "Cannot enumerate processes");
    PROCESSENTRY32W entry{sizeof(entry)};
    Require(Process32FirstW(snapshot.value, &entry), "Cannot read process snapshot");
    do {
        Handle process(OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, entry.th32ProcessID));
        if (!process.value) continue;
        std::array<wchar_t, 32768> name;
        DWORD size = (DWORD)name.size();
        if (!QueryFullProcessImageNameW(process.value, 0, name.data(), &size)) continue;
        std::wstring full(name.data(), size);
        if (Lower(full) == Lower((job.install / job.entry).wstring())) return true;
        if (IsRuntimeCopyPath(full)) return true;
    } while (Process32NextW(snapshot.value, &entry));
    // 其他用户会话的进程路径可能不可读。只检查本安装的入口有无被占用，不按同名进程推断。
    fs::path executable = job.install / job.entry;
    Guard(executable);
    if (!fs::exists(DiskPath(executable))) return false;
    Handle probe(CreateFileW(DiskPath(executable).c_str(), GENERIC_WRITE, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr));
    return probe.value == INVALID_HANDLE_VALUE;
}
PROCESS_INFORMATION Launch(const Job& job, bool confirm) {
    fs::path entry = job.install / job.entry;
    Guard(entry);
    std::wstring command = L"\"" + entry.wstring() + L"\"";
    if (confirm) command += L" --update-confirm " + job.token;
    else command += L" --update-rollback";
    STARTUPINFOW startup{sizeof(startup)};
    PROCESS_INFORMATION process{};
    Require(CreateProcessW(entry.c_str(), command.data(), nullptr, nullptr, FALSE, 0, nullptr, job.install.c_str(), &startup, &process), "Cannot start application");
    return process;
}
void LaunchOld(const Job& job) {
    auto process = Launch(job, false);
    CloseHandle(process.hThread); CloseHandle(process.hProcess);
}

void TerminateRuntimeCopiesSince(const FILETIME& since) {
    Handle snapshot(CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0));
    if (snapshot.value == INVALID_HANDLE_VALUE) return;
    PROCESSENTRY32W entry{sizeof(entry)};
    if (!Process32FirstW(snapshot.value, &entry)) return;
    do {
        Handle process(OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_TERMINATE | SYNCHRONIZE,
            FALSE, entry.th32ProcessID));
        if (!process.value) continue;
        std::array<wchar_t, 32768> name;
        DWORD size = (DWORD)name.size();
        if (!QueryFullProcessImageNameW(process.value, 0, name.data(), &size)) continue;
        if (!IsRuntimeCopyPath(std::wstring(name.data(), size))) continue;
        FILETIME created{}, exited{}, kernel{}, user{};
        if (!GetProcessTimes(process.value, &created, &exited, &kernel, &user)) continue;
        if (CompareFileTime(&created, &since) < 0) continue;
        TerminateProcess(process.value, 1);
        WaitForSingleObject(process.value, 5000);
    } while (Process32NextW(snapshot.value, &entry));
}

void ConfirmNew(const Job& job) {
    std::wstring name = L"Local\\LOLGameAssistant.Update.Confirm." + job.token;
    Handle confirmed(CreateEventW(nullptr, TRUE, FALSE, name.c_str()));
    Require(confirmed.value != nullptr, "Cannot create startup confirmation event");
    Require(ResetEvent(confirmed.value), "Cannot reset startup confirmation event");
    FILETIME launchedAfter{};
    GetSystemTimeAsFileTime(&launchedAfter);
    auto info = Launch(job, true);
    Handle process(info.hProcess), thread(info.hThread);
    // The launched sc助手.exe is a bootstrap that hands over to a runtime copy and exits;
    // the confirmation event is the authority, not the lifetime of the bootstrap process.
    if (WaitForSingleObject(confirmed.value, 60000) == WAIT_OBJECT_0) return;
    // Only stop the process started by this updater and runtime copies created after the launch.
    if (WaitForSingleObject(process.value, 0) == WAIT_TIMEOUT) {
        Require(TerminateProcess(process.value, 1), "Cannot stop unconfirmed new application");
        Require(WaitForSingleObject(process.value, 15000) == WAIT_OBJECT_0, "New application is still using installed files");
    }
    TerminateRuntimeCopiesSince(launchedAfter);
    throw std::runtime_error("New application did not confirm startup; restoring previous version");
}
// 文件排他锁按实际安装目录生效，也覆盖同机不同登录会话和路径别名。
Handle LockInstallation(const fs::path& install) {
    fs::path path = install / L".update" / L"install.lock";
    Guard(path);
    HANDLE file = CreateFileW(DiskPath(path).c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    Require(file != INVALID_HANDLE_VALUE, "Another updater is running or the installation cannot be locked");
    return Handle(file);
}
bool NeedsRollback(const fs::path& directory) {
    fs::path path = directory / L"state.txt";
    Guard(path);
    if (!fs::exists(DiskPath(path))) {
        Require(!fs::exists(DiskPath(directory / L"rollback.tsv")) && !fs::exists(DiskPath(directory / L"rollback.sha256")),
            "Missing transaction state with a rollback journal; preserve .update for manual recovery");
        return false;
    }
    std::string state = ReadText(path, 64);
    if (state == "applying" || state == "starting" || state == "recovery_failed") return true;
    Require(state == "ready" || state == "backing_up" || state == "completed" || state == "rolledback" || state == "failed",
        "Unknown transaction state; preserve .update for manual recovery");
    return false;
}
// 必须持有目录锁。无活动标记时也检查已经进入替换阶段的任务，不凭目录时间猜测回滚对象。
fs::path InterruptedJob(const fs::path& root) {
    fs::path interrupted;
    for (const auto& entry : fs::directory_iterator(DiskPath(root))) {
        if (!IsHex(entry.path().filename().wstring(), 32)) continue;
        auto directory = root / entry.path().filename();
        Guard(directory);
        if (!entry.is_directory() || !NeedsRollback(directory)) continue;
        Require(interrupted.empty(), "Multiple interrupted updates; keep all backups and recover manually");
        interrupted = directory / L"job.ini";
    }
    return interrupted;
}
fs::path ResolveRecovery(const fs::path& install, const fs::path& requested) {
    const fs::path root = install / L".update";
    const fs::path active = root / L"active-job.txt";
    Guard(active);
    auto interrupted = InterruptedJob(root);
    const bool hasMarker = fs::exists(DiskPath(active));
    std::wstring token;
    if (hasMarker) {
        Require(fs::is_regular_file(DiskPath(active)), "The active marker is not a file");
        if (fs::file_size(DiskPath(active)) == 32) {
            auto marker = ReadText(active, 32);
            token.assign(marker.begin(), marker.end());
        }
    }
    if (IsHex(token, 32)) {
        fs::path path = root / token / L"job.ini";
        Require(interrupted.empty() || interrupted == path, "Active marker conflicts with an interrupted update; preserve .update");
        Require(requested.empty() || requested == path, "This recovery job is not active");
        Load(path);
        return path;
    }
    Require(requested.empty() || requested == interrupted, "The selected job is not awaiting rollback");
    if (!interrupted.empty()) Load(interrupted);
    if (hasMarker) {
        // 标记损坏时首先保留原件。只有确认不存在未决/不明事务才能直接解除阻断。
        auto damaged = root / (L"active-job.invalid-" + std::to_wstring(GetTickCount64()));
        Require(MoveFileExW(DiskPath(active).c_str(), DiskPath(damaged).c_str(), MOVEFILE_WRITE_THROUGH), "Cannot preserve invalid active marker");
    }
    if (!interrupted.empty()) {
        // 与助手同样采用无覆盖提交。若期间出现新任务，保留两边现场。
        const fs::path pending = root / L"active-job.recovery";
        DurableWrite(pending, Utf8(interrupted.parent_path().filename().wstring()));
        Require(MoveFileExW(DiskPath(pending).c_str(), DiskPath(active).c_str(), MOVEFILE_WRITE_THROUGH), "Cannot restore active marker");
    }
    return interrupted;
}
void Recover(const Job& job) {
    Require(!ApplicationRunning(job), "Close the assistant before running recovery");
    if (NeedsRollback(job.root)) {
        Rollback(job);
        State(job, "rolledback");
    }
    ClearActive(job);
    LaunchOld(job);
}
void Install(const Job& job) {
    Require(ReadText(job.install / L".update" / L"active-job.txt") == Utf8(job.token), "Active update task mismatch");
    Require(InterruptedJob(job.install / L".update").empty(), "Recover the previous update before continuing");
    Require(!fs::exists(DiskPath(job.root / L"state.txt")), "This transaction was already started; use recovery");
    Handle parent(OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, FALSE, job.parentPid));
    Require(parent.value != nullptr, "Original process is no longer available; do not install automatically");
    FILETIME created{}, exited{}, kernel{}, user{};
    Require(GetProcessTimes(parent.value, &created, &exited, &kernel, &user), "Cannot verify original process");
    ULARGE_INTEGER timestamp; timestamp.LowPart = created.dwLowDateTime; timestamp.HighPart = created.dwHighDateTime;
    Require(timestamp.QuadPart == job.parentStart, "Original process identity mismatch");
    Status(L"正在验证更新文件…");
    auto files = ReadList(job.stage / L"update-files.txt");
    Require(Hash(job.stage / L"update-files.txt") == job.manifestHash, "File list hash mismatch");
    Handle ready(OpenEventW(EVENT_MODIFY_STATE, FALSE, (L"Local\\LOLGameAssistant.Update.Ready." + job.token).c_str()));
    Require(ready.value != nullptr && SetEvent(ready.value), "Main application is not waiting for this update");
    Status(L"等待助手退出，最长 60 秒…");
    if (WaitForSingleObject(parent.value, 60000) != WAIT_OBJECT_0) {
        ClearActive(job);
        throw std::runtime_error("Assistant did not exit; no installed files were changed");
    }
    bool modifying = false;
    bool confirmed = false;
    try {
        Require(ReadText(job.install / L".update" / L"active-job.txt", 32) == Utf8(job.token), "Update was cancelled");
        Require(!ApplicationRunning(job), "Another assistant instance is still running");
        Status(L"正在再次验证更新文件…");
        Verify(job, files);
        State(job, "backing_up");
        Status(L"正在备份当前版本…");
        auto journal = Backup(job, files);
        State(job, "applying");
        modifying = true;
        Status(L"正在替换程序文件，请勿关闭…");
        Apply(job, files, journal);
        State(job, "starting");
        Status(L"正在启动新版并等待确认…");
        ConfirmNew(job);
        confirmed = true;
        State(job, "completed");
        ClearActive(job);
        Log(job, "Update completed");
    } catch (const std::exception& error) {
        Log(job, error.what());
        if (confirmed) throw; // 已确认运行的新程序不能再被清理阶段的异常触发回滚。
        if (modifying) {
            try {
                Require(!ApplicationRunning(job), "Close the assistant before restoring files");
                Rollback(job);
                State(job, "rolledback");
            } catch (const std::exception& recoveryError) {
                Log(job, std::string("Recovery failed: ") + recoveryError.what());
                State(job, "recovery_failed");
                throw std::runtime_error(std::string(error.what()) + "\nRecovery failed: " + recoveryError.what());
            }
        } else {
            State(job, "failed");
        }
        // 清标记或重启失败不能把已经恢复的事务重新标记为待回滚。
        ClearActive(job);
        if (!ApplicationRunning(job)) LaunchOld(job);
        throw;
    }
}
std::wstring ErrorDetail(const std::exception& error) {
    try { return Wide(error.what()); }
    catch (...) { return L"无法读取错误详情，请查看更新日志。"; }
}
int Run(const fs::path& path, bool recovery, bool interactive) {
    try {
        Job job = Load(path);
        auto lock = LockInstallation(job.install);
        if (recovery) {
            ResolveRecovery(job.install, job.path);
            Recover(job);
        } else Install(job);
        return 0;
    } catch (const std::exception& error) {
        std::wstring message = L"请关闭本目录的助手后运行 Updater.exe 恢复。若仍失败，请保留 .update 目录中的备份及日志，在新目录安装完整包。";
        try {
            Job job = Load(path);
            Log(job, error.what());
            if (!fs::exists(DiskPath(job.install / L".update" / L"active-job.txt"))) {
                auto state = ReadText(job.root / L"state.txt", 64);
                if (state == "rolledback") message = L"更新未完成，已恢复原版本。如未自动打开，请重新启动助手。";
                if (state == "failed") message = L"更新未完成，安装文件未被替换。请确认有足够磁盘空间并关闭占用文件的程序后重试。";
            }
        } catch (...) {}
        if (interactive) {
            message += L"\n\n" + ErrorDetail(error);
            MessageBoxW(nullptr, message.c_str(), L"LOL 对局小助手更新", MB_OK | MB_ICONERROR);
        }
        return 1;
    }
}
#ifndef UPDATER_TEST
bool SamePath(const fs::path& a, const fs::path& b) {
    return _wcsicmp(a.c_str(), b.c_str()) == 0;
}
// 安装目录中的 Updater.exe 也是回滚目标。先复制当前程序再退出，由副本等待本进程退出后执行恢复。
void StartRecovery(const fs::path& executable, const fs::path& requested) {
    Require(SamePath(executable.filename(), L"Updater.exe"), "Run Updater.exe in the installation directory");
    auto install = executable.parent_path();
    auto root = install / L".update";
    Guard(root);
    if (fs::exists(DiskPath(root))) {
        auto lock = LockInstallation(install);
        auto path = ResolveRecovery(install, requested);
        if (!path.empty()) {
            auto job = Load(path);
            Require(!ApplicationRunning(job), "Close the assistant before running recovery");
            fs::path runner = job.root / L"runner" / L"Recovery.exe";
            AtomicCopy(executable, runner, job.token);
            Require(Hash(runner) == Hash(executable), "Recovery runner copy is damaged");
            std::wstring command = L"\"" + runner.wstring() + L"\" --recover \"" + path.wstring() + L"\" --wait " +
                std::to_wstring(GetCurrentProcessId());
            STARTUPINFOW startup{sizeof(startup)};
            PROCESS_INFORMATION process{};
            Require(CreateProcessW(runner.c_str(), command.data(), nullptr, nullptr, FALSE, 0, nullptr, job.root.c_str(),
                &startup, &process), "Cannot start recovery runner");
            CloseHandle(process.hThread);
            CloseHandle(process.hProcess);
            return;
        }
    }
    MessageBoxW(nullptr, L"未发现需要回滚的更新。若存在无效标记，已将其隔离在 .update 目录中。请重新启动助手。",
        L"LOL 对局小助手更新", MB_OK | MB_ICONINFORMATION);
}
void WaitForLauncher(const wchar_t* pid) {
    Handle parent(OpenProcess(SYNCHRONIZE, FALSE, std::stoul(pid)));
    if (!parent.value && GetLastError() == ERROR_INVALID_PARAMETER) return; // 启动器已退出
    Require(parent.value && WaitForSingleObject(parent.value, 15000) == WAIT_OBJECT_0,
        "Recovery launcher is still running; close it and try again");
}
#endif
} // namespace updater

#ifndef UPDATER_TEST
LRESULT CALLBACK UpdateWindowProc(HWND window, UINT message, WPARAM wparam, LPARAM lparam) {
    if (message == WM_CLOSE) return 0;
    if (message == WM_APP + 1) { DestroyWindow(window); PostQuitMessage((int)wparam); return 0; }
    return DefWindowProcW(window, message, wparam, lparam);
}
int WINAPI wWinMain(HINSTANCE instance, HINSTANCE, PWSTR, int) {
    using namespace updater;
    int count = 0;
    LPWSTR* args = CommandLineToArgvW(GetCommandLineW(), &count);
    fs::path job;
    bool recovery = false;
    try {
        Require(args && count >= 1, "Invalid update arguments");
        std::array<wchar_t, 32768> executable;
        DWORD length = GetModuleFileNameW(nullptr, executable.data(), (DWORD)executable.size());
        Require(length > 0 && length < executable.size(), "Cannot locate updater executable");
        fs::path self = fs::path(executable.data()).lexically_normal();
        Guard(self);
        if (count == 1) {
            StartRecovery(self, {});
            LocalFree(args); return 0;
        }
        recovery = std::wstring(args[1]) == L"--recover";
        bool launched = count == 5 && recovery && std::wstring(args[3]) == L"--wait";
        Require(launched || (count == 3 && (recovery || std::wstring(args[1]) == L"--job")), "Invalid update arguments");
        auto task = Load(args[2]);
        job = task.path;
        if (recovery && !launched && SamePath(self, task.install / L"Updater.exe")) {
            StartRecovery(self, job);
            LocalFree(args); return 0;
        }
        Require(SamePath(self, task.root / L"runner" / (launched ? L"Recovery.exe" : L"Updater.exe")),
            "Updater does not belong to this installation or transaction");
        if (launched) WaitForLauncher(args[4]);
    } catch (const std::exception& error) {
        std::wstring message = L"无法安全处理更新。请关闭本目录的助手和更新器后重试。若仍失败，请保留安装目录下的 .update 文件夹和日志，"
            L"使用完整安装包在新目录恢复，不要覆盖原备份。\n\n" + ErrorDetail(error);
        MessageBoxW(nullptr, message.c_str(), L"LOL 对局小助手更新", MB_OK | MB_ICONERROR);
        LocalFree(args); return 2;
    }
    LocalFree(args);
    INITCOMMONCONTROLSEX controls{sizeof(controls), ICC_PROGRESS_CLASS}; InitCommonControlsEx(&controls);
    WNDCLASSW type{}; type.hInstance = instance; type.lpfnWndProc = UpdateWindowProc; type.lpszClassName = L"LOLGameAssistantUpdater";
    type.hbrBackground = (HBRUSH)(COLOR_WINDOW + 1); type.hCursor = LoadCursor(nullptr, IDC_ARROW); RegisterClassW(&type);
    HWND window = CreateWindowW(type.lpszClassName, L"LOL 对局小助手 · 更新", WS_OVERLAPPED | WS_CAPTION,
        CW_USEDEFAULT, CW_USEDEFAULT, 510, 155, nullptr, nullptr, instance, nullptr);
    if (!window) return Run(job, recovery, true);
    statusWindow = CreateWindowW(L"STATIC", L"正在准备更新…", WS_CHILD | WS_VISIBLE, 20, 20, 460, 35, window, nullptr, instance, nullptr);
    HWND progress = CreateWindowW(PROGRESS_CLASSW, nullptr, WS_CHILD | WS_VISIBLE | PBS_MARQUEE, 20, 65, 460, 16, window, nullptr, instance, nullptr);
    SendMessageW(statusWindow, WM_SETFONT, (WPARAM)GetStockObject(DEFAULT_GUI_FONT), TRUE);
    SendMessageW(progress, PBM_SETMARQUEE, TRUE, 40);
    RECT area{}; SystemParametersInfoW(SPI_GETWORKAREA, 0, &area, 0);
    SetWindowPos(window, nullptr, area.left + (area.right - area.left - 510) / 2, area.top + (area.bottom - area.top - 155) / 2, 0, 0, SWP_NOSIZE | SWP_NOZORDER);
    ShowWindow(window, SW_SHOW);
    std::thread worker([=] { int result = Run(job, recovery, true); PostMessageW(window, WM_APP + 1, result, 0); });
    MSG message{};
    while (GetMessageW(&message, nullptr, 0, 0) > 0) { TranslateMessage(&message); DispatchMessageW(&message); }
    worker.join();
    return (int)message.wParam;
}
#endif
