using BepInEx;
using BepInEx.Configuration;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Security.Policy;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Formatting = Newtonsoft.Json.Formatting;

// C# 7.3 / Elin / BepInEx. Package itself is installed by the author.
namespace SaveDataAdventurer
{
    [BepInPlugin(Plugin.Guid, "Save Data Adventurer", "0.1.0")]
    public sealed class Plugin : BaseUnityPlugin, IModConfig
    {
        public const string Guid = "net.naninu.savedataadventurer";
        internal static string Root;
        internal static Plugin Instance;
        private ConfigEntry<string> packagePath;
        private ConfigEntry<bool> exportResidents;
        private ConfigEntry<bool> updateIdentity, updateAppearance, updateBuild, updateGear, updateFaith;
        private ConfigEntry<bool> updatePets, updateParty, removePets, updateResidents, updateLandName, updateMap;
        private ConfigEntry<UpdateMode> updateMode;
        private string selected;
        private bool busy;
        private string attemptedPending;

        public enum UpdateMode { Custom, All, KeepExisting }

        private void Awake()
        {
            Instance = this;
            packagePath = Config.Bind("General", "PackagePath", "", "空欄ならDLLと同じフォルダ。package.xmlがある自作MODのルートを指定。");
            exportResidents = Config.Bind("Export", "IncludeResidents", false, "本拠地にいる通常住民も保存（ユニーク・敵・召喚は除外）。");
            updateMode = Config.Bind("Update", "Mode", UpdateMode.Custom, "上書き方式");
            updateIdentity = Config.Bind("Update", "Identity", true);
            updateAppearance = Config.Bind("Update", "Appearance", true);
            updateBuild = Config.Bind("Update", "Build", true);
            updateGear = Config.Bind("Update", "Equipment", true);
            updateFaith = Config.Bind("Update", "Faith", true);
            updatePets = Config.Bind("Update", "Pets", true);
            updateParty = Config.Bind("Update", "Party", true);
            removePets = Config.Bind("Update", "RemoveMissingPets", false);
            updateResidents = Config.Bind("Update", "Residents", false);
            updateLandName = Config.Bind("Update", "LandName", true);
            updateMap = Config.Bind("Update", "ReplaceMap", false);
            Root = Path.GetFullPath(string.IsNullOrWhiteSpace(packagePath.Value)
                ? Path.GetDirectoryName(Info.Location) : packagePath.Value);
            Logger.LogInfo("Save Data Adventurer: " + Root);
        }

        internal static bool Ready()
        {
            return EClass.core != null && EClass.core.IsGameStarted && EClass.game != null &&
                   EClass.player != null && EClass.pc != null && EClass._zone != null &&
                   !string.IsNullOrEmpty(Game.id) && !EClass.game.isLoading && !EClass.player.simulatingZone;
        }

        private void OnDestroy() { if (Instance == this) Instance = null; }

        private Options ReadOptions()
        {
            if (updateMode.Value == UpdateMode.KeepExisting) return new Options();
            if (updateMode.Value == UpdateMode.All) return Options.All();
            return new Options
            {
                Identity = updateIdentity.Value,
                Appearance = updateAppearance.Value,
                Build = updateBuild.Value,
                Gear = updateGear.Value,
                Faith = updateFaith.Value,
                Pets = updatePets.Value,
                Party = updateParty.Value,
                RemovePets = removePets.Value,
                Residents = updateResidents.Value,
                LandName = updateLandName.Value,
                Map = updateMap.Value
            };
        }

        public void OnBuildConfig(UINote note)
        {
            note.AddHeader("セーブデータ冒険者");
            note.AddText("エクスポートは本拠地の地上マップに立った状態で実行してください。設定変更は次回の操作から反映します。");
            note.AddTopic("データ保存先", Root);
            note.AddToggle("一般住民もエクスポート", exportResidents.Value, v => exportResidents.Value = v);
            note.AddButton("現在の冒険者をエクスポート", () => Confirm("現在のPC・ペット・本拠地をエクスポートしますか？", () =>
            {
                var data = Transfer.Export(exportResidents.Value);
                selected = data.Key;
                Notify("エクスポート完了：" + data.Leader.Name + "\n" + data.Land.Name + "\nペット " + data.Pets.Count + " 人/匹\n住民 " + data.Residents.Count);
            }));
            note.AddHeader("インポート・更新");
            List<Snapshot> list;
            try { list = Transfer.ListExports(); }
            catch (Exception ex) { note.AddText("データ一覧を取得できません：" + ex.Message); return; }
            if (list.Count == 0) note.AddText("移植用データがありません。");
            else
            {
                int index = list.FindIndex(x => x.Key == selected);
                if (index < 0) index = 0;
                selected = list[index].Key;
                var names = list.Select(x => x.Leader.Name + " / " + x.Land.Name + " / " + x.Key.Substring(0, 8)).ToList();
                note.AddDropdown("移植対象").SetList(index, names, (s, i) => s, (i, s) => selected = list[i].Key, false);
            }
            var modes = new List<string> { "個別設定", "すべて上書き", "既存データを保持" };
            note.AddDropdown("上書き方式").SetList((int)updateMode.Value, modes, (s, i) => s,
                (i, s) => updateMode.Value = (UpdateMode)i, false);
            note.AddText("以下は個別設定モード用。初回作成時はPC・ペットを全項目復元します。能力・遺伝子・身体部位は一体で更新します。");
            Toggle(note, "名前・プロフィール", updateIdentity);
            Toggle(note, "外見・PCC", updateAppearance);
            Toggle(note, "種族・職業・レベル・能力・魔法・スキル・遺伝子・身体部位", updateBuild);
            Toggle(note, "装備品", updateGear);
            Toggle(note, "信仰", updateFaith);
            Toggle(note, "ペットの追加・更新（上記の個別設定を適用）", updatePets);
            Toggle(note, "独立パーティの構成更新", updateParty);
            Toggle(note, "移植元で失ったペットを削除", removePets);
            Toggle(note, "エクスポート済み一般住民の追加・更新", updateResidents);
            Toggle(note, "領地名", updateLandName);
            Toggle(note, "地形・建築・設置家具・植物を一括上書き", updateMap);
            note.AddText("マップ上書きは対象領地から離れてセーブした後に実行。既存のローカル住民・家具の変更は失われる可能性があります。削除と地図上書きは慎重に選んでください。", FontColor.Passive);
            note.AddButton("選択した冒険者をインポート・更新", () =>
            {
                string key = selected;
                Options opt = ReadOptions();
                if (string.IsNullOrEmpty(key)) { Notify("移植対象がありません。"); return; }
                Confirm("選択した冒険者をインポートしますか？\n" + (opt.Map ? "領地マップを上書きします。\n" : "") +
                    (opt.RemovePets ? "移植元にいないペットを削除します。\n" : "") + "事前にセーブのバックアップを推奨します。", () =>
                    {
                        var data = Transfer.Read(key);
                        if (Transfer.Import(data, opt, true)) Notify("インポート・更新完了。\n変更を残すにはゲームをセーブしてください。");
                    });
            });
            note.AddButton("データ保存フォルダを開く", () =>
            {
                try { Directory.CreateDirectory(Transfer.DataRoot); System.Diagnostics.Process.Start("explorer.exe", "\"" + Transfer.DataRoot + "\""); }
                catch (Exception ex) { Notify(ex.Message); }
            });
            note.AddText("エクスポート後に一覧が変わった場合は、この設定画面を開き直してください。新しいゾーン定義の追加時は再起動通知が出ます。自動終了はしません。");
        }

