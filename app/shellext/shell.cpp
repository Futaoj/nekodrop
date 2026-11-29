// SPDX-License-Identifier: GPL-2.0-only
// nekodrop's entry in the Windows 11 Explorer context menu ("用 nekodrop 发送"
// on the first level, not under "Show more options"). Windows 11 only shows
// verbs from packaged apps there, so this IExplorerCommand is declared by a
// sparse package (installer\sparse\AppxManifest.xml) whose external location
// is the install folder. Invoking it starts nekodrop.exe --send with the
// selected paths; the client takes it from there.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shlobj.h>
#include <shobjidl.h>
#include <shlwapi.h>
#include <string>
#include <new>
#include <memory>
#include <stdexcept>

// {79AAAA41-782F-4AF2-B937-4A587C77FABE}, also in AppxManifest.xml.
static const CLSID CLSID_NekoSend = {0x79aaaa41, 0x782f, 0x4af2, {0xb9, 0x37, 0x4a, 0x58, 0x7c, 0x77, 0xfa, 0xbe}};

static HMODULE g_module;
static LONG g_objects;

static std::wstring folder()
{
    std::wstring s(32768, L'\0');
    DWORD n = GetModuleFileNameW(g_module, &s[0], static_cast<DWORD>(s.size()));
    if (!n || n == s.size()) throw std::runtime_error("module path unavailable");
    s.resize(n);
    return s.substr(0, s.find_last_of(L'\\'));
}

static std::wstring exe() { return folder() + L"\\nekodrop.exe"; }

// A per-user response file carries selections too large for CreateProcess.
// Only its generated GUID travels on the command line and the UI pipe.
static HRESULT selection_file(const std::wstring &paths, std::wstring &id, std::wstring &path)
{
    GUID guid;
    HRESULT hr = CoCreateGuid(&guid);
    if (FAILED(hr)) return hr;
    wchar_t text[40];
    if (!StringFromGUID2(guid, text, ARRAYSIZE(text))) return E_FAIL;
    id = text;
    PWSTR raw = nullptr;
    hr = SHGetKnownFolderPath(FOLDERID_LocalAppData, 0, nullptr, &raw);
    if (FAILED(hr)) return hr;
    std::unique_ptr<wchar_t, decltype(&CoTaskMemFree)> base(raw, CoTaskMemFree);
    std::wstring dir = std::wstring(base.get()) + L"\\nekodrop\\handoff";
    int result = SHCreateDirectoryExW(nullptr, dir.c_str(), nullptr);
    if (result != ERROR_SUCCESS && result != ERROR_ALREADY_EXISTS) return HRESULT_FROM_WIN32(result);
    path = dir + L"\\" + id + L".txt";
    HANDLE f = CreateFileW(path.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (f == INVALID_HANDLE_VALUE) return HRESULT_FROM_WIN32(GetLastError());
    DWORD n = 0, total = static_cast<DWORD>(paths.size() * sizeof(wchar_t));
    hr = WriteFile(f, paths.data(), total, &n, nullptr) && n == total ? S_OK : E_FAIL;
    CloseHandle(f);
    if (FAILED(hr)) DeleteFileW(path.c_str());
    return hr;
}

// The client's language choice (HKCU\Software\nekodrop, Language = zh | en),
// else the Windows display language.
static bool chinese()
{
    wchar_t v[8] = {};
    DWORD size = sizeof v;
    if (RegGetValueW(HKEY_CURRENT_USER, L"Software\\nekodrop", L"Language", RRF_RT_REG_SZ, nullptr, v, &size) == ERROR_SUCCESS)
        return v[0] == L'z';
    return PRIMARYLANGID(GetUserDefaultUILanguage()) == LANG_CHINESE;
}

static void quote(std::wstring &cmd, const std::wstring &arg)
{
    // CommandLineToArgvW rules: backslashes before a quote are doubled.
    cmd += L" \"";
    size_t slashes = 0;
    for (wchar_t c : arg) {
        if (c == L'\\') { slashes++; continue; }
        if (c == L'"') cmd.append(slashes * 2 + 1, L'\\');
        else cmd.append(slashes, L'\\');
        slashes = 0;
        cmd += c;
    }
    cmd.append(slashes * 2, L'\\');
    cmd += L'"';
}

class SendCommand final : public IExplorerCommand {
    LONG _refs = 1;
public:
    SendCommand() { InterlockedIncrement(&g_objects); }
    ~SendCommand() { InterlockedDecrement(&g_objects); }

    IFACEMETHODIMP QueryInterface(REFIID riid, void **ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IExplorerCommand) {
            *ppv = static_cast<IExplorerCommand *>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    IFACEMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&_refs); }
    IFACEMETHODIMP_(ULONG) Release() override
    {
        LONG r = InterlockedDecrement(&_refs);
        if (!r) delete this;
        return r;
    }

    IFACEMETHODIMP GetTitle(IShellItemArray *, LPWSTR *name) override
    {
        if (!name) return E_POINTER;
        return SHStrDupW(chinese() ? L"用 nekodrop 发送" : L"Send with nekodrop", name);
    }
    IFACEMETHODIMP GetIcon(IShellItemArray *, LPWSTR *icon) override try
    {
        if (!icon) return E_POINTER;
        *icon = nullptr;
        return SHStrDupW((exe() + L",0").c_str(), icon);
    } catch (const std::bad_alloc &) { return E_OUTOFMEMORY; } catch (...) { return E_FAIL; }
    IFACEMETHODIMP GetToolTip(IShellItemArray *, LPWSTR *tip) override
    {
        if (!tip) return E_POINTER;
        *tip = nullptr;
        return E_NOTIMPL;
    }
    IFACEMETHODIMP GetCanonicalName(GUID *guid) override
    {
        if (!guid) return E_POINTER;
        *guid = CLSID_NekoSend;
        return S_OK;
    }
    IFACEMETHODIMP GetState(IShellItemArray *items, BOOL, EXPCMDSTATE *state) override
    {
        if (!state) return E_POINTER;
        // Only things on disk can be sent (not Control Panel items and the like).
        *state = ECS_ENABLED;
        if (items) {
            SFGAOF attrs = 0;
            if (SUCCEEDED(items->GetAttributes(SIATTRIBFLAGS_AND, SFGAO_FILESYSTEM, &attrs)) &&
                !(attrs & SFGAO_FILESYSTEM))
                *state = ECS_HIDDEN;
        }
        return S_OK;
    }
    IFACEMETHODIMP Invoke(IShellItemArray *items, IBindCtx *) override try
    {
        if (!items) return E_INVALIDARG;
        DWORD count = 0;
        if (FAILED(items->GetCount(&count))) return E_FAIL;
        std::wstring dir = folder(), app = dir + L"\\nekodrop.exe";
        std::wstring cmd = L"\"" + app + L"\"", paths, response;
        cmd += L" --send";
        for (DWORD i = 0; i < count; i++) {
            IShellItem *raw = nullptr;
            if (FAILED(items->GetItemAt(i, &raw))) continue;
            auto release = [](IShellItem *p) { p->Release(); };
            std::unique_ptr<IShellItem, decltype(release)> item(raw, release);
            LPWSTR path = nullptr;
            if (SUCCEEDED(item->GetDisplayName(SIGDN_FILESYSPATH, &path))) {
                std::unique_ptr<wchar_t, decltype(&CoTaskMemFree)> owned(path, CoTaskMemFree);
                if (wcspbrk(path, L"\r\n")) return E_INVALIDARG;
                paths += path;
                paths += L'\n';
                if (paths.size() > 4 * 1024 * 1024) return HRESULT_FROM_WIN32(ERROR_BUFFER_OVERFLOW);
                if (cmd.size() < 31000) quote(cmd, path);
            }
        }
        if (cmd.size() >= 31000) {
            std::wstring id;
            HRESULT hr = selection_file(paths, id, response);
            if (FAILED(hr)) return hr;
            cmd = L"\"" + app + L"\" --send-list " + id;
        }
        STARTUPINFOW si = {sizeof si};
        PROCESS_INFORMATION pi = {};
        if (!CreateProcessW(app.c_str(), &cmd[0], nullptr, nullptr, FALSE, 0, nullptr, dir.c_str(), &si, &pi)) {
            HRESULT hr = HRESULT_FROM_WIN32(GetLastError());
            if (!response.empty()) DeleteFileW(response.c_str());
            return hr;
        }
        // The client brings its own window forward; let it.
        AllowSetForegroundWindow(pi.dwProcessId);
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        return S_OK;
    } catch (const std::bad_alloc &) { return E_OUTOFMEMORY; } catch (...) { return E_FAIL; }
    IFACEMETHODIMP GetFlags(EXPCMDFLAGS *flags) override
    {
        if (!flags) return E_POINTER;
        *flags = ECF_DEFAULT;
        return S_OK;
    }
    IFACEMETHODIMP EnumSubCommands(IEnumExplorerCommand **e) override
    {
        if (!e) return E_POINTER;
        *e = nullptr;
        return E_NOTIMPL;
    }
};

