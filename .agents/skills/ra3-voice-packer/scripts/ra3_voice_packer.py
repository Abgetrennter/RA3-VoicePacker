#!/usr/bin/env python3
r"""
RA3-VoicePacker standalone CLI (Python 3 stdlib only, zero pip dependencies).

Builds and repacks slot-free Red Alert 3 (1.12 offline single-player) voice packs
using AdditionalMaps\mapmetadata_<unique>.* manifests so they coexist cleanly with
large mods without colliding on data\mod.manifest.
"""

from __future__ import annotations

import argparse
import csv
import os
import re
import shutil
import struct
import subprocess
import sys
import tempfile
import wave
import xml.etree.ElementTree as ET
from pathlib import Path
from typing import Dict, List, Optional, Sequence, Tuple

SUPPORTED_AUDIO_EXTS = {".wav", ".mp3", ".m4a", ".wma", ".aac"}
MAPPING_FILE_NAMES = ("mapping.csv", "映射表.csv")
STREAM_EXTS = (".manifest", ".bin", ".relo", ".imp")
RESERVED_SUFFIXES = {
    "mod", "global", "static", "audio", "locale", "worldbuilder",
    "mapmetadata", "mod_l", "mod_m",
}
SAFE_AUDIO_TYPES = {
    "audiofile", "audioevent", "multisound", "audiosettings",
    "dynamicaudioeventinfo", "ambientstream", "musictrack", "dialogevent",
    "musicpalette", "audiolod", "audioeventinfo",
}
WARNING_AUDIO_TYPES = {"evaevent", "evasettings"}

ASSET_ID_RE = re.compile(r"^[A-Za-z_][A-Za-z0-9_]*$")
SUFFIX_RE = re.compile(r"^[a-z0-9_]{1,48}$")


# ==================== Binary Formats: RefPack, BIG4, v6 Manifest ====================

def is_refpack(data: bytes) -> bool:
    return len(data) >= 5 and (data[0] & 0x3E) == 0x10 and data[1] == 0xFB


def decompress_refpack(data: bytes) -> bytes:
    if not is_refpack(data):
        return data
    flags = data[0]
    pos = 2
    size_bytes = 4 if (flags & 0x80) else 3
    if flags & 0x01:
        pos += size_bytes
    if pos + size_bytes > len(data):
        raise ValueError("Truncated RefPack header.")
    uncompressed_size = int.from_bytes(data[pos:pos + size_bytes], "big")
    pos += size_bytes

    out = bytearray()
    n = len(data)
    while pos < n:
        b0 = data[pos]
        pos += 1
        if b0 < 0x80:
            b1 = data[pos]
            pos += 1
            plain = b0 & 0x03
            if plain:
                out.extend(data[pos:pos + plain])
                pos += plain
            copy_len = ((b0 & 0x1C) >> 2) + 3
            copy_off = ((b0 & 0x60) << 3) + b1 + 1
            for _ in range(copy_len):
                out.append(out[-copy_off])
        elif b0 < 0xC0:
            b1 = data[pos]
            b2 = data[pos + 1]
            pos += 2
            plain = (b1 & 0xC0) >> 6
            if plain:
                out.extend(data[pos:pos + plain])
                pos += plain
            copy_len = (b0 & 0x3F) + 4
            copy_off = ((b1 & 0x3F) << 8) + b2 + 1
            for _ in range(copy_len):
                out.append(out[-copy_off])
        elif b0 < 0xE0:
            b1, b2, b3 = data[pos], data[pos + 1], data[pos + 2]
            pos += 3
            plain = b0 & 0x03
            if plain:
                out.extend(data[pos:pos + plain])
                pos += plain
            copy_len = ((b0 & 0x0C) << 6) + b3 + 5
            copy_off = ((b0 & 0x10) << 12) + (b1 << 8) + b2 + 1
            for _ in range(copy_len):
                out.append(out[-copy_off])
        elif b0 < 0xFC:
            plain = ((b0 & 0x1F) + 1) * 4
            out.extend(data[pos:pos + plain])
            pos += plain
        else:
            plain = b0 & 0x03
            if plain:
                out.extend(data[pos:pos + plain])
                pos += plain
            break

    if len(out) != uncompressed_size:
        raise ValueError(f"RefPack size mismatch: expected {uncompressed_size}, got {len(out)}")
    return bytes(out)


def normalize_big_path(p: str) -> str:
    return p.replace("/", "\\").lstrip("\\")


