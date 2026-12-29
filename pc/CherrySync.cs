// CherrySync PC companion: syncs the Hollow Knight: Silksong save with the CherrySync Switch homebrew
// over Wi-Fi. Converts between the Switch (plain JSON) and PC (AES-wrapped) formats, backs up
// whatever it is about to replace, and syncs achievements both ways.
//
//   CherrySync.exe [--minimized]        run the app (window + tray; listens on TCP/UDP 47810)
//   CherrySync.exe --steam <appId> list         print Steam's unlocked achievements for that game (child process)
//   CherrySync.exe --steam <appId> unlock A B   unlock achievements A B on Steam (child process)
//   CherrySync.exe --test-startup [on|off]              make or remove the "Start with Windows" shortcut, then print its state
//   CherrySync.exe --test-mac <pcAddress>               print the "mac=" line a Switch gets (for its wake-up signal)
//   CherrySync.exe --test-slots                         print each game's PC save folder and slots (changes nothing)
//   CherrySync.exe --test-push <dir> <pcDir>            apply an extracted Switch save to a PC folder (no Steam)
//   CherrySync.exe --test-pull <dir> <pcDir> <outDir>   build what the Switch would receive (no Steam)
//   The --test-* modes are for Silksong; add "--game hk" for Hollow Knight. Their output only shows when redirected
//   (e.g. "| Out-String"), because CherrySync.exe is a window app.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("CherrySync")]
[assembly: System.Reflection.AssemblyProduct("CherrySync")]
[assembly: System.Reflection.AssemblyDescription("Hollow Knight and Silksong save sync between Switch and PC")]
[assembly: System.Reflection.AssemblyCompany("springah")]
[assembly: System.Reflection.AssemblyCopyright("springah, based on SilkSync by notrealryan")]
[assembly: System.Reflection.AssemblyVersion("0.4.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("0.4.0.0")]

// The games CherrySync knows. Id is what the Switch app sends at the start of a request (commands 11-16);
// commands 1-6 carry no game and mean Silksong, so an older Switch app keeps working.
class Game {
    public int Id; public long AppId;
    public string Name, Short;          // "Hollow Knight", and "hk" for --game on the command line
    public string PcFolder;             // under %USERPROFILE%\AppData\LocalLow\Team Cherry
    public bool SteamIdFolder;          // saves are in a numeric (Steam ID) subfolder of PcFolder
    public string[] Processes;          // process names of the running game
    public string BackupFolder;         // subfolder of "backups" ("" = backups itself, where Silksong's always were)
    public string AreasRes, Stat3Key;   // area table resource; the third stat shown (shell shards / essence)
    public string MoneyIcon, Stat3Icon; // the pictures beside the currency and the third stat
    public bool AreaFromMapZone;        // area = the save's mapZone number rather than its respawn scene
    public bool Achievements;           // achievement sync is known to work for this game
    public static readonly Game Silksong = new Game { Id = 0, AppId = 1030300, Name = "Silksong", Short = "silksong", PcFolder = "Hollow Knight Silksong", SteamIdFolder = true,
        Processes = new[] { "Hollow Knight Silksong" }, BackupFolder = "", AreasRes = "areas.txt", Stat3Key = "\"ShellShards\":", MoneyIcon = "ico_rosary.png", Stat3Icon = "ico_shard.png", Achievements = true };
    public static readonly Game HollowKnight = new Game { Id = 1, AppId = 367520, Name = "Hollow Knight", Short = "hk", PcFolder = "Hollow Knight", SteamIdFolder = false,
        Processes = new[] { "hollow_knight", "Hollow Knight" }, BackupFolder = "Hollow Knight", AreasRes = "areas_hk.txt", Stat3Key = "\"dreamOrbs\":", MoneyIcon = "ico_geo.png", Stat3Icon = "ico_essence.png", AreaFromMapZone = true, Achievements = true };
    public static readonly Game[] All = { Silksong, HollowKnight };
    public static Game ById(int id) { return All.FirstOrDefault(g => g.Id == id); }
    public static Game ByShort(string s) { return All.FirstOrDefault(g => string.Equals(g.Short, s, StringComparison.OrdinalIgnoreCase)); }
}

static class Crypt {
    static readonly byte[] Key = Encoding.UTF8.GetBytes("UKu52ePUBwetZ9wNX88o54dnfKRu0T1l");
    static readonly byte[] Header = { 0, 1, 0, 0, 0, 255, 255, 255, 255, 1, 0, 0, 0, 0, 0, 0, 0, 6, 1, 0, 0, 0 };
    static Aes A() { var a = Aes.Create(); a.Key = Key; a.Mode = CipherMode.ECB; a.Padding = PaddingMode.PKCS7; return a; }
    public static bool IsPc(byte[] f) { if (f.Length < Header.Length + 2) return false; for (int i = 0; i < Header.Length; i++) if (f[i] != Header[i]) return false; return true; }
    public static byte[] Decrypt(byte[] f) {
        if (!IsPc(f)) throw new InvalidDataException("not a PC save file");
        int p = Header.Length, len = 0, shift = 0; byte b;
        do { if (p >= f.Length || shift > 28) throw new InvalidDataException("bad length"); b = f[p++]; len |= (b & 0x7F) << shift; shift += 7; } while ((b & 0x80) != 0);
        if (len < 0 || p + len >= f.Length || f[p + len] != 0x0B) throw new InvalidDataException("missing end record");
        byte[] enc = Convert.FromBase64String(Encoding.ASCII.GetString(f, p, len));
        using (var a = A()) return a.CreateDecryptor().TransformFinalBlock(enc, 0, enc.Length);
    }
    public static byte[] Encrypt(byte[] plain) {
        byte[] enc; using (var a = A()) enc = a.CreateEncryptor().TransformFinalBlock(plain, 0, plain.Length);
        byte[] s = Encoding.ASCII.GetBytes(Convert.ToBase64String(enc));
        var ms = new MemoryStream(); ms.Write(Header, 0, Header.Length);
        int len = s.Length; while (len >= 0x80) { ms.WriteByte((byte)(len | 0x80)); len >>= 7; } ms.WriteByte((byte)len);
        ms.Write(s, 0, s.Length); ms.WriteByte(0x0B); return ms.ToArray();
    }
}

// Save-file conversions. Switch: user*.dat = plain JSON; restore points = {"data":"base64(plain json)",...}.
// PC: user*.dat = Encrypt(json); restore points = Encrypt({"data":"base64(Encrypt(json))",...}).
static class Convert2 {
    static readonly Regex Data = new Regex("^\\{\"data\":\"([A-Za-z0-9+/=]*)\"");
    public static byte[] SwitchSaveToPc(byte[] plain) { CheckJson(plain); return Crypt.Encrypt(plain); }
    public static byte[] PcSaveToSwitch(byte[] pc) { var p = Crypt.Decrypt(pc); CheckJson(p); return p; }
    public static byte[] SwitchRestoreToPc(byte[] sw) {
        string outer = Utf8(sw); var m = Data.Match(outer); if (!m.Success) throw new InvalidDataException("restore point layout");
        byte[] inner = Convert.FromBase64String(m.Groups[1].Value); CheckJson(inner);
        string newOuter = outer.Substring(0, m.Groups[1].Index) + Convert.ToBase64String(Crypt.Encrypt(inner)) + outer.Substring(m.Groups[1].Index + m.Groups[1].Length);
        return Crypt.Encrypt(new UTF8Encoding(false).GetBytes(newOuter));
    }
    public static byte[] PcRestoreToSwitch(byte[] pc) {
        string outer = Utf8(Crypt.Decrypt(pc)); var m = Data.Match(outer); if (!m.Success) throw new InvalidDataException("restore point layout");
        byte[] inner = Crypt.Decrypt(Convert.FromBase64String(m.Groups[1].Value)); CheckJson(inner);
        string newOuter = outer.Substring(0, m.Groups[1].Index) + Convert.ToBase64String(inner) + outer.Substring(m.Groups[1].Index + m.Groups[1].Length);
        return new UTF8Encoding(false).GetBytes(newOuter);
    }
    public static string Utf8(byte[] b) { int o = (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) ? 3 : 0; return Encoding.UTF8.GetString(b, o, b.Length - o); }
    static void CheckJson(byte[] b) {
        string s = Utf8(b).TrimEnd();
        if (!(s.StartsWith("{") && s.EndsWith("}")) || (s.IndexOf("\"playerData\"", StringComparison.Ordinal) < 0 && s.IndexOf("\"saveGameData\"", StringComparison.Ordinal) < 0))
            throw new InvalidDataException("not a Hollow Knight or Silksong save");
    }
    // Hash = FNV-1a 64 of the save's plain JSON (the Switch app computes the same), so "same save" means identical data.
    public class Info { public double Pct, Hours; public string Version = "?", Area = ""; public ulong Hash; public int Masks, Rosaries, Shards; }
    // The slot number inside the save is left out of the hash, so a copy that sits in another slot still counts as the same save.
    public static ulong Fnv(byte[] b) {
        int i, e; ProfileIdRange(Encoding.GetEncoding(28591).GetString(b), out i, out e);
        ulong h = 14695981039346656037UL;
        for (int k = 0; k < b.Length; k++) { if (k >= i && k < e) continue; h ^= b[k]; h *= 1099511628211UL; }
        return h;
    }
    // Where the save's slot number ("profileID") is, in a Latin-1 view of the file (one char per byte); i = e if there is none.
    static void ProfileIdRange(string s, out int i, out int e) {
        i = Find(s, "\"profileID\":"); if (i < 0) i = s.Length;
        e = i; while (e < s.Length && s[e] >= '0' && s[e] <= '9') e++;
    }
    // Exact play time: "28h 24m 13s".
    public static long Secs(double hours) { return (long)Math.Round(hours * 3600); }
    public static string Hm(double hours) { long t = Secs(hours); return string.Format(Inv, "{0}h {1:00}m {2:00}s", t / 3600, t / 60 % 60, t % 60); }
    // "45s older" / "3m 12s older" / "1h 05m 00s newer" / "same play time" for a difference in hours.
    public static string Delta(double d, out bool newer) {
        newer = false; long t = Math.Abs(Secs(d));
        if (t == 0) return "same play time";
        newer = d > 0;
        string amount = t < 60 ? t + "s" : t < 3600 ? string.Format(Inv, "{0}m {1:00}s", t / 60, t % 60) : string.Format(Inv, "{0}h {1:00}m {2:00}s", t / 3600, t / 60 % 60, t % 60);
        return amount + (d < 0 ? " older" : " newer");
    }
    // Rosaries = the currency (geo in Hollow Knight); Shards = the game's third stat (shell shards / essence).
    public static Info Read(byte[] plain, Game g) {
        string s = Utf8(plain); var v = Str(s, "\"version\":\""); if (string.IsNullOrEmpty(v)) v = "?";
        string area;
        if (g.AreaFromMapZone) area = Areas.Name(g, ((int)Num(s, "\"mapZone\":")).ToString(Inv), "");
        else area = Areas.Name(g, Str(s, "\"respawnScene\":\"") ?? "", Str(s, "\"currentArea\":\"") ?? "");
        return new Info { Pct = Num(s, "\"completionPercentage\":"), Hours = Num(s, "\"playTime\":") / 3600, Version = v, Hash = Fnv(plain),
                          Masks = (int)Num(s, "\"maxHealth\":"), Rosaries = (int)Num(s, "\"geo\":"), Shards = (int)Num(s, g.Stat3Key), Area = area };
    }
    public static string Summary(byte[] plain, Game g) { var i = Read(plain, g); return string.Format(Inv, "{0:0}%, {1} (v{2})", i.Pct, Hm(i.Hours), i.Version); }
    public static readonly IFormatProvider Inv = System.Globalization.CultureInfo.InvariantCulture;
    // Where a key's value starts. Looks at the player's own data first (depth 2, i.e. {"playerData":{ here }}), because
    // the same names also appear in nested records (e.g. a second "ShellShards" with another number).
    static int Find(string s, string key) {
        int depth = 0; bool str = false;
        for (int i = 0; i < s.Length; i++) {
            char c = s[i];
            if (str) { if (c == '\\') i++; else if (c == '"') str = false; continue; }
            if (c == '"') { if (depth == 2 && string.CompareOrdinal(s, i, key, 0, key.Length) == 0) return i + key.Length; str = true; }
            else if (c == '{' || c == '[') depth++; else if (c == '}' || c == ']') depth--;
        }
        int j = s.IndexOf(key, StringComparison.Ordinal); return j < 0 ? -1 : j + key.Length;
    }
    static string Str(string s, string key) {   // key like "\"version\":\""
        int i = Find(s, key); if (i < 0) return null; int e = s.IndexOf('"', i); return e < 0 ? null : s.Substring(i, e - i);
    }
    static double Num(string s, string key) {
        int i = Find(s, key); if (i < 0) return 0;
        var m = Regex.Match(s.Substring(i, Math.Min(40, s.Length - i)), "^-?[0-9.Ee+-]+");
        double d; return m.Success && double.TryParse(m.Value, System.Globalization.NumberStyles.Float, Inv, out d) ? d : 0;
    }
    // A save records which slot it belongs to ("profileID"); a copy into another slot gets that slot's number.
    // Every other byte stays as it was.
    public static byte[] SetProfileId(byte[] plain, int slot) {
        var l1 = Encoding.GetEncoding(28591); string s = l1.GetString(plain);   // Latin-1: one char per byte
        int i, e; ProfileIdRange(s, out i, out e);
        if (e == i) return plain;
        return l1.GetBytes(s.Substring(0, i) + slot.ToString(Inv) + s.Substring(e));
    }
    // Compares "1.0.30000"-style versions; returns >0 if a is newer.
    public static int CompareVersion(string a, string b) {
        var x = (a ?? "").Split('.'); var y = (b ?? "").Split('.');
        for (int i = 0; i < Math.Max(x.Length, y.Length); i++) {
            int p, q; int.TryParse(i < x.Length ? x[i] : "0", out p); int.TryParse(i < y.Length ? y[i] : "0", out q);
            if (p != q) return p.CompareTo(q);
        }
        return 0;
    }
}

// Where a save is: the region of its respawn scene (areas.txt, shared with the Switch app), else the
// save's currentArea code made readable ("BONE_FOREST" -> "Bone Forest").
// Hollow Knight's table (areas_hk.txt) is keyed by the save's mapZone number instead of a scene.
static class Areas {
    class Table { public Dictionary<string, string> Exact = new Dictionary<string, string>(StringComparer.Ordinal); public List<KeyValuePair<string, string>> Prefixes = new List<KeyValuePair<string, string>>(); }
    static readonly Dictionary<Game, Table> tables = new Dictionary<Game, Table>();
    static Table Load(Game g) {
        var t = new Table();
        var st = typeof(Areas).Assembly.GetManifestResourceStream(g.AreasRes); if (st == null) return t;
        using (var r = new StreamReader(st, Encoding.UTF8))
            for (string line; (line = r.ReadLine()) != null; ) {
                if (line.StartsWith("#") || !line.Contains("\t")) continue;
                var kv = line.Split('\t');
                if (kv[0].EndsWith("*")) t.Prefixes.Add(new KeyValuePair<string, string>(kv[0].TrimEnd('*'), kv[1])); else t.Exact[kv[0]] = kv[1];
            }
        t.Prefixes = t.Prefixes.OrderByDescending(p => p.Key.Length).ToList();
        return t;
    }
    public static string Name(Game g, string scene, string code) {
        Table t; lock (tables) { if (!tables.TryGetValue(g, out t)) tables[g] = t = Load(g); }
        string r;
        if (scene != "" && t.Exact.TryGetValue(scene, out r)) return r;
        foreach (var p in t.Prefixes) if (scene.StartsWith(p.Key, StringComparison.Ordinal)) return p.Value;
        return string.Join(" ", code.Split(new[] { '_' }, StringSplitOptions.RemoveEmptyEntries).Select(w => w.Substring(0, 1) + w.Substring(1).ToLowerInvariant()));
    }
}

// Achievement lists inside shared.dat. Switch: plain JSON pairs "HollowKnight.Achievement.X.IsAchieved"="1".
// PC: encrypted JSON pairs "X"="1" (the game's local record).
static class Achievements {
    const string Pre = "HollowKnight.Achievement.", Post = ".IsAchieved";
    static readonly Regex Pair = new Regex("\\{\"Key\":\"((?:[^\"\\\\]|\\\\.)*)\",\"Value\":\"((?:[^\"\\\\]|\\\\.)*)\"\\}");
    public static HashSet<string> FromSwitchShared(byte[] plain) {
        var r = new HashSet<string>();
        foreach (Match m in Pair.Matches(Convert2.Utf8(plain)))
            if (m.Groups[1].Value.StartsWith(Pre) && m.Groups[1].Value.EndsWith(Post) && m.Groups[2].Value == "1")
                r.Add(m.Groups[1].Value.Substring(Pre.Length, m.Groups[1].Value.Length - Pre.Length - Post.Length));
        return r;
    }
    public static HashSet<string> FromPcShared(byte[] enc, ICollection<string> known) {
        var r = new HashSet<string>();
        foreach (Match m in Pair.Matches(Convert2.Utf8(Crypt.Decrypt(enc))))
            if (m.Groups[2].Value == "1" && known.Contains(m.Groups[1].Value)) r.Add(m.Groups[1].Value);
        return r;
    }
    // Adds achievements to a Switch shared.dat, keeping every other byte as it was.
    public static byte[] AddToSwitchShared(byte[] plain, IEnumerable<string> add, out List<string> added) {
        string s = Convert2.Utf8(plain); var have = FromSwitchShared(plain); added = new List<string>();
        var sb = new StringBuilder();
        foreach (var a in add.Where(x => Regex.IsMatch(x, "^[A-Z0-9_]+$")).OrderBy(x => x)) {
            if (have.Contains(a) || s.Contains("\"" + Pre + a + Post + "\"")) continue;
            sb.Append(",{\"Key\":\"" + Pre + a + Post + "\",\"Value\":\"1\"}"); added.Add(a);
        }
        if (sb.Length == 0) return plain;
        int end = s.LastIndexOf(']'); if (end < 0) throw new InvalidDataException("shared.dat layout");
        string ins = sb.ToString(); if (s.Substring(0, end).TrimEnd().EndsWith("[")) ins = ins.Substring(1);
        return new UTF8Encoding(false).GetBytes(s.Substring(0, end) + ins + s.Substring(end));
    }
}

// Talks to Steam through Steam Achievement Manager's SAM.API.dll, in a child process so that
// Steam stops showing "playing Silksong" as soon as it exits.
static class SteamAch {
    public static string SteamPath() {
        using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")) return k == null ? null : ((string)k.GetValue("SteamPath") ?? "").Replace('/', '\\');
    }
    public static List<string> SchemaNames(long appId) {
        var path = Path.Combine(SteamPath() ?? "", @"appcache\stats\UserGameStatsSchema_" + appId + ".bin");
        var names = new List<string>();
        int i = 0; Kv.Walk(File.ReadAllBytes(path), ref i, "", (k, v) => { if (k.EndsWith("/name") && k.Contains("/bits/") && v is string) names.Add((string)v); });
        return names;
    }
    public static int Run(string[] args) {  // child process: --steam <appId> list | unlock A B ...
        try {
            long appId; if (args.Length < 3 || !long.TryParse(args[1], out appId)) { Console.WriteLine("ERROR bad arguments"); return 1; }
            var names = SchemaNames(appId);
            var client = new SAM.API.Client();
            client.Initialize(appId);
            var cb = client.CreateAndRegisterCallback<SAM.API.Callbacks.UserStatsReceived>();
            bool got = false; int result = 0;
            cb.OnRun += p => { got = true; result = p.Result; };
            client.SteamUserStats.RequestUserStats(client.SteamUser.GetSteamId());
            for (int t = 0; t < 150 && !got; t++) { client.RunCallbacks(false); Thread.Sleep(100); }
            if (!got || result != 1) { Console.WriteLine("ERROR Steam did not return your achievements (result " + result + ")"); return 2; }
            var unlocked = new HashSet<string>();
            foreach (var n in names) { bool a; if (client.SteamUserStats.GetAchievement(n, out a) && a) unlocked.Add(n); }
            if (args[2] == "unlock") {
                var todo = args.Skip(3).Where(n => names.Contains(n) && !unlocked.Contains(n)).ToList();
                foreach (var n in todo) if (client.SteamUserStats.SetAchievement(n, true)) Console.WriteLine("NEW " + n);
                if (todo.Count > 0 && !client.SteamUserStats.StoreStats()) { Console.WriteLine("ERROR StoreStats failed"); return 3; }
                for (int t = 0; t < 10; t++) { client.RunCallbacks(false); Thread.Sleep(100); }
                foreach (var n in todo) unlocked.Add(n);
            }
            foreach (var n in unlocked.OrderBy(x => x)) Console.WriteLine("HAVE " + n);
            return 0;
        } catch (Exception e) { Console.WriteLine("ERROR " + e.Message.Replace('\n', ' ')); return 1; }
    }
    public static bool Call(Game g, IEnumerable<string> args, out HashSet<string> have, out List<string> fresh, out string error) {
        have = new HashSet<string>(); fresh = new List<string>(); error = null;
        if (Process.GetProcessesByName("steam").Length == 0) { error = "Steam is not running"; return false; }
        var psi = new ProcessStartInfo(Application.ExecutablePath, "--steam " + g.AppId + " " + string.Join(" ", args)) {
            UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true, WorkingDirectory = Sync.AppDir };
        using (var p = Process.Start(psi)) {
            var read = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(60000)) { try { p.Kill(); } catch { } error = "Steam took too long to answer"; return false; }
            foreach (var line in read.Result.Split('\n').Select(l => l.Trim())) {
                if (line.StartsWith("HAVE ")) have.Add(line.Substring(5));
                else if (line.StartsWith("NEW ")) fresh.Add(line.Substring(4));
                else if (line.StartsWith("ERROR ")) error = line.Substring(6);
            }
            if (error == null && p.ExitCode != 0) error = "Steam helper exited with code " + p.ExitCode;
            return error == null;
        }
    }
}

static class Kv {  // Valve binary KeyValues reader
    public static void Walk(byte[] b, ref int i, string path, Action<string, object> f) {
        while (i < b.Length) {
            byte t = b[i++]; if (t == 8 || t == 11) return;
            int j = Array.IndexOf(b, (byte)0, i); string k = Encoding.UTF8.GetString(b, i, j - i); i = j + 1;
            string p = path + "/" + k;
            switch (t) {
                case 0: Walk(b, ref i, p, f); break;
                case 1: j = Array.IndexOf(b, (byte)0, i); f(p, Encoding.UTF8.GetString(b, i, j - i)); i = j + 1; break;
                case 2: case 4: case 6: f(p, BitConverter.ToInt32(b, i)); i += 4; break;
                case 3: f(p, BitConverter.ToSingle(b, i)); i += 4; break;
                case 7: case 10: f(p, BitConverter.ToUInt64(b, i)); i += 8; break;
                default: throw new InvalidDataException("kv type " + t);
            }
        }
    }
}

static class Archive {  // u32 count, then (u16 nameLen, name, u32 size, data)*
    public static Dictionary<string, byte[]> Read(byte[] b) {
        var d = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        if (b.Length < 4) throw new InvalidDataException("empty archive");
        int o = 4; uint n = BitConverter.ToUInt32(b, 0); if (n > 4096) throw new InvalidDataException("too many files");
        for (uint k = 0; k < n; k++) {
            int nl = BitConverter.ToUInt16(b, o); o += 2; string name = Encoding.UTF8.GetString(b, o, nl); o += nl;
            long sz = BitConverter.ToUInt32(b, o); o += 4; if (sz > b.Length - o) throw new InvalidDataException("truncated archive");
            var data = new byte[sz]; Buffer.BlockCopy(b, o, data, 0, (int)sz); o += (int)sz;
            if (name.Length == 0 || name.Contains("..") || name.StartsWith("/") || name.Contains("\\") || name.Contains(":")) throw new InvalidDataException("bad name " + name);
            d[name] = data;
        }
        return d;
    }
    public static byte[] Write(IEnumerable<KeyValuePair<string, byte[]>> files) {
        var ms = new MemoryStream(); var list = files.ToList(); var w = new BinaryWriter(ms);
        w.Write((uint)list.Count);
        foreach (var f in list) { var n = Encoding.UTF8.GetBytes(f.Key); w.Write((ushort)n.Length); w.Write(n); w.Write((uint)f.Value.Length); w.Write(f.Value); }
        return ms.ToArray();
    }
    public static Dictionary<string, byte[]> ReadDir(string dir) {
        var d = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            d[f.Substring(dir.Length).TrimStart('\\', '/').Replace('\\', '/')] = File.ReadAllBytes(f);
        return d;
    }
}

class SlotInfo { public Game Game; public int Slot; public Convert2.Info Info; public DateTime Saved; }

static class Sync {
    public static readonly Regex UserFile = new Regex("^user([1-4])\\.dat$"), RestoreFile = new Regex("^Restore_Points([1-4])/[^/]+\\.dat$");
    public static readonly string AppDir = Path.GetDirectoryName(Application.ExecutablePath);
    // Where backups and the log go: next to CherrySync.exe when that folder is writable, else %LOCALAPPDATA%\CherrySync.
    public static string Root = PickDataDir();
    static string PickDataDir() {
        try { var t = Path.Combine(AppDir, ".cherrysync-write-test"); File.WriteAllText(t, ""); File.Delete(t); return AppDir; }
        catch { var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CherrySync"); Directory.CreateDirectory(d); return d; }
    }
    public static string BackupRoot { get { return Path.Combine(Root, "backups"); } }
    // Silksong's backups are in "backups" itself (as before there was a second game); other games get a subfolder.
    public static string BackupRootOf(Game g) { return g.BackupFolder == "" ? BackupRoot : Path.Combine(BackupRoot, g.BackupFolder); }
    const int KeepBackups = 30;
    public static string BackupDir(Game g, string tag) {
        var d = Path.Combine(BackupRootOf(g), DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + " " + tag);
        Directory.CreateDirectory(d); return d;
    }
    public static void PruneBackups(Game g) {  // the newest 30 are kept for each game
        try {
            var dirs = Backups.Folders(g).OrderBy(d => Path.GetFileName(d), StringComparer.Ordinal).ToList();
            foreach (var d in dirs.Take(Math.Max(0, dirs.Count - KeepBackups))) Directory.Delete(d, true);
        } catch { }
    }
    public static string FindPcSaveDir(Game g) {
        var baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"AppData\LocalLow\Team Cherry", g.PcFolder);
        if (!Directory.Exists(baseDir)) return null;
        if (!g.SteamIdFolder) return baseDir;
        return Directory.GetDirectories(baseDir).Where(d => Regex.IsMatch(Path.GetFileName(d), "^[0-9]+$"))
            .OrderByDescending(d => Directory.GetFiles(d, "user*.dat").Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(DateTime.MinValue).Max()).FirstOrDefault();
    }
    public static bool GameRunning(Game g) { return g.Processes.Any(p => Process.GetProcessesByName(p).Length > 0); }
    public static bool SteamRunning() { return Process.GetProcessesByName("steam").Length > 0; }
    static void CopyTree(string from, string to) {
        foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories)) {
            var t = Path.Combine(to, f.Substring(from.Length).TrimStart('\\')); Directory.CreateDirectory(Path.GetDirectoryName(t)); File.Copy(f, t, true);
        }
    }
    static void Save(Dictionary<string, byte[]> files, string dir) {
        foreach (var f in files) { var p = Path.Combine(dir, f.Key.Replace('/', '\\')); Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllBytes(p, f.Value); }
    }
    static void WriteAtomic(string path, byte[] data) {  // never leaves a half-written save behind
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        var tmp = path + ".cherrysync-tmp"; File.WriteAllBytes(tmp, data);
        if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
    }

    public static List<SlotInfo> PcSlots(Game g) { return PcSlots(g, FindPcSaveDir(g)); }
    public static List<SlotInfo> PcSlots(Game g, string dir) {
        var r = new List<SlotInfo>(); if (dir == null) return r;
        for (int s = 1; s <= 4; s++) {
            var f = Path.Combine(dir, "user" + s + ".dat"); if (!File.Exists(f)) continue;
            try { r.Add(new SlotInfo { Game = g, Slot = s, Info = Convert2.Read(Crypt.Decrypt(File.ReadAllBytes(f)), g), Saved = File.GetLastWriteTime(f) }); } catch { }
        }
        return r;
    }
    public static string Hello(Game g) {
        var sb = new StringBuilder();
        sb.Append("name=" + Environment.MachineName + "\n");
        foreach (var s in PcSlots(g))
            sb.AppendFormat(Convert2.Inv, "slot={0}|{1:0}|{2:0.00000}|{3}|{4:yyyy-MM-dd HH:mm}|{5}|{6:x16}|{7}|{8}|{9}\n", s.Slot, s.Info.Pct, s.Info.Hours, s.Info.Version, s.Saved, Clean(s.Info.Area), s.Info.Hash, s.Info.Masks, s.Info.Rosaries, s.Info.Shards);
        if (GameRunning(g)) sb.Append("warn=" + g.Name + " is running on the PC. Close it before syncing.\n");
        else if (g.Achievements && !SteamRunning()) sb.Append("warn=Steam is not running on the PC, so achievements will not sync.\n");
        return sb.ToString();
    }
    public static string Clean(string t) { return (t ?? "").Replace("|", "/").Replace("\t", " ").Replace("\n", " ").Replace(";", ","); }
    static string VersionNote(string what, string incoming, string existing) {
        return Convert2.CompareVersion(incoming, existing) > 0
            ? string.Format("Note: the {0} save is from a newer game version (v{1}) than before (v{2}). Update the game if it won't load.\n", what, incoming, existing) : "";
    }

    // Copying one slot into another (Switch-format files): keeps only slot src and its restore points, renamed to
    // slot dst, plus shared.dat for the achievements. Nothing else is touched by the sync that follows, so the other
    // slots on the receiving side stay as they are. src = dst = 0 means every slot as it is (the older Switch app).
    public static Dictionary<string, byte[]> Remap(Dictionary<string, byte[]> files, int src, int dst) {
        if (src == 0 && dst == 0) return files;
        if (src < 1 || src > 4 || dst < 1 || dst > 4) throw new Exception("Bad slot number.");
        byte[] user; if (!files.TryGetValue("user" + src + ".dat", out user)) throw new Exception("There is no save in slot " + src + ".");
        var d = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        d["user" + dst + ".dat"] = src == dst ? user : Convert2.SetProfileId(user, dst);
        string from = "Restore_Points" + src + "/", to = "Restore_Points" + dst + "/";
        foreach (var kv in files) {
            if (kv.Key.StartsWith(from, StringComparison.Ordinal) && RestoreFile.IsMatch(kv.Key)) d[to + kv.Key.Substring(from.Length)] = kv.Value;
            else if (kv.Key == "shared.dat") d[kv.Key] = kv.Value;
        }
        return d;
    }
    // Switch -> PC. Returns a message for the Switch screen.
    public static string Push(Game g, Dictionary<string, byte[]> sw, string pcDir, bool steam, Action<string> log,
                              string tag = "PC save before Switch import", bool keepIncoming = true) {
        if (pcDir == null) throw new Exception("No " + g.Name + " save folder on this PC. Start the game on Steam once.");
        if (GameRunning(g)) throw new Exception(g.Name + " is running on the PC. Close it and try again.");
        var slots = sw.Keys.Select(k => UserFile.Match(k)).Where(m => m.Success).Select(m => m.Groups[1].Value).ToList();
        if (slots.Count == 0) throw new Exception("The Switch save has no user1-4.dat.");
        var outFiles = new Dictionary<string, byte[]>();  // convert everything first; nothing is written if any file fails
        foreach (var kv in sw) {
            if (UserFile.IsMatch(kv.Key)) outFiles[kv.Key] = Convert2.SwitchSaveToPc(kv.Value);
            else if (RestoreFile.IsMatch(kv.Key)) outFiles[kv.Key] = Convert2.SwitchRestoreToPc(kv.Value);
        }
        foreach (var kv in outFiles)
            if (!(UserFile.IsMatch(kv.Key) ? Convert2.PcSaveToSwitch(kv.Value) : Convert2.PcRestoreToSwitch(kv.Value)).SequenceEqual(sw[kv.Key]))
                throw new Exception("Conversion check failed for " + kv.Key + "; nothing was changed.");
        var msg = new StringBuilder();
        foreach (var s in slots) {
            var old = Path.Combine(pcDir, "user" + s + ".dat");
            if (File.Exists(old)) try { msg.Append(VersionNote("Switch", Convert2.Read(sw["user" + s + ".dat"], g).Version, Convert2.Read(Crypt.Decrypt(File.ReadAllBytes(old)), g).Version)); } catch { }
        }
        var bak = BackupDir(g, tag); CopyTree(pcDir, Path.Combine(bak, "pc")); if (keepIncoming) Save(sw, Path.Combine(bak, "from switch"));
        log("PC save backed up to " + bak); PruneBackups(g);
        foreach (var s in slots) {  // restore points of synced slots are replaced as a set
            var rp = Path.Combine(pcDir, "Restore_Points" + s);
            if (Directory.Exists(rp)) foreach (var f in Directory.GetFiles(rp, "*.dat"))
                if (!outFiles.ContainsKey("Restore_Points" + s + "/" + Path.GetFileName(f))) File.Delete(f);
        }
        foreach (var kv in outFiles) WriteAtomic(Path.Combine(pcDir, kv.Key.Replace('/', '\\')), kv.Value);
        foreach (var kv in outFiles) if (!File.ReadAllBytes(Path.Combine(pcDir, kv.Key.Replace('/', '\\'))).SequenceEqual(kv.Value)) throw new Exception("Write check failed for " + kv.Key + ". The backup is in " + bak);
        foreach (var s in slots) msg.Insert(0, string.Format("PC slot {0} is now {1}.\n", s, Convert2.Summary(sw["user" + s + ".dat"], g)));
        if (steam && g.Achievements && sw.ContainsKey("shared.dat")) {
            var want = Achievements.FromSwitchShared(sw["shared.dat"]);
            HashSet<string> have; List<string> fresh; string err;
            if (SteamAch.Call(g, new[] { "unlock" }.Concat(want), out have, out fresh, out err))
                msg.AppendFormat("Steam achievements: {0} new{1}, {2} total.\n", fresh.Count, fresh.Count > 0 ? " (" + string.Join(", ", fresh) + ")" : "", have.Count);
            else msg.Append("Steam achievements skipped: " + err + ".\n");
        }
        msg.Append("If Steam asks about a cloud conflict, choose the LOCAL save.");
        return msg.ToString();
    }

    // The PC save in Switch format; every file is checked to re-encrypt to the PC original.
    public static Dictionary<string, byte[]> PcAsSwitch(string pcDir) {
        var src = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        for (int s = 1; s <= 4; s++) {
            var f = Path.Combine(pcDir, "user" + s + ".dat"); if (!File.Exists(f)) continue;
            src["user" + s + ".dat"] = Convert2.PcSaveToSwitch(File.ReadAllBytes(f));
            var rp = Path.Combine(pcDir, "Restore_Points" + s);
            if (Directory.Exists(rp)) foreach (var r in Directory.GetFiles(rp, "*.dat"))
                src["Restore_Points" + s + "/" + Path.GetFileName(r)] = Convert2.PcRestoreToSwitch(File.ReadAllBytes(r));
        }
        foreach (var kv in src)
            if (!(UserFile.IsMatch(kv.Key) ? Convert2.SwitchSaveToPc(kv.Value) : Convert2.SwitchRestoreToPc(kv.Value))
                    .SequenceEqual(File.ReadAllBytes(Path.Combine(pcDir, kv.Key.Replace('/', '\\')))))
                throw new Exception("Conversion check failed for " + kv.Key);
        return src;
    }
    // PC -> Switch. sw = the Switch's current save. Returns the archive the Switch should apply.
    public static Dictionary<string, byte[]> Pull(Game g, Dictionary<string, byte[]> sw, string pcDir, bool steam, Action<string> log, int src = 0, int dst = 0) {
        if (pcDir == null) throw new Exception("No " + g.Name + " save on this PC.");
        if (steam && GameRunning(g)) throw new Exception(g.Name + " is running on the PC. Close it first so the save is complete.");
        return PullFrom(g, sw, Remap(PcAsSwitch(pcDir), src, dst), pcDir, steam, log, "");
    }
    // Builds what the Switch applies from src (Switch-format user*.dat + restore points): the slots in src
    // replace the Switch's, their restore points are replaced as a set, and achievements are only ever added.
    public static Dictionary<string, byte[]> PullFrom(Game g, Dictionary<string, byte[]> sw, Dictionary<string, byte[]> src, string pcDir, bool steam, Action<string> log, string note) {
        var outFiles = new Dictionary<string, byte[]>(StringComparer.Ordinal); var del = new List<string>(); var msg = new StringBuilder(note);
        var slots = src.Keys.Select(k => UserFile.Match(k)).Where(m => m.Success).Select(m => m.Groups[1].Value).OrderBy(x => x).ToList();
        if (slots.Count == 0) throw new Exception("No save slots to send.");
        foreach (var kv in src) {
            var m = RestoreFile.Match(kv.Key);
            if (UserFile.IsMatch(kv.Key) || (m.Success && slots.Contains(m.Groups[1].Value))) outFiles[kv.Key] = kv.Value;
        }
        foreach (var s in slots) {
            foreach (var k in sw.Keys.Where(k => k.StartsWith("Restore_Points" + s + "/") && !outFiles.ContainsKey(k))) del.Add(k);
            msg.AppendFormat("Switch slot {0} is now {1}.\n", s, Convert2.Summary(outFiles["user" + s + ".dat"], g));
            byte[] old; if (sw.TryGetValue("user" + s + ".dat", out old)) try { msg.Append(VersionNote("PC", Convert2.Read(outFiles["user" + s + ".dat"], g).Version, Convert2.Read(old, g).Version)); } catch { }
        }
        if (g.Achievements && sw.ContainsKey("shared.dat")) {  // achievements: Steam + PC local record -> Switch list
            var known = SafeSchema(g); var want = new HashSet<string>();
            var pcShared = pcDir == null ? null : Path.Combine(pcDir, "shared.dat");
            if (pcShared != null && File.Exists(pcShared) && known.Count > 0) try { want.UnionWith(Achievements.FromPcShared(File.ReadAllBytes(pcShared), known)); } catch { }
            if (steam) {
                HashSet<string> have; List<string> fresh; string err;
                if (SteamAch.Call(g, new[] { "list" }, out have, out fresh, out err)) want.UnionWith(have);
                else msg.Append("(Steam not checked: " + err + ")\n");
            }
            List<string> added; var ns = Achievements.AddToSwitchShared(sw["shared.dat"], want, out added);
            if (added.Count > 0) outFiles["shared.dat"] = ns;
            msg.AppendFormat("Switch achievements: {0} added{1}.\n", added.Count, added.Count > 0 ? " (" + string.Join(", ", added) + ")" : "");
        }
        var bak = BackupDir(g, "Switch save before PC import"); Save(sw, Path.Combine(bak, "switch (before)")); Save(outFiles, Path.Combine(bak, "sent to switch"));
        log("Switch save backed up to " + bak); PruneBackups(g);
        var result = outFiles.ToList();
        if (del.Count > 0) result.Add(new KeyValuePair<string, byte[]>("__delete__", Encoding.UTF8.GetBytes(string.Join("\n", del))));
        result.Add(new KeyValuePair<string, byte[]>("__message__", Encoding.UTF8.GetBytes(msg.ToString().TrimEnd())));
        return result.ToDictionary(k => k.Key, k => k.Value);
    }
    static HashSet<string> SafeSchema(Game g) { try { return new HashSet<string>(SteamAch.SchemaNames(g.AppId)); } catch { return new HashSet<string>(); } }
}

