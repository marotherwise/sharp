// SharpMenu.dll - in-process IExplorerCommand for Sharp's Windows 11 context menu.
// Keep this DLL native: Explorer loads it into its own process and calls these methods
// on the UI thread. Keep menu-construction methods free of I/O and network work.

#include <windows.h>
#include <shobjidl.h>
#include <stddef.h>

namespace {

// Keep in sync with src/FileType.cs; Dockerfile has no extension and is handled
// separately below.
const wchar_t* const kExtensions[] = {
    L"txt", L"text", L"log", L"md", L"markdown", L"mdx", L"rst", L"csv", L"tsv", L"nfo",
    L"bat", L"cmd", L"c", L"h", L"cpp", L"cc", L"cxx", L"hpp", L"hh", L"hxx",
    L"cs", L"csx", L"cake", L"css", L"diff", L"patch", L"dockerfile", L"go",
    L"html", L"htm", L"xhtml", L"vue", L"svelte", L"ini", L"cfg", L"conf",
    L"config", L"properties", L"editorconfig", L"gitconfig", L"env", L"java",
    L"js", L"jsx", L"mjs", L"cjs", L"json", L"jsonc", L"json5", L"jsonl",
    L"kt", L"kts", L"lua", L"php", L"phtml", L"ps1", L"psm1", L"psd1",
    L"py", L"pyw", L"pyi", L"rb", L"rs", L"scss", L"sass", L"less",
    L"sh", L"bash", L"zsh", L"ksh", L"sql", L"swift", L"toml",
    L"ts", L"tsx", L"mts", L"cts", L"xml", L"svg", L"xaml", L"xsl",
    L"xslt", L"csproj", L"props", L"targets", L"resx", L"yaml", L"yml"
};

// 06cf0cac-3668-4945-b98f-5d2112e36dc9. The same value is declared in
// packaging/AppxManifest.xml and src/ExplorerMenu.cs.
const GUID kCommandClsid = {
    0x06cf0cac, 0x3668, 0x4945, { 0xb9, 0x8f, 0x5d, 0x21, 0x12, 0xe3, 0x6d, 0xc9 }
};

HINSTANCE g_hinst = nullptr;
LONG g_refs = 0;

size_t StrLen(const wchar_t* s) {
    size_t n = 0;
    while (s && s[n]) ++n;
    return n;
}

wchar_t LowerAscii(wchar_t c) {
    return (c >= L'A' && c <= L'Z') ? (c + (L'a' - L'A')) : c;
}

bool EqualAscii(const wchar_t* a, const wchar_t* b) {
    if (!a || !b) return false;
    while (*a && *b) {
        if (LowerAscii(*a) != LowerAscii(*b)) return false;
        ++a;
        ++b;
    }
    return *a == 0 && *b == 0;
}

void CopyString(wchar_t* dst, size_t capacity, const wchar_t* src) {
    if (!dst || capacity == 0) return;
    size_t i = 0;
    while (src && src[i] && i + 1 < capacity) {
        dst[i] = src[i];
        ++i;
    }
    dst[i] = 0;
}

void AppendString(wchar_t* dst, size_t capacity, const wchar_t* src) {
    size_t at = StrLen(dst);
    if (at + 1 < capacity) CopyString(dst + at, capacity - at, src);
}

bool JoinPath(wchar_t* out, size_t capacity, const wchar_t* dir, const wchar_t* name) {
    if (!out || capacity == 0 || !dir || !name) return false;
    size_t n = StrLen(dir);
    if (n == 0) return false;
    if (n + StrLen(name) + 2 > capacity) return false;
    CopyString(out, capacity, dir);
    if (out[n - 1] != L'\\' && out[n - 1] != L'/') {
        out[n++] = L'\\';
        out[n] = 0;
    }
    AppendString(out, capacity, name);
    return true;
}

bool IsSupportedFile(const wchar_t* path) {
    if (!path || !*path) return false;
    const wchar_t* base = path;
    for (const wchar_t* p = path; *p; ++p) {
        if (*p == L'\\' || *p == L'/') base = p + 1;
    }
    if (!*base) return false;

    const wchar_t* dot = nullptr;
    for (const wchar_t* p = base; *p; ++p) {
        if (*p == L'.') dot = p;
    }
    const wchar_t* token = dot && dot[1] ? dot + 1 : base;
    for (size_t i = 0; i < sizeof(kExtensions) / sizeof(kExtensions[0]); ++i) {
        if (EqualAscii(token, kExtensions[i])) return true;
    }
    return false;
}

bool GetModuleDirectory(wchar_t* out, size_t capacity) {
    if (!out || capacity == 0) return false;
    DWORD n = GetModuleFileNameW(g_hinst, out, static_cast<DWORD>(capacity));
    if (n == 0 || n >= static_cast<DWORD>(capacity)) {
        out[0] = 0;
        return false;
    }
    wchar_t* slash = nullptr;
    for (DWORD i = 0; i < n; ++i) {
        if (out[i] == L'\\' || out[i] == L'/') slash = out + i;
    }
    if (!slash) {
        out[0] = 0;
        return false;
    }
    *slash = 0;
    return true;
}

bool GetSharpExe(wchar_t* out, size_t capacity) {
    wchar_t dir[4096];
    if (GetModuleDirectory(dir, sizeof(dir) / sizeof(dir[0]))) {
        if (JoinPath(out, capacity, dir, L"Sharp.exe") &&
            GetFileAttributesW(out) != INVALID_FILE_ATTRIBUTES) {
            return true;
        }
    }

    // A temporary/package staging directory can be replaced; remember the
    // install directory as a fallback. Reading a value is safe on the UI thread.
    HKEY key = nullptr;
    if (RegOpenKeyExW(HKEY_CURRENT_USER, L"Software\\Sharp\\Explorer", 0, KEY_READ, &key) == ERROR_SUCCESS) {
        DWORD type = 0;
        DWORD bytes = static_cast<DWORD>(capacity * sizeof(wchar_t));
        LONG result = RegQueryValueExW(key, L"AppDir", nullptr, &type, reinterpret_cast<BYTE*>(out), &bytes);
        RegCloseKey(key);
        if (result == ERROR_SUCCESS && type == REG_SZ && bytes > sizeof(wchar_t)) {
            out[capacity - 1] = 0;
            if (JoinPath(out, capacity, out, L"Sharp.exe") &&
                GetFileAttributesW(out) != INVALID_FILE_ATTRIBUTES) {
                return true;
            }
        }
    }
    return false;
}

bool AllocateString(const wchar_t* value, LPWSTR* out) {
    if (!out) return false;
    *out = nullptr;
    if (!value) return false;
    size_t bytes = (StrLen(value) + 1) * sizeof(wchar_t);
    wchar_t* copy = static_cast<wchar_t*>(CoTaskMemAlloc(bytes));
    if (!copy) return false;
    CopyString(copy, bytes / sizeof(wchar_t), value);
    *out = copy;
    return true;
}

bool GetDirectoryOf(const wchar_t* path, wchar_t* out, size_t capacity) {
    if (!path || !out || capacity == 0) return false;
    wchar_t* slash = nullptr;
    for (const wchar_t* p = path; *p; ++p) {
        if (*p == L'\\' || *p == L'/') slash = const_cast<wchar_t*>(p);
    }
    if (!slash) return false;
    size_t n = static_cast<size_t>(slash - path);
    if (n == 2 && path[1] == L':') n = 3;   // keep the drive root
    if (n + 1 > capacity) return false;
    for (size_t i = 0; i < n; ++i) out[i] = path[i];
    out[n] = 0;
    return true;
}

bool LaunchSharp(const wchar_t* exe, const wchar_t* file) {
    if (!exe || !file) return false;
    size_t need = StrLen(exe) + StrLen(file) + 8;
    wchar_t* command = static_cast<wchar_t*>(CoTaskMemAlloc(need * sizeof(wchar_t)));
    if (!command) return false;
    command[0] = L'"';
    CopyString(command + 1, need - 1, exe);
    AppendString(command, need, L"\" \"");
    AppendString(command, need, file);
    AppendString(command, need, L"\"");

    wchar_t workDir[4096];
    bool haveDir = GetDirectoryOf(exe, workDir, sizeof(workDir) / sizeof(workDir[0]));
    STARTUPINFOW si;
    PROCESS_INFORMATION pi;
    ZeroMemory(&si, sizeof(si));
    ZeroMemory(&pi, sizeof(pi));
    si.cb = sizeof(si);
    BOOL started = CreateProcessW(exe, command, nullptr, nullptr, FALSE, 0, nullptr,
                                  haveDir ? workDir : nullptr, &si, &pi);
    if (started) {
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
    }
    CoTaskMemFree(command);
    return started != FALSE;
}

class SharpCommand final : public IExplorerCommand {
public:
    SharpCommand() : refs_(0) {}

    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (riid == IID_IUnknown || riid == IID_IExplorerCommand) {
            *ppv = static_cast<IExplorerCommand*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }

