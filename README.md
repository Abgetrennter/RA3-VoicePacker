# RA3-VoicePacker

面向《命令与征服：红色警戒 3》（1.12 单机离线版）的轻量化免槽位语音包构建与改造工具（WPF `.NET 8`）。

核心能力是把语音包生成为独立的 `data\additionalmaps\mapmetadata_<专属名>.*` 清单流，**无需修改主 Mod 本体、也不占用唯一的 `mod.manifest` 槽位**，可直接与大型 Mod 共存。

## 两大功能

### 1. 改造现成语音包（无需 SDK）
适用于改造网上下载的 `.big` 语音包：
- 自动检测清单版本（仅支持 1.12 v6）与资产类型（拦截含 `GameObject`/界面等非语音资产的非纯语音包）；
- 自动剔除导致吞掉主 Mod 的 0 资产空壳 `data\mod.*` / `mod_l.*` / `mod_m.*` 以及易冲突的 `mod.str`；
- 自动剥离 `ReferencedManifestNameBuffer`（防止 AdditionalMaps 阶段提前占位 `global.manifest` 触发 `0x0061D671` 启动闪退）；
- 自动将流与 `cdata\` 重命名为独一无二的 `mapmetadata_<专属名>`，并按 Windows 注册表语言自动定位、备份（`.bak`）并写入对应的游戏根目录 `RA3_<语言>_1.12.SkuDef`（同时作用于原版与所有 Mod）。

### 2. 从音频目录自编译（需自备官方 Mod SDK）
将自己的 `.wav` / `.mp3` / `.m4a` / `.wma` / `.aac` 音频编译打包为干净的免冲突 `.big`：
- **不夹带任何 EA 闭源文件**：请在界面中选择您自行下载的 EA 官方 RA3 Mod SDK 或 `RA3-MODSDK-X` 根目录（工具仅只读调用，所有中间产物均隔离在系统临时目录，绝不污染 SDK 目录）；
- **自动音频转码**：内置 Windows MediaFoundation（NAudio）自动转码为 48 kHz 16-bit PCM WAV（默认 EVA 副官自动双声道、单位语音单声道，也可手动指定）；
- **三种音频命名/对应方式（可混用）**：
  1. **直接按官方 `AudioFile` ID 命名**：如 `Aeva_ConComplete.mp3`、`AUPeacekeeper_VoiSel01.wav`（覆盖全游戏上万条语音及任意 Mod 自定义 ID）；
  2. **内置常用 EVA 副官中文名**：如 `盟军_建造完成.mp3`、`苏联_资金不足.wav`，或不带阵营前缀的通用名 `建造完成.mp3`（自动同时映射到盟军/苏联/帝国三阵营）；
  3. **目录内 `mapping.csv` 映射表**：点击界面「导出副官模板 CSV」，在第一列填上任意中文文件名即可，支持用 `;` 分隔多个目标 ID 实现一音多用。

## 如何在游戏中启用生成的语音包

在界面顶部定位 **RA3 1.12 游戏根目录**（支持从注册表自动识别）并保持勾选“自动备份并写入 1.12 `.skudef`（`.bak`）”即可：工具会根据注册表中的游戏语言自动找到对应的 `RA3_<语言>_1.12.SkuDef`，首次写入自动生成 `.bak` 备份，并在游戏链挂载前插入 `add-big <语音包路径>`。

如果生成时取消了自动写入，可手动在游戏根目录对应的 `RA3_<语言>_1.12.SkuDef` 中 `set-exe` 之后（首个 `add-big` / `add-config` 之前）加入一行即可：

```text
add-big Data\你的语音包文件名.big
```

（建议将 `.big` 文件放到游戏根目录 `Data\` 下，使用纯英文文件名。）

## 面向 AI 用户的独立 Skill 包（免打开界面）

如果你更习惯直接让 AI 助手（Antigravity / Codex / Claude Code / Cursor 等）帮你打包或改造语音包，仓库内已自带一份**零第三方依赖、可单独拷走使用**的 Skill：

- 路径：`.agents/skills/ra3-voice-packer/`
- 包含：
  - `SKILL.md`：给 AI 助手的操作规程与引擎防呆规则
  - `scripts/ra3_voice_packer.py`：纯 Python 3 标准库 CLI（支持 `inspect` / `repack` / `scan` / `build` / `export-template` / `attach-skudef`；转码非 48kHz WAV 或 MP3 时调用 `ffmpeg`）
  - `references/eva-ids.csv`：332 条核验过的 RA3 1.12 三阵营常用 EVA 副官中英对照表

用法：将 `.agents/skills/ra3-voice-packer/` 整个目录复制到你的 AI 工具技能目录（或直接在本仓库下对话），直接告诉 AI “帮我把这个 `.big` 改造成免冲突语音包并按游戏目录写进 1.12 配置”或“把这个目录的音频打包成语音包写入我的 RA3 游戏目录”即可。

## 构建与发布

需要 `.NET 8 SDK`（Windows）：

```powershell
# 构建与单元测试
pwsh -NoProfile -File scripts\validate.ps1 -Mode Quick

# 全量验证（含 win-x64 单文件发布检查）
pwsh -NoProfile -File scripts\validate.ps1 -Mode Full

# 发布单文件可执行程序
dotnet publish src\RA3VoicePacker.App\RA3VoicePacker.App.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish\win-x64
```