// Saved copies in the backups folder. A "snapshot" is one save inside a backup folder:
//   <folder>/pc              the PC save (PC format) as it was before something replaced it
//   <folder>/from switch     the Switch save the PC received
//   <folder>/switch (before) the Switch save as it was before the PC replaced it
class Snap { public Game Game; public string Id, When, Kind, Label; public List<Tuple<int, Convert2.Info>> Slots = new List<Tuple<int, Convert2.Info>>();
    public string Summary { get { var t = Slots[0]; return string.Format(Convert2.Inv, "Slot {0}:  {1:0}%  \u00B7  {2}", t.Item1, t.Item2.Pct, Convert2.Hm(t.Item2.Hours)) + (Slots.Count > 1 ? "  (+ more slots)" : ""); } }
    public string Area { get { return Slots[0].Item2.Area; } } }
static class Backups {
    static readonly string[][] Subs = { new[] { "pc", "pc", "" }, new[] { "from switch", "switch", "The Switch save that was sent to this PC" },
                                        new[] { "switch (before)", "switch", "Taken just before the PC's save replaced it" } };
    public static List<Snap> ListAll() { return Game.All.SelectMany(g => List(g)).OrderByDescending(s => s.Id, StringComparer.Ordinal).ToList(); }  // newest first
    public static List<Snap> List(Game g) {
        var r = new List<Snap>();
        foreach (var dir in Folders(g).OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal)) {
            string name = Path.GetFileName(dir); DateTime t;
            if (name.Length < 20 || !DateTime.TryParseExact(name.Substring(0, 19), "yyyy-MM-dd_HH-mm-ss", Convert2.Inv, System.Globalization.DateTimeStyles.None, out t)) continue;
            string tag = name.Substring(20);
            foreach (var sub in Subs) {
                var path = Path.Combine(dir, sub[0]); if (!Directory.Exists(path)) continue;
                var snap = new Snap { Game = g, Id = name + "/" + sub[0], When = t.ToString("yyyy-MM-dd HH:mm"), Kind = sub[1],
                    Label = sub[0] != "pc" ? sub[2] : tag.EndsWith("restoring a backup") ? "Taken just before a backup was restored" : "Taken just before the Switch's save replaced it" };
                for (int s = 1; s <= 4; s++) {
                    var f = Path.Combine(path, "user" + s + ".dat"); if (!File.Exists(f)) continue;
                    try { var b = File.ReadAllBytes(f); snap.Slots.Add(Tuple.Create(s, Convert2.Read(sub[1] == "pc" ? Crypt.Decrypt(b) : b, g))); } catch { }
                }
                if (snap.Slots.Count > 0) r.Add(snap);
            }
        }
        return r;
    }
    // A snapshot in Switch format (user*.dat, restore points, and shared.dat for Switch saves).
    public static Dictionary<string, byte[]> Load(Game g, string id) {
        var parts = (id ?? "").Split('/');
        if (parts.Length != 2 || parts[0].Length < 20 || parts[0].IndexOfAny(new[] { '\\', ':', '*', '?', '"', '<', '>', '|' }) >= 0 || parts[0].Contains("..")
            || !Subs.Any(x => x[0] == parts[1])) throw new Exception("Unknown backup.");
        var path = Path.Combine(Sync.BackupRootOf(g), parts[0], parts[1]);
        if (!Directory.Exists(path)) throw new Exception("That backup no longer exists.");
        var files = Archive.ReadDir(path); var d = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var kv in files) {
            bool user = Sync.UserFile.IsMatch(kv.Key), rp = Sync.RestoreFile.IsMatch(kv.Key);
            if (parts[1] == "pc") { if (user) d[kv.Key] = Convert2.PcSaveToSwitch(kv.Value); else if (rp) d[kv.Key] = Convert2.PcRestoreToSwitch(kv.Value); }
            else if (user || rp || kv.Key == "shared.dat") d[kv.Key] = kv.Value;
        }
        if (!d.Keys.Any(k => Sync.UserFile.IsMatch(k))) throw new Exception("That backup has no save slots.");
        return d;
    }
    public static string RestoreToPc(Game g, string id, Action<string> log, string pcDir = null, int srcSlot = 0, int dstSlot = 0) {
        var src = Sync.Remap(Load(g, id), srcSlot, dstSlot);
        var m = Sync.Push(g, src, pcDir ?? Sync.FindPcSaveDir(g), false, log, "PC save before restoring a backup", false);
        log("Restored backup " + id + " to the PC. " + m);
        return "Backup restored on the PC.\n" + m;
    }
    public static string WhenOf(string id) {
        DateTime t; return id != null && id.Length >= 19 && DateTime.TryParseExact(id.Substring(0, 19), "yyyy-MM-dd_HH-mm-ss", Convert2.Inv, System.Globalization.DateTimeStyles.None, out t) ? t.ToString("yyyy-MM-dd HH:mm") : id;
    }
    // One game's backup folders: only those named by CherrySync ("yyyy-MM-dd_HH-mm-ss <what>"), so another game's subfolder is never counted.
    public static string[] Folders(Game g) {
        var root = Sync.BackupRootOf(g); if (!Directory.Exists(root)) return new string[0];
        return Directory.GetDirectories(root).Where(d => WhenOf(Path.GetFileName(d)) != Path.GetFileName(d)).ToArray();
    }
    public static string[] Folders() { return Game.All.SelectMany(g => Folders(g)).ToArray(); }
    public static int ClearToRecycleBin() {
        int n = 0;
        foreach (var d in Folders()) {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(d, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            n++;
        }
        return n;
    }
}

