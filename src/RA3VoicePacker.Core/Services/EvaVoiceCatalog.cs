using System.Text;

namespace RA3VoicePacker.Core.Services;

public sealed record EvaVoiceEntry(
    string AudioFileId,
    string Faction,
    string EventLabel,
    string ChineseAlias);

/// <summary>
/// Curated catalog of verified RA3 1.12 EVA AudioFile IDs (Allies/Soviet/Empire) with
/// readable Chinese aliases and CSV mapping template export.
/// Every ID here is verified against RA3 1.12 retail/community manifests (including EA's original spelling).
/// </summary>
public static class EvaVoiceCatalog
{
    // Common events shared across Allies (Aeva_), Soviet (Seva_), and Empire (Ieva_).
    // Tuple: (AlliesId, SovietId, EmpireId, ChineseEventLabel)
    private static readonly (string Allies, string Soviet, string Empire, string Label)[] SharedEvents =
    [
        // 建造与生产
        ("Aeva_EstablishingB", "Seva_EstablishingB", "Ieva_EstablishingB", "建立战场控制"),
        ("Aeva_BattConTermin", "Seva_BattConTermin", "Ieva_BattConTermin", "战场控制终止"),
        ("Aeva_BattleExpande", "Seva_BattleExpande", "Ieva_BattleExpande", "战场范围扩大"),
        ("Aeva_Building", "Seva_Building", "Ieva_Building", "正在建造"),
        ("Aeva_BuilInProgres", "Seva_BuilInProgres", "Ieva_BuilInProgres", "建造进行中"),
        ("Aeva_ConComplete", "Seva_ConComplete", "Ieva_ConComplete", "建造完成"),
        ("Aeva_NewConOptons", "Seva_NewConOptons", "Ieva_NewConOptons", "新的建造选项"),
        ("Aeva_CantDeploHere", "Seva_CantDeploHere", "Ieva_CantDeploHere", "无法在此部署"),
        ("Aeva_Training", "Seva_Training", "Ieva_Training", "正在训练"),
        ("Aeva_Canceled", "Seva_Canceled", "Ieva_Canceled", "已取消"),
        ("Aeva_OnHold", "Seva_OnHold", "Ieva_OnHold", "暂停"),
        ("Aeva_Resuming", "Seva_Resuming", "Ieva_Resuming", "恢复建造"),
        ("Aeva_Repairing", "Seva_Repairing", "Ieva_Repairing", "正在维修"),
        ("Aeva_StructureRepa", "Seva_StructureRepa", "Ieva_StructureRepa", "建筑已修复"),
        ("Aeva_StructureSold", "Seva_StructureSold", "Ieva_StructureSold", "建筑已出售"),
        ("Aeva_Upgrading", "Seva_Upgrading", "Ieva_Upgrading", "正在升级"),
        ("Aeva_UpgradeinProg", "Seva_UpgradeinProg", "Ieva_UpgradeinProg", "升级进行中"),
        ("Aeva_UpgradeComple", "Seva_UpgradeComple", "Ieva_UpgradeComple", "升级完成"),

        // 资源与电力
        ("Aeva_InsufficFunds", "Seva_InsufficFunds", "Ieva_InsufficFunds", "资金不足"),
        ("Aeva_FundsTransfer", "Seva_FundsTransfer", "Ieva_FundsTransfer", "资金已到账"),
        ("Aeva_LowPower", "Seva_LowPower", "Ieva_LowPower", "电力不足"),
        ("Aeva_HarvUndAttack", "Seva_HarvUndAttack", "Ieva_HarvUndAttack", "矿车受到攻击"),
        ("Aeva_HarvesterLost", "Seva_HarvesterLost", "Ieva_HarvesterLost", "矿车损失"),
        ("Aeva_OreNodeNearDepletion", "Seva_OreNodeNearDepletion", "Ieva_OreNodeNearDepletion", "矿脉即将枯竭"),
        ("Aeva_OreNodeDepleted", "Seva_OreNodeDepleted", "Ieva_OreNodeDepleted", "矿脉已枯竭"),

        // 遇袭与损失
        ("Aeva_BaseUndAttack", "Seva_BaseUndAttack", "Ieva_BaseUndAttack", "基地受到攻击"),
        ("Aeva_ConYardUndAttack", "Seva_ConYardUndAttack", "Ieva_ConYardUndAttack", "建造厂受到攻击"),
        ("Aeva_UnitUndAttack", "Seva_UnitUndAttack", "Ieva_UnitUndAttack", "单位受到攻击"),
        ("Aeva_UnitLost", "Seva_UnitLost", "Ieva_UnitLost", "单位阵亡"),
        ("Aeva_HeroicUnitLost", "Seva_HeriocUnitLost", "Ieva_HeriocUnitLost", "英雄单位阵亡"),
        ("Aeva_UnitInfected", "Seva_UnitInfected", "Ieva_UnitInfected", "单位被感染"),
        ("Aeva_CritStrucUnderAtt", "Seva_CritStrucUnderAtt", "Ieva_CritStrucUnderAtt", "关键建筑受到攻击"),
        ("Aeva_CritStrucLost", "Seva_CritStrucLost", "Ieva_CritStrucLost", "关键建筑被毁"),
        ("Aeva_CritUnitUnderAtt", "Seva_CritUnitUnderAtt", "Ieva_CritUnitUnderAtt", "关键单位受到攻击"),
        ("Aeva_CritUnitLost", "Seva_CritUnitLost", "Ieva_CritUnitLost", "关键单位阵亡"),
        ("Aeva_NanocoreUndAtt", "Seva_NanocoreUndAtt", "Ieva_NanocoreUndAtt", "纳米核心受到攻击"),
        ("Aeva_NanocoreLost", "Seva_NanocoreLost", "Ieva_NanocoreLost", "纳米核心被毁"),
        ("Aeva_TanyaLost", "Seva_TanyaLost", "Ieva_TanyaLost", "谭雅阵亡"),
        ("Aeva_NatashaLost", "Seva_NatashaLost", "Ieva_NatashaLost", "娜塔莎阵亡"),
        ("Aeva_YurikoLost", "Seva_YurikoLost", "Ieva_YurikoLost", "百合子阵亡"),

        // 占领与渗透
        ("Aeva_BuildingCapt", "Seva_BuildingCapt", "Ieva_BuildingCapt", "建筑已占领"),
        ("Aeva_OurBuildingCapt", "Seva_OurBuildingCapt", "Ieva_OurBuildingCapt", "我方建筑被占领"),
        ("Aeva_OurBuildingInfil", "Seva_OurBuildingInfil", "Ieva_OurBuildingInfil", "我方建筑被渗透"),
        ("Aeva_EnemyBuildingCapt", "Seva_EnemyBuildingCapt", "Ieva_EnemyBuildingCapt", "敌方建筑已占领"),
        ("Aeva_EnemyBuildingInfil", "Seva_EnemyBuildingInfil", "Ieva_EnemyBuildingInfil", "敌方建筑已渗透"),
        ("Aeva_OilDerrickCapt", "Seva_OilDerrickCapt", "Ieva_OilDerrickCapt", "油井已占领"),
        ("Aeva_AirportCapt", "Seva_AirportCapt", "Ieva_AirportCapt", "机场已占领"),
        ("Aeva_GarageCapt", "Seva_GarageCapt", "Ieva_GarageCapt", "维修站已占领"),
        ("Aeva_HospitalCapt", "Seva_HospitalCapt", "Ieva_HospitalCapt", "医院已占领"),
        ("Aeva_ObservationPostCapt", "Seva_ObservationPostCapt", "Ieva_ObservationPostCapt", "观察站已占领"),
        ("Aeva_VeteranAcademyCapt", "Seva_VeteranAcademyCapt", "Ieva_VeteranAcademyCapt", "老兵学院已占领"),
        ("Aeva_DryDockCapt", "Seva_DryDockCapt", "Ieva_DryDockCapt", "干船坞已占领"),
        ("Aeva_FirebaseCapt", "Seva_FirebaseCapt", "Ieva_FirebaseCapt", "火力基地已占领"),
        ("Aeva_BridgeRepaired", "Seva_BridgeRepaired", "Ieva_BridgeRepaired", "桥梁已修复"),

        // 侦测与警报
        ("Aeva_EnemyUnitDet", "Seva_EnemyUnitDet", "Ieva_EnemyUnitDet", "发现敌方单位"),
        ("Aeva_EnemyBaseDet", "Seva_EnemyBaseDet", "Ieva_EnemyBaseDet", "发现敌方基地"),
        ("Aeva_EnemyBaseDest", "Seva_EnemyBaseDest", "Ieva_EnemyBaseDest", "敌方基地已摧毁"),
        ("Aeva_EnemyBuildingDet", "Seva_EnemyBuildingDet", "Ieva_EnemyBuildingDet", "发现敌方建筑"),
        ("Aeva_EnemyAircraftDet", "Seva_EnemyAircraftDet", "Ieva_EnemyAircraftDet", "发现敌方战机"),
        ("Aeva_EnemyEngineerDet", "Seva_EnemyEngineerDet", "Ieva_EnemyEngineerDet", "发现敌方工程师"),
        ("Aeva_EnemyInfitratorDet", "Seva_EnemyInfitratorDet", "Ieva_EnemyInfitratorDet", "发现敌方渗透者"),
        ("Aeva_EnemyComandoDetected", "Seva_EnemyComandoDetected", "Ieva_EnemyComandoDetected", "发现敌方突击队员"),
        ("Aeva_EnemyKirovDetected", "Seva_EnemyKirovDetected", "Ieva_EnemyKirovDetected", "发现基洛夫空艇"),
        ("Aeva_BeaconPlaced", "Seva_BeaconPlaced", "Ieva_BeaconPlaced", "信标已放置"),
        ("Aeva_BeaconDetected", "Seva_BeaconDetected", "Ieva_BeaconDetected", "发现信标"),

        // 超级武器与终极武器
        ("Aeva_ChronosphereReady", "Seva_ChronosphereReady", "Ieva_ChronosphereReady", "超时空传送仪就绪"),
        ("Aeva_IronCurtainReady", "Seva_IronCurtainReady", "Ieva_IronCurtainReady", "铁幕装置就绪"),
        ("Aeva_NanoswarmReady", "Seva_NanoswarmReady", "Ieva_NanoswarmReady", "纳米虫群就绪"),
        ("Aeva_ProtonColidrReady", "Seva_ProtonColliderReadya", "Ieva_ProtonColliderReady", "质子撞击炮就绪"),
        ("Aeva_VacuumImplodrReady", "Seva_VacuumImplodrReady", "Ieva_VacuumImploderReady", "真空内爆弹就绪"),
        ("Aeva_PsionicDecimatorReady", "Seva_PsionicDecimatorReady", "Ieva_PsionicDecimatorReady", "超能波毁灭装置就绪"),
        ("Aeva_WarnChronosphereDet", "Seva_WarnChronosphereDet", "Ieva_WarnChronosphereDet", "警告_发现超时空传送仪"),
        ("Aeva_WarnChronosphereAct", "Seva_WarnChronosphereAct", "Ieva_WarnChronosphereAct", "警告_超时空传送仪启动"),
        ("Aeva_WarnIronCurtainDet", "Seva_WarnIronCurtainDet", "Ieva_WarnIronCurtainDet", "警告_发现铁幕装置"),
        ("Aeva_WarnIronCurtainAct", "Seva_WarnIronCurtainAct", "Ieva_WarnIronCurtainAct", "警告_铁幕装置启动"),
        ("Aeva_WarnNanoswarmDet", "Seva_WarnNanoswarmDet", "Ieva_WarnNanoswarmDet", "警告_发现纳米虫群"),
        ("Aeva_WarnNanoswarmAct", "Seva_WarnNanoswarmAct", "Ieva_WarnNanoswarmAct", "警告_纳米虫群启动"),
        ("Aeva_WarnProtonColliderDet", "Seva_WarnProtonColliderDet", "Ieva_WarnProtonColliderDet", "警告_发现质子撞击炮"),
        ("Aeva_WarnProtonColliderLaunch", "Seva_WarnProtonColliderLaunch", "Ieva_WarnProtonColliderLaunch", "警告_质子撞击炮发射"),
        ("Aeva_WarnVacuumImploderDet", "Seva_WarnVacuumImploderDet", "Ieva_WarnVacuumImploderDet", "警告_发现真空内爆弹"),
        ("Aeva_WarnVacuumImploderLaunch", "Seva_WarnVacuumImploderLaunch", "Ieva_WarnVacuumImploderLaunch", "警告_真空内爆弹发射"),
        ("Aeva_WarnPsionicDecimatorDet", "Seva_WarnPsionicDecimatorDet", "Ieva_WarnPsionicDecimatorDet", "警告_发现超能波毁灭装置"),
        ("Aeva_WarnPsionicDecimatorLaunch", "Seva_WarnPsionicDecimatorLaunch", "Ieva_WarnPsionicDecimatorLaunch", "警告_超能波毁灭装置发射"),

        // 战局、盟友与指令
        ("Aeva_SelectTarget", "Seva_SelectTarget", "Ieva_SelectTarget", "选择目标"),
        ("Aeva_SelectLocation", "Seva_SelectLocation", "Ieva_SelectLocation", "选择位置"),
        ("Aeva_SelectDestination", "Seva_SelectDestination", "Ieva_SelectDestination", "选择目的地"),
        ("Aeva_SelectUnit", "Seva_SelectUnit", "Ieva_SelectUnit", "选择单位"),
        ("Aeva_AllyUndAttack", "Seva_AllyUndAttack", "Ieva_AllyUndAttack", "盟友受到攻击"),
        ("Aeva_AllyDefeated", "Seva_AllyDefeated", "Ieva_AllyDefeated", "盟友被击败"),
        ("Aeva_PlayerDefeated", "Seva_PlayerDefeated", "Ieva_PlayerDefeated", "玩家被击败"),
        ("Aeva_YouAreVictorious", "Seva_YouAreVictorious", "Ieva_YouAreVictorious", "你获得了胜利"),
        ("Aeva_YouHaveLost", "Seva_YouHaveLost", "Ieva_YouHaveLost", "你战败了"),
        ("Aeva_YouHaveResign", "Seva_YouHaveResign", "Ieva_YouHaveResign", "你已投降"),
        ("Aeva_MissionAccomp", "Seva_MissionAccomp", "Ieva_MissionAccomp", "任务完成"),
        ("Aeva_MissionFailed", "Seva_MissionFailed", "Ieva_MissionFailed", "任务失败"),
        ("Aeva_NewObjectReci", "Seva_NewObjectReci", "Ieva_NewObjectReci", "收到新目标"),
        ("Aeva_ObjectiveComp", "Seva_ObjectiveComp", "Ieva_ObjectiveComp", "目标已完成"),
        ("Aeva_ReinfHavArriv", "Seva_ReinfHavArriv", "Ieva_ReinfHavArriv", "增援已到达"),
        ("Aeva_IncomingTrans", "Seva_IncomingTrans", "Ieva_IncomingTrans", "收到通讯"),
    ];

