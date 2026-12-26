#!/usr/bin/env python3
"""Reproducible 4.0 LIVE protocol extraction entrypoint (Task R4-00B).

Executor: Antigravity

Capabilities:
  1. Registers user/official input APK/XAPK/ZIP/OBB/DLL/directory (plus optional Kuro v12
     hotpatch .pak such as Android `pakchunk18-Android_ASTC_P.pak`) with SHA-256/SHA-1/MD5
     and internal package metadata (never infers version from filename).
  2. Enforces non-destructive output by default (refuses to overwrite existing non-empty output_dir
     unless --allow-overwrite is explicitly set; strictly blocks writing inside candidate_4_0/).
  3. Inspects Android OBB base `.pak` indexes (recording non-sensitive build metadata from
     `ParamsConfig.ini` / `DefaultKuroApp.ini` and verifying whether `Aki.Protocol.dll` is present)
     and unpacks supplied Kuro v12 hotpatch `.pak` with per-entry SHA-1 verification.
  4. Invokes zero-dependency .NET IL+metadata inspector (`tools/protocol40/ProtocolIlInspect`)
     on discovered protobuf assemblies (e.g., `Aki.Protocol.dll`), recovering:
       - All enums including nested `+Types+ENUMS` (fixing the 2 dropped nested enums from R4-00)
       - Explicit proto3 `optional` (`Has*`) properties
       - IL-level `WriteTo`/`InternalWriteTo`/`.cctor` (`FieldCodec.For*`, `MapField.Codec`)
         wire-type and `packed` evidence (never guessing; unresolved fields stay `clr_only_unresolved`).
  5. Emits deterministic `proto/`, `raw_metadata/protocol_il_inspect.json.gz`,
     `reports/field_wire_evidence_ledger.json`, `reports/diff_vs_candidate_4_0.json`
     (5-category R4-00B diff), `file_hashes.json`, and full execution logs.
"""
from __future__ import annotations

import argparse
import collections
import datetime
import gzip
import hashlib
import json
import os
import pathlib
import platform
import shutil
import subprocess
import sys
import tempfile
import time
import zipfile
import zlib
from typing import Any

HERE = pathlib.Path(__file__).resolve().parent
REPO_ROOT = HERE.parent.parent
sys.path.insert(0, str(HERE / "tools"))
sys.path.insert(0, str(REPO_ROOT / "scripts"))

import apk_inspector  # noqa: E402
import diff_candidate  # noqa: E402

try:
    import apk38_extract as pak_core  # noqa: E402
except Exception:
    pak_core = None

TOOL_VERSION = "extract.py/1.1.0"
IL_INSPECT_CSPROJ = REPO_ROOT / "tools/protocol40/ProtocolIlInspect/ProtocolIlInspect.csproj"
IL_INSPECT_DLL = REPO_ROOT / "tools/protocol40/ProtocolIlInspect/bin/Release/net8.0/ProtocolIlInspect.dll"

CLR_TO_FALLBACK_PROTO = {
    "System.Int32": "int32",
    "System.Int64": "int64",
    "System.UInt32": "uint32",
    "System.UInt64": "uint64",
    "System.Single": "float",
    "System.Double": "double",
    "System.Boolean": "bool",
    "System.String": "string",
    "Google.Protobuf.ByteString": "bytes",
}
AMBIGUOUS_CLR_INTS = {"System.Int32", "System.Int64", "System.UInt32", "System.UInt64"}
WRAPPERS = ["Ai", "BattleDefine", "CombatMessage", "Debug", "Summon"]


