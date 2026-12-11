#!/usr/bin/env python3
"""
Import all LOINC, NDF-RT, and UNII versions from Pinnacle21/configs/data into
PatChes/Assets/cdisc_setting.db using deduplicated rows + 124-bit
(2 x 62-bit positive integer) version bitmasks, matching the sdtm_ct_* schema.

Tables created/updated in cdisc_setting.db:
  - loinc_version(bit_index PRIMARY KEY, version UNIQUE, is_latest)
  - loinc_term(id PRIMARY KEY, code UNIQUE, version_mask_lo, version_mask_hi)
  - ndf_rt_version(bit_index PRIMARY KEY, version UNIQUE, is_latest)
  - ndf_rt_term(id PRIMARY KEY, code, name, version_mask_lo, version_mask_hi)
  - unii_version(bit_index PRIMARY KEY, version UNIQUE, is_latest)
  - unii_term(id PRIMARY KEY, code, name, version_mask_lo, version_mask_hi)
"""

import argparse
import shutil
import sqlite3
from pathlib import Path

BITS_PER_WORD = 62  # Positive signed 64-bit integer bits (0..61 in lo, 62..123 in hi)
MAX_VERSIONS = BITS_PER_WORD * 2


def bit_to_masks(bit_index: int) -> tuple[int, int]:
    if bit_index < BITS_PER_WORD:
        return (1 << bit_index, 0)
    return (0, 1 << (bit_index - BITS_PER_WORD))


def unquote_field(value: str) -> str:
    """Strip standard CSV double-quote wrapping (matching Pinnacle21 DelimitedDataSource)."""
    text = value.strip()
    if len(text) >= 2 and text[0] == '"' and text[-1] == '"':
        return text[1:-1].replace('""', '"')
    return text


def numeric_version_key(version: str) -> tuple[int, ...]:
    parts: list[int] = []
    for part in version.split("."):
        try:
            parts.append(int(part))
        except ValueError:
            parts.append(0)
    return tuple(parts)


def find_single_data_file(version_dir: Path) -> Path:
    files = sorted(p for p in version_dir.iterdir() if p.is_file())
    if not files:
        raise FileNotFoundError(f"No data file found in {version_dir}")
    if len(files) > 1:
        raise RuntimeError(f"Expected 1 data file in {version_dir}, found {len(files)}: {[f.name for f in files]}")
    return files[0]


def scan_loinc(loinc_dir: Path) -> tuple[list[str], dict[str, list[int]], int]:
    versions = sorted((d.name for d in loinc_dir.iterdir() if d.is_dir()), key=numeric_version_key)
    if not versions:
        raise RuntimeError(f"No version directories found in {loinc_dir}")
    if len(versions) > MAX_VERSIONS:
        raise RuntimeError(f"LOINC has {len(versions)} versions, exceeding {MAX_VERSIONS}-bit mask capacity.")

    masks: dict[str, list[int]] = {}
    raw_count = 0

    for bit_index, version in enumerate(versions):
        lo, hi = bit_to_masks(bit_index)
        data_file = find_single_data_file(loinc_dir / version)
        with data_file.open("r", encoding="utf-8-sig", errors="replace") as fh:
            header = fh.readline().strip()
            if header.upper() != "LOINC_NUM":
                raise RuntimeError(f"Unexpected LOINC header in {data_file}: {header!r}")
            for line in fh:
                code = unquote_field(line)
                if not code:
                    continue
                raw_count += 1
                entry = masks.get(code)
                if entry is not None:
                    entry[0] |= lo
                    entry[1] |= hi
                else:
                    masks[code] = [lo, hi]

    return versions, masks, raw_count


