using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

class ModInfo {
  public string Id = "", Name = "", Version = "", Loader = "unknown", File = "", Hash = "";
  public bool Locked, Unknown;
  public Dictionary<string, object> Requires = new Dictionary<string, object>();
  public Dictionary<string, string> Provides = new Dictionary<string, string>();
}
// Fabric arrays mean OR; requirements collected from several bundled mods mean AND.
class AllRequirements {
  public List<object> All = new List<object>();
}
class MavenRequirement { public string Maven; }
// A bounded metadata reader, not a general TOML implementation. Values are
// lexed first so fake fields inside comments/descriptions never become IDs.
static class ModToml {
  public class Section {
    public string Name;
    public bool Array;
    public Dictionary<string, string> Values = new Dictionary<string, string>();
    public string Get(string key) { string value; return Values.TryGetValue(key, out value) ? value : ""; }
  }
  sealed class Reader {
    readonly string text;
    int pos;
    public Reader(string value) { text = value.TrimStart('\uFEFF'); }
    char Current { get { return pos < text.Length ? text[pos] : '\0'; } }
    bool At(string token) { return pos + token.Length <= text.Length && String.CompareOrdinal(text, pos, token, 0, token.Length) == 0; }
    void Whitespace() {
      while (pos < text.Length) {
        if (Char.IsWhiteSpace(Current)) pos++;
        else if (Current == '#') { while (pos < text.Length && Current != '\n') pos++; }
        else break;
      }
    }
    string Quoted() {
      char quote = Current;
      string triple = new string(quote, 3);
      bool multi = At(triple);
      pos += multi ? 3 : 1;
      if (multi && Current == '\r') pos++;
      if (multi && Current == '\n') pos++;
      var value = new StringBuilder();
      while (pos < text.Length) {
        if (multi ? At(triple) : Current == quote) {
          pos += multi ? 3 : 1;
          if (multi) for (int n = 0; n < 2 && Current == quote; n++, pos++) value.Append(quote);
          return value.ToString();
        }
        char c = text[pos++];
        if (!multi && (c == '\n' || c == '\r')) throw new InvalidDataException("TOML 字符串未闭合");
        if (quote != '"' || c != '\\') { value.Append(c); continue; }
        if (pos == text.Length) break;
        char escaped = text[pos++];
        if (multi && Char.IsWhiteSpace(escaped)) {
          while (pos < text.Length && Char.IsWhiteSpace(Current)) pos++;
        } else if (escaped == 'u' || escaped == 'U') {
          int digits = escaped == 'u' ? 4 : 8;
          if (pos + digits > text.Length) throw new InvalidDataException("TOML Unicode 转义不完整");
          value.Append(Char.ConvertFromUtf32(Convert.ToInt32(text.Substring(pos, digits), 16))); pos += digits;
        } else {
          switch (escaped) {
            case 'n': value.Append('\n'); break; case 'r': value.Append('\r'); break;
            case 't': value.Append('\t'); break; case 'b': value.Append('\b'); break; case 'f': value.Append('\f'); break;
            case '"': value.Append('"'); break; case '\\': value.Append('\\'); break;
            default: throw new InvalidDataException("无法解析 TOML 转义");
          }
        }
      }
      throw new InvalidDataException("TOML 字符串未闭合");
    }
    string Value() {
      if (Current == '"' || Current == '\'') return Quoted();
      var result = new StringBuilder(); int nesting = 0;
      while (pos < text.Length) {
        char c = Current;
        if (nesting == 0 && (c == '\r' || c == '\n' || c == '#')) break;
        if (c == '"' || c == '\'') { result.Append(Quoted()); continue; }
        if (c == '#') { while (pos < text.Length && Current != '\n') pos++; continue; }
        if (c == '[' || c == '{') nesting++;
        if (c == ']' || c == '}') nesting--;
        result.Append(c); pos++;
      }
      if (nesting != 0) throw new InvalidDataException("TOML 集合未闭合");
      return result.ToString().Trim();
    }
    public List<Section> Read() {
      var root = new Section { Name = "" };
      var sections = new List<Section> { root };
      Section active = root;
      while (pos < text.Length) {
        Whitespace(); if (pos >= text.Length) break;
        if (Current == '[') {
          bool array = At("[["); pos += array ? 2 : 1;
          var name = new StringBuilder();
          while (pos < text.Length && Current != ']') {
            if (Current == '"' || Current == '\'') name.Append(Quoted());
            else {
              if (Current == '\n') throw new InvalidDataException("TOML 表头未闭合");
              if (!Char.IsWhiteSpace(Current)) name.Append(Current);
              pos++;
            }
          }
          if (!(array ? At("]]") : At("]"))) throw new InvalidDataException("TOML 表头未闭合");
          pos += array ? 2 : 1;
          active = new Section { Name = name.ToString(), Array = array }; sections.Add(active);
        } else {
          var key = new StringBuilder();
          while (pos < text.Length && Current != '=') {
            if (Current == '"' || Current == '\'') key.Append(Quoted());
            else {
              if (Current == '\n' || Current == '#') throw new InvalidDataException("TOML 属性无等号");
              if (!Char.IsWhiteSpace(Current)) key.Append(Current);
              pos++;
            }
          }
          if (Current != '=') throw new InvalidDataException("TOML 属性无等号");
          pos++; while (Current == ' ' || Current == '\t') pos++;
          active.Values[key.ToString()] = Value();
        }
        while (Current == ' ' || Current == '\t' || Current == '\r') pos++;
        if (Current != '#' && Current != '\n' && Current != '\0') throw new InvalidDataException("TOML 属性后存在多余字符");
      }
      return sections;
    }
  }
  public static List<Section> Read(string text) { return new Reader(text).Read(); }
}
static class ModVersionRules {
  sealed class Version {
    public string[] Numbers;
    public string Pre;
    public static Version Parse(string text) {
      // Fabric permits arbitrary component counts and an empty prerelease.
      var m = Regex.Match(text ?? "", @"^(\d+(?:\.\d+)*)(?:-([0-9A-Za-z.-]*))?(?:\+([0-9A-Za-z.-]+))?$");
      return m.Success ? new Version { Numbers = m.Groups[1].Value.Split('.'), Pre = m.Groups[2].Success ? m.Groups[2].Value : null } : null;
    }
    public string Number(int index) { return index < Numbers.Length ? Numbers[index] : "0"; }
  }
  // String arithmetic also avoids overflow on untrusted version components.
  static int NumberCompare(string a, string b) {
    a = a.TrimStart('0'); b = b.TrimStart('0');
    return a.Length != b.Length ? a.Length.CompareTo(b.Length) : String.CompareOrdinal(a, b);
  }
  static int Compare(Version a, Version b) {
    for (int i = 0; i < Math.Max(a.Numbers.Length, b.Numbers.Length); i++) {
      int cmp = NumberCompare(a.Number(i), b.Number(i)); if (cmp != 0) return cmp;
    }
    if (a.Pre == b.Pre) return 0;
    if (a.Pre == null || b.Pre == null) return a.Pre == null ? 1 : -1;
    if (a.Pre.Length == 0 || b.Pre.Length == 0) return a.Pre.Length == 0 ? -1 : 1;
    string[] aa = a.Pre.Split('.'), bb = b.Pre.Split('.');
    for (int i = 0; i < Math.Min(aa.Length, bb.Length); i++) {
      bool an = Regex.IsMatch(aa[i], @"^\d+$"), bn = Regex.IsMatch(bb[i], @"^\d+$");
      int cmp = an && bn ? NumberCompare(aa[i], bb[i]) : an != bn ? (an ? -1 : 1) : String.CompareOrdinal(aa[i], bb[i]);
      if (cmp != 0) return cmp;
    }
    return aa.Length.CompareTo(bb.Length);
  }
  public static bool Test(string installed, string expression) {
    string rule = (expression ?? "").Trim(); installed = (installed ?? "").Trim();
    if (rule == "" || rule == "*") return true;
    if (installed.Length == 0 || installed.Contains("${")) return false;
    if (rule.Contains("||")) return rule.Split(new[] { "||" }, StringSplitOptions.None).Any(r => r.Trim().Length > 0 && Test(installed, r));
    var actual = Version.Parse(installed);
    // Bracket notation is Maven, not Fabric SemVer.
    if (rule.StartsWith("[") || rule.StartsWith("(")) {
      return MavenVersionRules.Test(installed, rule);
    }
    foreach (string part in Regex.Split(rule, @"\s+")) {
      if (part == "*") continue;
      var term = Regex.Match(part, @"^(>=|<=|>|<|=|~|\^)?(.+)$");
      if (!term.Success) return false;
      string op = term.Groups[1].Value, required = term.Groups[2].Value;
      var wildcard = Regex.Match(required, @"^(\d+(?:\.\d+)*)(?:\.(?:x|X|\*))+(\+[0-9A-Za-z.-]+)?$");
      if (wildcard.Success) {
        if (actual == null || (op != "" && op != "=")) return false;
        string[] prefix = wildcard.Groups[1].Value.Split('.');
        for (int i = 0; i < prefix.Length; i++) if (NumberCompare(actual.Number(i), prefix[i]) != 0) return false;
        continue;
      }
      var expected = Version.Parse(required);
      if (actual == null || expected == null) {
        // Fabric treats non-semver inclusive predicates as exact strings.
        if (op == ">" || op == "<" || installed != required) return false;
        continue;
      }
      int cmp = Compare(actual, expected);
      if (op == "~" || op == "^") {
        // Fabric caret preserves MAJOR even when major is zero (not npm caret).
        if (cmp < 0 || NumberCompare(actual.Number(0), expected.Number(0)) != 0
          || (op == "~" && NumberCompare(actual.Number(1), expected.Number(1)) != 0)) return false;
      } else if (!(op == ">=" ? cmp >= 0 : op == "<=" ? cmp <= 0 : op == ">" ? cmp > 0 : op == "<" ? cmp < 0 : cmp == 0)) return false;
    }
    return true;
  }
}
// Maven ordering is deliberately separate: + is NOT ignored, and bare versions
// are recommendations, unlike Fabric's exact bare-version predicates.
static class MavenVersionRules {
  sealed class Token {
    public string Value;
    public char Separator;
    public bool Numeric { get { return Regex.IsMatch(Value, @"^[0-9]+$"); } }
  }
  static string Qualifier(string value) {
    if (value == "ga" || value == "final" || value == "release") return "";
    return value == "cr" ? "rc" : value;
  }
  static bool Empty(Token t) { return t.Numeric ? t.Value.Trim('0').Length == 0 : Qualifier(t.Value) == ""; }
  static void Trim(List<Token> tokens) { while (tokens.Count > 0 && Empty(tokens[tokens.Count - 1])) tokens.RemoveAt(tokens.Count - 1); }
  static List<Token> Tokens(string value) {
    value = value.ToLowerInvariant();
    var result = new List<Token>(); int start = 0; char separator = '.';
    for (int i = 0; i <= value.Length; i++) {
      bool end = i == value.Length, delim = !end && (value[i] == '.' || value[i] == '-' || value[i] == '_');
      bool transition = !end && !delim && i > start && Char.IsDigit(value[i]) != Char.IsDigit(value[i - 1]);
      if (!end && !delim && !transition) continue;
      string part = value.Substring(start, i - start);
      if (part.Length == 0) part = "0";
      if (transition && Char.IsDigit(value[i])) {
        if (part == "a") part = "alpha"; else if (part == "b") part = "beta"; else if (part == "m") part = "milestone";
      }
      if (separator == '-') Trim(result);
      result.Add(new Token { Value = Qualifier(part), Separator = separator });
      if (end) break;
      separator = transition || value[i] != '.' ? '-' : '.';
      start = transition ? i : i + 1;
    }
    Trim(result); return result;
  }
  static int CompareQualifier(string a, string b) {
    string[] known = { "alpha", "beta", "milestone", "rc", "snapshot", "", "sp" };
    int ai = Array.IndexOf(known, a), bi = Array.IndexOf(known, b);
    if (ai < 0 && bi < 0) return String.CompareOrdinal(a, b);
    return (ai < 0 ? known.Length : ai).CompareTo(bi < 0 ? known.Length : bi);
  }
  public static int Compare(string a, string b) {
    var aa = Tokens(a); var bb = Tokens(b);
    for (int i = 0; i < Math.Max(aa.Count, bb.Count); i++) {
      var x = i < aa.Count ? aa[i] : null; var y = i < bb.Count ? bb[i] : null;
      // Missing parts use the other part's type so 1 == 1.0 == 1-ga.
      if (x == null) x = new Token { Value = y.Numeric ? "0" : "", Separator = y.Separator };
      if (y == null) y = new Token { Value = x.Numeric ? "0" : "", Separator = x.Separator };
      int cmp;
      if (x.Numeric && y.Numeric) {
        if (x.Separator != y.Separator) cmp = x.Separator == '.' ? 1 : -1;
        else {
          string xn = x.Value.TrimStart('0'), yn = y.Value.TrimStart('0');
          cmp = xn.Length == yn.Length ? String.CompareOrdinal(xn, yn) : xn.Length.CompareTo(yn.Length);
        }
      } else if (x.Numeric != y.Numeric) cmp = x.Numeric ? 1 : -1;
      else cmp = CompareQualifier(x.Value, y.Value);
      if (cmp != 0) return cmp;
    }
    return 0;
  }
  public static bool Test(string installed, string expression) {
    string rule = Regex.Replace(expression ?? "", @"\s+", "");
    if (String.IsNullOrWhiteSpace(installed) || installed.Contains("${") || rule.Contains("${")) return false;
    if (rule == "") return true;
    if (!rule.StartsWith("[") && !rule.StartsWith("(")) return !Regex.IsMatch(rule, @"[\[\](),<>|]");
    var ranges = Regex.Matches(rule, @"[\[(][^\[\]()]*[\])]");
    if (ranges.Count == 0 || String.Join(",", ranges.Cast<Match>().Select(m => m.Value)) != rule) return false;
    bool matches = false; string previousHigh = null;
    foreach (Match range in ranges) {
      string r = range.Value; bool lowInclusive = r[0] == '[', highInclusive = r[r.Length - 1] == ']';
      string[] bounds = r.Substring(1, r.Length - 2).Split(',');
      if (bounds.Length == 1) {
        if (!lowInclusive || !highInclusive || bounds[0].Length == 0) return false;
        bounds = new[] { bounds[0], bounds[0] };
      }
      if (bounds.Length != 2) return false;
      string low = bounds[0], high = bounds[1];
      if (low.Length > 0 && high.Length > 0) {
        int order = Compare(low, high);
        if (order > 0 || (order == 0 && (!lowInclusive || !highInclusive))) return false;
      }
      if (previousHigh != null && (low.Length == 0 || Compare(low, previousHigh) < 0)) return false;
      previousHigh = high.Length == 0 ? null : high;
      int lc = low.Length == 0 ? 1 : Compare(installed, low), hc = high.Length == 0 ? -1 : Compare(installed, high);
      matches |= (lc > 0 || lc == 0 && lowInclusive) && (hc < 0 || hc == 0 && highInclusive);
    }
    return matches;
  }
}
class Candidate {
  public string Url, File, Version, Project, Hash, HashAlgorithm;
  public bool Risk;
}
class MigrationCore : IDisposable {
  readonly HttpClient http = new HttpClient();
  public MigrationCore() {
    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
    http.DefaultRequestHeaders.UserAgent.ParseAdd("MC-Mod-Migrator/0.2");
    http.Timeout = TimeSpan.FromSeconds(90);
  }
  public void Dispose() { http.Dispose(); }
  public static Dictionary<string, object> Obj(string s) { return new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 }.DeserializeObject(s) as Dictionary<string, object>; }
  public static object Get(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) ? v : null; }
  public static string Str(Dictionary<string, object> d, string k) { return Convert.ToString(Get(d, k)) ?? ""; }
  public static List<object> Items(object o) { var seq = o as IEnumerable; return seq == null || o is string ? new List<object>() : seq.Cast<object>().ToList(); }
  public static string Clean(string s) { return Regex.Replace((s ?? "").ToLowerInvariant(), "[^a-z0-9]", ""); }
  public static bool Runtime(string id) { return new[] { "minecraft", "java", "fabricloader", "fabric-loader", "forge", "neoforge", "quilt_loader", "quilt-loader" }.Contains(id); }
  public static string HashFile(string file, string algorithm) {
    using (var stream = File.OpenRead(file))
    using (HashAlgorithm hash = algorithm == "sha1" ? (HashAlgorithm)SHA1.Create() : SHA512.Create())
      return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
  }
  public static bool SafeFilename(string name) {
    return !String.IsNullOrWhiteSpace(name) && name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
      && name.IndexOfAny(new[] { '/', '\\', ':', '\0' }) < 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
      && name == Path.GetFileName(name);
  }
  public static bool SamePath(string a, string b) {
    return String.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
  }
  public static string ReadEntry(ZipArchiveEntry entry) {
    if (entry.Length > 4 * 1024 * 1024) throw new InvalidDataException("模组元数据过大");
    using (var reader = new StreamReader(entry.Open(), Encoding.UTF8)) return reader.ReadToEnd();
  }
  static void Require(ModInfo mod, string id, object rule) {
    if (String.IsNullOrEmpty(id)) return;
    object previous;
    if (!mod.Requires.TryGetValue(id, out previous)) { mod.Requires[id] = rule; return; }
    var all = previous as AllRequirements;
    if (all == null) { all = new AllRequirements(); all.All.Add(previous); mod.Requires[id] = all; }
    all.All.Add(rule);
  }
  public static ModInfo ReadJar(string file, string preferredLoader = null) {
    ModInfo result;
    using (var zip = ZipFile.OpenRead(file)) result = ReadMetadata(zip, 0, preferredLoader, new ArchiveBudget());
    result.File = Path.GetFileName(file);
    if (String.IsNullOrEmpty(result.Id)) { result.Name = result.File; result.Unknown = true; }
    if (String.IsNullOrEmpty(result.Name)) result.Name = result.Id;
    result.Hash = HashFile(file, "sha512");
    // Fabric API is a dependency library, not a loader. Kept locked by user preference.
    result.Locked = Runtime(result.Id) || result.Id == "fabric-api"
      || Regex.IsMatch(result.File, @"^(fabric-loader|fabric-api-|forge-|neoforge-|quilt-loader)", RegexOptions.IgnoreCase);
    return result;
  }
  class ArchiveBudget { public long Bytes; public int Count; }
  static Dictionary<string, string> Manifest(ZipArchive zip) {
    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    var entry = zip.GetEntry("META-INF/MANIFEST.MF");
    if (entry == null) return result;
    // Only main attributes describe this JAR, not later per-entry sections.
    string text = Regex.Replace(ReadEntry(entry), @"\r?\n ", "");
    foreach (string line in text.Replace("\r", "").Split('\n')) {
      if (line.Length == 0) break;
      int colon = line.IndexOf(':');
      if (colon > 0) result[line.Substring(0, colon)] = line.Substring(colon + 1).Trim();
    }
    return result;
  }
  static string ResolveVersion(string value, Dictionary<string, string> properties) {
    return Regex.Replace(value, @"\$\{file\.([^}]+)\}", match => {
      string replacement;
      return properties.TryGetValue(match.Groups[1].Value, out replacement) && replacement.Length > 0 ? replacement : match.Value;
    });
  }
  static ModInfo ReadMetadata(ZipArchive zip, int depth, string preferredLoader, ArchiveBudget budget) {
    var m = new ModInfo();
    var fabric = zip.GetEntry("fabric.mod.json");
    var quilt = zip.GetEntry("quilt.mod.json");
    var neo = zip.GetEntry("META-INF/neoforge.mods.toml");
    var forge = zip.GetEntry("META-INF/mods.toml");
    // A shaded Fabric library can coexist with the actual NeoForge mod.
    // For a downloaded multi-loader JAR, select the target loader's metadata.
    var toml = neo ?? forge;
    if ((preferredLoader == "fabric" && fabric != null) || (preferredLoader == "quilt" && (quilt != null || fabric != null))) toml = null;
    else if (preferredLoader == "forge" && forge != null) toml = forge;
    if (preferredLoader == "quilt" && quilt != null) fabric = null;
    var bundled = new List<string>();
    if (toml == null && (fabric != null || quilt != null)) {
      var d = Obj(ReadEntry(fabric ?? quilt));
      if (fabric == null) d = Get(d, "quilt_loader") as Dictionary<string, object>;
      m.Id = Str(d, "id"); m.Version = Str(d, "version");
      m.Name = fabric != null ? Str(d, "name") : Str(Get(d, "metadata") as Dictionary<string, object>, "name");
      m.Loader = fabric != null ? "fabric" : "quilt";
      if (fabric != null) {
        foreach (var dep in Get(d, "depends") as Dictionary<string, object> ?? new Dictionary<string, object>()) Require(m, dep.Key, dep.Value);
        foreach (var id in Items(Get(d, "provides"))) m.Provides[Convert.ToString(id)] = m.Version;
        foreach (var jar in Items(Get(d, "jars"))) bundled.Add(Str(jar as Dictionary<string, object>, "file"));
      } else {
        foreach (var item in Items(Get(d, "depends"))) {
          var dep = item as Dictionary<string, object>;
          if (dep == null) throw new InvalidDataException("暂不支持此 Quilt 依赖表达式");
          if (Get(dep, "optional") is bool && (bool)Get(dep, "optional")) continue;
          if (String.IsNullOrEmpty(Str(dep, "id")) || Get(dep, "unless") != null)
            throw new InvalidDataException("暂不支持 Quilt 条件依赖");
          Require(m, Str(dep, "id"), Get(dep, "versions") ?? "*");
        }
        foreach (var item in Items(Get(d, "provides"))) {
          var p = item as Dictionary<string, object>;
          string id = p == null ? Convert.ToString(item) : Str(p, "id");
          m.Provides[id] = p == null ? m.Version : Str(p, "version");
        }
        foreach (var jar in Items(Get(d, "jars"))) bundled.Add(Convert.ToString(jar));
      }
    } else if (toml != null) {
        var sections = ModToml.Read(ReadEntry(toml));
        var properties = new Dictionary<string, string>();
        string jarVersion;
        if (Manifest(zip).TryGetValue("Implementation-Version", out jarVersion)) properties["jarVersion"] = jarVersion;
        foreach (var section in sections.Where(s => s.Name == "properties")) foreach (var pair in section.Values) properties[pair.Key] = pair.Value;
        m.Loader = toml.FullName.Contains("neoforge") ? "neoforge" : "forge";
        foreach (var section in sections.Where(s => s.Name == "mods" && s.Array)) {
          string id = section.Get("modId"), version = ResolveVersion(section.Get("version"), properties);
          if (String.IsNullOrEmpty(m.Id)) { m.Id = id; m.Version = version; m.Name = section.Get("displayName"); }
          if (id.Length > 0) m.Provides[id] = version;
        }
        foreach (var section in sections.Where(s => s.Name.StartsWith("dependencies.") && s.Array)) {
          if (!m.Provides.ContainsKey(section.Name.Substring("dependencies.".Length))) continue;
          string type = section.Get("type"), id = section.Get("modId");
          if (section.Get("mandatory") == "false" || (type.Length > 0 && type != "required")) continue;
          Require(m, id, new MavenRequirement { Maven = ResolveVersion(section.Get("versionRange"), properties) });
        }
    }
    // JarJar also wraps library mods with no metadata at the outermost level.
    var jarjar = zip.GetEntry("META-INF/jarjar/metadata.json");
    if (jarjar != null && (toml != null || (fabric == null && quilt == null))) {
      foreach (var jar in Items(Get(Obj(ReadEntry(jarjar)), "jars"))) bundled.Add(Str(jar as Dictionary<string, object>, "path"));
    }
    if (m.Id.Length > 0) m.Provides[m.Id] = m.Version;
    var children = new List<ModInfo>();
    if (depth >= 8 && bundled.Count > 0) throw new InvalidDataException("内嵌 JAR 层级过深");
    foreach (string name in bundled.Where(x => !String.IsNullOrWhiteSpace(x)).Distinct()) {
      var entry = zip.GetEntry(name);
      if (entry == null || entry.Length > 64 * 1024 * 1024) throw new InvalidDataException("无效的内嵌 JAR：" + name);
      budget.Bytes += entry.Length;
      if (++budget.Count > 1024 || budget.Bytes > 256L * 1024 * 1024) throw new InvalidDataException("内嵌 JAR 超出安全解析上限");
      using (var buffer = new MemoryStream()) {
        using (var input = entry.Open()) input.CopyTo(buffer);
        buffer.Position = 0;
        using (var nested = new ZipArchive(buffer, ZipArchiveMode.Read)) {
          var child = ReadMetadata(nested, depth + 1, preferredLoader ?? (m.Loader == "unknown" ? null : m.Loader), budget);
          if (child.Id.Length > 0) children.Add(child);
          foreach (var pair in child.Provides) if (!m.Provides.ContainsKey(pair.Key)) m.Provides[pair.Key] = pair.Value;
          foreach (var pair in child.Requires) Require(m, pair.Key, pair.Value);
        }
      }
    }
    // Do not guess the identity of an arbitrary multi-mod wrapper.
    if (m.Id.Length == 0 && children.Select(c => c.Id).Distinct().Count() == 1) {
      var child = children[0]; m.Id = child.Id; m.Name = child.Name; m.Version = child.Version; m.Loader = child.Loader;
    }
    return m;
  }
  public static List<ModInfo> Scan(string folder, string preferredLoader = null) {
    var result = new List<ModInfo>();
    foreach (string file in Directory.EnumerateFiles(folder).Where(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))) {
      try { result.Add(ReadJar(file, preferredLoader)); }
      catch (Exception ex) { result.Add(new ModInfo { Name = Path.GetFileName(file), File = Path.GetFileName(file), Unknown = true, Version = ex.Message }); }
    }
    return result.OrderBy(m => m.Name).ToList();
  }
  public static bool ExactProject(Dictionary<string, object> hit, ModInfo mod) {
    var keys = new[] { Clean(mod.Id), Clean(mod.Name) }.Where(x => x.Length > 0);
    return new[] { Clean(Str(hit, "slug")), Clean(Str(hit, "title")) }.Any(x => keys.Contains(x));
  }
  public static bool VersionMatches(string available, string requested, bool risk) {
    if (available == requested) return true;
    // Never silently substitute a different Minecraft version. Opt-in applies only
    // to a named patch family and is surfaced in the result/log.
    var a = available.Split('.'); var b = requested.Split('.');
    return risk && a.Length >= 2 && b.Length >= 2 && a[0] == b[0] && a[1] == b[1]
      && Regex.IsMatch(available, @"^\d+\.\d+(\.\d+)?$") && Regex.IsMatch(requested, @"^\d+\.\d+(\.\d+)?$");
  }
  async Task<string> Request(string url, bool missingIsNull) {
    using (var response = await http.GetAsync(url)) {
      if (missingIsNull && response.StatusCode == HttpStatusCode.NotFound) return null;
      response.EnsureSuccessStatusCode();
      return await response.Content.ReadAsStringAsync();
    }
  }
  public static string[] BundledReleases() {
    using (var stream = typeof(MigrationCore).Assembly.GetManifestResourceStream("releases.json"))
    using (var reader = new StreamReader(stream))
      return new JavaScriptSerializer().Deserialize<string[]>(reader.ReadToEnd());
  }
  public async Task<List<string>> Releases() {
    using (var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(6)))
    using (var response = await http.GetAsync("https://piston-meta.mojang.com/mc/game/version_manifest_v2.json", timeout.Token)) {
      response.EnsureSuccessStatusCode();
      var manifest = Obj(await response.Content.ReadAsStringAsync());
      var releases = Items(Get(manifest, "versions")).OfType<Dictionary<string, object>>()
        .Where(v => Str(v, "type") == "release").Select(v => Str(v, "id"))
        .Where(id => Regex.IsMatch(id, @"^\d+(?:\.\d+)+$")).Distinct().ToList();
      if (releases.Count == 0) throw new InvalidDataException("官方清单没有正式版");
      return releases;
    }
  }
  public async Task<Candidate> Find(ModInfo mod, string requested, string loader, bool risk) {
    var hits = new List<Dictionary<string, object>>();
    string hashMatch = await Request("https://api.modrinth.com/v2/version_file/" + mod.Hash + "?algorithm=sha512", true);
    if (hashMatch != null) {
      var identified = Obj(hashMatch);
      hits.Add(new Dictionary<string, object> { { "project_id", Str(identified, "project_id") }, { "title", mod.Name } });
    } else {
      foreach (string term in new[] { mod.Id, mod.Name }.Where(x => x.Length > 0).Distinct()) {
        string response = await Request("https://api.modrinth.com/v2/search?query=" + Uri.EscapeDataString(term) + "&limit=20&facets=" + Uri.EscapeDataString("[[\"project_type:mod\"]]"), false);
        foreach (var hit in Items(Get(Obj(response), "hits")).OfType<Dictionary<string, object>>())
          if (ExactProject(hit, mod) && !hits.Any(h => Str(h, "project_id") == Str(hit, "project_id"))) hits.Add(hit);
      }
    }
    // Try exact game versions across all identity matches before an opt-in fallback.
    foreach (bool fallback in risk ? new[] { false, true } : new[] { false }) foreach (var hit in hits) {
      string endpoint = "https://api.modrinth.com/v2/project/" + Uri.EscapeDataString(Str(hit, "project_id")) + "/version?loaders=" + Uri.EscapeDataString("[\"" + loader + "\"]");
      if (!fallback) endpoint += "&game_versions=" + Uri.EscapeDataString("[\"" + requested + "\"]");
      var list = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 }.DeserializeObject(await Request(endpoint, false));
      var versions = Items(list).OfType<Dictionary<string, object>>()
        .Where(v => Items(Get(v, "loaders")).Select(Convert.ToString).Contains(loader)
          && Items(Get(v, "game_versions")).Select(Convert.ToString).Any(x => VersionMatches(x, requested, fallback)))
        .OrderByDescending(v => Str(v, "version_type") == "release").ThenByDescending(v => Str(v, "date_published"));
      foreach (var version in versions) {
        var file = Items(Get(version, "files")).OfType<Dictionary<string, object>>().Where(f => SafeFilename(Str(f, "filename")))
          .OrderByDescending(f => Get(f, "primary") is bool && (bool)Get(f, "primary")).FirstOrDefault();
        if (file == null) continue;
        var hashes = Get(file, "hashes") as Dictionary<string, object>;
        string sha = Str(hashes, "sha512");
        if (sha.Length == 0) continue;
        return new Candidate { Url = Str(file, "url"), File = Str(file, "filename"), Hash = sha, HashAlgorithm = "sha512",
          Version = Str(version, "version_number"), Project = Str(hit, "title"),
          Risk = !Items(Get(version, "game_versions")).Select(Convert.ToString).Contains(requested) };
      }
    }
    return null;
  }
  public async Task Download(Candidate candidate, string output) {
    if (!SafeFilename(candidate.File)) throw new InvalidDataException("不安全的下载文件名");
    Uri uri; if (!Uri.TryCreate(candidate.Url, UriKind.Absolute, out uri) || uri.Scheme != "https") throw new InvalidDataException("下载地址必须为 HTTPS");
    // Never remove an existing user file when CreateNew fails.
    bool created = false;
    try {
      using (var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write)) {
        created = true;
      using (var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead)) {
        response.EnsureSuccessStatusCode();
        using (var input = await response.Content.ReadAsStreamAsync())
        using (var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromMinutes(3)))
          await input.CopyToAsync(file, 81920, timeout.Token);
      }
      }
      if (!String.Equals(HashFile(output, candidate.HashAlgorithm), candidate.Hash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("下载文件校验和不一致");
    } catch { if (created && File.Exists(output)) File.Delete(output); throw; }
  }
  public static bool Satisfies(string installed, object expression) {
    var maven = expression as MavenRequirement;
    if (maven != null) return MavenVersionRules.Test(installed, maven.Maven);
    var all = expression as AllRequirements;
    if (all != null) return all.All.All(e => Satisfies(installed, e));
    if (expression is object[]) return Items(expression).Any(e => Satisfies(installed, e));
    return ModVersionRules.Test(installed, Convert.ToString(expression));
  }
  public static Dictionary<string, string> Blocked(List<ModInfo> staged, List<ModInfo> existing) {
    var blocked = new Dictionary<string, string>();
    bool changed;
    do {
      changed = false;
      var available = existing.Concat(staged.Where(m => !blocked.ContainsKey(m.Id))).SelectMany(m => m.Provides)
        .GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Select(p => p.Value).ToList());
      foreach (var m in staged.Where(m => !blocked.ContainsKey(m.Id))) foreach (var dep in m.Requires.Where(d => !Runtime(d.Key))) {
        List<string> values;
        if (!available.TryGetValue(dep.Key, out values) || !values.Any(v => Satisfies(v, dep.Value))) {
          blocked[m.Id] = "目标依赖缺失或版本不满足：" + dep.Key + " " + new JavaScriptSerializer().Serialize(dep.Value);
          changed = true; break;
        }
      }
    } while (changed);
    return blocked;
  }
  public static bool ConfigMatches(string relative, string id) {
    return relative.Split('\\', '/').Any(part => Clean(Path.GetFileNameWithoutExtension(part)) == Clean(id));
  }
  static IEnumerable<string> ConfigFiles(string folder) {
    foreach (var file in Directory.EnumerateFiles(folder)) if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0) yield return file;
    foreach (var dir in Directory.EnumerateDirectories(folder)) if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) == 0)
      foreach (var file in ConfigFiles(dir)) yield return file;
  }
  public static bool HasLink(string path) {
    for (var p = new DirectoryInfo(Path.GetFullPath(path)); p != null; p = p.Parent)
      if (p.Exists && (p.Attributes & FileAttributes.ReparsePoint) != 0) return true;
    return File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
  }
  public static int CopyConfigs(string source, string target, List<ModInfo> moved) {
    string from = Path.Combine(Path.GetDirectoryName(source.TrimEnd('\\', '/')), "config");
    string to = Path.Combine(Path.GetDirectoryName(target.TrimEnd('\\', '/')), "config");
    if (!Directory.Exists(from) || SamePath(from, to) || HasLink(from) || HasLink(to)) return 0;
    int count = 0;
    foreach (string file in ConfigFiles(from)) {
      if (!new[] { ".json", ".toml", ".cfg", ".conf", ".properties", ".txt" }.Contains(Path.GetExtension(file).ToLowerInvariant())) continue;
      string relative = file.Substring(from.Length).TrimStart('\\', '/');
      if (!moved.Any(m => ConfigMatches(relative, m.Id))) continue;
      string output = Path.Combine(to, relative);
      if (HasLink(output)) continue;
      Directory.CreateDirectory(Path.GetDirectoryName(output));
      if (File.Exists(output)) {
        if (HashFile(file, "sha512") == HashFile(output, "sha512")) continue;
        string backup = output + ".migrator-backup"; int i = 1;
        while (File.Exists(backup)) backup = output + ".migrator-backup." + i++;
        File.Copy(output, backup, false);
      }
      File.Copy(file, output, true); count++;
    }
    return count;
  }
}
