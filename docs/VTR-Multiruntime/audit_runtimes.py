"""Read-only runtime inventory. No VR sessions or global runtime changes."""
import ctypes as C
from ctypes import wintypes as W
import json
import os
from pathlib import Path
import sys
import winreg as R
from datetime import datetime, timezone
from win_diagnostics import k32, PROCESSENTRY32W, token_info, diagnostics

ROOT = Path(__file__).resolve().parent
OUT = ROOT / 'runtime-audit-2026-11-03'
OUT.mkdir(exist_ok=True)

def registry(root, path, view):
    try:
        with R.OpenKey(root, path, 0, R.KEY_READ | view) as key:
            values = {}
            for i in range(R.QueryInfoKey(key)[1]):
                name, value, kind = R.EnumValue(key, i)
                values[name] = value
            return values
    except OSError as exc:
        return {'error': str(exc)}

def file_info(path):
    path = Path(path)
    result = {'path': str(path), 'exists': path.exists()}
    if not path.is_file():
        return result
    result['size'] = path.stat().st_size
    ver = C.WinDLL('version', use_last_error=True)
    ver.GetFileVersionInfoSizeW.argtypes = [W.LPCWSTR, C.POINTER(W.DWORD)]
    ver.GetFileVersionInfoW.argtypes = [W.LPCWSTR, W.DWORD, W.DWORD, C.c_void_p]
    ver.VerQueryValueW.argtypes = [C.c_void_p, W.LPCWSTR, C.POINTER(C.c_void_p), C.POINTER(W.UINT)]
    dummy = W.DWORD()
    size = ver.GetFileVersionInfoSizeW(str(path), C.byref(dummy))
    if size:
        data = C.create_string_buffer(size)
        ver.GetFileVersionInfoW(str(path), 0, size, data)
        ptr, count = C.c_void_p(), W.UINT()
        if ver.VerQueryValueW(data, '\\', C.byref(ptr), C.byref(count)):
            words = C.cast(ptr, C.POINTER(W.DWORD))
            result['file_version'] = '.'.join(str(x) for x in [words[2] >> 16, words[2] & 65535, words[3] >> 16, words[3] & 65535])
    return result

report = {'utc': datetime.now(timezone.utc).isoformat(), 'diagnostics': diagnostics(),
          'environment': {k: v for k, v in os.environ.items() if k.startswith(('XR_', 'VR_', 'OPENXR', 'OPENVR'))}, 'registry': {}}
for label, hive in [('HKLM', R.HKEY_LOCAL_MACHINE), ('HKCU', R.HKEY_CURRENT_USER)]:
    for bits, view in [(64, R.KEY_WOW64_64KEY), (32, R.KEY_WOW64_32KEY)]:
        for suffix in ['', '\\AvailableRuntimes', '\\ApiLayers\\Implicit', '\\ApiLayers\\Explicit']:
            path = 'SOFTWARE\\Khronos\\OpenXR\\1' + suffix
            report['registry'][f'{label}/{bits}/{suffix or "root"}'] = registry(hive, path, view)

all_rows = []
snapshot = k32.CreateToolhelp32Snapshot(2, 0)
entry = PROCESSENTRY32W()
entry.dwSize = C.sizeof(entry)
try:
    ok = k32.Process32FirstW(snapshot, C.byref(entry))
    while ok:
        name = entry.szExeFile
        if any(s in name.lower() for s in ['virtualdesktop', 'vrserver', 'vrcompositor', 'vrmonitor', 'ovrserver', 'pico', 'vtr', 'openxr']):
            all_rows.append({'name': name, **token_info(entry.th32ProcessID)})
        ok = k32.Process32NextW(snapshot, C.byref(entry))
finally:
    k32.CloseHandle(snapshot)
report['related_processes'] = all_rows
manifests = set()
for values in report['registry'].values():
    for key, value in values.items():
        for candidate in [key, value]:
            if isinstance(candidate, str) and candidate.lower().endswith('.json'):
                manifests.add(candidate)
vd = Path(os.environ.get('ProgramFiles', 'C:/Program Files')) / 'Virtual Desktop Streamer'
for base in [vd, Path('C:/Program Files/Oculus/Support/oculus-runtime'), Path('D:/Program/PICO Connect')]:
    if base.exists():
        manifests.update(str(p) for p in base.rglob('*.json') if any(x in p.name.lower() for x in ['openxr', 'runtime', 'virtualdesktop', 'pico']))
pathreg = Path(os.environ['LOCALAPPDATA']) / 'openvr/openvrpaths.vrpath'
if pathreg.exists():
    report['openvr_paths'] = json.loads(pathreg.read_text())
    for runtime in report['openvr_paths'].get('runtime', []):
        manifests.update(str(p) for p in Path(runtime).glob('*xr*.json'))
report['manifests'] = []
for name in sorted(manifests):
    if 'rendermodels' in name.lower() or 'resources' in name.lower():
        continue
    item = file_info(name)
    if item['exists']:
        try:
            item['content'] = json.loads(Path(name).read_text(encoding='utf-8-sig'))
            dll = item['content'].get('runtime', {}).get('library_path')
            if dll:
                path = Path(os.path.expandvars(dll))
                if not path.is_absolute():
                    path = Path(name).parent / path
                item['dll'] = file_info(path.resolve())
        except Exception as exc:
            item['error'] = str(exc)
    report['manifests'].append(item)
report['files'] = [file_info(p) for p in vd.glob('*.exe')]
log = Path(os.environ['ProgramData']) / 'Virtual Desktop/OpenXR.log'
if log.exists():
    with log.open('rb') as stream:
        stream.seek(max(0, log.stat().st_size - 30000))
        text = stream.read().decode('utf-8', errors='replace')
    # Keep only runtime capabilities/initialization lines, not whole user activity.
    selected = [line for line in text.splitlines() if any(s in line.lower() for s in ['version', 'headless', 'extension', 'runtimename', 'runtimeversion', 'session', 'initialize', 'openxr'])]
    (OUT / 'vdxr-capability-log.txt').write_text('\n'.join(selected), encoding='utf-8')
(OUT / 'environment.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
print(json.dumps({'registry': report['registry'], 'related_processes': report['related_processes'], 'manifests': report['manifests'], 'files': report['files']}, indent=2))
