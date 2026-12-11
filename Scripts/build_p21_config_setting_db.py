#!/usr/bin/env python3
"""
Import active non-SEND Pinnacle21 XML validation configurations (from Pinnacle21/configs/config.json)
and Define-XML 2.1.0 Terminology into PatChes/Assets/cdisc_setting.db using semantic element-pool
deduplication and chunked zlib compression.

Tables created/replaced in cdisc_setting.db:
  - p21_namespace(id PRIMARY KEY, prefix, uri UNIQUE)
  - p21_engine(id PRIMARY KEY, name UNIQUE, version, agency, sort_order)
  - p21_config_file(id PRIMARY KEY, version, file_name, root_tag, root_attrs_json, ns_decls_json, manifest_z)
  - p21_engine_config(engine_id, config_file_id, sort_order, PRIMARY KEY(engine_id, config_file_id))
  - p21_pool_chunk(pool, chunk_id, data_z, PRIMARY KEY(pool, chunk_id))

Includes a mandatory lossless round-trip verification comparing every reconstructed XML tree
(tag namespace URIs, attribute namespace URIs & values, element order, text) against the source file.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import sqlite3
import sys
import xml.etree.ElementTree as ET
import zlib
from pathlib import Path

CHUNK_SIZE = 512
DEFINE_TERMINOLOGY_VERSION = "data/CDISC/Define-XML/2.1.0"
DEFINE_TERMINOLOGY_FILE = "Define-XML Terminology.odm.xml"


def split_qname(qname: str) -> tuple[str, str]:
    if qname.startswith("{"):
        uri, local = qname[1:].split("}", 1)
        return uri, local
    return "", qname


class NamespaceTable:
    def __init__(self) -> None:
        self.uri_to_id: dict[str, int] = {"": 0}
        self.id_to_uri: dict[int, str] = {0: ""}
        self.id_to_prefix: dict[int, str] = {0: ""}
        # Pre-seed XML standard namespace
        self.register("xml", "http://www.w3.org/XML/1998/namespace")

    def register(self, prefix: str, uri: str) -> int:
        if not uri:
            return 0
        existing = self.uri_to_id.get(uri)
        if existing is not None:
            if not self.id_to_prefix[existing] and prefix:
                self.id_to_prefix[existing] = prefix
            return existing
        nid = len(self.uri_to_id)
        self.uri_to_id[uri] = nid
        self.id_to_uri[nid] = uri
        self.id_to_prefix[nid] = prefix
        return nid

    def encode_name(self, qname: str) -> str:
        uri, local = split_qname(qname)
        if not uri:
            return local
        nid = self.register("", uri)
        return f"{nid}:{local}"

    def decode_name(self, encoded: str) -> str:
        if ":" in encoded:
            nid_s, local = encoded.split(":", 1)
            uri = self.id_to_uri[int(nid_s)]
            return f"{{{uri}}}{local}" if uri else local
        return encoded


class Pool:
    def __init__(self) -> None:
        self._by_hash: dict[bytes, int] = {}
        self.items: list[bytes] = []

    def intern(self, obj: object) -> int:
        raw = json.dumps(obj, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
        digest = hashlib.blake2b(raw, digest_size=16).digest()
        existing = self._by_hash.get(digest)
        if existing is not None:
            # Verify no hash collision
            if self.items[existing] == raw:
                return existing
            # Linear fallback if collision ever occurs
            for idx, existing_raw in enumerate(self.items):
                if existing_raw == raw:
                    return idx
        idx = len(self.items)
        self._by_hash[digest] = idx
        self.items.append(raw)
        return idx


def encode_elem(elem: ET.Element, ns: NamespaceTable, omit_attr: str | None = None) -> list:
    tag = ns.encode_name(elem.tag)
    attrs: dict[str, str] = {}
    for k, v in sorted(elem.attrib.items()):
        if omit_attr is not None and k == omit_attr:
            continue
        attrs[ns.encode_name(k)] = v
    text = (elem.text or "").strip()
    children = [encode_elem(child, ns) for child in elem]
    if children:
        if text:
            return [tag, attrs, children, text]
        return [tag, attrs, children]
    if text:
        return [tag, attrs, text]
    return [tag, attrs]


def decode_elem(node: list, ns: NamespaceTable) -> ET.Element:
    tag = ns.decode_name(node[0])
    attrs = {ns.decode_name(k): v for k, v in node[1].items()}
    elem = ET.Element(tag, attrs)
    if len(node) == 3:
        if isinstance(node[2], str):
            elem.text = node[2]
        else:
            for ch in node[2]:
                elem.append(decode_elem(ch, ns))
    elif len(node) == 4:
        for ch in node[2]:
            elem.append(decode_elem(ch, ns))
        elem.text = node[3]
    return elem


def extract_ns_decls(xml_path: Path, ns: NamespaceTable) -> list[list]:
    decls: list[list] = []
    seen: set[tuple[str, str]] = set()
    for event, data in ET.iterparse(xml_path, events=("start-ns",)):
        prefix, uri = data
        nid = ns.register(prefix, uri)
        key = (prefix, uri)
        if key not in seen:
            seen.add(key)
            decls.append([prefix, nid])
    return decls


def pack_xml_file(
    xml_path: Path,
    ns: NamespaceTable,
    pools: dict[str, Pool],
) -> tuple[str, str, str, bytes]:
    ns_decls = extract_ns_decls(xml_path, ns)
    root = ET.parse(xml_path).getroot()
    root_tag = ns.encode_name(root.tag)
    root_attrs = {ns.encode_name(k): v for k, v in sorted(root.attrib.items())}

    studies = []
    for study in root:
        study_tag = ns.encode_name(study.tag)
        study_attrs = {ns.encode_name(k): v for k, v in sorted(study.attrib.items())}
        study_children = []
        for sc in study:
            _, local = split_qname(sc.tag)
            if local != "MetaDataVersion":
                study_children.append(["node", encode_elem(sc, ns)])
                continue

            mdv_tag = ns.encode_name(sc.tag)
            mdv_attrs = {ns.encode_name(k): v for k, v in sorted(sc.attrib.items())}
            items: list[int] = []
            igs: list[int] = []
            others: list[int] = []
            rules_sections: list[dict] = []
            # Record exact child ordering as runs:
            # ["i", count], ["g", count], ["o", count], ["r", section_idx]
            order_runs: list[list] = []

            def push_run(kind: str) -> None:
                if order_runs and order_runs[-1][0] == kind:
                    order_runs[-1][1] += 1
                else:
                    order_runs.append([kind, 1])

            for mc in sc:
                _, mlocal = split_qname(mc.tag)
                if mlocal == "ItemDef":
                    items.append(pools["itemdef"].intern(encode_elem(mc, ns)))
                    push_run("i")
                elif mlocal == "ItemGroupDef":
                    meta_children = []
                    item_refs: list[int] = []
                    rule_refs: list[int] = []
                    ig_runs: list[list] = []

                    def push_ig_run(kind: str) -> None:
                        if ig_runs and ig_runs[-1][0] == kind:
                            ig_runs[-1][1] += 1
                        else:
                            ig_runs.append([kind, 1])

                    seq = 1
                    for sub in mc:
                        _, slocal = split_qname(sub.tag)
                        if slocal == "ItemRef":
                            # Omit sequential OrderNumber (99%+ of ItemRefs) to triple dedup ratio
                            order_val = sub.attrib.get("OrderNumber")
                            omit = "OrderNumber" if order_val == str(seq) else None
                            item_refs.append(pools["itemref"].intern(encode_elem(sub, ns, omit_attr=omit)))
                            push_ig_run("ir")
                            seq += 1
                        elif slocal == "ValidationRuleRef":
                            rule_refs.append(pools["ruleref"].intern(encode_elem(sub, ns)))
                            push_ig_run("rr")
                        else:
                            meta_children.append(encode_elem(sub, ns))
                            push_ig_run("mc")

                    ig_meta = [
                        ns.encode_name(mc.tag),
                        {ns.encode_name(k): v for k, v in sorted(mc.attrib.items())},
                        meta_children,
                    ]
                    meta_id = pools["ig_meta"].intern(ig_meta)
                    ir_list_id = pools["itemref_list"].intern(item_refs)
                    rr_list_id = pools["ruleref_list"].intern(rule_refs)
                    # Store ig_runs only if non-canonical (canonical is mc*, ir*, rr*)
                    canonical_runs = []
                    if meta_children:
                        canonical_runs.append(["mc", len(meta_children)])
                    if item_refs:
                        canonical_runs.append(["ir", len(item_refs)])
                    if rule_refs:
                        canonical_runs.append(["rr", len(rule_refs)])
                    ig_entry = (
                        [meta_id, ir_list_id, rr_list_id]
                        if ig_runs == canonical_runs
                        else [meta_id, ir_list_id, rr_list_id, ig_runs]
                    )
                    igs.append(pools["ig"].intern(ig_entry))
                    push_run("g")
                elif mlocal == "ValidationRules":
                    r_ids = [pools["rule"].intern(encode_elem(r, ns)) for r in mc]
                    sec_idx = len(rules_sections)
                    rules_sections.append(
                        {
                            "t": ns.encode_name(mc.tag),
                            "a": {ns.encode_name(k): v for k, v in sorted(mc.attrib.items())},
                            "ids": r_ids,
                        }
                    )
                    order_runs.append(["r", sec_idx])
                else:
                    others.append(pools["other"].intern(encode_elem(mc, ns)))
                    push_run("o")

            study_children.append(
                [
                    "mdv",
                    {
                        "t": mdv_tag,
                        "a": mdv_attrs,
                        "i": items,
                        "g": igs,
                        "o": others,
                        "r": rules_sections,
                        "seq": order_runs,
                    },
                ]
            )

        studies.append({"t": study_tag, "a": study_attrs, "c": study_children})

    manifest_bytes = json.dumps(studies, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    return (
        root_tag,
        json.dumps(root_attrs, ensure_ascii=False, separators=(",", ":")),
        json.dumps(ns_decls, ensure_ascii=False, separators=(",", ":")),
        zlib.compress(manifest_bytes, 9),
    )


def reconstruct_xml_from_db(
    conn: sqlite3.Connection,
    version: str,
    file_name: str,
    ns: NamespaceTable,
    pool_cache: dict[str, list[object]],
) -> ET.Element:
    row = conn.execute(
        "SELECT root_tag, root_attrs_json, manifest_z FROM p21_config_file WHERE version = ? AND file_name = ?",
        (version, file_name),
    ).fetchone()
    if row is None:
        raise KeyError(f"Missing {version}/{file_name} in DB")

    root_tag, root_attrs_json, manifest_z = row
    root_attrs = {ns.decode_name(k): v for k, v in json.loads(root_attrs_json).items()}
    root = ET.Element(ns.decode_name(root_tag), root_attrs)
    studies = json.loads(zlib.decompress(manifest_z).decode("utf-8"))

    for study in studies:
        st_elem = ET.SubElement(
            root,
            ns.decode_name(study["t"]),
            {ns.decode_name(k): v for k, v in study["a"].items()},
        )
        for kind, payload in study["c"]:
            if kind == "node":
                st_elem.append(decode_elem(payload, ns))
                continue

            mdv = ET.SubElement(
                st_elem,
                ns.decode_name(payload["t"]),
                {ns.decode_name(k): v for k, v in payload["a"].items()},
            )
            i_idx = g_idx = o_idx = 0
            items = payload["i"]
            igs = payload["g"]
            others = payload["o"]
            rules_sections = payload["r"]

            for run_kind, run_val in payload["seq"]:
                if run_kind == "i":
                    for _ in range(run_val):
                        mdv.append(decode_elem(pool_cache["itemdef"][items[i_idx]], ns))
                        i_idx += 1
                elif run_kind == "o":
                    for _ in range(run_val):
                        mdv.append(decode_elem(pool_cache["other"][others[o_idx]], ns))
                        o_idx += 1
                elif run_kind == "r":
                    sec = rules_sections[run_val]
                    r_elem = ET.SubElement(
                        mdv,
                        ns.decode_name(sec["t"]),
                        {ns.decode_name(k): v for k, v in sec["a"].items()},
                    )
                    for rid in sec["ids"]:
                        r_elem.append(decode_elem(pool_cache["rule"][rid], ns))
                elif run_kind == "g":
                    for _ in range(run_val):
                        ig_entry = pool_cache["ig"][igs[g_idx]]
                        g_idx += 1
                        meta = pool_cache["ig_meta"][ig_entry[0]]
                        ir_ids = pool_cache["itemref_list"][ig_entry[1]]
                        rr_ids = pool_cache["ruleref_list"][ig_entry[2]]
                        ig_elem = ET.SubElement(
                            mdv,
                            ns.decode_name(meta[0]),
                            {ns.decode_name(k): v for k, v in meta[1].items()},
                        )
                        mc_list = meta[2]
                        if len(ig_entry) == 4:
                            runs = ig_entry[3]
                        else:
                            runs = []
                            if mc_list:
                                runs.append(["mc", len(mc_list)])
                            if ir_ids:
                                runs.append(["ir", len(ir_ids)])
                            if rr_ids:
                                runs.append(["rr", len(rr_ids)])
                        mc_i = ir_i = rr_i = 0
                        seq = 1
                        for rk, rcnt in runs:
                            if rk == "mc":
                                for _ in range(rcnt):
                                    ig_elem.append(decode_elem(mc_list[mc_i], ns))
                                    mc_i += 1
                            elif rk == "ir":
                                for _ in range(rcnt):
                                    ir_elem = decode_elem(pool_cache["itemref"][ir_ids[ir_i]], ns)
                                    if "OrderNumber" not in ir_elem.attrib:
                                        ir_elem.attrib["OrderNumber"] = str(seq)
                                    ig_elem.append(ir_elem)
                                    ir_i += 1
                                    seq += 1
                            elif rk == "rr":
                                for _ in range(rcnt):
                                    ig_elem.append(decode_elem(pool_cache["ruleref"][rr_ids[rr_i]], ns))
                                    rr_i += 1
    return root


def assert_xml_equal(expected: ET.Element, actual: ET.Element, path: str = "") -> None:
    cur = f"{path}/{expected.tag}"
    if expected.tag != actual.tag:
        raise AssertionError(f"Tag mismatch at {cur}: {expected.tag} != {actual.tag}")
    if expected.attrib != actual.attrib:
        raise AssertionError(f"Attrib mismatch at {cur}: {expected.attrib} != {actual.attrib}")
    if (expected.text or "").strip() != (actual.text or "").strip():
        raise AssertionError(f"Text mismatch at {cur}: {(expected.text or '').strip()!r} != {(actual.text or '').strip()!r}")
    if len(expected) != len(actual):
        raise AssertionError(f"Child count mismatch at {cur}: {len(expected)} != {len(actual)}")
    for c1, c2 in zip(expected, actual):
        assert_xml_equal(c1, c2, cur)


def build_database(configs_dir: Path, db_path: Path, include_send: bool = False) -> None:
    manifest_path = configs_dir / "config.json"
    if not manifest_path.is_file():
        raise FileNotFoundError(f"config.json not found at {manifest_path}")
    if not db_path.is_file():
        raise FileNotFoundError(f"Target database not found at {db_path}")

    with manifest_path.open("r", encoding="utf-8") as f:
        manifest = json.load(f)

    engines_data: list[tuple[int, str, str, str, int, list[tuple[str, str]]]] = []
    target_files: list[tuple[str, str, Path]] = []
    seen_files: set[tuple[str, str]] = set()

    for idx, entry in enumerate(manifest["engines"]):
        name = entry["name"]
        version = entry["version"]
        agency = entry["filter"]
        suffix = f"({agency}).xml".lower()
        engine_files: list[tuple[str, str]] = []
        for cfg_name in entry["configs"]:
            if not cfg_name.lower().endswith(suffix):
                continue
            if not include_send and cfg_name.upper().startswith("SEND"):
                continue
            fp = configs_dir / version / cfg_name
            if not fp.is_file():
                continue
            engine_files.append((version, cfg_name))
            key = (version, cfg_name)
            if key not in seen_files:
                seen_files.add(key)
                target_files.append((version, cfg_name, fp))
        engines_data.append((idx + 1, name, version, agency, idx, engine_files))

    # Also include Define-XML 2.1.0 Terminology.odm.xml so validation needs zero disk files from configs/
    define_term_path = configs_dir / DEFINE_TERMINOLOGY_VERSION / DEFINE_TERMINOLOGY_FILE
    if not define_term_path.is_file():
        raise FileNotFoundError(f"Define-XML Terminology not found at {define_term_path}")
    target_files.append((DEFINE_TERMINOLOGY_VERSION, DEFINE_TERMINOLOGY_FILE, define_term_path))

    raw_bytes_total = sum(fp.stat().st_size for _, _, fp in target_files)
    print(f"Packing {len(target_files)} XML files ({raw_bytes_total / 1024 / 1024:.2f} MB raw) for {len(engines_data)} engines...")

    ns = NamespaceTable()
    pools: dict[str, Pool] = {
        name: Pool()
        for name in ("rule", "itemdef", "ig_meta", "itemref", "ruleref", "itemref_list", "ruleref_list", "ig", "other")
    }

    file_rows: list[tuple[int, str, str, str, str, str, bytes]] = []
    file_id_map: dict[tuple[str, str], int] = {}
    for fid, (ver, fname, fp) in enumerate(target_files, start=1):
        root_tag, root_attrs_json, ns_decls_json, manifest_z = pack_xml_file(fp, ns, pools)
        file_rows.append((fid, ver, fname, root_tag, root_attrs_json, ns_decls_json, manifest_z))
        file_id_map[(ver, fname)] = fid

    before_size = db_path.stat().st_size

    # Work on a temporary copy and replace atomically on success
    tmp_path = db_path.with_suffix(".db.tmp")
    shutil.copy2(db_path, tmp_path)
    try:
        conn = sqlite3.connect(tmp_path)
        conn.executescript(
            """
            DROP TABLE IF EXISTS p21_engine_config;
            DROP TABLE IF EXISTS p21_engine;
            DROP TABLE IF EXISTS p21_config_file;
            DROP TABLE IF EXISTS p21_namespace;
            DROP TABLE IF EXISTS p21_pool_chunk;

            CREATE TABLE p21_namespace (
                id INTEGER NOT NULL PRIMARY KEY,
                prefix TEXT NOT NULL,
                uri TEXT NOT NULL UNIQUE
            );

            CREATE TABLE p21_engine (
                id INTEGER NOT NULL PRIMARY KEY,
                name TEXT NOT NULL UNIQUE,
                version TEXT NOT NULL,
                agency TEXT NOT NULL,
                sort_order INTEGER NOT NULL
            );

            CREATE TABLE p21_config_file (
                id INTEGER NOT NULL PRIMARY KEY,
                version TEXT NOT NULL,
                file_name TEXT NOT NULL,
                root_tag TEXT NOT NULL,
                root_attrs_json TEXT NOT NULL,
                ns_decls_json TEXT NOT NULL,
                manifest_z BLOB NOT NULL,
                UNIQUE (version, file_name)
            );

            CREATE TABLE p21_engine_config (
                engine_id INTEGER NOT NULL,
                config_file_id INTEGER NOT NULL,
                sort_order INTEGER NOT NULL,
                PRIMARY KEY (engine_id, config_file_id)
            );

            CREATE TABLE p21_pool_chunk (
                pool TEXT NOT NULL,
                chunk_id INTEGER NOT NULL,
                data_z BLOB NOT NULL,
                PRIMARY KEY (pool, chunk_id)
            );
            """
        )

        conn.executemany(
            "INSERT INTO p21_namespace (id, prefix, uri) VALUES (?, ?, ?)",
            [(nid, ns.id_to_prefix[nid], uri) for nid, uri in sorted(ns.id_to_uri.items())],
        )

        conn.executemany(
            "INSERT INTO p21_config_file (id, version, file_name, root_tag, root_attrs_json, ns_decls_json, manifest_z) VALUES (?, ?, ?, ?, ?, ?, ?)",
            file_rows,
        )

        for eid, name, version, agency, sort_order, engine_files in engines_data:
            conn.execute(
                "INSERT INTO p21_engine (id, name, version, agency, sort_order) VALUES (?, ?, ?, ?, ?)",
                (eid, name, version, agency, sort_order),
            )
            conn.executemany(
                "INSERT INTO p21_engine_config (engine_id, config_file_id, sort_order) VALUES (?, ?, ?)",
                [(eid, file_id_map[key], pos) for pos, key in enumerate(engine_files)],
            )

        for pname, pool in pools.items():
            chunks = []
            for start in range(0, len(pool.items), CHUNK_SIZE):
                chunk_bytes = b"\n".join(pool.items[start : start + CHUNK_SIZE])
                chunks.append((pname, start // CHUNK_SIZE, zlib.compress(chunk_bytes, 9)))
            conn.executemany(
                "INSERT INTO p21_pool_chunk (pool, chunk_id, data_z) VALUES (?, ?, ?)",
                chunks,
            )

        conn.commit()
        conn.execute("VACUUM")
        conn.commit()

        # Verify 100% lossless round-trip directly from SQLite!
        print("Verifying 100% lossless XML round-trip from SQLite...")
        verify_ns = NamespaceTable()
        verify_ns.uri_to_id.clear()
        verify_ns.id_to_uri.clear()
        verify_ns.id_to_prefix.clear()
        for nid, prefix, uri in conn.execute("SELECT id, prefix, uri FROM p21_namespace ORDER BY id"):
            verify_ns.uri_to_id[uri] = nid
            verify_ns.id_to_uri[nid] = uri
            verify_ns.id_to_prefix[nid] = prefix

        pool_cache: dict[str, list[object]] = {}
        for pname in pools:
            loaded: list[object] = []
            for (data_z,) in conn.execute(
                "SELECT data_z FROM p21_pool_chunk WHERE pool = ? ORDER BY chunk_id",
                (pname,),
            ):
                for line in zlib.decompress(data_z).decode("utf-8").split("\n"):
                    loaded.append(json.loads(line))
            pool_cache[pname] = loaded

        for ver, fname, fp in target_files:
            expected_root = ET.parse(fp).getroot()
            actual_root = reconstruct_xml_from_db(conn, ver, fname, verify_ns, pool_cache)
            assert_xml_equal(expected_root, actual_root)

        conn.close()
        after_size = tmp_path.stat().st_size
        shutil.move(str(tmp_path), str(db_path))

        print("Round-trip verification PASSED for all", len(target_files), "XML files!")
        print(f"Pool counts: {', '.join(f'{k}={len(v.items):,d}' for k, v in pools.items())}")
        print(
            f"cdisc_setting.db size: {before_size / 1024 / 1024:.2f} MB -> {after_size / 1024 / 1024:.2f} MB "
            f"(+{(after_size - before_size) / 1024 / 1024:.2f} MB)"
        )
    except Exception:
        if tmp_path.exists():
            tmp_path.unlink()
        raise


def main() -> int:
    repo_root = Path(__file__).resolve().parent.parent
    parser = argparse.ArgumentParser(description="Import Pinnacle21 XML configs into cdisc_setting.db")
    parser.add_argument("--configs", type=Path, default=repo_root / "Pinnacle21" / "configs")
    parser.add_argument("--db", type=Path, default=repo_root / "PatChes" / "Assets" / "cdisc_setting.db")
    parser.add_argument("--include-send", action="store_true", help="Also include SEND-IG XML files")
    args = parser.parse_args()
    build_database(args.configs, args.db, include_send=args.include_send)
    return 0


if __name__ == "__main__":
    sys.exit(main())
