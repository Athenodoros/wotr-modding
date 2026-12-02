"""Content compiler: concise authoring JSON (content/**/*.json) -> the game's native blueprints.

Output (the same formats Owlcat's built-in mod loader reads from a mod folder):
  Blueprints/*.jbp            one file per blueprint (the format of the game's own blueprints.zip)
  Localization/<locale>.json  every string, written for every locale so other languages never show blanks
  ids.json                    our id -> {guid, type, extra runtime fields}, plus "$meta" for the C# bootstrap
  Loading/                    optional loading-screen tips and pictures

Every object is filled out from a real sample of its type harvested from the game's own blueprints
(data/jbp-schema.json, made by harvest_schema.py), so no field the game's deserializer expects is
missing, and an unknown field is a compile error that lists the valid ones.

Authoring basics (references/content-format.md has the full reference):
- An element (condition, action, evaluator, component) is {"$": "ClassName", field: value, ...}.
- References: "@our.id" (a blueprint we define), "bp:GameName" (a game blueprint by unique name,
  "bp:Name#BlueprintType" when ambiguous), or a raw 32-hex GUID.
- A plain string where the game expects a LocalizedString becomes a localized string.
- A list where the game expects a ConditionsChecker / ActionList is wrapped automatically.

GUIDs are md5(guid_salt + "/" + id) with guid_salt from mod.json: stable across builds (saves depend on
that) and unique to this mod. Never change guid_salt, and never remove or rename an id once released.
"""
import copy, hashlib, json, os, re, shutil, sys, uuid, zipfile

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import wotr_env  # noqa: E402

ROOT = None        # project root (folder with mod.json); set in main()
DATA = None        # <root>/data: harvested game data (never committed or shipped)
GUID_NS = None     # "<guid_salt>/"
PREFIX = None      # short lowercase mod prefix: string keys, file names, console commands
NAME = None        # the mod's UniqueName
ROOT_ETUDE = None  # "<prefix>.root": started by the C# bootstrap in every save; starts all autostart etudes


def configure(cfg):
    global ROOT, DATA, GUID_NS, PREFIX, NAME, ROOT_ETUDE
    ROOT, PREFIX, NAME = cfg["root"], cfg["prefix"], cfg["name"]
    DATA = os.path.join(ROOT, "data")
    GUID_NS = cfg["guid_salt"] + "/"
    ROOT_ETUDE = PREFIX + ".root"
VEC3 = re.compile(r"^-?\d+\|-?\d+\|-?\d+$")
HEX32 = re.compile(r"^[0-9a-f]{32}$")
ENUM_LIKE = re.compile(r"^[A-Za-z_][A-Za-z0-9_]*(, [A-Za-z_][A-Za-z0-9_]*)*$")


class CompileError(Exception):
    pass


def guid_for(our_id):
    return hashlib.md5((GUID_NS + our_id).encode()).hexdigest()


class GameData:
    """Lazy access to the harvested schema, type ids and the game's blueprint index."""

    def __init__(self, data_dir=None):
        self.data_dir = data_dir = data_dir or DATA
        with open(os.path.join(data_dir, "jbp-schema.json"), encoding="utf-8") as f:
            self.schema = json.load(f)  # typeId -> {name, sample}
        with open(os.path.join(data_dir, "typeids.json"), encoding="utf-8") as f:
            self.typeids = json.load(f)  # typeId -> {name, base, ns}
        self.by_name = {}
        for tid, v in self.typeids.items():
            self.by_name.setdefault(v["name"], []).append(tid)
        for tid, v in self.schema.items():
            if tid not in self.typeids:
                self.by_name.setdefault(v["name"], []).append(tid)
        self._index = None
        self._zip = None
        self._paths = None

    @property
    def index(self):
        """Game blueprint name -> [(guid, type)]."""
        if self._index is None:
            self._index = {}
            with open(os.path.join(self.data_dir, "blueprints-index.tsv"), encoding="utf-8") as f:
                next(f)
                for line in f:
                    g, t, n = line.rstrip("\n").split("\t")[:3]
                    self._index.setdefault(n, []).append((g, t))
        return self._index

    def type_id(self, name, context=None):
        cands = self.by_name.get(name, [])
        if not cands:
            raise CompileError(f"unknown type '{name}'")
        if len(cands) > 1:
            want = {"conditions": "Condition", "actions": "GameAction"}.get(context)
            pick = [t for t in cands if self.typeids.get(t, {}).get("base") == want] if want else \
                   [t for t in cands if self.typeids.get(t, {}).get("base") not in ("Condition", "GameAction")]
            if len(pick) == 1:
                return pick[0]
        if len(cands) > 1:
            raise CompileError(f"type name '{name}' is ambiguous {cands}; use \"$typeId\"")
        return cands[0]

    def sample(self, tid):
        s = self.schema.get(tid)
        if s is None:
            raise CompileError(f"no sample for type {tid} ({self.typeids.get(tid, {}).get('name')}); "
                               "the game never uses it in a blueprint")
        return s["sample"]

    def game_guid(self, name, want_type=None):
        hits = self.index.get(name, [])
        if want_type:
            hits = [h for h in hits if h[1] == want_type] or hits
        if len(hits) != 1:
            kinds = ", ".join(sorted(set(h[1] for h in hits)))
            raise CompileError(f"game blueprint 'bp:{name}' matches {len(hits)} blueprints ({kinds}); "
                               f"use bp:{name}#Type or the GUID")
        return hits[0][0]

    def game_blueprint(self, guid):
        """The Data object of a game blueprint, from blueprints.zip."""
        if self._zip is None:
            self._zip = zipfile.ZipFile(os.path.join(self.data_dir, "blueprints.zip"))
            self._paths = {}
            for n in self._zip.namelist():
                if n.endswith(".jbp"):
                    self._paths.setdefault(os.path.basename(n)[:-4], []).append(n)
        for name, hits in self.index.items():
            if any(g == guid for g, _ in hits):
                for path in self._paths.get(name, []):
                    d = json.loads(self._zip.read(path).decode("utf-8-sig"))
                    if d.get("AssetId") == guid:
                        return d["Data"]
        raise CompileError(f"game blueprint {guid} not found in blueprints.zip")