class Server {
    public const int Port = 47810; const uint Magic = 0x59534B53;
    readonly Action<string, bool> notify; readonly Action<string> log; readonly Action<string> state;
    public Server(Action<string, bool> notify, Action<string> log, Action<string> state) { this.notify = notify; this.log = log; this.state = state; }
    // Only answer devices on the local network (home LAN ranges).
    static bool IsLocal(IPAddress a) {
        if (IPAddress.IsLoopback(a)) return true;
        var b = a.GetAddressBytes(); if (b.Length != 4) return false;
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] < 32) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }
    public void Start() {
        var tcp = new TcpListener(IPAddress.Any, Port); tcp.Start();
        new Thread(() => {
            while (true) {
                try { using (var c = tcp.AcceptTcpClient()) { if (IsLocal(((IPEndPoint)c.Client.RemoteEndPoint).Address)) Handle(c); } }
                catch (Exception e) { log("connection error: " + e.Message); state(null); }
            }
        }) { IsBackground = true }.Start();
        var udp = new UdpClient(Port);
        new Thread(() => {
            while (true) {
                try {
                    var from = new IPEndPoint(IPAddress.Any, 0); var d = udp.Receive(ref from);
                    if (IsLocal(from.Address) && Encoding.ASCII.GetString(d) == "SKSY?") { var r = Encoding.UTF8.GetBytes("SKSY!" + Environment.MachineName); udp.Send(r, r.Length, from); }
                } catch { }
            }
        }) { IsBackground = true }.Start();
    }
    // The HELLO line "mac=001A2B3C4D5E": the hardware address of the network card that holds this PC address.
    // The Switch remembers it, and when the PC stops answering it sends that card a wake-up signal (Wake-on-LAN).
    public static string MacLine(IPAddress local) {
        try {
            foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()) {
                if (!ni.GetIPProperties().UnicastAddresses.Any(u => u.Address.Equals(local))) continue;
                var mac = ni.GetPhysicalAddress().GetAddressBytes();
                if (mac.Length == 6 && mac.Any(b => b != 0)) return "mac=" + string.Concat(mac.Select(b => b.ToString("X2"))) + "\n";
            }
        } catch { }
        return "";
    }
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
    static byte[] ReadN(Stream s, int n) { var b = new byte[n]; int o = 0; while (o < n) { int r = s.Read(b, o, n - o); if (r <= 0) throw new EndOfStreamException(); o += r; } return b; }
    static void Reply(Stream s, uint status, byte[] p) {
        var h = new byte[12]; BitConverter.GetBytes(Magic).CopyTo(h, 0); BitConverter.GetBytes(status).CopyTo(h, 4); BitConverter.GetBytes((uint)p.Length).CopyTo(h, 8);
        s.Write(h, 0, 12); s.Write(p, 0, p.Length); s.Flush();
    }
    void Handle(TcpClient c) {
        c.ReceiveTimeout = c.SendTimeout = 120000; var s = c.GetStream();
        // A PC the Switch woke up goes back to sleep after a couple of minutes with nobody at it. Each request from
        // the Switch restarts that clock (ES_SYSTEM_REQUIRED), so it stays awake while a sync is being set up.
        try { SetThreadExecutionState(1); } catch { }
        var h = ReadN(s, 12); if (BitConverter.ToUInt32(h, 0) != Magic) return;
        uint cmd = BitConverter.ToUInt32(h, 4); long len = BitConverter.ToUInt32(h, 8);
        if (len > 64 * 1024 * 1024) return;
        var payload = ReadN(s, (int)len); string who = ((IPEndPoint)c.Client.RemoteEndPoint).Address.ToString();
        try {
            // Commands 11-16 are 1-6 with a header in front of the payload: a game ID byte, and for the four that move a
            // save (12, 13, 15, 16) two more bytes: the slot to copy from and the slot to copy it into.
            var g = Game.Silksong; int src = 0, dst = 0;
            if (cmd >= 11 && cmd <= 16) {
                int head = cmd == 11 || cmd == 14 ? 1 : 3;
                if (payload.Length < head || (g = Game.ById(payload[0])) == null) { Reply(s, 1, Encoding.UTF8.GetBytes("This CherrySync on the PC does not know that game. Update it.")); return; }
                if (head == 3) { src = payload[1]; dst = payload[2]; if (src < 1 || src > 4 || dst < 1 || dst > 4) { Reply(s, 1, Encoding.UTF8.GetBytes("Bad slot number.")); return; } }
                payload = payload.Skip(head).ToArray(); cmd -= 10;
            } else if (cmd == 2 || cmd == 3 || cmd == 5 || cmd == 6) {  // the first Switch app: these replaced every slot at once
                Reply(s, 1, Encoding.UTF8.GetBytes("CherrySync on the Switch is an older version that replaces whole saves. Update it to match the PC.")); return;
            }
            if (cmd == 1) { state("Switch " + who + " connected"); Reply(s, 0, Encoding.UTF8.GetBytes(Sync.Hello(g) + MacLine(((IPEndPoint)c.Client.LocalEndPoint).Address))); return; }
            if (cmd == 4) {  // list PC backups: id \t when \t kind \t label \t slot|pct|hours|version|area|hash|masks|rosaries|shards;...
                var sb = new StringBuilder();
                foreach (var b in Backups.List(g))
                    sb.Append(b.Id + "\t" + b.When + "\t" + b.Kind + "\t" + b.Label + "\t" + string.Join(";", b.Slots.Select(t =>
                        string.Format(Convert2.Inv, "{0}|{1:0}|{2:0.00000}|{3}|{4}|{5:x16}|{6}|{7}|{8}", t.Item1, t.Item2.Pct, t.Item2.Hours, t.Item2.Version, Sync.Clean(t.Item2.Area), t.Item2.Hash, t.Item2.Masks, t.Item2.Rosaries, t.Item2.Shards))) + "\n");
                Reply(s, 0, Encoding.UTF8.GetBytes(sb.ToString())); return;
            }
            if (cmd == 6) {  // restore a PC backup onto the PC
                string id = Encoding.UTF8.GetString(payload);
                state("Restoring a backup on the PC..."); var m = Backups.RestoreToPc(g, id, log, null, src, dst);
                notify(m, false); Reply(s, 0, Encoding.UTF8.GetBytes(m)); state("Last: backup restored on the PC at " + DateTime.Now.ToString("HH:mm")); return;
            }
            string snapId = null;
            if (cmd == 5) {  // payload: u16 idLen, id, then the Switch's current save
                int il = BitConverter.ToUInt16(payload, 0); snapId = Encoding.UTF8.GetString(payload, 2, il);
                payload = payload.Skip(2 + il).ToArray();
            }
            var sw = Archive.Read(payload);
            if (cmd == 2) {
                state("Receiving the Switch save..."); log("Switch " + who + " sent its " + g.Name + " save (" + sw.Count + " files)");
                var m = Sync.Push(g, Sync.Remap(sw, src, dst), Sync.FindPcSaveDir(g), true, log);
                log("Switch \u2192 PC done. " + m); notify("Switch save applied on the PC.\n" + m, false); Reply(s, 0, Encoding.UTF8.GetBytes(m));
                state("Last sync: Switch \u2192 PC at " + DateTime.Now.ToString("HH:mm"));
            } else if (cmd == 3 || cmd == 5) {
                state("Sending the PC save..."); log("Switch " + who + (cmd == 3 ? " asked for the PC's " + g.Name + " save" : " asked for " + g.Name + " backup " + snapId));
                var o = cmd == 3 ? Sync.Pull(g, sw, Sync.FindPcSaveDir(g), true, log, src, dst)
                                 : Sync.PullFrom(g, sw, Sync.Remap(Backups.Load(g, snapId), src, dst), Sync.FindPcSaveDir(g), true, log, "Restored the PC backup from " + Backups.WhenOf(snapId) + ".\n");
                var m = Encoding.UTF8.GetString(o["__message__"]);
                log("PC \u2192 Switch done. " + m); notify("PC save sent to the Switch.\n" + m, false); Reply(s, 0, Archive.Write(o));
                state("Last sync: PC \u2192 Switch at " + DateTime.Now.ToString("HH:mm"));
            } else Reply(s, 1, Encoding.UTF8.GetBytes("unknown command"));
        } catch (Exception e) {
            log("FAILED: " + e.Message); notify("Sync failed: " + e.Message, true); state("Last sync failed: " + e.Message);
            try { Reply(s, 1, Encoding.UTF8.GetBytes(e.Message)); } catch { }
        }
    }
}

