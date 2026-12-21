"""Generate tests/Unity/RagdollRigData.cs from EFT's PlayerSuperior.prefab.

Reads the AssetRipper dump ($TARKOV_UNITY_DUMP) and emits the human corpse
ragdoll exactly as authored: the 12 rigidbody spawners (bind-pose world pose,
mass, drag), the 11 CharacterJointSpawners and the 27 BodyPartColliders a
corpse keeps, each collider posed relative to its body. The output is plain
C# data for the Unity rig fixture; it never touches the game install.
"""
import argparse
import math
import os
import re
from pathlib import Path

PREFAB = "Assets/Content/CommonPrefabs/PlayerSuperior.prefab"
FLESH = "Assets/CommonAssets/Physics/flesh.physicMaterial"
SCRIPTS = "Assets/Scripts/Assembly-CSharp"
NUMBER = r"(-?[0-9.]+(?:[eE][-+]?[0-9]+)?)"


def guid_of(meta):
    match = re.search(r"^guid: ([0-9a-f]{32})$", meta.read_text(encoding="utf-8"), re.M)
    if not match:
        raise SystemExit(f"no guid in {meta}")
    return match.group(1)


def documents(text):
    """Unity YAML: '--- !u!<class> &<fileID>' headers, each followed by one object body."""
    parts = re.split(r"^--- !u!(\d+) &(-?\d+).*$", text, flags=re.M)
    for index in range(1, len(parts), 3):
        yield int(parts[index]), parts[index + 1], parts[index + 2]


def field(body, name, default=None):
    match = re.search(rf"^\s*{name}: (.*)$", body, re.M)
    if not match:
        if default is not None:
            return default
        raise KeyError(name)
    return match.group(1).strip()


def vector(body, name):
    raw = field(body, name)
    values = dict(re.findall(rf"([xyzw]): {NUMBER}", raw))
    return tuple(float(values[key]) for key in "xyzw" if key in values)


def reference(body, name):
    match = re.search(rf"^\s*{name}: \{{fileID: (-?\d+)", body, re.M)
    return match.group(1) if match else "0"


def nested(body, name, key):
    """A scalar inside a nested map such as 'lowTwistLimit:\\n    limit: -135'."""
    block = re.search(rf"^(\s*){name}:\s*\n((?:\1\s+\S.*\n?)+)", body, re.M)
    match = re.search(rf"^\s*{key}: {NUMBER}", block.group(2), re.M) if block else None
    if not match:
        raise KeyError(f"{name}.{key}")
    return float(match.group(1))


def qmul(a, b):
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return (aw * bx + ax * bw + ay * bz - az * by,
            aw * by - ax * bz + ay * bw + az * bx,
            aw * bz + ax * by - ay * bx + az * bw,
            aw * bw - ax * bx - ay * by - az * bz)


def qinv(q):
    return (-q[0], -q[1], -q[2], q[3])


def qrot(q, v):
    p = qmul(qmul(q, (v[0], v[1], v[2], 0.0)), qinv(q))
    return p[:3]


def qnorm(q):
    length = math.sqrt(sum(c * c for c in q))
    return tuple(c / length for c in q)


def f(value):
    text = f"{value:.9g}"
    if "e" not in text and "." not in text:
        text += ".0"
    return text + "f"


def v3(value):
    return f"new Vector3({f(value[0])}, {f(value[1])}, {f(value[2])})"