    STDMETHODIMP_(ULONG) AddRef() override {
        ULONG n = static_cast<ULONG>(InterlockedIncrement(&refs_));
        InterlockedIncrement(&g_refs);
        return n;
    }

    STDMETHODIMP_(ULONG) Release() override {
        ULONG n = static_cast<ULONG>(InterlockedDecrement(&refs_));
        if (g_refs > 0) InterlockedDecrement(&g_refs);
        return n;
    }

    STDMETHODIMP GetTitle(IShellItemArray*, LPWSTR* title) override {
        if (!title) return E_POINTER;
        return AllocateString(L"Open with Sharp", title) ? S_OK : E_OUTOFMEMORY;
    }

    STDMETHODIMP GetIcon(IShellItemArray*, LPWSTR* icon) override {
        if (!icon) return E_POINTER;
        *icon = nullptr;
        wchar_t exe[4096];
        if (!GetSharpExe(exe, sizeof(exe) / sizeof(exe[0]))) return E_NOTIMPL;
        wchar_t value[4200];
        CopyString(value, sizeof(value) / sizeof(value[0]), exe);
        AppendString(value, sizeof(value) / sizeof(value[0]), L",0");
        return AllocateString(value, icon) ? S_OK : E_OUTOFMEMORY;
    }

    STDMETHODIMP GetToolTip(IShellItemArray*, LPWSTR* tip) override {
        if (!tip) return E_POINTER;
        return AllocateString(L"Open this text or code file in Sharp", tip) ? S_OK : E_OUTOFMEMORY;
    }