def read_big_entries(big_path: Path) -> List[Tuple[str, int, int]]:
    with big_path.open("rb") as f:
        hdr = f.read(16)
        if len(hdr) < 16 or hdr[:4] != b"BIG4":
            raise ValueError(f"Not a BIG4 archive: {big_path}")
        entry_count, data_start = struct.unpack(">II", hdr[8:16])
        table = f.read(data_start - 16)
    entries: List[Tuple[str, int, int]] = []
    pos = 0
    for _ in range(entry_count):
        off, sz = struct.unpack_from(">II", table, pos)
        pos += 8
        nul = table.index(0, pos)
        name = normalize_big_path(table[pos:nul].decode("ascii", errors="replace"))
        pos = nul + 1
        entries.append((name, off, sz))
    return entries


def write_big(output_path: Path, entries: Sequence[Tuple[str, bytes]]) -> int:
    output_path.parent.mkdir(parents=True, exist_ok=True)
    enc_paths = [normalize_big_path(p).encode("ascii") for p, _ in entries]
    table_size = sum(8 + len(ep) + 1 for ep in enc_paths)
    data_start = 16 + table_size
    total_size = data_start + sum(len(d) for _, d in entries)
    if total_size > 0xFFFFFFFF:
        raise ValueError("BIG4 archive exceeds 4 GiB limit.")

    with output_path.open("wb") as f:
        f.write(b"BIG4")
        f.write(struct.pack("<I", total_size))
        f.write(struct.pack(">II", len(entries), data_start))
        cur = data_start
        for ep, (_, payload) in zip(enc_paths, entries):
            f.write(struct.pack(">II", cur, len(payload)))
            f.write(ep + b"\x00")
            cur += len(payload)
        for _, payload in entries:
            f.write(payload)
    return total_size


def parse_manifest(raw: bytes) -> dict:
    data = decompress_refpack(raw)
    if len(data) < 48:
        raise ValueError(f"Manifest too short: {len(data)}B")
    big_endian, linked, version = struct.unpack_from("<BBH", data, 0)
    (
        stream_checksum, all_types_hash, asset_count, total_inst,
        max_inst, max_relo, max_imp,
        ref_buf_sz, ref_man_sz, name_buf_sz, src_buf_sz,
    ) = struct.unpack_from("<11I", data, 4)

    info = {
        "big_endian": big_endian,
        "linked": linked,
        "version": version,
        "asset_count": asset_count,
        "ref_buf_sz": ref_buf_sz,
        "ref_man_sz": ref_man_sz,
        "name_buf_sz": name_buf_sz,
        "src_buf_sz": src_buf_sz,
        "referenced_manifests": [],
        "type_counts": {},
    }
    if big_endian != 0 or version != 6:
        return info

    ref_man_start = 48 + asset_count * 48 + ref_buf_sz
    name_start = ref_man_start + ref_man_sz
    ref_man_buf = data[ref_man_start:name_start]
    name_buf = data[name_start:name_start + name_buf_sz]

    p = 0
    while p < len(ref_man_buf):
        kind = ref_man_buf[p]
        p += 1
        nul = ref_man_buf.find(b"\x00", p)
        if nul < 0:
            name = ref_man_buf[p:].decode("ascii", errors="replace")
            if name:
                info["referenced_manifests"].append((kind, name))
            break
        info["referenced_manifests"].append((kind, ref_man_buf[p:nul].decode("ascii", errors="replace")))
        p = nul + 1

    type_counts: Dict[str, int] = {}
    for i in range(asset_count):
        rec_off = 48 + i * 48
        type_id = struct.unpack_from("<I", data, rec_off)[0]
        name_off = struct.unpack_from("<I", data, rec_off + 24)[0]
        nul = name_buf.find(b"\x00", name_off)
        raw_name = name_buf[name_off:nul if nul >= 0 else len(name_buf)].decode("ascii", errors="replace")
        tname = raw_name.split(":", 1)[0] if ":" in raw_name else f"0x{type_id:08X}"
        type_counts[tname] = type_counts.get(tname, 0) + 1
    info["type_counts"] = type_counts
    return info


def strip_referenced_manifest_names(raw: bytes) -> bytes:
    data = decompress_refpack(raw)
    big_endian, _, version = struct.unpack_from("<BBH", data, 0)
    if big_endian != 0 or version != 6:
        raise ValueError(f"Unsupported manifest format (v{version}, BE={big_endian}).")
    asset_count = struct.unpack_from("<I", data, 12)[0]
    ref_buf_sz, ref_man_sz = struct.unpack_from("<II", data, 32)
    if ref_man_sz == 0:
        return data
    ref_man_start = 48 + asset_count * 48 + ref_buf_sz
    ref_man_end = ref_man_start + ref_man_sz
    out = bytearray(data[:ref_man_start] + data[ref_man_end:])
    struct.pack_into("<I", out, 36, 0)
    return bytes(out)