def q4(value):
    return f"new Quaternion({f(value[0])}, {f(value[1])}, {f(value[2])}, {f(value[3])})"


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--dump", default=os.environ.get("TARKOV_UNITY_DUMP"))
    parser.add_argument("--output", default=str(Path(__file__).resolve().parent.parent / "tests/Unity/RagdollRigData.cs"))
    args = parser.parse_args()
    if not args.dump:
        raise SystemExit("Set TARKOV_UNITY_DUMP or pass --dump.")
    dump = Path(args.dump)
    joint_script = guid_of(dump / SCRIPTS / "CharacterJointSpawner.cs.meta")
    body_script = guid_of(dump / SCRIPTS / "RigidbodySpawner.cs.meta")
    part_script = guid_of(dump / SCRIPTS / "BodyPartCollider.cs.meta")
    flesh_guid = guid_of(dump / (FLESH + ".meta"))
    flesh_text = (dump / FLESH).read_text(encoding="utf-8")

    objects, transforms, behaviours, colliders = {}, {}, {}, {}
    for kind, file_id, body in documents((dump / PREFAB).read_text(encoding="utf-8")):
        if kind == 1:
            objects[file_id] = {"name": field(body, "m_Name"), "layer": int(field(body, "m_Layer"))}
        elif kind == 4:
            transforms[file_id] = {"go": reference(body, "m_GameObject"), "father": reference(body, "m_Father"),
                                   "position": vector(body, "m_LocalPosition"), "rotation": qnorm(vector(body, "m_LocalRotation")),
                                   "scale": vector(body, "m_LocalScale")}
        elif kind == 114:
            script = re.search(r"m_Script: \{fileID: \d+, guid: ([0-9a-f]{32})", body)
            behaviours[file_id] = {"go": reference(body, "m_GameObject"), "script": script.group(1) if script else "", "body": body}
        elif kind in (65, 135, 136):
            colliders[file_id] = {"kind": kind, "go": reference(body, "m_GameObject"), "body": body}

    transform_of = {value["go"]: key for key, value in transforms.items()}
    world_cache = {}

    def world(transform_id):
        if transform_id in world_cache:
            return world_cache[transform_id]
        node = transforms[transform_id]
        for axis in node["scale"]:
            if abs(axis - 1.0) > 1e-4:
                raise SystemExit(f"{objects[node['go']]['name']} has non-unit scale {node['scale']}")
        if node["father"] == "0":
            result = (node["position"], node["rotation"])
        else:
            parent_position, parent_rotation = world(node["father"])
            offset = qrot(parent_rotation, node["position"])
            result = (tuple(parent_position[i] + offset[i] for i in range(3)), qnorm(qmul(parent_rotation, node["rotation"])))
        world_cache[transform_id] = result
        return result

    bodies = {}
    for behaviour in behaviours.values():
        if behaviour["script"] != body_script:
            continue
        name = objects[behaviour["go"]]["name"]
        position, rotation = world(transform_of[behaviour["go"]])
        text = behaviour["body"]
        bodies[behaviour["go"]] = {"name": name, "position": position, "rotation": rotation,
                                   "mass": float(field(text, "mass")), "drag": float(field(text, "drag")),
                                   "angular": float(field(text, "angularDrag"))}
    body_by_behaviour = {key: bodies[value["go"]]["name"] for key, value in behaviours.items()
                         if value["script"] == body_script}

    joints = []
    for behaviour in behaviours.values():
        if behaviour["script"] != joint_script:
            continue
        text = behaviour["body"]
        joints.append({
            "child": objects[behaviour["go"]]["name"], "parent": body_by_behaviour[reference(text, "connectedBody")],
            "anchor": vector(text, "anchor"), "axis": vector(text, "axis"), "swing": vector(text, "swingAxis"),
            "low": nested(text, "lowTwistLimit", "limit"), "high": nested(text, "highTwistLimit", "limit"),
            "swing1": nested(text, "swing1Limit", "limit"), "swing2": nested(text, "swing2Limit", "limit"),
            "bounce": max(nested(text, name, "bounciness") for name in ("lowTwistLimit", "highTwistLimit", "swing1Limit", "swing2Limit")),
            "twistSpring": nested(text, "twistLimitSpring", "spring"), "twistDamper": nested(text, "twistLimitSpring", "damper"),
            "swingSpring": nested(text, "swingLimitSpring", "spring"), "swingDamper": nested(text, "swingLimitSpring", "damper"),
            "projectionDistance": float(field(text, "projectionDistance")), "projectionAngle": float(field(text, "projectionAngle")),
            "collision": int(field(text, "enableCollision")) != 0})

    def owning_body(go):
        transform_id = transform_of[go]
        while transform_id != "0":
            owner = transforms[transform_id]["go"]
            if owner in bodies:
                return owner
            transform_id = transforms[transform_id]["father"]
        raise SystemExit(f"{objects[go]['name']} has no ragdoll body ancestor")

    shapes = []
    for behaviour in behaviours.values():
        if behaviour["script"] != part_script:
            continue
        collider = colliders[reference(behaviour["body"], "Collider")]
        text = collider["body"]
        if int(field(text, "m_IsTrigger")) != 0:
            continue
        owner = owning_body(collider["go"])
        body_position, body_rotation = bodies[owner]["position"], bodies[owner]["rotation"]
        position, rotation = world(transform_of[collider["go"]])
        inverse = qinv(body_rotation)
        local_position = qrot(inverse, tuple(position[i] - body_position[i] for i in range(3)))
        material = re.search(r"m_Material: \{fileID: -?\d+(?:, guid: ([0-9a-f]{32}))?", text)
        material_guid = material.group(1) if material else None
        if material_guid not in (None, flesh_guid):
            raise SystemExit(f"{objects[collider['go']]['name']} uses unexpected material {material_guid}")
        shape = {"body": bodies[owner]["name"], "name": objects[collider["go"]]["name"], "kind": collider["kind"],
                 "position": local_position, "rotation": qnorm(qmul(inverse, rotation)),
                 "center": vector(text, "m_Center"), "flesh": material_guid == flesh_guid}
        if collider["kind"] == 65:
            shape["size"] = vector(text, "m_Size")
        else:
            shape["radius"] = float(field(text, "m_Radius"))
            if collider["kind"] == 136:
                shape["height"] = float(field(text, "m_Height"))
                shape["direction"] = int(field(text, "m_Direction"))
        shapes.append(shape)

    order = ["Base HumanPelvis", "Base HumanSpine2", "Base HumanSpine3", "Base HumanHead",
             "Base HumanLUpperarm", "Base HumanLForearm1", "Base HumanRUpperarm", "Base HumanRForearm1",
             "Base HumanLThigh1", "Base HumanLCalf", "Base HumanRThigh1", "Base HumanRCalf"]
    named = {body["name"]: body for body in bodies.values()}
    if sorted(named) != sorted(order) or len(joints) != 11 or len(shapes) != 27:
        raise SystemExit(f"unexpected rig: bodies={sorted(named)}, joints={len(joints)}, colliders={len(shapes)}")
    joints.sort(key=lambda joint: order.index(joint["child"]))
    shapes.sort(key=lambda shape: (order.index(shape["body"]), shape["name"]))

    lines = [
        "#if UNITY_EDITOR",
        "// <auto-generated>",
        "// Generated by scripts/Export-RagdollRig.py from PlayerSuperior.prefab in the EFT 0.16.9.40743",
        "// AssetRipper dump. Do not edit; rerun the script instead.",
        "// </auto-generated>",
        "using UnityEngine;",
        "",
        "/// <summary>EFT's human corpse ragdoll as authored: bind-pose bodies, CharacterJointSpawner values and corpse colliders.</summary>",
        "internal static class RagdollRigData",
        "{",
        "    internal sealed class Body",
        "    {",
        "        internal string Name;",
        "        internal Vector3 Position;",
        "        internal Quaternion Rotation;",
        "        internal float Mass, Drag, AngularDrag;",
        "    }",
        "",
        "    internal sealed class Joint",
        "    {",
        "        internal string Child, Parent;",
        "        internal Vector3 Anchor, Axis, SwingAxis;",
        "        internal float LowTwist, HighTwist, Swing1, Swing2, Bounciness;",
        "        internal float TwistSpring, TwistDamper, SwingSpring, SwingDamper;",
        "        internal float ProjectionDistance, ProjectionAngle;",
        "        internal bool EnableCollision;",
        "    }",
        "",
        "    internal enum ShapeKind { Box, Sphere, Capsule }",
        "",
        "    internal sealed class Shape",
        "    {",
        "        internal string Body, Name;",
        "        internal ShapeKind Kind;",
        "        internal Vector3 LocalPosition;",
        "        internal Quaternion LocalRotation;",
        "        internal Vector3 Center, Size;",
        "        internal float Radius, Height;",
        "        internal int Direction;",
        "        internal bool Flesh;",
        "    }",
        "",
        f"    internal const float FleshDynamicFriction = {f(float(field(flesh_text, 'dynamicFriction')))};",
        f"    internal const float FleshStaticFriction = {f(float(field(flesh_text, 'staticFriction')))};",
        f"    internal const float FleshBounciness = {f(float(field(flesh_text, 'bounciness')))};",
        "",
        "    internal static readonly Body[] Bodies =",
        "    {",
    ]
    for name in order:
        body = named[name]
        lines.append(f"        new Body {{ Name = \"{name}\", Position = {v3(body['position'])}, Rotation = {q4(body['rotation'])}, "
                     f"Mass = {f(body['mass'])}, Drag = {f(body['drag'])}, AngularDrag = {f(body['angular'])} }},")
    lines += ["    };", "", "    internal static readonly Joint[] Joints =", "    {"]
    for joint in joints:
        lines.append(f"        new Joint {{ Child = \"{joint['child']}\", Parent = \"{joint['parent']}\", Anchor = {v3(joint['anchor'])}, "
                     f"Axis = {v3(joint['axis'])}, SwingAxis = {v3(joint['swing'])}, LowTwist = {f(joint['low'])}, HighTwist = {f(joint['high'])}, "
                     f"Swing1 = {f(joint['swing1'])}, Swing2 = {f(joint['swing2'])}, Bounciness = {f(joint['bounce'])}, "
                     f"TwistSpring = {f(joint['twistSpring'])}, TwistDamper = {f(joint['twistDamper'])}, "
                     f"SwingSpring = {f(joint['swingSpring'])}, SwingDamper = {f(joint['swingDamper'])}, "
                     f"ProjectionDistance = {f(joint['projectionDistance'])}, ProjectionAngle = {f(joint['projectionAngle'])}, "
                     f"EnableCollision = {'true' if joint['collision'] else 'false'} }},")
    lines += ["    };", "", "    internal static readonly Shape[] Shapes =", "    {"]
    for shape in shapes:
        kind = {65: "Box", 135: "Sphere", 136: "Capsule"}[shape["kind"]]
        extra = f"Size = {v3(shape['size'])}" if kind == "Box" else f"Radius = {f(shape['radius'])}"
        if kind == "Capsule":
            extra += f", Height = {f(shape['height'])}, Direction = {shape['direction']}"
        lines.append(f"        new Shape {{ Body = \"{shape['body']}\", Name = \"{shape['name']}\", Kind = ShapeKind.{kind}, "
                     f"LocalPosition = {v3(shape['position'])}, LocalRotation = {q4(shape['rotation'])}, Center = {v3(shape['center'])}, "
                     f"{extra}, Flesh = {'true' if shape['flesh'] else 'false'} }},")
    lines += ["    };", "}", "#endif", ""]
    Path(args.output).write_text("\n".join(lines), encoding="utf-8", newline="\n")
    print(f"wrote {args.output}: {len(order)} bodies, {len(joints)} joints, {len(shapes)} colliders")


if __name__ == "__main__":
    main()
