"""Collects how gems, passives, masteries and uniques were in past versions of the game from a full git clone of Path of
Building (Community or a fork), as JSON for Legacy.cs.

  py extract.py <Path of Building clone> <output folder>

Path of Building's data files are Lua: they run in the LuaJIT it ships (runtime/lua51.dll), without its program.
"""
import ctypes, json, os, re, subprocess, sys

POB, OUT = sys.argv[1], sys.argv[2]
os.makedirs(OUT, exist_ok=True)


def git(*args):
    return subprocess.run(["git", "-C", POB, *args], capture_output=True, check=True).stdout


class Lua:
    """Runs a chunk with nothing but the pure libraries and gives what it returns as JSON."""

    PRELUDE = r"""
    io, os, package, require, dofile, loadfile, ffi, debug = nil
    local function text(s)
        return '"' .. s:gsub('[%c"\\]', function(c) return string.format('\\u%04x', c:byte()) end) .. '"'
    end
    function json(v)
        local kind = type(v)
        if kind == 'string' then return text(v) end
        if kind == 'number' then return v == v and math.abs(v) < 1e300 and string.format('%.10g', v) or 'null' end
        if kind == 'boolean' then return tostring(v) end
        if kind ~= 'table' then return 'null' end
        local out = {}
        for k, x in pairs(v) do
            if type(x) ~= 'function' then out[#out + 1] = text(tostring(k)) .. ':' .. json(x) end
        end
        return '{' .. table.concat(out, ',') .. '}'
    end
    any = setmetatable({}, { __index = function(_, k) return k end })
    SkillType, ModFlag, KeywordFlag, SkillPart = any, setmetatable({}, { __index = function() return 0 end }),
        setmetatable({}, { __index = function() return 0 end }), any
    bit = bit or { bor = function() return 0 end, band = function() return 0 end }
    function none() return nil end
    """

    def __init__(self):
        dll = ctypes.CDLL(os.path.join(POB, "runtime", "lua51.dll"))
        dll.luaL_newstate.restype = ctypes.c_void_p
        dll.lua_tolstring.restype = ctypes.c_void_p
        for name in ("luaL_openlibs", "luaL_loadbuffer", "lua_pcall", "lua_tolstring", "lua_settop"):
            getattr(dll, name).argtypes = {
                "luaL_openlibs": [ctypes.c_void_p], "luaL_loadbuffer": [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_size_t, ctypes.c_char_p],
                "lua_pcall": [ctypes.c_void_p, ctypes.c_int, ctypes.c_int, ctypes.c_int],
                "lua_tolstring": [ctypes.c_void_p, ctypes.c_int, ctypes.POINTER(ctypes.c_size_t)], "lua_settop": [ctypes.c_void_p, ctypes.c_int]}[name]
        self.dll, self.state = dll, dll.luaL_newstate()
        dll.luaL_openlibs(self.state)
        self.run(self.PRELUDE.encode())

    def run(self, chunk, name=b"=data"):
        failed = self.dll.luaL_loadbuffer(self.state, chunk, len(chunk), name) or self.dll.lua_pcall(self.state, 0, 1, 0)
        size = ctypes.c_size_t()
        at = self.dll.lua_tolstring(self.state, -1, ctypes.byref(size))
        text = ctypes.string_at(at, size.value) if at else b""
        self.dll.lua_settop(self.state, 0)
        if failed:
            raise RuntimeError(text.decode("utf8", "replace"))
        return text

    def value(self, body):
        """What a file that returns something, or fills `skills`, gives."""
        return json.loads(self.run(body).decode("utf8", "replace"))


lua = Lua()


def listed(table):
    """A Lua list read as a table with "1", "2" ... as keys."""
    return [table[str(i)] for i in range(1, len(table) + 1) if str(i) in table] if isinstance(table, dict) else []


def number(version):
    return tuple(int(n) for n in version.split("."))


# ---- Gems: the last tag of each league ----

tags = [t for t in git("tag", "--sort=creatordate").decode().split() if re.fullmatch(r"v[\d.]+", t)]
last = {}
for tag in tags:
    trees = re.findall(r"TreeData/(\d+)_(\d+)/$", git("ls-tree", "-d", "-r", "--name-only", tag).decode().replace("\n", "/\n"), re.M)
    if trees:
        last[max((int(a), int(b)) for a, b in trees)] = tag
