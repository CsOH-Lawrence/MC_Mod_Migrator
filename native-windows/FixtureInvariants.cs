using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Web.Script.Serialization;
class FixtureInvariants {
  static int Main(string[] args) {
    var json = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
    string output = Path.GetFullPath(args[1]);
    string temporary = Path.Combine(output, "rename-probe-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(temporary);
    int verified = 0; var changes = new List<string>(); var renamed = new List<object>();
    foreach (string group in new[] { "mods1", "mods2" }) {
      string folder = Path.Combine(Path.GetFullPath(args[0]), group);
      var baseline = MigrationCore.Items(json.DeserializeObject(File.ReadAllText(Path.Combine(output, "scan", group + "-scan.json"))));
      foreach (var item in baseline) {
        var m = MigrationCore.Get(item as Dictionary<string, object>, "mod") as Dictionary<string, object>;
        string file = Path.Combine(folder, MigrationCore.Str(m, "File"));
        if (MigrationCore.HashFile(file, "sha512") != MigrationCore.Str(m, "Hash")) changes.Add(file);
        else verified++;
      }
      string sample = Directory.GetFiles(folder, "*.jar").First(f => group == "mods1" ? Path.GetFileName(f).Contains("sodium-fabric") : Path.GetFileName(f).Contains("create-enchantment-industry"));
      var original = MigrationCore.ReadJar(sample);
      string renamedFile = Path.Combine(temporary, group + "-链烘\uE000乱码测试-RENAMED.jar");
      File.Copy(sample, renamedFile, false);
      var after = MigrationCore.ReadJar(renamedFile);
      renamed.Add(new { original = original.File, renamed = after.File, id = after.Id, name = after.Name, sameId = original.Id == after.Id, sameName = original.Name == after.Name, sameHash = original.Hash == after.Hash, sameLoader = original.Loader == after.Loader });
    }
    var report = new { verifiedUnchanged = verified, changed = changes, renamed };
    File.WriteAllText(Path.Combine(output, "source-invariants.json"), json.Serialize(report), new UTF8Encoding(false));
    Console.OutputEncoding = new UTF8Encoding(false); Console.WriteLine(json.Serialize(report));
    return changes.Count > 0 ? 1 : 0;
  }
}
