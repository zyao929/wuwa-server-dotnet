#!/usr/bin/env python3
"""Build deterministic Wuthering Waves 4.0 protocol candidates from Aki.Protocol.dll reflection.

Input: assembly_type_map.json produced by tools/protocol40/ProtocolDump (public .NET
properties + *FieldNumber constants + public enums). This is reflection metadata, not
the stripped MessageDescriptor payload (Descriptor getters return null in this build).
No 3.8 field is copied into the candidate. 3.8 is read only for the delta report.
"""
import argparse, collections, gzip, hashlib, json, pathlib, re, sys

HERE = pathlib.Path(__file__).resolve().parent
ROOT = HERE.parent
SCALARS = {"System.Int32": "int32", "System.Int64": "int64", "System.UInt32": "uint32",
           "System.UInt64": "uint64", "System.Single": "float", "System.Double": "double",
           "System.Boolean": "bool", "System.String": "string", "Google.Protobuf.ByteString": "bytes"}
WRAPPERS = ["Ai", "BattleDefine", "CombatMessage", "Debug", "Summon"]


def jdump(path, obj, gzip_it=False):
    path = pathlib.Path(path); path.parent.mkdir(parents=True, exist_ok=True)
    data = (json.dumps(obj, ensure_ascii=False, sort_keys=True, separators=(",", ":")) + "\n").encode("utf-8")
    if gzip_it:
        with open(path, "wb") as f:
            with gzip.GzipFile(fileobj=f, mode="wb", mtime=0) as g: g.write(data)
    else:
        path.write_bytes(data)
    return hashlib.sha256(data).hexdigest()