# ==================== Naming & EVA Catalog ====================

def normalize_stream_name(raw: str) -> str:
    s = (raw or "").strip().lower()
    if s.startswith("mapmetadata_"):
        s = s[len("mapmetadata_"):]
    if not SUFFIX_RE.match(s):
        raise ValueError(f"Invalid stream suffix '{raw}': must match [a-z0-9_]{{1,48}}.")
    if s in RESERVED_SUFFIXES:
        raise ValueError(f"Reserved stream name 'mapmetadata_{s}' is forbidden.")
    return "mapmetadata_" + s


def suggest_suffix(raw: str) -> str:
    cleaned = re.sub(r"[^a-z0-9]+", "_", raw.strip().lower()).strip("_")
    if cleaned.startswith("mapmetadata_"):
        cleaned = cleaned[len("mapmetadata_"):].strip("_")
    if not cleaned or cleaned in RESERVED_SUFFIXES:
        cleaned = "voicepack"
    if not cleaned.startswith("00_"):
        cleaned = "00_" + cleaned
    return cleaned[:40].rstrip("_")


def _norm_key(s: str) -> str:
    return s.strip().replace("-", "_").replace(" ", "_").replace("－", "_").replace("　", "_").lower()


class EvaCatalog:
    def __init__(self) -> None:
        self.entries: List[Tuple[str, str, str, str]] = []
        self.by_id: Dict[str, Tuple[str, str, str, str]] = {}
        self.by_key: Dict[str, List[Tuple[str, str, str, str]]] = {}

        csv_path = Path(__file__).resolve().parent.parent / "references" / "eva-ids.csv"
        if not csv_path.exists():
            return

        label_groups: Dict[str, List[Tuple[str, str, str, str]]] = {}
        with csv_path.open("r", encoding="utf-8-sig", newline="") as f:
            for row in csv.DictReader(f):
                entry = (
                    row["audio_file_id"].strip(),
                    row["faction"].strip(),
                    row["event_label"].strip(),
                    row["chinese_alias"].strip(),
                )
                self.entries.append(entry)
                self.by_id[entry[0].lower()] = entry
                self._add_key(entry[3], entry)
                label_groups.setdefault(entry[2], []).append(entry)

        for label, group in label_groups.items():
            for entry in group:
                self._add_key(label, entry)
                if len(group) > 1:
                    self._add_key("通用_" + label, entry)

    def _add_key(self, key: str, entry: Tuple[str, str, str, str]) -> None:
        nk = _norm_key(key)
        bucket = self.by_key.setdefault(nk, [])
        if all(x[0].lower() != entry[0].lower() for x in bucket):
            bucket.append(entry)

    def lookup_id(self, audio_id: str) -> Optional[Tuple[str, str, str, str]]:
        return self.by_id.get(audio_id.lower())

    def resolve_readable(self, name: str) -> List[Tuple[str, str, str, str]]:
        return self.by_key.get(_norm_key(name), [])


def is_eva_id(audio_id: str) -> bool:
    low = audio_id.lower()
    return low.startswith("aeva_") or low.startswith("seva_") or low.startswith("ieva_")


def resolve_channels(audio_id: str, mode: str) -> int:
    if mode == "stereo":
        return 2
    if mode == "mono":
        return 1
    return 2 if is_eva_id(audio_id) else 1


# ==================== Mode 1: Inspect & Repack Existing .big ====================