        private static void Toggle(UINote note, string text, ConfigEntry<bool> cfg)
        { note.AddToggle(text, cfg.Value, v => cfg.Value = v); }

        private void Confirm(string message, Action action)
        {
            if (!Ready()) { Notify("セーブデータをロードしてから実行してください。"); return; }
            Dialog.YesNo(message, () => EClass.core.actionsNextFrame.Add(() => Run(action)));
        }
        private void Run(Action action)
        {
            if (busy) return;
            if (!Ready()) { Notify("ゲーム内で実行してください。"); return; }
            busy = true;
            try { action(); }
            catch (Exception ex) { Logger.LogError(ex); Notify("処理に失敗しました。\n" + ex.Message + "\n詳細はBepInExログを確認してください。\n途中で変更が入った場合はセーブせずロードし直してください。"); }
            finally { busy = false; }
        }
        internal static void Notify(string text)
        {
            if (EClass.core != null && EClass.core.actionsNextFrame != null)
                EClass.core.actionsNextFrame.Add(() => Dialog.Ok(text, null));
            else Dialog.Ok(text, null);
        }
        // A pending import belongs to the target save only. Never restart the game ourselves.
        private void Update()
        {
            if (busy || !Ready()) return;
            string path = Transfer.PendingPath;
            if (!File.Exists(path)) { attemptedPending = null; return; }
            if (Transfer.QueuedThisSession.Contains(path)) return;
            string signature = path + "|" + File.GetLastWriteTimeUtc(path).Ticks;
            if (attemptedPending == signature) return;
            attemptedPending = signature;
            Run(() =>
            {
                var p = Transfer.ReadJson<Pending>(path);
                var data = Transfer.Read(p.Key);
                if (p.Revision != data.Revision) throw new InvalidOperationException("再起動待ちの間に移植元が更新されました。設定画面から再実行してください。");
                if (!EClass.sources.zones.map.ContainsKey(data.ZoneId))
                { Notify("ゾーン定義が読み込まれていません。MODのルートとSourceGame.xlsxを確認してください。"); return; }
                if (Transfer.Import(data, p.Options, false)) Notify("再起動後のインポート完了。\nゲームをセーブしてください。");
            });
        }
    }

    public sealed class Options
    {
        public bool Identity, Appearance, Build, Gear, Faith, Pets, Party, RemovePets, Residents, LandName, Map;
        public static Options All()
        {
            return new Options
            {
                Identity = true,
                Appearance = true,
                Build = true,
                Gear = true,
                Faith = true,
                Pets = true,
                Party = true,
                RemovePets = true,
                Residents = true,
                LandName = true,
                Map = true
            };
        }
    }
    public sealed class Pending { public string Key, Revision; public Options Options; }
    public sealed class Snapshot
    {
        public int Schema = 1;
        public string Key, SourceSave, Revision, ExportedUtc;
        public CharacterData Leader;
        public List<CharacterData> Pets = new List<CharacterData>();
        public List<CharacterData> Residents = new List<CharacterData>();
        public LandData Land;
        [JsonIgnore] public string ZoneId { get { return "sda_" + Key; } }
    }
    public sealed class LandData
    {
        public string Name, Parent, Profile, Biome;
        public int X, Y, Icon, Electricity;
    }
    public sealed class CharacterData
    {
        public int Uid, Level, Exp, Feat, Age, X, Z, Skin, Fur, Material, MainElement, RarityLevel, DaysWithGod;
        public string Id, Name, Alias, Race, Job, Faith, Portrait, Tone, BioJson, PccJson, GenesJson;
        public bool Elemental, HasGearDna;
        public List<int> Slots = new List<int>();
        public List<int> Abilities;
        public List<ElementData> Elements = new List<ElementData>();
        public List<GearData> Gear = new List<GearData>();
    }
    public sealed class ElementData
    { public int Id, Value, Exp, Potential, TempPotential; }
    public sealed class GearData
    {
        public int Slot, Material, Level, GenLevel, RarityLevel, Enchant, Bless, Num, Skin, Dye;
        public bool Dyed;
        public string Id, AltName, DnaJson;
        public List<int> Sockets;
        public List<ElementData> Elements = new List<ElementData>();
    }

