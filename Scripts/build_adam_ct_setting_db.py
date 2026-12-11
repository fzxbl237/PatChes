#!/usr/bin/env python3
"""
Import all ADaM CT versions from configs/data/CDISC/ADaM into PatChes/Assets/cdisc_setting.db
using deduplicated rows + 124-bit (2 x 62-bit positive integer) version bitmasks,
matching the sdtm_ct_* schema.

Tables created/updated in cdisc_setting.db:
  - adam_ct_version(bit_index PRIMARY KEY, version_date UNIQUE, is_latest)
  - adam_ct_code_list(id PRIMARY KEY, code_list_ref, code_list_code, code_list_name, extensible, version_mask_lo, version_mask_hi)
  - adam_ct_term(id PRIMARY KEY, code_list_ref, code_value, code, decoded_value, version_mask_lo, version_mask_hi)
"""

import argparse
import shutil
import sqlite3
import xml.etree.ElementTree as ET
from pathlib import Path

ODM = "{http://www.cdisc.org/ns/odm/v1.3}"
EXT_ATTR = "{http://ncicb.nci.nih.gov/xml/odm/EVS/CDISC}CodeListExtensible"
BITS_PER_WORD = 62  # Positive signed 64-bit integer bits (0..61 in lo, 62..123 in hi)
MAX_VERSIONS = BITS_PER_WORD * 2


def bit_to_masks(bit_index: int) -> tuple[int, int]:
    if bit_index < BITS_PER_WORD:
        return (1 << bit_index, 0)
    return (0, 1 << (bit_index - BITS_PER_WORD))


def load_existing_decoded_maps(conn: sqlite3.Connection):
    """Read existing decoded_value mappings (from adam_ct_term if present, plus NCI code fallback from sdtm_ct_term)."""
    by_ref_val_code: dict[tuple[str, str, str], str] = {}
    by_val_code: dict[tuple[str, str], str] = {}
    by_code: dict[str, str] = {}

    cur = conn.cursor()
    for table_name in ("adam_ct_term", "sdtm_ct_term"):
        exists = cur.execute(
            "SELECT 1 FROM sqlite_master WHERE type='table' AND name=?", (table_name,)
        ).fetchone()
        if not exists:
            continue
        for ref, val, code, dec in cur.execute(
            f'SELECT code_list_ref, code_value, code, decoded_value FROM "{table_name}"'
        ):
            if not dec:
                continue
            ref_s = ref or ""
            val_s = val or ""
            code_s = code or ""
            if table_name == "adam_ct_term":
                by_ref_val_code.setdefault((ref_s, val_s, code_s), dec)
                by_val_code.setdefault((val_s, code_s), dec)
            if code_s and not (
                ref_s.endswith("TESTCD")
                or ref_s.endswith("PARMCD")
                or ref_s.endswith("TC")
                or ref_s.endswith("PC")
                or ref_s.endswith(".CD")
            ):
                by_code.setdefault(code_s, dec)

    return by_ref_val_code, by_val_code, by_code


def find_paired_oid(oid: str, name: str, all_oids: set[str], oid_by_name: dict[str, str]) -> str | None:
    """Find the paired Name codelist OID for a *PC / --PARAMCD / --TESTCD codelist."""
    candidates: list[str] = []
    if oid.endswith("PC"):
        candidates.append(oid[:-2] + "PN")
    elif oid.endswith("PARMCD"):
        candidates.append(oid[:-2])
    elif oid.endswith("TESTCD"):
        candidates.append(oid[:-2])
    elif oid.endswith("TC"):
        candidates.append(oid[:-2] + "TN")
    elif oid.endswith(".CD"):
        candidates.append(oid[:-3])

    for cand in candidates:
        if cand in all_oids and cand != oid:
            return cand

    if name:
        name_candidates: list[str] = []
        if name.endswith(" Parameter Code"):
            name_candidates.append(name[: -len(" Parameter Code")] + " Parameter Name")
        elif name.endswith(" Test Code"):
            name_candidates.append(name[: -len(" Test Code")] + " Test Name")
        elif name.endswith(" Code"):
            name_candidates.append(name[: -len(" Code")] + " Name")

        for nc in name_candidates:
            paired = oid_by_name.get(nc)
            if paired and paired != oid:
                return paired

    return None