class Factory final : public IClassFactory {
public:
    IFACEMETHODIMP QueryInterface(REFIID riid, void **ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IClassFactory) {
            *ppv = static_cast<IClassFactory *>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    IFACEMETHODIMP_(ULONG) AddRef() override { InterlockedIncrement(&g_objects); return 2; }
    IFACEMETHODIMP_(ULONG) Release() override { InterlockedDecrement(&g_objects); return 1; }
    IFACEMETHODIMP CreateInstance(IUnknown *outer, REFIID riid, void **ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (outer) return CLASS_E_NOAGGREGATION;
        auto *cmd = new (std::nothrow) SendCommand();
        if (!cmd) return E_OUTOFMEMORY;
        HRESULT hr = cmd->QueryInterface(riid, ppv);
        cmd->Release();
        return hr;
    }
    IFACEMETHODIMP LockServer(BOOL lock) override
    {
        if (lock) InterlockedIncrement(&g_objects);
        else InterlockedDecrement(&g_objects);
        return S_OK;
    }
};

static Factory g_factory;

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH) {
        g_module = module;
        DisableThreadLibraryCalls(module);
    }
    return TRUE;
}

STDAPI DllGetClassObject(REFCLSID clsid, REFIID riid, void **ppv)
{
    if (!ppv) return E_POINTER;
    if (clsid != CLSID_NekoSend) {
        *ppv = nullptr;
        return CLASS_E_CLASSNOTAVAILABLE;
    }
    return g_factory.QueryInterface(riid, ppv);
}

STDAPI DllCanUnloadNow() { return g_objects ? S_FALSE : S_OK; }
