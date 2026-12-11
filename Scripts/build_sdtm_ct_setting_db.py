#!/usr/bin/env python3
"""
Import all SDTM CT versions from Pinnacle21/configs/data/CDISC/SDTM into PatChes/Assets/cdisc_setting.db
using deduplicated rows + 124-bit (2 x 62-bit positive integer) version bitmasks.

Tables created/updated in cdisc_setting.db:
  - sdtm_ct_version(bit_index PRIMARY KEY, version_date UNIQUE, is_latest)
  - sdtm_ct_code_list(id PRIMARY KEY, code_list_ref, code_list_code, code_list_name, extensible, version_mask_lo, version_mask_hi)
  - sdtm_ct_term(id PRIMARY KEY, code_list_ref, code_value, code, decoded_value, version_mask_lo, version_mask_hi)
  - VIEW code_list_reference -> latest version of sdtm_ct_code_list (backward-compatible)
  - VIEW code_list_term      -> latest version of sdtm_ct_term (backward-compatible)

DecodedValue rules (matching existing cdisc_setting.db conventions):
  1. For paired code codelists (--TESTCD -> --TEST, --PARMCD -> --PARM, *TC -> *TN, *.CD -> base,
     or by Name suffix ' Test Code' -> ' Test Name', ' Short Name' -> ' Name'/' Long Name'):
     use the paired codelist's CodedValue matching the same NCI code (same version).
  2. Otherwise, if the ODM element is CodeListItem with <Decode><TranslatedText>, use that text.
  3. Otherwise (EnumeratedItem without <Decode>), preserve NCI Preferred Term decoded_value from
     existing cdisc_setting.db if available ((ref, val, code) -> (val, code) -> code).
  4. Otherwise empty string "".
"""

import argparse
import os
import shutil
import sqlite3
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

ODM = "{http://www.cdisc.org/ns/odm/v1.3}"
EXT_ATTR = "{http://ncicb.nci.nih.gov/xml/odm/EVS/CDISC}CodeListExtensible"
BITS_PER_WORD = 62  # Positive signed 64-bit integer bits (0..61 in lo, 62..123 in hi)
MAX_VERSIONS = BITS_PER_WORD * 2


def load_existing_decoded_maps(conn: sqlite3.Connection):
    """Read existing decoded_value mappings before rebuilding CT tables."""
    by_ref_val_code: dict[tuple[str, str, str], str] = {}
    by_val_code: dict[tuple[str, str], str] = {}
    by_code: dict[str, str] = {}

    cur = conn.cursor()
    exists = cur.execute(
        "SELECT 1 FROM sqlite_master WHERE type IN ('table', 'view') AND name='code_list_term'"
    ).fetchone()
    if not exists:
        return by_ref_val_code, by_val_code, by_code

    # Read from sdtm_ct_term if already migrated so re-runs are idempotent.
    source_table = (
        "sdtm_ct_term"
        if cur.execute("SELECT 1 FROM sqlite_master WHERE type='table' AND name='sdtm_ct_term'").fetchone()
        else "code_list_term"
    )

    for ref, val, code, dec in cur.execute(
        f"SELECT code_list_ref, code_value, code, decoded_value FROM {source_table}"
    ):
        if not dec:
            continue
        ref_s = ref or ""
        val_s = val or ""
        code_s = code or ""
        by_ref_val_code.setdefault((ref_s, val_s, code_s), dec)
        by_val_code.setdefault((val_s, code_s), dec)
        # Prefer non-TESTCD/PARMCD/TC decoded values for generic NCI code fallback
        # so we don't accidentally mix CD->Name decodes with NCI Preferred Terms.
        if code_s and not (
            ref_s.endswith("TESTCD")
            or ref_s.endswith("PARMCD")
            or ref_s.endswith("TC")
            or ref_s.endswith(".CD")
        ):
            by_code.setdefault(code_s, dec)

    return by_ref_val_code, by_val_code, by_code


