/*
 *  Reads a Lua script with the same Lua version and settings as Twisted Insurrection and tells the editor what is in it.
 *  Nothing of the script is run.
 *
 *  SPDX-License-Identifier: GPL-3.0-or-later
 */

#include "lua.h"
#include "lauxlib.h"
#include "lobject.h"
#include "lstate.h"
#include "ldebug.h"
#include "lopcodes.h"
#include "lfunc.h"

#include <cstring>
#include <new>
#include <string>

static const size_t MemoryLimit = 64 * 1024 * 1024;     // a damaged script must not take the editor with it

static void* Allocate(void* user, void* block, size_t old_size, size_t new_size)
{
    size_t& used = *static_cast<size_t*>(user);
    if (block == nullptr) old_size = 0;
    if (new_size == 0) { free(block); used -= old_size; return nullptr; }
    if (new_size > old_size && used + (new_size - old_size) > MemoryLimit) return nullptr;
    void* result = realloc(block, new_size);
    if (result != nullptr) used += new_size - old_size;
    return result;
}

static void Add(std::string& out, char kind, int line, const char* text, size_t length, int number = 0)
{
    out += kind;
    out += '\t';
    out += std::to_string(line);
    out += '\t';
    out += std::to_string(number);
    out += '\t';
    for (size_t n = 0; n < length; n++) out += static_cast<unsigned char>(text[n]) < ' ' ? ' ' : text[n];
    out += '\n';
}

static bool Is_Globals(const Proto* proto, int upvalue)
{
    if (upvalue >= proto->sizeupvalues || proto->upvalues[upvalue].name == nullptr) return false;
    return std::strcmp(getstr(proto->upvalues[upvalue].name), "_ENV") == 0;
}

/*
 *  G  a global name is read          A  a global gets a value           M  a method is called, unit:Name()
 *  F  a global gets a function; the number is how many parameters it has
 */
static void Look(const Proto* proto, bool is_main, std::string& out)
{
    for (int pc = 0; pc < proto->sizecode; pc++) {
        const Instruction code = proto->code[pc];
        const TValue* name = nullptr;
        char kind = 0;
        int number = is_main ? 1 : 0;

        switch (GET_OPCODE(code)) {
        case OP_GETTABUP:
            if (Is_Globals(proto, GETARG_B(code))) { kind = 'G'; name = &proto->k[GETARG_C(code)]; }
            break;
        case OP_SELF:
            if (GETARG_k(code)) { kind = 'M'; name = &proto->k[GETARG_C(code)]; }
            break;
        case OP_SETTABUP:
            if (Is_Globals(proto, GETARG_A(code))) {
                kind = 'A';
                name = &proto->k[GETARG_B(code)];
                if (pc > 0 && !GETARG_k(code) && GET_OPCODE(proto->code[pc - 1]) == OP_CLOSURE && GETARG_A(proto->code[pc - 1]) == GETARG_C(code)) {
                    const Proto* function = proto->p[GETARG_Bx(proto->code[pc - 1])];
                    kind = 'F';
                    number = function->is_vararg ? -1 : function->numparams;
                    Add(out, kind, function->linedefined, getstr(tsvalue(name)), tsslen(tsvalue(name)), number);
                    continue;
                }
            }
            break;
        default:
            break;
        }
        if (kind != 0 && ttisstring(name)) Add(out, kind, luaG_getfuncline(proto, pc), getstr(tsvalue(name)), tsslen(tsvalue(name)), number);
    }
    for (int n = 0; n < proto->sizep; n++) Look(proto->p[n], false, out);
}

struct Job { const char* Text; size_t Length; std::string* Out; };

static int Load(lua_State* lua)
{
    const Job& job = *static_cast<Job*>(lua_touserdata(lua, 1));
    if (luaL_loadbufferx(lua, job.Text, job.Length, "=line", "t") != LUA_OK) return lua_error(lua);
    Look(clLvalue(s2v(lua->top.p - 1))->p, true, *job.Out);
    return 0;
}

static void Check(const char* text, size_t length, std::string& out)
{
    size_t used = 0;
    lua_State* lua = lua_newstate(Allocate, &used);
    if (lua == nullptr) { Add(out, 'E', 0, "not enough memory", 17); return; }

    Job job = { text, length, &out };
    lua_pushcfunction(lua, Load);
    lua_pushlightuserdata(lua, &job);
    if (lua_pcall(lua, 1, 0, 0) != LUA_OK) {
        /*
         *  "line:12: 'end' expected (to close 'function' at line 3) near <eof>"
         */
        const char* message = lua_type(lua, -1) == LUA_TSTRING ? lua_tostring(lua, -1) : "the script cannot be read";
        int line = 0;
        if (std::strncmp(message, "line:", 5) == 0) {
            char* end = nullptr;
            line = static_cast<int>(strtol(message + 5, &end, 10));
            message = *end == ':' ? end + 1 + (end[1] == ' ') : end;
        }
        out.clear();
        Add(out, 'E', line, message, std::strlen(message));
    }
    lua_close(lua);
}

/*
 *  Text is UTF-8. The answer has one line per find: kind, line in the script, number, name or message, with tabs between them.
 *  Returns the size of the answer. If that is more than the size of the buffer, nothing was written: call again with a larger one.
 */
extern "C" __declspec(dllexport) int __cdecl LuaCheck(const char* text, int length, char* answer, int size)
{
    try {
        std::string out;
        Check(text, length < 0 ? 0 : static_cast<size_t>(length), out);
        if (static_cast<int>(out.size()) <= size && answer != nullptr) std::memcpy(answer, out.data(), out.size());
        return static_cast<int>(out.size());
    }
    catch (const std::bad_alloc&) {
        return -1;
    }
}
