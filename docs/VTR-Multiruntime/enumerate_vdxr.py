"""Query installed VDXR extension table only: no instance, system, session or global override.

Uses the official OpenXR loader/runtime negotiation ABI solely for diagnostics.
The shipping VTR backend should use Khronos openxr_loader instead.
"""
import ctypes as C
import json
from pathlib import Path

class LoaderInfo(C.Structure):
    _fields_ = [('type', C.c_int32), ('version', C.c_uint32), ('size', C.c_size_t),
                ('minInterface', C.c_uint32), ('maxInterface', C.c_uint32), ('minApi', C.c_uint64), ('maxApi', C.c_uint64)]

class RuntimeInfo(C.Structure):
    _fields_ = [('type', C.c_int32), ('version', C.c_uint32), ('size', C.c_size_t),
                ('interface', C.c_uint32), ('api', C.c_uint64), ('getProc', C.c_void_p)]

class Extension(C.Structure):
    _fields_ = [('type', C.c_int32), ('next', C.c_void_p), ('name', C.c_char * 128), ('version', C.c_uint32)]

def check(rc):
    if rc < 0:
        raise RuntimeError(f'XrResult={rc}')

root = Path(__file__).resolve().parent
manifest = Path('C:/Program Files/Virtual Desktop Streamer/OpenXR/virtualdesktop-openxr.json')
content = json.loads(manifest.read_text())
dllpath = (manifest.parent / content['runtime']['library_path']).resolve()
result = {'manifest': str(manifest), 'dll': str(dllpath), 'created_instance': False, 'created_session': False}
try:
    dll = C.WinDLL(str(dllpath))
    negotiate = dll.xrNegotiateLoaderRuntimeInterface
    negotiate.argtypes = [C.POINTER(LoaderInfo), C.POINTER(RuntimeInfo)]
    negotiate.restype = C.c_int32
    loader = LoaderInfo(1, 1, C.sizeof(LoaderInfo), 1, 1, 1 << 48, (1 << 48) | (1 << 32) | 4095)
    runtime = RuntimeInfo(3, 1, C.sizeof(RuntimeInfo))
    check(negotiate(C.byref(loader), C.byref(runtime)))
    getproc = C.WINFUNCTYPE(C.c_int32, C.c_void_p, C.c_char_p, C.POINTER(C.c_void_p))(runtime.getProc)
    address = C.c_void_p()
    check(getproc(None, b'xrEnumerateInstanceExtensionProperties', C.byref(address)))
    enumerate_ext = C.WINFUNCTYPE(C.c_int32, C.c_char_p, C.c_uint32, C.POINTER(C.c_uint32), C.POINTER(Extension))(address.value)
    count = C.c_uint32()
    check(enumerate_ext(None, 0, C.byref(count), None))
    extensions = (Extension * count.value)()
    for ext in extensions:
        ext.type = 2
    check(enumerate_ext(None, count.value, C.byref(count), extensions))
    result['extensions'] = {ext.name.decode(): ext.version for ext in extensions}
    result['headless_supported'] = 'XR_MND_headless' in result['extensions']
    result['runtime_api_version'] = [runtime.api >> 48, (runtime.api >> 32) & 65535, runtime.api & 0xffffffff]
except Exception as exc:
    result['error'] = str(exc)
(root / 'runtime-audit-2026-11-03/vdxr-extensions.json').write_text(json.dumps(result, indent=2), encoding='utf-8')
print(json.dumps(result, indent=2), flush=True)
