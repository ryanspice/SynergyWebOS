#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <string_view>

// A distinct success code proves the child actually ran and was observed.
int wmain(int argc, wchar_t** argv) {
    if (GetConsoleWindow() != nullptr) return 3;
    if (argc != 5 || std::wstring_view(argv[1]) != L"--cert" ||
        std::wstring_view(argv[2]) != L"folder with spaces\\test.pem" ||
        std::wstring_view(argv[3]) != L"--listen" ||
        std::wstring_view(argv[4]) != L"127.0.0.1") return 4;
    return 73;
}