def inspect_big(big_path: Path) -> dict:
    entries = read_big_entries(big_path)
    manifests = [e for e in entries if e[0].lower().endswith(".manifest")]
    claimed_prefixes = {e[0][:-len(".manifest")].lower() for e in manifests}

    severity = "Safe"
    active_streams = []
    empty_stubs = []
    messages = []

    def escalate(level: str) -> None:
        nonlocal severity
        order = {"Safe": 0, "Warning": 1, "Blocked": 2}
        if order[level] > order[severity]:
            severity = level

    with big_path.open("rb") as f:
        for mpath, off, sz in manifests:
            prefix = mpath[:-len(".manifest")]
            f.seek(off)
            parsed = parse_manifest(f.read(sz))
            if parsed["big_endian"] != 0 or parsed["version"] != 6:
                escalate("Blocked")
                messages.append(f"[BLOCK] {mpath}: unsupported manifest v{parsed['version']} (only RA3 1.12 v6 LE supported).")
                continue
            if parsed["asset_count"] == 0:
                empty_stubs.append(prefix)
                continue

            cdata_prefix = (prefix + "\\cdata\\").lower()
            cdata_count = sum(1 for p, _, _ in entries if p.lower().startswith(cdata_prefix))
            active_streams.append({
                "manifest_path": mpath,
                "prefix": prefix,
                "asset_count": parsed["asset_count"],
                "referenced_manifests": parsed["referenced_manifests"],
                "type_counts": parsed["type_counts"],
                "cdata_count": cdata_count,
            })

            if any(k == 2 for k, _ in parsed["referenced_manifests"]):
                escalate("Blocked")
                messages.append(f"[BLOCK] {mpath}: contains Patch stream reference (kind=2).")
            refs = [n for k, n in parsed["referenced_manifests"] if k == 1]
            if refs:
                messages.append(f"[AUTO-FIX] {mpath}: will strip ReferencedManifestName ({', '.join(refs)}) to prevent 0x0061D671 crash.")

            blocked_types = []
            warn_types = []
            for t in parsed["type_counts"]:
                tl = t.lower()
                if tl in SAFE_AUDIO_TYPES or tl.startswith("musicscript"):
                    continue
                if tl in WARNING_AUDIO_TYPES:
                    warn_types.append(t)
                else:
                    blocked_types.append(t)

            if blocked_types:
                escalate("Blocked")
                messages.append(f"[BLOCK] {mpath}: contains non-audio asset types ({', '.join(blocked_types[:6])}).")
            elif warn_types:
                escalate("Warning")
                messages.append(f"[WARN] {mpath}: contains {'/'.join(warn_types)} definitions (repackable; verify with EVA-modifying mods).")

    if not active_streams and severity != "Blocked":
        escalate("Blocked")
        messages.append("[BLOCK] No non-empty audio manifest stream found.")

    if empty_stubs:
        messages.append(f"[AUTO-FIX] Will drop {len(empty_stubs)} empty 0-asset stub stream(s): {', '.join(empty_stubs)}.")

    def belongs_to_stream(epath: str) -> bool:
        low = epath.lower()
        for pref in claimed_prefixes:
            if any(low == pref + ext for ext in STREAM_EXTS) or low.startswith(pref + "\\cdata\\"):
                return True
        return False

    dropped_others = [p for p, _, _ in entries if not belongs_to_stream(p)]
    if dropped_others:
        messages.append(f"[AUTO-CLEAN] Will skip {len(dropped_others)} loose file(s) (e.g. {', '.join(dropped_others[:3])}).")

    return {
        "big_path": str(big_path),
        "total_entries": len(entries),
        "severity": severity,
        "active_streams": active_streams,
        "empty_stubs": empty_stubs,
        "dropped_others": dropped_others,
        "messages": messages,
    }


def repack_big(input_big: Path, output_big: Path, suffix: str) -> dict:
    stream_name = normalize_stream_name(suffix)
    if input_big.resolve() == output_big.resolve():
        raise ValueError("Output path must differ from input path.")

    report = inspect_big(input_big)
    if report["severity"] == "Blocked":
        raise RuntimeError("Input .big blocked by safety checks:\n" + "\n".join(report["messages"]))

    entries = read_big_entries(input_big)
    entry_map = {p.lower(): (p, off, sz) for p, off, sz in entries}
    out_entries: List[Tuple[str, bytes]] = []
    out_streams: List[str] = []
    stripped_refs = 0

    with input_big.open("rb") as f:
        def read_entry(rec: Tuple[str, int, int]) -> bytes:
            f.seek(rec[1])
            return f.read(rec[2])

        for idx, st in enumerate(report["active_streams"]):
            target_name = stream_name if idx == 0 else f"{stream_name}_{idx + 1}"
            target_prefix = f"data\\additionalmaps\\{target_name}"
            out_streams.append(target_name)

            raw_man = read_entry(entry_map[st["manifest_path"].lower()])
            clean_man = strip_referenced_manifest_names(raw_man)
            stripped_refs += len(st["referenced_manifests"])
            out_entries.append((target_prefix + ".manifest", clean_man))

            for ext in (".bin", ".relo", ".imp"):
                key = (st["prefix"] + ext).lower()
                if key in entry_map:
                    out_entries.append((target_prefix + ext, read_entry(entry_map[key])))

            src_cdata = (st["prefix"] + "\\cdata\\").lower()
            dst_cdata = target_prefix + "\\cdata\\"
            for p, off, sz in entries:
                if p.lower().startswith(src_cdata):
                    rel = p[len(src_cdata):]
                    f.seek(off)
                    out_entries.append((dst_cdata + rel, f.read(sz)))

    out_bytes = write_big(output_big, out_entries)
    return {
        "output_big": str(output_big),
        "entry_count": len(out_entries),
        "output_bytes": out_bytes,
        "stripped_refs": stripped_refs,
        "output_streams": out_streams,
    }


