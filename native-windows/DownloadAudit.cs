using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

class DownloadAudit {
  static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
  static async Task<int> Run(string[] args) {
    string output = Path.GetFullPath(args[1]);
    Directory.CreateDirectory(output);
    var requested = new HashSet<string>(args.Skip(2));
    var results = new List<object>();
    using (var core = new MigrationCore()) foreach (string line in File.ReadLines(args[0])) {
      var row = MigrationCore.Obj(line); string id = MigrationCore.Str(row, "Id");
      if (!requested.Contains(id) || MigrationCore.Str(row, "status") != "matched") continue;
      var candidate = Json.Deserialize<Candidate>(Json.Serialize(MigrationCore.Get(row, "candidate")));
      string file = Path.Combine(output, Guid.NewGuid().ToString("N") + ".jar");
      object result;
      try {
        await core.Download(candidate, file);
        var parsed = MigrationCore.ReadJar(file);
        object mc;
        bool versionOK = !parsed.Requires.TryGetValue("minecraft", out mc) || MigrationCore.Satisfies(MigrationCore.Str(row, "targetVersion"), mc);
        bool loaderOK = parsed.Loader == MigrationCore.Str(row, "targetLoader");
        result = new { id, file, candidate, hashVerified = true, actualId = parsed.Id, actualLoader = parsed.Loader, idCheck = parsed.Provides.ContainsKey(id), loaderCheck = loaderOK, minecraftCheck = versionOK, parsed.Unknown };
      } catch (Exception ex) { result = new { id, file, error = ex.Message }; }
      results.Add(result); Console.WriteLine(Json.Serialize(result));
    }
    var predicates = new[] {
      new { installed = "0.5.13+mc1.20.1", required = ">=0.4.10", expected = true },
      new { installed = "0.4.31+1802ada577", required = ">=0.1.0", expected = true },
      new { installed = "1.13.7+kotlin.2.2.21", required = ">=1.9.2+kotlin.1.8.10", expected = true },
      new { installed = "1.4.112+v230608", required = ">=1.4.91", expected = true },
      new { installed = "0.5.1", required = ">=0.5.11", expected = false }
    }.Select(x => new { x.installed, x.required, x.expected, actual = MigrationCore.Satisfies(x.installed, x.required) }).ToArray();
    File.WriteAllText(Path.Combine(output, "download-checks.json"), Json.Serialize(new { results, predicates }), new UTF8Encoding(false));
    return 0;
  }
  static int Main(string[] args) {
    Console.OutputEncoding = new UTF8Encoding(false);
    try { return Run(args).GetAwaiter().GetResult(); } catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
  }
}
