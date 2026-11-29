// SPDX-License-Identifier: GPL-2.0-only
#include <windows.h>
#include <shobjidl.h>

int main()
{
    const CLSID clsid = {0x79aaaa41, 0x782f, 0x4af2, {0xb9, 0x37, 0x4a, 0x58, 0x7c, 0x77, 0xfa, 0xbe}};
    if (DllGetClassObject(clsid, IID_IClassFactory, nullptr) != E_POINTER) return 1;
    IClassFactory *factory = nullptr;
    if (FAILED(DllGetClassObject(clsid, IID_PPV_ARGS(&factory))) || DllCanUnloadNow() != S_FALSE) return 2;
    if (factory->CreateInstance(nullptr, IID_IExplorerCommand, nullptr) != E_POINTER) return 3;
    IExplorerCommand *command = nullptr;
    if (FAILED(factory->CreateInstance(nullptr, IID_PPV_ARGS(&command)))) return 4;
    factory->Release();
    const bool guarded = command->GetTitle(nullptr, nullptr) == E_POINTER &&
        command->GetIcon(nullptr, nullptr) == E_POINTER && command->GetToolTip(nullptr, nullptr) == E_POINTER &&
        command->GetCanonicalName(nullptr) == E_POINTER && command->GetState(nullptr, FALSE, nullptr) == E_POINTER &&
        command->GetFlags(nullptr) == E_POINTER && command->EnumSubCommands(nullptr) == E_POINTER &&
        command->Invoke(nullptr, nullptr) == E_INVALIDARG;
    command->Release();
    return guarded && DllCanUnloadNow() == S_OK ? 0 : 5;
}
