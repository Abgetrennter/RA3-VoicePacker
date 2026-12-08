# AGENTS.md — RA3-VoicePacker

## 项目定位

RA3-VoicePacker 是面向《红色警戒3》（1.12 单机离线）的轻量化免槽位语音包构建与改造工具（WPF .NET 8 桌面端 + 纯逻辑 Core 类库）。核心解决两大问题：

1. **改造现成纯语音 `.big`（零 SDK 依赖）**：自动剔除导致吞主 Mod 的 0 资产空壳 `data\mod.*`/`mod_l.*`/`mod_m.*`、剥离 `ReferencedManifestNameBuffer`（防止第 ② 步提前占位 `static`/`global`/`audio` 触发 `0x0061D671` 启动崩溃）、默认深度过滤并重建为纯 `AudioFile`（`0x166B084D`，剥离 `AudioEvent`/`EvaEvent`/`Multisound`/`EvaSettings` 以兼容日冕等加阵营 Mod），并同步重命名流与 `cdata\` 为字典序礼让 Mod 的独一无二 `data\additionalmaps\mapmetadata_zz_<专属名>.*`，使其可与大型 Mod 共存。
2. **从音频目录自编译免冲突 `.big`（依赖用户自备官方 Mod SDK / MODSDK-X）**：内置 Windows MediaFoundation（NAudio）自动转码 `.mp3`/`.wav`/`.m4a`/`.wma`/`.aac` 至 48kHz 16-bit PCM WAV，生成 `<Includes />` 为空的 `mapmetadata_<专属名>.xml`，以隔离临时目录调用 `BinaryAssetBuilder.exe`（零污染 SDK 目录）并打包为干净 BIG4。

## 关键引擎铁律

- **BIG4 头为 16 字节混合端序**：`BIG4` + LE `archiveSize` + BE `entryCount` + BE `dataStart` + BE 条目表。
- **`AdditionalMaps\mapmetadata_*.manifest` 严禁携带 `ReferencedManifestName`**：否则第 ② 步提前将 `static`/`global`/`audio` 入链，使 `LoadManifest_4C9EF0` 幂等门 `sub_45D380` 跳过 `global.manifest` 并在 `0x0061D671` 空指针崩溃。
- **严禁输出保留清单名**：`mapmetadata_mod`、`mapmetadata_global` 会与主 Mod 同路径首命中冲突，必须使用唯一自定义名。
- **不夹带任何 EA 闭源二进制**：SDK 路径由用户自行配置，不提交任何 SDK 工具文件进入本仓。

## 目录结构

- `src/RA3VoicePacker.Core/`：RefPack 解压、BIG4 读写、v6 `.manifest` 解析与引用剥离、音频转码、`BigRepacker`、`SdkVoiceBuilder`、`SkudefHelper`（定位游戏根目录与注册表语言对应的 `1.12 .skudef` 并备份打入）
- `src/RA3VoicePacker.App/`：WPF `.NET 8` 轻量化双功能桌面界面
- `tests/RA3VoicePacker.Tests/`：xUnit 单元测试（覆盖二进制格式、剥离逻辑、校验门禁与构建管线）
- `.agents/skills/ra3-voice-packer/`：可独立分发的自包含 Agent Skill（`SKILL.md` + 零依赖 Python CLI + `references/eva-ids.csv`），与 Core 共享同一套引擎防呆规则
- `scripts/validate.ps1`：工作区标准门禁脚本（`-Mode Quick|Full`）

## 构建与验证

```powershell
pwsh -NoProfile -File scripts\validate.ps1 -Mode Quick
pwsh -NoProfile -File scripts\validate.ps1 -Mode Full

# 发布单文件可执行程序（win-x64）
dotnet publish src\RA3VoicePacker.App\RA3VoicePacker.App.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish\win-x64
```