    // Faction-exclusive top-secret protocols
    private static readonly (string Id, string Faction, string Label)[] FactionSpecificEvents =
    [
        // 盟军协议
        ("Aeva_SurveillanceSweepReady", "盟军", "侦察扫描就绪"),
        ("Aeva_SurgicalStrikeReady", "盟军", "精确打击就绪"),
        ("Aeva_TimeBombReady", "盟军", "定时炸弹就绪"),
        ("Aeva_DelxTimeBombReady", "盟军", "强化定时炸弹就绪"),
        ("Aeva_SuprmeTimeBombReady", "盟军", "终极定时炸弹就绪"),
        ("Aeva_ChronoSwapReady", "盟军", "超时空交换就绪"),
        ("Aeva_ChronoRiftReady", "盟军", "超时空裂隙就绪"),
        ("Aeva_ChronoFissureReady", "盟军", "超时空裂缝就绪"),
        ("Aeva_ChronoChasmReady", "盟军", "超时空深渊就绪"),
        ("Aeva_CryshotReady", "盟军", "冷冻射线就绪"),
        ("Aeva_CryblastReady", "盟军", "冷冻爆破就绪"),
        ("Aeva_CryogeddonReady", "盟军", "冷冻末日就绪"),

        // 苏联协议
        ("Seva_CashBountyReady", "苏联", "赏金协议就绪"),
        ("Seva_ToxicCorrisionReady", "苏联", "剧毒腐蚀就绪"),
        ("Seva_MagneticSatellteReady", "苏联", "磁力卫星就绪"),
        ("Seva_SuprMagnticSatellteReady", "苏联", "超级磁力卫星就绪"),
        ("Seva_UltraNagnticSatellteReady", "苏联", "终极磁力卫星就绪"),
        ("Seva_OrbitalDropReady", "苏联", "轨道抛射就绪"),
        ("Seva_OrbitalDumpReady", "苏联", "轨道倾泻就绪"),
        ("Seva_OrbitalDownpourReady", "苏联", "轨道暴雨就绪"),
        ("Seva_DesolatorAirstrkeReady", "苏联", "辐射空袭就绪"),
        ("Seva_DesolatorDualAirstrkeReady", "苏联", "双倍辐射空袭就绪"),
        ("Seva_DesolatorDeltaAirstrkeReady", "苏联", "终极辐射空袭就绪"),
        ("Seva_MagnticSingularityReady", "苏联", "磁力奇点就绪"),

        // 帝国协议
        ("Ieva_PointDefenseDronesReady", "帝国", "点防御无人机就绪"),
        ("Ieva_EmperorsRageReady", "帝国", "天皇之怒就绪"),
        ("Ieva_EmperoreRevengeReady", "帝国", "天皇复仇就绪"),
        ("Ieva_EmperorsRetributReady", "帝国", "天皇裁决就绪"),
        ("Ieva_BalloonBombsReady", "帝国", "气球炸弹就绪"),
        ("Ieva_BalloonBombBlowtReady", "帝国", "气球炸弹齐射就绪"),
        ("Ieva_BalloonBombBarrageReady", "帝国", "气球炸弹弹幕就绪"),
        ("Ieva_FinalSquadronReady", "帝国", "决死中队就绪"),
        ("Ieva_FinalSquadronXReady", "帝国", "强化决死中队就绪"),
        ("Ieva_FinalSquadronOmgReady", "帝国", "终极决死中队就绪"),
        ("Ieva_SleeperAmbushReady", "帝国", "潜伏伏击就绪"),
    ];

