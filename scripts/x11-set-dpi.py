#!/usr/bin/env python3
"""在隔离X11显示中设置Xft.dpi资源，供原生窗口缩放探针读取。"""
import ctypes
import sys
import time

lib = ctypes.CDLL("libX11.so.6")
lib.XOpenDisplay.argtypes = [ctypes.c_char_p]
lib.XOpenDisplay.restype = ctypes.c_void_p
lib.XDefaultRootWindow.argtypes = [ctypes.c_void_p]
lib.XDefaultRootWindow.restype = ctypes.c_ulong
lib.XInternAtom.argtypes = [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_int]
lib.XInternAtom.restype = ctypes.c_ulong
lib.XChangeProperty.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_ulong, ctypes.c_int,
    ctypes.c_int, ctypes.c_int, ctypes.c_char_p, ctypes.c_int]
lib.XChangeProperty.restype = ctypes.c_int
lib.XFlush.argtypes = [ctypes.c_void_p]
lib.XFlush.restype = ctypes.c_int
lib.XCloseDisplay.argtypes = [ctypes.c_void_p]
lib.XCloseDisplay.restype = ctypes.c_int
lib.XCloseDisplay.restype = ctypes.c_int

dpi = int(sys.argv[1])
display = lib.XOpenDisplay(None)
if not display:
    raise RuntimeError("XOpenDisplay失败")
try:
    root = lib.XDefaultRootWindow(display)
    atom = lib.XInternAtom(display, b"RESOURCE_MANAGER", 0)
    value = f"Xft.dpi:\t{dpi}\n".encode("ascii")
    lib.XChangeProperty(display, root, atom, 31, 8, 0, value, len(value))
    lib.XFlush(display)
    print(f"Xft.dpi={dpi}", flush=True)
    if "--hold" in sys.argv:
        time.sleep(60)
finally:
    lib.XCloseDisplay(display)


