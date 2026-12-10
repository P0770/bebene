using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

// ---------- Historique des conversations : un fichier par conversation ----------
// Avant : tout l historique dans le stockage local de la page (≈ 5 Mo) → 40 conversations au plus, vieilles conversations tronquées,
// et tout réécrit d un bloc à chaque sauvegarde. Maintenant : %LOCALAPPDATA%\ClaudeCompanion\conversations\<id>.json,
// seule la conversation modifiée est écrite. La page reçoit tout au démarrage (window.__CONVS, injecté avant ses scripts).
// 1.63 : SYNCHRONISATION entre PC — les fichiers sont dans le hub (ClaudeHub/.bebene/conversations, suivi par OneDrive).
// Le dossier est surveillé : une conversation écrite par l autre PC est renvoyée à la page (convext / convgone).
// L ancien dossier local est recopié une fois dans le hub (gardé tel quel comme sauvegarde).
static class ConvStore {
    static readonly string LocalDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeCompanion", "conversations");
    static readonly string Dir = Environment.GetEnvironmentVariable("BEBENE_CONVS") ?? Path.Combine(Setup.Hub, ".bebene", "conversations");   // variable : tests
    static readonly object L = new object();
    static readonly Dictionary<string, int> known = new Dictionary<string, int>();   // id → empreinte du contenu écrit ou lu ici : le reste vient de l autre PC
    static bool migrated;
    static bool Ok(string id) { return Regex.IsMatch(id ?? "", "^[A-Za-z0-9_-]{1,40}$"); }
    static int Hash(string s) { return (s ?? "").Trim().GetHashCode(); }
    // id écrit dans le fichier : une copie de conflit de OneDrive (« c123-PC-FIXE.json ») porte l id d une autre conversation → ignorée
    static string InnerId(string json) { var m = Regex.Match(json ?? "", "(?<!\\\\)\"id\":\"([A-Za-z0-9_-]{1,40})\""); return m.Success ? m.Groups[1].Value : ""; }
    // 1re fois : les conversations locales passent dans le hub (si absentes ou plus récentes que celles du hub)
    static void Migrate() {
        if (migrated) return; migrated = true;
        if (Environment.GetEnvironmentVariable("BEBENE_CONVS") != null) return;
        try {
            if (!Directory.Exists(LocalDir) || File.Exists(Path.Combine(LocalDir, "copie-hub.txt"))) return;
            Directory.CreateDirectory(Dir);
            int n = 0;
            foreach (var f in Directory.GetFiles(LocalDir, "*.json")) {
                string t = Path.Combine(Dir, Path.GetFileName(f));
                if (!File.Exists(t) || File.GetLastWriteTimeUtc(f) > File.GetLastWriteTimeUtc(t)) { File.Copy(f, t, true); n++; }
            }
            File.WriteAllText(Path.Combine(LocalDir, "copie-hub.txt"), "Conversations recopiées dans " + Dir + " le " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + " (" + n + " fichiers). Ce dossier n est plus utilisé : sauvegarde.\n");
            Program.Log("Conversations", n + " conversations recopiées dans le hub");
        } catch (Exception ex) { Program.Log("Conversations", "copie dans le hub : " + ex.Message); }
    }
    public static void Save(string id, string json) {
        if (!Ok(id) || json == null || !json.StartsWith("{")) return;
        lock (L) try {
            Directory.CreateDirectory(Dir);
            known[id] = Hash(json);
            string f = Path.Combine(Dir, id + ".json"), tmp = f + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));            // écrit à côté puis remplace : jamais de fichier à moitié écrit
            if (File.Exists(f)) File.Replace(tmp, f, null); else File.Move(tmp, f);
        } catch (Exception ex) { Program.Log("Conversations", ex.Message); }
    }
    // ---- surveillance du dossier : changements venus de l autre PC ----
    static FileSystemWatcher watcher;
    static readonly HashSet<string> dirty = new HashSet<string>();
    static System.Windows.Forms.Timer debounce;
    // à appeler sur le fil de l interface ; post reçoit « convext\n<json> » ou « convgone\n<id> »
    public static void Watch(Action<string> post) {
        if (watcher != null) return;
        try {
            Directory.CreateDirectory(Dir);
            debounce = new System.Windows.Forms.Timer { Interval = 1500 };
            debounce.Tick += (s, e) => { debounce.Stop(); Flush(post); };
            watcher = new FileSystemWatcher(Dir, "*.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size, InternalBufferSize = 65536 };
            var ui = System.Threading.SynchronizationContext.Current;
            Action<string> mark = name => {
                string id = Path.GetFileNameWithoutExtension(name ?? "");
                if (!Ok(id)) return;
                lock (dirty) dirty.Add(id);
                if (ui != null) ui.Post(_ => { debounce.Stop(); debounce.Start(); }, null);
            };
            watcher.Changed += (s, e) => mark(e.Name);
            watcher.Created += (s, e) => mark(e.Name);
            watcher.Deleted += (s, e) => mark(e.Name);
            watcher.Renamed += (s, e) => { mark(e.Name); mark(e.OldName); };
            watcher.Error += (s, e) => Program.Log("Conversations", "surveillance : " + e.GetException().Message);
            watcher.EnableRaisingEvents = true;
        } catch (Exception ex) { Program.Log("Conversations", "surveillance : " + ex.Message); }
    }
    static void Flush(Action<string> post) {
        string[] ids; lock (dirty) { ids = new string[dirty.Count]; dirty.CopyTo(ids); dirty.Clear(); }
        foreach (var id in ids) {
            string f = Path.Combine(Dir, id + ".json"), s = null; bool gone = false;
            lock (L) try {
                if (!File.Exists(f)) { gone = known.Remove(id); }
                else {
                    s = File.ReadAllText(f, Encoding.UTF8).Trim();
                    int h; bool same = known.TryGetValue(id, out h) && h == Hash(s);
                    if (same || !s.StartsWith("{") || !s.EndsWith("}") || InnerId(s) != id) s = null;   // écrit ici, à moitié écrit, ou copie de conflit
                    else known[id] = Hash(s);
                }
            } catch (Exception ex) { s = null; Program.Log("Conversations", "lecture " + id + " : " + ex.Message); }   // fichier encore pris par OneDrive : au prochain changement
            if (s != null) post("convext\n" + s);
            else if (gone) post("convgone\n" + id);
        }
    }
    // projet supprimé : ses conversations partent dans la corbeille (champ « project » de chaque fichier)
    public static void RecycleProject(string project) {
        lock (L) try {
            if (!Directory.Exists(Dir)) return;
            foreach (var f in Directory.GetFiles(Dir, "*.json")) {
                try {
                    var o = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(File.ReadAllText(f, Encoding.UTF8)) as Dictionary<string, object>;
                    object p; if (o == null || !o.TryGetValue("project", out p) || Convert.ToString(p) != project) continue;
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(f, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                } catch (Exception ex) { Program.Log("Conversations", ex.Message); }
            }
        } catch (Exception ex) { Program.Log("Conversations", ex.Message); }
    }
    public static void Delete(string id) {
        if (!Ok(id)) return;
        lock (L) try { known.Remove(id); File.Delete(Path.Combine(Dir, id + ".json")); } catch (Exception ex) { Program.Log("Conversations", ex.Message); }
    }
    // tableau JSON de toutes les conversations (chaque fichier contient déjà un objet JSON écrit par la page)
    public static string AllJson() {
        var sb = new StringBuilder("[");
        Migrate();
        lock (L) try {
            if (Directory.Exists(Dir))
                foreach (var f in Directory.GetFiles(Dir, "*.json")) {
                    string s; try { s = File.ReadAllText(f, Encoding.UTF8).Trim(); } catch (Exception ex) { Program.Log("Conversations", ex.Message); continue; }   // un fichier pris : les autres quand même
                    if (!s.StartsWith("{") || !s.EndsWith("}")) continue;          // fichier abîmé : ignoré
                    string id = Path.GetFileNameWithoutExtension(f);
                    if (InnerId(s) != id) continue;                                // copie de conflit de OneDrive : ignorée
                    known[id] = Hash(s);
                    if (sb.Length > 1) sb.Append(',');
                    sb.Append(s);
                }
        } catch (Exception ex) { Program.Log("Conversations", ex.Message); }
        return sb.Append(']').ToString();
    }
}

// ---------- Sessions de Claude Code entre PC ----------
// Claude Code range chaque session sur le PC (~/.claude/projects/<dossier encodé>/<id>.jsonl) : sans copie, reprendre sur l autre PC
// une conversation commencée ici repartirait sans contexte. Après chaque tour, la session est copiée dans ClaudeHub/.bebene/sessions ;
// avant une reprise, la copie du hub remplace la locale si elle est plus récente (l autre PC a continué la conversation).
static class SessionSync {
    static readonly string Dir = Environment.GetEnvironmentVariable("BEBENE_SESSIONS") ?? Path.Combine(Setup.Hub, ".bebene", "sessions");
    static bool Ok(string sid) { return Regex.IsMatch(sid ?? "", "^[0-9a-fA-F-]{36}$"); }
    public static string LocalFile(string sid, string dir) {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects", Regex.Replace(dir ?? "", "[^A-Za-z0-9]", "-"), sid + ".jsonl");
    }
    static string HubFile(string sid) { return Path.Combine(Dir, sid + ".jsonl"); }
    // date de la copie du hub (0 si aucune) : sert à voir si l autre PC a continué depuis
    public static long Stamp(string sid) {
        try { string h = HubFile(sid); return Ok(sid) && File.Exists(h) ? File.GetLastWriteTimeUtc(h).Ticks : 0; } catch { return 0; }
    }
    static void Copy(string src, string dst) {
        Directory.CreateDirectory(Path.GetDirectoryName(dst));
        string tmp = dst + ".tmp";
        using (var i = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))   // Claude peut encore l avoir ouvert
        using (var o = new FileStream(tmp, FileMode.Create, FileAccess.Write)) i.CopyTo(o);
        if (File.Exists(dst)) File.Replace(tmp, dst, null); else File.Move(tmp, dst);
    }
    // fin de tour : session locale → hub. Renvoie la date de la copie du hub (0 si rien).
    public static long Push(string sid, string dir) {
        if (!Ok(sid)) return 0;
        try {
            string l = LocalFile(sid, dir), h = HubFile(sid);
            if (!File.Exists(l)) return Stamp(sid);
            if (!File.Exists(h) || new FileInfo(l).Length != new FileInfo(h).Length || File.GetLastWriteTimeUtc(l) > File.GetLastWriteTimeUtc(h)) Copy(l, h);
        } catch (Exception ex) { Program.Log("Session", "copie vers le hub : " + ex.Message); }
        return Stamp(sid);
    }
    // avant une reprise : hub → session locale si absente ou plus ancienne. Renvoie true si la locale a été remplacée.
    public static bool Pull(string sid, string dir) {
        if (!Ok(sid)) return false;
        try {
            string l = LocalFile(sid, dir), h = HubFile(sid);
            if (!File.Exists(h)) return false;
            if (File.Exists(l) && (File.GetLastWriteTimeUtc(h) <= File.GetLastWriteTimeUtc(l).AddSeconds(2) || new FileInfo(l).Length == new FileInfo(h).Length)) return false;
            Copy(h, l); return true;
        } catch (Exception ex) { Program.Log("Session", "copie depuis le hub : " + ex.Message); return false; }
    }
}

