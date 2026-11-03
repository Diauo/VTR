"""Read-only Windows process/token/session diagnostics (no WMI or tasklist hangs)."""
import ctypes as C
from ctypes import wintypes as W
import os

k32 = C.WinDLL('kernel32', use_last_error=True)
adv = C.WinDLL('advapi32', use_last_error=True)
k32.GetCurrentProcess.restype = W.HANDLE
k32.OpenProcess.argtypes = [W.DWORD, W.BOOL, W.DWORD]
k32.OpenProcess.restype = W.HANDLE
k32.CloseHandle.argtypes = [W.HANDLE]
adv.OpenProcessToken.argtypes = [W.HANDLE, W.DWORD, C.POINTER(W.HANDLE)]
adv.GetTokenInformation.argtypes = [W.HANDLE, C.c_int, C.c_void_p, W.DWORD, C.POINTER(W.DWORD)]
k32.ProcessIdToSessionId.argtypes = [W.DWORD, C.POINTER(W.DWORD)]
k32.QueryFullProcessImageNameW.argtypes = [W.HANDLE, W.DWORD, W.LPWSTR, C.POINTER(W.DWORD)]

class PROCESSENTRY32W(C.Structure):
    _fields_ = [('dwSize', W.DWORD), ('cntUsage', W.DWORD), ('th32ProcessID', W.DWORD),
                ('th32DefaultHeapID', C.c_size_t), ('th32ModuleID', W.DWORD), ('cntThreads', W.DWORD),
                ('th32ParentProcessID', W.DWORD), ('pcPriClassBase', W.LONG), ('dwFlags', W.DWORD),
                ('szExeFile', W.WCHAR * 260)]

k32.CreateToolhelp32Snapshot.argtypes = [W.DWORD, W.DWORD]
k32.CreateToolhelp32Snapshot.restype = W.HANDLE
k32.Process32FirstW.argtypes = [W.HANDLE, C.POINTER(PROCESSENTRY32W)]
k32.Process32NextW.argtypes = [W.HANDLE, C.POINTER(PROCESSENTRY32W)]

def token_info(pid):
    session = W.DWORD()
    k32.ProcessIdToSessionId(pid, C.byref(session))
    result = {'pid': pid, 'session': session.value}
    process = k32.OpenProcess(0x1000, False, pid)
    if not process:
        return result | {'token_error': C.get_last_error()}
    token = W.HANDLE()
    try:
        image, length = C.create_unicode_buffer(32768), W.DWORD(32768)
        if k32.QueryFullProcessImageNameW(process, 0, image, C.byref(length)):
            result['image'] = image.value
        if not adv.OpenProcessToken(process, 0x8, C.byref(token)):
            return result | {'token_error': C.get_last_error()}
        for name, info_class in [('elevated', 20), ('app_container', 29), ('elevation_type', 18)]:
            value, size = W.DWORD(), W.DWORD()
            if adv.GetTokenInformation(token, info_class, C.byref(value), C.sizeof(value), C.byref(size)):
                result[name] = value.value
        return result
    finally:
        if token:
            k32.CloseHandle(token)
        k32.CloseHandle(process)

def processes():
    snapshot = k32.CreateToolhelp32Snapshot(2, 0)
    if snapshot == C.c_void_p(-1).value:
        raise C.WinError(C.get_last_error())
    entry = PROCESSENTRY32W()
    entry.dwSize = C.sizeof(entry)
    rows = []
    try:
        ok = k32.Process32FirstW(snapshot, C.byref(entry))
        while ok:
            if entry.szExeFile.lower() in {'vrserver.exe', 'vrmonitor.exe', 'vrcompositor.exe', 'steam.exe'}:
                rows.append({'name': entry.szExeFile, **token_info(entry.th32ProcessID)})
            ok = k32.Process32NextW(snapshot, C.byref(entry))
    finally:
        k32.CloseHandle(snapshot)
    return rows

def diagnostics():
    try:
        pipes = [p for p in os.listdir('\\\\.\\pipe\\') if any(s in p.lower() for s in ['steamvr', 'vr_serverpipe'])]
    except OSError as exc:
        pipes = {'error': str(exc)}
    return {'self': token_info(os.getpid()), 'vr_processes': processes(), 'vr_pipe_names': pipes}

if __name__ == '__main__':
    import json
    print(json.dumps(diagnostics(), indent=2))