# ==================== Mode 2: Scan & SDK Build ====================

def scan_audio_folder(folder: Path, channel_mode: str, catalog: EvaCatalog) -> dict:
    folder = folder.resolve()
    if not folder.is_dir():
        raise FileNotFoundError(f"Audio folder not found: {folder}")

    items = []
    errors = []
    seen_ids = set()
    mapped_sources = set()

    def register(target_id: str, src: Path, rel: str, source_kind: str, label: str = "") -> None:
        err = None
        if not ASSET_ID_RE.match(target_id):
            err = f"Invalid AudioFile ID '{target_id}'"
            errors.append(f"{rel}: {err}")
        elif target_id.lower() in seen_ids:
            err = f"Duplicate AudioFile ID '{target_id}'"
            errors.append(f"{rel}: {err}")
        else:
            seen_ids.add(target_id.lower())

        if not label:
            hit = catalog.lookup_id(target_id)
            if hit:
                label = f"{hit[1]}：{hit[2]}"

        items.append({
            "id": target_id,
            "source": str(src),
            "rel": rel,
            "channels": resolve_channels(target_id, channel_mode),
            "match_source": source_kind,
            "label": label,
            "error": err,
        })

    mapping_file = next((folder / n for n in MAPPING_FILE_NAMES if (folder / n).is_file()), None)
    if mapping_file:
        with mapping_file.open("r", encoding="utf-8-sig", newline="") as f:
            for line_no, row in enumerate(csv.reader(f), start=1):
                if not row:
                    continue
                c0 = row[0].strip()
                if not c0 or c0.startswith("#"):
                    continue
                if c0.lower() in {"音频文件", "source", "file"}:
                    continue
                if len(row) < 2 or not row[1].strip():
                    errors.append(f"{mapping_file.name}:{line_no}: missing target ID.")
                    continue
                src = Path(c0) if Path(c0).is_absolute() else (folder / c0)
                src = src.resolve()
                if not src.is_file():
                    errors.append(f"{mapping_file.name}:{line_no}: audio file not found '{c0}'.")
                    continue
                if src.suffix.lower() not in SUPPORTED_AUDIO_EXTS:
                    errors.append(f"{mapping_file.name}:{line_no}: unsupported extension '{c0}'.")
                    continue
                mapped_sources.add(str(src).lower())
                rel = str(src.relative_to(folder)) if str(src).lower().startswith(str(folder).lower() + os.sep) else src.name
                for tok in re.split(r"[;|]", row[1].strip()):
                    tok = tok.strip()
                    if not tok:
                        continue
                    matches = catalog.resolve_readable(tok)
                    if matches:
                        for m in matches:
                            register(m[0], src, rel, "mapping.csv(alias)", f"{m[1]}：{m[2]}")
                    else:
                        register(tok, src, rel, "mapping.csv")

    for p in sorted(folder.rglob("*"), key=lambda x: str(x).lower()):
        if not p.is_file() or p.suffix.lower() not in SUPPORTED_AUDIO_EXTS:
            continue
        full = p.resolve()
        if str(full).lower() in mapped_sources:
            continue
        rel = str(full.relative_to(folder))
        stem = full.stem
        matches = catalog.resolve_readable(stem)
        if matches:
            kind = f"中文通用名({len(matches)}阵营)" if len(matches) > 1 else "中文副官名"
            for m in matches:
                register(m[0], full, rel, kind, f"{m[1]}：{m[2]}")
        elif ASSET_ID_RE.match(stem):
            register(stem, full, rel, "ID 文件名")
        else:
            err = f"Unrecognized filename '{stem}': use official AudioFile ID, built-in Chinese EVA alias, or mapping.csv."
            errors.append(f"{rel}: {err}")
            items.append({"id": stem, "source": str(full), "rel": rel, "channels": 1, "match_source": "unknown", "label": "", "error": err})

    if not items and not errors:
        errors.append("No supported audio files found (.wav/.mp3/.m4a/.wma/.aac).")

    return {"mapping_file": str(mapping_file) if mapping_file else None, "items": items, "errors": errors}