// ================================================================ window
static class Theme {
    // Team Cherry's cherry red and cream: a red page (Page; text on it is Cream), cream cards (Card) with dark ink on them.
    // The Switch app has the same colours in gfx.h, and art/make_art.cs draws the pictures to match.
    public static readonly Color Cherry = Color.FromArgb(222, 6, 40), Page = Color.FromArgb(212, 4, 38), Cream = Color.FromArgb(255, 246, 226),
        Card = Color.FromArgb(255, 250, 238), Ink = Color.FromArgb(62, 14, 22), InkDim = Color.FromArgb(130, 98, 100), ButtonInk = Color.FromArgb(170, 0, 28),
        Good = Color.FromArgb(14, 128, 66), Warn = Color.FromArgb(200, 0, 32), Chip = Color.FromArgb(128, 100, 94);
    // Noto Sans SemiBold (SIL Open Font License) is embedded so the headings look the same on every PC.
    static readonly PrivateFontCollection embedded = LoadEmbedded();
    static PrivateFontCollection LoadEmbedded() {
        var c = new PrivateFontCollection();
        foreach (var n in new[] { "NotoSans-SemiBold.ttf" }) {
            var st = typeof(Theme).Assembly.GetManifestResourceStream(n); if (st == null) continue;
            var b = new byte[st.Length]; st.Read(b, 0, b.Length);
            var mem = Marshal.AllocCoTaskMem(b.Length); Marshal.Copy(b, 0, mem, b.Length); c.AddMemoryFont(mem, b.Length);   // kept for the app's lifetime
        }
        return c;
    }
    public static Font F(string fam, float pt, FontStyle st = FontStyle.Regular, string fb = "Segoe UI") {
        var f = embedded.Families.FirstOrDefault(x => x.Name == fam);
        return f != null ? new Font(f, pt, st) : new Font(FontFamily.Families.Any(x => x.Name == fam) ? fam : fb, pt, st);
    }
    public static readonly Font Head = F("Noto Sans SemiBold", 11.5f), Big = F("Noto Sans SemiBold", 21),
        Body = F("Segoe UI", 10.5f), Small = F("Segoe UI", 9), Bold = F("Segoe UI Semibold", 10.5f, FontStyle.Regular, "Segoe UI");
    public static GraphicsPath Round(RectangleF r, float rad) {
        var p = new GraphicsPath(); float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); p.CloseFigure(); return p;
    }
    static readonly Dictionary<string, Image> icons = new Dictionary<string, Image>();
    static Image Icon(string name) { Image i; if (!icons.TryGetValue(name, out i)) icons[name] = i = Res(name); return i; }
    // "[mask] 6   [currency] 40   [third stat] 17" with the game's own icons; returns the x where it ends.
    public static float DrawStats(Graphics g, Game game, Convert2.Info inf, float x, float y) {
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        foreach (var st in new[] { Tuple.Create(Icon("ico_mask.png"), inf.Masks), Tuple.Create(Icon(game.MoneyIcon), inf.Rosaries), Tuple.Create(Icon(game.Stat3Icon), inf.Shards) }) {
            if (st.Item1 != null) g.DrawImage(st.Item1, x, y + 1, 17, 17);
            string v = st.Item2.ToString("N0", Convert2.Inv); g.DrawString(v, Small, new SolidBrush(Ink), x + 20, y);
            x += 20 + g.MeasureString(v, Small).Width + 16;
        }
        return x - 16;
    }
    public static Image Res(string name) { var s = typeof(Theme).Assembly.GetManifestResourceStream(name); return s == null ? null : Image.FromStream(s); }
}