def sha256_file(path: pathlib.Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def write_json(path: pathlib.Path, obj: Any, compact: bool = False) -> str:
    path.parent.mkdir(parents=True, exist_ok=True)
    if compact:
        data = (json.dumps(obj, ensure_ascii=False, sort_keys=True, separators=(",", ":")) + "\n").encode("utf-8")
    else:
        data = (json.dumps(obj, ensure_ascii=False, indent=2, sort_keys=False) + "\n").encode("utf-8")
    path.write_bytes(data)
    return hashlib.sha256(data).hexdigest()


def write_json_gz(path: pathlib.Path, obj: Any) -> str:
    path.parent.mkdir(parents=True, exist_ok=True)
    data = (json.dumps(obj, ensure_ascii=False, sort_keys=True, separators=(",", ":")) + "\n").encode("utf-8")
    with path.open("wb") as raw_f:
        with gzip.GzipFile(filename="", mode="wb", fileobj=raw_f, mtime=0) as gz:
            gz.write(data)
    return sha256_file(path)


class RunLogger:
    def __init__(self, log_dir: pathlib.Path) -> None:
        self.log_dir = log_dir
        self.log_dir.mkdir(parents=True, exist_ok=True)
        self.extraction_log = log_dir / "extraction.log"
        self.errors_log = log_dir / "errors.log"
        self.env_file = log_dir / "environment.txt"
        self._info_lines: list[str] = []
        self._err_lines: list[str] = []

    def info(self, msg: str) -> None:
        ts = datetime.datetime.now(datetime.timezone.utc).isoformat()
        line = f"[{ts}] [INFO] {msg}"
        self._info_lines.append(line)
        print(line)

    def error(self, msg: str) -> None:
        ts = datetime.datetime.now(datetime.timezone.utc).isoformat()
        line = f"[{ts}] [ERROR] {msg}"
        self._info_lines.append(line)
        self._err_lines.append(line)
        print(line, file=sys.stderr)

    def flush(self) -> None:
        self.extraction_log.write_text("\n".join(self._info_lines) + "\n", encoding="utf-8", newline="\n")
        self.errors_log.write_text(
            ("\n".join(self._err_lines) + "\n") if self._err_lines else "# No errors recorded.\n",
            encoding="utf-8",
            newline="\n",
        )


def capture_environment(log_dir: pathlib.Path) -> dict[str, Any]:
    def cmd_out(cmd: list[str]) -> str:
        try:
            p = subprocess.run(cmd, capture_output=True, text=True, timeout=15)
            return (p.stdout or p.stderr).strip()
        except Exception as exc:
            return f"UNAVAILABLE ({exc})"

    env_info = {
        "executor": "Antigravity",
        "tool": TOOL_VERSION,
        "os": platform.platform(),
        "machine": platform.machine(),
        "python": sys.version.replace("\n", " "),
        "dotnet_sdks": cmd_out(["dotnet", "--list-sdks"]),
        "dotnet_runtimes": cmd_out(["dotnet", "--list-runtimes"]),
        "java_version": cmd_out(["java", "-version"]),
        "pip_freeze_subset": {},
    }
    for pkg in ("androguard", "asn1crypto", "cryptography", "loguru"):
        try:
            import importlib.metadata as ilm

            env_info["pip_freeze_subset"][pkg] = ilm.version(pkg)
        except Exception:
            env_info["pip_freeze_subset"][pkg] = "not_installed"

    lines = [
        f"executor: {env_info['executor']}",
        f"tool: {env_info['tool']}",
        f"os: {env_info['os']}",
        f"machine: {env_info['machine']}",
        f"python: {env_info['python']}",
        f"dotnet_sdks:\n{env_info['dotnet_sdks']}",
        f"dotnet_runtimes:\n{env_info['dotnet_runtimes']}",
        f"java_version:\n{env_info['java_version']}",
        f"python_packages: {json.dumps(env_info['pip_freeze_subset'], sort_keys=True)}",
    ]
    (log_dir / "environment.txt").write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")
    return env_info


def unpack_kuro_v12_pak(
    pak_path: pathlib.Path,
    dest_dir: pathlib.Path,
    logger: RunLogger,
    failures: list[dict[str, Any]],
    only_index_scan: bool = False,
) -> dict[str, Any]:
    """Inspect or unpack a Kuro UE4 v12 .pak using default AES key (None/Zlib entries)."""
    info: dict[str, Any] = {
        "pak_name": pak_path.name,
        "size_bytes": pak_path.stat().st_size,
        "digests": apk_inspector.compute_digests(pak_path),
        "index_readable": False,
        "entry_count": 0,
        "methods": [],
        "extracted_count": 0,
        "skipped_compressed_count": 0,
        "failed_count": 0,
        "protocol_dlls": [],
        "aki_dlls": [],
        "build_ini_metadata": {},
        "extracted_records": [],
    }
    if pak_core is None:
        failures.append({"file": pak_path.name, "stage": "pak_parse", "error": "scripts/apk38_extract.py unavailable", "retried": False, "final_status": "failed"})
        return info

    try:
        with pak_path.open("rb") as fp:
            sz = pak_path.stat().st_size
            footer = pak_core.parse_footer(fp, sz)
            info["methods"] = footer["methods"]
            info["encrypted_index"] = footer["encrypted"]
            fp.seek(footer["index_offset"])
            key, primary = pak_core.choose_index_key(fp, footer, fp.read(footer["index_size"]), {})
            r = pak_core.R(primary)
            mount = r.fstr()
            r.i32(); r.i64(); r.i32(); r.p += 36; r.i32()
            dir_off, dir_size = r.i64(), r.i64(); r.p += 20
            enclen = r.i32(); enc = r.bytes(enclen)
            fp.seek(dir_off)
            dir_dec = pak_core.aes_dec(key, fp.read(dir_size)) if footer["encrypted"] else fp.read(dir_size)
            di = pak_core.R(dir_dec); dc = di.i32()
            entries = []
            for _ in range(dc):
                dn = di.fstr(); n = di.i32()
                for _ in range(n):
                    fn = di.fstr(); loc = di.i32()
                    if loc >= 0:
                        entries.append((pak_core.normalize_path(mount + dn + fn), loc))
            info["index_readable"] = True
            info["entry_count"] = len(entries)

            for rel, loc in entries:
                rl = rel.lower()
                if rl.endswith(".dll") and "/aki." in rl:
                    info["aki_dlls"].append(rel)

                want_ini = rel.endswith("DefaultKuroApp.ini") or rel.endswith("ParamsConfig.ini")
                if only_index_scan and not want_ini:
                    continue

                try:
                    ie = pak_core.decode_index_entry(enc, loc, footer["methods"])
                    dh = pak_core.parse_data_header(fp, ie["off"], ie, footer["methods"])
                    if ie["method"] == "None":
                        data_base = ((dh["header_size"] + 15) // 16) * 16 if (not ie["encrypted"] and (dh["flags"] & 0x10)) else dh["header_size"]
                        align = 16 if ie["encrypted"] else 1
                        stored_len = -(-dh["stored_csize"] // align) * align
                        fp.seek(ie["off"] + data_base)
                        raw = fp.read(stored_len)
                        hash_in = raw[: min(0x800, len(raw))] if ie["custom"] == 2 else raw[: dh["stored_csize"]]
                        sha_ok = hashlib.sha1(hash_in).hexdigest() == dh["sha1"]
                        lim = pak_core.LIMITS.get(ie["custom"], 0)
                        if not ie["encrypted"] or lim <= 0:
                            data = raw[: dh["usize"]]
                        elif lim >= stored_len:
                            data = pak_core.aes_dec(key, raw)[: dh["usize"]]
                        else:
                            data = (pak_core.aes_dec(key, raw[:lim]) + raw[lim:])[: dh["usize"]]
                    elif ie["method"] == "Zlib":
                        buf = bytearray()
                        raw_for_hash = bytearray()
                        rem = pak_core.LIMITS.get(ie["custom"], 0)
                        for st, en in dh["blocks"]:
                            blen = en - st
                            align = 16 if ie["encrypted"] else 1
                            rlen = -(-blen // align) * align
                            fp.seek(ie["off"] + st)
                            raw = fp.read(rlen)
                            raw_for_hash.extend(raw)
                            if ie["encrypted"] and rem > 0:
                                if rem >= rlen:
                                    chunk = pak_core.aes_dec(key, raw)[:blen]
                                    rem -= rlen
                                else:
                                    chunk = pak_core.aes_dec(key, raw[:rem])[:rem] + raw[rem:blen]
                                    rem = 0
                            else:
                                chunk = raw[:blen]
                            buf.extend(zlib.decompress(chunk))
                        sha_ok = hashlib.sha1(bytes(raw_for_hash)).hexdigest() == dh["sha1"]
                        data = bytes(buf[: dh["usize"]])
                    else:
                        info["skipped_compressed_count"] += 1
                        continue

                    if want_ini:
                        safe_lines = [
                            ln.strip()
                            for ln in data.decode("utf-8", errors="replace").splitlines()
                            if ln.strip() and not any(tok in ln.lower() for tok in ("key", "secret", "password", "token"))
                        ]
                        info["build_ini_metadata"][rel] = safe_lines
                        if only_index_scan:
                            continue

                    out_f = dest_dir / rel
                    out_f.parent.mkdir(parents=True, exist_ok=True)
                    out_f.write_bytes(data)
                    info["extracted_count"] += 1
                    rec = {
                        "relative_path": rel,
                        "size_bytes": len(data),
                        "method": ie["method"],
                        "stored_sha1_verified": sha_ok,
                        "sha256": hashlib.sha256(data).hexdigest(),
                    }
                    info["extracted_records"].append(rec)
                    if not sha_ok:
                        info["failed_count"] += 1
                        failures.append({"file": f"{pak_path.name}!/{rel}", "stage": "pak_sha1_verify", "error": "stored SHA-1 mismatch", "retried": False, "final_status": "failed"})
                    if rl.endswith(".dll") and "protocol" in pathlib.Path(rel).name.lower():
                        info["protocol_dlls"].append({"container": pak_path.name, "relative_path": rel, "local_path": str(out_f)})
                except Exception as exc:
                    info["failed_count"] += 1
                    failures.append({"file": f"{pak_path.name}!/{rel}", "stage": "pak_entry_extract", "error": str(exc), "retried": False, "final_status": "failed"})
                    logger.error(f"Failed unpacking {pak_path.name}!/{rel}: {exc}")
    except Exception as exc:
        info["index_error"] = str(exc)
        logger.info(f"Pak {pak_path.name} index not readable with default key: {exc}")

    return info


def discover_sources(
    input_path: pathlib.Path,
    hotpatch_paks: list[pathlib.Path],
    work_dir: pathlib.Path,
    logger: RunLogger,
    failures: list[dict[str, Any]],
) -> dict[str, Any]:
    """Scan input (directory, APK/ZIP/OBB, standalone file) + optional hotpatch .pak files."""
    discovered: dict[str, Any] = {
        "protocol_dlls": [],
        "protocol_js": [],
        "proto_files": [],
        "pak_files": [],
        "obb_containers": [],
        "obb_base_pak_scans": [],
        "hotpatch_pak_results": [],
        "scanned_entries_count": 0,
    }

    def classify_path(rel: str, extracted_path: pathlib.Path | None, container: str) -> None:
        discovered["scanned_entries_count"] += 1
        rl = rel.lower()
        name = pathlib.Path(rel).name.lower()
        if name.endswith(".dll") and ("protocol" in name or "aki.protocol" in rl):
            discovered["protocol_dlls"].append({"container": container, "relative_path": rel, "local_path": str(extracted_path) if extracted_path else None})
        elif name.endswith(".js") and ("protocol" in name or "netdefine" in name):
            discovered["protocol_js"].append({"container": container, "relative_path": rel, "local_path": str(extracted_path) if extracted_path else None})
        elif name.endswith(".proto"):
            discovered["proto_files"].append({"container": container, "relative_path": rel, "local_path": str(extracted_path) if extracted_path else None})
        elif name.endswith(".pak"):
            discovered["pak_files"].append({"container": container, "relative_path": rel, "local_path": str(extracted_path) if extracted_path else None})

    if input_path.is_dir():
        for p in sorted(input_path.rglob("*")):
            if p.is_file():
                classify_path(str(p.relative_to(input_path)), p, "directory")
    elif input_path.suffix.lower() == ".dll":
        classify_path(input_path.name, input_path, "raw_file")
    elif zipfile.is_zipfile(input_path):
        extract_root = work_dir / "zip_extracted"
        with zipfile.ZipFile(input_path, "r") as zf:
            for info in zf.infolist():
                if info.is_dir():
                    continue
                name_l = info.filename.lower()
                is_interesting = (
                    name_l.endswith(".dll")
                    or name_l.endswith(".proto")
                    or (name_l.endswith(".js") and ("protocol" in name_l or "netdefine" in name_l))
                    or name_l.endswith(".pak")
                    or "obb" in name_l
                )
                local_p: pathlib.Path | None = None
                if is_interesting:
                    try:
                        target = extract_root / info.filename
                        target.parent.mkdir(parents=True, exist_ok=True)
                        with zf.open(info, "r") as src, target.open("wb") as dst:
                            shutil.copyfileobj(src, dst)
                        local_p = target
                    except Exception as exc:
                        failures.append({"file": info.filename, "stage": "zip_extract", "error": str(exc), "retried": False, "final_status": "failed"})
                        logger.error(f"Failed extracting ZIP member {info.filename}: {exc}")
                classify_path(info.filename, local_p, input_path.name)

                if local_p is not None and "obb" in name_l and zipfile.is_zipfile(local_p):
                    discovered["obb_containers"].append({"member": info.filename, "size_bytes": local_p.stat().st_size, "sha256": sha256_file(local_p)})
                    try:
                        with zipfile.ZipFile(local_p, "r") as ozf:
                            for oinfo in ozf.infolist():
                                if oinfo.is_dir():
                                    continue
                                on_l = oinfo.filename.lower()
                                o_local: pathlib.Path | None = None
                                if on_l.endswith(".dll") or on_l.endswith(".proto") or on_l.endswith(".pak") or (
                                    on_l.endswith(".js") and ("protocol" in on_l or "netdefine" in on_l)
                                ):
                                    otarget = work_dir / "obb_extracted" / oinfo.filename
                                    otarget.parent.mkdir(parents=True, exist_ok=True)
                                    with ozf.open(oinfo, "r") as src, otarget.open("wb") as dst:
                                        shutil.copyfileobj(src, dst)
                                    o_local = otarget
                                classify_path(oinfo.filename, o_local, f"{input_path.name}!/{info.filename}")
                                if o_local is not None and on_l.endswith(".pak"):
                                    scan = unpack_kuro_v12_pak(o_local, work_dir / "obb_pak_scan" / o_local.stem, logger, failures, only_index_scan=True)
                                    discovered["obb_base_pak_scans"].append(scan)
                    except Exception as exc:
                        failures.append({"file": info.filename, "stage": "obb_zip_scan", "error": str(exc), "retried": False, "final_status": "failed"})
                        logger.error(f"Failed scanning OBB container {info.filename}: {exc}")
    else:
        classify_path(input_path.name, input_path, "raw_file")

    # Unpack explicitly provided hotpatch .pak files (e.g., official Android pakchunk18-Android_ASTC_P.pak)
    for hpak in hotpatch_paks:
        logger.info(f"Unpacking hotpatch pak: {hpak}")
        res = unpack_kuro_v12_pak(hpak, work_dir / "hotpatch_unpacked" / hpak.stem, logger, failures, only_index_scan=False)
        discovered["hotpatch_pak_results"].append({k: v for k, v in res.items() if k != "protocol_dlls"})
        discovered["protocol_dlls"].extend(res["protocol_dlls"])

    return discovered


def ensure_il_inspector_built(logger: RunLogger) -> tuple[bool, dict[str, Any]]:
    t0 = time.monotonic()
    cmd = ["dotnet", "build", str(IL_INSPECT_CSPROJ), "-c", "Release", "--nologo", "-v:q"]
    logger.info(f"Building ProtocolIlInspect: {' '.join(cmd)}")
    proc = subprocess.run(cmd, cwd=str(REPO_ROOT), capture_output=True, text=True)
    dur = round(time.monotonic() - t0, 3)
    rec = {
        "step": "build_protocol_il_inspect",
        "command": " ".join(cmd),
        "exit_code": proc.returncode,
        "duration_sec": dur,
        "stdout": proc.stdout.strip(),
        "stderr": proc.stderr.strip(),
    }
    if proc.returncode != 0:
        logger.error(f"ProtocolIlInspect build failed (exit {proc.returncode}): {proc.stderr.strip()}")
        return False, rec
    return True, rec


def norm_type_name(full: str) -> str:
    return full.replace("+", ".")


def generate_artifacts_from_il_inspect(
    inspect_data: dict[str, Any],
    proto_out_dir: pathlib.Path,
    reports_dir: pathlib.Path,
    logger: RunLogger,
) -> dict[str, Any]:
    """Generate deterministic proto, schema, enums, tsv, netdef, and wire-evidence ledger from IL inspect output."""
    types = inspect_data["types"]
    msgs = {t["full_name"]: t for t in types if t["kind"] == "message"}
    enums_all = {t["full_name"]: t for t in types if t["kind"] == "enum"}

    oneof_case_enums = {k: v for k, v in enums_all.items() if v.get("is_oneof_case")}
    real_enums = {k: v for k, v in enums_all.items() if not v.get("is_oneof_case")}
    nested_real_enums = {k: v for k, v in real_enums.items() if v.get("is_nested_real_enum")}

    short_to_full: dict[str, list[str]] = collections.defaultdict(list)
    for k in msgs:
        short_to_full[k.rsplit(".", 1)[-1]].append(k)

    def get_ev(name: str) -> list[dict[str, Any]]:
        if name not in enums_all:
            raise ValueError(f"Required message ID enum missing: {name}")
        return enums_all[name]["enum_values"]

    mapped: dict[str, str] = {}
    mapping_method = collections.Counter()
    for x in get_ev("Aki.Protocol.EMessageId"):
        direct = "Aki.Protocol." + x["name"]
        if direct in msgs:
            mapped[str(x["value"])] = direct
            mapping_method["direct"] += 1
        else:
            cands = short_to_full.get(x["name"], [])
            if len(cands) != 1:
                raise ValueError(f"Unresolved EMessageId {x}: candidates={cands}")
            mapped[str(x["value"])] = cands[0]
            mapping_method["unique_subnamespace_short_name"] += 1

    kinds = {
        "Request": get_ev("Aki.Protocol.ERequestMessageId"),
        "Response": get_ev("Aki.Protocol.EResponseMessageId"),
        "Notify": get_ev("Aki.Protocol.ENotifyMessageId"),
        "Push": get_ev("Aki.Protocol.EPushMessageId"),
    }
    kind_by_id: dict[str, tuple[str, str]] = {}
    for kname, vals in kinds.items():
        for x in vals:
            sid = str(x["value"])
            if sid in kind_by_id:
                raise ValueError(f"Kind enum collision on MsgID {sid}")
            kind_by_id[sid] = (kname, x["name"])

    def resolve_field_type(clr: str, il_proto: str | None) -> tuple[str, str, str | None]:
        if clr in CLR_TO_FALLBACK_PROTO:
            if il_proto in ("int32", "sint32", "sfixed32", "int64", "sint64", "sfixed64", "uint32", "fixed32", "uint64", "fixed64", "float", "double", "bool", "string", "bytes"):
                return il_proto, "scalar", None
            return CLR_TO_FALLBACK_PROTO[clr], "scalar", None
        if clr in real_enums:
            return norm_type_name(clr).rsplit(".", 1)[-1], "enum", "." + norm_type_name(clr)
        if clr in msgs:
            return norm_type_name(clr).rsplit(".", 1)[-1], "message", "." + norm_type_name(clr)
        raise ValueError(f"Unresolved field CLR type: {clr}")

    schema_types: dict[str, Any] = {}
    oneofs: dict[str, dict[str, list[str]]] = {}
    wire_ledger_counts = collections.Counter()
    unresolved_wire_fields: list[dict[str, Any]] = []
    il_corrected_fields: list[dict[str, Any]] = []
    optional_count = 0
    packed_counts = collections.Counter()

    for full in sorted(msgs):
        m = msgs[full]
        one: dict[str, list[str]] = {}
        prefix = full + "+"
        for en, ev in oneof_case_enums.items():
            if en.startswith(prefix) and en.endswith("OneofCase"):
                oname = en[len(prefix) : -len("OneofCase")]
                one[oname] = [x["name"] for x in ev["enum_values"] if x["name"] != "None"]

        fmap: dict[int, dict[str, Any]] = {}
        for f in m["fields"]:
            il_pt = f.get("il_proto_type")
            wstatus = f.get("wire_evidence_status", "clr_only_unresolved")
            val_clr = f["value_clr_type"]

            if f["map"]:
                il_kt = f.get("il_map_key_type")
                kt, kk, _ = resolve_field_type(f["key_clr_type"], il_kt)
                if kk != "scalar":
                    raise ValueError(f"Non-scalar map key in {full}.{f['name']}: {f['key_clr_type']}")
                vt, vk, vr = resolve_field_type(val_clr, il_pt)
                fo: dict[str, Any] = {
                    "name": f["name"],
                    "id": f["number"],
                    "type": vt,
                    "rule": None,
                    "map": True,
                    "keyType": kt,
                    "kind": vk,
                    "ref": vr,
                    "declared_clr_type": f"Map<{f['key_clr_type']},{val_clr}>",
                    "wire_evidence_status": wstatus,
                }
                if f["key_clr_type"] in AMBIGUOUS_CLR_INTS and il_kt and il_kt != CLR_TO_FALLBACK_PROTO[f["key_clr_type"]]:
                    il_corrected_fields.append(
                        {"type": "." + norm_type_name(full), "field": f["name"] + " (map key)", "tag": f["number"], "clr_default": CLR_TO_FALLBACK_PROTO[f["key_clr_type"]], "il_confirmed_type": il_kt}
                    )
                if val_clr in AMBIGUOUS_CLR_INTS and il_pt and il_pt != CLR_TO_FALLBACK_PROTO[val_clr]:
                    il_corrected_fields.append(
                        {"type": "." + norm_type_name(full), "field": f["name"] + " (map value)", "tag": f["number"], "clr_default": CLR_TO_FALLBACK_PROTO[val_clr], "il_confirmed_type": il_pt}
                    )
            else:
                vt, vk, vr = resolve_field_type(val_clr, il_pt)
                fo = {
                    "name": f["name"],
                    "id": f["number"],
                    "type": vt,
                    "rule": "repeated" if f["repeated"] else None,
                    "map": False,
                    "keyType": None,
                    "kind": vk,
                    "ref": vr,
                    "declared_clr_type": val_clr,
                    "wire_evidence_status": wstatus,
                }
                if f.get("optional_has_property"):
                    fo["optional"] = True
                    optional_count += 1
                if f.get("il_packed") is not None:
                    fo["packed"] = f["il_packed"]
                    packed_counts[str(f["il_packed"]).lower()] += 1
                if val_clr in AMBIGUOUS_CLR_INTS and il_pt and il_pt != CLR_TO_FALLBACK_PROTO[val_clr]:
                    il_corrected_fields.append(
                        {"type": "." + norm_type_name(full), "field": f["name"], "tag": f["number"], "clr_default": CLR_TO_FALLBACK_PROTO[val_clr], "il_confirmed_type": il_pt}
                    )

            for oname, members in one.items():
                if f["name"] in members:
                    fo["oneof"] = oname

            wire_ledger_counts[wstatus] += 1
            if wstatus != "il_confirmed" and (val_clr in AMBIGUOUS_CLR_INTS or (f["map"] and f.get("key_clr_type") in AMBIGUOUS_CLR_INTS)):
                unresolved_wire_fields.append(
                    {"type": "." + norm_type_name(full), "field": f["name"], "tag": f["number"], "declared_clr_type": fo["declared_clr_type"], "status": wstatus}
                )
            fmap[f["number"]] = fo

        key = "." + norm_type_name(full)
        schema_types[key] = {
            "name": norm_type_name(full).rsplit(".", 1)[-1],
            "namespace": m["namespace_name"],
            "clr_name": full,
            "fields": [fmap[n] for n in sorted(fmap)],
        }
        if one:
            oneofs[key] = one

    schema_enums = {
        "." + norm_type_name(k): {x["name"]: x["value"] for x in v["enum_values"]}
        for k, v in sorted(real_enums.items())
    }

    schema = {
        "messages": {k: "." + norm_type_name(v) for k, v in sorted(mapped.items(), key=lambda kv: int(kv[0]))},
        "types": schema_types,
        "enums": schema_enums,
        "oneofs": oneofs,
        "meta": {
            "schema": "wuwa_protocol_schema_rerun.v1",
            "executor": "Antigravity",
            "generator": TOOL_VERSION,
            "source_assembly": inspect_data["assembly"],
            "source_assembly_sha256": inspect_data["sha256"],
            "message_id_to_class": dict(mapping_method),
            "real_enums_total": len(schema_enums),
            "nested_real_enums_recovered": sorted(nested_real_enums.keys()),
            "oneof_groups": sum(len(v) for v in oneofs.values()),
            "optional_fields": optional_count,
            "packed_flags": dict(packed_counts),
            "wire_evidence_counts": dict(wire_ledger_counts),
        },
    }

    proto_out_dir.mkdir(parents=True, exist_ok=True)
    write_json(proto_out_dir / "protocol_schema.json", schema, compact=True)
    write_json(
        proto_out_dir / "protocol_enums.json",
        {
            "enums": schema_enums,
            "nested_real_enums": sorted(nested_real_enums.keys()),
            "oneof_case_helpers": sorted(oneof_case_enums.keys()),
        },
        compact=True,
    )

    nested_by_parent: dict[str, list[tuple[str, dict[str, int]]]] = collections.defaultdict(list)
    for k, v in sorted(nested_real_enums.items()):
        parent_full = k.split("+", 1)[0]
        ename = k.rsplit("+", 1)[-1]
        nested_by_parent[parent_full].append((ename, {x["name"]: x["value"] for x in v["enum_values"]}))

    def proto_type(fo: dict[str, Any]) -> str:
        return fo["type"] if fo["kind"] == "scalar" else fo["ref"]

    def field_line(fo: dict[str, Any]) -> str:
        if fo["map"]:
            return f"map<{fo['keyType']}, {proto_type(fo)}> {fo['name']} = {fo['id']};"
        lab = "repeated " if fo["rule"] == "repeated" else ("optional " if fo.get("optional") and "oneof" not in fo else "")
        opts = ""
        if fo["rule"] == "repeated" and "packed" in fo:
            opts = f" [packed = {'true' if fo['packed'] else 'false'}]"
        return f"{lab}{proto_type(fo)} {fo['name']} = {fo['id']}{opts};"

    lines = [
        "// Generated by scripts/protocol_extraction_4_0/extract.py (Executor: Antigravity).",
        'syntax = "proto3";',
        "package Aki.Protocol;",
        "",
    ]

    def emit_enum(ename: str, vals: dict[str, int], indent: str = "") -> None:
        lines.append(f"{indent}enum {ename} {{")
        if 0 not in vals.values():
            lines.append(f"{indent}  {ename}_UNSPECIFIED = 0;")
        for n, v in sorted(vals.items(), key=lambda kv: (kv[1] != 0, kv[1], kv[0])):
            lines.append(f"{indent}  {ename}_{n} = {v};")
        lines.extend([f"{indent}}}", ""])

    for k, v in sorted(real_enums.items()):
        if not v.get("is_nested_real_enum") and k.count(".") == 2:
            emit_enum(k.rsplit(".", 1)[-1], {x["name"]: x["value"] for x in v["enum_values"]})

    def emit_message(full: str, indent: str = "") -> None:
        skey = "." + norm_type_name(full)
        t = schema_types[skey]
        lines.append(f"{indent}message {t['name']} {{")
        for nename, nvals in nested_by_parent.get(full, []):
            emit_enum(nename, nvals, indent + "  ")
        grouped: dict[str, list[dict[str, Any]]] = {}
        for fo in t["fields"]:
            if "oneof" in fo:
                grouped.setdefault(fo["oneof"], []).append(fo)
        for fo in t["fields"]:
            if "oneof" not in fo:
                lines.append(indent + "  " + field_line(fo))
        for on, members in grouped.items():
            lines.append(f"{indent}  oneof {on} {{")
            for fo in members:
                lines.append(indent + "    " + field_line(fo))
            lines.append(f"{indent}  }}")
        lines.extend([f"{indent}}}", ""])

    for full in sorted(k for k in msgs if k.count(".") == 2):
        emit_message(full)
    for w in WRAPPERS:
        items = sorted(k for k in msgs if k.startswith("Aki.Protocol." + w + "."))
        if not items:
            continue
        lines.append(f"message {w} {{")
        for k, v in sorted(real_enums.items()):
            if not v.get("is_nested_real_enum") and k.startswith("Aki.Protocol." + w + "."):
                emit_enum(k.rsplit(".", 1)[-1], {x["name"]: x["value"] for x in v["enum_values"]}, "  ")
        for full in items:
            emit_message(full, "  ")
        lines.extend(["}", ""])

    (proto_out_dir / "protocol_final.proto").write_text("\n".join(lines), encoding="utf-8", newline="\n")

    tsv_lines = ["MsgID\tKind\tMessage\tFieldCount\tOneofCount"]
    for k, full in sorted(mapped.items(), key=lambda kv: int(kv[0])):
        t = schema_types["." + norm_type_name(full)]
        tsv_lines.append(f"{k}\t{kind_by_id[k][0]}\t{full}\t{len(t['fields'])}\t{len(oneofs.get('.' + norm_type_name(full), {}))}")
    (proto_out_dir / "protocol_final.tsv").write_text("\n".join(tsv_lines) + "\n", encoding="utf-8", newline="\n")

    req = sorted(kinds["Request"], key=lambda x: x["value"])
    rsp = sorted(kinds["Response"], key=lambda x: x["value"])
    rq = {x["name"][:-7]: x["value"] for x in req}
    rs = {x["name"][:-8]: x["value"] for x in rsp}
    req_sorted = sorted(rq, key=lambda s: rq[s])
    netdef = {
        "protoVersion": None,
        "configVersion": None,
        "protoMd5": hashlib.md5((proto_out_dir / "protocol_final.proto").read_bytes()).hexdigest(),
        "configMd5": None,
        "requestIds": [rq[s] for s in req_sorted],
        "responseIds": [rs[s] for s in req_sorted],
        "notifyIds": sorted(x["value"] for x in kinds["Notify"]),
        "pushIds": sorted(x["value"] for x in kinds["Push"]),
        "kindById": {k: kind_by_id[k][0] for k in sorted(kind_by_id, key=int)},
        "meta": {"executor": "Antigravity", "source": inspect_data["assembly"], "sha256": inspect_data["sha256"]},
    }
    write_json(proto_out_dir / "netdef.json", netdef, compact=True)

    ledger = {
        "schema": "wuwa_r4_00b_wire_evidence_ledger.v1",
        "executor": "Antigravity",
        "summary": {
            "total_fields": sum(wire_ledger_counts.values()),
            "by_wire_evidence_status": dict(wire_ledger_counts),
            "optional_fields": optional_count,
            "packed_flags": dict(packed_counts),
            "il_corrected_nondefault_int_fields_count": len(il_corrected_fields),
            "unresolved_ambiguous_int_fields_count": len(unresolved_wire_fields),
            "nested_real_enums_recovered": sorted(nested_real_enums.keys()),
        },
        "il_corrected_nondefault_int_fields": il_corrected_fields,
        "unresolved_ambiguous_int_fields": unresolved_wire_fields,
    }
    write_json(reports_dir / "field_wire_evidence_ledger.json", ledger)
    logger.info(
        f"Generated rerun artifacts: messages={len(mapped)} types={len(schema_types)} "
        f"real_enums={len(schema_enums)} (nested_real={len(nested_real_enums)}) "
        f"wire_status={dict(wire_ledger_counts)} il_corrected={len(il_corrected_fields)} "
        f"optional={optional_count} packed={dict(packed_counts)}"
    )
    return {
        "messages": len(mapped),
        "types": len(schema_types),
        "real_enums": len(schema_enums),
        "nested_real_enums_recovered": sorted(nested_real_enums.keys()),
        "oneof_groups": sum(len(v) for v in oneofs.values()),
        "optional_fields": optional_count,
        "packed_flags": dict(packed_counts),
        "wire_evidence_counts": dict(wire_ledger_counts),
        "il_corrected_count": len(il_corrected_fields),
        "unresolved_ambiguous_int_count": len(unresolved_wire_fields),
    }


def main() -> int:
    ap = argparse.ArgumentParser(description="R4-00B reproducible 4.0 LIVE protocol extraction pipeline")
    ap.add_argument("--config", help="Optional JSON config file (CLI flags override config values)")
    ap.add_argument("--input", dest="input_path", help="Path to user/official Android APK/XAPK/ZIP/DLL/directory")
    ap.add_argument("--hotpatch-pak", action="append", default=[], help="Optional official Android hotpatch .pak (e.g., pakchunk18-Android_ASTC_P.pak)")
    ap.add_argument("--hotpatch-note", default="unknown", help="Optional provenance note for supplied hotpatch pak(s)")
    ap.add_argument("--out-dir", dest="output_dir", help="Output directory (default: ProtocolData/extraction_4_0_rerun)")
    ap.add_argument("--log-dir", dest="log_dir", help="Log directory (default: logs/protocol_extraction_4_0)")
    ap.add_argument("--provided-at-utc", dest="provided_at_utc", default="unknown")
    ap.add_argument("--channel-note", dest="channel_note", default="unknown")
    ap.add_argument("--candidate-schema", dest="candidate_baseline_schema", default="ProtocolData/candidate_4_0/protocol_schema.json")
    ap.add_argument("--same-platform", dest="same_platform_as_candidate", action="store_true")
    ap.add_argument("--allow-overwrite", action="store_true", help="Allow overwriting an existing non-empty output directory")
    args = ap.parse_args()

    cfg: dict[str, Any] = {}
    if args.config:
        cfg = json.loads(pathlib.Path(args.config).read_text(encoding="utf-8"))

    input_str = args.input_path or cfg.get("input_path")
    hotpatch_strs = list(args.hotpatch_pak) or list(cfg.get("hotpatch_paks") or [])
    out_str = args.output_dir or cfg.get("output_dir") or "ProtocolData/extraction_4_0_rerun"
    log_str = args.log_dir or cfg.get("log_dir") or "logs/protocol_extraction_4_0"
    provided_at = args.provided_at_utc if args.provided_at_utc != "unknown" else cfg.get("provided_at_utc", "unknown")
    channel_note = args.channel_note if args.channel_note != "unknown" else cfg.get("channel_note", "unknown")
    cand_schema_str = args.candidate_baseline_schema or cfg.get("candidate_baseline_schema") or "ProtocolData/candidate_4_0/protocol_schema.json"
    same_plat = bool(args.same_platform_as_candidate or cfg.get("same_platform_as_candidate", False))
    allow_overwrite = bool(args.allow_overwrite or cfg.get("allow_overwrite", False))

    if not input_str:
        print("ERROR: --input (or config.input_path) is required.", file=sys.stderr)
        return 2

    input_path = pathlib.Path(input_str)
    if not input_path.exists():
        print(f"ERROR: Input path does not exist: {input_path}", file=sys.stderr)
        return 2
    hotpatch_paks = [pathlib.Path(p) for p in hotpatch_strs]
    for hp in hotpatch_paks:
        if not hp.exists():
            print(f"ERROR: Hotpatch pak does not exist: {hp}", file=sys.stderr)
            return 2

    out_dir = pathlib.Path(out_str)
    if not out_dir.is_absolute():
        out_dir = REPO_ROOT / out_dir
    log_dir = pathlib.Path(log_str)
    if not log_dir.is_absolute():
        log_dir = REPO_ROOT / log_dir

    cand_dir = (REPO_ROOT / "ProtocolData/candidate_4_0").resolve()
    if out_dir.resolve() == cand_dir or cand_dir in out_dir.resolve().parents:
        print("ERROR: Refusing to write inside protected baseline directory ProtocolData/candidate_4_0.", file=sys.stderr)
        return 3

    if out_dir.exists() and any(out_dir.iterdir()) and not allow_overwrite:
        print(f"ERROR: Output directory already exists and is non-empty: {out_dir}. Pass --allow-overwrite or choose a new --out-dir.", file=sys.stderr)
        return 4

    out_dir.mkdir(parents=True, exist_ok=True)
    logger = RunLogger(log_dir)
    failures: list[dict[str, Any]] = []
    steps_log: list[dict[str, Any]] = []

    t_start = time.monotonic()
    logger.info(f"Starting R4-00B extraction ({TOOL_VERSION}, Executor: Antigravity)")
    logger.info(f"Input: {input_path.resolve()} | HotpatchPaks: {[str(p) for p in hotpatch_paks]} | Out: {out_dir}")

    env_info = capture_environment(log_dir)

    # Stage 1: Register source input(s)
    t1 = time.monotonic()
    source_manifest = apk_inspector.inspect_input_package(input_path, provided_at, channel_note)
    source_manifest["hotpatch_inputs"] = [
        {
            "filename": hp.name,
            "size_bytes": hp.stat().st_size,
            "digests": apk_inspector.compute_digests(hp),
            "note": args.hotpatch_note,
        }
        for hp in hotpatch_paks
    ]
    source_manifest["environment_summary"] = {
        "os": env_info["os"],
        "machine": env_info["machine"],
        "python": env_info["python"],
        "tool": TOOL_VERSION,
    }
    write_json(out_dir / "source_manifest.json", source_manifest)
    steps_log.append({"step": "source_registration", "exit_code": 0, "duration_sec": round(time.monotonic() - t1, 3)})
    logger.info(
        f"Registered input: file={source_manifest['input']['original_filename']} "
        f"pkg={source_manifest['package_metadata']['package_name']} "
        f"ver={source_manifest['package_metadata']['version_name']} ({source_manifest['package_metadata']['version_code']}) "
        f"certs={len(source_manifest['package_metadata']['signing_certificates'])}"
    )

    # Stage 2: Discover protocol sources
    t2 = time.monotonic()
    extraction_status = "NO_PROTOCOL_SOURCE_IN_PACKAGE"
    gen_stats: dict[str, Any] | None = None
    diff_summary: dict[str, Any] | None = None

    with tempfile.TemporaryDirectory(prefix="wuwa_r4_00b_") as tmp:
        work_dir = pathlib.Path(tmp)
        discovered = discover_sources(input_path, hotpatch_paks, work_dir, logger, failures)
        steps_log.append(
            {
                "step": "discover_protocol_sources",
                "exit_code": 0,
                "duration_sec": round(time.monotonic() - t2, 3),
                "found": {
                    "scanned_entries_count": discovered["scanned_entries_count"],
                    "protocol_dlls": len(discovered["protocol_dlls"]),
                    "protocol_js": len(discovered["protocol_js"]),
                    "proto_files": len(discovered["proto_files"]),
                    "pak_files": len(discovered["pak_files"]),
                    "obb_base_paks_scanned": len(discovered["obb_base_pak_scans"]),
                    "hotpatch_paks_unpacked": len(discovered["hotpatch_pak_results"]),
                },
            }
        )
        logger.info(
            f"Discovery complete: scanned={discovered['scanned_entries_count']} "
            f"dlls={len(discovered['protocol_dlls'])} js={len(discovered['protocol_js'])} "
            f"obb_paks_scanned={len(discovered['obb_base_pak_scans'])} hotpatch_paks={len(discovered['hotpatch_pak_results'])}"
        )

        # Stage 3: Run IL + metadata inspector on discovered protocol DLL
        if discovered["protocol_dlls"]:
            ok_build, build_rec = ensure_il_inspector_built(logger)
            steps_log.append(build_rec)
            if ok_build:
                dll_entry = discovered["protocol_dlls"][0]
                dll_local = pathlib.Path(dll_entry["local_path"])
                inspect_tmp = work_dir / "protocol_il_inspect.json"
                t3 = time.monotonic()
                cmd = ["dotnet", str(IL_INSPECT_DLL), str(dll_local), str(inspect_tmp)]
                proc = subprocess.run(cmd, cwd=str(REPO_ROOT), capture_output=True, text=True)
                steps_log.append(
                    {
                        "step": "protocol_il_inspect",
                        "command": f"dotnet ProtocolIlInspect.dll <{dll_entry['relative_path']}> protocol_il_inspect.json",
                        "exit_code": proc.returncode,
                        "duration_sec": round(time.monotonic() - t3, 3),
                        "stdout": proc.stdout.strip(),
                        "stderr": proc.stderr.strip(),
                    }
                )
                if proc.returncode == 0 and inspect_tmp.exists():
                    inspect_data = json.loads(inspect_tmp.read_text(encoding="utf-8"))
                    write_json_gz(out_dir / "raw_metadata/protocol_il_inspect.json.gz", inspect_data)
                    gen_stats = generate_artifacts_from_il_inspect(
                        inspect_data, out_dir / "proto", out_dir / "reports", logger
                    )
                    extraction_status = "EXTRACTED_FROM_DLL_IL"

                    cand_path = pathlib.Path(cand_schema_str)
                    if not cand_path.is_absolute():
                        cand_path = REPO_ROOT / cand_path
                    if cand_path.exists():
                        old_s = json.loads(cand_path.read_text(encoding="utf-8"))
                        new_s = json.loads((out_dir / "proto/protocol_schema.json").read_text(encoding="utf-8"))
                        diff_res = diff_candidate.diff_schemas(
                            old_s, new_s, source_is_different_platform_or_version=not same_plat
                        )
                        write_json(out_dir / "reports/diff_vs_candidate_4_0.json", diff_res)
                        diff_summary = diff_res["summary"]
                        logger.info(f"Candidate diff complete: {json.dumps(diff_summary['by_category'])}")
                else:
                    failures.append(
                        {
                            "file": dll_entry["relative_path"],
                            "stage": "protocol_il_inspect",
                            "error": proc.stderr.strip() or f"exit_code={proc.returncode}",
                            "retried": False,
                            "final_status": "failed",
                        }
                    )
                    logger.error(f"ProtocolIlInspect failed on {dll_entry['relative_path']}")
                    extraction_status = "FAILED"

    # Stage 4: Write extraction_manifest.json and file_hashes.json
    extraction_manifest = {
        "schema": "wuwa_r4_00b_extraction_manifest.v1",
        "executor": "Antigravity",
        "tool": TOOL_VERSION,
        "status": extraction_status,
        "total_duration_sec": round(time.monotonic() - t_start, 3),
        "discovered": {
            "scanned_entries_count": discovered["scanned_entries_count"],
            "protocol_dlls": [{k: v for k, v in x.items() if k != "local_path"} for x in discovered["protocol_dlls"]],
            "protocol_js": [{k: v for k, v in x.items() if k != "local_path"} for x in discovered["protocol_js"]],
            "proto_files": [{k: v for k, v in x.items() if k != "local_path"} for x in discovered["proto_files"]],
            "pak_files": [{k: v for k, v in x.items() if k != "local_path"} for x in discovered["pak_files"]],
            "obb_containers": discovered["obb_containers"],
            "obb_base_pak_scans": discovered["obb_base_pak_scans"],
            "hotpatch_pak_results": discovered["hotpatch_pak_results"],
        },
        "generation_stats": gen_stats,
        "candidate_diff_summary": diff_summary,
        "steps": steps_log,
        "failures": failures,
        "non_deterministic_fields_note": "duration_sec and log timestamps vary across runs; proto/, raw_metadata/protocol_il_inspect.json.gz, and reports/ outputs are deterministic.",
    }
    write_json(out_dir / "extraction_manifest.json", extraction_manifest)

    hashes: dict[str, dict[str, Any]] = {}
    for p in sorted(out_dir.rglob("*")):
        if p.is_file() and p.name != "file_hashes.json":
            rel = str(p.relative_to(out_dir))
            hashes[rel] = {"size_bytes": p.stat().st_size, "sha256": sha256_file(p)}
    write_json(out_dir / "file_hashes.json", {"schema": "wuwa_r4_00b_file_hashes.v1", "executor": "Antigravity", "files": hashes})

    logger.info(f"Finished R4-00B run: status={extraction_status} failures={len(failures)} output_files={len(hashes)}")
    logger.flush()
    return 0 if not failures else 1


if __name__ == "__main__":
    raise SystemExit(main())