def transcode_to_48k_pcm_wav(src: Path, dst: Path, channels: int) -> None:
    dst.parent.mkdir(parents=True, exist_ok=True)
    ffmpeg = shutil.which("ffmpeg")
    if ffmpeg:
        cmd = [
            ffmpeg, "-y", "-v", "error", "-i", str(src),
            "-ar", "48000", "-ac", str(channels), "-sample_fmt", "s16",
            "-f", "wav", str(dst),
        ]
        res = subprocess.run(cmd, capture_output=True, text=True)
        if res.returncode != 0:
            raise RuntimeError(f"ffmpeg failed on {src}: {res.stderr.strip()}")
        return

    # Fallback without ffmpeg: allow already-compliant 48kHz 16-bit PCM WAV
    if src.suffix.lower() == ".wav":
        with wave.open(str(src), "rb") as w:
            if w.getframerate() == 48000 and w.getsampwidth() == 2 and w.getnchannels() == channels and w.getcomptype() == "NONE":
                shutil.copy2(src, dst)
                return
    raise RuntimeError(
        f"Cannot transcode '{src.name}' to 48kHz 16-bit {channels}ch PCM WAV without ffmpeg on PATH. "
        "Install ffmpeg (e.g. scoop install ffmpeg) or use the RA3VoicePacker GUI."
    )


def build_from_audio_folder(
    audio_dir: Path, sdk_dir: Path, output_big: Path, suffix: str, channel_mode: str, catalog: EvaCatalog
) -> dict:
    bab_exe = sdk_dir / "tools" / "BinaryAssetBuilder.exe"
    audio_plugin = sdk_dir / "tools" / "BinaryAssetBuilder.AudioCompiler.dll"
    if not bab_exe.is_file() or not audio_plugin.is_file():
        raise FileNotFoundError(f"Invalid EA Mod SDK directory '{sdk_dir}': missing tools\\BinaryAssetBuilder.exe or AudioCompiler.dll.")

    stream_name = normalize_stream_name(suffix)
    scan = scan_audio_folder(audio_dir, channel_mode, catalog)
    if scan["errors"]:
        raise RuntimeError("Audio folder validation failed:\n" + "\n".join(scan["errors"][:10]))

    with tempfile.TemporaryDirectory(prefix="ra3vp_skill_") as tmp:
        tmp_root = Path(tmp)
        tmp_audio = tmp_root / "audio"
        tmp_sounds = tmp_audio / "sounds"
        tmp_data = tmp_root / "data"
        tmp_addmaps = tmp_data / "additionalmaps"
        tmp_built = tmp_root / "built"
        tmp_sounds.mkdir(parents=True)
        tmp_addmaps.mkdir(parents=True)
        tmp_built.mkdir(parents=True)

        cache: Dict[Tuple[str, int], Path] = {}
        for item in scan["items"]:
            dst_wav = tmp_sounds / f"{item['id']}.wav"
            key = (item["source"].lower(), item["channels"])
            if key in cache:
                shutil.copy2(cache[key], dst_wav)
            else:
                transcode_to_48k_pcm_wav(Path(item["source"]), dst_wav, item["channels"])
                cache[key] = dst_wav

        # Generate <Includes />-empty XML
        ns = "uri:ea.com:eala:asset"
        ET.register_namespace("", ns)
        root = ET.Element(f"{{{ns}}}AssetDeclaration")
        ET.SubElement(root, f"{{{ns}}}Includes")
        for item in scan["items"]:
            ET.SubElement(
                root,
                f"{{{ns}}}AudioFile",
                {
                    "id": item["id"],
                    "File": f"AUDIO:sounds\\{item['id']}.wav",
                    "PCCompression": "XAS",
                    "PCSampleRate": "48000",
                    "IsStreamedOnPC": "false",
                },
            )
        xml_path = tmp_addmaps / f"{stream_name}.xml"
        ET.ElementTree(root).write(xml_path, encoding="utf-8", xml_declaration=True)

        cmd = [
            str(bab_exe),
            str(xml_path),
            f"/od:{tmp_built}",
            f"/iod:{tmp_built}",
            "/csc:false", "/ls:true", "/osh:false", "/pc:true", "/res:true",
            "/slowclean:true", "/ss:true",
            r"/art:.\Art",
            rf"/audio:{tmp_audio};.\Audio",
            rf"/data:{tmp_data};.;.\SageXml",
        ]
        res = subprocess.run(cmd, cwd=str(sdk_dir), capture_output=True, text=True)
        if res.returncode != 0:
            raise RuntimeError(f"BinaryAssetBuilder failed (exit {res.returncode}):\n{res.stdout[-1500:]}\n{res.stderr[-1000:]}")

        built_prefix = tmp_built / "additionalmaps" / stream_name
        if not (built_prefix.with_suffix(".manifest")).is_file():
            built_prefix = tmp_built / "data" / "additionalmaps" / stream_name
        man_file = built_prefix.with_suffix(".manifest")
        if not man_file.is_file():
            raise RuntimeError(f"BAB did not emit expected manifest: {man_file}")

        man_bytes = man_file.read_bytes()
        parsed = parse_manifest(man_bytes)
        if parsed["version"] != 6:
            raise RuntimeError(f"Unexpected manifest version v{parsed['version']}.")
        if parsed["ref_man_sz"] != 0:
            man_bytes = strip_referenced_manifest_names(man_bytes)

        arc_prefix = f"data\\additionalmaps\\{stream_name}"
        entries: List[Tuple[str, bytes]] = [(arc_prefix + ".manifest", man_bytes)]
        for ext in (".bin", ".relo", ".imp"):
            comp = built_prefix.with_suffix(ext)
            if comp.is_file():
                entries.append((arc_prefix + ext, comp.read_bytes()))

        cdata_dir = built_prefix / "cdata"
        cdata_files = sorted(cdata_dir.glob("*.cdata"), key=lambda x: x.name.lower()) if cdata_dir.is_dir() else []
        if not cdata_files:
            raise RuntimeError("BAB output contains no .cdata audio chunks.")
        for cf in cdata_files:
            entries.append((f"{arc_prefix}\\cdata\\{cf.name}", cf.read_bytes()))

        out_bytes = write_big(output_big, entries)
        return {
            "output_big": str(output_big),
            "stream_name": stream_name,
            "audio_count": len(scan["items"]),
            "cdata_count": len(cdata_files),
            "entry_count": len(entries),
            "output_bytes": out_bytes,
            "ref_man_sz": 0,
        }