// ---------- Rappels demandés à Bébène (« rappelle-moi dans 20 min ») ----------
// Claude termine sa réponse par ```bebene-rappel {"quand":"AAAA-MM-JJTHH:MM","quoi":"…"}``` ; Bébène l affiche à l heure dite
// (carte au-dessus du chat + notification), même si la discussion est fermée.
static class MyReminders {
    static readonly string File_ = Environment.GetEnvironmentVariable("BEBENE_RAPPELS") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeCompanion", "rappels-perso.json");   // variable : tests
    static readonly object L = new object();
    static readonly Regex Block = new Regex("```bebene-rappel\\s*(\\{[\\s\\S]*?\\})\\s*```");
    public class Item { public string Quand = "", Quoi = ""; public bool Fait; [ScriptIgnore] public string Id { get { return Quand + "|" + Quoi; } } }
    static List<Item> items;
    static List<Item> All() {
        if (items != null) return items;
        items = new List<Item>();
        try { if (File.Exists(File_)) items = new JavaScriptSerializer().Deserialize<List<Item>>(File.ReadAllText(File_, Encoding.UTF8)) ?? new List<Item>(); } catch { }
        return items;
    }
    static void Save() {
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(File_));
            All().RemoveAll(i => i.Fait && When(i) < DateTime.Now.AddDays(-7));   // ménage : vieux rappels déjà montrés
            File.WriteAllText(File_, new JavaScriptSerializer().Serialize(All()), new UTF8Encoding(false));
        } catch (Exception ex) { Program.Log("Rappels", ex.Message); }
    }
    public static DateTime When(Item i) {
        DateTime d; return DateTime.TryParseExact(i.Quand, new[] { "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : DateTime.MinValue;
    }
    // texte d une réponse de Claude : ajoute les rappels qu il contient (sans doublon)
    public static int AddFrom(string text) {
        int n = 0;
        foreach (Match m in Block.Matches(text ?? "")) {
            try {
                var o = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(m.Groups[1].Value);
                var it = new Item { Quand = Convert.ToString(o["quand"]).Trim(), Quoi = Convert.ToString(o["quoi"]).Trim() };
                if (it.Quoi.Length == 0 || When(it) == DateTime.MinValue) continue;
                if (it.Quoi.Length > 200) it.Quoi = it.Quoi.Substring(0, 200);
                lock (L) { if (All().Exists(x => x.Id == it.Id)) continue; All().Add(it); Save(); }
                n++;
            } catch { }
        }
        return n;
    }
    public static void Cancel(string id) { lock (L) { if (All().RemoveAll(x => x.Id == id) > 0) Save(); } }
    public static void Snooze(string id, int minutes) {
        lock (L) {
            var it = All().Find(x => x.Id == id); if (it == null) return;
            All().Remove(it);
            All().Add(new Item { Quand = DateTime.Now.AddMinutes(minutes).ToString("yyyy-MM-ddTHH:mm"), Quoi = it.Quoi });
            Save();
        }
    }
    // rappel arrivé à l heure (le plus ancien d abord) : marqué comme montré
    public static Item Due() {
        lock (L) {
            Item best = null;
            foreach (var i in All()) if (!i.Fait && When(i) <= DateTime.Now && (best == null || When(i) < When(best))) best = i;
            if (best != null) { best.Fait = true; Save(); }
            return best;
        }
    }
    public static List<Item> Today() {
        lock (L) return All().FindAll(i => !i.Fait && When(i).Date == DateTime.Today);
    }
}

// ---------- Point du jour : à la première ouverture de la journée (réglage « Point du jour ») ----------
// Le C# envoie l agenda (calendriers + mails + ajouts à la main) et les rappels du jour ; la page ajoute les post-it épinglés et les tâches en pause.
static class Brief {
    static readonly CultureInfo FR = new CultureInfo("fr-CH");
    public static string Json() {
        var today = new List<object>(); var soon = new List<object>(); var rappels = new List<object>();
        DateTime t0 = DateTime.Today, t1 = t0.AddDays(1), week = t0.AddDays(8);
        foreach (var e in Calendars.Snapshot()) {
            bool isToday = e.Start < t1 && (e.End > t0 || e.Start >= t0);
            if (isToday)
                today.Add(new Dictionary<string, object> { { "t", e.Title }, { "h", e.AllDay ? "Toute la journée" : e.Start.ToString("HH:mm") }, { "l", e.Loc.Replace("\n", " ") }, { "k", e.Kind }, { "m", e.FromMail } });
            else if (e.Kind.Length > 0 && e.ForList && e.Start >= t1 && e.Start < week)
                soon.Add(new Dictionary<string, object> { { "t", e.Title }, { "h", e.Start.ToString(e.AllDay ? "ddd d MMM" : "ddd d MMM, HH:mm", FR) }, { "k", e.Kind }, { "m", e.FromMail } });
        }
        foreach (var r in MyReminders.Today()) rappels.Add(new Dictionary<string, object> { { "t", r.Quoi }, { "h", MyReminders.When(r).ToString("HH:mm") } });
        return new JavaScriptSerializer().Serialize(new Dictionary<string, object> {
            { "date", DateTime.Now.ToString("dddd d MMMM", FR) }, { "today", today }, { "soon", soon }, { "rappels", rappels } });
    }
}