    internal static class Transfer
    {
        private const string Prefix = "net.naninu.savedataadventurer/";
        internal static readonly HashSet<string> QueuedThisSession = new HashSet<string>(StringComparer.Ordinal);
        internal static string DataRoot { get { return Path.Combine(Plugin.Root, "AdventurerData"); } }
        private static string Exports { get { return Path.Combine(DataRoot, "Exports"); } }
        private static string Maps { get { return Path.Combine(Plugin.Root, "Maps"); } }
        private static string Registered { get { return Path.Combine(DataRoot, "Registered"); } }
        internal static string PendingPath { get { return Path.Combine(DataRoot, "Pending", Hash(Game.id) + ".json"); } }
        private static string ExportFolder(string key) { CheckKey(key); return Path.Combine(Exports, key); }
        private static string MapPath(Snapshot d) { return Path.Combine(Maps, d.ZoneId + ".z"); }
        private static string Marker(Snapshot d, string role, int uid) { return Prefix + d.Key + "/" + role + "/" + uid; }
        private static readonly JsonSerializerSettings SafeGameJson = new JsonSerializerSettings
        {
            TypeNameHandling = TypeNameHandling.None,
            PreserveReferencesHandling = PreserveReferencesHandling.Objects,
            NullValueHandling = NullValueHandling.Ignore,
            ContractResolver = ShouldSerializeContractResolver.Instance
        };
        private static string Pack<T>(T value) { return ReferenceEquals(value, null) ? null : JsonConvert.SerializeObject(value, SafeGameJson); }
        private static T Unpack<T>(string json, T typeHint) { return string.IsNullOrEmpty(json) ? default(T) : JsonConvert.DeserializeObject<T>(json, SafeGameJson); }
        private static string Hash(string value)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value ?? ""))).Replace("-", "").ToLowerInvariant().Substring(0, 24);
        }
        private static void CheckKey(string key)
        { if (key == null || key.Length != 24 || key.Any(c => !(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f'))) throw new InvalidDataException("不正な移植ID"); }
        internal static T ReadJson<T>(string path) { return JsonConvert.DeserializeObject<T>(File.ReadAllText(path), new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None }); }
        private static void WriteJson(string path, object value) { AtomicWrite(path, tmp => File.WriteAllText(tmp, JsonConvert.SerializeObject(value, Formatting.Indented), new UTF8Encoding(false))); }
        internal static void AtomicWrite(string path, Action<string> write)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp-" + System.Guid.NewGuid().ToString("N");
            try { write(tmp); if (File.Exists(path)) File.Replace(tmp, path, path + ".bak"); else File.Move(tmp, path); }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
        private static void CheckPackage()
        {
            if (!File.Exists(Path.Combine(Plugin.Root, "package.xml"))) throw new InvalidOperationException("PackagePathをpackage.xmlがあるMODルートに設定し、再起動してください。");
        }
        internal static List<Snapshot> ListExports()
        {
            if (!Directory.Exists(Exports)) return new List<Snapshot>();
            var result = new List<Snapshot>();
            foreach (var dir in Directory.GetDirectories(Exports))
            {
                string name = Path.GetFileName(dir);
                if (name.Length != 24) continue;
                if (!File.Exists(Path.Combine(dir, "manifest.json"))) continue;
                result.Add(Read(name));
            }
            return result.OrderByDescending(x => x.ExportedUtc).ToList();
        }
        internal static Snapshot Read(string key)
        {
            var d = ReadJson<Snapshot>(Path.Combine(ExportFolder(key), "manifest.json"));
            if (d == null || d.Schema != 1 || d.Key != key || d.Leader == null || d.Land == null || d.Pets == null || d.Residents == null || string.IsNullOrEmpty(d.Revision) || d.Revision.Length != 32 || d.Revision.Any(c => !Uri.IsHexDigit(c))) throw new InvalidDataException("移植データが不正です。");
            return d;
        }
        private static string ExportMapPath(Snapshot d) { return Path.Combine(ExportFolder(d.Key), "revisions", d.Revision + ".z"); }
        private static List<ElementData> CaptureElements(ElementContainer container)
        {
            return container.dict.Values.Select(e => new ElementData
            {
                Id = e.id,
                Value = e.ValueWithoutLink,
                Exp = e.vExp,
                Potential = e.Potential,
                TempPotential = e.vTempPotential
            }).OrderBy(e => e.Id).ToList();
        }
        private static CharacterData Capture(Chara c, Zone home, Point fallback)
        {
            Point p = c.currentZone == home ? c.pos : fallback;
            if (p == null) p = fallback;
            var d = new CharacterData
            {
                Uid = c.uid,
                Id = c.id,
                Name = c.NameSimple,
                Alias = c._alias,
                Race = c.race.id,
                Job = c.job.id,
                Level = c.LV,
                Exp = c.exp,
                Feat = c.feat,
                Age = c.bio == null ? -1 : c.bio.GetAge(c),
                X = p.x,
                Z = p.z,
                Skin = c.idSkin,
                Fur = c.c_fur,
                Material = c.idMaterial,
                MainElement = c.c_idMainElement,
                Elemental = c.isElemental,
                RarityLevel = c.rarityLv,
                Faith = c.idFaith,
                DaysWithGod = c.c_daysWithGod,
                Portrait = c.c_idPortrait,
                Tone = c.c_idTone,
                BioJson = Pack(c.bio),
                PccJson = Pack(c.pccData),
                GenesJson = Pack(c.c_genes),
                Abilities = c._listAbility == null ? null : new List<int>(c._listAbility),
                Elements = CaptureElements(c.elements)
            };
            foreach (BodySlot slot in c.body.slots)
            {
                d.Slots.Add(slot.elementId);
                Thing t = slot.thing;
                if (t == null) continue;
                d.HasGearDna |= t.c_DNA != null;
                d.Gear.Add(new GearData
                {
                    Slot = slot.index,
                    Id = t.id,
                    Material = t.idMaterial,
                    Level = t.LV,
                    GenLevel = t.genLv,
                    RarityLevel = t.rarityLv,
                    Enchant = t.encLV,
                    Bless = (int)t.blessedState,
                    Num = t.Num,
                    Skin = t.idSkin,
                    Dyed = t.isDyed,
                    Dye = t.c_dyeMat,
                    AltName = t.c_altName,
                    DnaJson = Pack(t.c_DNA),
                    Sockets = t.sockets == null ? null : new List<int>(t.sockets),
                    Elements = CaptureElements(t.elements)
                });
            }
            return d;
        }
        internal static Snapshot Export(bool residents)
        {
            CheckPackage();
            Chara pc = EClass.pc;
            Zone home = pc.homeZone;
            if (home == null || home != EClass._zone || home.map == null || home.lv != 0 || home.subset != null || home.Region == null)
                throw new InvalidOperationException("本拠地の地上マップに移動してください。サブセット・別階層は対象外です。");
            string key = Hash(Game.id);
            var data = new Snapshot
            {
                Key = key,
                SourceSave = Game.id,
                Revision = System.Guid.NewGuid().ToString("N"),
                ExportedUtc = DateTime.UtcNow.ToString("o"),
                Leader = Capture(pc, home, pc.pos),
                Land = new LandData
                {
                    Name = home.Name,
                    Parent = home.Region.id,
                    Profile = home.IdProfile,
                    Biome = home.IdBiome,
                    X = home.x,
                    Y = home.y,
                    Icon = home.icon,
                    Electricity = home.BaseElectricity
                }
            };
            var seen = new HashSet<int> { pc.uid };
            if (pc.party != null)
                foreach (Chara pet in pc.party.members.ToList())
                    if (pet != null && !pet.isDead && !pet.isDestroyed && !pet.isSummon && seen.Add(pet.uid)) data.Pets.Add(Capture(pet, home, pc.pos));
            if (residents)
                foreach (Chara c in home.map.charas.Concat(EClass.game.cards.globalCharas.Values.Where(x => x.homeZone == home)).ToList())
                    if (c != null && !c.isDead && !c.isDestroyed && !c.isSummon && !c.IsMinion && !c.trait.IsUnique &&
                        c.homeZone == home && c.IsPCFaction && seen.Add(c.uid)) data.Residents.Add(Capture(c, home, pc.pos));
            string output = ExportMapPath(data);
            ExportLand(home, data, output);
            // Publish the manifest only after the revision's map was written successfully.
            WriteJson(Path.Combine(ExportFolder(key), "manifest.json"), data);
            return data;
        }
        private static void ExportLand(Zone home, Snapshot data, string path)
        {
            Map map = home.map;
            string stage = Path.Combine(DataRoot, "Work", System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            string dir = stage + "/";
            var things = map.things;
            var chars = map.charas;
            var serialized = map.serializedCharas;
            var dead = map.deadCharas;
            var deadShort = map.deadCharasShort;
            var oldCustom = map.custom;
            var oldWidths = map.cellWidths;
            var oldEffects = map.cellEffects;
            var oldCompression = map.compression;
            var oldVersion = map.version;
            string oldCustomId = oldCustom == null ? null : oldCustom.id;
            var export = new ZoneExportData { name = data.Land.Name, usermap = false };
            try
            {
                // Native map format, but explicitly exclude all characters/loose loot from the map.
                // Installed furniture is restored through native SerializedCards, not copied UID objects.
                map.things = new List<Thing>(); map.charas = new List<Chara>();
                map.serializedCharas = new List<Chara>(); map.deadCharas = new List<Chara>(); map.deadCharasShort = new List<Chara>();
                map.cellWidths = new Dictionary<string, int>(); map.cellEffects = new Dictionary<int, CellEffect>();
                map.Save(dir, export);
                foreach (Thing t in things)
                {
                    if (!t.IsInstalled || t.isDestroyed || t.c_altName == "DebugContainer") continue;
                    export.serializedCards.Add(t);
                    var card = export.serializedCards.cards[export.serializedCards.cards.Count - 1];
                    card.isEmpty = true;
                }
                map.ExportMetaData(dir, data.ZoneId);
                IO.SaveFile(dir + "export", export, compress: true);
                CopyDirIfExists(Path.Combine(home.pathSave, "Texture Replace"), Path.Combine(stage, "Texture Replace"));
                CopyDirIfExists(Path.Combine(home.pathTemp, "Texture Replace"), Path.Combine(stage, "Texture Replace"));
                AtomicWrite(path, tmp =>
                {
                    using (var f = File.Create(tmp)) using (var zip = new ZipArchive(f, ZipArchiveMode.Create))
                        foreach (string file in Directory.GetFiles(stage, "*", SearchOption.AllDirectories))
                        {
                            string entry = file.Substring(stage.Length + 1).Replace('\\', '/');
                            using (var input = File.OpenRead(file)) using (var output = zip.CreateEntry(entry).Open()) input.CopyTo(output);
                        }
                });
                if (!Zone.IsImportValid(path)) throw new InvalidDataException("出力した .z のメタデータをElinが認識できません。");
            }
            finally
            {
                map.things = things; map.charas = chars; map.serializedCharas = serialized; map.deadCharas = dead; map.deadCharasShort = deadShort;
                map.custom = oldCustom; if (oldCustom != null) oldCustom.id = oldCustomId;
                map.cellWidths = oldWidths; map.cellEffects = oldEffects; map.compression = oldCompression; map.version = oldVersion;
                if (Directory.Exists(stage)) Directory.Delete(stage, true);
            }
        }
        private static void CopyDirIfExists(string from, string to)
        {
            if (!Directory.Exists(from)) return;
            Directory.CreateDirectory(to);
            foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
            foreach (var dir in Directory.GetDirectories(from)) CopyDirIfExists(dir, Path.Combine(to, Path.GetFileName(dir)));
        }
        private static void InstallMap(Snapshot d)
        {
            string src = ExportMapPath(d);
            if (!File.Exists(src) || !Zone.IsImportValid(src)) throw new InvalidDataException("移植元の .z が存在しないか無効です。");
            AtomicWrite(MapPath(d), tmp => File.Copy(src, tmp));
        }
        private static Zone FindZone(Snapshot d) { return EClass.game.spatials.Find(d.ZoneId); }
        private static void RegisterSource(Snapshot d)
        {
            CheckPackage();
            // Separate generated workbook. Never overwrite an existing user-authored workbook.
            string book = Path.Combine(
                Plugin.Root, "LangMod", "EN", "SourceGame.xlsx"); string owner = Path.Combine(DataRoot, "generated-workbook.txt");
            if (File.Exists(book) && !File.Exists(owner)) throw new InvalidOperationException("既存のSourceGame.xlsxを保護しました。専用の空パッケージを使用するか、既存ファイルを別名で退避してください。");
            Directory.CreateDirectory(Registered);
            string record = Path.Combine(Registered, d.Key + ".json");
            var records = Directory.GetFiles(Registered, "*.json").Where(p => p != record).Select(ReadJson<Snapshot>).ToList();
            // Store only the small registration metadata, no character payload in the workbook registry.
            var row = new Snapshot { Key = d.Key, Land = d.Land };
            records.Add(row);
            ZoneWorkbook.Write(book, records);
            WriteJson(record, row);
            AtomicWrite(owner, tmp => File.WriteAllText(tmp, "Generated by " + Plugin.Guid));
        }
        internal static bool Import(Snapshot d, Options options, bool allowRestart)
        {
            CheckPackage();
            if (d.SourceSave == Game.id) throw new InvalidOperationException("元のセーブにはインポートできません。別のセーブをロードしてください。");
            if (options == null) throw new InvalidDataException("更新設定がありません。");
            if (d.Revision.Length != 32 || d.Revision.Any(c => !Uri.IsHexDigit(c))) throw new InvalidDataException("不正なリビジョン");
            Zone z = FindZone(d);
            if (!EClass.sources.zones.map.ContainsKey(d.ZoneId))
            {
                if (!allowRestart) throw new InvalidOperationException("ゾーン定義が未ロードです。");
                Validate(d.Leader, true, true, true);
                foreach (var c in d.Pets) Validate(c, true, true, true);
                foreach (var c in d.Residents) Validate(c, true, true, true);
                if (File.Exists(PendingPath))
                {
                    var old = ReadJson<Pending>(PendingPath);
                    if (old.Key != d.Key) throw new InvalidOperationException("別の冒険者が再起動待ちです。先に再起動して完了させてください。");
                }
                InstallMap(d); RegisterSource(d);
                WriteJson(PendingPath, new Pending { Key = d.Key, Revision = d.Revision, Options = options });
                QueuedThisSession.Add(PendingPath);
                Plugin.Notify("領地定義を追加しました。\nElinを再起動し、このセーブをロードしてください。\n再起動後にインポートを再開します。");
                return false;
            }
            if (z == null)
            {
                Validate(d.Leader, true, true, true);
                foreach (var c in d.Pets) Validate(c, true, true, true);
                foreach (var c in d.Residents) Validate(c, true, true, true);
                if (!File.Exists(MapPath(d))) InstallMap(d);
                var region = EClass.game.spatials.Find(d.Land.Parent) as Region;
                if (region == null) throw new InvalidOperationException("移植先リージョンがありません：" + d.Land.Parent);
                z = SpatialGen.Create(d.ZoneId, region, register: true) as Zone;
                if (z == null || !(z is Zone_SaveDataAdventurer)) throw new InvalidOperationException("専用Zoneクラスの生成に失敗しました。MODのクラス登録を確認してください。セーブせずロードし直してください。");
                if (region.IsActiveZone) region.elomap.SetZone(z.x, z.y, z);
            }
            if (!(z is Zone_SaveDataAdventurer) || z.IsPCFaction) throw new InvalidOperationException("対象ゾーンが専用の非プレイヤー領地ではありません。");
            if (z.IsActiveZone) throw new InvalidOperationException("対象領地から離れて実行してください。");
            Chara existing = FindCharacter(d, "leader", d.Leader, z);
            bool first = existing == null;
            // Validate every selected record before modifying characters or replacing the map.
            ValidateForApply(d.Leader, existing, options, first);
            var pets = new List<CharacterData>();
            if (first || options.Pets) pets.AddRange(d.Pets);
            foreach (var c in pets) ValidateForApply(c, FindCharacter(d, "pet", c, z), options, first);
            var residents = new List<CharacterData>();
            if (first || options.Residents) residents.AddRange(d.Residents);
            foreach (var c in residents) ValidateForApply(c, FindCharacter(d, "resident", c, z), options, first);
            if (options.Map && z.isGenerated && z.IsLoaded) throw new InvalidOperationException("対象領地のマップがまだメモリにあります。領地の外でセーブしてから再実行してください。");
            if (options.Map)
            {
                if (z.isGenerated)
                {
                    string backup = Path.Combine(DataRoot, "MapBackups", Hash(Game.id), d.Key, DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff"));
                    if (!File.Exists(Path.Combine(z.pathSave, "map"))) throw new IOException("既存マップをバックアップできません。先にゲームをセーブしてください。");
                    CopyDirIfExists(z.pathSave, backup);
                }
                InstallMap(d);
                // Keep spatial UID/global NPCs. Native Zone.Activate reimports the new .z on next entry.
                z.isGenerated = false; z.isMapSaved = false;
            }
            else if (!File.Exists(MapPath(d)) || (first && !z.isGenerated)) InstallMap(d);
            if (first || options.LandName) z.name = d.Land.Name;
            Chara leader = ApplyCharacter(d, "leader", d.Leader, z, options, first);
            foreach (var c in pets) ApplyCharacter(d, "pet", c, z, options, first);
            foreach (var c in residents) ApplyCharacter(d, "resident", c, z, options, first);
            if (options.RemovePets && !first) RemoveAbsentPets(d, z);
            if (first || options.Party) UpdateParty(d, z, leader);
            if (File.Exists(PendingPath)) File.Delete(PendingPath);
            QueuedThisSession.Remove(PendingPath);
            return true;
        }
        private static Chara FindCharacter(Snapshot d, string role, CharacterData c, Zone z)
        {
            int uid;
            if (!EClass.player.dialogFlags.TryGetValue(Marker(d, role, c.Uid), out uid) || uid == 0) return null;
            Chara npc;
            if (!EClass.game.cards.globalCharas.TryGetValue(uid, out npc) || npc == null || npc.isDestroyed) return null;
            if (npc.IsPC || npc.IsPCFaction || npc.homeZone != z) throw new InvalidOperationException("保存済みNPC参照が一致しません。別のキャラクターへの上書きを中止しました。");
            return npc;
        }
        private static void ValidateForApply(CharacterData d, Chara c, Options opt, bool first)
        {
            bool fresh = c == null || first;
            if (c != null && c.IsInActiveZone) throw new InvalidOperationException("移植先NPCが現在のマップにいます。別の場所で実行してください。");
            Validate(d, fresh || opt.Build, fresh || opt.Gear, fresh || opt.Faith);
            if (c == null) return;
            if (c.id != d.Id && opt.Build) throw new InvalidOperationException(d.Name + "：ベース種のIDが変わっています。既存NPCの種ID変更は非対応です。");
            bool oldDna = c.body.slots.Any(x => x.thing != null && x.thing.c_DNA != null);
            if (opt.Build != opt.Gear && (oldDna || d.HasGearDna)) throw new InvalidOperationException(d.Name + "：遺伝子付き装備があるため能力と装備を同時に更新してください。");
            if (opt.Build && !opt.Gear && (c.race.id != d.Race || !c.body.slots.Select(x => x.elementId).SequenceEqual(d.Slots)))
                throw new InvalidOperationException(d.Name + "：種族または身体部位が変化しています。装備も同時に更新してください。");
            if (opt.Gear && !opt.Build && !c.body.slots.Select(x => x.elementId).SequenceEqual(d.Slots))
                throw new InvalidOperationException(d.Name + "：身体部位が違います。能力も同時に更新してください。");
        }
        private static void Validate(CharacterData c, bool build, bool gear, bool faith)
        {
            if (c == null || c.Uid <= 0 || string.IsNullOrEmpty(c.Id) || !EClass.sources.charas.map.ContainsKey(c.Id)) throw new InvalidDataException("キャラクターのSource IDが存在しません：" + (c == null ? "null" : c.Id));
            if (build)
            {
                if (!EClass.sources.races.map.ContainsKey(c.Race) || !EClass.sources.jobs.map.ContainsKey(c.Job) || !EClass.sources.materials.map.ContainsKey(c.Material)) throw new InvalidDataException(c.Name + "：種族・職業・素材のMODが不足しています。");
                if (c.Level < 1 || c.Level > Chara.LevelLimit || c.Slots == null || c.Slots.Count == 0) throw new InvalidDataException(c.Name + "：レベルまたは身体部位が不正です。");
                CheckElements(c.Elements);
                foreach (int id in c.Slots) if (!EClass.sources.elements.map.ContainsKey(id)) throw new InvalidDataException("身体部位ID不足：" + id);
                if (c.MainElement != 0 && !EClass.sources.elements.map.ContainsKey(c.MainElement)) throw new InvalidDataException("主属性ID不足：" + c.MainElement);
            }
            if (gear)
            {
                var slots = new HashSet<int>();
                foreach (var t in c.Gear)
                {
                    if (t.Slot < 0 || t.Slot >= c.Slots.Count || !slots.Add(t.Slot) || !EClass.sources.things.map.ContainsKey(t.Id) || !EClass.sources.materials.map.ContainsKey(t.Material)) throw new InvalidDataException(c.Name + "：装備ID・素材・スロットが不正またはMOD不足：" + t.Id);
                    CheckElements(t.Elements);
                }
            }
            if (faith && !string.IsNullOrEmpty(c.Faith) && !EClass.game.religions.dictAll.ContainsKey(c.Faith)) throw new InvalidDataException("信仰が見つかりません：" + c.Faith);
        }
        private static void CheckElements(List<ElementData> list)
        {
            if (list == null) throw new InvalidDataException("能力データがありません。");
            var seen = new HashSet<int>();
            foreach (var e in list) if (!seen.Add(e.Id) || !EClass.sources.elements.map.ContainsKey(e.Id)) throw new InvalidDataException("能力IDが重複または不足：" + e.Id);
        }
        private static void RestoreElements(ElementContainer target, List<ElementData> source)
        {
            var ids = new HashSet<int>(source.Select(x => x.Id));
            foreach (var e in target.dict.Values.ToList())
                if (!ids.Contains(e.id)) { e.vBase = -e.vSource; e.vExp = 0; e.vPotential = 0; e.vTempPotential = 0; }
            foreach (var row in source)
            {
                Element e = target.GetOrCreateElement(row.Id);
                if (e == null) throw new InvalidDataException("能力を復元できません：" + row.Id);
                // Compensate for race/job/material vSource regenerated using the destination UID.
                // Do not copy vLink: equipment and faith links are rebuilt by native code.
                e.vBase = row.Value - e.vSource; e.vExp = row.Exp; e.vTempPotential = row.TempPotential;
                e.vPotential = row.Potential - row.TempPotential - e.vSourcePotential - e.MinPotential;
            }
        }
        private static Chara ApplyCharacter(Snapshot snapshot, string role, CharacterData d, Zone z, Options opt, bool first)
        {
            Chara c = FindCharacter(snapshot, role, d, z);
            bool fresh = c == null;
            bool all = fresh || first;
            if (!all && !opt.Identity && !opt.Appearance && !opt.Build && !opt.Gear && !opt.Faith) return c;
            if (fresh)
            {
                c = CharaGen.Create(d.Id, d.Level);
                // CharaGen/Card.Create assigns a new destination UID. Never reuse the exported UID.
                c.SetFaction(z.mainFaction);
                c.SetHostility(Hostility.Neutral);
                c.c_idBacker = 0;
                c.things.DestroyAll();
            }
            bool build = all || opt.Build, gear = all || opt.Gear;
            string retainedPcc = !all && !opt.Appearance && build ? Pack(c.pccData) : null;
            bool preservePcc = !all && !opt.Appearance && build;
            if (gear && !fresh)
                foreach (Thing old in c.body.slots.Where(s => s.thing != null).Select(s => s.thing).Distinct().ToList()) old.Destroy();
            if (build)
            {
                if (c.race.id != d.Race) c.ChangeRace(d.Race);
                if (c.job.id != d.Job) c.ChangeJob(d.Job);
                c.SetLv(d.Level); c.exp = d.Exp; c.rarityLv = d.RarityLevel;
                c.ChangeMaterial(d.Material, ignoreFixedMaterial: true);
                if (c.c_idMainElement != d.MainElement) c.SetMainElement(d.MainElement, elemental: d.Elemental);
                c.isElemental = d.Elemental;
                c.c_genes = Unpack(d.GenesJson, c.c_genes);
                c._listAbility = d.Abilities == null ? new List<int>() : new List<int>(d.Abilities);
                c._ability = null;
                RestoreElements(c.elements, d.Elements);
                c.feat = d.Feat;
            }
            if (gear)
            {
                // The exported character element values already include equipped DNA effects.
                // Reattach as CharaBody.SetOwner(deserialized:true) does, NOT Equip/DNA.Apply again.
                c.rawSlots = d.Slots.ToArray();
                c.body = new CharaBody();
                c.body.SetOwner(c);
                foreach (var item in d.Gear)
                {
                    Thing t = RestoreGear(item);
                    c.AddThing(t, tryStack: false);
                    if (t.parent != c) throw new InvalidOperationException("装備の格納に失敗：" + item.Id);
                    t.c_equippedSlot = item.Slot + 1;
                }
                c.body.SetOwner(c, deserialized: true);
                c.body.RefreshBodyParts();
                c.things.RefreshGrid();
                c.SetTempHand();
                if (build) { RestoreElements(c.elements, d.Elements); c.feat = d.Feat; }
            }
            if (all || opt.Identity)
            {
                c.c_altName = d.Name; c._alias = d.Alias; c.c_idTone = d.Tone;
                c.bio = Unpack(d.BioJson, c.bio) ?? c.bio;
                if (c.bio != null && d.Age >= 0) { c.c_lockedAge = 0; c.bio.SetAge(c, d.Age); }
            }
            if (preservePcc)
            {
                c.pccData = Unpack(retainedPcc, c.pccData);
                c._CreateRenderer(); if (c.IsPCC) c.SetPCCState(PCCState.Normal);
            }
            if (all || opt.Appearance)
            {
                c.pccData = Unpack(d.PccJson, c.pccData); c.idSkin = d.Skin; c.c_fur = d.Fur; c.c_idPortrait = d.Portrait;
                c._CreateRenderer(); if (c.IsPCC) c.SetPCCState(PCCState.Normal);
            }
            if (all || opt.Faith)
            {
                c.c_daysWithGod = d.DaysWithGod;
                c.SetFaith(string.IsNullOrEmpty(d.Faith) ? "eyth" : d.Faith);
            }
            c.RefreshFaithElement(); c.CalculateMaxStamina(); c.Refresh();
            if (fresh)
            {
                c.isSummon = false; c.isSale = false; c.isRestrained = false;
                c.SetBool("StayHomeZone", true);
                c.SetGlobal(z, d.X, d.Z);
                c.HealAll();
                EClass.player.dialogFlags[Marker(snapshot, role, d.Uid)] = c.uid;
            }
            else
            {
                // Existing NPC keeps its destination UID, position, relationships and ongoing state.
                c.SetBool("StayHomeZone", true);
                if (c.isDead) { c.Revive(); c.HealAll(); c.homeZone = z; c.currentZone = z; c.global.transition = new ZoneTransition { state = ZoneTransition.EnterState.Exact, x = d.X, z = d.Z }; }
            }
            return c;
        }
        private static Thing RestoreGear(GearData d)
        {
            Thing t = ThingGen.Create(d.Id, d.Material, Math.Max(1, d.GenLevel));
            t.LV = d.Level; t.rarityLv = d.RarityLevel; t.encLV = d.Enchant; t.blessedState = (BlessedState)d.Bless;
            t.SetNum(Math.Max(1, d.Num)); t.idSkin = d.Skin; t.isDyed = d.Dyed; t.c_dyeMat = d.Dye;
            t.c_altName = d.AltName; t.sockets = d.Sockets == null ? null : new List<int>(d.Sockets);
            t.c_DNA = Unpack(d.DnaJson, t.c_DNA); t.c_uidAttune = 0; t.c_equippedSlot = 0;
            t.things.DestroyAll(); RestoreElements(t.elements, d.Elements); t.RefreshColor();
            return t;
        }
        private static void UpdateParty(Snapshot d, Zone z, Chara leader)
        {
            var party = leader.party;
            if (party == null) party = EClass.game.parties.Create(leader);
            if (party == EClass.pc.party || party.leader != leader) throw new InvalidOperationException("対象NPCの独立パーティを確認できません。");
            // Party sync detaches missing imported pets, without destroying them unless RemovePets is enabled.
            var desired = new HashSet<int>();
            foreach (var p in d.Pets) { Chara c = FindCharacter(d, "pet", p, z); if (c != null) desired.Add(c.uid); }
            string prefix = Prefix + d.Key + "/pet/";
            var imported = new HashSet<int>(EClass.player.dialogFlags.Where(x => x.Key.StartsWith(prefix, StringComparison.Ordinal)).Select(x => x.Value));
            foreach (Chara member in party.members.ToList())
                if (member != leader && imported.Contains(member.uid) && !desired.Contains(member.uid)) party.RemoveMember(member);
            foreach (var p in d.Pets)
            {
                Chara c = FindCharacter(d, "pet", p, z);
                if (c == null || c.party == party) continue;
                if (c.party != null) throw new InvalidOperationException(c.Name + "：別のパーティに所属しています。");
                party.AddMemeber(c);
            }
        }
        private static void RemoveAbsentPets(Snapshot d, Zone z)
        {
            string prefix = Prefix + d.Key + "/pet/";
            var keep = new HashSet<string>(d.Pets.Select(p => Marker(d, "pet", p.Uid)));
            foreach (string key in EClass.player.dialogFlags.Keys.Where(x => x.StartsWith(prefix, StringComparison.Ordinal) && !keep.Contains(x)).ToList())
            {
                int uid = EClass.player.dialogFlags[key]; Chara c;
                if (EClass.game.cards.globalCharas.TryGetValue(uid, out c) && c != null)
                {
                    if (c.IsPC || c.IsPCFaction || c.homeZone != z || c.IsInActiveZone || c.party == EClass.pc.party) throw new InvalidOperationException("削除対象の確認に失敗。削除を中止しました。");
                    if (c.party != null) c.party.RemoveMember(c);
                    c.Destroy();
                }
                EClass.player.dialogFlags.Remove(key);
            }
        }
    }

    // A minimal OpenXML workbook containing only the Zone sheet. The first three rows
    // are taken from the supplied SourceGame.xlsx; do not copy the base game's data rows.
    internal static class ZoneWorkbook
    {
        private static readonly string[] Headers = { "id", "parent", "name_JP", "name", "type", "LV", "chance", "faction", "value", "idProfile", "idFile", "idBiome", "idGen", "idPlaylist", "tag", "cost", "dev", "image", "pos", "questTag", "textFlavor_JP", "textFlavor", "detail_JP", "detail" };
        private static readonly string[] Types = { "string", "string", "string", "string", "string", "int", "int", "string", "int", "string", "string[]", "string", "string", "string", "string[]", "int", "int", "string", "int[]", "string[]", "string", "string", "string", "string" };
        private static readonly string[] Defaults = { null, null, null, null, "Zone", "1", "100", null, null, null, null, "Plain", null, null, null, null, "0", "default", null, null, null, null, null, null };
        private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private static readonly XNamespace P = "http://schemas.openxmlformats.org/package/2006/relationships";
        private static readonly XNamespace C = "http://schemas.openxmlformats.org/package/2006/content-types";
        internal static void Write(string path, List<Snapshot> rows)
        {
            var sheetData = new XElement(S + "sheetData", Row(1, Headers), Row(2, Types), Row(3, Defaults));
            int n = 4;
            foreach (var d in rows.OrderBy(x => x.Key))
            {
                var l = d.Land;
                string[] v ={d.ZoneId,l.Parent,l.Name,l.Name,"Zone_SaveDataAdventurer","1","100",null,"0",l.Profile,d.ZoneId,
                    string.IsNullOrEmpty(l.Biome)?"Plain":l.Biome,null,null,"addMap("+l.Parent+"),light",null,"0","default",
                    l.X.ToString(CultureInfo.InvariantCulture)+","+l.Y.ToString(CultureInfo.InvariantCulture)+","+l.Icon.ToString(CultureInfo.InvariantCulture),null,null,null,null,null};
                sheetData.Add(Row(n++, v));
            }
            Transfer.AtomicWrite(path, tmp =>
            {
                using (var fs = File.Create(tmp)) using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    Add(zip, "[Content_Types].xml", new XElement(C + "Types",
                        new XElement(C + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                        new XElement(C + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                        new XElement(C + "Override", new XAttribute("PartName", "/xl/workbook.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
                        new XElement(C + "Override", new XAttribute("PartName", "/xl/worksheets/sheet1.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"))));
                    Add(zip, "_rels/.rels", new XElement(P + "Relationships", Relationship("rId1", R.NamespaceName + "/officeDocument", "xl/workbook.xml")));
                    Add(zip, "xl/workbook.xml", new XElement(S + "workbook", new XAttribute(XNamespace.Xmlns + "r", R),
                        new XElement(S + "sheets", new XElement(S + "sheet", new XAttribute("name", "Zone"), new XAttribute("sheetId", 1), new XAttribute(R + "id", "rId1")))));
                    Add(zip, "xl/_rels/workbook.xml.rels", new XElement(P + "Relationships", Relationship("rId1", R.NamespaceName + "/worksheet", "worksheets/sheet1.xml")));
                    Add(zip, "xl/worksheets/sheet1.xml", new XElement(S + "worksheet", new XElement(S + "dimension", new XAttribute("ref", "A1:X" + (n - 1))), sheetData));
                }
            });
        }
        private static XElement Relationship(string id, string type, string target)
        { return new XElement(P + "Relationship", new XAttribute("Id", id), new XAttribute("Type", type), new XAttribute("Target", target)); }
        private static XElement Row(int index, string[] values)
        {
            var r = new XElement(S + "row", new XAttribute("r", index));
            for (int i = 0; i < values.Length; i++) if (values[i] != null)
                r.Add(new XElement(S + "c", new XAttribute("r", ((char)('A' + i)).ToString() + index), new XAttribute("t", "inlineStr"),
                    new XElement(S + "is", new XElement(S + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), values[i]))));
            return r;
        }
        private static void Add(ZipArchive zip, string path, XElement root)
        { using (var stream = zip.CreateEntry(path).Open()) new XDocument(new XDeclaration("1.0", "UTF-8", null), root).Save(stream); }
    }
}

// Keep this type in the global namespace so the SourceGame Zone.type can resolve its name.
public class Zone_SaveDataAdventurer : Zone_Town
{
    public override bool ShouldRegenerate { get { return false; } }
    public override bool CanSpawnAdv { get { return false; } }
    public override bool RevealRoom { get { return true; } }
    public override bool MakeTownProperties { get { return true; } }
    public override int BaseElectricity { get { return 1000; } }
    public override string idExport { get { return id; } }
    public override string pathExport { get { return Path.Combine(SaveDataAdventurer.Plugin.Root, "Maps", id + ".z"); } }
    public override void OnRegenerate() { }
    public override void OnGenerateMap()
    {
        // Skip procedural spawns/ore and empty exported furniture containers.
        foreach (Thing t in map.things.ToList()) if (t.IsContainer) { t.things.DestroyAll(); t.c_lockLv = 0; }
    }
}