def is_locstring(sample):
    return isinstance(sample, dict) and "m_Key" in sample and "$type" not in sample


def is_checker(sample):
    return isinstance(sample, dict) and "Conditions" in sample and "Operation" in sample and "$type" not in sample


def is_actionlist(sample):
    return isinstance(sample, dict) and set(sample.keys()) == {"Actions"}


def blank_obj(sample):
    """Blank copy of a typed object's own fields (keeps the object, blanks its children)."""
    return {k: blank(v) for k, v in sample.items() if k != "$type"}


def blank(sample):
    """An 'empty' copy of a sample value: same shape, neutral values, enum names kept."""
    if isinstance(sample, dict):
        if "$type" in sample:
            return None  # nested typed element: unset unless the author gives one
        if is_locstring(sample):
            return {"m_Key": "", "m_OwnerString": "", "m_OwnerPropertyPath": "", "m_JsonPath": "", "Shared": None}
        if "_entity_id" in sample:
            return {"EntityNameInEditor": "", "_entity_id": "", "SceneAssetGuid": ""}
        return {k: blank(v) for k, v in sample.items()}
    if isinstance(sample, list):
        return []
    if isinstance(sample, bool):
        return False
    if isinstance(sample, (int, float)):
        return 0
    if isinstance(sample, str):
        if sample.startswith("!bp_"):
            return None
        if re.match(r"^-?[\d.]+(\|-?[\d.]+)+$", sample):
            return "|".join("0" for _ in sample.split("|"))
        return sample if ENUM_LIKE.match(sample) else ""
    return sample


