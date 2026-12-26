#!/usr/bin/env python3
"""Structured diff comparing R4-00B rerun protocol artifacts against ProtocolData/candidate_4_0/.

Executor: Antigravity

Classifies every difference strictly into one of the five mandatory R4-00B categories:
  - CONFIRMED_CORRECTION
  - NEWLY_EXTRACTED
  - FORMAT_OR_GENERATOR_CHANGE
  - UNRESOLVED
  - POSSIBLE_VERSION_OR_PLATFORM_DIFFERENCE

Never alters or normalizes away genuine structural differences.
"""
from __future__ import annotations

import argparse
import collections
import json
import pathlib
from typing import Any

DIFF_CATEGORIES = (
    "CONFIRMED_CORRECTION",
    "NEWLY_EXTRACTED",
    "FORMAT_OR_GENERATOR_CHANGE",
    "UNRESOLVED",
    "POSSIBLE_VERSION_OR_PLATFORM_DIFFERENCE",
)


def diff_schemas(
    old_schema: dict[str, Any],
    new_schema: dict[str, Any],
    source_is_different_platform_or_version: bool = True,
) -> dict[str, Any]:
    old_msgs: dict[str, str] = old_schema.get("messages", {})
    new_msgs: dict[str, str] = new_schema.get("messages", {})
    old_types: dict[str, Any] = old_schema.get("types", {})
    new_types: dict[str, Any] = new_schema.get("types", {})
    old_enums: dict[str, dict[str, int]] = old_schema.get("enums", {})
    new_enums: dict[str, dict[str, int]] = new_schema.get("enums", {})

    platform_cat = (
        "POSSIBLE_VERSION_OR_PLATFORM_DIFFERENCE"
        if source_is_different_platform_or_version
        else "UNRESOLVED"
    )

    items: list[dict[str, Any]] = []

    # 1) MsgID mapping diffs
    for mid in sorted(set(old_msgs) | set(new_msgs), key=lambda x: int(x) if x.isdigit() else 0):
        o = old_msgs.get(mid)
        n = new_msgs.get(mid)
        if o is None and n is not None:
            items.append(
                {
                    "scope": "msgid",
                    "id": mid,
                    "change": "added",
                    "old": None,
                    "new": n,
                    "category": platform_cat,
                    "evidence": "Present in rerun extraction; absent in ProtocolData/candidate_4_0.",
                }
            )
        elif o is not None and n is None:
            items.append(
                {
                    "scope": "msgid",
                    "id": mid,
                    "change": "removed",
                    "old": o,
                    "new": None,
                    "category": platform_cat,
                    "evidence": "Present in ProtocolData/candidate_4_0; absent in rerun extraction.",
                }
            )
        elif o != n:
            items.append(
                {
                    "scope": "msgid",
                    "id": mid,
                    "change": "remapped",
                    "old": o,
                    "new": n,
                    "category": platform_cat,
                    "evidence": "MsgID points to different type name between old candidate and rerun.",
                }
            )

    # 2) Enum diffs (including nested enums previously dropped!)
    for ek in sorted(set(old_enums) | set(new_enums)):
        ov = old_enums.get(ek)
        nv = new_enums.get(ek)
        if ov is None and nv is not None:
            is_known_dropped = ek.endswith(".Types.ENUMS") or ".Types." in ek
            items.append(
                {
                    "scope": "enum",
                    "name": ek,
                    "change": "added",
                    "old_member_count": 0,
                    "new_member_count": len(nv),
                    "category": "CONFIRMED_CORRECTION" if is_known_dropped else "NEWLY_EXTRACTED",
                    "evidence": (
                        "Nested enum previously dropped by build_protocol40.py '+' filter, now recovered from client assembly."
                        if is_known_dropped
                        else "Enum present in rerun extraction, absent from ProtocolData/candidate_4_0."
                    ),
                }
            )
        elif ov is not None and nv is None:
            items.append(
                {
                    "scope": "enum",
                    "name": ek,
                    "change": "removed",
                    "old_member_count": len(ov),
                    "new_member_count": 0,
                    "category": platform_cat,
                    "evidence": "Enum absent from rerun extraction.",
                }
            )
        elif ov != nv:
            items.append(
                {
                    "scope": "enum",
                    "name": ek,
                    "change": "values_changed",
                    "added_members": sorted(set(nv) - set(ov)),
                    "removed_members": sorted(set(ov) - set(nv)),
                    "changed_values": {
                        k: {"old": ov[k], "new": nv[k]}
                        for k in sorted(set(ov) & set(nv))
                        if ov[k] != nv[k]
                    },
                    "category": platform_cat,
                    "evidence": "Enum member names or numeric values differ between old candidate and rerun.",
                }
            )

    # 3) Type & field diffs (including wire-type corrections from IL inspection, optional, packed)
    for tk in sorted(set(old_types) | set(new_types)):
        ot = old_types.get(tk)
        nt = new_types.get(tk)
        if ot is None:
            items.append(
                {
                    "scope": "type",
                    "name": tk,
                    "change": "added",
                    "new_field_count": len(nt.get("fields", [])),
                    "category": platform_cat,
                    "evidence": "Type present in rerun extraction; absent in old candidate.",
                }
            )
            continue
        if nt is None:
            items.append(
                {
                    "scope": "type",
                    "name": tk,
                    "change": "removed",
                    "old_field_count": len(ot.get("fields", [])),
                    "category": platform_cat,
                    "evidence": "Type absent in rerun extraction.",
                }
            )
            continue

        of_by_id = {f["id"]: f for f in ot.get("fields", [])}
        nf_by_id = {f["id"]: f for f in nt.get("fields", [])}
        for fid in sorted(set(of_by_id) | set(nf_by_id)):
            of = of_by_id.get(fid)
            nf = nf_by_id.get(fid)
            if of is None and nf is not None:
                items.append(
                    {
                        "scope": "field",
                        "type": tk,
                        "tag": fid,
                        "change": "added",
                        "new": nf,
                        "category": platform_cat,
                        "evidence": "Field tag present only in rerun extraction.",
                    }
                )
            elif of is not None and nf is None:
                items.append(
                    {
                        "scope": "field",
                        "type": tk,
                        "tag": fid,
                        "change": "removed",
                        "old": of,
                        "category": platform_cat,
                        "evidence": "Field tag absent in rerun extraction.",
                    }
                )
            else:
                assert of is not None and nf is not None
                diffs = {}
                for k in ("name", "type", "rule", "map", "keyType", "kind", "ref", "oneof", "optional", "packed"):
                    ov = of.get(k)
                    nv = nf.get(k)
                    if ov != nv:
                        diffs[k] = {"old": ov, "new": nv}
                if diffs:
                    # Classify IL wire-type correction (e.g. int32 -> sint32/sfixed32) or newly recovered optional/packed
                    only_meta_new = set(diffs).issubset({"optional", "packed"})
                    il_wire_correction = (
                        "type" in diffs
                        and nf.get("wire_evidence_status") == "il_confirmed"
                        and {diffs["type"]["old"], diffs["type"]["new"]}
                        in (
                            {"int32", "sint32"},
                            {"int32", "sfixed32"},
                            {"int64", "sint64"},
                            {"int64", "sfixed64"},
                            {"uint32", "fixed32"},
                            {"uint64", "fixed64"},
                        )
                    )
                    if il_wire_correction:
                        cat = "CONFIRMED_CORRECTION"
                        ev = "IL WriteTo/FieldCodec inspection proved non-default protobuf integer wire type (old CLR reflection defaulted to int*/uint*)."
                    elif only_meta_new:
                        cat = "NEWLY_EXTRACTED"
                        ev = "Explicit optional (Has*) or packed semantics recovered by rerun extractor (absent in old candidate schema)."
                    elif set(diffs) == {"name"}:
                        cat = "FORMAT_OR_GENERATOR_CHANGE"
                        ev = "Field name formatting changed with identical tag and type."
                    else:
                        cat = platform_cat
                        ev = "Field definition differs between old candidate and rerun extraction."
                    items.append(
                        {
                            "scope": "field",
                            "type": tk,
                            "tag": fid,
                            "field_name": nf.get("name"),
                            "change": "modified",
                            "diffs": diffs,
                            "category": cat,
                            "evidence": ev,
                        }
                    )

    by_category = {c: 0 for c in DIFF_CATEGORIES}
    by_scope = collections.Counter()
    for it in items:
        by_category[it["category"]] = by_category.get(it["category"], 0) + 1
        by_scope[it["scope"]] += 1

    return {
        "schema": "wuwa_r4_00b_candidate_diff.v1",
        "executor": "Antigravity",
        "summary": {
            "total_differences": len(items),
            "by_category": by_category,
            "by_scope": dict(by_scope),
            "old_counts": {
                "messages": len(old_msgs),
                "types": len(old_types),
                "enums": len(old_enums),
                "fields": sum(len(t.get("fields", [])) for t in old_types.values()),
            },
            "new_counts": {
                "messages": len(new_msgs),
                "types": len(new_types),
                "enums": len(new_enums),
                "fields": sum(len(t.get("fields", [])) for t in new_types.values()),
            },
        },
        "differences": items,
    }


def main() -> int:
    ap = argparse.ArgumentParser(description="Diff rerun protocol schema against ProtocolData/candidate_4_0")
    ap.add_argument("--old-schema", required=True)
    ap.add_argument("--new-schema", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--same-platform", action="store_true", help="Set if old and new come from the exact same platform/version")
    args = ap.parse_args()

    old_s = json.loads(pathlib.Path(args.old_schema).read_text(encoding="utf-8"))
    new_s = json.loads(pathlib.Path(args.new_schema).read_text(encoding="utf-8"))
    result = diff_schemas(old_s, new_s, source_is_different_platform_or_version=not args.same_platform)

    out_p = pathlib.Path(args.out)
    out_p.parent.mkdir(parents=True, exist_ok=True)
    out_p.write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n")
    print(json.dumps(result["summary"], ensure_ascii=False, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