def scan_tab_code_name(
    dict_name: str,
    dict_dir: Path,
    has_header: bool,
    expected_header: str | None = None,
) -> tuple[list[str], dict[tuple[str, str], list[int]], int]:
    versions = sorted(d.name for d in dict_dir.iterdir() if d.is_dir())
    if not versions:
        raise RuntimeError(f"No version directories found in {dict_dir}")
    if len(versions) > MAX_VERSIONS:
        raise RuntimeError(f"{dict_name} has {len(versions)} versions, exceeding {MAX_VERSIONS}-bit mask capacity.")

    masks: dict[tuple[str, str], list[int]] = {}
    raw_count = 0

    for bit_index, version in enumerate(versions):
        lo, hi = bit_to_masks(bit_index)
        data_file = find_single_data_file(dict_dir / version)
        with data_file.open("r", encoding="utf-8-sig", errors="replace") as fh:
            if has_header:
                header = fh.readline().rstrip("\r\n")
                if expected_header is not None and header != expected_header:
                    raise RuntimeError(f"Unexpected {dict_name} header in {data_file}: {header!r}")
            for line_num, line in enumerate(fh, start=2 if has_header else 1):
                stripped = line.rstrip("\r\n")
                if not stripped.strip():
                    continue
                parts = stripped.split("\t")
                if len(parts) != 2:
                    raise RuntimeError(
                        f"Unexpected column count ({len(parts)}) in {data_file}:{line_num}: {stripped[:120]!r}"
                    )
                code = unquote_field(parts[0])
                name = unquote_field(parts[1])
                if not code and not name:
                    continue
                raw_count += 1
                key = (code, name)
                entry = masks.get(key)
                if entry is not None:
                    entry[0] |= lo
                    entry[1] |= hi
                else:
                    masks[key] = [lo, hi]

    return versions, masks, raw_count


def drop_if_exists(cur: sqlite3.Cursor, obj_name: str):
    row = cur.execute("SELECT type FROM sqlite_master WHERE name=?", (obj_name,)).fetchone()
    if row:
        cur.execute(f'DROP {row[0].upper()} IF EXISTS "{obj_name}"')