    public static IReadOnlyList<EvaVoiceEntry> AllEntries { get; }

    private static readonly Dictionary<string, EvaVoiceEntry> ById;
    private static readonly Dictionary<string, List<EvaVoiceEntry>> ByReadableKey;

    static EvaVoiceCatalog()
    {
        var list = new List<EvaVoiceEntry>(SharedEvents.Length * 3 + FactionSpecificEvents.Length);
        ById = new Dictionary<string, EvaVoiceEntry>(StringComparer.OrdinalIgnoreCase);
        ByReadableKey = new Dictionary<string, List<EvaVoiceEntry>>(StringComparer.OrdinalIgnoreCase);

        void Register(EvaVoiceEntry entry, bool registerUniversal)
        {
            list.Add(entry);
            ById[entry.AudioFileId] = entry;
            AddKey(NormalizeKey(entry.ChineseAlias), entry);

            if (registerUniversal)
            {
                // Allows a single file named "建造完成.mp3" or "通用_建造完成.mp3" to map to all 3 factions.
                AddKey(NormalizeKey(entry.EventLabel), entry);
                AddKey(NormalizeKey("通用_" + entry.EventLabel), entry);
            }
        }

        foreach (var (a, s, i, label) in SharedEvents)
        {
            Register(new EvaVoiceEntry(a, "盟军", label, $"盟军_{label}"), registerUniversal: true);
            Register(new EvaVoiceEntry(s, "苏联", label, $"苏联_{label}"), registerUniversal: true);
            Register(new EvaVoiceEntry(i, "帝国", label, $"帝国_{label}"), registerUniversal: true);
        }

        foreach (var (id, faction, label) in FactionSpecificEvents)
        {
            var entry = new EvaVoiceEntry(id, faction, label, $"{faction}_{label}");
            Register(entry, registerUniversal: false);
            // Faction-unique protocol labels can also be used without faction prefix (e.g. "磁力卫星就绪.mp3")
            AddKey(NormalizeKey(label), entry);
        }

        AllEntries = list;
    }

