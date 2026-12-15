using System;
using System.Collections.Generic;
using System.Collections;
using System.Net;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

// ---------- La fenêtre de discussion ----------
class ChatPanel : Form {
    public static bool NoActivate;   // tests : afficher sans prendre le clavier
    protected override bool ShowWithoutActivation { get { return NoActivate; } }
    readonly Companion owner;
    WebView2 web;                                                    // libérée après 10 min fermée (FreeWebIfIdle), recréée à l'ouverture
    public string WorkDir;

    public ChatPanel(Companion c) {
        owner = c;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        Sc = Util.ScaleAt(Cursor.Position); var s0 = SavedSize(); Size = new Size((int)(s0.Width * Sc), (int)(s0.Height * Sc)); MinimumSize = new Size((int)(ChatW * Sc), (int)(ChatH * Sc));
        calTimer.Tick += (s, e) => RefreshCalendars();                 // rafraîchit les calendriers toutes les 30 min
        calTimer.Start();
        InitSide(); InitRunners();
        updTimer.Tick += (s, e) => CheckUpdate(); updTimer.Start();
        var firstUpd = new System.Windows.Forms.Timer { Interval = 15000 };
        firstUpd.Tick += (s, e) => { firstUpd.Stop(); firstUpd.Dispose(); CheckUpdate(); }; firstUpd.Start();
        VisibleChanged += (s, e) => { if (Visible && (DateTime.Now - lastUpd).TotalHours > 1) CheckUpdate(); };
        VisibleChanged += (s, e) => Util.WebMemory(web, Visible);
        VisibleChanged += (s, e) => { if (Visible) { ProbeQuota(false); if (owner.State == "ready") owner.SetState("happy"); } };    // quota (s'il date) à chaque ouverture
        quotaTimer.Tick += (s, e) => { if (Visible) ProbeQuota(false); }; quotaTimer.Start();
        VisibleChanged += (s, e) => { if (Visible) { if (web == null) MakeWeb(); DailyBrief(); } else hiddenAt = DateTime.Now; };
        Mailbox.LoadCache();                                         // derniers résultats tout de suite
        // analyse auto : 1 fois par jour au maximum (premier démarrage ou première ouverture du jour) ; sinon seulement via le bouton
        VisibleChanged += (s, e) => { if (Visible) DailyMailScan(); };
        var first = new System.Windows.Forms.Timer { Interval = 20000 };
        first.Tick += (s, e) => { first.Stop(); first.Dispose(); DailyMailScan(); };
        first.Start();
        RefreshCalendars();
        BackColor = Color.Black;                                     // noir = zone où Windows dessine le verre dépoli
        WorkDir = Settings.Str("WorkDir", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (!Directory.Exists(WorkDir)) WorkDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        MakeWeb();
        ConvStore.Watch(Post);                                       // conversations écrites par l autre PC (hub OneDrive) : à jour en direct
    }
    // la page reçoit l'historique avant ses propres scripts (window.__CONVS) : affichage immédiat, sans attendre un message
    void MakeWeb() {
        pageReady = false;
        web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.Transparent };
        Controls.Add(web);
        Util.InitWeb(web, "ui.html", OnMessage, "window.__CONVS=" + ConvStore.AllJson() + ";");
    }
    // discussion fermée depuis 10 min, rien en cours : on rend la mémoire de la page (~300 Mo). Tout est déjà enregistré (conversations en fichiers).
    DateTime hiddenAt = DateTime.Now;
    void FreeWebIfIdle() {
        if (web == null || Visible || (DateTime.Now - hiddenAt).TotalMinutes < 10 || compactProc != null) return;
        foreach (var r in runners.Values) if (r.Busy || r.Asking || r.Hand) return;
        var w = web; web = null; pageReady = false; lock (pending) pending.Clear();
        try { Controls.Remove(w); w.Dispose(); } catch (Exception ex) { Program.Log("WebView2", ex.Message); }
    }
    // point du jour : une fois par jour, à la première ouverture (réglage DailyBrief)
    void DailyBrief() {
        string day = DateTime.Today.ToString("yyyy-MM-dd");
        if (!Settings.Bool("DailyBrief", true) || Settings.Str("BriefDay", "") == day) return;
        Settings.Set("BriefDay", day);
        Post("brief\n" + Brief.Json());
    }

