// Xenosaga Pied Piper English Patch - patcher.
//
// The patch file holds binary deltas only, never game data. Unity asset bundles are
// LZ4-compressed, so a delta between two compressed files would carry most of the game's
// data. Instead the patcher decompresses the player's own bundle into an uncompressed
// UnityFS file (Canonicalize) and applies the delta to that. The result is installed as an
// uncompressed bundle, which Unity loads like any other.
//
//   XenosagaPP-EnglishPatcher.exe                 interactive menu
//   XenosagaPP-EnglishPatcher.exe --install [--game <dir>]
//   XenosagaPP-EnglishPatcher.exe --restore [--game <dir>]
//   XenosagaPP-EnglishPatcher.exe make <origRoot> <newRoot> <out.xpp> <relPath>...   (for patch authors)

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace XenoPatch
{
    static class Program
    {
        const string Title = "Xenosaga Pied Piper English Patch";
        const string Version = "1.0";
        const string SteamFolder = "GmodeArchivesPlus_xenosaga";
        const string GameExe = "Xenosaga_pied_piper.exe";
        const string BackupFolder = "EnglishPatchBackup";
        const string PatchFile = "xenosaga-pp-english.xpp";

        static int Main(string[] args)
        {
            AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
            AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
            AppDomain.CurrentDomain.AssemblyResolve += (o, e) =>
            {
                if (!e.Name.StartsWith("Mono.Cecil,")) return null;
                using (var st = typeof(Program).Assembly.GetManifestResourceStream("Mono.Cecil.dll"))
                using (var ms = new MemoryStream()) { st.CopyTo(ms); return System.Reflection.Assembly.Load(ms.ToArray()); }
            };
            try
            {
                if (args.Length > 0 && args[0] == "make")
                    return PatchMaker.Make(args.Skip(1).ToArray());
                return RunUser(args);
            }
            catch (Exception e)
            {
                Console.WriteLine();
                Console.WriteLine("ERROR: " + e.Message);
                Pause(args);
                return 1;
            }
        }

        static int RunUser(string[] args)
        {
            Console.Title = Title;
            Console.WriteLine($"{Title} v{Version}");
            Console.WriteLine("Fan translation by Meseta");
            Console.WriteLine(new string('-', 48));

            string game = null;
            int gi = Array.IndexOf(args, "--game");
            if (gi >= 0 && gi + 1 < args.Length) game = args[gi + 1];
            game = game ?? FindGame();
            while (game == null || !IsGameDir(game))
            {
                if (game != null) Console.WriteLine($"Not the game folder (no {GameExe}): {game}");
                if (args.Contains("--install") || args.Contains("--restore"))
                    throw new Exception("Game folder not found. Pass it with --game \"<folder>\".");
                Console.WriteLine("Could not find the game automatically.");
                Console.Write("Paste the game folder path (the one containing " + GameExe + "): ");
                game = (Console.ReadLine() ?? "").Trim().Trim('"');
                if (game.Length == 0) return 1;
            }
            Console.WriteLine("Game folder: " + game);

            var patch = Patch.Load(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, PatchFile));

            string mode = args.Contains("--install") ? "1" : args.Contains("--restore") ? "2" : null;
            if (mode == null)
            {
                Console.WriteLine();
                Console.WriteLine("  [1] Install the English patch");
                Console.WriteLine("  [2] Uninstall (restore the original Japanese files)");
                Console.WriteLine("  [Q] Quit");
                Console.Write("Choose: ");
                mode = (Console.ReadLine() ?? "").Trim().ToUpperInvariant();
            }
            Console.WriteLine();
            if (mode == "1") Install(game, patch);
            else if (mode == "2") Restore(game, patch);
            else return 0;
            Pause(args);
            return 0;
        }

        static void Pause(string[] args)
        {
            if (args.Contains("--install") || args.Contains("--restore") || args.Contains("--no-pause")) return;
            Console.WriteLine();
            Console.Write("Press Enter to exit.");
            Console.ReadLine();
        }

        static bool IsGameDir(string d) => Directory.Exists(d) && File.Exists(Path.Combine(d, GameExe));

        static string FindGame()
        {
            string here = AppDomain.CurrentDomain.BaseDirectory;
            foreach (var d in new[] { here, Path.GetDirectoryName(here.TrimEnd('\\', '/')) ?? here, Environment.CurrentDirectory })
                if (IsGameDir(d)) return d;
            foreach (var lib in SteamLibraries())
            {
                var d = Path.Combine(lib, "steamapps", "common", SteamFolder);
                if (IsGameDir(d)) return d;
            }
            return null;
        }

        static IEnumerable<string> SteamLibraries()
        {
            var roots = new List<string>();
            foreach (var (hive, key, val) in new[] {
                (Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
                (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
                (Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath") })
            {
                try { if (hive.OpenSubKey(key)?.GetValue(val) is string s && s.Length > 0) roots.Add(s.Replace('/', '\\')); }
                catch { }
            }
            roots.Add(@"C:\Program Files (x86)\Steam");
            var libs = new List<string>();
            foreach (var r in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                libs.Add(r);
                var vdf = Path.Combine(r, "steamapps", "libraryfolders.vdf");
                if (!File.Exists(vdf)) continue;
                foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                    libs.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
            }
            return libs.Distinct(StringComparer.OrdinalIgnoreCase);
        }

        static void Install(string game, Patch patch)
        {
            string backupRoot = Path.Combine(game, BackupFolder);
            // Check everything first so a mismatch changes nothing.
            var plan = new List<(Patch.Entry e, string src)>();
            foreach (var e in patch.Entries)
            {
                string path = Path.Combine(game, e.Path);
                string bak = Path.Combine(backupRoot, e.Path);
                if (!File.Exists(path)) throw new Exception("Missing game file: " + e.Path);
                string h = Sha(File.ReadAllBytes(path));
                if (h == e.TargetSha) { plan.Add((e, null)); continue; }
                if (h == e.OriginalSha) { plan.Add((e, path)); continue; }
                if (File.Exists(bak) && Sha(File.ReadAllBytes(bak)) == e.OriginalSha) { plan.Add((e, bak)); continue; }
                throw new Exception($"{e.Path} doesn't match the game version this patch was made for.\n" +
                    "If Steam updated the game, check for a newer patch. If the files were modified,\n" +
                    "use Steam's \"Verify integrity of game files\" and run the patcher again.");
            }
            int done = 0;
            foreach (var (e, src) in plan)
            {
                string path = Path.Combine(game, e.Path);
                if (src == null) { Console.WriteLine("already patched  " + e.Path); continue; }
                byte[] orig = File.ReadAllBytes(src);
                string bak = Path.Combine(backupRoot, e.Path);
                if (!File.Exists(bak))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(bak));
                    File.WriteAllBytes(bak, orig);
                }
                byte[] result;
                if (e.Kind == Patch.KindDll) result = DllPatcher.Apply(orig, Path.GetDirectoryName(path), e.Delta);
                else result = Delta.Apply(e.Kind == Patch.KindBundle ? UnityFS.Canonicalize(orig) : orig, e.Delta);
                if (Sha(result) != e.TargetSha) throw new Exception("Patched result failed verification: " + e.Path);
                WriteReplace(path, result);
                Console.WriteLine("patched          " + e.Path);
                done++;
            }
            Console.WriteLine();
            Console.WriteLine($"Done. {done} file(s) patched. Originals are kept in \"{BackupFolder}\" inside the game folder.");
            Console.WriteLine("Run this patcher again and pick Uninstall to go back to Japanese.");
        }

        static void Restore(string game, Patch patch)
        {
            string backupRoot = Path.Combine(game, BackupFolder);
            int n = 0;
            foreach (var e in patch.Entries)
            {
                string bak = Path.Combine(backupRoot, e.Path);
                string path = Path.Combine(game, e.Path);
                if (!File.Exists(bak))
                {
                    if (File.Exists(path) && Sha(File.ReadAllBytes(path)) == e.OriginalSha) { Console.WriteLine("already original " + e.Path); continue; }
                    throw new Exception("No backup for " + e.Path + ". Use Steam's \"Verify integrity of game files\" to restore it.");
                }
                WriteReplace(path, File.ReadAllBytes(bak));
                Console.WriteLine("restored         " + e.Path);
                n++;
            }
            if (Directory.Exists(backupRoot)) Directory.Delete(backupRoot, true);
            Console.WriteLine();
            Console.WriteLine($"Done. {n} file(s) restored to the original Japanese version.");
        }

        static void WriteReplace(string path, byte[] data)
        {
            string tmp = path + ".patchtmp";
            File.WriteAllBytes(tmp, data);
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (IOException)
            {
                File.Delete(tmp);
                throw new Exception("Can't write " + Path.GetFileName(path) + ". Close the game and try again.");
            }
            File.Move(tmp, path);
        }

        public static string Sha(byte[] d)
        {
            using (var s = SHA256.Create()) return BitConverter.ToString(s.ComputeHash(d)).Replace("-", "").ToLowerInvariant();
        }
    }

    // ---------------------------------------------------------------- patch file
    class Patch
    {
        public const byte KindRaw = 0, KindBundle = 1, KindDll = 2;
        public class Entry { public string Path; public byte Kind; public string OriginalSha, TargetSha; public byte[] Delta; }
        public List<Entry> Entries = new List<Entry>();
        static readonly byte[] Magic = Encoding.ASCII.GetBytes("XPPATCH1");

        public static Patch Load(string file)
        {
            if (!File.Exists(file)) throw new Exception($"Patch data not found: {file}\nKeep the .xpp file next to the patcher .exe.");
            var p = new Patch();
            using (var r = new BinaryReader(File.OpenRead(file), Encoding.UTF8))
            {
                if (!r.ReadBytes(8).SequenceEqual(Magic)) throw new Exception("Not a patch file: " + file);
                int n = r.ReadInt32();
                for (int i = 0; i < n; i++)
                {
                    var e = new Entry { Path = r.ReadString(), Kind = r.ReadByte(), OriginalSha = r.ReadString(), TargetSha = r.ReadString() };
                    byte[] z = r.ReadBytes(r.ReadInt32());
                    using (var ds = new DeflateStream(new MemoryStream(z), CompressionMode.Decompress))
                    using (var ms = new MemoryStream()) { ds.CopyTo(ms); e.Delta = ms.ToArray(); }
                    p.Entries.Add(e);
                }
            }
            return p;
        }

        public void Save(string file)
        {
            using (var w = new BinaryWriter(File.Create(file), Encoding.UTF8))
            {
                w.Write(Magic);
                w.Write(Entries.Count);
                foreach (var e in Entries)
                {
                    w.Write(e.Path); w.Write(e.Kind); w.Write(e.OriginalSha); w.Write(e.TargetSha);
                    var ms = new MemoryStream();
                    using (var ds = new DeflateStream(ms, CompressionLevel.Optimal, true)) ds.Write(e.Delta, 0, e.Delta.Length);
                    w.Write((int)ms.Length); w.Write(ms.ToArray());
                }
            }
        }
    }

    static class PatchMaker
    {
        public static int Make(string[] a)
        {
            // make <origRoot> <newRoot> <out.xpp> [--dll <tables.json> <help.json> <strings.json>] <relPath>...
            if (a.Length < 4) { Console.WriteLine("usage: make <origRoot> <newRoot> <out.xpp> [--dll t h s] <relPath>..."); return 2; }
            var p = new Patch();
            long literal = 0;
            var rels = a.Skip(3).ToList();
            byte[] dllData = null;
            int di = rels.IndexOf("--dll");
            if (di >= 0) { dllData = DllPatcher.BuildData(rels[di + 1], rels[di + 2], rels[di + 3]); rels.RemoveRange(di, 4); }
            string refs = null;
            int ri = rels.IndexOf("--refs");
            if (ri >= 0) { refs = rels[ri + 1]; rels.RemoveRange(ri, 2); }
            foreach (var rel in rels)
            {
                if (dllData != null && rel.EndsWith("Assembly-CSharp.dll", StringComparison.OrdinalIgnoreCase))
                {
                    string op = Path.Combine(a[0], rel);
                    byte[] o = File.ReadAllBytes(op);
                    byte[] res = DllPatcher.Apply(o, refs ?? Path.GetDirectoryName(Path.GetFullPath(op)), dllData);
                    byte[] built = File.ReadAllBytes(Path.Combine(a[1], rel));
                    Console.WriteLine($"{rel}: patched in-process; identical to build: {res.SequenceEqual(built)}; data {dllData.Length} bytes");
                    p.Entries.Add(new Patch.Entry { Path = rel.Replace('/', '\\'), Kind = Patch.KindDll,
                        OriginalSha = Program.Sha(o), TargetSha = Program.Sha(res), Delta = dllData });
                    continue;
                }
                byte[] orig = File.ReadAllBytes(Path.Combine(a[0], rel));
                byte[] neu = File.ReadAllBytes(Path.Combine(a[1], rel));
                bool bundle = rel.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase);
                byte[] basis = bundle ? UnityFS.Canonicalize(orig) : orig;
                byte[] target = bundle ? UnityFS.Canonicalize(neu) : neu;
                byte[] delta = Delta.Create(basis, target, out long lit);
                if (!Delta.Apply(basis, delta).SequenceEqual(target)) throw new Exception("delta self-check failed: " + rel);
                literal += lit;
                p.Entries.Add(new Patch.Entry { Path = rel.Replace('/', '\\'), Kind = bundle ? Patch.KindBundle : Patch.KindRaw,
                    OriginalSha = Program.Sha(orig), TargetSha = Program.Sha(target), Delta = delta });
                Console.WriteLine($"{rel}: basis {basis.Length}, target {target.Length}, literal bytes {lit}, ops {delta.Length}");
            }
            p.Save(a[2]);
            Console.WriteLine($"wrote {a[2]} ({new FileInfo(a[2]).Length} bytes, {literal} literal bytes in all)");
            return 0;
        }
    }

    // ---------------------------------------------------------------- Assembly-CSharp.dll
    // A delta can't be used here: rewriting the assembly reorders its heaps, so the diff would
    // carry most of the original code. Instead the patcher repeats the edits on the player's copy:
    //  - downfilechk tables: new {uncompressed size, blob length} pairs (originals are checked),
    //  - help page offset tables (a new static data field per episode),
    //  - string literals, matched by method and a hash of the original text (no Japanese shipped).
    static class DllPatcher
    {
        public static string JpHash(string s)
        {
            using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(s)), 0, 8).Replace("-", "").ToLowerInvariant();
        }

        public static byte[] BuildData(string tablesJson, string helpJson, string stringsJson)
        {
            var js = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var tables = (Dictionary<string, object>)js.DeserializeObject(File.ReadAllText(tablesJson));
            var help = (Dictionary<string, object>)js.DeserializeObject(File.ReadAllText(helpJson));
            var strings = (object[])js.DeserializeObject(File.ReadAllText(stringsJson));
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms, Encoding.UTF8);
            w.Write(tables.Count);
            foreach (var kv in tables)
            {
                var t = (Dictionary<string, object>)kv.Value;
                var orig = (object[])t["original"]; var neu = (object[])t["downfilechk"];
                w.Write(kv.Key); w.Write(orig.Length);
                for (int i = 0; i < orig.Length; i++)
                {
                    var o = (object[])orig[i]; var n = (object[])neu[i];
                    w.Write(Convert.ToInt32(o[0])); w.Write(Convert.ToInt32(o[1])); w.Write(Convert.ToInt32(n[0])); w.Write(Convert.ToInt32(n[1]));
                }
            }
            w.Write(help.Count);
            foreach (var kv in help)
            {
                var h = (Dictionary<string, object>)kv.Value;
                var o = (object[])h["original"]; var n = (object[])h["new"];
                w.Write(kv.Key);
                w.Write(o.Length); foreach (var x in o) w.Write(Convert.ToInt32(x));
                w.Write(n.Length); foreach (var x in n) w.Write(Convert.ToInt32(x));
            }
            var used = strings.Cast<Dictionary<string, object>>().Where(e => ((string)e["en"]).Length > 0).ToList();
            w.Write(used.Count);
            foreach (var e in used) { w.Write((string)e["type"]); w.Write((string)e["method"]); w.Write(JpHash((string)e["jp"])); w.Write((string)e["en"]); }
            w.Flush();
            return ms.ToArray();
        }

        public static byte[] Apply(byte[] dll, string managedDir, byte[] data)
        {
            var resolver = new Mono.Cecil.DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            var asm = Mono.Cecil.AssemblyDefinition.ReadAssembly(new MemoryStream(dll), new Mono.Cecil.ReaderParameters { AssemblyResolver = resolver });
            var module = asm.MainModule;
            var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8);
            int nt = r.ReadInt32();
            for (int k = 0; k < nt; k++)
            {
                string ep = r.ReadString(); int n = r.ReadInt32();
                var orig = new (int, int)[n]; var neu = new (int, int)[n];
                for (int i = 0; i < n; i++) { orig[i] = (r.ReadInt32(), r.ReadInt32()); neu[i] = (r.ReadInt32(), r.ReadInt32()); }
                PatchTable(module, ep, orig, neu);
            }
            int nh = r.ReadInt32();
            for (int k = 0; k < nh; k++)
            {
                string ep = r.ReadString();
                var o = new int[r.ReadInt32()]; for (int i = 0; i < o.Length; i++) o[i] = r.ReadInt32();
                var n = new int[r.ReadInt32()]; for (int i = 0; i < n.Length; i++) n[i] = r.ReadInt32();
                PatchHelp(module, ep, o, n);
            }
            var types = AllTypes(module).ToDictionary(t => t.FullName);
            int ns = r.ReadInt32();
            var hashCache = new Dictionary<string, string>();
            for (int k = 0; k < ns; k++)
            {
                string tn = r.ReadString(), mn = r.ReadString(), jh = r.ReadString(), en = r.ReadString();
                if (!types.TryGetValue(tn, out var type)) throw new Exception($"Type {tn} not found - wrong game version?");
                int hits = 0;
                foreach (var m in type.Methods.Where(m => m.Name == mn && m.HasBody))
                    foreach (var ins in m.Body.Instructions)
                    {
                        if (ins.OpCode != Mono.Cecil.Cil.OpCodes.Ldstr || !(ins.Operand is string s)) continue;
                        if (!hashCache.TryGetValue(s, out var h)) hashCache[s] = h = JpHash(s);
                        if (h == jh) { ins.Operand = en; hits++; }
                    }
                if (hits == 0) throw new Exception($"{tn}::{mn}: original text not found - wrong game version?");
            }
            var outp = new MemoryStream();
            asm.Write(outp);
            return outp.ToArray();
        }

        static IEnumerable<Mono.Cecil.TypeDefinition> AllTypes(Mono.Cecil.ModuleDefinition m)
        {
            var stack = new Stack<Mono.Cecil.TypeDefinition>(m.Types.Reverse());
            while (stack.Count > 0)
            {
                var t = stack.Pop();
                yield return t;
                foreach (var n in t.NestedTypes.Reverse()) stack.Push(n);
            }
        }

        static void PatchTable(Mono.Cecil.ModuleDefinition module, string ep, (int, int)[] oldVals, (int, int)[] newVals)
        {
            string typeName = $"XenoPP0{ep}Canvas";
            var type = module.GetType(typeName) ?? throw new Exception($"{typeName} not found");
            var il = type.Methods.First(m => m.IsConstructor && !m.IsStatic).Body.Instructions;
            int stfld = -1;
            for (int i = 0; i < il.Count; i++)
                if (il[i].OpCode == Mono.Cecil.Cil.OpCodes.Stfld && il[i].Operand is Mono.Cecil.FieldReference f && f.Name == "downfilechk") { stfld = i; break; }
            if (stfld < 0) throw new Exception($"{typeName}: downfilechk not found");
            int start = stfld;
            while (start > 0 && !(il[start].OpCode == Mono.Cecil.Cil.OpCodes.Newarr && il[start].Operand is Mono.Cecil.TypeReference t && t.FullName == "System.Int32[]")) start--;
            var pairs = new List<(Mono.Cecil.Cil.Instruction a, Mono.Cecil.Cil.Instruction b)>();
            for (int i = start; i + 5 < stfld; i++)
                if (IsConst(il[i], 0) && IsLdc(il[i + 1]) && il[i + 2].OpCode == Mono.Cecil.Cil.OpCodes.Stelem_I4
                    && il[i + 3].OpCode == Mono.Cecil.Cil.OpCodes.Dup && IsConst(il[i + 4], 1) && IsLdc(il[i + 5]))
                { pairs.Add((il[i + 1], il[i + 5])); i += 5; }
            if (pairs.Count != oldVals.Length - 1) throw new Exception($"{typeName}: unexpected table layout - wrong game version?");
            for (int k = 0; k < pairs.Count; k++)
            {
                var (a, b) = pairs[k];
                if (Const(a) != oldVals[k].Item1 || Const(b) != oldVals[k].Item2) throw new Exception($"{typeName}: table mismatch - wrong game version?");
                if (newVals[k] != oldVals[k]) { SetConst(a, newVals[k].Item1); SetConst(b, newVals[k].Item2); }
            }
        }

        static void PatchHelp(Mono.Cecil.ModuleDefinition module, string ep, int[] old, int[] neu)
        {
            string typeName = $"XenoPP0{ep}Canvas";
            var type = module.GetType(typeName) ?? throw new Exception($"{typeName} not found");
            var method = type.Methods.First(m => m.Name == "HelpInit");
            var ins = method.Body.Instructions.FirstOrDefault(i => i.OpCode == Mono.Cecil.Cil.OpCodes.Ldtoken && i.Operand is Mono.Cecil.FieldDefinition f
                        && f.InitialValue.Length == old.Length * 4
                        && Enumerable.Range(0, old.Length).All(k => BitConverter.ToInt32(f.InitialValue, k * 4) == old[k]))
                      ?? throw new Exception($"{typeName}: help table not found - wrong game version?");
            var src = (Mono.Cecil.FieldDefinition)ins.Operand;
            var blob = new byte[neu.Length * 4];
            for (int k = 0; k < neu.Length; k++) BitConverter.GetBytes(neu[k]).CopyTo(blob, k * 4);
            var copy = new Mono.Cecil.FieldDefinition($"__helpno_en_{ep}", src.Attributes, src.FieldType) { InitialValue = blob };
            src.DeclaringType.Fields.Add(copy);
            ins.Operand = copy;
        }

        static bool IsLdc(Mono.Cecil.Cil.Instruction i) => i.OpCode.Code.ToString().StartsWith("Ldc_I4");
        static bool IsConst(Mono.Cecil.Cil.Instruction i, int v) => IsLdc(i) && Const(i) == v;
        static int Const(Mono.Cecil.Cil.Instruction i)
        {
            switch (i.OpCode.Code)
            {
                case Mono.Cecil.Cil.Code.Ldc_I4_M1: return -1;
                case Mono.Cecil.Cil.Code.Ldc_I4_S: return (sbyte)i.Operand;
                case Mono.Cecil.Cil.Code.Ldc_I4: return (int)i.Operand;
                default:
                    string c = i.OpCode.Code.ToString();
                    if (c.Length == 8 && char.IsDigit(c[7])) return c[7] - '0';
                    throw new Exception("not an int constant");
            }
        }
        static void SetConst(Mono.Cecil.Cil.Instruction i, int v) { i.OpCode = Mono.Cecil.Cil.OpCodes.Ldc_I4; i.Operand = v; }
    }

    // ---------------------------------------------------------------- delta
    static class Delta
    {
        const int K = 32, Step = 4;
        const byte OpEnd = 0, OpCopy = 1, OpInsert = 2;

        public static byte[] Create(byte[] src, byte[] tgt, out long literalBytes)
        {
            var index = new Dictionary<ulong, int>();
            for (int i = 0; i + K <= src.Length; i += Step)
            {
                ulong h = Hash(src, i);
                if (!index.ContainsKey(h)) index[h] = i;
            }
            var o = new MemoryStream();
            int lit = 0, t = 0;
            literalBytes = 0;
            int lastEnd = -1;
            while (t < tgt.Length)
            {
                int s = -1;
                // Cheap guess first: the source right after the previous copy.
                if (lastEnd >= 0 && lastEnd + K <= src.Length && t + K <= tgt.Length && Eq(src, lastEnd, tgt, t, K)) s = lastEnd;
                else if (t + K <= tgt.Length && index.TryGetValue(Hash(tgt, t), out int c) && Eq(src, c, tgt, t, K)) s = c;
                if (s < 0) { t++; continue; }
                int len = K;
                while (s + len < src.Length && t + len < tgt.Length && src[s + len] == tgt[t + len]) len++;
                int back = 0;
                while (back < t - lit && s - back > 0 && src[s - back - 1] == tgt[t - back - 1]) back++;
                s -= back; t -= back; len += back;
                if (t > lit) { WriteInsert(o, tgt, lit, t - lit); literalBytes += t - lit; }
                o.WriteByte(OpCopy); VarInt(o, s); VarInt(o, len);
                t += len; lit = t; lastEnd = s + len;
            }
            if (tgt.Length > lit) { WriteInsert(o, tgt, lit, tgt.Length - lit); literalBytes += tgt.Length - lit; }
            o.WriteByte(OpEnd);
            VarInt(o, tgt.Length);
            return o.ToArray();
        }

        public static byte[] Apply(byte[] src, byte[] d)
        {
            var o = new MemoryStream();
            int p = 0;
            while (true)
            {
                byte op = d[p++];
                if (op == OpEnd) break;
                if (op == OpCopy)
                {
                    int s = ReadVar(d, ref p), n = ReadVar(d, ref p);
                    if (s < 0 || s + n > src.Length) throw new Exception("Corrupt patch data (copy out of range).");
                    o.Write(src, s, n);
                }
                else if (op == OpInsert) { int n = ReadVar(d, ref p); o.Write(d, p, n); p += n; }
                else throw new Exception("Corrupt patch data.");
            }
            if (o.Length != ReadVar(d, ref p)) throw new Exception("Corrupt patch data (size).");
            return o.ToArray();
        }

        static void WriteInsert(Stream o, byte[] b, int off, int n) { o.WriteByte(OpInsert); VarInt(o, n); o.Write(b, off, n); }
        static bool Eq(byte[] a, int ai, byte[] b, int bi, int n) { for (int i = 0; i < n; i++) if (a[ai + i] != b[bi + i]) return false; return true; }
        static ulong Hash(byte[] b, int off)
        {
            ulong h = 14695981039346656037UL;
            for (int i = 0; i < K; i++) { h ^= b[off + i]; h *= 1099511628211UL; }
            return h;
        }
        static void VarInt(Stream o, long v) { while (v >= 0x80) { o.WriteByte((byte)(v | 0x80)); v >>= 7; } o.WriteByte((byte)v); }
        static int ReadVar(byte[] d, ref int p) { int v = 0, sh = 0; byte b; do { b = d[p++]; v |= (b & 0x7f) << sh; sh += 7; } while ((b & 0x80) != 0); return v; }
    }

    // ---------------------------------------------------------------- UnityFS
    static class UnityFS
    {
        const int BlockSize = 0x20000;

        // Returns the bundle as an uncompressed UnityFS file with the same directory and data.
        public static byte[] Canonicalize(byte[] f)
        {
            var r = new BE(f);
            if (r.CStr() != "UnityFS") throw new Exception("Not a UnityFS bundle.");
            uint ver = r.U32();
            string player = r.CStr(), engine = r.CStr();
            long size = r.I64();
            uint cInfo = r.U32(), uInfo = r.U32(), flags = r.U32();
            if (ver >= 7) r.Align(16);
            int afterHeader = r.Pos;
            byte[] infoRaw;
            int dataStart;
            if ((flags & 0x80) != 0)
            {
                infoRaw = Sub(f, f.Length - (int)cInfo, (int)cInfo);
                dataStart = afterHeader;
            }
            else
            {
                infoRaw = Sub(f, afterHeader, (int)cInfo);
                dataStart = afterHeader + (int)cInfo;
                if ((flags & 0x200) != 0) dataStart = (dataStart + 15) & ~15;
            }
            byte[] info = Decompress(infoRaw, (int)uInfo, flags & 0x3f);
            var ir = new BE(info);
            byte[] hash = ir.Bytes(16);
            int nBlocks = ir.I32();
            var data = new MemoryStream();
            int pos = dataStart;
            for (int i = 0; i < nBlocks; i++)
            {
                uint u = ir.U32(), c = ir.U32(); ushort bf = ir.U16();
                byte[] blk = Decompress(Sub(f, pos, (int)c), (int)u, (uint)(bf & 0x3f));
                data.Write(blk, 0, blk.Length);
                pos += (int)c;
            }
            int nNodes = ir.I32();
            var nodes = new List<(long off, long sz, uint fl, string path)>();
            for (int i = 0; i < nNodes; i++) nodes.Add((ir.I64(), ir.I64(), ir.U32(), ir.CStr()));
            byte[] body = data.ToArray();

            // Write uncompressed: header, directory right after it, then the data.
            var w = new BEW();
            w.Bytes(hash);
            int nb = (body.Length + BlockSize - 1) / BlockSize;
            w.I32(nb);
            for (int i = 0; i < nb; i++) { int len = Math.Min(BlockSize, body.Length - i * BlockSize); w.U32((uint)len); w.U32((uint)len); w.U16(0); }
            w.I32(nodes.Count);
            foreach (var n in nodes) { w.I64(n.off); w.I64(n.sz); w.U32(n.fl); w.CStr(n.path); }
            byte[] dir = w.ToArray();

            var h = new BEW();
            h.CStr("UnityFS"); h.U32(ver); h.CStr(player); h.CStr(engine);
            int sizePos = h.Len; h.I64(0);
            h.U32((uint)dir.Length); h.U32((uint)dir.Length); h.U32(0x40);
            if (ver >= 7) h.Align(16);
            h.Bytes(dir);
            h.Bytes(body);
            byte[] outp = h.ToArray();
            long total = outp.Length;
            for (int i = 0; i < 8; i++) outp[sizePos + i] = (byte)(total >> (56 - 8 * i));
            return outp;
        }

        static byte[] Decompress(byte[] src, int usize, uint comp)
        {
            switch (comp)
            {
                case 0: return src;
                case 2:
                case 3: return Lz4.Decode(src, usize);
                default: throw new Exception("Unsupported bundle compression type " + comp + ".");
            }
        }

        static byte[] Sub(byte[] b, int off, int n) { var r = new byte[n]; Buffer.BlockCopy(b, off, r, 0, n); return r; }
    }

    static class Lz4
    {
        public static byte[] Decode(byte[] s, int usize)
        {
            var d = new byte[usize];
            int ip = 0, op = 0;
            while (ip < s.Length)
            {
                int token = s[ip++];
                int lit = token >> 4;
                if (lit == 15) { int b; do { b = s[ip++]; lit += b; } while (b == 255); }
                Buffer.BlockCopy(s, ip, d, op, lit); ip += lit; op += lit;
                if (ip >= s.Length) break;
                int off = s[ip] | (s[ip + 1] << 8); ip += 2;
                int ml = token & 15;
                if (ml == 15) { int b; do { b = s[ip++]; ml += b; } while (b == 255); }
                ml += 4;
                int mp = op - off;
                if (off == 0 || mp < 0) throw new Exception("Corrupt LZ4 data.");
                for (int i = 0; i < ml; i++) d[op++] = d[mp++];
            }
            if (op != usize) throw new Exception("LZ4 size mismatch.");
            return d;
        }
    }

    class BE
    {
        readonly byte[] b; public int Pos;
        public BE(byte[] d) { b = d; }
        public uint U32() { uint v = (uint)(b[Pos] << 24 | b[Pos + 1] << 16 | b[Pos + 2] << 8 | b[Pos + 3]); Pos += 4; return v; }
        public int I32() => (int)U32();
        public ushort U16() { ushort v = (ushort)(b[Pos] << 8 | b[Pos + 1]); Pos += 2; return v; }
        public long I64() { long v = ((long)U32() << 32) | U32(); return v; }
        public byte[] Bytes(int n) { var r = new byte[n]; Buffer.BlockCopy(b, Pos, r, 0, n); Pos += n; return r; }
        public string CStr() { int e = Array.IndexOf(b, (byte)0, Pos); var s = Encoding.UTF8.GetString(b, Pos, e - Pos); Pos = e + 1; return s; }
        public void Align(int a) { Pos = (Pos + a - 1) / a * a; }
    }

    class BEW
    {
        readonly MemoryStream m = new MemoryStream();
        public int Len => (int)m.Length;
        public void U32(uint v) { m.WriteByte((byte)(v >> 24)); m.WriteByte((byte)(v >> 16)); m.WriteByte((byte)(v >> 8)); m.WriteByte((byte)v); }
        public void I32(int v) => U32((uint)v);
        public void U16(ushort v) { m.WriteByte((byte)(v >> 8)); m.WriteByte((byte)v); }
        public void I64(long v) { U32((uint)(v >> 32)); U32((uint)v); }
        public void Bytes(byte[] d) => m.Write(d, 0, d.Length);
        public void CStr(string s) { Bytes(Encoding.UTF8.GetBytes(s)); m.WriteByte(0); }
        public void Align(int a) { while (m.Length % a != 0) m.WriteByte(0); }
        public byte[] ToArray() => m.ToArray();
    }
}
