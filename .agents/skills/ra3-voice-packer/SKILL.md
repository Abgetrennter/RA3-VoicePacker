---
name: ra3-voice-packer
description: >-
  Build or repack slot-free Red Alert 3 (1.12 offline single-player) voice packs
  that coexist cleanly with large mods via AdditionalMaps\mapmetadata_<unique>.*
  manifests. Use when the user asks to convert or fix an existing RA3 voice .big
  so it stops overriding or crashing a mod, compile custom audio files (.mp3/.wav/
  .m4a/.wma/.aac) into an RA3 voice .big using their EA Mod SDK / MODSDK-X, map
  Chinese readable EVA voice names to RA3 AudioFile IDs, export a mapping.csv
  template, or safely mount a voice .big into RA3 1.12's language .skudef
  (auto-selected from the Windows registry).
---

# RA3 1.12 Slot-Free Voice Packer Skill

Use the bundled zero-dependency CLI script [ra3_voice_packer.py](./scripts/ra3_voice_packer.py) to execute all binary operations deterministically instead of writing ad-hoc scripts.

Only offline single-player Red Alert 3 (1.12) voice packs are in scope. Never bundle or modify EA Mod SDK files.

## Core Engine Guardrails (Do Not Violate)

1. **Empty `ReferencedManifestNameBuffer` (`<Includes />`)**: Every `AdditionalMaps\mapmetadata_*.manifest` MUST have `ReferencedManifestNameBufferSize == 0`. Referencing `static`/`global`/`audio` causes RA3 1.12 to skip `global.manifest` during boot and crash at `0x0061D671`. The script strips/enforces this automatically.
2. **Unique Stream Name (`00_` loads early to win `AudioFile` slots)**: Never output `mapmetadata_mod`, `mapmetadata_global`, `mapmetadata_static`, or `mapmetadata_audio`. Always use a unique ASCII suffix, preferring `00_*` (e.g. `00_my_voice`) so pure `AudioFile` streams load early and claim first-load-wins slots ahead of mod manifests while leaving mod EVA tables untouched.
3. **Pure `AudioFile` Detoxification**: Repack filters streams to pure `AudioFile` (`0x166B084D`) by default—stripping `AudioEvent`, `EvaEvent`, `Multisound`, and `EvaSettings` that would otherwise overwrite/silence custom-faction EVA tables in mods such as Corona (pass `--keep-events` only when explicitly needed). Only v6 little-endian manifests without `kind=2` Patch streams and without `GameObject`/UI/map assets may be repacked.
4. **SDK Isolation**: Pass `/od:` and `/iod:` in a temp directory (`ra3_voice_packer.py build` handles this automatically) so the user's EA Mod SDK directory remains completely read-only.

## Workflows

### Mode 1 — Repack an Existing Voice `.big` (Zero SDK Needed)

Use when the user has an existing community voice `.big` (e.g., an older `mapmetadata_mod` pack or a `data\mod.manifest` voice mod) that conflicts with or overrides a main Mod.

1. **Inspect first**:
   ```powershell
   python ./scripts/ra3_voice_packer.py inspect "<input.big>"
   ```
   - Review severity (`Safe` / `Warning` / `Blocked`), empty `mod.*` stubs, and any `ReferencedManifestName` entries to be stripped.
   - If `Blocked`, report the exact reason to the user and stop.
2. **Repack (and optionally mount into the matching 1.12 language `.skudef` via `--game-dir`)**:
   ```powershell
   python ./scripts/ra3_voice_packer.py repack "<input.big>" -o "<output_clean.big>" --suffix "<unique_suffix>" [--game-dir "<ra3_game_root>"]
   ```
3. **Verify output**:
   ```powershell
   python ./scripts/ra3_voice_packer.py inspect "<output_clean.big>"
   ```
   Confirm 0 empty `mod.*` stubs, 0 `ReferencedManifestName` warnings, and the expected `data\additionalmaps\mapmetadata_<suffix>.manifest`.

### Mode 2 — Compile Custom Audio Files into a Voice `.big` (Requires User's EA Mod SDK)

Use when the user has a folder of `.wav`/`.mp3`/`.m4a`/`.wma`/`.aac` files.

1. **Check prerequisites**:
   - Ask the user for their EA Official RA3 Mod SDK or `RA3-MODSDK-X` root directory (must contain `tools\BinaryAssetBuilder.exe` and `tools\BinaryAssetBuilder.AudioCompiler.dll`).
   - Confirm `ffmpeg` is on `PATH` when transcoding `.mp3`/`.m4a`/`.wma`/`.aac` or non-48kHz WAVs.
2. **Audio naming / mapping rules** (all three may be mixed in the same folder):
   - **Direct official `AudioFile` ID**: e.g., `Aeva_ConComplete.mp3`, `AUPeacekeeper_VoiSel01.wav`.
   - **Built-in Chinese EVA aliases**: e.g., `盟军_建造完成.mp3`, `苏联_资金不足.wav`, or factionless universal `建造完成.mp3` (maps to Allies + Soviet + Empire simultaneously). See [eva-ids.csv](./references/eva-ids.csv) for all 332 verified RA3 1.12 EVA IDs (note EA's real spellings like `Aeva_InsufficFunds`, `Aeva_NewConOptons`, `Seva_HeriocUnitLost`).
   - **Optional `mapping.csv` (or `映射表.csv`)** in the audio folder root: column 1 = audio file path, column 2 = target `AudioFile` ID(s) separated by `;` or `|` (supports one-audio-to-many-IDs and Chinese aliases; blank column 1 rows are skipped).
3. **Preview & validate scan**:
   ```powershell
   python ./scripts/ra3_voice_packer.py scan "<audio_dir>" --channel-mode auto
   ```
   - `auto` uses 2ch stereo for `Aeva_`/`Seva_`/`Ieva_` and 1ch mono for unit voices.
   - If the user has arbitrary Chinese filenames not yet mapped, offer to generate a template (`export-template`) or help author `mapping.csv` using [eva-ids.csv](./references/eva-ids.csv).
4. **Compile & pack**:
   ```powershell
   python ./scripts/ra3_voice_packer.py build "<audio_dir>" --sdk "<sdk_dir>" -o "<output.big>" --suffix "<unique_suffix>" --channel-mode auto [--game-dir "<ra3_game_root>"]
   ```
5. **Verify output**:
   ```powershell
   python ./scripts/ra3_voice_packer.py inspect "<output.big>"
   ```

### Mode 3 — Helper Commands

- **Export Excel-ready EVA `mapping.csv` template**:
  ```powershell
  python ./scripts/ra3_voice_packer.py export-template -o "<audio_dir>\mapping.csv"
  ```
- **Safely mount a `.big` into the registry-matched `RA3_<lang>_1.12.SkuDef` (or an explicit `.skudef`)** (inserts `add-big` before existing `add-big`/`add-config`, creates `.bak` once, idempotent):
  ```powershell
  python ./scripts/ra3_voice_packer.py attach-skudef "<ra3_game_root_or_skudef>" "<voice.big>"
  ```