def parse_version_dir(vdir: Path):
    """Parse ADaM Terminology.odm.xml (and any other *.odm.xml if present) in one version folder."""
    xml_files = sorted(f for f in vdir.iterdir() if f.is_file() and f.name.lower().endswith(".odm.xml"))
    if not xml_files:
        raise FileNotFoundError(f"No .odm.xml file found in {vdir}")

    ver_cls: dict[str, tuple[str, str, str, list[tuple[bool, str, str, str]]]] = {}
    for xf in xml_files:
        root = ET.parse(xf).getroot()
        for cl in root.findall(f".//{ODM}CodeList"):
            oid = cl.attrib["OID"].strip()
            name = cl.attrib.get("Name", "").strip()
            ext = cl.attrib.get(EXT_ATTR, "").strip()
            alias = cl.find(f"{ODM}Alias")
            cl_code = alias.attrib.get("Name", "").strip() if alias is not None else ""
            items: list[tuple[bool, str, str, str]] = []
            for it in cl:
                if it.tag == f"{ODM}CodeListItem":
                    val = it.attrib["CodedValue"]
                    a = it.find(f"{ODM}Alias")
                    code = a.attrib.get("Name", "").strip() if a is not None else ""
                    dt = it.find(f"{ODM}Decode/{ODM}TranslatedText")
                    dec = dt.text if dt is not None and dt.text is not None else ""
                    items.append((True, val, code, dec))
                elif it.tag == f"{ODM}EnumeratedItem":
                    val = it.attrib["CodedValue"]
                    a = it.find(f"{ODM}Alias")
                    code = a.attrib.get("Name", "").strip() if a is not None else ""
                    items.append((False, val, code, ""))
            ver_cls[oid] = (cl_code, name, ext, items)
    return ver_cls