def find_paired_oid(oid: str, name: str, all_oids: set[str], oid_by_name: dict[str, str]) -> str | None:
    """Find the paired Name codelist OID for a --TESTCD / --PARMCD / *TC / *.CD codelist."""
    candidates: list[str] = []
    if oid.endswith("TESTCD"):
        candidates.append(oid[:-2])
    elif oid.endswith("PARMCD"):
        candidates.append(oid[:-2])
    elif oid.endswith("TC"):
        candidates.append(oid[:-2] + "TN")
    elif oid.endswith(".CD"):
        candidates.append(oid[:-3])
    elif oid.endswith("TSCD"):
        candidates.append(oid[:-2])
        candidates.append(oid[:-4] + "TST")
    elif oid.endswith("CD"):
        candidates.append(oid[:-2])

    for cand in candidates:
        if cand in all_oids and cand != oid:
            return cand

    # Fallback by CodeList Name (handles abbreviated OIDs like CL.CPFATSCD -> CL.CPFATST)
    if name:
        name_candidates: list[str] = []
        if name.endswith(" Test Code"):
            name_candidates.append(name[: -len(" Test Code")] + " Test Name")
        elif name.endswith(" Parameter Short Name"):
            name_candidates.append(name[: -len(" Parameter Short Name")] + " Parameter Long Name")
            name_candidates.append(name[: -len(" Parameter Short Name")] + " Parameter Name")
        elif name.endswith(" Short Name"):
            name_candidates.append(name[: -len(" Short Name")] + " Long Name")
            name_candidates.append(name[: -len(" Short Name")] + " Name")
        elif name.endswith(" Response Code"):
            name_candidates.append(name[: -len(" Response Code")] + " Response")
        elif name.endswith(" Code"):
            name_candidates.append(name[: -len(" Code")] + " Name")
            name_candidates.append(name[: -len(" Code")])

        for nc in name_candidates:
            paired = oid_by_name.get(nc)
            if paired and paired != oid:
                return paired

    return None


def parse_version_dir(vdir: Path):
    """Parse SDTM Terminology.odm.xml (and QS-FT Terminology.odm.xml if present) in one version folder."""
    xml_files: list[Path] = []
    sdtm_xml = vdir / "SDTM Terminology.odm.xml"
    if sdtm_xml.is_file():
        xml_files.append(sdtm_xml)
    qsft_xml = vdir / "QS-FT Terminology.odm.xml"
    if qsft_xml.is_file():
        xml_files.append(qsft_xml)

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


def bit_to_masks(bit_index: int) -> tuple[int, int]:
    if bit_index < BITS_PER_WORD:
        return (1 << bit_index, 0)
    return (0, 1 << (bit_index - BITS_PER_WORD))


