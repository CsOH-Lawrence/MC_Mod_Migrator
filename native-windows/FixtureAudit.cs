using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Threading;
using System.Threading.Tasks;

// Calls the shipped engine without changing the user's fixtures or invoking game code.
class FixtureAudit {
  static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
  static object RawEvidence(string file) {
    using (var zip = ZipFile.OpenRead(file)) {
      var metadata = zip.Entries.Where(e => new[] { "fabric.mod.json", "quilt.mod.json", "META-INF/mods.toml", "META-INF/neoforge.mods.toml", "META-INF/jarjar/metadata.json" }.Contains(e.FullName)).Select(e => e.FullName).ToArray();
      var manifest = zip.GetEntry("META-INF/MANIFEST.MF");
      string versions = manifest == null ? "" : String.Join("\n", MigrationCore.ReadEntry(manifest).Split('\n').Where(x => x.StartsWith("Implementation-Version:") || x.StartsWith("FMLModType:") || x.StartsWith("Automatic-Module-Name:")).Select(x => x.Trim()));
      return new { metadata, manifest = versions };
    }
  }
  static async Task<int> Run(string[] args) {
    string folder = Path.GetFullPath(args[0]), output = Path.GetFullPath(args[1]);
    Directory.CreateDirectory(output);
    string version = args.Length > 2 ? args[2] : "", loader = args.Length > 3 ? args[3] : "";
    var mods = MigrationCore.Scan(folder);
    string name = Path.GetFileName(folder);
    var records = new List<object>();
    foreach (var m in mods) {
      object evidence;
      try { evidence = RawEvidence(Path.Combine(folder, m.File)); } catch (Exception ex) { evidence = new { error = ex.Message }; }
      records.Add(new { mod = m, raw = evidence });
    }
    File.WriteAllText(Path.Combine(output, name + "-scan.json"), Json.Serialize(records), new UTF8Encoding(false));
    var duplicate = mods.Where(m => !m.Unknown).GroupBy(m => m.Id).Where(g => g.Count() > 1).Select(g => new { id = g.Key, files = g.Select(m => m.File).ToArray() }).ToArray();
    var blocked = MigrationCore.Blocked(mods.Where(m => !m.Unknown).ToList(), new List<ModInfo>());
    File.WriteAllText(Path.Combine(output, name + "-dependency-selfcheck.json"), Json.Serialize(blocked), new UTF8Encoding(false));
    Console.WriteLine(Json.Serialize(new { folder, count = mods.Count, recognized = mods.Count(m => !m.Unknown), unknown = mods.Where(m => m.Unknown).Select(m => new { m.File, error = m.Version }), loaders = mods.GroupBy(m => m.Loader).Select(g => new { loader = g.Key, count = g.Count() }), locked = mods.Where(m => m.Locked).Select(m => m.Id), duplicate, dependencySelfcheckBlocked = blocked.Count }));
    if (version.Length == 0) return 0;
    var queryMods = mods;
    // Optional prior JSONL narrows online regression to failures or corrected IDs.
    if (args.Length > 4 && File.Exists(args[4])) {
      var prior = File.ReadLines(args[4]).Where(line => line.Trim().Length > 0).Select(MigrationCore.Obj)
        .ToDictionary(row => MigrationCore.Str(row, "File"));
      queryMods = mods.Where(m => !prior.ContainsKey(m.File) || MigrationCore.Str(prior[m.File], "status") == "unrecognized"
        || MigrationCore.Str(prior[m.File], "status") == "query-error"
        || MigrationCore.Str(prior[m.File], "Id") != m.Id).ToList();
    }
    string resultFile = Path.Combine(output, name + "-" + version + "-" + loader + ".jsonl");
    using (var writer = new StreamWriter(resultFile, false, new UTF8Encoding(false)))
    using (var core = new MigrationCore()) {
      writer.AutoFlush = true;
      int n = 0;
      foreach (var m in queryMods) {
        Candidate candidate = null; string status = m.Unknown ? "unrecognized" : m.Locked ? "locked" : "missing", error = "";
        var watch = System.Diagnostics.Stopwatch.StartNew();
        if (!m.Unknown && !m.Locked) {
          try { candidate = await core.Find(m, version, loader, false); if (candidate != null) status = "matched"; }
          catch (Exception ex) { status = "query-error"; error = ex.Message; }
        }
        writer.WriteLine(Json.Serialize(new { m.Id, m.Name, m.File, sourceHash = m.Hash, targetVersion = version, targetLoader = loader, status, candidate, error, elapsedMs = watch.ElapsedMilliseconds }));
        Console.WriteLine((++n) + "/" + queryMods.Count + " " + status + " " + m.Id + (error.Length > 0 ? " " + error : ""));
        await Task.Delay(300);
      }
    }
    return 0;
  }
  static int Main(string[] args) {
    Console.OutputEncoding = new UTF8Encoding(false);
    if (args.Length < 2) { Console.Error.WriteLine("FixtureAudit sourceFolder outputFolder [targetVersion loader]"); return 2; }
    try { return Run(args).GetAwaiter().GetResult(); }
    catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
  }
}
