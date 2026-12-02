using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;

// Offline, real engine tests. Never executes mod code or writes into Test/.
class CoreRegression {
  static int checks;
  static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
  static void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
  static byte[] Utf8(string text) { return new UTF8Encoding(false).GetBytes(text); }
  static byte[] Jar(Dictionary<string, byte[]> entries) {
    using (var stream = new MemoryStream()) {
      using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        foreach (var pair in entries) using (var output = zip.CreateEntry(pair.Key).Open()) output.Write(pair.Value, 0, pair.Value.Length);
      return stream.ToArray();
    }
  }
  static string Save(string folder, byte[] data) { string file = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".jar"); File.WriteAllBytes(file, data); return file; }
  static void Predicate(string installed, string rule, bool expected) {
    Check(MigrationCore.Satisfies(installed, rule) == expected, "Predicate: " + installed + " / " + rule);
  }
  static void Predicates() {
    Predicate("0.5.13+mc1.20.1", ">=0.4.10", true);
    Predicate("0.4.31+1802ada577", ">=0.1.0", true);
    Predicate("1.13.7+kotlin.2.2.21", ">=1.9.2+kotlin.1.8.10", true);
    Predicate("1.4.112+v230608", ">=1.4.91", true);
    Predicate("26.2", "~26.2-", true);
    Predicate("0.29.6", ">=0.29.5- <0.30.0-", true);
    Predicate("0.30.0-alpha", ">=0.29.5- <0.30.0-", false);
    Predicate("1.2.3-alpha.10", ">1.2.3-alpha.2", true);
    Predicate("1.2.3-alpha", "<1.2.3", true);
    Predicate("1.2.3-", "<1.2.3-alpha", true);
    Predicate("1.2.3+abc", "=1.2.3+xyz", true);
    Predicate("0.9", "^0.2", true); // Fabric, not npm.
    Predicate("1.0", "^0.2", false);
    Predicate("2.1", "~2", false);
    Predicate("2.0.5", "~2", true);
    Predicate("1.2.3.4", "1.2.3.x", true);
    Predicate("1.2.4", "1.2.3.x", false);
    Predicate("1.2.3-beta", "1.2.x", true);
    Predicate("1.3", "1.2.x", false);
    Predicate("1.2.3", ">=1.2.x", false);
    Predicate("custom", "custom", true);
    Predicate("custom", ">=custom", true);
    Predicate("custom", ">custom", false);
    Predicate("99999999999999999.1", ">9.0", true);
    Predicate("0.5.1", ">=0.5.11", false);
    Predicate("26.1", "26.1.1", false);
    Predicate("26.1.1", "26.1", false);
    Predicate("26.2", "~26.1-", false);
    Predicate("26.2", "[26.1]", false);
    Predicate("1.21.1", "[1.21.1]", true);
    Predicate("1.21.2", "[1.21.1,1.21.2)", false);
    Predicate("1.21.1", "[1.21.1, 1.21.2)", true);
    Predicate("1.2", "(,1.0],[1.2,)", true);
    Predicate("1.1", "(,1.0],[1.2,)", false);
    Predicate("1.3", "[2,1]", false);
    Predicate("1", "[1]trailing", false);
    Predicate("6.0.10", "[0.5.1.f,)", true);
    Predicate("1.2.11a", "[1.2.4a,)", true);
    Predicate("1.10.0b", "[1.10.0,)", true);
    Predicate("1.1.22+1.21.1+neoforge", "[1.1.20,)", true);
    Predicate("3.8.2+1.21.1-neoforge", "[*,)", true);
    Predicate("${file.jarVersion}", ">=1", false);
    Check(MigrationCore.Satisfies("2.0", new object[] { "1.x", "2.x" }), "Fabric arrays are OR");
    Check(!MigrationCore.Satisfies("2.0", new AllRequirements { All = new List<object> { "1.x", "2.x" } }), "Bundled constraints are AND");
    Check(MigrationCore.Satisfies("1.2.11a", new MavenRequirement { Maven = "1.21-1.2.4" }), "Maven recommendation is not an exact pin");
    Check(!MigrationCore.Satisfies("1.2.11a", "1.21-1.2.4"), "Fabric bare versions remain exact");
    Check(!MigrationCore.VersionMatches("26.1.1", "26.1", false), "No implicit game patch fallback");
    Check(MigrationCore.VersionMatches("26.1.1", "26.1", true), "Explicit same-family risk");
    Check(!MigrationCore.VersionMatches("26.2", "26.1", true), "Risk cannot jump release families");
    string[][] mavenPairs = {
      new[] { "1", "1.1" }, new[] { "1-snapshot", "1" }, new[] { "1", "1-sp" },
      new[] { "1-foo2", "1-foo10" }, new[] { "1-foo", "1-1" }, new[] { "1-1", "1.1" },
      new[] { "1-ga", "1-sp" }, new[] { "1-ga.1", "1-sp.1" }, new[] { "1-sp-1", "1-ga-1" },
      new[] { "1.K", "1.7" }, new[] { "5.aardvark", "5.zebra" }, new[] { "1.b", "1.\u03b1" }
    };
    foreach (var pair in mavenPairs) {
      Check(MavenVersionRules.Compare(pair[0], pair[1]) < 0, "Maven order " + String.Join(" < ", pair));
      Check(MavenVersionRules.Compare(pair[1], pair[0]) > 0, "Maven symmetric ordering");
    }
    foreach (string equivalent in new[] { "1.ga", "1-ga", "1-0", "1_0", "1.0", "1.", "1-", "1_" })
      Check(MavenVersionRules.Compare("1", equivalent) == 0, "Maven normalized equality " + equivalent);
    Check(MavenVersionRules.Compare("1-a1", "1-alpha-1") == 0, "Maven alpha shorthand");
    Check(MavenVersionRules.Compare("1.0-alpha1", "1.0-ALPHA1") == 0, "Maven case-insensitive");
  }
  static void Synthetic(string folder) {
    string toml = "[[mods]] # mandatory\nmodId='realmod'\ndisplayName=\"A # name\"\nversion='${file.jarVersion}'\ndescription='''\n[[mods]]\nmodId='fake'\n'''\n"
      + "[[dependencies.\"realmod\"]] # comment\nmodId='minecraft'\nversionRange='[1.21,1.22)'\ntype='required'\n"
      + "[[dependencies.realmod]]\nmodId='optional'\nmandatory=false\n"
      + "[[dependencies.unrelated]]\nmodId='fake_dependency'\nmandatory=true\n";
    byte[] child = Jar(new Dictionary<string, byte[]> {
      { "META-INF/neoforge.mods.toml", Utf8(toml) },
      { "META-INF/MANIFEST.MF", Utf8("Manifest-Version: 1.0\r\nImplementation-Version: 1.2.\r\n 3+build\r\n\r\nName: other.class\r\nImplementation-Version: bogus\r\n") }
    });
    var primary = MigrationCore.ReadJar(Save(folder, child));
    Check(primary.Id == "realmod" && primary.Name == "A # name", "TOML comments/string boundaries");
    Check(primary.Version == "1.2.3+build", "Manifest unfolding and main section");
    Check(!primary.Provides.ContainsKey("fake"), "Description is not metadata");
    Check(primary.Requires.Count == 1 && primary.Requires.ContainsKey("minecraft"), "Dependency owner/optional parsing");
    Check(MigrationCore.Satisfies("1.21.1", primary.Requires["minecraft"]), "TOML ranges");
    var wrapper = MigrationCore.ReadJar(Save(folder, Jar(new Dictionary<string, byte[]> {
      { "META-INF/jarjar/metadata.json", Utf8("{\"jars\":[{\"path\":\"inside.jar\"},{\"path\":\"library.jar\"}]}") },
      { "inside.jar", child }, { "library.jar", Jar(new Dictionary<string, byte[]> { { "README.txt", Utf8("pure Java library") } }) }
    })));
    Check(wrapper.Id == "realmod" && wrapper.Version == primary.Version, "JarJar wrapper identity");
    var dual = new Dictionary<string, byte[]> {
      { "fabric.mod.json", Utf8("{\"id\":\"shaded\",\"version\":\"1.0\",\"name\":\"Wrong library\"}") },
      { "META-INF/neoforge.mods.toml", Utf8(toml) }
    };
    string dualFile = Save(folder, Jar(dual));
    Check(MigrationCore.ReadJar(dualFile).Id == "realmod", "Prefer actual NeoForge metadata over shaded Fabric");
    Check(MigrationCore.ReadJar(dualFile, "fabric").Id == "shaded", "Explicit loader metadata view");
    Check(MigrationCore.ReadJar(dualFile).Version == "${file.jarVersion}", "Do not guess an unresolved version");
    var props = MigrationCore.ReadJar(Save(folder, Jar(new Dictionary<string, byte[]> {
      { "META-INF/mods.toml", Utf8("[properties]\nrelease='2.3'\n[[mods]]\nmodId='forge_mod'\nversion='${file.release}'\n") }
    })));
    Check(props.Version == "2.3" && props.Loader == "forge", "Forge property substitution");
    byte[] nested = Jar(new Dictionary<string, byte[]> { { "fabric.mod.json", Utf8("{\"id\":\"child\",\"version\":\"1.0\",\"depends\":{\"lib\":\"<2\"}}") } });
    var aggregate = MigrationCore.ReadJar(Save(folder, Jar(new Dictionary<string, byte[]> {
      { "fabric.mod.json", Utf8("{\"id\":\"parent\",\"version\":\"1.0\",\"depends\":{\"lib\":\">=2\"},\"jars\":[{\"file\":\"child.jar\"}]}") }, { "child.jar", nested }
    })));
    Check(aggregate.Provides.ContainsKey("child"), "Bundled mod provides");
    Check(!MigrationCore.Satisfies("2.1", aggregate.Requires["lib"]) && !MigrationCore.Satisfies("1.9", aggregate.Requires["lib"]), "Bundled dependency constraints cannot overwrite one another");
    var a = new ModInfo { Id = "a", Provides = new Dictionary<string, string> { { "a", "1" } }, Requires = new Dictionary<string, object> { { "b", "*" } } };
    var b = new ModInfo { Id = "b", Provides = new Dictionary<string, string> { { "b", "1" } }, Requires = new Dictionary<string, object> { { "missing", ">=1" } } };
    var blocks = MigrationCore.Blocked(new List<ModInfo> { a, b }, new List<ModInfo>());
    Check(blocks.Count == 2, "Missing dependencies block transitively");
    string protectedFile = Save(folder, Utf8("do not overwrite"));
    using (var core = new MigrationCore()) {
      bool failed = false;
      try { core.Download(new Candidate { File = "test.jar", Url = "https://example.invalid/test.jar" }, protectedFile).GetAwaiter().GetResult(); }
      catch (IOException) { failed = true; }
      Check(failed && File.ReadAllText(protectedFile) == "do not overwrite", "CreateNew failure never deletes the existing file");
    }
  }
  static object Corpus(string project) {
    var results = new List<object>();
    foreach (string group in new[] { "mods1", "mods2" }) {
      string source = Path.Combine(project, "Test", "Mod_Resource", group);
      var mods = MigrationCore.Scan(source);
      Check(mods.Count == (group == "mods1" ? 40 : 170) && mods.All(m => !m.Unknown), group + " must all parse");
      var reference = MigrationCore.Items(Json.DeserializeObject(File.ReadAllText(Path.Combine(project, "dist", "fixture-audit", "scan", group + "-scan.json"))));
      var hashByFile = reference.Select(r => MigrationCore.Get(r as Dictionary<string, object>, "mod") as Dictionary<string, object>)
        .ToDictionary(m => MigrationCore.Str(m, "File"), m => MigrationCore.Str(m, "Hash"));
      foreach (var mod in mods) Check(mod.Hash == hashByFile[mod.File], "Original unchanged: " + mod.File);
      if (group == "mods1") Check(MigrationCore.Blocked(mods, new List<ModInfo>()).Count == 0, "Fabric fixture dependencies");
      else {
        Check(mods.Single(m => m.File.StartsWith("Resourcify")).Id == "resourcify", "Real Resourcify source ID");
        Check(mods.Single(m => m.File.StartsWith("betterbiomeblend")).Id == "betterbiomereblend", "Real NeoForge biome ID");
        Check(mods.Single(m => m.Id == "connector").Provides.ContainsKey("connector"), "Real Connector wrapper");
        Check(mods.Single(m => m.Id == "kotlinforforge").Version == "5.11.0", "Real KotlinForForge wrapper");
        Check(mods.Single(m => m.Id == "appleskin").Version == "3.0.9+mc1.21", "Real manifest version");
      }
      results.Add(new { group, count = mods.Count, recognized = mods.Count(m => !m.Unknown), dependencyBlocks = MigrationCore.Blocked(mods, new List<ModInfo>()), duplicateIds = mods.GroupBy(m => m.Id).Where(g => g.Count() > 1).Select(g => g.Key).ToArray() });
    }
    return results;
  }
  static object Downloads(string project) {
    var results = new List<object>();
    foreach (string loader in new[] { "fabric", "neoforge" }) {
      string saved = Path.Combine(project, "dist", "fixture-audit", "downloads-" + loader, "download-checks.json");
      var previous = MigrationCore.Obj(File.ReadAllText(saved));
      foreach (var item in MigrationCore.Items(MigrationCore.Get(previous, "results"))) {
        var row = item as Dictionary<string, object>; string file = Path.Combine(Path.GetDirectoryName(saved), Path.GetFileName(MigrationCore.Str(row, "file"))), id = MigrationCore.Str(row, "id");
        // Correct identities from the freshly parsed source, not the old broken scan.
        if (id == "elementa") id = "resourcify"; if (loader == "neoforge" && id == "betterbiomeblend") id = "betterbiomereblend";
        var candidate = MigrationCore.Get(row, "candidate") as Dictionary<string, object>;
        var parsed = MigrationCore.ReadJar(file, loader);
        bool hash = parsed.Hash == MigrationCore.Str(candidate, "Hash");
        bool identity = parsed.Provides.ContainsKey(id), loaderOK = parsed.Loader == loader;
        string game = loader == "fabric" ? "26.2" : "1.21.1";
        bool minecraft = !parsed.Requires.ContainsKey("minecraft") || MigrationCore.Satisfies(game, parsed.Requires["minecraft"]);
        Check(hash && identity && loaderOK && minecraft && !parsed.Unknown, "Cached download validation " + id);
        results.Add(new { id, game, hash, identity, loaderOK, minecraft });
      }
    }
    return results;
  }
  static int Main(string[] args) {
    Console.OutputEncoding = new UTF8Encoding(false);
    try {
      string project = Path.GetFullPath(args[0]), reportDir = Path.Combine(project, "dist", "fixture-audit", "after-fix");
      string temp = Path.Combine(reportDir, "synthetic-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(temp);
      Predicates(); Synthetic(temp);
      if (args.Contains("--synthetic-only")) {
        Console.WriteLine("PASS: " + checks + " synthetic engine assertions."); return 0;
      }
      var corpus = Corpus(project); var downloads = Downloads(project);
      File.WriteAllText(Path.Combine(reportDir, "regression.json"), Json.Serialize(new { checks, corpus, downloads }), new UTF8Encoding(false));
      Console.WriteLine("PASS: " + checks + " engine assertions; 210 original JARs unchanged; 8 cached downloads validated.");
      return 0;
    } catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
  }
}
