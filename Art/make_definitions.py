"""Writes the definition files of the plugin's block into Content/<block>, shaped like the stock powered blocks'.
Usage: make_definitions.py <Content folder>
Run again after changing a name, a recipe or the construction stages. The GUIDs are part of saved games: never change them."""
import json, os, sys

# items the recipes use
ELECTRONICS, GLASS, MOTOR, POWER_CELL = ("3df97616-e714-4ddc-baa6-d8fa2df800ce", "f882a509-434f-4d05-ad2d-41491f6591b5",
    "13fe6b89-4d27-4291-88c0-d0ba06065fa0", "089240e7-2ad9-4ec9-adef-cceeda83666e")
WIRE, CONSTRUCTION, STEEL_PLATE = "e1f56096-b043-4f8e-aca0-40423c54b603", "824e331b-a798-479e-9276-5d35dc02df35", "292eba9e-e5f8-4951-8038-e476a677b584"

BASE = "2732cfb2-3357-4f9f-ba6b-53580fae1"   # then a block digit and two digits for the file, see ours()
GREEN, WHITE, YELLOW = "EmissiveGreen", "EmissiveWhite", "PaintedMetalYellow"

# In welding order. The game multiplies recipe amounts by block mass / recipe mass, but at least 1, and one 25 cm cell weighs 5 kg:
# so they are used as they stand. The scale is the stock 25 cm Sensor's (3 wire, 4 electronic parts, 3 steel plates).
BLOCKS = {
    "AIControl": dict(prefix="AIControl25", digit=1, name="AI Control", order=24, lit=[GREEN, WHITE], kilowatts=0.2, front="Backward",
        recipe=[(ELECTRONICS, 8), (POWER_CELL, 1), (WIRE, 3), (CONSTRUCTION, 4)],
        text="Flies the ship it is on. It can follow you or another of your ships, or fly a route you recorded, and it can defend itself or attack threats. Its settings are on the terminal's Control page; recording and playback can go on a cockpit's toolbar."),
}

OWNER, CHILD, RENDER, MODEL, BREAKABLE, POWERABLE, EFFECTS, AUDIO, DECALS = (  # component keys of the stock "powerable block" templates
    "b7bf405c-71aa-46a1-a5ec-4c690f2ab7e3", "e58b8f69-45da-40d4-82b0-f1a82564a53a", "a1687822-b4c2-4bcb-961e-3e44fae3221d",
    "d358358e-30b3-484a-b8b8-2e5568c7298b", "bc5652a0-1296-4040-adc3-a2b9c35d5afc", "4f2bc5f9-6a6d-4347-a1eb-5937cbce6727",
    "72e2ef60-d699-48a2-9959-4e246eecdacc", "24f8dfe2-6b3f-4764-a9db-6e4383dcae5d", "30a7eb7b-1873-479a-b7d8-fe5db6a0567e")
SERVER_KEYS, CLIENT_KEYS = [OWNER, CHILD, MODEL, POWERABLE], [OWNER, CHILD, RENDER, MODEL, POWERABLE, EFFECTS, AUDIO, DECALS]
BREAKABLE_TAGS = ["IBlockPhysicsColliderProvider", "PhysicsColliderProvider", "IMountPointModifier", "IIntegrityModifier", "BreakableBlockComponent"]
V23 = {"Game2": "2.3.0.1331", "System.Runtime": "1.0.0.0", "VRage": "2.3.0.1331"}
V40 = {"Game2": "4.0.0.2306", "System.Runtime": "1.0.0.0", "VRage": "4.0.0.2306"}
CUBE = "Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks."
PREFAB = "VRage:Keen.VRage.Core.Game.Definitions.PrefabDefinitionObjectBuilder"
COMPOSITE = "VRage:Keen.VRage.DCS.Definitions.EntityCompositeDefinitionObjectBuilder"
MENU = "Game2:Keen.Game2.Simulation.StreamedUI.Categories."
SCAFFOLD, RAW = "4050183d-1340-4643-b8b9-124981f2121d", "03a61f23-40d5-48bf-9fed-f9df6540fdf3"

delta = lambda keys, changed, removed: {"$DeltaEncoded": True, "Keys": keys, "Changed": changed, "Removed": removed}
update = lambda i, v: {"Kind": "Update", "Index": i, "Value": v}
insert = lambda i, v: {"Kind": "Insert", "Index": i, "Value": v}
xyz = lambda x, y, z: {"X": x, "Y": y, "Z": z}