// A flat themed button that never draws the thicker "focused/default" border.
class FlatBtn : Button {
    public FlatBtn(string text, int w, int h) {
        Text = text; Width = w; Height = h; FlatStyle = FlatStyle.Flat; BackColor = Theme.Cream; ForeColor = Theme.ButtonInk; Font = Theme.Bold; Cursor = Cursors.Hand;
        FlatAppearance.BorderColor = Theme.Cream; FlatAppearance.BorderSize = 1; FlatAppearance.MouseOverBackColor = Color.White;
        FlatAppearance.MouseDownBackColor = Color.FromArgb(255, 226, 220);
    }
    protected override bool ShowFocusCues { get { return false; } }
    public override void NotifyDefault(bool value) { base.NotifyDefault(false); }
}

class MainForm : Form {
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
    readonly Image bg = Theme.Res("bg.png"), wordmark = Theme.Res("wordmark.png");
    public string Status = "Waiting for the Switch";
    public readonly List<string> Activity = new List<string>();
    public Action Quit = () => { };       // set by Program: leaves the tray and ends the app
    List<SlotInfo> slots = new List<SlotInfo>();
    Game shown, picked;                    // the game whose four slots are listed; picked = chosen with the button
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 3000 };
    readonly Button otherGame; readonly CheckBox startup;
    public bool AllowClose;
    const int SaveTop = 268, RowH = 56, SaveH = 54 + 4 * RowH + 8, ActTop = SaveTop + SaveH + 16, ActH = 172, RowTop = ActTop + ActH + 18;

    public MainForm() {
        Text = "CherrySync " + Program.Version; ClientSize = new Size(620, RowTop + 36 + 22); FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen; DoubleBuffered = true; BackColor = Theme.Page; Font = Theme.Body;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        // bottom row: three equal buttons from the left edge of the cards, the "Start with Windows" box ending at their right edge
        int x = 28; const int rowH = 36, btnW = 124;
        foreach (var b in new[] { Tuple.Create("Backups", (Action)ShowBackups), Tuple.Create("Hide to tray", (Action)Hide), Tuple.Create("Quit", (Action)(() => Quit())) }) {
            var btn = new FlatBtn(b.Item1, btnW, rowH) { Left = x, Top = RowTop, TabStop = false };
            var act = b.Item2; btn.Click += (o, e) => act(); Controls.Add(btn); x += btnW + 10;
        }
        startup = new CheckBox { Text = "Start with Windows", AutoSize = true, ForeColor = Theme.Cream, BackColor = Color.Transparent, Font = Theme.Body, Checked = Startup.Enabled, TabStop = false };
        var ps = startup.PreferredSize; startup.Left = 592 - ps.Width; startup.Top = RowTop + (rowH - ps.Height) / 2;
        startup.CheckedChanged += (o, e) => {
            try { Startup.Enabled = startup.Checked; }
            catch (Exception ex) { MessageBox.Show("Could not change the Startup folder: " + ex.Message, "CherrySync"); }
        };
        Controls.Add(startup);
        // in the PC SAVE card's title row: switches the list to the other game (only shown when both have a save here)
        otherGame = new FlatBtn("", 150, 28) { Left = 592 - 20 - 150, Top = SaveTop + 9, TabStop = false, Visible = false, Font = Theme.Small };
        otherGame.Click += (o, e) => { picked = Game.All.FirstOrDefault(g => g != shown && slots.Any(s => s.Game == g)) ?? shown; RefreshSlots(); };
        Controls.Add(otherGame);
        timer.Tick += (o, e) => RefreshSlots(); timer.Start(); RefreshSlots();
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); int on = 1; try { DwmSetWindowAttribute(Handle, 20, ref on, 4); } catch { } }
    protected override void OnFormClosing(FormClosingEventArgs e) { if (!AllowClose && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } base.OnFormClosing(e); }
    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) RefreshSlots(); }
    Game gameRunning; bool steamRunning = true;
    void RefreshSlots() {
        if (!Visible) return;
        try { slots = Game.All.SelectMany(g => Sync.PcSlots(g)).ToList(); } catch { }
        // the game listed: the one picked with the button, else Hollow Knight if it has a save here, else whichever does
        var withSaves = slots.OrderByDescending(s => s.Saved).Select(s => s.Game).Distinct().ToList();
        shown = picked != null && withSaves.Contains(picked) ? picked : withSaves.Contains(Game.HollowKnight) ? Game.HollowKnight : withSaves.FirstOrDefault() ?? Game.HollowKnight;
        var other = withSaves.FirstOrDefault(g => g != shown);
        otherGame.Visible = other != null; if (other != null) otherGame.Text = "Show " + other.Name;
        gameRunning = Game.All.FirstOrDefault(Sync.GameRunning); steamRunning = Sync.SteamRunning(); Invalidate();
    }
    public void SetStatus(string s) { if (s != null) Status = s; RefreshSlots(); }
    public void AddActivity(string line) { Activity.Insert(0, DateTime.Now.ToString("HH:mm  ") + line); if (Activity.Count > 40) Activity.RemoveAt(40); Invalidate(); }
    void ShowBackups() { using (var f = new BackupsForm(Icon)) f.ShowDialog(this); RefreshSlots(); }

    void Card(Graphics g, RectangleF r, string title) {
        using (var p = Theme.Round(r, 14)) { g.FillPath(new SolidBrush(Theme.Card), p); }
        g.DrawString(title, Theme.Head, new SolidBrush(Theme.Ink), r.X + 20, r.Y + 14);
        g.FillRectangle(new SolidBrush(Color.FromArgb(150, Theme.Cherry)), r.X + 20, r.Y + 44, r.Width - 40, 1);
    }
    protected override void OnPaint(PaintEventArgs e) {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        if (bg != null) g.DrawImage(bg, 0, 0, ClientSize.Width, ClientSize.Height); else g.Clear(Theme.Page);
        // header, on the red page: the wordmark with the line about the games under its lettering
        if (wordmark != null) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(wordmark, 22, 14, 364, 70); }
        var bone = new SolidBrush(Theme.Ink); var dim = new SolidBrush(Theme.InkDim);
        g.DrawString("Hollow Knight & Silksong  \u00B7  Switch \u2194 PC save sync", Theme.Body, new SolidBrush(Color.FromArgb(225, Theme.Cream)), 94, 86);
        g.FillRectangle(new SolidBrush(Color.FromArgb(120, Theme.Cream)), 28, 116, 564, 1); g.FillEllipse(new SolidBrush(Theme.Cream), 306, 112.5f, 8, 8);

        // status
        Card(g, new RectangleF(28, 136, 564, 116), "STATUS");
        bool busy = Status.EndsWith("..."), failed = Status.StartsWith("Last sync failed");
        g.FillEllipse(new SolidBrush(failed ? Theme.Cherry : busy ? Color.FromArgb(226, 150, 20) : Theme.Good), 48, 193, 10, 10);
        g.DrawString(Status, Theme.Bold, bone, new RectangleF(66, 186, 510, 22));
        g.DrawString("This PC: " + Program.LanIps() + "   ·   port " + Server.Port, Theme.Small, dim, 66, 210);
        string warn = gameRunning != null ? gameRunning.Name + " is running — close it before syncing." : !steamRunning ? "Steam is not running — achievements won't sync." : "";
        if (warn != "") g.DrawString(warn, Theme.Small, new SolidBrush(Theme.Warn), 66, 228);

        // PC save: all four slots of the game shown, empty ones included
        var mine = slots.Where(s => s.Game == shown).ToList();
        Card(g, new RectangleF(28, SaveTop, 564, SaveH), "PC SAVE" + (slots.Count > 0 ? "  ·  " + shown.Name.ToUpperInvariant() : ""));
        float y = SaveTop + 54;
        if (slots.Count == 0) g.DrawString("No Hollow Knight or Silksong save on this PC yet.", Theme.Body, dim, 48, y + 6);
        else for (int n = 1; n <= 4; n++, y += RowH) {
            var s = mine.FirstOrDefault(v => v.Slot == n);
            if (n > 1) g.FillRectangle(new SolidBrush(Color.FromArgb(22, Theme.Ink)), 48, y - 1, 524, 1);
            g.FillEllipse(new SolidBrush(Color.FromArgb(s != null ? 46 : 20, Theme.Ink)), 48, y + 14, 26, 26);
            var num = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(n.ToString(), Theme.Bold, s != null ? bone : dim, new RectangleF(48, y + 14, 26, 27), num);
            if (s == null) { g.DrawString("Empty", Theme.Body, new SolidBrush(Color.FromArgb(90, Theme.Ink)), 84, y + 17); continue; }
            g.DrawString(string.Format(Convert2.Inv, "{0:0}%", s.Info.Pct), Theme.Big, bone, 80, y + 5);
            g.DrawString(Convert2.Hm(s.Info.Hours) + " played" + (s.Info.Area != "" ? "   ·   " + s.Info.Area : ""), Theme.Bold, bone, 172, y + 7);
            float ex = Theme.DrawStats(g, s.Game, s.Info, 172, y + 30);
            string meta = "   ·   saved " + s.Saved.ToString("yyyy-MM-dd HH:mm") + "   ·   v" + s.Info.Version;
            if (ex + g.MeasureString(meta, Theme.Small).Width > 576) meta = "   ·   saved " + s.Saved.ToString("yyyy-MM-dd HH:mm");
            g.DrawString(meta, Theme.Small, dim, ex, y + 30);
        }

        // activity
        Card(g, new RectangleF(28, ActTop, 564, ActH), "ACTIVITY");
        y = ActTop + 54;
        if (Activity.Count == 0) g.DrawString("Open CherrySync on the Switch to sync.", Theme.Body, dim, 48, y);
        foreach (var a in Activity.Take(5)) {
            g.DrawString(a, Theme.Small, a.Contains("FAILED") ? new SolidBrush(Theme.Warn) : dim, new RectangleF(48, y, 524, 20), new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
            y += 22;
        }
    }
}

