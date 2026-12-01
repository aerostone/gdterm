#!/usr/bin/env python3
"""Check the installed desktop entry with the same GLib API used by Linux menus."""
import argparse
import ctypes
import ctypes.util
import json
import os
from pathlib import Path


def check(path, launch=False):
    class Error(ctypes.Structure):
        _fields_ = [('domain', ctypes.c_uint), ('code', ctypes.c_int), ('message', ctypes.c_char_p)]
    gio = ctypes.CDLL(ctypes.util.find_library('gio-2.0') or 'libgio-2.0.so.0')
    gio.g_desktop_app_info_new_from_filename.argtypes = [ctypes.c_char_p]
    gio.g_desktop_app_info_new_from_filename.restype = ctypes.c_void_p
    gio.g_app_info_get_commandline.argtypes = [ctypes.c_void_p]
    gio.g_app_info_get_commandline.restype = ctypes.c_char_p
    gio.g_app_info_launch.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p, ctypes.POINTER(ctypes.POINTER(Error))]
    gio.g_app_info_launch.restype = ctypes.c_int
    gio.g_error_free.argtypes = [ctypes.POINTER(Error)]
    gio.g_object_unref.argtypes = [ctypes.c_void_p]
    app = gio.g_desktop_app_info_new_from_filename(os.fsencode(Path(path).resolve()))
    if not app:
        raise ValueError('GLib rejected the desktop entry.')
    try:
        if not gio.g_app_info_get_commandline(app):
            raise ValueError('GLib could not read the desktop entry Exec command.')
        error = ctypes.POINTER(Error)()
        if launch and not gio.g_app_info_launch(app, None, None, ctypes.byref(error)):
            message = error.contents.message.decode(errors='replace') if error else 'No GLib error details.'
            if error:
                gio.g_error_free(error)
            raise ValueError('GLib could not launch the installed desktop entry: ' + message)
    finally:
        gio.g_object_unref(app)
    return {'glib_desktop_entry_loaded': True, 'exec_command_present': True, 'launched': launch}


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('entry', type=Path)
    parser.add_argument('--launch', action='store_true')
    args = parser.parse_args()
    print(json.dumps(check(args.entry, args.launch)))