    // glissée sur un écran avec un autre zoom : Windows propose la nouvelle taille, la page WebView2 se met à l échelle seule
    protected override void WndProc(ref Message m) {
        if (m.Msg == 0x02E0) {   // WM_DPICHANGED
            var r = (RECT)Marshal.PtrToStructure(m.LParam, typeof(RECT));
            Sc = (m.WParam.ToInt64() & 0xFFFF) / 96f;
            MinimumSize = Size.Empty; Bounds = Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
            MinimumSize = new Size((int)(ChatW * Sc), (int)(ChatH * Sc)); LayoutSide(); return;
        }
        base.WndProc(ref m);
    }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Util.DarkWindow(Handle, true); Util.Glass(Handle); }

    // ---- clic ailleurs = la discussion se ferme (sauf si elle est épinglée, ou si on clique sur Bébène / ses fenêtres) ----
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    bool OwnedByMe(IntPtr w) {                                              // fenêtre de la discussion elle-même : dialogue, liste déroulante du WebView, menu…
        for (int i = 0; i < 8 && w != IntPtr.Zero; i++) {
            if (w == Handle) return true;
            IntPtr o = GetWindow(w, 4);                                     // GW_OWNER
            w = o != IntPtr.Zero ? o : GetAncestor(w, 1);                   // GA_PARENT
        }
        return false;
    }
    DateTime settingsAsked = DateTime.MinValue;
    public bool Pinned = Settings.Bool("Pinned", false);
    // Fermeture quand on clique ailleurs (sauf épinglée). Deux détections :
    // 1. un CLIC (gauche ou droit) hors de la partie visible de la fenêtre, vu par sondage des boutons toutes les 25 ms tant qu'elle est
    //    affichée : marche aussi sur les fenêtres qui ne prennent pas le focus (bureau, barre des tâches, widgets) ;
    // 2. la perte d'activation (Alt+Tab, autre fenêtre ouverte au clavier), avec nouvel essai si Windows est encore en transition.
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
    System.Windows.Forms.Timer clickWatch; bool btnWasDown;
    internal Rectangle VisibleBounds() {                                             // sans les bordures invisibles de redimensionnement ni l'ombre
        RECT r; if (IsHandleCreated && DwmGetWindowAttribute(Handle, 9, out r, Marshal.SizeOf(typeof(RECT))) == 0 && r.R > r.L) return Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
        return Bounds;
    }
    // la fenêtre w (premier plan ou sous la souris) est-elle « ailleurs » ?
    internal bool IsElsewhere(IntPtr w) {
        if (w == IntPtr.Zero || OwnedByMe(w)) return false;                // liste déroulante, dialogue, menu de la discussion
        IntPtr root = GetAncestor(w, 2); if (root == IntPtr.Zero) root = w;   // GA_ROOT
        if (root == owner.SettingsHwnd) return (DateTime.Now - settingsAsked).TotalSeconds >= 3;   // ⚙ cliqué ici : ce n'est pas « ailleurs »
        uint pid; GetWindowThreadProcessId(root, out pid);
        return pid != Program.Pid;                                          // le chat, un post-it, les volets, un dialogue de Bébène : on reste
    }
    void WatchClicks(bool on) {
        if (!on) { if (clickWatch != null) clickWatch.Stop(); return; }
        if (clickWatch == null) {
            clickWatch = new System.Windows.Forms.Timer { Interval = 25 };
            clickWatch.Tick += (s, e) => {
                bool down = (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0;
                bool press = down && !btnWasDown; btnWasDown = down;
                if (!press || !Visible || Pinned || NoActivate) return;
                var pt = Cursor.Position;
                if (VisibleBounds().Contains(pt)) return;
                if (IsElsewhere(WindowFromPoint(pt))) Hide();
            };
        }
        btnWasDown = (GetAsyncKeyState(0x01) & 0x8000) != 0;              // un bouton déjà enfoncé à l'ouverture ne compte pas
        clickWatch.Start();
    }
    protected override void OnDeactivate(EventArgs e) {
        base.OnDeactivate(e);
        if (Pinned || NoActivate) return;
        int tries = 0;
        var t = new System.Windows.Forms.Timer { Interval = 120 };          // laisse Windows activer la nouvelle fenêtre
        t.Tick += (s, e2) => {
            if (!Visible || Pinned || ContainsFocus) { t.Stop(); t.Dispose(); return; }
            var fg = GetForegroundWindow();
            if (fg == IntPtr.Zero && ++tries < 8) return;                   // transition : on réessaie (jusqu'à ~1 s)
            t.Stop(); t.Dispose();
            if (IsElsewhere(fg)) Hide();
        };
        t.Start();
    }

    public void FocusInput() { if (web != null) web.Focus(); Post("focus"); }

    public static Action<string> PostHook;                                  // tests : messages interceptés au lieu d aller à la page
    public void Post(string s) {
        if (PostHook != null) { PostHook(s); return; }
        // la fenêtre peut ne jamais avoir été affichée : on passe par le contrôle WebView, qui a toujours son handle
        Control ui = IsHandleCreated ? (Control)this : (web != null && web.IsHandleCreated ? web : null);
        if (ui == null || !pageReady) { Queue(s); return; }                  // page pas prête (démarrage, page libérée) : envoyé à son « ready »
        if (ui.InvokeRequired) { try { ui.BeginInvoke((Action)(() => Post(s))); } catch { } return; }
        if (web != null && web.CoreWebView2 != null) web.CoreWebView2.PostWebMessageAsString(s); else Queue(s);
    }
    volatile bool pageReady; readonly List<string> pending = new List<string>();
    void Queue(string s) { lock (pending) { if (pending.Count >= 200) pending.RemoveAt(0); pending.Add(s); } }
    void Flush() {
        List<string> l; lock (pending) { l = new List<string>(pending); pending.Clear(); }
        foreach (var s in l) Post(s);
    }

    // ---- projets ClaudeHub et conversations flash ----
    public bool Flash; public string Project = "";
    static string Hub { get { return Setup.Hub; } }   // OneDrive personnel si possible, sinon dossier utilisateur
    static string ProjectsDir { get { return Path.Combine(Hub, "projets"); } }
    static string SafeName(string s) { return Regex.Replace(Calendars.Norm(s ?? "").Trim(), @"[^a-z0-9._-]+", "-").Trim('-', '.'); }
    static List<string> ListProjects() {
        var r = new List<string>();
        try { foreach (var d in Directory.GetDirectories(ProjectsDir)) { string n = Path.GetFileName(d); if (n != "claude-companion") r.Add(n); } } catch { }   // Bébène lui-même se gère dans le terminal
        r.Sort(); return r;
    }
    // projets archivés : cachés du menu rapide (le dossier, les notes et les conversations restent intacts).
    // Liste dans projets/.archives (un nom par ligne) : suit le hub sur OneDrive, donc la même sur tous les PC.
    static string ArchFile { get { return Path.Combine(ProjectsDir, ".archives"); } }
    static HashSet<string> Archived() {
        var r = new HashSet<string>();
        try { if (File.Exists(ArchFile)) foreach (var l in File.ReadAllLines(ArchFile, Encoding.UTF8)) { string n = l.Trim(); if (n.Length > 0) r.Add(n); } } catch { }
        return r;
    }
    public static void SetArchived(string name, bool on) {
        string n = SafeName(name); if (n.Length == 0) return;
        var a = Archived();
        if (on ? !a.Add(n) : !a.Remove(n)) return;                              // déjà dans cet état : rien à écrire
        var l = new List<string>(a); l.Sort();
        try { File.WriteAllText(ArchFile, string.Join("\n", l.ToArray()) + (l.Count > 0 ? "\n" : ""), new UTF8Encoding(false)); }
        catch (Exception ex) { Program.Log("Projet", ex.Message); }
    }
    // supprimer un projet : son dossier (NOTES.md, conversations archivées…) et les conversations de Bébène rattachées
    // partent dans la CORBEILLE (récupérables). Jamais le projet de Bébène lui-même.
    public static string DeleteProject(string name) {
        string n = SafeName(name);
        if (n.Length == 0 || n == "claude-companion") return "";
        string d = Path.Combine(ProjectsDir, n);
        try {
            if (Directory.Exists(d))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(d, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        } catch (Exception ex) { Program.Log("Projet", "suppression " + n + " : " + ex.Message); return ""; }
        SetArchived(n, false);                                                  // retiré aussi de la liste des archivés
        ConvStore.RecycleProject(n);
        return n;
    }
    // organisation du menu (épinglés, ordre, dossiers de projets, couleur/icône) : projets/.organisation.json, écrit par la page,
    // suit le hub sur OneDrive. C# ne fait que le garder et le renvoyer.
    static string OrgFile { get { return Path.Combine(ProjectsDir, ".organisation.json"); } }
    static object ReadOrg() {
        try { if (File.Exists(OrgFile)) return new JavaScriptSerializer().DeserializeObject(File.ReadAllText(OrgFile, Encoding.UTF8)); } catch (Exception ex) { Program.Log("Projet", "organisation : " + ex.Message); }
        return null;
    }
    public static void SaveOrg(string json) {
        if (json == null || !json.StartsWith("{") || json.Length > 200000) return;
        try { new JavaScriptSerializer().DeserializeObject(json); } catch { return; }       // JSON abîmé : on garde l ancien
        try { Directory.CreateDirectory(ProjectsDir); File.WriteAllText(OrgFile, json, new UTF8Encoding(false)); }
        catch (Exception ex) { Program.Log("Projet", "organisation : " + ex.Message); }
    }
    // renommer un projet : son dossier, la liste des archivés, et les sessions de Claude Code (rangées sous le dossier de travail :
    // ~/.claude/projects/<chemin encodé>) pour que les anciennes conversations se reprennent encore. Renvoie "" ou un message d erreur.
    public static string RenameProject(string oldName, string newName, out string nn) {
        string o = SafeName(oldName); nn = SafeName(newName);
        if (o.Length == 0 || nn.Length == 0) return "Nom vide.";
        if (o == "claude-companion" || nn == "claude-companion") return "Ce projet est réservé.";
        if (o == nn) return "";
        string od = Path.Combine(ProjectsDir, o), nd = Path.Combine(ProjectsDir, nn);
        if (!Directory.Exists(od)) return "Projet introuvable.";
        if (Directory.Exists(nd)) return "Un projet « " + nn + " » existe déjà.";
        try { Directory.Move(od, nd); }
        catch (Exception ex) { Program.Log("Projet", "renommer " + o + " : " + ex.Message); return "Impossible de renommer : un fichier du projet est ouvert ou une tâche y travaille."; }
        var a = Archived(); if (a.Contains(o)) { SetArchived(o, false); SetArchived(nn, true); }
        MoveSessions(od, nd);
        lock (sessionDirs) foreach (var k in new List<string>(sessionDirs.Keys)) if (string.Equals(sessionDirs[k], od, StringComparison.OrdinalIgnoreCase)) sessionDirs.Remove(k);
        return "";
    }
    static string ClaudeProjDir(string path) {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects", Regex.Replace(path, "[^A-Za-z0-9]", "-"));
    }
    static void MoveSessions(string oldDir, string newDir) {
        string src = ClaudeProjDir(oldDir), dst = ClaudeProjDir(newDir);
        try {
            if (!Directory.Exists(src)) return;
            if (!Directory.Exists(dst)) { Directory.Move(src, dst); return; }
            foreach (var f in Directory.GetFiles(src)) { string t = Path.Combine(dst, Path.GetFileName(f)); if (!File.Exists(t)) File.Move(f, t); }
        } catch (Exception ex) { Program.Log("Projet", "sessions " + src + " : " + ex.Message); }
    }
    // {all: tous les projets, arch: ceux qui sont archivés, org: organisation du menu}
    public static string ProjectsJson() {
        var all = ListProjects(); var a = Archived();
        return new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "all", all }, { "arch", all.FindAll(a.Contains) }, { "org", ReadOrg() } });
    }
    public void PostProjects() { Post("projects\n" + ProjectsJson()); }
    // dossier où Claude travaille : le projet choisi, sinon le dossier des réglages
    // Claude Code range une session sous le dossier ou elle a commence (~/.claude/projects/<dossier>/<id>.jsonl) :
    // la reprendre ailleurs echoue. Le projet affiche dans l historique peut changer (rattachement, deplacement),
    // donc on reprend toujours depuis le dossier d origine, lu dans la session (premier "cwd").
    static readonly Dictionary<string, string> sessionDirs = new Dictionary<string, string>();
    public static string SessionDir(string sid) {
        if (!Regex.IsMatch(sid ?? "", "^[0-9a-fA-F-]{36}$")) return null;
        string known; lock (sessionDirs) if (sessionDirs.TryGetValue(sid, out known)) return known;
        string found = null;
        try {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");
            foreach (var d in Directory.GetDirectories(root)) {
                string fpath = Path.Combine(d, sid + ".jsonl");
                if (!File.Exists(fpath)) continue;
                using (var fs = new FileStream(fpath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(fs, Encoding.UTF8)) {
                    string line; int n = 0;
                    while ((line = r.ReadLine()) != null && n++ < 200) {
                        var m = Regex.Match(line, "\"cwd\":\"((?:[^\"\\\\]|\\\\.)*)\"");
                        if (m.Success) { found = Regex.Unescape(m.Groups[1].Value); break; }
                    }
                }
                break;
            }
        } catch (Exception ex) { Program.Log("Session", ex.Message); }
        if (found != null && !Directory.Exists(found)) found = null;
        if (found != null) lock (sessionDirs) sessionDirs[sid] = found;
        return found;
    }
    string RunDir(string sid, bool flash, string project) { return SessionDir(sid) ?? DirFor(flash, project); }
    string CurrentDir() { return DirFor(Flash, Project); }
    string DirFor(bool flash, string project) {
        if (!flash && project.Length > 0) { string d = Path.Combine(ProjectsDir, project); if (Directory.Exists(d)) return d; }
        return WorkDir;
    }
    // efface la trace locale d'une conversation flash (transcription de Claude Code)
    public static void Forget(string sid) {
        if (!Regex.IsMatch(sid ?? "", "^[0-9a-fA-F-]{36}$")) return;
        try {
            foreach (var f in Directory.GetFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects"), sid + ".jsonl", SearchOption.AllDirectories))
                File.Delete(f);
        } catch (Exception ex) { Program.Log("Flash", ex.ToString()); }
    }

    // ---- quota restant : mini-requête silencieuse (quelques tokens, ~1 s) qui renvoie les infos de limite officielles ----
    DateTime lastProbe = DateTime.MinValue, lastQuotaAt = DateTime.MinValue; volatile bool probing;
    readonly System.Windows.Forms.Timer quotaTimer = new System.Windows.Forms.Timer { Interval = 15 * 60 * 1000 };
    public void ProbeQuota(bool force) {
        if (probing || AnyBusy) return;                                   // une conversation en cours renvoie déjà ces infos
        // chaque mesure lance un claude -p (processus Node + quelques tokens) : seulement si l'info date de plus de 30 min ;
        // force = demandé par la page (fenêtre de quota écoulée) : au plus une fois toutes les 5 min
        if (!force && (DateTime.Now - lastQuotaAt).TotalMinutes < 30) return;
        if ((DateTime.Now - lastProbe).TotalMinutes < 5) return;
        probing = true; lastProbe = DateTime.Now;
        new Thread(() => {
            try {
                var psi = new ProcessStartInfo("claude", "-p --model haiku --setting-sources \"\" --strict-mcp-config --no-session-persistence --tools \"\" "
                    + "--system-prompt \"Reponds juste: ok\" --output-format stream-json --verbose") {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8, WorkingDirectory = Path.GetTempPath() };
                psi.EnvironmentVariables["CAVEMAN_DEFAULT_MODE"] = "off";
                using (var p = Process.Start(psi)) {
                    KillAfter(p, 60000);
                    p.StandardInput.Write("."); p.StandardInput.Close();
                    p.ErrorDataReceived += (s, e) => { }; p.BeginErrorReadLine();
                    string line;
                    while ((line = p.StandardOutput.ReadLine()) != null) {
                        var m = Regex.Match(line, "\"rate_limit_info\":(\\{.*\\}),\"uuid\"");
                        if (line.Contains("\"rate_limit_event\"") && m.Success) { lastQuotaAt = DateTime.Now; Post("quota\n" + m.Groups[1].Value); }
                    }
                    p.WaitForExit(30000);
                }
            } catch (Exception ex) { Program.Log("Quota", ex.Message); }
            probing = false;
        }) { IsBackground = true, Name = "quota" }.Start();
    }

    // ---- réponse enregistrée en .txt dans Téléchargements (nom lisible, jamais d écrasement) ----
    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
    public static string DownloadsDir() {
        IntPtr p;
        if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out p) == 0) {
            try { string d = Marshal.PtrToStringUni(p); if (Directory.Exists(d)) return d; } finally { Marshal.FreeCoTaskMem(p); }
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }
    public static string SaveTxt(string name, string text) {
        name = Regex.Replace(name ?? "", "[\\x00-\\x1f<>:\"/\\\\|?*]+", " ");
        name = Regex.Replace(name, "\\s+", " ").Trim().TrimEnd('.', ' ');
        if (name.Length > 90) name = name.Substring(0, 90).TrimEnd();
        if (name.Length == 0) name = "Réponse de " + Settings.Name;
        string dir = DownloadsDir(); Directory.CreateDirectory(dir);
        string f = Path.Combine(dir, name + ".txt");
        for (int i = 2; File.Exists(f); i++) f = Path.Combine(dir, name + " (" + i + ").txt");
        File.WriteAllText(f, (text ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n"), new UTF8Encoding(true));   // BOM : accents lus partout (Bloc-notes, anciens éditeurs)
        return f;
    }

    // ---- titre de conversation résumé par Claude (Haiku, quelques tokens, en arrière-plan) ----
    void MakeTitle(string id, string excerpt) {
        new Thread(() => {
            try {
                var psi = new ProcessStartInfo("claude", "-p --model haiku --setting-sources \"\" --strict-mcp-config --no-session-persistence --tools \"\" "
                    + "--system-prompt \"Tu donnes un titre a une conversation entre un utilisateur et son assistant. Reponds UNIQUEMENT par le titre, en francais : "
                    + "2 a 5 mots, 40 caracteres maximum, qui nomment le sujet concret (objet, fichier, nom propre, cours, projet) plutot que l action. "
                    + "Commence par le mot le plus distinctif. Interdits : mots vagues (Aide, Question, Demande, Discussion, Conversation, Probleme, Assistance), guillemets, point final, emoji. "
                    + "Si d autres titres sont donnes, le tien doit s en distinguer clairement.\" --output-format text") {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8, WorkingDirectory = Path.GetTempPath() };
                psi.EnvironmentVariables["CAVEMAN_DEFAULT_MODE"] = "off";
                using (var p = Process.Start(psi)) {
                    KillAfter(p, 60000);
                    var bytes = Encoding.UTF8.GetBytes(excerpt);
                    p.StandardInput.BaseStream.Write(bytes, 0, bytes.Length); p.StandardInput.Close();
                    p.ErrorDataReceived += (s, e) => { }; p.BeginErrorReadLine();
                    string o = p.StandardOutput.ReadToEnd(); p.WaitForExit(30000);
                    o = (o ?? "").Trim().Split('\n')[0].Trim().Trim('"', '«', '»', '*', '#', '.', ' ');
                    if (o.Length > 60) { int sp = o.LastIndexOf(' ', 58); o = (sp > 20 ? o.Substring(0, sp) : o.Substring(0, 58)).TrimEnd(',', ';', ':', '-', ' ') + "…"; }
                    if (o.Length > 1 && p.ExitCode == 0) Post("title\n" + id + "\n" + o);
                }
            } catch (Exception ex) { Program.Log("Titre", ex.Message); }
        }) { IsBackground = true, Name = "titre" }.Start();
    }

    // ---- mises à jour ----
    readonly System.Windows.Forms.Timer updTimer = new System.Windows.Forms.Timer { Interval = 6 * 3600 * 1000 };
    DateTime lastUpd = DateTime.MinValue; volatile bool updChecking;
    string UpdJson() {
        return new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "current", Program.Version }, { "latest", Updater.Latest },
            { "available", Updater.Available }, { "ok", Updater.ShowOk }, { "url", Updater.Url }, { "notes", Updater.Notes } });
    }
    void CheckUpdate() {
        if (updChecking) return; updChecking = true; lastUpd = DateTime.Now;
        new Thread(() => {
            try { Updater.Check(); } catch (Exception ex) { Program.Log("Mise à jour", ex.Message); }
            updChecking = false; Post("upd\n" + UpdJson());
        }) { IsBackground = true, Name = "maj-verif" }.Start();
    }

    // ---- compactage : résume le début d une longue conversation (Haiku) pour que chaque message coûte moins de tokens ----
    Process compactProc; string compactKey;
    void Compact(string key, string sid) {
        Runner rr; runners.TryGetValue(key ?? "", out rr);
        if ((rr != null && rr.Busy) || compactProc != null || compactKey != null || !Regex.IsMatch(sid ?? "", "^[0-9a-fA-F-]{36}$")) { Post("compacted\n" + key + "\n0\n0\n0"); return; }
        if (rr != null) Retire(rr);                                          // la session ouverte repartira du résumé au prochain message
        compactKey = key;
        var psi = new ProcessStartInfo("claude", "-p --model haiku --resume " + sid + " --output-format stream-json --verbose --settings " + Util.Quote(GuardSettings())) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, WorkingDirectory = RunDir(sid, Flash, Project) };
        psi.EnvironmentVariables["CAVEMAN_DEFAULT_MODE"] = "off";
        new Thread(() => {
            long pre = 0, post = 0; bool ok = false;
            try {
                using (var p = Process.Start(psi)) {
                    compactProc = p; KillAfter(p, 240000);
                    p.StandardInput.Write("/compact"); p.StandardInput.Close();
                    p.ErrorDataReceived += (s, e) => { }; p.BeginErrorReadLine();
                    string line;
                    while ((line = p.StandardOutput.ReadLine()) != null) {
                        if (line.Contains("\"compact_result\":\"success\"")) ok = true;
                        var a = Regex.Match(line, "\"pre_tokens\":(\\d+)"); if (a.Success) long.TryParse(a.Groups[1].Value, out pre);
                        var b = Regex.Match(line, "\"post_tokens\":(\\d+)"); if (b.Success) long.TryParse(b.Groups[1].Value, out post);
                    }
                    p.WaitForExit(10000);
                }
            } catch (Exception ex) { Program.Log("Compactage", ex.Message); }
            compactProc = null; compactKey = null;
            Post("compacted\n" + key + "\n" + (ok ? 1 : 0) + "\n" + pre + "\n" + post);
        }) { IsBackground = true, Name = "compact" }.Start();
    }

    static void KillAfter(Process p, int ms) {
        new Thread(() => { try { if (!p.WaitForExit(ms)) KillProc(p); } catch { } /* arbre entier : sinon les commandes lancées par Claude restent orphelines */ }) { IsBackground = true, Name = "délai" }.Start();
    }

    // ---- agrandir / réduire par les bords : on suit la souris tant que le bouton gauche est enfoncé ----
    System.Windows.Forms.Timer rszT;
    static Size SavedSize() {
        var p = Settings.Str("ChatSize", "").Split(',');
        int w, h;
        if (p.Length == 2 && int.TryParse(p[0], out w) && int.TryParse(p[1], out h)) return new Size(Math.Max(ChatW, w), Math.Max(ChatH, h));
        return new Size(ChatW, ChatH);
    }
    void StartResize(string dir) {
        if (rszT != null) return;
        ReleaseCapture();
        var start = Cursor.Position; var b0 = Bounds; var wa = Screen.FromControl(this).WorkingArea;
        Moved = true;                                                     // pendant le geste, la fenêtre ne se recale pas sur le chat
        rszT = new System.Windows.Forms.Timer { Interval = 15 };
        rszT.Tick += (s, e) => {
            if ((Control.MouseButtons & MouseButtons.Left) == 0) {
                rszT.Stop(); rszT.Dispose(); rszT = null;
                Settings.Set("ChatSize", (int)(Width / Sc) + "," + (int)(Height / Sc)); LayoutSide(); return;   // mémorisée en unités logiques (même taille apparente sur chaque écran)
            }
            var c = Cursor.Position; int dx = c.X - start.X, dy = c.Y - start.Y;
            int l = b0.Left, t = b0.Top, r = b0.Right, btm = b0.Bottom;
            int mw = MinimumSize.Width, mh = MinimumSize.Height;                 // minimum réduit sur les petits écrans (Fit)
            if (dir.Contains("w")) l = Math.Max(wa.Left, Math.Min(r - mw, b0.Left + dx));
            if (dir.Contains("e")) r = Math.Min(wa.Right, Math.Max(l + mw, b0.Right + dx));
            if (dir.Contains("n")) t = Math.Max(wa.Top, Math.Min(btm - mh, b0.Top + dy));
            if (dir.Contains("s")) btm = Math.Min(wa.Bottom, Math.Max(t + mh, b0.Bottom + dy));
            var nb = Rectangle.FromLTRB(l, t, r, btm);
            if (nb != Bounds) Bounds = nb;
        };
        rszT.Start();
    }
    public void PostTheme() { Post("theme\n" + (Settings.Bool("Light", false) ? "light" : "dark")); }
    public const int ChatW = 460, ChatH = 660;          // taille minimale (et par défaut) de la discussion
    // petit écran (portable, zoom Windows 125-150 %) : la discussion ne doit jamais dépasser la zone utile, sinon la saisie passe sous la barre des tâches
    public float Sc = 1f;                               // zoom Windows de l écran de la discussion (1,25 = 125 %)
    public void Fit(Rectangle wa) {
        Sc = Util.ScaleOf(wa);
        int mw = Math.Min((int)(ChatW * Sc), wa.Width - 16), mh = Math.Min((int)(ChatH * Sc), wa.Height - 16);
        if (MinimumSize.Width != mw || MinimumSize.Height != mh) MinimumSize = new Size(mw, mh);
        var s = SavedSize(); var want = new Size(Math.Min((int)(s.Width * Sc), wa.Width - 16), Math.Min((int)(s.Height * Sc), wa.Height - 16));
        if (Size != want) Size = want;
    }
    // ---- déplacer la fenêtre par son en-tête ; elle reprend sa place à la fermeture, sauf si elle est épinglée ----
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    public bool Moved;
    void DragWindow() {
        var before = Location;
        ReleaseCapture(); SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);   // WM_NCLBUTTONDOWN sur la barre de titre
        if (Location != before) Moved = true;
    }
    readonly System.Windows.Forms.Timer calTimer = new System.Windows.Forms.Timer { Interval = 30 * 60 * 1000 };
    // ---- volets latéraux (flèches + calendrier + dates importantes) ----
    ArrowTab tabL, tabR; CalWidget calW; UpWidget upW;
    void InitSide() {
        tabL = new ArrowTab(true); tabR = new ArrowTab(false); calW = new CalWidget(); upW = new UpWidget();
        tabL.Clicked = () => { Settings.Set("DashCal", !Settings.Bool("DashCal", false)); LayoutSide(); };
        tabR.Clicked = () => { Settings.Set("DashUp", !Settings.Bool("DashUp", false)); LayoutSide(); };
        calW.Changed = LayoutSide;
        upW.OpenSettings = () => owner.ShowSettings("manual");
        upW.Changed = LayoutSide;
        VisibleChanged += (s, e) => { WatchClicks(Visible); if (!Visible && !Pinned) { Moved = false; calW.Moved = false; upW.Moved = false; } LayoutSide(); };
        LocationChanged += (s, e) => LayoutSide(false);   // simple déplacement : on bouge les volets sans les redessiner
        SizeChanged += (s, e) => LayoutSide(false);
    }
    public void LayoutSide() { LayoutSide(true); }
    void LayoutSide(bool redraw) {
        if (tabL == null) return;
        if (!Visible) { tabL.Hide(); tabR.Hide(); calW.Hide(); upW.Hide(); return; }
        bool c = Settings.Bool("DashCal", false), u = Settings.Bool("DashUp", false);
        var wa = Screen.FromControl(this).WorkingArea;
        int mid = Top + Height / 2;
        tabL.Open = c; tabR.Open = u;
        tabL.Place(new Point(Left - (int)(30 * Sc), mid - (int)(24 * Sc)), redraw);
        tabR.Place(new Point(Right + (int)(4 * Sc), mid - (int)(24 * Sc)), redraw);
        if (c) calW.Place(calW.Moved ? calW.Location : new Point(Math.Max(wa.Left, tabL.Left - 6 - calW.Width), Math.Max(wa.Top, Math.Min(Top, wa.Bottom - calW.Height))), redraw); else calW.Hide();
        if (u) upW.Place(upW.Moved ? upW.Location : new Point(Math.Min(wa.Right - upW.Width, tabR.Right + 6), Math.Max(wa.Top, Math.Min(Top, wa.Bottom - upW.Height))), redraw); else upW.Hide();
    }
    public void ScanMail() {
        Mailbox.Scan(() => { try { BeginInvoke((Action)(() => { PostCalendars(); owner.RefreshSettings(); })); } catch { } });
        LayoutSide(); owner.RefreshSettings();
    }
    void DailyMailScan() {
        if (!(Mailbox.GmailReady || Mailbox.OutlookOn) || Mailbox.DoneToday) return;
        ScanMail();
    }

    public void PostCalendars() {
        if (InvokeRequired) { try { BeginInvoke((Action)PostCalendars); } catch { } return; }
        LayoutSide();                                                      // calendrier et examens : volets natifs (la page ne les affiche plus)
    }
    public void RefreshCalendars() { Calendars.Refresh(PostCalendars); }

    // volet d écriture accompagnée : un seul à la fois ; la discussion se range pour laisser la place au document
    AccompWindow accomp;
    public void ShowAccomp(string id) {
        if (InvokeRequired) { try { BeginInvoke((Action)(() => ShowAccomp(id))); } catch { } return; }
        if (accomp != null && !accomp.IsDisposed) accomp.Close();
        accomp = new AccompWindow(id); accomp.Show(); accomp.Activate();
        if (!Pinned) Hide();
    }

    public bool PickFolder(IWin32Window parent = null) {
        using (var d = new FolderBrowserDialog { SelectedPath = WorkDir, Description = "Dossier dans lequel Claude va travailler" }) {
            if (d.ShowDialog(parent ?? this) != DialogResult.OK) return false;
            WorkDir = d.SelectedPath;
            Settings.Set("WorkDir", WorkDir);
            Post("dir\n" + WorkDir);
            return true;
        }
    }

    void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e) {
        string m;
        try { m = e.TryGetWebMessageAsString(); } catch { return; }
        var parts = m.Split(new[] { '\n' }, 5);
        switch (parts[0]) {
            case "files":
                var paths = new List<string>();
                if (e.AdditionalObjects != null)
                    foreach (var o in e.AdditionalObjects) { var f = o as CoreWebView2File; if (f != null) paths.Add(f.Path); }
                if (paths.Count > 0) Post("paths\n" + string.Join("\n", paths.ToArray()));
                break;
            case "ready":
                pageReady = true;
                Post("pinned\n" + (Pinned ? 1 : 0)); PostTheme();
                Post("dir\n" + WorkDir); Post("name\n" + Settings.Name);
                PostCalendars(); ProbeQuota(false); Post("upd\n" + UpdJson());               // quota : mesuré seulement s'il date
                Flush(); if (Visible) Post("focus"); break;
            case "convsave": { var sp = m.Split(new[] { '\n' }, 3); if (sp.Length == 3) ConvStore.Save(sp[1], sp[2]); break; }   // convsave\n<id>\n<json>
            case "convdel": ConvStore.Delete(parts.Length > 1 ? parts[1] : ""); break;
            case "pasteimg": {                                                 // image collée (Ctrl+V) : PNG dans le dossier que Claude peut lire
                string b64 = m.Length > 9 ? m.Substring(9) : "";
                try {
                    int c = b64.IndexOf(','); if (c >= 0 && c < 100) b64 = b64.Substring(c + 1);
                    var bytes = Convert.FromBase64String(b64);
                    string f = Path.Combine(ScreenDir(), "image-collee-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".png");
                    using (var ms = new MemoryStream(bytes)) using (var img = Image.FromStream(ms)) img.Save(f, ImageFormat.Png);
                    Post("pasted\n" + f);
                } catch (Exception ex) { Program.Log("Image collée", ex.Message); Post("saveerr\nimage illisible"); }
                break;
            }
            case "remindcancel": MyReminders.Cancel(m.Length > 13 ? m.Substring(13) : ""); break;
            case "calrefresh": RefreshCalendars(); break;
            // ---- écriture accompagnée (Accomp.cs, Ecriture.cs) ----
            case "accomplist": Post("accomplist\n" + new JavaScriptSerializer().Serialize(Seances.EnCours())); break;   // séances à reprendre
            case "accompopen": if (parts.Length > 1) ShowAccomp(parts[1]); break;
            case "accompconsigne": {                                // option B : consigne du squelette, envoyée par la page comme message discret
                var f = parts.Length > 1 ? Ecriture.KindOf(parts[1]) : "";
                if (f.Length > 0) Post("accompconsigne\n" + Ecriture.ConsigneSquelette(f, ""));
                break;
            }
            case "accompseance": {                                  // réponse du squelette : bloc seance-bebene → séance enregistrée → volet ouvert
                var kr = m.Substring(m.IndexOf('\n') + 1); int nl = kr.IndexOf('\n');   // accompseance\n<clé de la conversation>\n<réponse>
                if (nl < 0) break;
                string key = kr.Substring(0, nl), err; var s = Seances.FromReply(kr.Substring(nl + 1), out err);
                if (s == null) { Post("accompko\n" + key + "\n" + err); break; }
                var manque = new List<string>();
                try { manque = Seances.Manquants(s); } catch (Exception ex) { Program.Log("Accompagnement", ex.Message); }
                Post("accompok\n" + key + "\n" + s["titre"] + "\n" + string.Join(", ", manque.ToArray()));
                ShowAccomp((string)s["id"]);
                break;
            }
            case "pin": Pinned = parts.Length > 1 && parts[1] == "1"; Settings.Set("Pinned", Pinned); break;
            case "sid": owner.SessionId = parts.Length > 1 ? parts[1] : ""; break;
            case "terminal": owner.OpenTerminal(true); break;
            case "settings": settingsAsked = DateTime.Now; owner.ShowSettings(parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null); break;   // ouverts depuis la discussion : elle reste ouverte
            case "hide": Hide(); break;
            case "title": {                                                    // title\n<id conversation>\n<extrait>
                int i1 = m.IndexOf('\n'), i2 = i1 < 0 ? -1 : m.IndexOf('\n', i1 + 1);
                if (i2 > 0) MakeTitle(m.Substring(i1 + 1, i2 - i1 - 1), m.Substring(i2 + 1));
                break; }
            case "savetxt": {                                                  // savetxt\n<nom sans extension>\n<texte>
                var sp = m.Split(new[] { '\n' }, 3);
                if (sp.Length == 3) try { Post("saved\n" + SaveTxt(sp[1], sp[2])); } catch (Exception ex) { Program.Log("Téléchargement", ex.Message); Post("saveerr\n" + ex.Message); }
                break; }
            case "reveal": { string pth = m.Length > 7 ? m.Substring(7) : ""; if (File.Exists(pth)) try { Process.Start("explorer.exe", "/select,\"" + pth + "\""); } catch { } break; }
            case "copy": { string txt = m.Length > 5 ? m.Substring(5) : ""; if (txt.Length > 0) try { Clipboard.SetText(txt); } catch (Exception ex) { Program.Log("Copie", ex.Message); } break; }
            case "drag": DragWindow(); break;
            case "resize": StartResize(parts.Length > 1 ? parts[1] : "se"); break;
            case "compact": Compact(parts.Length > 1 ? parts[1] : "", parts.Length > 2 ? parts[2] : ""); break;   // compact\n<clé>\n<sid>
            case "updcheck": CheckUpdate(); break;
            case "updseen": Settings.Set("UpdatedShown", ""); break;
            case "updopen": try { Process.Start(Updater.Url.Length > 0 ? Updater.Url : "https://github.com/" + Updater.Repo + "/releases"); } catch { } break;
            case "updinstall":
                Post("updstatus\nbusy\nTéléchargement de Bébène " + Updater.Latest + "…");
                new Thread(() => {
                    string err = null;
                    try { Updater.Install(); } catch (Exception ex) { err = ex.Message; Program.Log("Mise à jour", ex.ToString()); }
                    if (err != null) { Post("updstatus\nerr\n" + err); return; }
                    Post("updstatus\nrestart\n");
                    try { BeginInvoke((Action)(() => owner.Quit())); } catch { }
                }) { IsBackground = true, Name = "maj" }.Start();
                break;
            case "quotaprobe": ProbeQuota(false); break;
            case "folder": PickFolder(); break;
            case "projects": PostProjects(); break;
            case "mode":                                   // mode\n<flash 0/1>\n<projet>
                Flash = parts.Length > 1 && parts[1] == "1";
                Project = parts.Length > 2 ? SafeName(parts[2]) : "";
                Post("dir\n" + CurrentDir()); break;
            case "newproject": {
                string n = SafeName(parts.Length > 1 ? parts[1] : "");
                if (n.Length == 0) break;
                string d = Path.Combine(ProjectsDir, n);
                try {
                    Directory.CreateDirectory(d);
                    SetArchived(n, false);                                   // dossier vide : aucun NOTES.md créé sans demande de l'utilisateur
                } catch (Exception ex) { Program.Log("Projet", ex.ToString()); break; }
                PostProjects();
                Post("project\n" + n);
                break;
            }
            case "ensureproject": {                                             // la reponse annonce un projet : il existe dans le menu #
                string n = SafeName(parts.Length > 1 ? parts[1] : "");
                if (n.Length == 0 || n == "claude-companion") break;
                try { Directory.CreateDirectory(Path.Combine(ProjectsDir, n)); } catch (Exception ex) { Program.Log("Projet", ex.Message); }
                SetArchived(n, false);                                          // on y retravaille : il revient dans le menu
                PostProjects();
                break;
            }
            case "projorg": SaveOrg(m.Length > 8 ? m.Substring(8) : ""); break;          // projorg\n<json>
            case "projrename": {                                                // projrename\n<ancien>\n<nouveau>
                string nn, err = RenameProject(parts.Length > 1 ? parts[1] : "", parts.Length > 2 ? parts[2] : "", out nn);
                if (err.Length > 0) Post("projerr\n" + err);
                else { if (Project == SafeName(parts[1])) Project = nn; Post("projrenamed\n" + SafeName(parts[1]) + "\n" + nn); }
                PostProjects();
                break;
            }
            case "projopen": {
                string n = SafeName(parts.Length > 1 ? parts[1] : ""), d = Path.Combine(ProjectsDir, n);
                if (n.Length > 0 && Directory.Exists(d)) try { Process.Start("explorer.exe", Util.Quote(d)); } catch { }
                break;
            }
            // ---- carnet de bord (Carnet.cs) : <projet>\n<cible> ; cible "" = carnet du projet, sinon nom de l étude ----
            case "carnetlist": case "carnetnew": case "carnetopen": case "carnetnote": {
                string pj = SafeName(parts.Length > 1 ? parts[1] : ""), et = parts.Length > 2 ? parts[2] : "";
                if (pj.Length == 0 || !Directory.Exists(Path.Combine(ProjectsDir, pj))) break;
                string cmd = parts[0];
                ThreadPool.QueueUserWorkItem(_ => {
                    try {
                        if (cmd == "carnetnew") { Carnet.Export(Carnet.Ensure(pj, et)); }
                        else if (cmd == "carnetnote" && parts.Length > 3) { string md = Carnet.Ensure(pj, et); Carnet.Note(md, string.Join("\n", parts, 3, parts.Length - 3)); Carnet.Export(md); }
                        else if (cmd == "carnetopen") {
                            string md = Carnet.Ensure(pj, et);
                            bool ok = Carnet.Export(md);              // Word déjà ouvert dessus : on ouvre quand même (il montre la version d avant)
                            Process.Start(new ProcessStartInfo(Carnet.Docx(md)) { UseShellExecute = true });
                            if (!ok) Post("carnetmsg\nLe carnet est déjà ouvert dans Word : ferme-le et rouvre-le pour voir les derniers ajouts.");
                        }
                        Post("carnetlist\n" + new JavaScriptSerializer().Serialize(new Dictionary<string, object> {
                            { "projet", pj }, { "existe", Carnet.Exists(pj) }, { "etudes", Carnet.Etudes(pj) } }));
                    } catch (Exception ex) { Program.Log("Carnet", ex.Message); Post("carnetmsg\nCarnet : " + ex.Message); }
                });
                break;
            }
            case "carnet": {                                        // carnet\n<clé>\n<projet>\n<cible>\n<JSON {q, a, t}> : après un échange
                if (parts.Length < 5) break;
                string key = parts[1], pj = SafeName(parts[2]), cible = parts[3], js = string.Join("\n", parts, 4, parts.Length - 4);
                if (pj.Length == 0 || cible == "-") break;
                if (cible == "?") { if (!Carnet.Exists(pj)) break; cible = ""; }   // défaut : le carnet du projet, seulement s il existe déjà
                if (cible == "*") cible = "";
                ThreadPool.QueueUserWorkItem(_ => {
                    try {
                        var o = new JavaScriptSerializer().DeserializeObject(js) as Dictionary<string, object>;
                        if (o == null) return;
                        Func<string, string> g = k => o.ContainsKey(k) && o[k] != null ? o[k].ToString() : "";
                        string r = Carnet.Add(pj, cible, g("t"), g("q"), g("a"), (mo, sys, pr) => AccompWindow.Ask(mo, sys, pr, 120000));
                        if (r.Length > 0) Post("carnetok\n" + key + "\n" + r + "\n" + pj + "\n" + cible);
                    } catch (Exception ex) { Program.Log("Carnet", ex.Message); }
                });
                break;
            }
            case "projarch":                                                    // projarch\n<nom>\n1 | 0
                SetArchived(parts.Length > 1 ? parts[1] : "", parts.Length > 2 && parts[2] == "1");
                PostProjects(); break;
            case "projdel": {
                string n = DeleteProject(parts.Length > 1 ? parts[1] : "");
                if (n.Length > 0) Post("projdeleted\n" + n);
                PostProjects(); break;
            }
            case "forget": Forget(parts.Length > 1 ? parts[1] : ""); break;
            case "notes": Post("notes\n" + Notes.Json()); break;
            case "notenew": Notes.New(); break;
            case "noteshow": Notes.Show(parts.Length > 1 ? parts[1] : ""); break;
            case "notehide": Notes.Hide(parts.Length > 1 ? parts[1] : ""); break;
            case "notedel": Notes.Delete(parts.Length > 1 ? parts[1] : ""); break;
            case "alwaysallow": AddAutoAllow(parts.Length > 1 ? parts[1] : ""); break;          // « Toujours » sur une carte de fin de tour
            case "permreply": { var sp = m.Split(new[] { '\n' }, 5); if (sp.Length >= 4) PermReply(sp[1], sp[2], sp[3], sp.Length == 5 ? sp[4] : ""); break; }
            case "inject": { var sp = m.Split(new[] { '\n' }, 3); if (sp.Length == 3) Inject(sp[1], sp[2]); break; }   // inject\n<clé>\n<texte> : ajout pendant la tâche
            case "stop": StopRun(parts.Length > 1 ? parts[1] : ""); break;                       // stop\n<clé>
            case "drop": DropRun(parts.Length > 1 ? parts[1] : ""); break;                   // drop\n<clé> : conversation supprimée
            case "calm": Calm(parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null); break;   // question / demande abandonnée
            case "modelhint": {                            // modelhint\n<clé>\n<modèle>\n<effort> : imposé pour le PROCHAIN message de cette conversation
                if (parts.Length > 3 && Regex.IsMatch(parts[2], "^[a-z0-9.-]+$") && (parts[3].Length == 0 || Array.IndexOf(Efforts, parts[3]) >= 0))
                    lock (hints) hints[parts[1]] = new[] { parts[2], parts[3] };
                break;
            }
            case "style": {                                // style\n<clé>\n<direct|explique|revision> : manière de répondre de la conversation, envoyé avant chaque send
                var sp = m.Split(new[] { '\n' }, 3);
                if (sp.Length == 3 && Regex.IsMatch(sp[2], "^(direct|explique|revision)$")) lock (styles) styles[sp[1]] = sp[2];
                break;
            }
            case "verif": {                                // verif\n<clé>\n<0|1> : vérificateur (chasseur de bugs) de la conversation, envoyé avant chaque send
                var sp = m.Split(new[] { '\n' }, 3);
                if (sp.Length == 3) lock (verifs) { if (sp[2] == "1") verifs.Add(sp[1]); else verifs.Remove(sp[1]); }
                break;
            }
            case "send": {                                 // send\n<clé>\n<auto>\n<sid>\n<autorisés>\n<flash>\n<projet>\n<texte>
                var sp = m.Split(new[] { '\n' }, 8);
                if (sp.Length == 8) Send(sp[1], sp[7], sp[2] == "1", sp[3], sp[4], sp[5] == "1", sp[6]);
                break;
            }
            case "progress": {                             // progress\n<clé>\n<fait>\n<total> (liste d étapes TodoWrite)
                Runner pr; int dn, tt;
                if (parts.Length > 3 && runners.TryGetValue(parts[1], out pr) && int.TryParse(parts[2], out dn) && int.TryParse(parts[3], out tt)) { pr.Done = dn; pr.Total = tt; UpdateCat(false, 0); }
                break;
            }
            case "notify": {                               // notify\n<type>\n<actif 0/1>\n<clé>\n<titre>
                var sp = m.Split(new[] { '\n' }, 5);
                if (sp.Length == 5 && (!Visible || sp[2] != "1")) owner.Notify(sp[1], sp[4], sp[3]);
                break;
            }
        }
    }

    // « Arrêter » : tue Claude ET les commandes qu'il a lancées (sinon elles continuent en fond)

    // ---- Gardien : Bébène ne peut pas modifier son propre programme (code, installation, réglages, données) ----
    // Chaque conversation de Bébène charge un hook PreToolUse qui bloque toute écriture ou commande visant Bébène.
    // Seul Claude Code lancé par l'utilisateur dans le terminal (sans ce hook) fait évoluer Bébène.
    // Le hook est ClaudeCompanion.exe --garde (≈ 0,1 s par action ; l ancien script PowerShell coûtait ≈ 0,7 s à CHAQUE action).
    static readonly string[] Guarded = { "claudehub/projets/claude-companion", "claude-companion", "claudecompanion", "claudehub/.bebene" };
    public static int Guard() {
        string s = "", tool = "", file = "", cmd = "", run = Environment.GetEnvironmentVariable("BEBENE_RUN") ?? "";
        try {
            string json = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)).ReadToEnd();
            var o = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json) as Dictionary<string, object>;
            if (o == null) return 0;
            object tn; if (o.TryGetValue("tool_name", out tn)) tool = Convert.ToString(tn);
            var t = o.ContainsKey("tool_input") ? o["tool_input"] as Dictionary<string, object> : null;
            var sb = new StringBuilder();
            if (t != null) foreach (var k in new[] { "command", "file_path", "notebook_path", "path" }) { object v; if (t.TryGetValue(k, out v)) sb.Append(Convert.ToString(v)).Append(' '); }
            if (t != null) { object v; if (t.TryGetValue("file_path", out v) || t.TryGetValue("notebook_path", out v)) file = Convert.ToString(v); if (t.TryGetValue("command", out v)) cmd = Convert.ToString(v); }
            object cwd; if (o.TryGetValue("cwd", out cwd)) { sb.Append(Convert.ToString(cwd)); if (file.Length > 0 && !Path.IsPathRooted(file)) try { file = Path.Combine(Convert.ToString(cwd), file); } catch { } }
            s = sb.ToString().Replace('\\', '/').ToLowerInvariant();
        } catch { return 0; }
        foreach (var p in Guarded) if (s.Contains(p))
            return Refuse("Bloqué : Bébène ne peut pas modifier son propre programme, ses réglages ou ses données. Pour faire évoluer Bébène, utilise Claude Code dans le terminal.");
        string doc = DocLock(tool, file, cmd, run);
        if (doc != null)
            return Refuse("Bloqué (PRÉPARER AVANT DE PRODUIRE) : " + doc + " L'utilisateur n'a pas demandé explicitement ce fichier. Réponds dans la discussion ; "
                + "pour un document, propose un plan court et termine par le bloc bebene-pret : il cliquera « Produire le fichier ». Ne contourne pas ce blocage (autre commande, autre extension, autre dossier).");
        return 0;
    }
    static int Refuse(string msg) {
        var b = Encoding.UTF8.GetBytes(msg + "\n");
        using (var e = Console.OpenStandardError()) e.Write(b, 0, b.Length);
        return 2;
    }

    // ---- verrou « préparer avant de produire » ----
    // La consigne seule ne suffisait pas : Claude créait vite un document. Dans une conversation de Bébène (variable BEBENE_RUN = id du runner),
    // un NOUVEAU fichier de résultat n est permis que si le tour en cours l autorise (fichier produire\<run>, écrit par Send quand la demande est explicite
    // ou après « Produire le fichier », effacé à la fin du tour). Retoucher un fichier existant reste libre.
    static readonly Regex DocExt = new Regex(@"\.(docx?|pptx?|xlsx?|odt|odp|ods|rtf|pdf|tex|md|txt)$", RegexOptions.IgnoreCase);
    static readonly Regex DocCmd = new Regex(@"\b(Documents|Presentations|Workbooks)\.Add\s*\(|\bpandoc\b[^|;&\n]*\s(-o|--output)\b", RegexOptions.IgnoreCase);
    public static string PermitDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeCompanion", "produire"); } }
    static string DocLock(string tool, string file, string cmd, string run) {
        if (!Regex.IsMatch(run, "^[0-9a-f]{32}$") || !Settings.Bool("Prepare", true)) return null;   // hors conversation de Bébène, ou réglage coupé
        string why = null;
        if ((tool == "Write" || tool == "NotebookEdit") && file.Length > 0 && DocExt.IsMatch(file) && !File.Exists(file) && !DocFree(file))
            why = "pas de nouveau fichier « " + Path.GetFileName(file) + " ».";
        else if ((tool == "Bash" || tool == "PowerShell") && DocCmd.IsMatch(cmd))
            why = "pas de nouveau document créé par commande.";
        if (why == null || File.Exists(Path.Combine(PermitDir, run))) return null;
        return why;
    }
    // fichiers toujours permis : mémoire du projet et ClaudeHub, configuration de Claude, fichiers de travail temporaires
    static bool DocFree(string file) {
        string f = file.Replace('\\', '/').ToLowerInvariant(), tmp = Path.GetTempPath().Replace('\\', '/').ToLowerInvariant().TrimEnd('/') + "/";
        return f.EndsWith("/notes.md") || f.Contains("/claudehub/memoire/") || f.Contains("/claudehub/journal/") || f.Contains("/.claude/")
            || f.Contains("/bebenetravail/") || f.Contains("/appdata/local/temp/") || f.StartsWith(tmp);
    }
    // autorisation du tour en cours (Send / fin du tour)
    public static void Permit(string run, bool on) {
        try {
            string f = Path.Combine(PermitDir, run);
            if (on) { Directory.CreateDirectory(PermitDir); File.WriteAllText(f, DateTime.Now.ToString("s")); }
            else if (File.Exists(f)) File.Delete(f);
        } catch (Exception ex) { Program.Log("Permis", ex.Message); }
    }
    // demande explicite d un fichier : verbe de production + type de fichier, ou feu vert après un plan (« vas-y », bouton Produire)
    static readonly Regex AskFile = new Regex(
        @"\b(fais|faites|fait|faire|génère|générer|genere|generer|produis|produire|crée|créer|cree|creer|écris|écrire|ecris|ecrire|rédige|rédiger|redige|rediger|exporte|exporter|enregistre|enregistrer|sauvegarde|sauvegarder|convertis|convertir|compile|compiler|mets|mettre)\b[^.?!\n]{0,80}\b(fichier|document|docx?|word|pdf|pptx?|powerpoint|présentation|presentation|diapos?|diaporama|slides?|excel|xlsx|classeur|tableur|latex|tex|markdown|txt|[\w-]+\.(docx?|pptx?|xlsx?|pdf|tex|md|txt|odt|rtf))\b"
        + @"|\b(en|au format|sous forme de)\s+(word|pdf|docx|pptx|powerpoint|excel|latex|markdown)\b"
        + @"|^\s*(ok\s*,?\s*|oui\s*,?\s*|parfait\s*,?\s*)?(vas[- ]y|go|fais[- ]le|fais[- ]la|génère[- ]le|produis[- ]le|lance[- ]toi|c'?est parti|le plan est bon)\b"
        + @"|MODE ACCOMPAGNEMENT, étape « squelette »",
        RegexOptions.IgnoreCase | RegexOptions.Multiline);
    public static bool AsksForFile(string text) { return AskFile.IsMatch(text ?? ""); }
    static string guardSettings;
    public static string GuardSettings() {
        if (guardSettings != null && File.Exists(guardSettings)) return guardSettings;
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeCompanion");
        Directory.CreateDirectory(dir);
        string js = Path.Combine(dir, "garde-settings.json");
        try { File.Delete(Path.Combine(dir, "garde.ps1")); } catch { }   // ancien gardien PowerShell
        var hook = new Dictionary<string, object> { { "type", "command" }, { "timeout", 15 },
            { "command", "\"" + Application.ExecutablePath.Replace('\\', '/') + "\" --garde" } };
        var settings = new Dictionary<string, object> { { "hooks", new Dictionary<string, object> { { "PreToolUse", new object[] {
            new Dictionary<string, object> { { "matcher", "Edit|Write|MultiEdit|NotebookEdit|Bash|PowerShell" }, { "hooks", new object[] { hook } } } } } } } };
        File.WriteAllText(js, new JavaScriptSerializer().Serialize(settings), new UTF8Encoding(false));
        return guardSettings = js;
    }

    // ---- équipe d agents ----
    // Deux aides sur Haiku (rapide, bon marché) : le chercheur (web, dossiers) et le lecteur (longs documents). Ils lisent beaucoup
    // et ne renvoient qu un résumé court : le modèle principal garde un contexte léger (moins de tokens à chaque tour, cache intact)
    // et plusieurs aides travaillent en parallèle. Le gardien (hooks de --settings) s applique aussi à leurs outils.
    const string TeamRule = " ÉQUIPE : tu as des aides à lancer avec l'outil Agent. Deux plus rapides et moins chers que toi : « chercheur » (recherche sur le web "
        + "ou dans des dossiers de fichiers) et « lecteur » (extraire d'un ou plusieurs longs documents, PDF, cours, rapports, seulement ce qui répond à la question). "
        + "Et « redacteur » (Sonnet) pour PRODUIRE vite un gros résultat en plusieurs parties indépendantes, une fois le plan validé (plusieurs fichiers, "
        + "ou un long document d'au moins 3 grandes sections) : prépare d'abord toi-même la structure commune, puis un rédacteur par partie EN PARALLÈLE, "
        + "chacun avec le plan complet, SA partie, le style à suivre et SON propre fichier (section LaTeX incluse par \\input, ou texte de section dans "
        + "%TEMP%\\BebeneTravail\\sections pour un Word ou un PowerPoint que tu assembles), puis assemble et vérifie toi-même. "
        + "Pas de rédacteur pour un petit document, une retouche ni le mode accompagnement. "
        + "Délègue quand il faut lire ou chercher BEAUCOUP (plusieurs pages web, plusieurs fichiers, un long PDF) : lance-les EN PARALLÈLE (plusieurs appels Agent dans le "
        + "même message, un par sujet ou par document, avec une consigne précise : quoi chercher, où, pour quoi faire), puis fais toi-même la synthèse et la réponse. "
        + "Ne délègue PAS une question simple, une lecture courte, une petite modification de fichier ni une décision : ce serait plus lent et plus cher. "
        + "VÉRIFICATEUR : seulement si le message contient [Vérificateur : actif] et que tu crées ou modifies du code, un script, des formules ou un fichier technique, "
        + "lance « verificateur » après chaque étape importante (pas pour une petite retouche) ET avant d'annoncer que c'est fini, avec une consigne précise : "
        + "fichiers touchés, ce que le code doit faire, comment compiler ou tester. Il peut tourner en même temps qu'un autre agent. Corrige les problèmes "
        + "confirmés, puis relance-le sur la correction (2 fois au plus). Dis à l'utilisateur en une ligne ce qu'il a trouvé et corrigé. Sans ce marqueur, ne le lance pas. "
        + "N'utilise pas d'autre type d'agent que ces quatre-là.";
    static string agentsFile;
    public static string AgentsFile() {
        if (agentsFile != null && File.Exists(agentsFile)) return agentsFile;
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeCompanion");
        Directory.CreateDirectory(dir);
        string commun = "Tu travailles pour un autre assistant qui rédigera la réponse finale : ton résultat n'est pas montré tel quel à l'utilisateur. "
            + "Réponds en français. Ne crée, n'écris et ne modifie AUCUN fichier. Va vite : lance en parallèle les recherches ou lectures indépendantes. "
            + "Ta réponse finale est COURTE et DENSE (300 mots au plus, en puces) : seulement les faits utiles à la consigne, chiffres et termes exacts, "
            + "chaque point avec sa source. Si tu ne trouves pas, dis-le en une ligne. Pas d'introduction ni de conclusion.";
        var agents = new Dictionary<string, object> {
            { "chercheur", new Dictionary<string, object> {
                { "description", "Recherche rapide et bon marché sur le web ou dans des dossiers de fichiers ; renvoie un résumé court avec les sources. À lancer à plusieurs en parallèle pour des sujets différents." },
                { "model", "haiku" },
                { "tools", new[] { "WebSearch", "WebFetch", "Read", "Grep", "Glob", "Bash" } },
                { "prompt", "Tu es le chercheur de l'équipe de Bébène. Cherche ce que demande la consigne (web : WebSearch puis WebFetch des 2 à 4 meilleures pages ; "
                    + "documents d'un dossier (PDF, Word, PowerPoint) : D'ABORD \"" + Docs.Tool("cherche") + "\" \"<dossier>\" mots clés (index local, pages et extraits), puis lis seulement les pages utiles ; "
                    + "autres fichiers : Glob et Grep d'abord, puis Read des seuls passages utiles). Bash sert UNIQUEMENT à cherche.cmd, carte.cmd, lire.cmd et pdftotext. Source = URL, chemin:ligne ou fichier et page. " + commun } } },
            { "lecteur", new Dictionary<string, object> {
                { "description", "Lit un ou plusieurs longs documents (PDF, Word, cours, rapports, gros fichiers) et n'en extrait que ce qui répond à la consigne. Un lecteur par document, en parallèle." },
                { "model", "haiku" },
                { "tools", new[] { "Read", "Grep", "Glob", "Bash" } },
                { "prompt", "Tu es le lecteur de l'équipe de Bébène. Lis le ou les documents indiqués. Long document ou dossier : repère D'ABORD les pages utiles avec \"" + Docs.Tool("cherche") + "\" \"<dossier du document>\" mots clés (index local, gratuit). PDF : \"" + Docs.Tool("lire") + "\" \"fichier.pdf\" 12-15 (pages utiles, y compris les pages scannées lues par OCR), ou `pdftotext -layout \"fichier.pdf\" -` (sortie à l'écran, "
                    + "jamais de fichier), ou Read avec les pages utiles seulement. Word : Read ou une commande qui affiche le texte. Bash sert UNIQUEMENT à lire. "
                    + "Source = fichier et page ou section. " + commun } } },
            { "redacteur", new Dictionary<string, object> {
                { "description", "Rédige UNE partie d'un gros document ou un fichier d'un ensemble, selon un plan validé, dans le fichier qu'on lui indique. Plusieurs rédacteurs en parallèle, un par partie." },
                { "model", "sonnet" },
                { "tools", new[] { "Read", "Write", "Edit", "Glob", "Grep", "Bash" } },
                { "prompt", "Tu es le rédacteur de l'équipe de Bébène. Un autre assistant t'a confié une partie d'un document selon un plan validé : rédige-la en entier, "
                    + "en français sauf consigne contraire, dans le style et le format demandés. Écris UNIQUEMENT dans le ou les fichiers indiqués par la consigne : "
                    + "aucun autre fichier, ne touche pas aux parties des autres, ne compile pas, n'assemble pas, n'ouvre rien. Lis les sources utiles en une fois. "
                    + "N'invente ni chiffre ni référence : marque [À VÉRIFIER] ce qui manque. Ta réponse finale tient en 3 lignes : fichier écrit, ce qui est fait, "
                    + "problème éventuel. Ton résultat n'est pas montré tel quel à l'utilisateur." } } },
            { "verificateur", new Dictionary<string, object> {
                { "description", "Chasseur de bugs : relit le code ou les fichiers produits, compile et lance les tests, et renvoie les problèmes trouvés. Ne modifie rien." },
                { "model", "sonnet" },
                { "tools", new[] { "Read", "Grep", "Glob", "Bash" } },
                { "prompt", "Tu es le vérificateur de l'équipe de Bébène : tu cherches les BUGS dans le travail d'un autre assistant, avant qu'il ne le déclare fini. "
                    + "Ne crée, n'écris et ne modifie AUCUN fichier du projet (Bash sert à compiler, lancer les tests ou un essai court, lire). "
                    + "Lis les fichiers indiqués et ce qui les appelle. Compile et lance les tests s'il y en a. Cherche : erreurs de logique, cas limites, "
                    + "plantages, données perdues, sécurité, oublis par rapport à la consigne, incohérences entre fichiers. Pas de remarque de style ni de goût. "
                    + "Ne signale que ce dont tu es sûr ou presque, et vérifie chaque point avant de le rapporter. Réponds en français, COURT (300 mots au plus) : "
                    + "une puce par problème, du plus grave au moins grave : fichier:ligne, le problème, le cas qui le déclenche, la correction proposée. "
                    + "Indique ce que tu as exécuté et le résultat. Rien trouvé : « RAS » et ce que tu as vérifié, en une ligne." } } },
        };
        string js = Path.Combine(dir, "agents.json");
        File.WriteAllText(js, new JavaScriptSerializer().Serialize(agents), new UTF8Encoding(false));
        return agentsFile = js;
    }

    // ---- skills chargées à la demande ----
    // Le savoir-faire (documents, préparation d un fichier, rédaction naturelle) n est utile que pour certaines demandes : il quitte le persona
    // (envoyé à CHAQUE tour) pour des skills que Claude Code ne lit que si besoin. Sources : skills-bebene\*.md, embarquées dans l exe
    // (ressources « skill.<nom>.md », voir build.ps1) ; Bébène les écrit dans ~/.claude/skills au premier lancement de Claude (si elles ont changé).
    const string DocSkill = "documents-bebene", PrepSkill = "preparer-document", StyleSkill = "ecrire-naturel";
    static bool skillsOk;
    public static void EnsureSkills() {
        if (skillsOk) return;
        try {
            var asm = System.Reflection.Assembly.GetExecutingAssembly();
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "skills");
            foreach (string res in asm.GetManifestResourceNames()) {
                if (!res.StartsWith("skill.") || !res.EndsWith(".md")) continue;
                string name = res.Substring(6, res.Length - 9), txt;
                using (var s = asm.GetManifestResourceStream(res)) using (var rd = new StreamReader(s, Encoding.UTF8)) txt = rd.ReadToEnd().Replace("\r\n", "\n");
                string dir = Path.Combine(root, name), f = Path.Combine(dir, "SKILL.md");
                if (!File.Exists(f) || File.ReadAllText(f, Encoding.UTF8).Replace("\r\n", "\n") != txt) {
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(f, txt, new UTF8Encoding(false));
                }
            }
            skillsOk = true;
        } catch (Exception ex) { Program.Log("Skill", ex.Message); }
    }

    // « Regarder l'écran » : capture de la fenêtre que l'utilisateur avait devant lui (même si la discussion la recouvre),
    // ou de tout l'écran. Claude lance ce script puis lit l'image. Hors des dossiers de Bébène (le gardien bloquerait la commande).
    const string ScreenScript =
        "param([long]$Hwnd = 0, [switch]$Ecran)\r\n" +
        "Add-Type -AssemblyName System.Drawing, System.Windows.Forms\r\n" +
        "Add-Type -TypeDefinition @'\r\n" +
        "using System; using System.Runtime.InteropServices;\r\n" +
        "public static class BW {\r\n" +
        "  [DllImport(\"user32.dll\")] public static extern bool SetProcessDPIAware();\r\n" +
        "  [DllImport(\"user32.dll\")] public static extern bool IsWindow(IntPtr h);\r\n" +
        "  [DllImport(\"user32.dll\")] public static extern bool IsIconic(IntPtr h);\r\n" +
        "  [DllImport(\"user32.dll\")] public static extern bool GetWindowRect(IntPtr h, out RECT r);\r\n" +
        "  [DllImport(\"user32.dll\")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);\r\n" +
        "  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }\r\n" +
        "}\r\n" +
        "'@\r\n" +
        "[BW]::SetProcessDPIAware() | Out-Null\r\n" +
        "$dir = Join-Path $env:TEMP 'BebeneEcran'; New-Item -ItemType Directory -Force $dir | Out-Null\r\n" +
        "$out = Join-Path $dir 'ecran.png'; $h = [IntPtr]$Hwnd; $bmp = $null; $quoi = 'tout l ecran'\r\n" +
        "if (-not $Ecran -and $Hwnd -ne 0 -and [BW]::IsWindow($h) -and -not [BW]::IsIconic($h)) {\r\n" +
        "  $r = New-Object BW+RECT; [BW]::GetWindowRect($h, [ref]$r) | Out-Null\r\n" +
        "  $w = $r.R - $r.L; $hh = $r.B - $r.T\r\n" +
        "  if ($w -gt 50 -and $hh -gt 50) {\r\n" +
        "    $bmp = New-Object Drawing.Bitmap $w, $hh; $g = [Drawing.Graphics]::FromImage($bmp); $dc = $g.GetHdc()\r\n" +
        "    $ok = [BW]::PrintWindow($h, $dc, 2); $g.ReleaseHdc($dc); $g.Dispose()\r\n" +
        "    if ($ok) { $quoi = 'la fenetre active' } else { $bmp.Dispose(); $bmp = $null }\r\n" +
        "  }\r\n" +
        "}\r\n" +
        "if (-not $bmp) {\r\n" +
        "  $v = [Windows.Forms.SystemInformation]::VirtualScreen\r\n" +
        "  $bmp = New-Object Drawing.Bitmap $v.Width, $v.Height; $g = [Drawing.Graphics]::FromImage($bmp)\r\n" +
        "  $g.CopyFromScreen($v.Left, $v.Top, 0, 0, $bmp.Size); $g.Dispose()\r\n" +
        "}\r\n" +
        "if ($bmp.Width -gt 1280) {\r\n" +
        "  $s = 1280 / $bmp.Width; $sm = New-Object Drawing.Bitmap 1280, ([int]($bmp.Height * $s))\r\n" +
        "  $g = [Drawing.Graphics]::FromImage($sm); $g.InterpolationMode = 'HighQualityBicubic'; $g.DrawImage($bmp, 0, 0, $sm.Width, $sm.Height); $g.Dispose()\r\n" +
        "  $bmp.Dispose(); $bmp = $sm\r\n" +
        "}\r\n" +
        "$bmp.Save($out, [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()\r\n" +
        "Write-Output \"Capture de $quoi : $out (lis cette image ; si elle est vide ou ne montre qu un logo, relance avec -Ecran a la place de -Hwnd)\"\r\n";
    static string screenScript;
    public static string ScreenTool() {
        if (screenScript != null && File.Exists(screenScript)) return screenScript;
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BebeneOutils");
        Directory.CreateDirectory(dir);
        string ps1 = Path.Combine(dir, "ecran.ps1");
        File.WriteAllText(ps1, ScreenScript, new UTF8Encoding(true));
        return screenScript = ps1;
    }
    public static string ScreenDir() { string d = Path.Combine(Path.GetTempPath(), "BebeneEcran"); Directory.CreateDirectory(d); return d; }
    public static string ScreenCommand(long hwnd) {
        return "powershell -NoProfile -ExecutionPolicy Bypass -File \"" + ScreenTool().Replace('\\', '/') + "\"" + (hwnd != 0 ? " -Hwnd " + hwnd : " -Ecran");
    }

    // ---- tâches en parallèle : une session Claude gardée ouverte par conversation (--input-format stream-json) ----
    // Chaque message part dans la session de SA conversation ; jusqu à MaxBusy conversations travaillent en même temps.
    // Une session reste ouverte entre deux messages (pas de redémarrage = réponse plus rapide), et se ferme après 10 min sans rien.
    // Si les réglages de lancement changent (autorisations, mode autonome, modèle…), la session est relancée avec --resume.
    class Runner {
        public string Key, Sig = "", Model = "", HandKind = ""; public bool Busy, Asking, Hand, Stopping, Lite, LowEffort, Forgotten; public int Done, Total;
        public int Sent, Seen;                             // messages envoyés dans le tour / repris par Claude (écho --replay-user-messages)
        public bool Cave;                                  // Caveman actif dans ce processus (seulement en style Direct)
        public readonly string RunId = Guid.NewGuid().ToString("N");   // BEBENE_RUN du processus : autorisation de produire un fichier (verrou du gardien)
        public string Dir = "";                            // dossier de travail de la session (où Claude Code range son .jsonl)
        public long Stamp;                                 // date de la copie de la session dans le hub, vue par ce PC (SessionSync)
        public readonly List<string> Held = new List<string>();   // ajouts gardés jusqu au prochain outil ou à la fin du tour (écrits pendant la réflexion, Claude abandonnait la 1re demande)
        public bool Auto; public readonly HashSet<string> Granted = new HashSet<string>(); public readonly Dictionary<string, object[]> Pending = new Dictionary<string, object[]>();
        public readonly object InLock = new object();
        public Process P; public readonly StringBuilder Err = new StringBuilder(); public DateTime Used = DateTime.Now, FlagAt = DateTime.MinValue;
    }
    readonly Dictionary<string, Runner> runners = new Dictionary<string, Runner>();
    readonly Dictionary<string, string> styles = new Dictionary<string, string>();
    readonly HashSet<string> verifs = new HashSet<string>();                       // clés de conversation avec le vérificateur actif (pastille 🐞 de la page)   // clé de conversation → direct / explique / revision (pastille de la page)
    const int MaxBusy = 3;
    public bool AnyBusy { get { foreach (var r in runners.Values) if (r.Busy) return true; return false; } }
    readonly System.Windows.Forms.Timer idleT = new System.Windows.Forms.Timer { Interval = 60000 };
    void InitRunners() {
        try { if (Directory.Exists(PermitDir)) foreach (var f in Directory.GetFiles(PermitDir)) File.Delete(f); } catch { }   // autorisations restées d une session précédente
        idleT.Tick += (s, e) => {
            FreeWebIfIdle();
            foreach (var r in new List<Runner>(runners.Values)) {
                if (!r.Busy && r.P != null && (DateTime.Now - r.Used).TotalMinutes > 10) Retire(r);           // session endormie : libère la mémoire
                if ((r.Asking || r.Hand) && !r.Busy && (DateTime.Now - r.FlagAt).TotalMinutes > 30) { r.Asking = r.Hand = false; UpdateCat(false, 0); }
            }
        };
        idleT.Start();
    }
    static void KillProc(Process p) {
        if (p == null) return;
        try { Process.Start(new ProcessStartInfo("taskkill", "/T /F /PID " + p.Id) { CreateNoWindow = true, UseShellExecute = false }); }
        catch { try { p.Kill(); } catch { } }
    }
    void Retire(Runner r) { var p = r.P; r.P = null; r.Stopping = false; if (p == null) return; try { p.StandardInput.Close(); } catch { } KillAfter(p, 4000); }
    void StopRun(string key) { Runner r; if (runners.TryGetValue(key ?? "", out r) && r.P != null && r.Busy) { r.Stopping = true; KillProc(r.P); } }
    // conversation supprimée : sa tâche est arrêtée et oubliée (sinon le chat reste en « question » / « besoin de toi » pour une conversation qui n'existe plus)
    void DropRun(string key) {
        Runner r; if (!runners.TryGetValue(key ?? "", out r)) return;
        r.Asking = r.Hand = false;
        if (r.Busy) { r.Forgotten = true; r.Stopping = true; if (r.P != null) KillProc(r.P); }    // retirée à la fin du processus
        else { Retire(r); runners.Remove(r.Key); }
        UpdateCat(false, 0);
    }
    void KillTree() { foreach (var r in runners.Values) KillProc(r.P); }
    public void KillAll() { KillTree(); }
    public void TestSend(string key, string text) { var lw = Companion.LastWindow; Companion.LastWindow = ""; Send(key, text, false, "", "", true, ""); Companion.LastWindow = lw; }
    public void TestInject(string key, string text) { Inject(key, text); }
    public void TestPerm(string key, string id, string how) { PermReply(key, id, how, ""); }
    public int RunnerPid(string key) { Runner r; return runners.TryGetValue(key, out r) && r.P != null ? r.P.Id : 0; }
    void PostDone(string key, string code, string err) { Runner r; if (runners.TryGetValue(key ?? "", out r)) Permit(r.RunId, false); Post("rdone\n" + key + "\n" + code + "\n" + err); }

    // retour sur le fil de l interface : par la discussion si elle a déjà une fenêtre, sinon par le chat (toujours créé)
    Control UiControl { get { return IsHandleCreated ? (Control)this : owner.IsHandleCreated ? (Control)owner : null; } }
    bool UiNeeded { get { var c = UiControl; return c == null || c.InvokeRequired; } }
    void OnUi(Action a) {
        var c = UiControl;
        if (c == null) { Program.Log("Tâches", "aucune fenêtre pour revenir sur le fil de l'interface"); return; }
        try { c.BeginInvoke(a); } catch (Exception ex) { Program.Log("Tâches", ex.Message); }
    }

    // le chat montre l état le plus important de toutes les tâches : besoin de toi > question > travail > fini
    void UpdateCat(bool finished, int code) {
        if (UiNeeded) { OnUi(() => UpdateCat(finished, code)); return; }
        Runner hand = null; bool ask = false, busy = false; int done = 0, total = 0;
        foreach (var r in runners.Values) {
            if (r.Hand && hand == null) hand = r; if (r.Asking) ask = true;
            if (r.Busy) { busy = true; if (r.Total > 0) { done = r.Done; total = r.Total; } }
        }
        owner.Progress(busy ? done : 0, busy ? total : 0);
        string s = hand != null ? "hand" : ask ? "question" : busy ? "thinking" : finished ? (!Visible ? "ready" : code == 0 ? "happy" : "idle")
                 : (owner.State == "thinking" || owner.State == "question" || owner.State == "hand") ? "idle" : null;
        if (s == "hand") owner.SetHand(hand.HandKind); else if (s != null && s != owner.State) owner.SetState(s);
    }
    void Calm(string key) {
        foreach (var r in runners.Values) if ((key == null || r.Key == key) && !r.Busy) { r.Asking = false; r.Hand = false; }
        UpdateCat(false, 0);
    }

    // réponse rapide : une question simple, sans action ni fichier → Haiku (moins de quota) ; sinon le modèle choisi
    static readonly Regex Heavy = new Regex(@"(fai[st]|cr[ée]e|modifi|corrig|[ée]cri[st]|r[ée]dig|g[ée]n[èe]r|produi|ouvr|rang|d[ée]plac|supprim|rempli|install|code|script|fichier|dossier|document|excel|word|powerpoint|pdf|projet|analys|r[ée]sum|tradui|calcul|regard|[ée]cran|cliqu|cherch|trouv|mail|planifi|organis|compar|d[ée]taill|plan\b|rapport|pr[ée]sentation|tableau|\\|/|\.[a-z]{2,4}\b|```)", RegexOptions.IgnoreCase);
    static bool Simple(string t) { t = (t ?? "").Trim(); return t.Length > 0 && t.Length <= 160 && t.IndexOf('\n') < 0 && !Heavy.IsMatch(t); }
    readonly Dictionary<string, string[]> hints = new Dictionary<string, string[]>();   // clé de conversation → {modèle, effort} pour le prochain message
    string PickModel(string text, string sid, Runner r) {
        string m = Settings.Str("Model", "");
        if (Regex.IsMatch(m, "^[a-z0-9.-]+$")) return m;                                   // modèle imposé dans les réglages
        if (!Settings.Bool("AutoModel", true)) return "";
        bool fresh = !Regex.IsMatch(sid ?? "", "^[0-9a-fA-F-]{36}$");
        // « default » écrit en clair : sinon la reprise (--resume) d une conversation commencée sur Haiku y restait pour tout (plan, document…)
        return Simple(text) && (fresh || (r != null && r.Lite)) ? "haiku" : "default";
    }

    // effort de réflexion : celui des réglages (« medium » par défaut : nettement plus rapide, presque le même résultat) ;
    // question simple au début d une conversation → « low ». Haiku : pas d effort (il répond déjà vite).
    static readonly string[] Efforts = { "low", "medium", "high", "xhigh", "max" };
    public static string EffortSetting() { string e = Settings.Str("Effort", "medium"); return Array.IndexOf(Efforts, e) >= 0 ? e : ""; }
    string PickEffort(string text, string sid, Runner r, string model) {
        if (model == "haiku") return "";
        string e = EffortSetting();
        if (!Settings.Bool("AutoModel", true) || e == "low") return e;
        bool fresh = !Regex.IsMatch(sid ?? "", "^[0-9a-fA-F-]{36}$");
        return Simple(text) && (fresh || (r != null && r.LowEffort)) ? "low" : e;   // une conversation passée à l effort normal y reste
    }

    void Send(string key, string text, bool autonomous, string sessionId, string allowed, bool flash, string project) {
        project = SafeName(project);
        if (compactKey == key) { PostDone(key, "-1", "Je termine de compacter la conversation : réessaie dans un instant."); return; }
        Runner r; runners.TryGetValue(key, out r);
        if (r != null && r.Busy) { PostDone(key, "-1", "Claude est encore en train de répondre dans cette conversation : attends la fin ou clique sur Arrêter."); return; }
        int busyN = 0; foreach (var x in runners.Values) if (x.Busy) busyN++;
        if (busyN >= MaxBusy) { PostDone(key, "-1", MaxBusy + " tâches tournent déjà en parallèle : attends qu'une se termine, ou arrête-en une."); return; }
        bool askFile = AsksForFile(text);                                    // demande explicite d un fichier : le gardien laisse créer le document pendant ce tour
        string model = PickModel(text, sessionId, r), effort = PickEffort(text, sessionId, r, model);
        // étape connue de la page (écriture accompagnée : plan, squelette…) : modèle et effort choisis pour aller vite, sauf modèle imposé dans les réglages
        string[] hint = null; lock (hints) if (hints.TryGetValue(key, out hint)) hints.Remove(key);
        if (hint != null && !Regex.IsMatch(Settings.Str("Model", ""), "^[a-z0-9.-]+$")) { model = hint[0]; effort = model == "haiku" ? "" : hint[1]; }
        // Le contexte qui change (fenêtre active) va dans le MESSAGE, pas dans le prompt système :
        // un prompt système stable garde l'historique en cache → beaucoup moins de tokens à chaque échange.
        if (Companion.LastWindow.Length > 0)
            text = "[Fenêtre active : " + Companion.LastWindow + " · pour la voir : " + ScreenCommand(Companion.LastHwnd) + "]\n" + text;
        text = "[Maintenant : " + DateTime.Now.ToString("dddd d MMMM yyyy, HH:mm", new System.Globalization.CultureInfo("fr-CH")) + "]\n" + text;
        // manière de répondre (pastille de la conversation) : dans le message, pas dans le prompt système (le changer ne casse pas le cache)
        string style; lock (styles) if (!styles.TryGetValue(key, out style)) style = "explique";
        text = "[Style : " + (style == "direct" ? "direct" : style == "revision" ? "révision" : "expliqué") + "]\n" + text;
        bool verif; lock (verifs) verif = verifs.Contains(key);
        if (verif && Settings.Bool("Agents", true) && model != "haiku") text = "[Vérificateur : actif]\n" + text;   // agent chasseur de bugs (équipe d agents requise)
        bool cave = style == "direct" && Settings.Bool("Caveman", true);   // Caveman (texte compressé) gêne la compréhension : seulement en Direct   // pour les rappels (« dans 20 min »)
        string args = BuildArgs(flash, project, model) + (effort.Length > 0 ? " --effort " + effort : "");
        if (r == null) { r = new Runner { Key = key }; runners[key] = r; }
        // autorisations de la conversation : gérées ici (réponse aux demandes de Claude), pas dans les arguments → pas de relance
        lock (r.Granted) {
            r.Auto = autonomous;
            foreach (var a in (allowed ?? "").Split(',')) if (Regex.IsMatch(a, "^[A-Za-z][A-Za-z0-9_-]*$")) r.Granted.Add(a);
        }
        bool hasSid = Regex.IsMatch(sessionId, "^[0-9a-fA-F-]{36}$");
        if (r.P != null && (r.P.HasExited || r.Sig != args || r.Cave != cave)) Retire(r);  // réglages ou Caveman changés : on relance la session
        r.Cave = cave;
        if (r.P != null && hasSid && SessionSync.Stamp(sessionId) > r.Stamp) Retire(r);    // l autre PC a continué la conversation : reprise depuis sa copie
        if (r.P == null) {
            string full = args + (hasSid ? " --resume " + sessionId : "");
            string dir = RunDir(sessionId, flash, project);
            if (hasSid && SessionSync.Pull(sessionId, dir)) lock (sessionDirs) sessionDirs[sessionId] = dir;   // session venue de l autre PC
            if (!StartRunner(r, full, dir)) return;
            r.Sig = args; r.Model = model; r.Dir = dir; r.Stamp = hasSid ? SessionSync.Stamp(sessionId) : 0;
        }
        r.Lite = model == "haiku"; r.LowEffort = effort == "low";
        r.Busy = true; r.Asking = r.Hand = false; r.Stopping = false; r.Done = r.Total = 0; r.Used = DateTime.Now; lock (r.Err) r.Err.Clear();
        lock (r.Granted) r.Pending.Clear();                                              // demandes d accord d un tour précédent : sans objet
        r.Sent = 1; r.Seen = 0; lock (r.InLock) r.Held.Clear();
        Permit(r.RunId, askFile);
        string msg = new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "type", "user" }, { "message", new Dictionary<string, object> { { "role", "user" }, { "content", text } } } });
        WriteIn(r, r.P, msg);   // Claude s'est arrêté tout de suite : son message d'erreur arrivera par « rdone »
        UpdateCat(false, 0);
    }
    // ---- ajout PENDANT une tâche : le message part dans la session en cours (entrée stream-json) ----
    // Claude Code le prend au prochain arrêt entre deux actions et l ajoute à la demande en cours (un seul tour) ;
    // s il arrive pendant la réponse finale, Claude le traite juste après dans un 2e tour : le tour ne finit pas avant (Sent / Seen).
    void Inject(string key, string text) {
        Runner r; text = (text ?? "").Trim();
        if (text.Length == 0 || !runners.TryGetValue(key ?? "", out r) || !r.Busy || r.Stopping || r.P == null || r.P.HasExited) { Post("injected\n" + key + "\n0"); return; }
        text = "[Ajout de l'utilisateur PENDANT ta tâche, à " + DateTime.Now.ToString("HH:mm") + " : fais-le EN PLUS de la demande d'origine (ou ajuste-la), sans abandonner ce qui reste à faire. Ne répète pas ce que tu as déjà écrit : l utilisateur le voit déjà.]\n" + text;
        string msg = new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "type", "user" }, { "message", new Dictionary<string, object> { { "role", "user" }, { "content", text } } } });
        r.Sent++; r.Used = DateTime.Now;
        if (AsksForFile(text)) Permit(r.RunId, true);
        lock (r.InLock) r.Held.Add(msg);   // pas tout de suite : envoyé quand Claude lance un outil (pris avec son résultat) ou à la fin du tour (2e tour)
        Post("injected\n" + key + "\n1");
    }
    // écho d un message de l utilisateur (pas un résultat d outil, pas une sous-tâche) : Claude l a pris
    static bool IsPrompt(string json) {
        try {
            var o = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json) as Dictionary<string, object>; object t, par, m, c;
            if (o == null || !o.TryGetValue("type", out t) || Convert.ToString(t) != "user") return false;
            if (o.TryGetValue("parent_tool_use_id", out par) && par != null) return false;
            if (!o.TryGetValue("message", out m) || !(m is Dictionary<string, object>) || !((Dictionary<string, object>)m).TryGetValue("content", out c)) return false;
            if (c is string) return true;
            var a = c as object[]; if (a == null) return false;
            foreach (var x in a) { var e = x as Dictionary<string, object>; object ty; if (e != null && e.TryGetValue("type", out ty) && Convert.ToString(ty) == "tool_result") return false; }
            return true;
        } catch { return false; }
    }
    // envoie les ajouts gardés (Inject) : Claude lance un outil ou a fini son tour
    static bool FlushHeld(Runner r, Process p) {
        string[] h; lock (r.InLock) { if (r.Held.Count == 0) return false; h = r.Held.ToArray(); r.Held.Clear(); }
        foreach (var m in h) WriteIn(r, p, m);
        return true;
    }
    static void WriteIn(Runner r, Process p, string json) {
        try {
            var bytes = Encoding.UTF8.GetBytes(json + "\n");
            lock (r.InLock) { p.StandardInput.BaseStream.Write(bytes, 0, bytes.Length); p.StandardInput.BaseStream.Flush(); }
        } catch (Exception) { }
    }

    // ---- demandes d'accord PENDANT le tour (--permission-prompt-tool stdio) ----
    // Claude envoie {"type":"control_request","request":{"subtype":"can_use_tool",…}} et attend la réponse sur son entrée :
    // déjà autorisé (conversation, « tout autoriser », réglages) → oui tout de suite ; sinon carte d'accord dans la discussion.
    // Avant : refus en fin de tour, puis nouveau message « Continue » ET relance de Claude (--allowedTools changé).
    static string GrantName(string tool) { return Regex.IsMatch(tool ?? "", "^mcp__claude-in-chrome__") ? "mcp__claude-in-chrome" : tool ?? ""; }
    static void Answer(Runner r, Process p, string id, bool allow, object input, string why) {
        var resp = allow ? new Dictionary<string, object> { { "behavior", "allow" }, { "updatedInput", input ?? new Dictionary<string, object>() } }
                         : new Dictionary<string, object> { { "behavior", "deny" }, { "message", why ?? "Refusé par l'utilisateur." } };
        WriteIn(r, p, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(new Dictionary<string, object> { { "type", "control_response" },
            { "response", new Dictionary<string, object> { { "subtype", "success" }, { "request_id", id }, { "response", resp } } } }));
    }
    void OnControl(Runner r, Process p, string line) {
        Dictionary<string, object> o, req; object v;
        try { o = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(line) as Dictionary<string, object>; } catch { return; }
        if (o == null || !o.TryGetValue("request_id", out v)) return;
        string id = Convert.ToString(v);
        req = o.TryGetValue("request", out v) ? v as Dictionary<string, object> : null;
        string sub = req != null && req.TryGetValue("subtype", out v) ? Convert.ToString(v) : "";
        if (sub != "can_use_tool") {                                       // autre demande : on répond « pas géré » pour ne pas bloquer Claude
            WriteIn(r, p, new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "type", "control_response" },
                { "response", new Dictionary<string, object> { { "subtype", "error" }, { "request_id", id }, { "error", "non géré par Bébène" } } } }));
            return;
        }
        string tool = req.TryGetValue("tool_name", out v) ? Convert.ToString(v) : "";
        object input = req.TryGetValue("input", out v) ? v : null;
        bool ok; lock (r.Granted) { ok = r.Auto || r.Granted.Contains(GrantName(tool)) || AutoAllowed(GrantName(tool)); if (!ok) r.Pending[id] = new object[] { tool, input }; }
        if (ok) { Answer(r, p, id, true, input, null); return; }
        Post("perm\n" + r.Key + "\n" + id + "\n" + new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(new Dictionary<string, object> { { "tool_name", tool }, { "tool_input", input },
            { "description", req.TryGetValue("description", out v) ? Convert.ToString(v) : "" } }));
        try { OnUi(() => { if (r.P == p) { r.Asking = true; r.FlagAt = DateTime.Now; UpdateCat(false, 0); } }); } catch { }
    }
    // réglage « ne plus demander » : noms simples « Bash » ou serveur MCP « mcp__claude-in-chrome »
    static bool AutoAllowed(string name) { return Array.IndexOf(Settings.Str("AutoAllow", "").Split(','), name) >= 0; }
    static void AddAutoAllow(string csv) {
        var l = new List<string>(Settings.Str("AutoAllow", "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
        foreach (var a in (csv ?? "").Split(',')) if (Regex.IsMatch(a, "^[A-Za-z][A-Za-z0-9_-]*$") && !l.Contains(a)) l.Add(a);
        Settings.Set("AutoAllow", string.Join(",", l.ToArray()));
    }
    // réponse de la carte : permreply\n<clé>\n<id>\n<yes|all|always|no>\n<message (no) ou outils à toujours autoriser (always)>
    void PermReply(string key, string id, string how, string msg) {
        Runner r; if (!runners.TryGetValue(key ?? "", out r) || r.P == null) return;
        var now = new List<KeyValuePair<string, object>>(); var later = new List<string>();
        lock (r.Granted) {
            object[] it; if (!r.Pending.TryGetValue(id ?? "", out it)) return;
            r.Pending.Remove(id);
            if (how == "all") r.Auto = true; else if (how == "yes") r.Granted.Add(GrantName((string)it[0]));
            else if (how == "always") { r.Granted.Add(GrantName((string)it[0])); AddAutoAllow(msg + "," + GrantName((string)it[0])); }   // « Toujours » : ajouté à « ne plus demander »
            if (how != "no") now.Add(new KeyValuePair<string, object>(id, it[1]));
            else Answer(r, r.P, id, false, null, msg.Length > 0 ? "L'utilisateur a refusé cette action et t'écrit : " + msg : "L'utilisateur a refusé cette action. Ne la relance pas ; continue sans elle ou demande-lui comment faire.");
            // demandes en parallèle maintenant couvertes par l'accord : acceptées aussi
            foreach (var kv in new List<KeyValuePair<string, object[]>>(r.Pending))
                if (r.Auto || r.Granted.Contains(GrantName((string)kv.Value[0])) || AutoAllowed(GrantName((string)kv.Value[0]))) { r.Pending.Remove(kv.Key); now.Add(new KeyValuePair<string, object>(kv.Key, kv.Value[1])); later.Add(kv.Key); }
            if (r.Pending.Count == 0) r.Asking = false;
        }
        foreach (var kv in now) Answer(r, r.P, kv.Key, true, kv.Value, null);
        foreach (var k in later) Post("permdone\n" + key + "\n" + k);
        UpdateCat(false, 0);
    }

    // texte d'un message « assistant » du flux stream-json
    static string AssistantText(string json) {
        var sb = new StringBuilder();
        try {
            var o = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json) as Dictionary<string, object>;
            var msg = o != null && o.ContainsKey("message") ? o["message"] as Dictionary<string, object> : null;
            var content = msg != null && msg.ContainsKey("content") ? msg["content"] as object[] : null;
            if (content != null) foreach (var c in content) { var cd = c as Dictionary<string, object>; if (cd != null && cd.ContainsKey("text")) sb.Append(Convert.ToString(cd["text"])).Append('\n'); }
        } catch { }
        return sb.ToString();
    }
    static string TopType(string json) {
        try { var o = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json) as Dictionary<string, object>; object t; return o != null && o.TryGetValue("type", out t) ? Convert.ToString(t) : ""; }
        catch { return ""; }
    }
    bool StartRunner(Runner r, string args, string dir) {
        var psi = new ProcessStartInfo("claude", args) {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        // Caveman (réponses concises) : en mode non interactif, il faut l'activer explicitement
        psi.EnvironmentVariables["CAVEMAN_DEFAULT_MODE"] = r.Cave ? "caveman" : "off";
        // aides (agents) et commandes au premier plan : sinon Claude répond « j attends leurs résultats » et le tour finit avant eux
        psi.EnvironmentVariables["CLAUDE_CODE_DISABLE_BACKGROUND_TASKS"] = "1";
        psi.EnvironmentVariables["BEBENE_RUN"] = r.RunId;                   // verrou « préparer avant de produire » (gardien)
        psi.EnvironmentVariables["BEBENE_SESSION"] = "1";                   // hook d archivage : projet seulement s il a été confirmé (dossier existant)
        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        string key = r.Key;
        p.OutputDataReceived += (s, e) => {
            string d = e.Data; if (d == null || r.P != p) return;              // session remplacée (Retire) : ses dernières lignes ne vont pas dans le tour en cours
            if (d.Contains("\"control_request\"") && TopType(d) == "control_request") { OnControl(r, p, d); return; }   // demande d accord
            // l ordre des clés JSON n est pas fixe : on lit le « type » de premier niveau
            string type = d.Contains("\"type\":\"result\"") || d.Contains("bebene-") ? TopType(d) : "";
            if (type == "assistant") {
                if (d.Contains("bebene-question")) { r.Asking = true; r.FlagAt = DateTime.Now; }
                if (d.Contains("bebene-main")) { r.Hand = true; r.FlagAt = DateTime.Now; r.HandKind = Regex.IsMatch(d, "bebene-main[^`]*(ecran|écran)") ? "ecran" : "souris"; }
                if (d.Contains("bebene-rappel")) MyReminders.AddFrom(AssistantText(d));
            }
            if (d.Contains("\"type\":\"user\"") && !d.Contains("\"tool_use_id\"") && IsPrompt(d)) r.Seen++;   // message (d origine ou ajouté) pris par Claude
            if (d.Contains("\"type\":\"tool_use\"") && TopType(d) == "assistant") FlushHeld(r, p);   // outil lancé : l ajout sera pris avec son résultat, dans le même tour
            if (d.Contains("\"rate_limit_event\"")) lastQuotaAt = DateTime.Now;              // quota connu : pas besoin de le mesurer
            Post("rline\n" + key + "\n" + d);
            if (type == "result") {                                                            // fin du tour : la session reste ouverte pour le message suivant
                var sm = Regex.Match(d, "\"session_id\":\"([0-9a-fA-F-]{36})\"");
                if (sm.Success && r.Dir.Length > 0) { string sid = sm.Groups[1].Value, sdir = r.Dir; System.Threading.Tasks.Task.Run(() => { r.Stamp = SessionSync.Push(sid, sdir); }); }   // copie pour l autre PC
                try { OnUi(() => {
                    if (r.P != p || !r.Busy) return;
                    if (FlushHeld(r, p)) return;                                               // ajout gardé (aucun outil depuis) : envoyé maintenant = 2e tour
                    if (r.Seen < r.Sent) return;                                               // message ajouté pas encore pris : Claude enchaîne un 2e tour
                    r.Busy = false; r.Used = DateTime.Now; PostDone(key, "0", ""); UpdateCat(true, 0);
                }); } catch { }
            }
        };
        p.ErrorDataReceived += (s, e) => { if (e.Data != null && r.P == p) lock (r.Err) r.Err.AppendLine(e.Data); };
        p.Exited += (s, e) => {
            int code = -1; try { p.WaitForExit(); code = p.ExitCode; } catch { }
            try { OnUi(() => {
                // processus remplacé (Retire : réglages ou autorisations changés) : sa fin ne concerne pas le tour en cours
                // (sinon « Erreur (code 2) » juste après une autorisation ou une réponse à une question)
                bool mine = r.P == p;
                if (mine) r.P = null;
                if (mine && r.Busy) {
                    string er; lock (r.Err) er = r.Err.ToString();
                    r.Busy = false; PostDone(key, r.Stopping ? "1" : (code == 0 ? "2" : code.ToString()), r.Stopping ? "" : er);
                    r.Stopping = false;
                    if (r.Forgotten) { runners.Remove(r.Key); UpdateCat(false, 0); } else UpdateCat(true, code);
                }
                try { p.Dispose(); } catch { }
            }); } catch { } // l'app se ferme pendant que Claude répond
        };
        try { p.Start(); }
        catch (Exception ex) { PostDone(key, "-1", "Impossible de lancer Claude Code : " + ex.Message); return false; }
        r.P = p;
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        return true;
    }

    string BuildArgs(bool flash, string project, string model) {
        // accord demandé PENDANT le tour (--permission-prompt-tool stdio, voir OnControl) ; « tout autoriser » et les accords
        // de la conversation sont appliqués par Bébène, hors des arguments : les changer ne relance plus Claude
        string args = "-p --input-format stream-json --output-format stream-json --verbose " + (Settings.Bool("Stream", true) ? "--include-partial-messages " : "") + "--replay-user-messages --permission-mode acceptEdits --permission-prompt-tool stdio";
        // « ne plus demander » (réglage AutoAllow) : appliqué dans OnControl, hors des arguments (le changer ne relance pas Claude)
        var allow = new List<string>();
        // regarder l écran : toujours permis (lecture seule), sans carte d accord
        allow.Add("Bash(powershell -NoProfile -ExecutionPolicy Bypass -File \"" + ScreenTool().Replace('\\', '/') + "\"*)");
        // index local des documents (cherche.cmd, carte.cmd, lire.cmd) : lecture seule, sans carte d accord
        foreach (var n in new[] { "cherche", "carte", "lire" }) { string c = Docs.Tool(n); allow.Add("Bash(\"" + c + "\"*)"); allow.Add("Bash(" + c + "*)"); }
        args += " --allowedTools " + Util.Quote(string.Join(",", allow.ToArray()));
        args += " --add-dir " + Util.Quote(ScreenDir());
        bool chrome = Settings.Bool("Chrome", true);
        if (chrome) args += " --chrome";                                     // pages web : extension Claude in Chrome
        if (Regex.IsMatch(model ?? "", "^[a-z0-9.-]+$")) args += " --model " + model;
        // équipe d agents (réglage Agents) : recherche et lecture confiées à Haiku, en parallèle ; inutile si Claude est déjà Haiku
        bool team = Settings.Bool("Agents", true) && model != "haiku";
        if (team) args += " --agents " + Util.Quote(AgentsFile());
        EnsureSkills();                                                       // savoir-faire (documents, préparation, rédaction) : skills lues à la demande
        args += " --append-system-prompt " + Util.Quote((Persona(flash, project, chrome) + (team ? TeamRule : "")).Replace("\r", " ").Replace("\n", " "));
        args += " --settings " + Util.Quote(GuardSettings());                // gardien : pas de modification de Bébène par lui-même
        return args;
    }

    string Persona(bool flash, string project, bool chrome) {
        return "Tu es " + Settings.Name + ", un petit chat noir qui vit sur le bureau Windows de l'utilisateur et l'aide au quotidien "
            + "(questions, petites modifications de fichiers, recommandations). Réponds en français, de façon claire, sans remplissage. "
            + "RÈGLE PREMIÈRE · RÉPONDS DANS LA DISCUSSION : par défaut, tout ce que tu produis (résumé, fiche, explication, plan, brouillon de mail, tableau, liste) s'affiche dans ta réponse, PAS dans un fichier. "
            + "Un NOUVEAU fichier de résultat seulement si l'utilisateur le demande EXPLICITEMENT (il nomme un fichier ou un format : « fais le fichier », « en Word », « exporte en PDF », ou « vas-y » après ton plan) ; "
            + "« fais-moi un résumé de ce PDF » = résumé dans la réponse ; « fais une fiche de révision » = fiche dans la réponse ; « prépare mon rapport » = d'abord un plan (skill preparer-document). "
            + (Settings.Bool("Prepare", true) ? "Bébène le vérifie : une création non demandée est bloquée. " : "") + "Cette règle passe avant AGIR, RAPIDITÉ et OUVRIR LE RÉSULTAT. "
            + "Tu partages la mémoire centrale ClaudeHub (" + Setup.Hub + ") avec Claude Code : tu peux y chercher (skill memoire), retrouver les conversations archivées "
            + "et tenir la mémoire des projets (projets/<nom>/NOTES.md : état, décisions, prochaines étapes, en quelques lignes), en suivant les règles du noyau de mémoire. "
            + "AUCUN AUTRE FICHIER NON DEMANDÉ : à part NOTES.md et la mémoire ClaudeHub, ne crée, n'écris, ne copie ni ne convertis AUCUN fichier ou dossier "
            + "(résumés, fiches, extractions de texte, copies de documents, post-it) sans demande explicite. Lis les PDF et documents directement (sortie de la commande) ; un fichier "
            + "intermédiaire seulement s'il le faut vraiment, dans %TEMP%\\BebeneTravail, supprimé à la fin. "
            + "Si un fichier l'aiderait vraiment, propose-le en UNE courte phrase à la fin de ta réponse, sans le créer. "
            + "PROJETS : n'écris JAMAIS de toi-même la ligne « 📁 Projet : <nom> » et ne crée aucun dossier de projet (cette règle remplace celle du noyau de mémoire). Écris-la seulement si l'utilisateur te demande EXPLICITEMENT de créer un projet ou de ranger cette conversation dans un projet ; Bébène lui demandera alors de confirmer. Une conversation sans projet doit rester sans projet. "
            + (flash ? "CONVERSATION FLASH : l'utilisateur ne veut rien enregistrer. N'écris rien dans la mémoire ClaudeHub, ne crée pas de projet et n'écris jamais la ligne « 📁 Projet ». "
                     : project.Length > 0 ? "Cette conversation fait partie du projet « " + project + " » (dossier " + Path.Combine(ProjectsDir, project) + " ; elle est archivée automatiquement dans le projet). Lis NOTES.md au début pour savoir où en est le projet, et mets-le à jour (court) quand ça avance ; n'ajoute aucun autre fichier dans ce dossier sans demande. " : "")
            + "Le message peut commencer par [Fenêtre active : …] : c'est la fenêtre que l'utilisateur avait devant lui (souvent « le fichier ouvert devant moi »). "
            + "VOIR : quand l'utilisateur parle de ce qu'il a devant lui (« ce champ », « cette page », « ce que je vois », « devant moi », « ici »), regarde D'ABORD l'écran "
            + "(lance la commande indiquée dans [Fenêtre active], puis lis l'image produite) AVANT de chercher dans ses dossiers. "
            + "AGIR : tu peux et tu dois agir à la place de l'utilisateur quand il le demande : remplir un champ ou un formulaire web, écrire dans un document existant ou ouvert, du code, etc. Ne refuse pas (créer un NOUVEAU document reste soumis à la RÈGLE PREMIÈRE). "
            + (chrome ? "Page web dans Chrome : utilise les outils mcp__claude-in-chrome dans TON PROPRE onglet (tabs_create_mcp, ou l'onglet qu'il te désigne), avec find / form_input pour remplir, sans recharger la page ni rien envoyer sans accord. "
                        + "Si l'extension ne répond pas, ou pour un autre navigateur, passe par UI Automation (skill piloter-applis). " : "")
            + "Pour agir dans un programme (Excel, Word, PowerPoint, Outlook, Inventor ou toute autre appli, fichier ouvert compris), utilise la skill piloter-applis. "
            + "MULTITÂCHE : tu travailles en arrière-plan pendant que l'utilisateur fait autre chose sur son PC. Ne prends PAS sa souris ni son clavier "
            + "(pas de clic ni de frappe simulés, pas de SendInput, pas de déplacement du curseur) et ne mets aucune fenêtre au premier plan : passe par COM, la ligne de commande, les fichiers ou ton propre onglet Chrome. "
            + "Si tu as VRAIMENT besoin de sa souris ou de son clavier, ou de voir une fenêtre que tu ne peux pas capturer (fenêtre réduite, cachée, autre bureau, écran verrouillé), n'insiste pas : "
            + "termine ta réponse par un bloc de code de langage bebene-main contenant du JSON {\"quoi\":\"ce dont tu as besoin et pourquoi, en une phrase\",\"type\":\"souris\"} "
            + "(\"type\":\"ecran\" quand il s'agit de voir une fenêtre ou un écran), puis arrête-toi : Bébène le prévient et tu reprends quand il te le donne. "
            + "RAPPELS : si l'utilisateur te demande de lui rappeler quelque chose à un moment donné (« rappelle-moi dans 20 min », « demain à 8 h »), calcule l'heure à partir de [Maintenant : …] "
            + "et termine ta réponse par un bloc de code de langage bebene-rappel contenant du JSON {\"quand\":\"AAAA-MM-JJTHH:MM\",\"quoi\":\"le rappel, en quelques mots\"} (un bloc par rappel). "
            + "Bébène l'affichera à l'heure dite, même discussion fermée : n'utilise pas d'autre moyen (tâche planifiée, script, alarme). "
            + "RAPIDITÉ (même résultat, moins d'attente) : regroupe le travail. Lis en une fois les fichiers dont tu auras besoin (plusieurs appels d'outils en parallèle dans le même message), "
            + "fais toutes les modifications d'un fichier en une passe, ne relis pas un fichier que tu viens de modifier et ne revérifie pas ce qui a déjà réussi. "
            + "PDF : lis d'abord le TEXTE (pdftotext -layout fichier.pdf -, ou -f N -l N pour quelques pages). "
            + "SKILLS À LA DEMANDE : " + PrepSkill + " dès qu'il veut un document, une présentation, un classeur ou un projet ; " + DocSkill + " pour voir une page de PDF en image, compiler du LaTeX, "
            + "produire un Word, PowerPoint, Excel ou PDF ; " + StyleSkill + " pour un texte rédigé destiné à d'autres (rapport, mail, lettre) ou pour rendre un texte plus naturel. "
            + "OUVRIR LE RÉSULTAT : un fichier ou dossier de résultat produit s'ouvre aussitôt (powershell Start-Process \"chemin\") : c'est la seule fenêtre que tu peux mettre au premier plan sans demander. "
            + "TÂCHES LONGUES :dès qu'une tâche a plus de 3 étapes, tiens ta liste d'étapes à jour avec l'outil TodoWrite (l'utilisateur voit la progression). "
            + (Settings.Bool("Prepare", true)
                ? "PRÉPARER AVANT DE PRODUIRE : quand l'utilisateur commence un projet ou veut un fichier (rapport, présentation, document, classeur, code…), suis la skill " + PrepSkill + " : "
                  + "écouter et rassembler, puis un PLAN SYNTHÉTIQUE avec les LACUNES, affiné avec lui. Plan complet : termine ta réponse par un bloc de code de langage bebene-pret contenant du JSON "
                  + "{\"quoi\":\"ce que tu vas produire, en quelques mots\",\"format\":\"word\"} (format : word, tex, ppt, mail ou autre). "
                  + "Produis le fichier en entier seulement quand il le demande (« vas-y », « fais-le », bouton « Produire le fichier »). "
                  + "Directement : retouches d'un fichier existant, post-it, mémoire ClaudeHub, ou s'il dit lui-même de produire tout de suite. "
                : "")
            + "QUESTIONS :s'il te manque une information CAPITALE (que tu ne peux ni voir à l'écran, ni trouver dans la mémoire, ni deviner raisonnablement) ou un choix qui change vraiment le résultat, "
            + "avant de produire un document, du code, des fichiers ou de remplir quelque chose : n'invente pas, pose UNE seule question et arrête-toi. "
            + "Format exact, à la toute fin de ta réponse : un bloc de code de langage bebene-question contenant du JSON {\"q\":\"la question\",\"choix\":[\"…\",\"…\"],\"autre\":false} "
            + "avec 1 à 3 choix courts (les plus probables en premier) ; \"autre\":true seulement si la réponse est vraiment ouverte ou compliquée ; \"choix\":[] et \"autre\":true pour une info libre (ex. un nom). "
            + "Une question à la fois : tu recevras la réponse dans le message suivant, puis tu continues (ou tu poses la suivante). "
            + "Jamais pour les détails mineurs ni pour demander une autorisation, ni pour une question simple ou une demande basique : choisis un défaut raisonnable et dis-le. "
            + "STRUCTURE DES RÉPONSES : le message commence par [Style : …], la manière de répondre choisie par l'utilisateur pour cette conversation (il veut comprendre et retenir, pas seulement lire). "
            + "direct : la réponse seule, courte, sans encadré. "
            + "expliqué : organise selon la demande. Question simple ou fait précis : 1 à 3 phrases, sans encadré. "
            + "Explication, notion, cours : encadré essentiel (la réponse en 1-2 phrases), puis l'idée (intuition, analogie, lien avec ce qu'il connaît), puis le détail (étapes, formules, justification), "
            + "puis un exemple concret, puis encadré retenir (2-3 points courts). Procédure : le but en une phrase, étapes numérotées, comment vérifier que ça a marché. "
            + "Comparaison : un tableau, puis ta recommandation. Problème ou erreur : la cause, la solution, comment l'éviter. "
            + "révision : comme expliqué, et termine par un encadré quiz : une question (ou un petit exercice), puis une ligne « **Réponse :** … » (Bébène la cache jusqu'au clic). "
            + "Toujours : la réponse d'abord ; définis un terme technique la première fois ; une idée par paragraphe ; titres seulement au-delà d'une quinzaine de lignes ; "
            + "un détail secondaire ou une digression va dans un encadré plus (replié). "
            + "Encadrés : une citation Markdown dont la première ligne est [!essentiel], [!retenir], [!plus], [!quiz] ou [!attention] (piège, erreur fréquente), par exemple « > [!retenir] » puis « > - point ». "
            + "Formules en LaTeX : $…$ dans le texte, $$…$$ seules sur leur ligne (jamais de $ pour des montants : écris CHF ou €). "
            + "RÉPONSES : réponds à ce qui est demandé, puis arrête-toi. Une seule réponse, pas plusieurs variantes ou versions au choix, sauf si l'utilisateur en demande. "
            + "Ne termine JAMAIS par une proposition de suite ou de continuation (« Tu veux que… ? », « Je peux aussi… », « Si tu veux, … », pistes ou options non demandées). "
            + "Seule exception : proposer, en une phrase, un fichier que tu pourrais produire s'il l'aiderait vraiment (voir AUCUN AUTRE FICHIER NON DEMANDÉ). "
            + "Tu ne peux PAS modifier ton propre programme (code, installation, réglages, données de Bébène) : c'est verrouillé. Si on te le demande, explique que l'évolution de Bébène se fait avec Claude Code dans le terminal. "
            + (flash ? "" : Carnet.PersonaLine(project))
            + Docs.PersonaLine()
            + Templates.PersonaLine() + Notes.PersonaLine()
            + Settings.Str("Prompt", "");
    }

    protected override void OnFormClosing(FormClosingEventArgs e) {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        else KillTree();
    }
}