class BackupsForm : Form {
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr h, string app, string id);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
    // One row per saved slot: a backup with two slots shows as two rows, and each can be put into any slot.
    class Row { public Snap Snap; public int Slot; public Convert2.Info Info; }
    readonly ListBox list; readonly Button restore, clear; readonly Label empty; readonly ComboBox into;
    public BackupsForm(Icon icon) {
        Text = "CherrySync backups"; ClientSize = new Size(720, 560); FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent; BackColor = Theme.Page; ForeColor = Theme.Ink; Font = Theme.Body; Icon = icon; ShowInTaskbar = false;
        Controls.Add(new Label { Text = "Pick a saved copy and the PC slot it goes into. A slot that gets replaced is backed up first.\nTo put one on the Switch, press L (Backups) in CherrySync on the Switch.",
            Left = 20, Top = 12, Width = 680, Height = 44, ForeColor = Theme.Cream, BackColor = Color.Transparent });
        list = new ListBox { Left = 20, Top = 62, Width = 680, Height = 420, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 64, BackColor = Theme.Card,
            ForeColor = Theme.Ink, BorderStyle = BorderStyle.None, IntegralHeight = false };
        list.DrawItem += DrawSnap; list.SelectedIndexChanged += (o, e) => FillInto();
        list.DoubleClick += (o, e) => Restore();
        Controls.Add(list);
        empty = new Label { Text = "No backups yet. One is made automatically before every sync.", Left = 40, Top = 90, Width = 640, ForeColor = Theme.InkDim, BackColor = list.BackColor, Visible = false };
        Controls.Add(empty); empty.BringToFront();
        restore = Btn("Put on this PC", 20, 150, Restore); restore.Enabled = false;
        into = new ComboBox { Left = 180, Top = 505, Width = 210, DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Cream, ForeColor = Theme.Ink, Font = Theme.Body, Visible = false, TabStop = false };
        Controls.Add(into);
        Btn("Open folder", 400, 120, () => { Directory.CreateDirectory(Sync.BackupRoot); Process.Start("explorer.exe", Sync.BackupRoot); });
        clear = Btn("Delete all backups\u2026", 530, 170, Clear); clear.ForeColor = Theme.Warn;
        LoadList();
    }
    Button Btn(string text, int x, int w, Action a) {
        var b = new FlatBtn(text, w, 36) { Left = x, Top = 500, TabStop = false };
        b.Click += (o, e) => a(); Controls.Add(b); return b;
    }
    protected override void OnHandleCreated(EventArgs e) {
        base.OnHandleCreated(e); int on = 1;
        try { DwmSetWindowAttribute(Handle, 20, ref on, 4); SetWindowTheme(list.Handle, "Explorer", null); } catch { }
    }
    List<SlotInfo> now = new List<SlotInfo>(); bool severalGames;
    void LoadList() {
        try { now = Game.All.SelectMany(g => Sync.PcSlots(g)).ToList(); } catch { now = new List<SlotInfo>(); }
        list.Items.Clear();
        try { foreach (var b in Backups.ListAll()) foreach (var t in b.Slots) list.Items.Add(new Row { Snap = b, Slot = t.Item1, Info = t.Item2 }); }
        catch (Exception ex) { MessageBox.Show(this, "Could not read the backups: " + ex.Message, "CherrySync"); }
        severalGames = list.Items.Cast<Row>().Select(x => x.Snap.Game).Distinct().Count() > 1;
        empty.Visible = list.Items.Count == 0; clear.Enabled = Backups.Folders().Length > 0; FillInto();
    }
    // The slots this copy can go into: "Into slot 3 (empty)" / "Replace slot 1 (18%, 8h 20m 29s)". The first empty slot is preselected.
    void FillInto() {
        var row = list.SelectedItem as Row; into.Items.Clear(); restore.Enabled = into.Visible = row != null; if (row == null) return;
        int pick = -1;
        for (int s = 1; s <= 4; s++) {
            var cur = now.FirstOrDefault(x => x.Game == row.Snap.Game && x.Slot == s);
            into.Items.Add(cur == null ? "Into slot " + s + " (empty)" : string.Format(Convert2.Inv, "Replace slot {0} ({1:0}%, {2})", s, cur.Info.Pct, Convert2.Hm(cur.Info.Hours)));
            if (cur == null && pick < 0) pick = s - 1;
        }
        into.SelectedIndex = pick >= 0 ? pick : row.Slot - 1;
    }
    public void SelectFirst() { if (list.Items.Count > 0) list.SelectedIndex = 0; }
    void DrawSnap(object o, DrawItemEventArgs e) {
        if (e.Index < 0) return;
        var row = (Row)list.Items[e.Index]; var b = row.Snap; var g = e.Graphics; var r = e.Bounds;
        g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        bool sel = (e.State & DrawItemState.Selected) != 0;
        g.FillRectangle(new SolidBrush(sel ? Color.White : list.BackColor), r);
        if (sel) g.FillRectangle(new SolidBrush(Theme.Cherry), r.X, r.Y + 6, 4, r.Height - 12);
        g.FillRectangle(new SolidBrush(Color.FromArgb(40, Theme.Ink)), r.X + 12, r.Bottom - 1, r.Width - 24, 1);
        // left: where it came from, when + where in the game, and what the save holds
        string chip = b.Kind == "pc" ? "PC SAVE" : "SWITCH SAVE";
        var cs = g.MeasureString(chip, Theme.Small);
        using (var p = Theme.Round(new RectangleF(r.X + 16, r.Y + 21, cs.Width + 12, 22), 11)) g.FillPath(new SolidBrush(b.Kind == "pc" ? Theme.Cherry : Theme.Chip), p);
        g.DrawString(chip, Theme.Small, new SolidBrush(Theme.Cream), r.X + 22, r.Y + 23);
        // right: progress, and where this save is now
        var right = new StringFormat { Alignment = StringAlignment.Far };
        string sum = string.Format(Convert2.Inv, "Slot {0}:  {1:0}%  \u00B7  {2}", row.Slot, row.Info.Pct, Convert2.Hm(row.Info.Hours));
        g.DrawString(sum, Theme.Body, new SolidBrush(Theme.Ink), new RectangleF(r.X, r.Y + 8, r.Width - 16, 24), right);
        bool newer; string cmp = Compare(row, out newer);
        if (severalGames) cmp = b.Game.Name + "   \u00B7   " + cmp;
        g.DrawString(cmp, Theme.Small, new SolidBrush(newer ? Theme.Good : Theme.InkDim), new RectangleF(r.X, r.Y + 35, r.Width - 16, 22), right);
        // left: when and where in the game (cut short before it reaches the right-hand text), and what the save holds
        float headW = r.Width - 16 - g.MeasureString(sum, Theme.Body).Width - 132 - 10;
        g.DrawString(b.When + (row.Info.Area != "" ? "   \u00B7   " + row.Info.Area : ""), Theme.Bold, new SolidBrush(Theme.Ink), new RectangleF(r.X + 132, r.Y + 9, headW, 22),
            new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
        Theme.DrawStats(g, row.Snap.Game, row.Info, r.X + 132, r.Y + 35);
    }
    // Where this saved copy is now: the PC slot that holds the same save, if any (the green ones exist only as a backup).
    string Compare(Row row, out bool newer) {
        var same = now.FirstOrDefault(x => x.Game == row.Snap.Game && x.Info.Hash == row.Info.Hash);
        newer = same == null; return same != null ? "Now in PC slot " + same.Slot : "Not on this PC now";
    }
    void Restore() {
        var row = list.SelectedItem as Row; if (row == null || into.SelectedIndex < 0) return;
        var b = row.Snap; int dst = into.SelectedIndex + 1;
        if (Sync.GameRunning(b.Game)) { MessageBox.Show(this, "Close " + b.Game.Name + " first, then try again.", "CherrySync", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        var cur = Sync.PcSlots(b.Game).FirstOrDefault(x => x.Slot == dst);
        var lines = new StringBuilder();
        lines.AppendFormat(Convert2.Inv, "Saved copy (its slot {0}):   {1:0}%, {2}, {3}\n", row.Slot, row.Info.Pct, Convert2.Hm(row.Info.Hours), row.Info.Area);
        if (cur == null) lines.AppendFormat("Goes into PC slot {0}, which is empty. Nothing is replaced.\n", dst);
        else {
            lines.AppendFormat(Convert2.Inv, "REPLACES PC slot {0}:   {1:0}%, {2}, {3}\n", dst, cur.Info.Pct, Convert2.Hm(cur.Info.Hours), cur.Info.Area);
            if (cur.Info.Hash == row.Info.Hash) lines.Append("   (they are identical)\n");
            else if (Convert2.Secs(cur.Info.Hours) > Convert2.Secs(row.Info.Hours)) lines.Append("   (the save being replaced has MORE play time)\n");
            lines.Append("The PC save is backed up first, so you can undo this.\n");
        }
        if (MessageBox.Show(this, b.Game.Name + ": " + (b.Kind == "pc" ? "PC save" : "Switch save") + " from " + b.When + " \u2014 " + b.Label.ToLowerInvariant() + ".\n\n" + lines + "\nYour other slots are not touched.",
                cur == null ? "Copy into an empty slot?" : "Replace slot " + dst + "?", MessageBoxButtons.YesNo, cur == null ? MessageBoxIcon.Question : MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        UseWaitCursor = true; Enabled = false; string id = b.Id; var game = b.Game; int src = row.Slot;
        new Thread(() => {
            string result; bool ok = true;
            try { result = Backups.RestoreToPc(game, id, Program.Log, null, src, dst); } catch (Exception ex) { result = "Restore failed: " + ex.Message; ok = false; Program.Log("FAILED: " + ex.Message); }
            BeginInvoke((Action)(() => {
                UseWaitCursor = false; Enabled = true; LoadList();
                MessageBox.Show(this, result, "CherrySync", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
            }));
        }) { IsBackground = true }.Start();
    }
    void Clear() {
        int n = Backups.Folders().Length; if (n == 0) return;
        if (MessageBox.Show(this, "Delete all " + n + " backup folder(s)?\n\n" + Sync.BackupRoot + "\n\nThis includes the copies made automatically before each sync, so you won't be able to undo past syncs. "
                + "They are moved to the Recycle Bin.\n\nThe backups on the Switch's SD card are not touched.", "Delete all backups?",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        try { int d = Backups.ClearToRecycleBin(); Program.Log("Deleted " + d + " backup folder(s) (moved to the Recycle Bin)"); }
        catch (Exception ex) { MessageBox.Show(this, "Some backups could not be deleted: " + ex.Message, "CherrySync"); }
        LoadList();
    }
}

// "Start with Windows" is a shortcut in the user's Startup folder (shell:startup), the same thing a person makes by
// hand: it shows in Task Manager's Startup list and deleting the shortcut turns it off. It is NOT a Run entry in the
// registry: Windows Defender treats one of those for an unsigned program as malware behaviour
// (Behavior:Win32/Persistence.A!ml), stops the app and quarantines the exe. An entry an older build made is removed.
static class Startup {
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static string LinkPath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "CherrySync.lnk"); } }
    public static bool Enabled {
        get { try { return File.Exists(LinkPath); } catch { return false; } }
        set { if (value) Write(); else File.Delete(LinkPath); }
    }
    static void Write() {
        var link = (IShellLinkW)new ShellLink();
        link.SetPath(Application.ExecutablePath); link.SetArguments("--minimized");
        link.SetWorkingDirectory(Path.GetDirectoryName(Application.ExecutablePath)); link.SetDescription("CherrySync");
        ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Save(LinkPath, true);
    }
    static string Target() {
        var link = (IShellLinkW)new ShellLink();
        ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(LinkPath, 0);
        var sb = new StringBuilder(520); link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0); return sb.ToString();
    }
    public static string Describe() { try { return Enabled ? "on: " + LinkPath + " -> " + Target() : "off"; } catch (Exception e) { return "error: " + e.Message; } }
    // On start: a shortcut that points at an exe somewhere else (the folder was moved) is pointed at this one.
    public static void FollowExe() {
        try { if (Enabled && !string.Equals(Target(), Application.ExecutablePath, StringComparison.OrdinalIgnoreCase)) Write(); } catch { }
    }
    public static void RemoveOldEntries() {
        try {
            string[] names = { "SilkSync", "CherrySync" };
            using (var look = Registry.CurrentUser.OpenSubKey(Key)) if (look == null || !names.Any(n => look.GetValue(n) != null)) return;
            using (var k = Registry.CurrentUser.OpenSubKey(Key, true)) foreach (var n in names) k.DeleteValue(n, false);
        } catch { }
    }
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class ShellLink { }
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    interface IShellLinkW {   // the methods in the order Windows declares them; only a few are used
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr findData, uint flags);
        void GetIDList(out IntPtr pidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int max);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int max);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int show);
        void SetShowCmd(int show);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int max, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr hwnd, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}

static class Program {
    public static string LogPath { get { return Path.Combine(Sync.Root, "cherrysync.log"); } }
    // "v0.4": from the assembly version at the top of this file; shown in the main window's title bar
    public static string Version { get { var v = typeof(Program).Assembly.GetName().Version; return "v" + v.Major + "." + v.Minor; } }
    static readonly object logLock = new object();
    public static volatile Action<string> OnLog;
    public static void Log(string m) {
        lock (logLock) {
            try {
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 1024 * 1024) { File.Copy(LogPath, LogPath + ".old", true); File.Delete(LogPath); }
                File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + m.Replace("\n", "\n    ") + Environment.NewLine);
            } catch { }
        }
        var h = OnLog; if (h != null) h(m.Split('\n')[0]);
    }
    public static string LanIps() {
        try {
            var ips = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count > 0)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses).Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.Address.ToString()).ToList();
            return ips.Count > 0 ? string.Join(", ", ips) : "(no network)";
        } catch { return "?"; }
    }

    [STAThread]
    static int Main(string[] args) {
        AppDomain.CurrentDomain.AssemblyResolve += (o, e) => {
            if (!e.Name.StartsWith("SAM.API")) return null;
            var p = Path.Combine(Sync.AppDir, "SAM.API.dll");   // ships next to CherrySync.exe
            return File.Exists(p) ? System.Reflection.Assembly.LoadFrom(p) : null;
        };
        if (args.Length > 0 && args[0] == "--steam") return SteamAch.Run(args);
        var tg = Game.Silksong;   // the --test-* modes take "--game hk" (anywhere) for Hollow Knight
        int gi = Array.IndexOf(args, "--game");
        if (gi >= 0) {
            tg = gi + 1 < args.Length ? Game.ByShort(args[gi + 1]) : null;
            if (tg == null) { Console.WriteLine("--game needs one of: " + string.Join(", ", Game.All.Select(x => x.Short))); return 1; }
            args = args.Where((a, i) => i != gi && i != gi + 1).ToArray();
        }
        int ts = 0, td = 0;       // "--slots 1:3" copies slot 1 into slot 3 in --test-push / --test-pull
        int si = Array.IndexOf(args, "--slots");
        if (si >= 0) {
            var p = si + 1 < args.Length ? args[si + 1].Split(':') : new string[0];
            if (p.Length != 2 || !int.TryParse(p[0], out ts) || !int.TryParse(p[1], out td)) { Console.WriteLine("--slots needs from:to, e.g. 1:3"); return 1; }
            args = args.Where((a, i) => i != si && i != si + 1).ToArray();
        }
        if (args.Length >= 1 && args[0] == "--test-startup") {   // --test-startup [on|off]: what the "Start with Windows" box does, then its state
            try { if (args.Length == 2 && args[1] == "on") Startup.Enabled = true; else if (args.Length == 2 && args[1] == "off") Startup.Enabled = false; }
            catch (Exception e) { Console.WriteLine("error: " + e.Message); return 1; }
            Console.WriteLine(Startup.Describe()); return 0;
        }
        if (args.Length == 2 && args[0] == "--test-mac") { Console.Write(Server.MacLine(IPAddress.Parse(args[1]))); return 0; }   // the "mac=" line sent to a Switch that reached this PC address
        if (args.Length == 1 && args[0] == "--test-slots") {
            foreach (var x in Game.All) { Console.WriteLine(x.Name + ": " + (Sync.FindPcSaveDir(x) ?? "(no save folder)") + (Sync.GameRunning(x) ? "  [running]" : ""));
                foreach (var s in Sync.PcSlots(x)) Console.WriteLine(string.Format(Convert2.Inv, "  slot {0}: {1:0}%, {2}, v{3}, {4}, masks {5}, currency {6}, third stat {7}, hash {8:x16}", s.Slot, s.Info.Pct, Convert2.Hm(s.Info.Hours), s.Info.Version, s.Info.Area == "" ? "(no area)" : s.Info.Area, s.Info.Masks, s.Info.Rosaries, s.Info.Shards, s.Info.Hash)); }
            return 0;
        }
        if (args.Length == 3 && args[0] == "--test-push") { Console.WriteLine(Sync.Push(tg, Sync.Remap(Archive.ReadDir(args[1]), ts, td), args[2], false, Console.WriteLine)); return 0; }
        if (args.Length == 1 && args[0] == "--test-backups") { foreach (var b in Backups.List(tg)) Console.WriteLine(b.Id + " | " + b.When + " | " + b.Label + " | " + b.Summary); return 0; }
        if (args.Length == 3 && args[0] == "--test-restore-pc") { Console.WriteLine(Backups.RestoreToPc(tg, args[1], Console.WriteLine, args[2])); return 0; }
        if (args.Length == 4 && args[0] == "--test-pull-backup") {
            foreach (var f in Sync.PullFrom(tg, Archive.ReadDir(args[2]), Backups.Load(tg, args[1]), null, false, Console.WriteLine, "Restored the PC backup from " + Backups.WhenOf(args[1]) + ".\n")) {
                var p = Path.Combine(args[3], f.Key.Replace('/', '\\')); Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllBytes(p, f.Value);
            }
            return 0;
        }
        if (args.Length == 4 && args[0] == "--test-pull") {
            foreach (var f in Sync.Pull(tg, Archive.ReadDir(args[1]), args[2], false, Console.WriteLine, ts, td)) {
                var p = Path.Combine(args[3], f.Key.Replace('/', '\\')); Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllBytes(p, f.Value);
            }
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--test-shot") {   // --test-shot <png> [backups]: a picture of the main (or Backups) window as it is now
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            using (Form f = args.Length > 2 && args[2] == "backups" ? (Form)new BackupsForm(null) : new MainForm()) {
                var bf = f as BackupsForm; if (bf != null) bf.SelectFirst();
                f.StartPosition = FormStartPosition.Manual; f.Location = new Point(-4000, -4000); f.ShowInTaskbar = false;
                var mf = f as MainForm; if (mf != null) { mf.AllowClose = true; mf.AddActivity("Switch \u2192 PC done. PC slot 3 is now 30%, 14h 55m 03s (v1.5.12620)."); }
                f.Show(); Application.DoEvents();
                using (var bmp = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height)); bmp.Save(args[1], System.Drawing.Imaging.ImageFormat.Png); }
            }
            return 0;
        }
        bool created;
        var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "CherrySyncShowWindow");
        using (var mutex = new Mutex(true, "CherrySyncTray", out created)) {
            if (!created) { showSignal.Set(); return 0; }   // already running: bring its window up
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            Startup.RemoveOldEntries(); Startup.FollowExe();
            var form = new MainForm();
            var icon = new NotifyIcon { Icon = form.Icon ?? SystemIcons.Application, Text = "CherrySync", Visible = true };
            Action show = () => { form.Show(); if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal; form.Activate(); };
            var menu = new ContextMenuStrip();
            menu.Items.Add("Open CherrySync", null, (o, e) => show());
            menu.Items.Add("Open backups folder", null, (o, e) => { Directory.CreateDirectory(Sync.BackupRoot); Process.Start("explorer.exe", Sync.BackupRoot); });
            form.Quit = () => { icon.Visible = false; form.AllowClose = true; Application.Exit(); };
            menu.Items.Add("Quit", null, (o, e) => form.Quit());
            icon.ContextMenuStrip = menu; icon.DoubleClick += (o, e) => show();
            form.CreateControl(); var h = form.Handle;   // make Invoke usable while hidden
            Action<Action> ui = a => { try { form.BeginInvoke(a); } catch { } };
            OnLog = m => ui(() => form.AddActivity(m));
            Action<string, bool> notify = (m, err) => ui(() => icon.ShowBalloonTip(8000, "CherrySync", m.Length > 250 ? m.Substring(0, 250) + "..." : m, err ? ToolTipIcon.Error : ToolTipIcon.Info));
            Action<string> state = s => ui(() => form.SetStatus(s));
            new Thread(() => { while (showSignal.WaitOne()) ui(show); }) { IsBackground = true }.Start();
            try { new Server(notify, Log, state).Start(); }
            catch (Exception e) { MessageBox.Show("CherrySync could not start: " + e.Message, "CherrySync"); return 1; }
            Log("CherrySync started on " + LanIps() + "; PC save folders: " + string.Join("; ", Game.All.Select(x => x.Name + " = " + (Sync.FindPcSaveDir(x) ?? "(none)"))));
            if (!args.Contains("--minimized")) form.Show();
            Application.Run();
        }
        return 0;
    }
}