def norm(full):
    return full.replace("+", ".")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--reflection", default=str(ROOT / "data/baseline_provenance/apk40_20261225/reflected_protocol_types.json"))
    ap.add_argument("--out-dir", default=str(ROOT / "ProtocolData/candidate_4_0"))
    ap.add_argument("--netdef-out", default=str(ROOT / "data/candidate_4_0/netdef.json"))
    ap.add_argument("--diff-dir", default=str(ROOT / "data/audit"))
    ap.add_argument("--old-schema", default=str(ROOT / "ProtocolData/protocol_schema.json"))
    ap.add_argument("--old-proto", default=str(ROOT / "ProtocolData/protocol_final.proto"))
    a = ap.parse_args()
    out = pathlib.Path(a.out_dir); out.mkdir(parents=True, exist_ok=True)
    ref = json.loads(pathlib.Path(a.reflection).read_text(encoding="utf-8"))
    types = ref["types"]
    msgs = {t["full_name"]: t for t in types if t["kind"] == "message"}
    enums_all = {t["full_name"]: t for t in types if t["kind"] == "enum"}
    real_enums = {k: v for k, v in enums_all.items() if "+" not in k}
    short = collections.defaultdict(list)
    for k in msgs: short[k.rsplit(".", 1)[-1]].append(k)
    def enum_values(n): return next(t for t in types if t["full_name"] == n)["enum_values"]

    # Complete EMessageId -> CLR class map. 45 classes live in Aki.Protocol.Ai/Debug/
    # CombatMessage/Summon; each has exactly one short-name candidate in this assembly.
    mapped, mapping_method = {}, collections.Counter()
    for x in enum_values("Aki.Protocol.EMessageId"):
        direct = "Aki.Protocol." + x["name"]
        if direct in msgs:
            mapped[str(x["value"])] = direct; mapping_method["direct"] += 1
        else:
            cand = short.get(x["name"], [])
            if len(cand) != 1: raise ValueError(f"unresolved message id {x}: candidates={cand}")
            mapped[str(x["value"])] = cand[0]; mapping_method["unique_subnamespace_short_name"] += 1
    kinds = {"Request": enum_values("Aki.Protocol.ERequestMessageId"),
             "Response": enum_values("Aki.Protocol.EResponseMessageId"),
             "Notify": enum_values("Aki.Protocol.ENotifyMessageId"),
             "Push": enum_values("Aki.Protocol.EPushMessageId")}
    kind_by_id = {}
    for kind, vals in kinds.items():
        for x in vals:
            if str(x["value"]) in kind_by_id: raise ValueError(f"id category collision {x}")
            kind_by_id[str(x["value"])] = (kind, x["name"])
    if set(kind_by_id) != set(mapped): raise ValueError("four kind enums do not partition EMessageId")
    for k, (kind, name) in kind_by_id.items():
        if msgs[mapped[k]]["full_name"].rsplit(".", 1)[-1] != name: raise ValueError(f"name mismatch {k} {name} {mapped[k]}")

    def field_type(clr):
        if clr in SCALARS: return SCALARS[clr], "scalar", None
        if clr in enums_all: return norm(clr).rsplit(".", 1)[-1], "enum", "." + norm(clr)
        if clr in msgs: return norm(clr).rsplit(".", 1)[-1], "message", "." + norm(clr)
        raise ValueError(f"unknown field CLR type {clr}")

    schema_types, oneofs = {}, {}
    for full in sorted(msgs):
        m = msgs[full]
        # oneofs are recoverable exactly from generated nested *OneofCase enums.
        one = {}
        prefix = full + "+"
        for en, ev in enums_all.items():
            if en.startswith(prefix) and en.endswith("OneofCase"):
                oname = en[len(prefix):-len("OneofCase")]
                one[oname] = [x["name"] for x in ev["enum_values"] if x["name"] != "None"]
        fmap = {}
        for f in m["fields"]:
            if f["map"]:
                kt, kk, kr = field_type(f["key_clr_type"])
                if kk != "scalar": raise ValueError("non-scalar map key")
                vt, vk, vr = field_type(f["value_clr_type"])
                fo = {"name": f["name"], "id": f["number"], "type": vt, "rule": None, "map": True,
                      "keyType": kt, "kind": vk, "ref": vr}
            else:
                vt, vk, vr = field_type(f["value_clr_type"])
                fo = {"name": f["name"], "id": f["number"], "type": vt,
                      "rule": "repeated" if f["repeated"] else None, "map": False,
                      "keyType": None, "kind": vk, "ref": vr}
            for oname, members in one.items():
                if f["name"] in members:
                    if fo["map"] or fo["rule"] == "repeated": raise ValueError("repeated/map in oneof")
                    fo["oneof"] = oname
            fmap[f["number"]] = fo
        if sum(len(v) for v in one.values()) != sum(1 for f in fmap.values() if "oneof" in f): raise ValueError("oneof membership mismatch")
        key = "." + norm(full)
        schema_types[key] = {"name": norm(full).rsplit(".", 1)[-1], "namespace": m["namespace_name"], "clr_name": full,
                             "fields": [fmap[n] for n in sorted(fmap)]}
        if one: oneofs[key] = one
    schema_enums = {"." + norm(k): {x["name"]: x["value"] for x in v["enum_values"]} for k, v in sorted(real_enums.items())}
    schema = {"messages": {k: "." + norm(v) for k, v in sorted(mapped.items(), key=lambda kv: int(kv[0]))}, "types": schema_types, "enums": schema_enums,
              "oneofs": oneofs,
              "meta": {"target": "Wuthering Waves 4.0 LIVE PC production resource", "source_assembly": "Aki.Protocol.dll",
                       "source_assembly_sha256": ref["sha256"], "extraction": ".NET 9 reflection of public message properties and *FieldNumber constants",
                       "message_id_to_class": dict(mapping_method), "field_names": "CLR property names (PascalCase); original .proto source casing unavailable",
                       "real_enums": len(schema_enums), "oneof_groups": sum(len(v) for v in oneofs.values())}}
    hashes = {}
    hashes["protocol_schema.json"] = jdump(out / "protocol_schema.json", schema)
    hashes["protocol_enums.json"] = jdump(out / "protocol_enums.json", {"enums": schema_enums, "non_oneof_helpers": sorted(k for k in enums_all if "+" in k)})

    # Canonical proto3 rendering. Subnamespace classes are nested in wrapper messages.
    def proto_type(fo):
        if fo["kind"] == "scalar": return fo["type"]
        return fo["ref"]
    def field_line(fo):
        if fo["map"]: return f"map<{fo['keyType']}, {proto_type(fo)}> {fo['name']} = {fo['id']};"
        lab = "repeated " if fo["rule"] == "repeated" else ""
        return f"{lab}{proto_type(fo)} {fo['name']} = {fo['id']};"
    lines = ["// Generated from official 4.0 Aki.Protocol.dll via .NET reflection. Field names are CLR names.",
             'syntax = "proto3";', "package Aki.Protocol;", ""]
    def emit_enum(key, vals, indent=""):
        lines.append(f"{indent}enum {key.rsplit('.', 1)[-1]} {{")
        # proto3 enum values share the package scope; prefix with enum name for protoc validity.
        # protocol_enums.json and protocol_schema.json retain the original reflected value names.
        ename = key.rsplit(".", 1)[-1]
        if 0 not in vals.values(): lines.append(f"{indent}  {ename}_UNSPECIFIED = 0;")
        for n, v in sorted(vals.items(), key=lambda kv: (kv[1] != 0, kv[1])): lines.append(f"{indent}  {ename}_{n} = {v};")
        lines.extend([f"{indent}}}", ""])
    for key, vals in sorted(schema_enums.items()):
        # real nested enums in wrapper namespaces are emitted inside their wrapper below
        if sum(1 for k in real_enums if "." + norm(k) == key and k.count(".") == 2):
            emit_enum(key, vals)
    def emit_message(full, indent=""):
        skey = "." + norm(full); t = schema_types[skey]; shortn = t["name"]
        lines.append(f"{indent}message {shortn} {{")
        grouped = {}
        for fo in t["fields"]:
            if "oneof" in fo: grouped.setdefault(fo["oneof"], []).append(fo)
        for fo in t["fields"]:
            if "oneof" not in fo: lines.append(indent + "  " + field_line(fo))
        for on, members in grouped.items():
            lines.append(f"{indent}  oneof {on} {{")
            for fo in members: lines.append(indent + "    " + field_line(fo))
            lines.append(f"{indent}  }}")
        lines.append(f"{indent}}}"); lines.append("")
    for full in sorted(k for k in msgs if k.count(".") == 2): emit_message(full)
    for w in WRAPPERS:
        items = sorted(k for k in msgs if k.startswith("Aki.Protocol." + w + "."))
        if not items: continue
        lines.append(f"message {w} {{")
        for key, vals in sorted(schema_enums.items()):
            if any("." + norm(k) == key and k.startswith("Aki.Protocol." + w + ".") for k in real_enums):
                emit_enum(key, vals, "  ")
        for full in items:
            skey = "." + norm(full); t = schema_types[skey]
            lines.append(f"  message {t['name']} {{")
            grouped = {}
            for fo in t["fields"]:
                if "oneof" in fo: grouped.setdefault(fo["oneof"], []).append(fo)
            for fo in t["fields"]:
                if "oneof" not in fo: lines.append("    " + field_line(fo))
            for on, members in grouped.items():
                lines.append(f"    oneof {on} {{"); [lines.append("      " + field_line(fo)) for fo in members]; lines.append("    }")
            lines += ["  }", ""]
        lines += ["}", ""]
    (out / "protocol_final.proto").write_text("\n".join(lines), encoding="utf-8", newline="\n")
    hashes["protocol_final.proto"] = hashlib.sha256((out / "protocol_final.proto").read_bytes()).hexdigest()
    tsv = ["MsgID\tKind\tMessage\tFieldCount\tOneofCount"]
    for k, full in sorted(mapped.items(), key=lambda kv: int(kv[0])):
        t = schema_types["." + norm(full)]; kind = kind_by_id[k][0]
        tsv.append(f"{k}\t{kind}\t{full}\t{len(t['fields'])}\t{len(oneofs.get('.'+norm(full),{}))}")
    (out / "protocol_final.tsv").write_text("\n".join(tsv) + "\n", encoding="utf-8", newline="\n")
    hashes["protocol_final.tsv"] = hashlib.sha256((out / "protocol_final.tsv").read_bytes()).hexdigest()

    # netdef.json: explicit ID lists from four enums, paired by identical name stem.
    req = sorted(kinds["Request"], key=lambda x: x["value"]); rsp = sorted(kinds["Response"], key=lambda x: x["value"])
    rq = {x["name"][:-7]: x["value"] for x in req}; rs = {x["name"][:-8]: x["value"] for x in rsp}
    if set(rq) != set(rs): raise ValueError("request/response stems differ")
    req_sorted = sorted(rq, key=lambda s: rq[s])
    netdef = {"protoVersion": None, "configVersion": None,
              "protoMd5": hashlib.md5((out / "protocol_final.proto").read_bytes()).hexdigest(), "configMd5": None,
              "requestIds": [rq[s] for s in req_sorted], "responseIds": [rs[s] for s in req_sorted],
              "notifyIds": sorted(x["value"] for x in kinds["Notify"]), "pushIds": sorted(x["value"] for x in kinds["Push"]),
              "kindById": {k: kind_by_id[k][0] for k in sorted(kind_by_id, key=int)},
              "meta": {"target": "Wuthering Waves 4.0 LIVE PC", "source": "Aki.Protocol.ERequestMessageId/EResponseMessageId/ENotifyMessageId/EPushMessageId",
                       "version_fields": "unavailable in stripped assembly; null means unknown, not zero"}}
    hashes["netdef.json"] = jdump(a.netdef_out, netdef)

    # 3.8 -> 4.0 ID-level delta. Old and new type names intentionally differ (3.8 obfuscated JS names).
    old = json.loads(pathlib.Path(a.old_schema).read_text(encoding="utf-8"))
    old_msgs, old_types = old["messages"], old["types"]
    entries = []
    for k in sorted(set(old_msgs) | set(mapped), key=int):
        o, n = old_msgs.get(k), mapped.get(k)
        if o is None: status = "added"
        elif n is None: status = "removed"
        else:
            ot = old_types.get(o, {"fields": []}); nt = schema_types["." + norm(n)]
            oc = [[f["name"], f["id"], f["type"], f.get("rule"), f.get("map"), f.get("keyType"), f.get("kind")] for f in ot["fields"]]
            nc = [[f["name"], f["id"], f["type"], f.get("rule"), f.get("map"), f.get("keyType"), f.get("kind")] for f in nt["fields"]]
            status = "unchanged" if oc == nc else "changed"
        def summary(full, typ, source):
            if full is None: return None
            fs = typ.get("fields", [])
            return {"type": full, "field_count": len(fs), "fields": fs, "sha256": hashlib.sha256(json.dumps([fs.get("name","") if isinstance(fs,dict) else fs for fs in []]).encode()).hexdigest(), "source": source}
        oe = {"type": o, "field_count": len(old_types.get(o, {}).get("fields", [])) if o else 0, "fields": old_types.get(o, {}).get("fields", []), "source": f"ProtocolData/protocol_schema.json#/types/{o}"} if o else None
        ne = {"type": n, "field_count": len(schema_types["." + norm(n)]["fields"]), "fields": schema_types["." + norm(n)]["fields"],
              "source": f"reflected Aki.Protocol.dll:{n}", "generated_by": "scripts/build_protocol40.py"} if n else None
        entries.append({"id": int(k), "status": status, "old": oe, "new": ne})
    counts = collections.Counter(e["status"] for e in entries)
    old_enum_names = re.findall(r"^enum\s+(\w+)\s*\{", pathlib.Path(a.old_proto).read_text(encoding="utf-8-sig", errors="replace"), re.M)
    old_fields = sum(len(t.get("fields", [])) for t in old_types.values())
    new_fields_all = sum(len(t["fields"]) for t in schema_types.values())
    new_fields_mapped = sum(len(schema_types["." + norm(mapped[k])]["fields"]) for k in mapped)
    summary = {"schema": "wuwa_protocol_diff.v1", "old": {"source": "3.8 baseline in ProtocolData/protocol_schema.json + protocol_final.proto",
                  "messages": len(old_msgs), "types": len(old_types), "fields_reachable": old_fields, "schema_enums": len(old.get("enums", {})), "proto_text_enums": len(old_enum_names)},
               "new": {"source": "official PC 4.0.0 LIVE Aki.Protocol.dll reflected metadata", "reflected_classes": len(msgs), "message_ids": len(mapped), "message_ids_direct": mapping_method["direct"],
                       "message_ids_via_unique_subnamespace": mapping_method["unique_subnamespace_short_name"], "types": len(schema_types), "fields_all_classes": new_fields_all,
                       "fields_on_mapped_messages": new_fields_mapped, "real_enums": len(schema_enums), "oneof_groups": sum(len(v) for v in oneofs.values()), "unmapped_classes": len(msgs)-len(set(mapped.values())),
                       "request_ids": len(req), "response_ids": len(rsp), "notify_ids": len(netdef["notifyIds"]), "push_ids": len(netdef["pushIds"])},
               "by_status": dict(counts), "message_id_delta": entries,
               "unresolved": ["protoVersion/configVersion not present in stripped reflection metadata: left null", "original proto source field casing/optional labels unavailable; CLR names and proto3 rendering used", "3.8 obfuscated type/field names prevent name-level type identity; ID-level delta is authoritative"],
               "limitations": ["Descriptor static getters return null in this build; canonical FileDescriptorProto bytes not available"]}
    diffdir = pathlib.Path(a.diff_dir); diffdir.mkdir(parents=True, exist_ok=True)
    jdump(diffdir / "protocol40_diff.json.gz", summary, gzip_it=True)
    small = dict(summary); small.pop("message_id_delta")
    hashes["protocol40_diff_summary.json"] = jdump(diffdir / "protocol40_diff_summary.json", small)
    for status in ["added", "removed", "changed", "unchanged"]:
        ids = [e["id"] for e in entries if e["status"] == status]
        (diffdir / f"protocol40_{status}_ids.txt").write_text("".join(f"{i}\n" for i in ids), encoding="utf-8", newline="\n")
        hashes[f"protocol40_{status}_ids.txt"] = hashlib.sha256((diffdir / f"protocol40_{status}_ids.txt").read_bytes()).hexdigest()
    provenance = {"schema": "wuwa_protocol40_generation.v1", "generator": "scripts/build_protocol40.py", "python": sys.version.split()[0],
                  "reflection_input": {"path": "data/baseline_provenance/apk40_20261225/reflected_protocol_types.json", "sha256": hashlib.sha256(pathlib.Path(a.reflection).read_bytes()).hexdigest()},
                  "source_assembly": {"file": "Aki.Protocol.dll", "sha256": ref["sha256"], "pak": "pakchunk18-WindowsNoEditor.pak (official PC 4.0.0 common resource pack)"},
                  "outputs_sha256": hashes, "counts": {k: v for k, v in summary["new"].items() if isinstance(v, int)}}
    hashes["generation_provenance.json"] = jdump(out / "generation_provenance.json", provenance)
    print(json.dumps({"status_counts": dict(counts), "reflection": {k: summary["new"][k] for k in ["reflected_classes","message_ids","types","fields_all_classes","fields_on_mapped_messages","real_enums","oneof_groups","unmapped_classes"]}, "hashes": hashes}, ensure_ascii=False, indent=1))


if __name__ == "__main__":
    main()