# ==================== Skudef Helper & Template Export ====================

def attach_skudef(skudef_path: Path, big_path: Path) -> str:
    skudef_path = skudef_path.resolve()
    big_path = big_path.resolve()
    if not skudef_path.is_file():
        raise FileNotFoundError(f"Skudef not found: {skudef_path}")

    sdir = skudef_path.parent
    if big_path.parent == sdir:
        big_ref = big_path.name
    elif str(big_path).lower().startswith(str(sdir).lower() + os.sep):
        big_ref = str(big_path.relative_to(sdir))
    else:
        big_ref = str(big_path)

    line_to_add = f"add-big {big_ref}"
    lines = skudef_path.read_text(encoding="utf-8").splitlines()
    if any(l.strip().lower() == line_to_add.lower() for l in lines):
        return f"Already present: '{line_to_add}' in {skudef_path.name}."

    bak = Path(str(skudef_path) + ".bak")
    if not bak.exists():
        shutil.copy2(skudef_path, bak)

    insert_idx = 0
    for i, l in enumerate(lines):
        if l.strip().lower().startswith("mod-game"):
            insert_idx = i + 1
            break
    lines.insert(insert_idx, line_to_add)
    skudef_path.write_text("\n".join(lines) + "\n", encoding="utf-8")
    return f"Added '{line_to_add}' to {skudef_path.name} (backup: {bak.name})."


def export_template(output_csv: Path, catalog: EvaCatalog) -> int:
    output_csv.parent.mkdir(parents=True, exist_ok=True)
    with output_csv.open("w", encoding="utf-8-sig", newline="") as f:
        f.write("# RA3-VoicePacker 音频映射表模板（放入音频目录并命名为 mapping.csv 即可生效）\n")
        f.write("# 第1列填音频文件名（留空自动跳过），第2列填目标 AudioFile ID（支持 ; 分隔多 ID 或写中文别名）\n")
        w = csv.writer(f)
        w.writerow(["音频文件", "目标ID", "阵营", "中文说明"])
        for aid, faction, label, _ in catalog.entries:
            w.writerow(["", aid, faction, label])
    return len(catalog.entries)


# ==================== CLI Entrypoint ====================