def build(db_path: Path, data_dir: Path, backup: bool = True):
    if not db_path.is_file():
        raise FileNotFoundError(f"Database not found: {db_path}")

    loinc_dir = data_dir / "LOINC"
    ndf_rt_dir = data_dir / "NDF-RT"
    unii_dir = data_dir / "UNII"
    for d in (loinc_dir, ndf_rt_dir, unii_dir):
        if not d.is_dir():
            raise FileNotFoundError(f"Dictionary directory not found: {d}")

    loinc_versions, loinc_masks, loinc_raw = scan_loinc(loinc_dir)
    print(
        f"LOINC:  {len(loinc_versions)} versions ({loinc_versions[0]} .. {loinc_versions[-1]}), "
        f"{loinc_raw:,} raw -> {len(loinc_masks):,} deduplicated"
    )

    ndf_versions, ndf_masks, ndf_raw = scan_tab_code_name("NDF-RT", ndf_rt_dir, has_header=False)
    print(
        f"NDF-RT: {len(ndf_versions)} versions ({ndf_versions[0]} .. {ndf_versions[-1]}), "
        f"{ndf_raw:,} raw -> {len(ndf_masks):,} deduplicated"
    )

    unii_versions, unii_masks, unii_raw = scan_tab_code_name("UNII", unii_dir, has_header=True, expected_header="UNII\tPT")
    print(
        f"UNII:   {len(unii_versions)} versions ({unii_versions[0]} .. {unii_versions[-1]}), "
        f"{unii_raw:,} raw -> {len(unii_masks):,} deduplicated"
    )

    if backup:
        backup_path = db_path.with_suffix(".db.bak")
        if not backup_path.exists():
            shutil.copy2(db_path, backup_path)
            print(f"Created backup: {backup_path}")

    conn = sqlite3.connect(db_path)
    try:
        cur = conn.cursor()
        cur.execute("BEGIN")

        for obj_name in (
            "loinc_term",
            "loinc_version",
            "ndf_rt_term",
            "ndf_rt_version",
            "unii_term",
            "unii_version",
        ):
            drop_if_exists(cur, obj_name)

        # LOINC
        cur.execute(
            """
            CREATE TABLE "loinc_version" (
                "bit_index" INTEGER NOT NULL PRIMARY KEY,
                "version" VARCHAR(32) NOT NULL UNIQUE,
                "is_latest" INTEGER NOT NULL DEFAULT 0
            )
            """
        )
        cur.execute(
            """
            CREATE TABLE "loinc_term" (
                "id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "code" VARCHAR(64) NOT NULL UNIQUE,
                "version_mask_lo" INTEGER NOT NULL DEFAULT 0,
                "version_mask_hi" INTEGER NOT NULL DEFAULT 0
            )
            """
        )

        # NDF-RT
        cur.execute(
            """
            CREATE TABLE "ndf_rt_version" (
                "bit_index" INTEGER NOT NULL PRIMARY KEY,
                "version" VARCHAR(32) NOT NULL UNIQUE,
                "is_latest" INTEGER NOT NULL DEFAULT 0
            )
            """
        )
        cur.execute(
            """
            CREATE TABLE "ndf_rt_term" (
                "id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "code" VARCHAR(64) NOT NULL,
                "name" TEXT NOT NULL,
                "version_mask_lo" INTEGER NOT NULL DEFAULT 0,
                "version_mask_hi" INTEGER NOT NULL DEFAULT 0
            )
            """
        )

        # UNII
        cur.execute(
            """
            CREATE TABLE "unii_version" (
                "bit_index" INTEGER NOT NULL PRIMARY KEY,
                "version" VARCHAR(32) NOT NULL UNIQUE,
                "is_latest" INTEGER NOT NULL DEFAULT 0
            )
            """
        )
        cur.execute(
            """
            CREATE TABLE "unii_term" (
                "id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "code" VARCHAR(64) NOT NULL,
                "name" TEXT NOT NULL,
                "version_mask_lo" INTEGER NOT NULL DEFAULT 0,
                "version_mask_hi" INTEGER NOT NULL DEFAULT 0
            )
            """
        )

        # Insert version metadata
        cur.executemany(
            'INSERT INTO "loinc_version" (bit_index, version, is_latest) VALUES (?, ?, ?)',
            [(i, v, 1 if i == len(loinc_versions) - 1 else 0) for i, v in enumerate(loinc_versions)],
        )
        cur.executemany(
            'INSERT INTO "ndf_rt_version" (bit_index, version, is_latest) VALUES (?, ?, ?)',
            [(i, v, 1 if i == len(ndf_versions) - 1 else 0) for i, v in enumerate(ndf_versions)],
        )
        cur.executemany(
            'INSERT INTO "unii_version" (bit_index, version, is_latest) VALUES (?, ?, ?)',
            [(i, v, 1 if i == len(unii_versions) - 1 else 0) for i, v in enumerate(unii_versions)],
        )

        # Insert deduplicated terms
        cur.executemany(
            'INSERT INTO "loinc_term" (code, version_mask_lo, version_mask_hi) VALUES (?, ?, ?)',
            [(code, m[0], m[1]) for code, m in sorted(loinc_masks.items())],
        )
        cur.executemany(
            'INSERT INTO "ndf_rt_term" (code, name, version_mask_lo, version_mask_hi) VALUES (?, ?, ?, ?)',
            [(code, name, m[0], m[1]) for (code, name), m in sorted(ndf_masks.items())],
        )
        cur.executemany(
            'INSERT INTO "unii_term" (code, name, version_mask_lo, version_mask_hi) VALUES (?, ?, ?, ?)',
            [(code, name, m[0], m[1]) for (code, name), m in sorted(unii_masks.items())],
        )

        # Indexes
        cur.execute('CREATE INDEX "idx_ndf_rt_term_code" ON "ndf_rt_term" ("code")')
        cur.execute('CREATE INDEX "idx_ndf_rt_term_name" ON "ndf_rt_term" ("name")')
        cur.execute('CREATE INDEX "idx_unii_term_code" ON "unii_term" ("code")')
        cur.execute('CREATE INDEX "idx_unii_term_name" ON "unii_term" ("name")')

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
    parser = argparse.ArgumentParser(
        description="Build deduplicated multi-version LOINC, NDF-RT, and UNII tables in cdisc_setting.db"
    )
    parser.add_argument(
        "--db",
        type=Path,
        default=repo_root / "PatChes" / "Assets" / "cdisc_setting.db",
        help="Path to cdisc_setting.db",
    )
    parser.add_argument(
        "--data-dir",
        type=Path,
        default=repo_root / "Pinnacle21" / "configs" / "data",
        help="Path to Pinnacle21/configs/data directory",
    )
    parser.add_argument("--no-backup", action="store_true", help="Do not create a .db.bak backup")
    args = parser.parse_args()
    build(args.db, args.data_dir, backup=not args.no_backup)


if __name__ == "__main__":
    main()
