#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <string>

// Keep the foreground bridge available for manual diagnostics. The login
// shortcut uses this GUI entry point so Windows never allocates a console.
int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR arguments, int) {
    std::wstring path(32768, L'\0');
    const auto length = GetModuleFileNameW(nullptr, path.data(), static_cast<DWORD>(path.size()));
    if (!length || length >= path.size()) return 2;
    path.resize(length);
    const auto separator = path.find_last_of(L'\\');
    if (separator == std::wstring::npos) return 2;
    path.resize(separator + 1);
    path += L"synergy-input-bridge.exe";

    // Preserve quoting and the shortcut's working directory. No shell, PATH
    // search, arbitrary command, argument logging or inherited handles.
    std::wstring command = L"\"" + path + L"\" " + arguments;
    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION child{};
    if (!CreateProcessW(path.c_str(), command.data(), nullptr, nullptr, FALSE,
                        CREATE_NO_WINDOW, nullptr, nullptr, &startup, &child)) return 2;
    CloseHandle(child.hThread);
    // Surface immediate errors to the caller without supervising or restarting
    // a healthy listener. The bridge owns all session recovery.
    const DWORD state = WaitForSingleObject(child.hProcess, 2000);
    DWORD result = 0;
    if (state == WAIT_FAILED ||
        (state == WAIT_OBJECT_0 && !GetExitCodeProcess(child.hProcess, &result))) result = 2;
    CloseHandle(child.hProcess);
    return static_cast<int>(result);
}