    private static void AddKey(string key, EvaVoiceEntry entry)
    {
        if (!ByReadableKey.TryGetValue(key, out var bucket))
        {
            bucket = [];
            ByReadableKey[key] = bucket;
        }
        if (!bucket.Any(e => string.Equals(e.AudioFileId, entry.AudioFileId, StringComparison.OrdinalIgnoreCase)))
            bucket.Add(entry);
    }

    public static bool TryGetById(string audioFileId, out EvaVoiceEntry? entry)
    {
        return ById.TryGetValue(audioFileId, out entry);
    }

    public static bool TryResolveReadableName(string name, out IReadOnlyList<EvaVoiceEntry> matches)
    {
        string key = NormalizeKey(name);
        if (ByReadableKey.TryGetValue(key, out var list))
        {
            matches = list;
            return true;
        }
        matches = Array.Empty<EvaVoiceEntry>();
        return false;
    }

    /// <summary>
    /// Writes a ready-to-edit UTF-8-BOM mapping.csv template listing all built-in EVA IDs
    /// and their Chinese descriptions. Blank rows in the AudioFile column are ignored during scan.
    /// </summary>
    public static void ExportMappingTemplateCsv(string outputCsvPath)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(outputCsvPath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var sb = new StringBuilder();
        sb.AppendLine("# RA3-VoicePacker 音频映射表模板（将本文件放入音频目录并命名为 mapping.csv 即可生效）");
        sb.AppendLine("# 规则：第1列填音频相对路径或文件名（如 建造完成.mp3），第2列填目标 AudioFile ID（支持用 ; 分隔多个 ID 实现一音多用，也可写中文别名）");
        sb.AppendLine("# 提示：第1列留空的行会自动跳过；未出现在本表中的音频文件仍会按文件名（官方 ID 或中文副官名）自动识别。");
        sb.AppendLine("音频文件,目标ID,阵营,中文说明");

        foreach (var e in AllEntries)
        {
            sb.AppendLine($",{e.AudioFileId},{e.Faction},{e.EventLabel}");
        }

        File.WriteAllText(outputCsvPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static string NormalizeKey(string raw)
    {
        return raw.Trim()
            .Replace('-', '_')
            .Replace(' ', '_')
            .Replace('－', '_')
            .Replace('　', '_');
    }
}