    STDMETHODIMP GetCanonicalName(GUID* name) override {
        if (!name) return E_POINTER;
        *name = kCommandClsid;
        return S_OK;
    }

    STDMETHODIMP GetState(IShellItemArray* items, BOOL, EXPCMDSTATE* state) override {
        if (!state) return E_POINTER;
        *state = ECS_HIDDEN;
        if (!items) return S_OK;
        DWORD count = 0;
        if (FAILED(items->GetCount(&count)) || count == 0) return S_OK;
        for (DWORD i = 0; i < count; ++i) {
            IShellItem* item = nullptr;
            if (FAILED(items->GetItemAt(i, &item)) || !item) return S_OK;
            LPWSTR path = nullptr;
            HRESULT hr = item->GetDisplayName(SIGDN_FILESYSPATH, &path);
            if (SUCCEEDED(hr) && path) {
                DWORD attrs = GetFileAttributesW(path);
                bool directory = attrs != INVALID_FILE_ATTRIBUTES && (attrs & FILE_ATTRIBUTE_DIRECTORY) != 0;
                if (directory || !IsSupportedFile(path)) hr = E_FAIL;
            }
            if (path) CoTaskMemFree(path);
            item->Release();
            if (FAILED(hr)) return S_OK;
        }
        *state = ECS_ENABLED;
        return S_OK;
    }

    STDMETHODIMP Invoke(IShellItemArray* items, IBindCtx*) override {
        if (!items) return E_INVALIDARG;
        DWORD count = 0;
        if (FAILED(items->GetCount(&count)) || count == 0) return E_INVALIDARG;
        wchar_t exe[4096];
        if (!GetSharpExe(exe, sizeof(exe) / sizeof(exe[0])))
            return HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND);

        HRESULT result = S_OK;
        bool launched = false;
        for (DWORD i = 0; i < count; ++i) {
            IShellItem* item = nullptr;
            if (FAILED(items->GetItemAt(i, &item)) || !item) continue;
            LPWSTR path = nullptr;
            HRESULT hr = item->GetDisplayName(SIGDN_FILESYSPATH, &path);
            if (SUCCEEDED(hr) && path) {
                DWORD attrs = GetFileAttributesW(path);
                bool directory = attrs != INVALID_FILE_ATTRIBUTES && (attrs & FILE_ATTRIBUTE_DIRECTORY) != 0;
                if (!directory && IsSupportedFile(path) && LaunchSharp(exe, path)) launched = true;
            }
            if (path) CoTaskMemFree(path);
            item->Release();
        }
        if (!launched) result = E_FAIL;
        return result;
    }

    STDMETHODIMP GetFlags(EXPCMDFLAGS* flags) override {
        if (!flags) return E_POINTER;
        *flags = static_cast<EXPCMDFLAGS>(0);
        return S_OK;
    }

    STDMETHODIMP EnumSubCommands(IEnumExplorerCommand** commands) override {
        if (!commands) return E_POINTER;
        *commands = nullptr;
        return E_NOTIMPL;
    }

private:
    LONG refs_;
};

class SharpFactory final : public IClassFactory {
public:
    SharpFactory() : refs_(0) {}

    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (riid == IID_IUnknown || riid == IID_IClassFactory) {
            *ppv = static_cast<IClassFactory*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }

    STDMETHODIMP_(ULONG) AddRef() override {
        ULONG n = static_cast<ULONG>(InterlockedIncrement(&refs_));
        InterlockedIncrement(&g_refs);
        return n;
    }

    STDMETHODIMP_(ULONG) Release() override {
        ULONG n = static_cast<ULONG>(InterlockedDecrement(&refs_));
        if (g_refs > 0) InterlockedDecrement(&g_refs);
        return n;
    }

    STDMETHODIMP CreateInstance(IUnknown* outer, REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (outer) return CLASS_E_NOAGGREGATION;
        static SharpCommand command;
        return command.QueryInterface(riid, ppv);
    }

    STDMETHODIMP LockServer(BOOL lock) override {
        if (lock) InterlockedIncrement(&g_refs);
        else if (g_refs > 0) InterlockedDecrement(&g_refs);
        return S_OK;
    }

private:
    LONG refs_;
};

SharpFactory g_factory;

} // namespace

extern "C" BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_hinst = module;
        DisableThreadLibraryCalls(module);
    }
    return TRUE;
}

extern "C" HRESULT __stdcall DllGetClassObject(REFCLSID clsid, REFIID riid, void** ppv) {
    if (!IsEqualGUID(clsid, kCommandClsid)) return CLASS_E_CLASSNOTAVAILABLE;
    return g_factory.QueryInterface(riid, ppv);
}

extern "C" HRESULT __stdcall DllCanUnloadNow() {
    return g_refs == 0 ? S_OK : S_FALSE;
}
