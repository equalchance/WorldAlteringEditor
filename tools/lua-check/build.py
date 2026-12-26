"""Builds LuaCheck.dll, which the script window uses to find mistakes in Lua scripts, into src/TSMapEditor/TI.

    git clone --branch v5.4.9 --depth 1 https://github.com/lua/lua.git <folder>
    py -3 build.py <folder>

lua_config.h is the file of the same name in the engine (src/new/luascript). Needs Visual Studio 2022 with C++.
"""
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
TARGET = HERE.parent.parent / "src/TSMapEditor/TI/LuaCheck.dll"
FILES = ("lapi lauxlib lcode lctype ldebug ldo ldump lfunc lgc llex lmem lobject lopcodes lparser lstate lstring ltable ltm lundump lvm lzio").split()


def main():
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    lua = Path(sys.argv[1]).resolve()
    if '#define LUA_VERSION_RELEASE\t"9"' not in (lua / "lua.h").read_text() and 'LUA_VERSION_RELEASE\tLUA_VERSION_NUM * 100 + 9' not in (lua / "lua.h").read_text():
        print("Note: this does not look like Lua 5.4.9")
    vswhere = Path(os.environ["ProgramFiles(x86)"]) / "Microsoft Visual Studio/Installer/vswhere.exe"
    studio = subprocess.check_output([vswhere, "-products", "*", "-latest", "-property", "installationPath"], text=True).strip()
    with tempfile.TemporaryDirectory() as work:
        sources = " ".join(f'"{lua / (name + ".c")}"' for name in FILES)
        batch = Path(work) / "build.cmd"
        batch.write_text(f'@call "{studio}\\VC\\Auxiliary\\Build\\vcvars64.bat" >nul\n'
                         f'cl /nologo /O2 /MT /TP /W0 /EHsc /fp:precise /Brepro /I"{lua}" /FI"{HERE / "lua_config.h"}" {sources} "{HERE / "lua_check.cpp"}" '
                         f'/LD /Fe:LuaCheck.dll /link /Brepro\n')
        result = subprocess.run(["cmd", "/c", str(batch)], cwd=work, capture_output=True, text=True)
        if result.returncode:
            sys.exit(result.stdout + result.stderr)
        shutil.copy(Path(work) / "LuaCheck.dll", TARGET)
    print("written:", TARGET, TARGET.stat().st_size, "bytes")


if __name__ == "__main__":
    main()