def build(folder, b):
    out = os.path.join(sys.argv[1], folder)
    os.makedirs(out, exist_ok=True)
    ours = lambda n: "%s%d%02x" % (BASE, b["digit"], n)          # definitions and files
    key = lambda n: "%s%d%02x" % (BASE[:-1] + "b", b["digit"], n)  # list entry keys
    G = {k: ours(n) for k, n in dict(binding=1, server=2, client=3, serverComp=4, clientComp=5, block=6, modelDef=7, recipe=8, kind=9, group=10, model=16, fractured=17, deformed=18, icon=19).items()}

    def write(name, type_, guid, value, bundles=V23):
        bundles = {k: v for k, v in bundles.items() if k != "Game2" or type_.startswith("Game2") or name in ("Client", "Server", "ClientComposition", "ServerComposition")}
        with open(os.path.join(out, "%s%s.def" % (b["prefix"], "_" + name if name else "")), "w", encoding="utf-8", newline="\n") as f:
            json.dump({"$Bundles": bundles, "$Type": type_, "$Value": {"Guid": guid, **value}}, f, indent=2)

    def dummy(name, type_, position, scale, section):
        return {"Name": name, "Transform": {"Transform": {"Position": position, "Orientation": {"X": 0, "Y": 0, "Z": 0, "W": 1}}, "EulerHint": xyz(0, 0, 0)},
                "Scale": scale, "Type": type_, "SupportingFracture": None, "HighlightSection": {"Id": section} if section else None}

    def part(n, name, show, material=None):
        return {"Key": key(n), "Value": {"MeshPart": name, "ShowPart": show, "SetMaterial": material, "ResetToSkinMaterial": False, "ApplyOnlyWhenDamaged": False}}

    write("", "VRage:Keen.VRage.Multiplayer.Data.PrefabBindingDefinitionObjectBuilder", G["binding"], {"ServerComposite": G["serverComp"], "ClientPrefab": G["client"]})

    # The model has no separate fracture pieces, so the "breakable" part goes, as in the stock 25 cm Sensor.
    write("Server", PREFAB, G["server"], {"_entity": {"Definition": G["serverComp"], "ObjectBuilders": delta(SERVER_KEYS, [], [BREAKABLE])}})
    write("Client", PREFAB, G["client"], {"_entity": {"Definition": G["clientComp"], "ObjectBuilders": delta(CLIENT_KEYS, [], [BREAKABLE])}})

    tags = {"$DeltaEncoded": True, "RemovedKeys": BREAKABLE_TAGS, "ModifiedKeys": [{"$Key": "IBoundsProvider", "$Value": POWERABLE}]}
    write("ServerComposition", COMPOSITE, G["serverComp"], {"TagSlots": tags,
        "Components": delta(SERVER_KEYS, [update(2, {"Definition": G["modelDef"]}), update(3, {"Definition": G["block"]})], [BREAKABLE])})
    write("ClientComposition", COMPOSITE, G["clientComp"], {"TagSlots": tags,
        "Components": delta(CLIENT_KEYS, [update(3, {"Definition": G["modelDef"]}), update(4, {"Definition": G["block"]}),
                                          update(5, {"Definition": "ea688c5e-3d20-4a08-a688-0d726a3554e4"})], [BREAKABLE])})  # the Control Panel's sparks and sounds
    write("PowerableBlockDefinition", CUBE + "PowerableBlockDefinitionObjectBuilder", G["block"], {
        "UIData": {"Name": b["name"], "Icon": "{G}" + G["icon"]},
        "MountPointGeneratorSettings": {"Directions": "Forward, Backward, Left, Right, Up, Down"},  # every side, its face (Backward, +Z) too
        "Density": "3dca2cf9-e9b5-4df4-99ed-f7d12f2fce7b", "Recipe": G["recipe"], "RecipeEfficiency": "30e09afc-4437-49fe-aff5-54553d05d3c4",
        "BlockKind": G["kind"], "PCU": 25, "ConsumedResource": {"Type": "bcded093-f5c0-4997-af3a-a6fbd853ad66", "Amount": b["kilowatts"]}})

    parts = ["PaintedMetalColorable", "PaintedMetalDarker", "BrushedMetal"] + b["lit"]
    stage = lambda n, ratio, model, changes: {"Key": key(n), "Value": {"BuildRatioLowerBound": ratio, "Model": model, "PartChanges": {"_data": changes}}}
    write("BlockModelDefinition", CUBE + "Models.BlockModelComponentDefinitionObjectBuilder", G["modelDef"], {
        "Model": "{G}" + G["model"],
        "Dummies": delta([key(0x01), key(0x02)], [
            insert(0, dummy("Terminal", "b15d441f-88d0-4722-a377-7adfd75579e7", xyz(0, 0, 0), xyz(0.26, 0.26, 0.26), "TerminalFront")),
            insert(1, dummy("ParticleEffects", "e9f28118-a0cf-4c6c-b6ad-2e0719e6cf5a", xyz(0, 0, 0.1), xyz(0.1, 0.1, 0.1), None))], []),
        "FractureModel": "{G}" + G["fractured"], "DamagedModel": "{G}" + G["deformed"],
        "BuildProgressModels": [
            stage(0x10, 0, "{G}" + G["fractured"], [part(0x20 + i, p, False) for i, p in enumerate(parts)] + [part(0x28, "Scaffold-BrushedMetal", None, SCAFFOLD)]),
            stage(0x11, 0.3, None, [part(0x30, "Scaffold-BrushedMetal", False)] + [part(0x31 + i, p, True, RAW) for i, p in enumerate(parts[:3])]),
            stage(0x12, 1, "{G}" + G["model"], [])]}, V40)

    write("CubeBlockRecipeDefinition", CUBE + "CubeBlockRecipeDefinitionObjectBuilder", G["recipe"], {
        "CriticalItems": [{"Key": key(0x40 + i), "Value": {"Item": g, "Amount": a}} for i, (g, a) in enumerate(b["recipe"])],
        "OptionalItems": [{"Key": key(0x4f), "Value": {"Item": STEEL_PLATE, "Amount": 1}}]})

    write("BlockKindDefinition", MENU + "BlockKindDefinitionObjectBuilder", G["kind"], {
        "Name": b["name"], "Description": b["text"], "OrderingPriority": 0, "BlockGroups": [{"Key": key(0x50), "Value": G["group"]}]})
    write("BlockGroupDefinition", MENU + "BlockGroupDefinitionObjectBuilder", G["group"], {
        "Name": b["name"], "Order": b["order"], "Subcategories": [{"Key": key(0x51), "Value": "2b1fbba1-2cf7-46b4-b1fa-4270eee6be44"}], "BlockKinds": []})  # Automation > Controllers
    print(folder, len([f for f in os.listdir(out) if f.endswith(".def")]), "definition files")


for folder, block in BLOCKS.items():
    build(folder, block)