def build(db_path: Path, sdtm_dir: Path, backup: bool = True):
    if not db_path.is_file():
        raise FileNotFoundError(f"Database not found: {db_path}")
    if not sdtm_dir.is_dir():
        raise FileNotFoundError(f"SDTM CT directory not found: {sdtm_dir}")

    versions = sorted(d.name for d in sdtm_dir.iterdir() if d.is_dir())
    if not versions:
        raise RuntimeError(f"No version directories found in {sdtm_dir}")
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
        print(
            f"Loaded existing decoded maps: ref+val+code={len(by_ref_val_code):,}, "
            f"val+code={len(by_val_code):,}, code={len(by_code):,}"
        )

        cl_masks: dict[tuple[str, str, str, str], list[int]] = {}
        term_masks: dict[tuple[str, str, str, str], list[int]] = {}
        raw_cl_count = 0
        raw_term_count = 0
        paired_resolved = 0

        for bit_index, version in enumerate(versions):
            lo, hi = bit_to_masks(bit_index)
            ver_cls = parse_version_dir(sdtm_dir / version)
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
                    dec = ""
                    if pair_oid and code and code in pair_map:
                        dec = pair_map[code]
                        paired_resolved += 1
                    elif is_cli and xml_dec:
                        dec = xml_dec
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

        print(f"Scanned {len(versions)} versions ({versions[0]} .. {versions[-1]})")
        print(f"  CodeLists: {raw_cl_count:,} raw -> {len(cl_masks):,} deduplicated")
        print(f"  Terms:     {raw_term_count:,} raw -> {len(term_masks):,} deduplicated")
        print(f"  Paired --TESTCD/--PARMCD/*TC terms resolved via paired Name codelist: {paired_resolved:,}")

        cur = conn.cursor()
        cur.execute("BEGIN")

        # Drop old single-version tables / views / previous versioned tables
        for obj_name in ("code_list_reference", "code_list_term", "sdtm_ct_code_list", "sdtm_ct_term", "sdtm_ct_version"):
            row = cur.execute(
                "SELECT type FROM sqlite_master WHERE name=?", (obj_name,)
            ).fetchone()
            if row:
                cur.execute(f'DROP {row[0].upper()} IF EXISTS "{obj_name}"')

        cur.execute(
            """
            CREATE TABLE "sdtm_ct_version" (
                "bit_index" INTEGER NOT NULL PRIMARY KEY,
                "version_date" VARCHAR(32) NOT NULL UNIQUE,
                "is_latest" INTEGER NOT NULL DEFAULT 0
            )
            """
        )

        cur.execute(
            """
            CREATE TABLE "sdtm_ct_code_list" (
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
            CREATE TABLE "sdtm_ct_term" (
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
            'INSERT INTO "sdtm_ct_version" (bit_index, version_date, is_latest) VALUES (?, ?, ?)',
            [(i, v, 1 if i == latest_bit else 0) for i, v in enumerate(versions)],
        )

        cur.executemany(
            """
            INSERT INTO "sdtm_ct_code_list"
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
            INSERT INTO "sdtm_ct_term"
                (code_list_ref, code_value, code, decoded_value, version_mask_lo, version_mask_hi)
            VALUES (?, ?, ?, ?, ?, ?)
            """,
            [
                (oid, val, code, dec, masks[0], masks[1])
                for (oid, val, code, dec), masks in sorted(term_masks.items())
            ],
        )

        # Indexes matching existing query patterns
        cur.execute('CREATE INDEX "idx_sdtm_ct_code_list_ref" ON "sdtm_ct_code_list" ("code_list_ref")')
        cur.execute(
            'CREATE INDEX "idx_sdtm_ct_code_list_code" ON "sdtm_ct_code_list" ("code_list_code", "code_list_ref")'
        )
        cur.execute(
            'CREATE INDEX "idx_sdtm_ct_term_ref_value" ON "sdtm_ct_term" ("code_list_ref", "code_value")'
        )

        # Backward-compatible views pointing to the latest SDTM CT version
        cur.execute(
            f"""
            CREATE VIEW "code_list_reference" AS
            SELECT code_list_ref, code_list_code, code_list_name, extensible
            FROM sdtm_ct_code_list
            WHERE (version_mask_lo & (SELECT CASE WHEN bit_index < {BITS_PER_WORD} THEN (1 << bit_index) ELSE 0 END FROM sdtm_ct_version WHERE is_latest = 1)) != 0
               OR (version_mask_hi & (SELECT CASE WHEN bit_index >= {BITS_PER_WORD} THEN (1 << (bit_index - {BITS_PER_WORD})) ELSE 0 END FROM sdtm_ct_version WHERE is_latest = 1)) != 0
            """
        )

        cur.execute(
            f"""
            CREATE VIEW "code_list_term" AS
            SELECT id, code_list_ref, code_value, code, decoded_value
            FROM sdtm_ct_term
            WHERE (version_mask_lo & (SELECT CASE WHEN bit_index < {BITS_PER_WORD} THEN (1 << bit_index) ELSE 0 END FROM sdtm_ct_version WHERE is_latest = 1)) != 0
               OR (version_mask_hi & (SELECT CASE WHEN bit_index >= {BITS_PER_WORD} THEN (1 << (bit_index - {BITS_PER_WORD})) ELSE 0 END FROM sdtm_ct_version WHERE is_latest = 1)) != 0
            """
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
    parser = argparse.ArgumentParser(description="Build deduplicated multi-version SDTM CT tables in cdisc_setting.db")
    parser.add_argument(
        "--db",
        type=Path,
        default=repo_root / "PatChes" / "Assets" / "cdisc_setting.db",
        help="Path to cdisc_setting.db",
    )
    parser.add_argument(
        "--sdtm-dir",
        type=Path,
        default=repo_root / "Pinnacle21" / "configs" / "data" / "CDISC" / "SDTM",
        help="Path to configs/data/CDISC/SDTM directory",
    )
    parser.add_argument("--no-backup", action="store_true", help="Do not create a .db.bak backup")
    args = parser.parse_args()
    build(args.db, args.sdtm_dir, backup=not args.no_backup)


if __name__ == "__main__":
    main()