class Compiler:
    def __init__(self, game):
        self.game = game
        self.out = {}         # guid -> {"AssetId", "Data", "Meta"}, plus our id
        self.ids = {}         # our id -> guid
        self.types = {}       # our id -> blueprint type name
        self.strings = {}     # key -> text
        self.refs = []        # (our id, where) to validate
        self.problems = []
        self.warnings = []
        self.companion_ids = []
        self.autostart = []   # etude ids started (as children of ROOT_ETUDE) by the C# bootstrap
        self.extra = {}       # id → extra ids.json fields for the C# bootstrap (e.g. "portrait": custom portrait id)
        self.locators = {}    # name → {name, entity, scene}: scene objects (from "locators" in any file), used as "loc:<name>"

    # ---- references and text ----
    def ref(self, value, where):
        if value is None:
            return None
        if isinstance(value, str):
            if value.startswith("@"):
                self.refs.append((value[1:], where))
                return "!bp_" + guid_for(value[1:])
            if value.startswith("bp:"):  # bp:Name, or bp:Name#BlueprintType when the name is ambiguous
                name, _, want = value[3:].partition("#")
                return "!bp_" + self.game.game_guid(name, want or None)
            if HEX32.match(value):
                return "!bp_" + value
            if value.startswith("!bp_"):
                return value
        raise CompileError(f"{where}: '{value}' is not a blueprint reference (@id, bp:Name or a GUID)")

    def text(self, value, key, owner):
        self.strings[key] = value
        return {"m_Key": key, "m_OwnerString": owner, "m_OwnerPropertyPath": "", "m_JsonPath": "", "Shared": None}

    # ---- values ----
    def value(self, v, sample, where, owner, field):
        """Convert an authored value to game JSON, guided by the sample value for that field."""
        if isinstance(v, dict) and "$" in v:
            ctx = "conditions" if field == "Conditions" else "actions" if field == "Actions" else None
            return self.element(v, where, owner, ctx)
        if is_locstring(sample) or (sample is None and field in ("Text", "Description", "DisplayName", "LocalizedName")):
            if isinstance(v, str):
                return self.text(v, f"{PREFIX}.{where}", owner)
        if is_checker(sample) and isinstance(v, list):
            return {"Operation": "And", "Conditions": [self.element(c, f"{where}[{i}]", owner, "conditions") for i, c in enumerate(v)]}
        if is_checker(sample) and isinstance(v, dict) and ("any" in v or "all" in v):
            op, items = ("Or", v["any"]) if "any" in v else ("And", v["all"])
            return {"Operation": op, "Conditions": [self.element(c, f"{where}[{i}]", owner, "conditions") for i, c in enumerate(items)]}
        if is_actionlist(sample) and isinstance(v, list):
            return {"Actions": [self.element(a, f"{where}[{i}]", owner, "actions") for i, a in enumerate(v)]}
        if isinstance(sample, str) and VEC3.match(sample):
            # Vector3 in .jbp is "x|y|z" in integer CENTIMETRES (Vector3Converter: int.Parse / 100).
            # Author it as [x, y, z] in metres; a hand-written "1.5|0|2" would fail to load the blueprint.
            if isinstance(v, list) and len(v) == 3 and all(isinstance(n, (int, float)) for n in v):
                return "|".join(str(int(round(n * 100))) for n in v)
            if not (isinstance(v, str) and VEC3.match(v)):
                raise CompileError(f"{where}: vector must be [x, y, z] in metres, got {v!r}")
            return v
        if isinstance(v, str) and v.startswith("loc:"):
            loc = self.locators.get(v[4:])
            if loc is None:
                raise CompileError(f"{where}: unknown locator '{v}' (known: {', '.join(sorted(self.locators))})")
            return {"EntityNameInEditor": loc["name"], "_entity_id": loc["entity"], "SceneAssetGuid": loc["scene"]}
        if isinstance(v, str) and (v.startswith("@") or v.startswith("bp:")):
            return self.ref(v, where)
        if isinstance(v, str) and HEX32.match(v) and (sample is None or (isinstance(sample, str) and sample.startswith("!bp_"))):
            return self.ref(v, where)
        if isinstance(v, list):
            item = sample[0] if isinstance(sample, list) and sample else None
            return [self.value(x, item, f"{where}[{i}]", owner, field) for i, x in enumerate(v)]
        if isinstance(v, dict) and isinstance(sample, dict) and "$type" not in sample:
            base = blank(sample)
            for k, x in v.items():
                base[k] = self.value(x, sample.get(k), f"{where}.{k}", owner, k)
            return base
        return v

    def fill(self, obj, sample, fields, where, owner):
        for k, v in fields.items():
            if k.startswith("$") or k in ("id", "template", "kind", "Name", "Portrait", "autostart", "hub_fight"):
                continue
            if sample is not None and k not in sample and k not in obj:
                raise CompileError(f"{where}: unknown field '{k}' (known: {', '.join(sorted(x for x in sample if not x.startswith('$')))})")
            obj[k] = self.value(v, (sample or {}).get(k), f"{where}.{k}", owner, k)
        return obj

    def element(self, d, where, owner, context=None):
        # A nested {"any": [...]} / {"all": [...]} inside a condition list becomes an OrAndLogic condition.
        if context == "conditions" and isinstance(d, dict) and "$" not in d and ("any" in d or "all" in d):
            d = {"$": "OrAndLogic", "ConditionsChecker": d}
        if not isinstance(d, dict) or "$" not in d:
            raise CompileError(f"{where}: expected an element like {{\"$\": \"ClassName\", ...}}, got {d!r}")
        tid = d.get("$typeId") or self.game.type_id(d["$"], context)
        sample = self.game.sample(tid)
        name = self.game.schema[tid]["name"]
        obj = blank_obj(sample)
        obj = {"$type": f"{tid}, {name}", **obj}
        if "name" in sample:
            obj["name"] = f"${name}${uuid.uuid5(uuid.NAMESPACE_URL, GUID_NS + where)}"
        return self.fill(obj, sample, d, f"{where}", owner)

    # ---- blueprints ----
    def blueprint(self, d, where=None):
        bid = d["id"]
        if bid in self.ids:
            raise CompileError(f"duplicate id '{bid}'")
        guid = guid_for(bid)
        where = where or bid
        if "template" in d:
            data = copy.deepcopy(self.game.game_blueprint(self.ref(d["template"], f"{bid}.template")[4:]))
            tname = data["$type"].split(", ", 1)[1]
            if d.get("$") and d["$"] != tname:
                raise CompileError(f"{bid}: template is a {tname}, not a {d['$']}")
            tid = data["$type"].split(", ", 1)[0]
            sample = self.game.sample(tid)
            for k in ("m_Overrides",):
                data[k] = []
            data["PrototypeLink"] = None
        else:
            tid = self.game.type_id(d["$"])
            sample = self.game.sample(tid)
            data = {"$type": f"{tid}, {self.game.schema[tid]['name']}", **blank_obj(sample)}
            data["Components"] = []
        data["Comment"] = f"{NAME} {bid}"
        if "Name" in d:  # units: LocalizedName is a Unity asset, so the C# bootstrap sets it from this key
            self.text(d["Name"], f"{PREFIX}.{bid}.name", guid)
            data["LocalizedName"] = None
        if "Portrait" in d:  # custom portrait folder id, installed by the C# bootstrap
            pid = f"{bid}.portrait"
            pg = self.blueprint({"$": "BlueprintPortrait", "id": pid, "Data": {"m_CustomPortraitId": f"{PREFIX}_" + d["Portrait"], "PortraitCategory": "Wrath"}})
            # PortraitData.m_CustomPortraitId is private and the blueprint serializer ignores it, and PortraitData's
            # customId constructor can't run while mods load (CustomPortraitsManager isn't ready). So the C# bootstrap
            # sets Data = new PortraitData(id) after load, from ids.json "portrait". The sample's image links point
            # at a DLC6 portrait, so clear them.
            pdata = self.out[pg]["Data"]["Data"]
            self.extra.setdefault(pid, {})["portrait"] = f"{PREFIX}_" + d["Portrait"]
            for k in ("m_PortraitImage", "m_HalfLengthImage", "m_FullLengthImage", "m_PetEyeImage", "InterchapterPortraitLink"):
                pdata[k] = None
            data["m_Portrait"] = "!bp_" + guid_for(pid)
        if "Components" in d:
            data["Components"] = [self.element(c, f"{where}.Components[{i}]", guid) for i, c in enumerate(d["Components"])]
        rest = {k: v for k, v in d.items() if k != "Components"}
        self.fill(data, sample, rest, where, guid)
        self.ids[bid] = guid
        self.types[bid] = data["$type"].split(", ", 1)[1]
        if d.get("hub_fight"):   # a unit that fights in a peaceful hub (HubFight.cs lifts the peace while it lives)
            self.extra.setdefault(bid, {})["hub_fight"] = True
        if d.get("autostart"):
            self.autostart.append(bid)
            data["m_Parent"] = "!bp_" + guid_for(ROOT_ETUDE)
        self.out[guid] = {"id": bid, "AssetId": guid, "Data": data, "Meta": {"ShadowDeleted": False}}
        return guid

    # ---- sugar ----
    def compile_doc(self, doc, source):
        for b in doc.get("blueprints", []):
            self.blueprint(b)
        for f in doc.get("flags", []):
            self.blueprint({"$": "BlueprintUnlockableFlag", "id": f if isinstance(f, str) else f["id"]})
        for dlg in doc.get("dialogs", []):
            self.dialog(dlg)
        for q in doc.get("quests", []):
            self.quest(q)
        for cs in doc.get("camp_scenes", []):
            self.camp_scene(cs)
        for cmp in doc.get("companions", []):
            self.companion(cmp)
        if "loading_screens" in doc:
            self.loading_screens(doc["loading_screens"], source)

    LOADING_GATES = {"min_chapter", "flag", "not_flag"}

    def loading_screens(self, d, source):
        """Loading-screen tips and pictures (runtime: LoadingScreens.cs). Written to
        Loading/loading.json; picture files are copied next to it. Each entry may gate on `min_chapter`,
        `flag` (unlocked) and `not_flag` (our flag ids)."""
        ls = self.loading = getattr(self, "loading", {"hints": [], "pictures": [], "settings": {}})
        ls["settings"].update(d.get("settings", {}))
        for kind in ("hints", "pictures"):
            for e in d.get(kind, []):
                bad = set(e) - self.LOADING_GATES - {"text", "image", "caption"}
                if bad:
                    raise CompileError(f"loading_screens {kind}: unknown keys {sorted(bad)}")
                for g in ("flag", "not_flag"):
                    if g in e:
                        self.ref("@" + e[g], f"loading {kind} gate")   # must be one of our ids
                out = {k: e[k] for k in e if k in self.LOADING_GATES}
                for k in ("text", "caption"):
                    if k in e:
                        self.text(e[k], "_scratch", "loading")
                        out[k] = self.strings.pop("_scratch")
                if kind == "pictures":
                    src_img = os.path.join(ROOT, e["image"])
                    out["image"] = os.path.basename(e["image"])
                    out["_src"] = os.path.normpath(src_img)
                elif "text" not in e:
                    raise CompileError("loading hint without text")
                ls[kind].append(out)

    COMPANION_KEYS = {"id", "Name", "Portrait", "body", "Gender", "race", "voice", "stats", "start_level",
                      "levels", "mythic", "equipment", "inventory", "Alignment", "dialog", "homes",
                      "deity", "background", "race_stat", "doll", "build_version", "hub_fight"}
    EQUIP_SLOTS = ("m_PrimaryHand", "m_SecondaryHand", "m_PrimaryHandAlternative1", "m_SecondaryHandAlternative1",
                   "m_Armor", "m_Shirt", "m_Belt", "m_Head", "m_Glasses", "m_Feet", "m_Gloves", "m_Neck",
                   "m_Ring1", "m_Ring2", "m_Wrist", "m_Shoulders")

    def companion(self, c):
        """Companion sugar, built the way Owlcat builds story companions (see references/companions.md).

        Structure template: Woljif_Companion, with every story-specific part replaced. The body (3D
        model) is copied from another unit (`body`). `levels` is an AddClassLevels for the full
        level-20 recommended build; `start_level` caps what the unit starts with (ClassLevelLimit);
        recruiting then raises XP to the party's and the player levels them up.
        """
        unknown = set(c) - self.COMPANION_KEYS
        if unknown:
            raise CompileError(f"companion {c.get('id')}: unknown keys {sorted(unknown)}")
        cid = c["id"]
        g = self.game
        body = g.game_blueprint(self.ref(c["body"], f"{cid}.body")[4:])
        self.companion_ids.append(cid)
        stats_in = c.get("stats", {})
        high = {k: v for k, v in stats_in.items() if v > 18}
        if high:
            raise CompileError(f"companion {cid}: base stats above 18 {high}; stats are before racial bonuses "
                               "(Owlcat's companions never exceed 18)")
        cost = {7: -4, 8: -2, 9: -1, 10: 0, 11: 1, 12: 2, 13: 3, 14: 5, 15: 7, 16: 10, 17: 13, 18: 17}
        if len(stats_in) == 6:
            points = sum(cost.get(v, 0) for v in stats_in.values())
            if not 20 <= points <= 32:
                self.warnings.append(f"companion {cid}: stats cost {points} point-buy points; Owlcat's companions use 20-32")
        if "Portrait" not in c:
            self.warnings.append(f"companion {cid}: no Portrait; it gets the game's empty portrait")
        for h in c.get("homes", []):
            if not (isinstance(h.get("area"), str) and h["area"].startswith("bp:") and str(h.get("loc", "")).startswith("loc:")):
                raise CompileError(f"companion {cid}: each home needs \"area\": \"bp:<Area>#BlueprintArea\" and \"loc\": \"loc:<name>\"")

        def expand(sels):
            """Selection sugar: {"param": "bp:WeaponFocus", "weapon": "Longsword"} (or "school": "Evocation") is a
            parametrized pick. List the feat itself in the parent selection too; each param entry is used once."""
            out = []
            for e in sels:
                if "param" in e:
                    x = {"IsParametrizedFeature": True, "m_ParametrizedFeature": e["param"], "m_Selection": None, "m_Features": []}
                    if "weapon" in e: x["ParamWeaponCategory"] = e["weapon"]
                    if "school" in e: x["ParamSpellSchool"] = e["school"]
                    out.append(x)
                else:
                    out.append(e)
            return out

        def levels(spec, default_class=None, n=20):
            spec = dict(spec)
            n = spec.pop("Levels", n)
            if "Selections" in spec:
                spec["Selections"] = expand(spec["Selections"])
            d = {"$": "AddClassLevels", "Levels": n, **spec}
            if default_class and "m_CharacterClass" not in d:
                d["m_CharacterClass"] = default_class
            src = d.pop("spells_from", None)
            if src:
                # Copy the spell picks (known + prepared) of a game build, e.g. bp:PrebuildArcanistFeatureList,
                # from its AddClassLevels for the same class. Raw "!bp_" refs pass through unchanged.
                cls = self.ref(d["m_CharacterClass"], f"{cid}.levels")[4:]
                pb = g.game_blueprint(self.ref(src, f"{cid}.spells_from")[4:])
                acl = [x for x in pb.get("Components", []) if x["$type"].endswith("AddClassLevels")
                       and x["m_CharacterClass"] == "!bp_" + cls]
                if not acl:
                    raise CompileError(f"companion {cid}: {src} has no AddClassLevels for {d['m_CharacterClass']}")
                d.setdefault("m_SelectSpells", acl[0]["m_SelectSpells"])
                d.setdefault("m_MemorizeSpells", acl[0]["m_MemorizeSpells"])
            return d

        specs = c["levels"] if isinstance(c["levels"], list) else [c["levels"]]
        if isinstance(c["levels"], list) and sum(x.get("Levels", 0) for x in specs) != 20:
            raise CompileError(f"companion {cid}: multiclass levels must give each class 'Levels', summing to 20")
        first = dict(specs[0])
        # Owlcat companions pick deity and background at level 1 through these selections (see Seelah_FeatureList).
        extra = []
        if c.get("deity"):
            extra.append({"m_Selection": "bp:DeitySelection", "m_Features": [c["deity"]]})
        if c.get("background"):
            cat, bg = c["background"]
            extra += [{"m_Selection": "bp:BackgroundsBaseSelection", "m_Features": [cat]},
                      {"m_Selection": cat, "m_Features": [bg]}]
        first["Selections"] = extra + list(first.get("Selections", []))
        if c.get("race_stat"):
            first["RaceStat"] = c["race_stat"]
        specs = [first] + list(specs[1:])
        comps = [levels(x) for x in specs]
        comps.append(levels(c.get("mythic", {}), "bp:MythicCompanionClass", 10))
        self.blueprint({"$": "BlueprintFeature", "id": f"{cid}.levels",
                        "template": "bp:WoljifPregenTestFeatureList", "Components": comps})

        stats = c.get("stats", {})
        unit = {
            "$": "BlueprintUnit", "id": f"{cid}.unit", "template": "bp:Woljif_Companion",
            "Name": c["Name"],
            "Gender": c["Gender"],
            "m_Race": c["race"],
            "Prefab": body["Prefab"],
            "Components": [
                {"$": "ClassLevelLimit", "LevelLimit": c.get("start_level", 1)},
                {"$": "MythicLevelLimit", "LevelLimit": 0},
                {"$": "UnitIsStoryCompanion"},
                {"$": "AllowDyingCondition"},
            ] + ([{"$": "DialogOnClick", "m_Dialog": c["dialog"], "TriggerOnParty": True}] if c.get("dialog") else []),
            "m_AddFacts": [f"@{cid}.levels", "bp:AttachAeonEyeCompanionBuffIfPlayerIsAeonAfterQ5"],
            "m_StartingInventory": c.get("inventory", []),
            "m_DisplayName": "", "m_Description": "", "m_DescriptionShort": "",
            "Alignment": c.get("Alignment", "TrueNeutral"),
        }
        if "Portrait" not in c:
            unit["m_Portrait"] = "bp:Empty_Portrait"   # never the template companion's own face
        if c.get("hub_fight"):
            unit["hub_fight"] = True
        for k in ("Strength", "Dexterity", "Constitution", "Intelligence", "Wisdom", "Charisma"):
            if k in stats:
                unit[k] = stats[k]
        if "Portrait" in c:
            unit["Portrait"] = c["Portrait"]
        guid = self.blueprint(unit)
        data = self.out[guid]["Data"]
        # Build version: CompanionCare.cs respecs a saved companion whose "<id>.build" flag is older than this.
        self.blueprint({"$": "BlueprintUnlockableFlag", "id": f"{cid}.build"})
        homes_x = []
        for h in c.get("homes", []):
            loc = self.locators.get(h["loc"][4:], {})
            homes_x.append({"area": h["area"].split(":", 1)[1].split("#")[0], "entity": loc.get("entity"), "offset": h.get("offset", [0, 0, 0])})
        self.extra[f"{cid}.unit"] = {**self.extra.get(f"{cid}.unit", {}), "build_version": c.get("build_version", 1), "homes": homes_x,
                                     **({"doll": c["doll"]} if "doll" in c else {})}
        # Homes: where the companion stands in a hub while not in the active party, copied from the base
        # *WarcampDefaultPosition etudes (unhide, then translocate). Only once recruited.
        for i, h in enumerate(c.get("homes", [])):
            who = {"$": "CompanionInParty", "m_Companion": f"@{cid}.unit", "IncludeRemote": True,
                   "IncludeExCompanions": False, "IncludeDettached": False}
            self.blueprint({
                "$": "BlueprintEtude", "id": f"{cid}.home.{i}", "autostart": True,
                "m_LinkedAreaPart": h["area"],
                "Components": [{"$": "EtudePlayTrigger",
                    "Conditions": [{"$": "FlagUnlocked", "m_ConditionFlag": f"@{cid}.recruited"}],
                    "Actions": [
                        {"$": "HideUnit", "Target": who, "Unhide": True},
                        {"$": "TranslocateUnit", "Unit": who,
                         "translocatePositionEvaluator": {"$": "LocatorPosition", "Locator": h["loc"], "Offset": h.get("offset", [0, 0, 0])}},
                    ]}],
            })
        # Visual: keep the template's, but with our voice. Body slots: cleared, then ours.
        data["Visual"]["m_Barks"] = self.ref(c["voice"], f"{cid}.voice") if c.get("voice") else None
        for slot in self.EQUIP_SLOTS:
            data["Body"][slot] = None
        data["Body"]["m_QuickSlots"] = [None] * 5
        for slot, item in c.get("equipment", {}).items():
            if slot == "quick":
                data["Body"]["m_QuickSlots"] = [self.ref(x, f"{cid}.equipment.quick") if x else None for x in item] + [None] * (5 - len(item))
            elif slot in self.EQUIP_SLOTS:
                data["Body"][slot] = self.ref(item, f"{cid}.equipment.{slot}")
            else:
                raise CompileError(f"companion {cid}: unknown equipment slot '{slot}' (known: {', '.join(self.EQUIP_SLOTS)}, quick)")
        return guid

    def dialog(self, d):
        """Dialog sugar: {id, speaker, start, cues: {cid: {...}}, answers: {aid: {...}}}."""
        did = d["id"]
        speaker = d.get("speaker")

        def cue_id(c):
            return f"{did}.cue.{c}"

        def ans_id(a):
            return f"{did}.answer.{a}"

        def check_cue(c, where):
            if re.fullmatch(r"[0-9a-f]{32}", c):     # a game cue (an interjection's continue)
                return c
            if c in checks:
                return "@" + f"{did}.{c}"
            if c not in d["cues"]:
                raise CompileError(f"{did}: {where} → unknown cue '{c}'")
            return "@" + cue_id(c)

        def expand(opts):
            # A conditional cue is optional: if it's the last option, fall through to its own continue.
            # (The game picks the first option whose conditions pass; with none, a start aborts the whole
            # dialog, losing a camp scene, and a continue/next silently ends it.)
            opts = [opts] if isinstance(opts, str) else list(opts or [])
            seen = set()
            while opts and opts[-1] not in seen and d["cues"].get(opts[-1], {}).get("if") and d["cues"][opts[-1]].get("continue"):
                seen.add(opts[-1])
                nxt = d["cues"][opts[-1]]["continue"]
                opts += [nxt] if isinstance(nxt, str) else [n for n in nxt if n not in opts]
            return opts

        def fallback(opts, where):
            if opts and d["cues"].get(opts[-1], {}).get("if"):
                raise CompileError(f"{did}: {where} → last option '{opts[-1]}' has conditions and nothing to fall through to")
            return opts

        d = dict(d, cues={k: dict(v) for k, v in d["cues"].items()}, answers={k: dict(v) for k, v in d.get("answers", {}).items()})
        # Skill checks: an answer with "check": {skill, dc, success, fail[, hidden, if]} becomes a real
        # BlueprintCheck node (the party's best roll; the answer shows "[Skill DC]"). skill is the game's
        # StatType name: CheckDiplomacy (Persuasion), CheckIntimidate, CheckBluff, SkillPerception,
        # SkillKnowledgeWorld, SkillKnowledgeArcana, SkillLoreReligion, SkillLoreNature, SkillThievery
        # (Trickery), SkillAthletics, SkillMobility, SkillStealth, SkillUseMagicDevice.
        # Interjections: a cue with "before": "<game cue guid>" plays just before that base-game cue
        # (Interjections.cs swaps it in at DialogController.PlayCue), then continues into it. Give it an "if"
        # (usually the companion in the active party); it plays once.
        for cid, c in d["cues"].items():
            g = c.get("before")
            if not g:
                continue
            if not re.fullmatch(r"[0-9a-f]{32}", g):
                raise CompileError(f"{did}: cue {cid} 'before' must be a game cue GUID")
            gtype = self.game.game_blueprint(g).get("$type", "")
            if not gtype.endswith(", BlueprintCue"):
                raise CompileError(f"{did}: cue {cid} 'before' {g} is a {gtype.split(', ')[-1]}, not a BlueprintCue")
            c.setdefault("continue", [g])
            c.setdefault("once", True)
            self.extra.setdefault(cue_id(cid), {})["before"] = g
        checks = {}
        for aid, a in d["answers"].items():
            ch = a.get("check")
            if ch and ("success" in ch or "fail" in ch):
                for k in ("skill", "dc", "success", "fail"):
                    if k not in ch:
                        raise CompileError(f"{did}: answer {aid} check needs '{k}'")
                if a.get("next"):
                    raise CompileError(f"{did}: answer {aid} has both a check and 'next'")
                checks[f"check.{aid}"] = ch
                a["next"] = f"check.{aid}"
        d["start"] = fallback(expand(d["start"]), "start")
        for cid, c in d["cues"].items():
            if c.get("continue"):
                c["continue"] = fallback(expand(c["continue"]), f"cue {cid} continue")
        for aid, a in d["answers"].items():
            if a.get("next"):
                a["next"] = fallback(expand(a["next"]), f"answer {aid} next")
        dialog_guid = guid_for(did)
        for cid, c in d["cues"].items():
            lists = []
            if c.get("answers"):
                for a in c["answers"]:
                    if a not in d.get("answers", {}):
                        raise CompileError(f"{did}: cue {cid} lists unknown answer '{a}'")
                lists.append("@" + f"{did}.answers.{cid}")
                self.blueprint({"$": "BlueprintAnswersList", "id": f"{did}.answers.{cid}",
                                "Answers": ["@" + ans_id(a) for a in c["answers"]],
                                "ParentAsset": "@" + cue_id(cid)})
            spk = c.get("speaker", speaker)
            nxt = c.get("continue")
            self.blueprint({
                "$": "BlueprintCue", "id": cue_id(cid),
                "Text": c["text"],
                # "as": "@unit" shows that unit's name + portrait without needing it on the map (m_SpeakerPortrait),
                # e.g. for characters "present" only in a camp scene.
                "Speaker": ({"NoSpeaker": True, "m_Blueprint": None, "m_SpeakerPortrait": c["as"], "MoveCamera": False} if c.get("as") else
                            {"NoSpeaker": spk in (None, "none"), "m_Blueprint": None if spk in (None, "none") else spk, "MoveCamera": True}),
                "Answers": lists,
                "Continue": {"Cues": [check_cue(n, f'cue {cid} continue') for n in ([nxt] if isinstance(nxt, str) else (nxt or []))], "Strategy": "First"},
                "Conditions": c.get("if", []),
                "OnShow": c.get("on_show", []),
                "OnStop": c.get("on_stop", []),
                "ShowOnce": c.get("once", False),
                "ParentAsset": "@" + did,
            })
        for cname, ch in checks.items():
            for k in ("success", "fail"):
                if not isinstance(ch[k], str) or ch[k] not in d["cues"] or d["cues"][ch[k]].get("if"):
                    raise CompileError(f"{did}: {cname} {k} must name one cue without conditions")
                ch[k] = [ch[k]]
            self.blueprint({
                "$": "BlueprintCheck", "id": f"{did}.{cname}",
                "Type": ch["skill"], "DC": ch["dc"], "Hidden": ch.get("hidden", False),
                "Conditions": ch.get("if", []),
                # A check has one success and one fail cue; the first of a list is used.
                "m_Success": check_cue(ch["success"][0], f"{cname} success"),
                "m_Fail": check_cue(ch["fail"][0], f"{cname} fail"),
                "ParentAsset": "@" + did,
            })
        for aid, a in d.get("answers", {}).items():
            nxt = a.get("next")
            self.blueprint({
                "$": "BlueprintAnswer", "id": ans_id(aid),
                "Text": a["text"],
                "NextCue": {"Cues": [check_cue(n, f'answer {aid}') for n in ([nxt] if isinstance(nxt, str) else (nxt or []))], "Strategy": "First"},
                "ShowConditions": a.get("if", []),
                "SelectConditions": a.get("select_if", []),
                "OnSelect": a.get("do", []),
                "ShowOnce": a.get("once", False),
                # ShowCheck is a hidden gate in this game (a party roll, cached, that hides the answer on a fail),
                # not a label. Answers leading to a real check get their "[Skill DC]" label from that check, so
                # only a bare "show_check": {skill, dc} sets it.
                "ShowCheck": {"Type": a.get("show_check", {}).get("skill", "Unknown"), "DC": a.get("show_check", {}).get("dc", 0)},
                "ParentAsset": "@" + did,
            })
        starts = d["start"] if isinstance(d["start"], list) else [d["start"]]
        self.blueprint({
            "$": "BlueprintDialog", "id": did,
            "FirstCue": {"Cues": [check_cue(s, "start") for s in starts], "Strategy": "First"},
            "Conditions": d.get("if", []),
            "StartActions": d.get("on_start", []),
            "FinishActions": d.get("on_finish", []),
            "Type": d.get("type", "Common"),
        })
        return dialog_guid

    QUEST_KEYS = {"id", "Title", "Description", "CompletionText", "group", "type", "last_chapter", "objectives"}

    def quest(self, q):
        """Quest sugar: {id, Title, Description, CompletionText, group, type, objectives: {oid: {Title, Description,
        next: [oid], finish_parent, hidden}}}. Objective ids are <id>.obj.<oid>; start one with GiveObjective,
        finish with SetObjectiveStatus (Status: Complete / Fail). The first objective starts the quest."""
        unknown = set(q) - self.QUEST_KEYS
        if unknown:
            raise CompileError(f"quest {q.get('id')}: unknown keys {sorted(unknown)}")
        qid = q["id"]
        objs = q.get("objectives", {})
        for oid, o in objs.items():
            for n in o.get("next", []):
                if n not in objs:
                    raise CompileError(f"quest {qid}: objective {oid} → unknown next '{n}'")
            self.blueprint({
                "$": "BlueprintQuestObjective", "id": f"{qid}.obj.{oid}",
                "Components": [],
                "Title": o["Title"], "Description": o.get("Description", ""),
                "m_Quest": "@" + qid,
                "m_NextObjectives": ["@" + f"{qid}.obj.{n}" for n in o.get("next", [])],
                "m_FinishParent": o.get("finish_parent", False),
                "m_Hidden": o.get("hidden", False),
                "m_Type": "Objective",
            })
        self.blueprint({
            "$": "BlueprintQuest", "id": qid,
            "Title": q["Title"], "Description": q.get("Description", ""), "CompletionText": q.get("CompletionText", ""),
            "m_Group": q.get("group", "CompanionQuests"), "m_Type": q.get("type", "Normal"),
            "m_LastChapter": q.get("last_chapter", 5),
            "m_Objectives": ["@" + f"{qid}.obj.{oid}" for oid in objs],
        })

    def camp_scene(self, c):
        """Camp scene sugar: plays dialog `dialog` after a rest when `if` holds, once."""
        cid = c["id"]
        owner = c.get("owner")
        actions = [{"$": "StartDialog", "m_Dialogue": c["dialog"],
                    "DialogueOwner": owner}] if c.get("dialog") else []
        actions += c.get("do", [])
        actions.append({"$": "RemoveCampingEncounter", "m_Encounter": "@" + cid})
        self.blueprint({
            "$": "BlueprintCampingEncounter", "id": cid,
            "Chance": c.get("chance", 100),
            "Conditions": c.get("if", []),
            "EncounterActions": actions,
            "InterruptsRest": False,
            "NotOnGlobalMap": c.get("not_on_global_map", True),
        })

    # ---- output ----
    def finish(self):
        """Post-pass: the root etude starts every autostart etude."""
        # Companions with homes gate them on "<id>.recruited": create the flag unless the content defines it.
        for cid in self.companion_ids:
            if f"{cid}.recruited" not in self.ids:
                self.blueprint({"$": "BlueprintUnlockableFlag", "id": f"{cid}.recruited"})
        root = guid_for(ROOT_ETUDE)
        if root not in self.out:
            self.blueprint({"$": "BlueprintEtude", "id": ROOT_ETUDE})
        self.out[root]["Data"]["m_StartsWith"] = ["!bp_" + guid_for(i) for i in self.autostart]

    def validate(self):
        for rid, where in self.refs:
            if rid not in self.ids:
                self.problems.append(f"{where}: reference to unknown id '@{rid}'")
        if self.problems:
            raise CompileError("\n".join(self.problems))

    def write(self, out_dir):
        bp_dir = os.path.join(out_dir, "Blueprints")
        os.makedirs(bp_dir, exist_ok=True)
        for f in os.listdir(bp_dir):
            if f.endswith(".jbp"):
                os.remove(os.path.join(bp_dir, f))
        for guid, bp in self.out.items():
            name = PREFIX + "_" + re.sub(r"[^A-Za-z0-9_.-]", "_", bp["id"]) + ".jbp"
            with open(os.path.join(bp_dir, name), "w", encoding="utf-8") as f:
                json.dump({"AssetId": bp["AssetId"], "Data": bp["Data"], "Meta": bp["Meta"]}, f, indent=1)
        loc_dir = os.path.join(out_dir, "Localization")
        os.makedirs(loc_dir, exist_ok=True)
        # The mod loader only reads the current game language's file. Our text is English-only, so write it
        # for every locale: a German (or any other) game shows English lines instead of blanks.
        pack = {"strings": [{"Key": k, "Value": v} for k, v in sorted(self.strings.items())]}
        for loc in ("enGB", "ruRU", "deDE", "frFR", "zhCN", "esES", "ptBR", "itIT"):
            with open(os.path.join(loc_dir, f"{loc}.json"), "w", encoding="utf-8") as f:
                json.dump(pack, f, indent=1, ensure_ascii=False)
        loading = getattr(self, "loading", None)
        if loading:
            ld = os.path.join(out_dir, "Loading")
            os.makedirs(ld, exist_ok=True)
            for pic in loading["pictures"]:
                src = pic.pop("_src")
                if os.path.exists(src):
                    shutil.copyfile(src, os.path.join(ld, pic["image"]))
                else:
                    print(f"warning: loading picture missing: {src}", file=sys.stderr)
                    pic["missing"] = True
            loading["pictures"] = [p for p in loading["pictures"] if not p.pop("missing", False)]
            with open(os.path.join(ld, "loading.json"), "w", encoding="utf-8") as f:
                json.dump(loading, f, indent=1, ensure_ascii=False)
        with open(os.path.join(out_dir, "ids.json"), "w", encoding="utf-8") as f:
            ids = {"$meta": {"name": NAME, "prefix": PREFIX, "root": ROOT_ETUDE}}
            ids.update({i: {"guid": g, "type": self.types[i], **self.extra.get(i, {})} for i, g in sorted(self.ids.items())})
            json.dump(ids, f, indent=1)