# The last one of 3.9, whose tree was not in a folder of its own yet.
last.setdefault((3, 9), "v1.4.155")
gems = {}
FIELDS = ("name", "baseTypeName", "support", "castTime", "baseEffectiveness", "incrementalEffectiveness", "qualityStats", "constantStats", "stats", "levels")
for version, tag in sorted(last.items()):
    files = [f for f in git("ls-tree", "-r", "--name-only", tag).decode().split("\n")
             if re.search(r"(^|/)Data/(3_0/)?Skills/(act|sup)_(str|dex|int)\.lua$", f)]
    found = {}
    for file in files:
        body = git("show", f"{tag}:{file}")
        if b"statInterpolation" not in body:
            continue
        chunk = b"local skills = {}\n(function(...)\n" + body + b"\nend)(skills, none, none, none)\nreturn json(skills)"
        for key, skill in lua.value(chunk).items():
            levels = listed(skill.get("levels"))
            if not levels or not any("statInterpolation" in level or "levelRequirement" in level for level in levels) or not skill.get("name"):
                continue
            quality = skill.get("qualityStats") or {}
            skill["qualityStats"] = [listed(q) for q in listed(quality.get("Default", quality))]
            skill["constantStats"] = [listed(c) for c in listed(skill.get("constantStats"))]
            skill["stats"] = listed(skill.get("stats"))
            skill["levels"] = levels
            found[key] = {f: skill[f] for f in FIELDS if f in skill}
    # Path of Building keeps the numbers of the levels only since 3.9.
    if sum(1 for g in found.values() if len(g["levels"]) >= 20 and g["stats"]) > 300:
        gems["%d.%d" % version] = found
    print("gems", version, tag, len(found), flush=True)
json.dump(gems, open(os.path.join(OUT, "gems.json"), "w", encoding="utf8"))

# ---- The passive trees ----

trees = {}
for folder in sorted(os.listdir(os.path.join(POB, "src", "TreeData"))):
    if not re.fullmatch(r"\d+_\d+", folder):
        continue
    path = os.path.join(POB, "src", "TreeData", folder, "tree.lua")
    body = open(path, "rb").read()
    tree = lua.value(b"local tree = (function()\n" + body + b"\nend)()\nreturn json(tree)")
    nodes, masteries = {}, {}
    for key, node in tree["nodes"].items():
        # The tree of 2.6 has short names.
        name, lines = node.get("name", node.get("dn")), listed(node.get("stats", node.get("sd")))
        kind = "keystone" if node.get("isKeystone", node.get("ks")) else "notable" if node.get("isNotable", node.get("not")) else "small"
        for effect in listed(node.get("masteryEffects")):
            masteries[str(effect["effect"])] = {"mastery": name, "lines": listed(effect["stats"])}
        if node.get("isMastery", node.get("m")) or not name or not lines:
            continue
        ascendancy = node.get("ascendancyName")
        if kind == "small" and not ascendancy:
            continue
        nodes[str(node.get("skill", node.get("id", key)))] = {"name": name, "kind": kind, "ascendancy": ascendancy, "lines": lines}
    trees[folder.replace("_", ".")] = {"nodes": nodes, "masteries": masteries}
    print("tree", folder, len(nodes), len(masteries), flush=True)
json.dump(trees, open(os.path.join(OUT, "trees.json"), "w", encoding="utf8"))

# ---- Uniques: Path of Building's own list of how each was ----

SKIP = re.compile(r"(League|Source|Limited to|Radius|Upgrade|Has Alt Variant.*|Selected .*Variant.*|Version|Talisman Tier|Rarity|Item Level|Item Class|Sockets|"
                  r"Requires.*|LevelReq|Quality|Prefix|Suffix|Crafted|Evasion|Energy Shield|Armour|Ward|Evasion Rating|Implicits|Variant|Unreleased)( |:|$)")
ITEM = re.compile(r"(Shaper|Elder|Crusader|Hunter|Redeemer|Warlord|Searing Exarch|Eater of Worlds) Item$|(Corrupted|Mirrored|Synthesised Item|Fractured Item|Foil Unique|Split)$")
uniques = []
folder = os.path.join(POB, "src", "Data", "Uniques")
for file in sorted(os.listdir(folder)):
    if not file.endswith(".lua"):
        continue
    for _, raw in sorted(lua.value(b"return json((function(...)\n" + open(os.path.join(folder, file), "rb").read() + b"\nend)())").items(), key=lambda p: int(p[0])):
        lines = [l.strip() for l in raw.strip().split("\n") if l.strip()]
        names = [l[len("Variant: "):] for l in lines if l.startswith("Variant: ")]
        if not any("Pre " in n for n in names):
            continue
        for at, variant in enumerate(names, 1):
            if "Pre " not in variant:
                continue
            kept, implicits, count = [], [], None
            for line in lines[1:]:
                marks = re.match(r"(?:\{[^}]*\})*", line)[0]
                of = re.search(r"\{variant:([\d,]+)\}", marks)
                words = line[len(marks):]
                if of and str(at) not in of[1].split(","):
                    if count:
                        count -= 1
                    continue
                if words.startswith("Implicits: "):
                    count = int(words[len("Implicits: "):])
                    continue
                if count is None:
                    if not SKIP.match(words) and not ITEM.match(words):
                        kept.append(words)
                    continue
                if count > 0:
                    implicits.append(words)
                    count -= 1
                elif not SKIP.match(words) and not ITEM.match(words):
                    kept.append(words)
            # The first line left is the base.
            uniques.append({"name": lines[0], "variant": variant, "base": kept[0] if kept else "", "implicits": implicits, "lines": kept[1:],
                            "level": next((int(m[1]) for l in lines if (m := re.match(r"(?:Requires Level|LevelReq:) (\d+)", l))), None)})
json.dump(uniques, open(os.path.join(OUT, "uniques.json"), "w", encoding="utf8"), ensure_ascii=False)
print("uniques", len(uniques))