def build(db_path: Path, adam_dir: Path, backup: bool = True):
    if not db_path.is_file():
        raise FileNotFoundError(f"Database not found: {db_path}")
    if not adam_dir.is_dir():
        raise FileNotFoundError(f"ADaM CT directory not found: {adam_dir}")

    versions = sorted(d.name for d in adam_dir.iterdir() if d.is_dir())
    if not versions:
        raise RuntimeError(f"No version directories found in {adam_dir}")
    if len(versions) > MAX_VERSIONS:
        raise RuntimeError(f"Found {len(versions)} versions, exceeding {MAX_VERSIONS}-bit mask capacity.")

    if backup:
        backup_path = db_path.with_suffix(".db.bak")
        if not backup_path.exists():
            shutil.copy2(db_path, backup_path)
            print(f"Created backup: {backup_path}")

    conn = sqlite3.connect(db_path)
    try:
        by_ref_val_code, by_val_code, by_code = load_existing_decoded_maps(conn)

        cl_masks: dict[tuple[str, str, str, str], list[int]] = {}
        term_masks: dict[tuple[str, str, str, str], list[int]] = {}
        raw_cl_count = 0
        raw_term_count = 0

        for bit_index, version in enumerate(versions):
            lo, hi = bit_to_masks(bit_index)
            ver_cls = parse_version_dir(adam_dir / version)
            all_oids = set(ver_cls.keys())
            oid_by_name = {name: oid for oid, (_, name, _, _) in ver_cls.items() if name}
            val_by_oid_code = {
                oid: {code: val for _, val, code, _ in items if code}
                for oid, (_, _, _, items) in ver_cls.items()
            }

            for oid, (cl_code, name, ext, items) in ver_cls.items():
                raw_cl_count += 1
                ck = (oid, cl_code, name, ext)
                if ck in cl_masks:
                    cl_masks[ck][0] |= lo
                    cl_masks[ck][1] |= hi
                else:
                    cl_masks[ck] = [lo, hi]

                pair_oid = find_paired_oid(oid, name, all_oids, oid_by_name)
                pair_map = val_by_oid_code.get(pair_oid, {}) if pair_oid else {}

                for is_cli, val, code, xml_dec in items:
                    raw_term_count += 1
                    if is_cli and xml_dec:
                        dec = xml_dec
                    elif pair_oid and code and code in pair_map:
                        dec = pair_map[code]
                    else:
                        dec = (
                            by_ref_val_code.get((oid, val, code))
                            or by_val_code.get((val, code))
                            or (by_code.get(code) if code else None)
                            or ""
                        )

                    tk = (oid, val, code, dec)
                    if tk in term_masks:
                        term_masks[tk][0] |= lo
                        term_masks[tk][1] |= hi
                    else:
                        term_masks[tk] = [lo, hi]

        print(f"ADaM CT: {len(versions)} versions ({versions[0]} .. {versions[-1]})")
        print(f"  CodeLists: {raw_cl_count:,} raw -> {len(cl_masks):,} deduplicated")
        print(f"  Terms:     {raw_term_count:,} raw -> {len(term_masks):,} deduplicated")

        cur = conn.cursor()
        cur.execute("BEGIN")

        for obj_name in ("adam_ct_term", "adam_ct_code_list", "adam_ct_version"):
            row = cur.execute("SELECT type FROM sqlite_master WHERE name=?", (obj_name,)).fetchone()
            if row:
                cur.execute(f'DROP {row[0].upper()} IF EXISTS "{obj_name}"')

        cur.execute(
            """
            CREATE TABLE "adam_ct_version" (
                "bit_index" INTEGER NOT NULL PRIMARY KEY,
                "version_date" VARCHAR(32) NOT NULL UNIQUE,
                "is_latest" INTEGER NOT NULL DEFAULT 0
            )
            """
        )

        cur.execute(
            """
            CREATE TABLE "adam_ct_code_list" (
                "id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "code_list_ref" VARCHAR(255) NOT NULL,
                "code_list_code" VARCHAR(255) NULL,
                "code_list_name" VARCHAR(255) NULL,
                "extensible" TEXT NULL,
                "version_mask_lo" INTEGER NOT NULL DEFAULT 0,
                "version_mask_hi" INTEGER NOT NULL DEFAULT 0
            )
            """
        )

        cur.execute(
            """
            CREATE TABLE "adam_ct_term" (
                "id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "code_list_ref" VARCHAR(255) NOT NULL,
                "code_value" VARCHAR(255) NULL,
                "code" VARCHAR(255) NULL,
                "decoded_value" VARCHAR(255) NULL,
                "version_mask_lo" INTEGER NOT NULL DEFAULT 0,
                "version_mask_hi" INTEGER NOT NULL DEFAULT 0
            )
            """
        )

        latest_bit = len(versions) - 1
        cur.executemany(
            'INSERT INTO "adam_ct_version" (bit_index, version_date, is_latest) VALUES (?, ?, ?)',
            [(i, v, 1 if i == latest_bit else 0) for i, v in enumerate(versions)],
        )

        cur.executemany(
            """
            INSERT INTO "adam_ct_code_list"
                (code_list_ref, code_list_code, code_list_name, extensible, version_mask_lo, version_mask_hi)
            VALUES (?, ?, ?, ?, ?, ?)
            """,
            [
                (oid, cl_code, name, ext, masks[0], masks[1])
                for (oid, cl_code, name, ext), masks in sorted(cl_masks.items())
            ],
        )

        cur.executemany(
            """
            INSERT INTO "adam_ct_term"
                (code_list_ref, code_value, code, decoded_value, version_mask_lo, version_mask_hi)
            VALUES (?, ?, ?, ?, ?, ?)
            """,
            [
                (oid, val, code, dec, masks[0], masks[1])
                for (oid, val, code, dec), masks in sorted(term_masks.items())
            ],
        )

        cur.execute('CREATE INDEX "idx_adam_ct_code_list_ref" ON "adam_ct_code_list" ("code_list_ref")')
        cur.execute(
            'CREATE INDEX "idx_adam_ct_code_list_code" ON "adam_ct_code_list" ("code_list_code", "code_list_ref")'
        )
        cur.execute(
            'CREATE INDEX "idx_adam_ct_term_ref_value" ON "adam_ct_term" ("code_list_ref", "code_value")'
        )

        conn.commit()
        cur.execute("ANALYZE")
        cur.execute("VACUUM")
        conn.commit()
    finally:
        conn.close()

    size_mb = db_path.stat().st_size / (1024 * 1024)
    print(f"Done! Final {db_path} size: {size_mb:.2f} MB ({db_path.stat().st_size:,} bytes)")


def main():
    repo_root = Path(__file__).resolve().parent.parent
    parser = argparse.ArgumentParser(description="Build deduplicated multi-version ADaM CT tables in cdisc_setting.db")
    parser.add_argument(
        "--db",
        type=Path,
        default=repo_root / "PatChes" / "Assets" / "cdisc_setting.db",
        help="Path to cdisc_setting.db",
    )
    parser.add_argument(
        "--adam-dir",
        type=Path,
        default=repo_root / "Pinnacle21" / "configs" / "data" / "CDISC" / "ADaM",
        help="Path to configs/data/CDISC/ADaM directory",
    )
    parser.add_argument("--no-backup", action="store_true", help="Do not create a .db.bak backup")
    args = parser.parse_args()
    build(args.db, args.adam_dir, backup=not args.no_backup)


if __name__ == "__main__":
    main()