def main(argv: Optional[Sequence[str]] = None) -> int:
    parser = argparse.ArgumentParser(description="RA3 1.12 slot-free voice pack CLI")
    sub = parser.add_subparsers(dest="cmd", required=True)

    p_insp = sub.add_parser("inspect", help="Inspect an existing voice .big archive")
    p_insp.add_argument("input_big", type=Path)

    p_rep = sub.add_parser("repack", help="Repack an existing voice .big into AdditionalMaps format (no SDK)")
    p_rep.add_argument("input_big", type=Path)
    p_rep.add_argument("-o", "--output", type=Path, required=True)
    p_rep.add_argument("--suffix", type=str, default=None)
    p_rep.add_argument("--skudef", type=Path, default=None)

    p_scan = sub.add_parser("scan", help="Preview audio folder ID/alias/mapping.csv resolution")
    p_scan.add_argument("audio_dir", type=Path)
    p_scan.add_argument("--channel-mode", choices=["auto", "stereo", "mono"], default="auto")

    p_bld = sub.add_parser("build", help="Compile audio folder into AdditionalMaps .big via user's EA Mod SDK")
    p_bld.add_argument("audio_dir", type=Path)
    p_bld.add_argument("--sdk", type=Path, required=True)
    p_bld.add_argument("-o", "--output", type=Path, required=True)
    p_bld.add_argument("--suffix", type=str, default=None)
    p_bld.add_argument("--channel-mode", choices=["auto", "stereo", "mono"], default="auto")
    p_bld.add_argument("--skudef", type=Path, default=None)

    p_tpl = sub.add_parser("export-template", help="Export EVA mapping.csv template")
    p_tpl.add_argument("-o", "--output", type=Path, required=True)

    p_sku = sub.add_parser("attach-skudef", help="Safely insert add-big into a Mod .skudef")
    p_sku.add_argument("skudef", type=Path)
    p_sku.add_argument("big_file", type=Path)

    args = parser.parse_args(argv)
    catalog = EvaCatalog()

    if args.cmd == "inspect":
        rep = inspect_big(args.input_big)
        print(f"Archive:  {rep['big_path']} ({rep['total_entries']} entries)")
        print(f"Severity: {rep['severity']}")
        for s in rep["active_streams"]:
            types = ", ".join(f"{k}:{v}" for k, v in s["type_counts"].items())
            print(f"  Stream: {s['manifest_path']} ({s['asset_count']} assets, {s['cdata_count']} cdata | {types})")
        for m in rep["messages"]:
            print(" ", m)
        return 0 if rep["severity"] != "Blocked" else 2

    if args.cmd == "repack":
        suffix = args.suffix or suggest_suffix(args.input_big.stem)
        res = repack_big(args.input_big, args.output, suffix)
        print(f"Repacked: {res['output_big']} ({res['entry_count']} entries, {res['output_bytes'] / 1048576:.2f} MB)")
        print(f"Streams:  {', '.join(res['output_streams'])} (stripped refs: {res['stripped_refs']})")
        if args.skudef:
            print(attach_skudef(args.skudef, args.output))
        return 0

    if args.cmd == "scan":
        scan = scan_audio_folder(args.audio_dir, args.channel_mode, catalog)
        if scan["mapping_file"]:
            print(f"Mapping:  {scan['mapping_file']}")
        print(f"Mapped:   {len(scan['items'])} item(s), Errors: {len(scan['errors'])}")
        for it in scan["items"]:
            lbl = f" [{it['label']}]" if it["label"] else ""
            status = "OK" if not it["error"] else f"ERR: {it['error']}"
            print(f"  {it['id']}{lbl} <- {it['rel']} ({it['match_source']}, {it['channels']}ch) [{status}]")
        for e in scan["errors"]:
            print(f"  ERROR: {e}")
        return 0 if not scan["errors"] else 2

    if args.cmd == "build":
        suffix = args.suffix or suggest_suffix(args.audio_dir.name)
        res = build_from_audio_folder(args.audio_dir, args.sdk, args.output, suffix, args.channel_mode, catalog)
        print(f"Built:    {res['output_big']} ({res['audio_count']} audio, {res['cdata_count']} cdata, {res['output_bytes'] / 1048576:.2f} MB)")
        print(f"Stream:   {res['stream_name']} (refManSize={res['ref_man_sz']})")
        if args.skudef:
            print(attach_skudef(args.skudef, args.output))
        return 0

    if args.cmd == "export-template":
        cnt = export_template(args.output, catalog)
        print(f"Exported {cnt} verified RA3 1.12 EVA entries to {args.output}")
        return 0

    if args.cmd == "attach-skudef":
        print(attach_skudef(args.skudef, args.big_file))
        return 0

    return 1


if __name__ == "__main__":
    sys.exit(main())