def load_content(content_dir):
    docs = []
    for dirpath, _, files in os.walk(content_dir):
        for f in sorted(files):
            if f.endswith(".json"):
                p = os.path.join(dirpath, f)
                with open(p, encoding="utf-8") as fh:
                    docs.append((os.path.relpath(p, content_dir), json.load(fh)))
    return sorted(docs)


def main(argv):
    import argparse
    ap = argparse.ArgumentParser(description="Compile content/ into native blueprints for Owlcat's mod loader.")
    ap.add_argument("--project", help="project root (default: the folder with mod.json, searching upwards)")
    ap.add_argument("--content", help="content directory (default: <project>/content)")
    ap.add_argument("--out", help="output directory (default: <project>/build/<name>)")
    ap.add_argument("--exclude", action="append", default=[], help="skip content subfolders (e.g. test) for a release build")
    ap.add_argument("--released", help="ids every release shipped (default: <project>/release/released-ids.json); "
                                       "fail if any is missing or changed type")
    a = ap.parse_args(argv)
    cfg = wotr_env.project(wotr_env.project_root(a.project))
    configure(cfg)
    content = a.content or os.path.join(ROOT, "content")
    out = a.out or os.path.join(ROOT, "build", NAME)
    released_path = a.released or os.path.join(ROOT, "release", "released-ids.json")
    if not os.path.exists(os.path.join(DATA, "jbp-schema.json")):
        print("compile failed: data/jbp-schema.json missing; run tools/setup_data.py first", file=sys.stderr)
        return 1
    c = Compiler(GameData())
    try:
        docs = [(src, doc) for src, doc in load_content(content)
                if not any(src.split(os.sep)[0] == x for x in a.exclude)]
        for src, doc in docs:   # locators first: any file may use any locator
            for name, loc in doc.get("locators", {}).items():
                if name in c.locators:
                    raise CompileError(f"{src}: locator '{name}' defined twice")
                c.locators[name] = loc
        for src, doc in docs:
            try:
                c.compile_doc(doc, src)
            except CompileError as e:
                raise CompileError(f"{src}: {e}")
        c.finish()
        c.validate()
        # A save remembers the cues, answers and answer lists the player has seen (and quests, flags, etudes...).
        # If a released blueprint disappears, those saves fail to load ("Failed to load blueprint by guid", back
        # to the main menu at ~60%). Never remove, rename or reuse a released id.
        if os.path.exists(released_path):
            with open(released_path, encoding="utf-8") as f:
                released = json.load(f)
            released = {i: (v if isinstance(v, dict) else {"type": v}) for i, v in released.items()}
            gone = sorted(i for i in released if i not in c.ids)
            if gone:
                raise CompileError("released ids missing (saves that saw them won't load; restore them, never "
                                   "reuse or remove an id):\n  " + "\n  ".join(gone))
            changed = sorted(i for i, v in released.items() if i in c.types and c.types[i] != v["type"])
            if changed:
                raise CompileError("released ids changed type: " + ", ".join(changed))
            moved = sorted(i for i, v in released.items() if v.get("guid") and c.ids.get(i) != v["guid"])
            if moved:
                raise CompileError("released ids changed GUID (was guid_salt in mod.json changed?): " + ", ".join(moved[:10]))
    except CompileError as e:
        print("compile failed:\n" + str(e), file=sys.stderr)
        return 1
    c.write(out)
    for w in c.warnings:
        print("warning: " + w, file=sys.stderr)
    print(f"compiled {len(c.out)} blueprints, {len(c.strings)} strings -> {out}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
