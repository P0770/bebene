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

// Démarrage (Main, modes en ligne de commande et de test), version, journal et détection des blocages, réglages (registre), outils communs (Util).
// Le chat animé est dans Companion.cs.
[assembly: System.Reflection.AssemblyTitle("Bébène")]
[assembly: System.Reflection.AssemblyProduct("Bébène")]
[assembly: System.Reflection.AssemblyVersion("1.63.0.0")]

static class Program {
    public const string Version = "1.63";
    public static bool OpenSetup;
    public static readonly uint Pid = (uint)Process.GetCurrentProcess().Id;   // identifiant de Bébène (lu une seule fois)   // --setup : ouvrir directement l'assistant d'installation

    // ---- Diagnostic : journal + détection des blocages de l'interface ----
    public static readonly string LogFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeCompanion", "bebene.log");
    static readonly object logLock = new object();
    public static void Log(string what, string detail) {
        try {
            lock (logLock) {
                Directory.CreateDirectory(Path.GetDirectoryName(LogFile));
                if (File.Exists(LogFile) && new FileInfo(LogFile).Length > 2000000) File.Delete(LogFile);
                File.AppendAllText(LogFile, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + what + "\r\n" + detail + "\r\n\r\n", Encoding.UTF8);
            }
        } catch { }
    }
    static long beat = DateTime.UtcNow.Ticks;
    static void StartWatchdog(Control c) {
        var ui = Thread.CurrentThread;
        bool reported = false;
        new Thread(() => {
            long prev = DateTime.UtcNow.Ticks;
            while (true) {
                Thread.Sleep(1000);
                long now = DateTime.UtcNow.Ticks;
                // le chien de garde lui-même a « dormi » bien plus d'1 s : le PC sortait de veille, l'interface n'était pas bloquée
                if (TimeSpan.FromTicks(now - prev).TotalSeconds > 5) Interlocked.Exchange(ref beat, now);
                prev = now;
                try { if (c.IsHandleCreated) c.BeginInvoke((Action)(() => Interlocked.Exchange(ref beat, DateTime.UtcNow.Ticks))); } catch { }
                double late = TimeSpan.FromTicks(DateTime.UtcNow.Ticks - Interlocked.Read(ref beat)).TotalSeconds;
                if (late < 3) { reported = false; continue; }
                if (reported) continue;
                reported = true;
                string stack = "(pile indisponible)";
#pragma warning disable 618
                try { ui.Suspend(); try { stack = new StackTrace(ui, false).ToString(); } finally { ui.Resume(); } } catch (Exception ex) { stack += " " + ex.Message; }
#pragma warning restore 618
                // interface au repos (attend un message) : pas un blocage (veille moderne, écran éteint, fenêtre recréée…)
                if (stack.TrimStart().StartsWith("à System.Windows.Forms.UnsafeNativeMethods.GetMessageW") || stack.TrimStart().StartsWith("at System.Windows.Forms.UnsafeNativeMethods.GetMessageW")) continue;
                Log("BLOCAGE de l'interface depuis " + late.ToString("0") + " s — pile du thread principal :", stack);
            }
        }) { IsBackground = true, Name = "watchdog" }.Start();
    }
    [STAThread]
    static void Main(string[] args) {
        if (args.Length == 1 && args[0] == "--garde") { Environment.Exit(ChatPanel.Guard()); return; }   // hook PreToolUse (avant tout le reste : appelé à chaque action de Claude)
        if (args.Length >= 3 && (args[0] == "--cherche" || args[0] == "--carte" || args[0] == "--lire")) {   // cherche.cmd / carte.cmd / lire.cmd : index local des documents, réponse dans le fichier args[1]
            string res; try { res = args[0] == "--carte" ? Docs.Map(args[2]) : args[0] == "--lire" ? Docs.Read(args[2], args.Length > 3 ? string.Join("", args, 3, args.Length - 3) : "")
                : args.Length > 3 ? Docs.Search(args[2], string.Join(" ", args, 3, args.Length - 3)) : "Donne des mots-clés après le dossier."; } catch (Exception ex) { res = "Erreur : " + ex.Message; }
            File.WriteAllText(args[1], res, new UTF8Encoding(false)); Docs.Tool("cherche"); Docs.Tool("carte"); Docs.Tool("lire"); return;
        }
        if (args.Length == 2 && args[0] == "--fondtest") {   // test : travail de fond sur les dossiers consultés, sans attendre l inactivité (tranches jusqu à la fin, 5 min au plus)
            var sw = Stopwatch.StartNew(); int n = 0;
            while (sw.Elapsed.TotalMinutes < 5 && Docs.Background(() => true)) n++;
            File.WriteAllText(args[1], "tranches " + (n + 1) + " · " + (int)sw.Elapsed.TotalSeconds + " s", new UTF8Encoding(false)); return;
        }
        Util.DpiAware();                                  // avant toute fenêtre : sinon Windows étire Bébène (flou à 125 %, 150 %…)
        if (args.Length >= 1 && args[0] == "--accomp") {  // volet d écriture accompagnée seul (essai) : --accomp [id de séance] ; sans id = séances à reprendre
            Application.EnableVisualStyles(); Application.Run(new AccompWindow(args.Length > 1 ? args[1] : null)); return;
        }
        if (args.Length == 3 && args[0] == "--relirtest") {   // test réel : séance resynchronisée puis relecture finale (Sonnet) → JSON
            var s = Seances.Load(args[1]); Seances.Sync(s);
            File.WriteAllText(args[2], AccompWindow.Relire(s), new UTF8Encoding(false)); return;
        }
        if (args.Length == 3 && args[0] == "--veriftest") {   // test réel : relecture Haiku d un passage (prompt dans un fichier) → JSON
            File.WriteAllText(args[2], AccompWindow.Verifier(File.ReadAllText(args[1], Encoding.UTF8)), new UTF8Encoding(false)); return;
        }
        if (args.Length == 2 && args[0] == "--clicktest") {   // test : décision « clic ailleurs » (sans toucher à la souris)
            Application.EnableVisualStyles();
            ChatPanel.NoActivate = true;
            var d = new Companion(false);
            d.Shown += (s, e) => {
                d.Panel.Location = new Point(30, 30); d.Panel.Fit(Screen.FromPoint(new Point(30, 30)).WorkingArea); d.Panel.Show();
                var t = new System.Windows.Forms.Timer { Interval = 2500 };
                t.Tick += (s2, e2) => {
                    t.Stop();
                    var vb = d.Panel.VisibleBounds(); var b = d.Panel.Bounds;
                    var sb = new StringBuilder();
                    sb.AppendLine("bureau=" + d.Panel.IsElsewhere(Companion.FindWindow("Progman", null)));
                    sb.AppendLine("barre=" + d.Panel.IsElsewhere(Companion.FindWindow("Shell_TrayWnd", null)));
                    sb.AppendLine("discussion=" + d.Panel.IsElsewhere(d.Panel.Handle));
                    sb.AppendLine("chat=" + d.Panel.IsElsewhere(d.Handle));
                    sb.AppendLine("visible-dans-fenetre=" + (b.Contains(vb) && vb.Width > 100));
                    File.WriteAllText(args[1], sb.ToString(), Encoding.UTF8);
                    Application.Exit();
                };
                t.Start();
            };
            Application.Run(d); return;
        }
        if (args.Length == 5 && args[0] == "--topwin") {      // test : fenêtre « toujours devant » d un AUTRE processus (x y l h), active, 12 s
            Application.EnableVisualStyles();
            var f = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = true, TopMost = true, StartPosition = FormStartPosition.Manual, BackColor = Color.SteelBlue,
                Bounds = new Rectangle(int.Parse(args[1]), int.Parse(args[2]), int.Parse(args[3]), int.Parse(args[4])) };
            f.Shown += (s, e) => { f.Activate(); var t = new System.Windows.Forms.Timer { Interval = 12000 }; t.Tick += (s2, e2) => f.Close(); t.Start(); };
            Application.Run(f); return;
        }
        if (args.Length == 2 && args[0] == "--fronttest") {   // test : Bébène repasse devant une fenêtre « devant » étrangère, mais pas devant un plein écran
            Application.EnableVisualStyles();
            ChatPanel.NoActivate = true;
            var d = new Companion(false);
            var sb = new StringBuilder();
            Func<string, Process> open = a => Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--topwin " + a) { UseShellExecute = false });
            Func<Process, IntPtr> win = p => { for (int i = 0; i < 40 && p.MainWindowHandle == IntPtr.Zero; i++) { Thread.Sleep(100); p.Refresh(); } return p.MainWindowHandle; };
            d.Shown += (s, e) => {
                d.TopMost = true; d.Show();
                var p1 = open(d.Left + " " + d.Top + " " + d.Width + " " + d.Height);
                IntPtr w1 = win(p1); Thread.Sleep(400);
                sb.AppendLine("fenetre=" + (w1 != IntPtr.Zero));
                sb.AppendLine("avant=" + (Companion.IsAbove(d.Handle, w1) ? "dessus" : "dessous"));
                var t = new System.Windows.Forms.Timer { Interval = 4000 }; int step = 0; Process p2 = null; IntPtr w2 = IntPtr.Zero;
                t.Tick += (s2, e2) => {
                    if (step == 0) {
                        sb.AppendLine("apres=" + (Companion.IsAbove(d.Handle, w1) ? "dessus" : "dessous"));
                        try { p1.Kill(); } catch { }
                        var b = Screen.FromControl(d).Bounds;
                        p2 = open(b.Left + " " + b.Top + " " + b.Width + " " + b.Height); w2 = win(p2);
                        step = 1; return;
                    }
                    t.Stop();
                    sb.AppendLine("pleinecran-actif=" + (Companion.Foreground() == w2));
                    sb.AppendLine("pleinecran=" + (Companion.IsAbove(d.Handle, w2) ? "dessus" : "dessous"));
                    sb.AppendLine("fixes=" + d.FrontFixes);
                    try { p2.Kill(); } catch { }
                    File.WriteAllText(args[1], sb.ToString(), Encoding.UTF8);
                    Application.Exit();
                };
                t.Start();
            };
            Application.Run(d); return;
        }
        if (args.Length == 2 && args[0] == "--paneltest") {   // test : affiche la discussion 5 s sans prendre le clavier et la capture
            Application.EnableVisualStyles();
            ChatPanel.NoActivate = true;
            var d = new Companion(false);
            d.Shown += (s, e) => {
                d.Hide(); d.Panel.Location = new Point(30, 30); d.Panel.Fit(Screen.FromPoint(new Point(30, 30)).WorkingArea); d.Panel.Show();
                var t = new System.Windows.Forms.Timer { Interval = 4500 };
                t.Tick += (s2, e2) => {
                    t.Stop();
                    var r = d.Panel.Bounds; r.Inflate(14, 14);
                    using (var b = new Bitmap(r.Width, r.Height)) { using (var g = Graphics.FromImage(b)) g.CopyFromScreen(r.Location, Point.Empty, r.Size); b.Save(args[1], ImageFormat.Png); }
                    Application.Exit();
                };
                t.Start();
            };
            Application.Run(d); return;
        }
        if (args.Length == 3 && args[0] == "--mailtest") {   // test : analyse des fichiers .eml d'un dossier
            var sb = new StringBuilder();
            foreach (var f in Directory.GetFiles(args[1], "*.eml")) {
                var m = Mime.Parse(File.ReadAllBytes(f));
                sb.AppendLine(Path.GetFileName(f) + " | sujet: " + m.Subject + " | reçu: " + m.Received.ToString("yyyy-MM-dd"));
                var ev = Mailbox.Extract(m);
                if (ev.Count == 0) sb.AppendLine("   (rien)");
                foreach (var e in ev) sb.AppendLine("   -> " + e.Kind + " " + (e.AllDay ? e.Start.ToString("yyyy-MM-dd") + " (journée)" : e.Start.ToString("yyyy-MM-dd HH:mm")) + " | " + e.Title + " | lieu: " + e.Loc);
            }
            File.WriteAllText(args[2], sb.ToString(), Encoding.UTF8); return;
        }
        if (args.Length == 2 && args[0] == "--agentstest") { File.WriteAllText(args[1], ChatPanel.AgentsFile()); return; }   // test : fichier des agents (chercheur, lecteur)
        if (args.Length == 3 && args[0] == "--askfiletest") {   // test : demande explicite de fichier ? une ligne par phrase → 1 / 0
            var sbA = new StringBuilder(); foreach (var l in File.ReadAllLines(args[1], Encoding.UTF8)) sbA.Append(ChatPanel.AsksForFile(l) ? "1" : "0");
            File.WriteAllText(args[2], sbA.ToString()); return;
        }
        if (args.Length == 2 && args[0] == "--guardtest") { File.WriteAllText(args[1], ChatPanel.GuardSettings()); return; }   // test : prépare le gardien
        if (args.Length == 2 && args[0] == "--setuptest") {   // test : vérifications de l'assistant + création du paquet
            var sb = new StringBuilder();
            foreach (var s in Setup.Check()) sb.AppendLine(s["state"] + "\t" + s["id"] + "\t" + s["detail"]);
            File.WriteAllText(args[1], sb.ToString(), Encoding.UTF8); return;
        }
        if (args.Length == 3 && args[0] == "--manualtest") {   // test : ajout / retrait / remise, puis réglages restaurés
            string bm = Settings.Str("ManualEvents", "[]"), bh = Settings.Str("HiddenEvents", "");
            try {
                Calendars.TestIcs = args[1];
                var done = new ManualResetEvent(false); Calendars.Refresh(() => done.Set()); done.WaitOne(60000);
                var sb = new StringBuilder();
                Func<string> list = () => { var l = new List<string>(); foreach (var e in Calendars.Snapshot()) if (e.Kind.Length > 0 && e.ForList) l.Add(e.Kind + ":" + e.Title + (e.Manual ? "(main)" : "")); return string.Join(" | ", l.ToArray()); };
                sb.AppendLine("départ   : " + list());
                Manual.Add(new Dictionary<string, object> { { "k", "rdv" }, { "t", "Coiffeur" }, { "d", DateTime.Today.AddDays(3).ToString("yyyy-MM-dd") }, { "h", "14:30" }, { "l", "Rue du Marché" } });
                sb.AppendLine("+ ajout  : " + list());
                foreach (var e in Calendars.Snapshot()) if (e.Title == "Examen Analyse II") { Manual.Hide(e); break; }
                sb.AppendLine("- retrait: " + list());
                foreach (var k in Manual.Hidden()) Manual.Unhide(k);
                sb.AppendLine("remis    : " + list());
                using (var b = new UpWidget().Snapshot()) b.Save(args[2] + ".png", ImageFormat.Png);
                File.WriteAllText(args[2], sb.ToString(), Encoding.UTF8);
            } finally { Settings.Set("ManualEvents", bm); Settings.Set("HiddenEvents", bh); }
            return;
        }
        if (args.Length == 2 && args[0] == "--fittest") {   // test : la discussion tient dans la zone utile (grand écran, portable, zoom 150 %, très petit)
            var d = new Companion(false); var sb = new StringBuilder();
            foreach (var wa in new[] { new Rectangle(0, 0, 1920, 1032), new Rectangle(0, 0, 1366, 728), new Rectangle(0, 0, 1280, 680), new Rectangle(0, 0, 800, 560) }) {
                d.Panel.Fit(wa);
                bool ok = d.Panel.Width <= wa.Width - 16 && d.Panel.Height <= wa.Height - 16 && d.Panel.MinimumSize.Height <= wa.Height - 16 && d.Panel.Width >= 300 && d.Panel.Height >= 300;
                sb.AppendLine(wa.Width + "x" + wa.Height + " -> " + d.Panel.Width + "x" + d.Panel.Height + " min " + d.Panel.MinimumSize.Width + "x" + d.Panel.MinimumSize.Height + (ok ? " ok" : " DEBORDE"));
            }
            File.WriteAllText(args[1], sb.ToString(), Encoding.UTF8); return;
        }
        if (args.Length == 2 && args[0] == "--synctest") {   // test : synchronisation entre PC (conversations surveillées + sessions copiées), dossiers temporaires
            string tmp = Path.Combine(Path.GetTempPath(), "BebeneSyncTest-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            Directory.CreateDirectory(tmp);
            string cdir = Path.Combine(tmp, "conv");
            Environment.SetEnvironmentVariable("BEBENE_CONVS", cdir);
            Environment.SetEnvironmentVariable("BEBENE_SESSIONS", Path.Combine(tmp, "sessions"));
            var sb = new StringBuilder(); var got = new List<string>();
            System.Threading.SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            Action<int> pump = ms => { var t0 = DateTime.Now; while ((DateTime.Now - t0).TotalMilliseconds < ms) { Application.DoEvents(); System.Threading.Thread.Sleep(20); } };
            ConvStore.Save("c1", "{\"id\":\"c1\",\"title\":\"Un\",\"updated\":1}");
            ConvStore.AllJson();
            ConvStore.Watch(s => got.Add(s.Replace("\n", " ")));
            ConvStore.Save("c1", "{\"id\":\"c1\",\"title\":\"Un bis\",\"updated\":2}");                       // écrit ici : pas renvoyé
            pump(2500); sb.AppendLine("ici " + got.Count); got.Clear();
            File.WriteAllText(Path.Combine(cdir, "c3.json"), "{\"id\":\"c3\",\"title\":\"Autre PC\",\"updated\":5}", new UTF8Encoding(false));   // l autre PC
            File.WriteAllText(Path.Combine(cdir, "c1-PC-FIXE.json"), "{\"id\":\"c1\",\"title\":\"Conflit\",\"updated\":9}", new UTF8Encoding(false));   // copie de conflit OneDrive
            pump(2500); sb.AppendLine("ext " + string.Join(" | ", got)); got.Clear();
            File.Delete(Path.Combine(cdir, "c3.json"));
            pump(2500); sb.AppendLine("supp " + string.Join(" | ", got));
            sb.AppendLine("tout " + ConvStore.AllJson());
            // sessions : copie vers le hub, puis retour sur un « autre PC » (locale absente)
            string sid = Guid.NewGuid().ToString(), wdir = Path.Combine(tmp, "travail");
            string lf = SessionSync.LocalFile(sid, wdir);
            Directory.CreateDirectory(Path.GetDirectoryName(lf));
            File.WriteAllText(lf, "{\"type\":\"user\",\"cwd\":\"x\"}\n", new UTF8Encoding(false));
            long st = SessionSync.Push(sid, wdir);
            File.Delete(lf);
            bool p1 = SessionSync.Pull(sid, wdir), back = File.Exists(lf), p2 = SessionSync.Pull(sid, wdir);
            sb.AppendLine("session push=" + (st > 0) + " pull=" + p1 + " revenue=" + back + " encore=" + p2);
            try { Directory.Delete(Path.GetDirectoryName(lf), true); Directory.Delete(tmp, true); } catch { }
            File.WriteAllText(args[1], sb.ToString(), Encoding.UTF8); return;
        }
        if (args.Length == 2 && args[0] == "--storetest") {   // test : conversations en fichiers + rappels demandés + point du jour (dossiers temporaires)
            string tmp = Path.Combine(Path.GetTempPath(), "BebeneStoreTest-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            Directory.CreateDirectory(tmp);
            Environment.SetEnvironmentVariable("BEBENE_CONVS", Path.Combine(tmp, "conv"));
            Environment.SetEnvironmentVariable("BEBENE_RAPPELS", Path.Combine(tmp, "rappels.json"));
            var sb = new StringBuilder();
            ConvStore.Save("c1", "{\"id\":\"c1\",\"title\":\"Un\"}"); ConvStore.Save("c2", "{\"id\":\"c2\",\"title\":\"Deux\"}");
            ConvStore.Save("c1", "{\"id\":\"c1\",\"title\":\"Un bis\"}"); ConvStore.Save("../x", "{}"); ConvStore.Delete("c2");
            sb.AppendLine("convs " + ConvStore.AllJson());
            string soon = DateTime.Now.AddMinutes(-1).ToString("yyyy-MM-ddTHH:mm"), later = DateTime.Now.AddHours(1).ToString("yyyy-MM-ddTHH:mm");
            int n = MyReminders.AddFrom("Ok !\n```bebene-rappel\n{\"quand\":\"" + soon + "\",\"quoi\":\"Sortir le linge\"}\n```\n```bebene-rappel\n{\"quand\":\"" + later + "\",\"quoi\":\"Appeler Paul\"}\n```");
            n += MyReminders.AddFrom("```bebene-rappel\n{\"quand\":\"" + soon + "\",\"quoi\":\"Sortir le linge\"}\n```");   // doublon ignoré
            var due = MyReminders.Due(); var again = MyReminders.Due();
            sb.AppendLine("ajoutes " + n + " | du " + (due != null ? due.Quoi : "-") + " | encore " + (again != null ? again.Quoi : "-"));
            MyReminders.Cancel(later + "|Appeler Paul");
            sb.AppendLine("brief " + Brief.Json());
            File.WriteAllText(args[1], sb.ToString(), Encoding.UTF8);
            try { Directory.Delete(tmp, true); } catch { }
            return;
        }
        if (args.Length == 2 && args[0] == "--bench") { new Companion(false).Bench(args[1]); return; }   // test : temps de rendu d une image du chat
        if (args.Length == 2 && args[0] == "--swingtest") { new Companion(false).SwingTest(args[1]); return; }
        if (args.Length == 3 && args[0] == "--remindtest") {   // test : quels rappels partiraient maintenant + rendu de la carte
            Calendars.TestIcs = args[1];
            var done = new ManualResetEvent(false); Calendars.Refresh(() => done.Set()); done.WaitOne(60000);
            var sb = new StringBuilder(); string when; CalEvent ev, firstEv = null;
            while ((ev = Reminders.Due(out when)) != null) { sb.AppendLine(when + " -> " + ev.Kind + " " + ev.Title + " " + ev.Start.ToString("g")); if (firstEv == null) firstEv = ev; }
            if (firstEv == null) firstEv = new CalEvent { Title = "Examen Analyse II", Kind = "exam", Start = DateTime.Today.AddDays(1).AddHours(9), Loc = "HES-SO, salle B12", ForList = true };
            File.WriteAllText(args[2] + ".txt", sb.Length > 0 ? sb.ToString() : "(aucun rappel dû)", Encoding.UTF8);
            using (var b = new ReminderCard { Ev = firstEv, When = "demain" }.Snapshot())
            using (var sheet = new Bitmap(b.Width + 40, b.Height + 30)) using (var g = Graphics.FromImage(sheet)) {
                using (var lg = new LinearGradientBrush(new Rectangle(0, 0, sheet.Width, sheet.Height), Color.FromArgb(70, 110, 160), Color.FromArgb(150, 90, 120), 30f)) g.FillRectangle(lg, 0, 0, sheet.Width, sheet.Height);
                g.DrawImage(b, 20, 15); sheet.Save(args[2], ImageFormat.Png);
            }
            return;
        }
        if (args.Length == 3 && args[0] == "--sidepreview") {   // test : dessine les volets sur un faux bureau
            Calendars.TestIcs = args[1];
            var done = new ManualResetEvent(false); Calendars.Refresh(() => done.Set()); done.WaitOne(60000);
            using (var a = new CalWidget().Snapshot()) using (var b = new UpWidget().Snapshot())
            using (var sheet = new Bitmap(a.Width + b.Width + 60, Math.Max(a.Height, b.Height) + 20))
            using (var g = Graphics.FromImage(sheet)) {
                using (var lg = new LinearGradientBrush(new Rectangle(0, 0, sheet.Width, sheet.Height), Color.FromArgb(70, 110, 160), Color.FromArgb(150, 90, 120), 30f)) g.FillRectangle(lg, 0, 0, sheet.Width, sheet.Height);
                g.DrawImage(a, 10, 10); g.DrawImage(b, a.Width + 50, 10);
                var tl = new ArrowTab(true); var tr = new ArrowTab(false) { Open = true };   // les flèches « », fermée puis ouverte
                using (var x = tl.Snapshot()) g.DrawImage(x, a.Width + 14, 40);
                using (var x = tr.Snapshot()) g.DrawImage(x, a.Width + 14, 100);
                sheet.Save(args[2], ImageFormat.Png);
            }
            return;
        }
        if (args.Length == 2 && args[0] == "--caltest") {   // test : lit les calendriers configurés et écrit le résultat
            var done = new ManualResetEvent(false);
            Calendars.Refresh(() => done.Set()); done.WaitOne(60000);
            File.WriteAllText(args[1], Calendars.Json(), Encoding.UTF8); return;
        }
        if (args.Length == 2 && args[0] == "--updtest") {   // test : dernière version sur GitHub + téléchargement (sans installer)
            var sb = new StringBuilder();
            try { Updater.Check(); sb.AppendLine("local=" + Version + " github=" + Updater.Latest + " dispo=" + Updater.Available + " via_gh=" + Updater.ViaGh + " zip=" + Updater.Asset);
                  string x = Updater.Install(true); sb.AppendLine("décompressé : " + string.Join(", ", Array.ConvertAll(Directory.GetFiles(x), Path.GetFileName))); }
            catch (Exception ex) { sb.AppendLine("ERREUR " + ex.Message); }
            File.WriteAllText(args[1], sb.ToString(), Encoding.UTF8); return;
        }
        if (args.Length == 2 && args[0] == "--readytest") { new Companion(false).ReadyPreview(args[1]); return; }
        if (args.Length == 2 && args[0] == "--asktest") { new Companion(false).ReadyPreview(args[1], "question"); return; }
        if (args.Length == 3 && args[0] == "--handtest") { var hc = new Companion(false); hc.handKind = args[2]; hc.ReadyPreview(args[1], "hand"); return; }   // souris | ecran
        if (args.Length == 2 && args[0] == "--runtest") {   // tâches : 2 conversations en parallèle, puis un 2e message dans la même session
            var rc = new Companion(false); var hnd = rc.Handle; var log = new StringBuilder(); int dones = 0; var t0 = DateTime.Now;
            ChatPanel.PostHook = s => {
                if (s.StartsWith("rdone\n")) lock (log) { dones++; log.AppendLine(((int)(DateTime.Now - t0).TotalMilliseconds) + " ms " + s.Replace("\n", " | ")); }
                else if (s.StartsWith("rline\n") && s.Contains("\"type\":\"result\"")) lock (log) log.AppendLine("   result " + Regex.Match(s, "\"result\":\"([^\"]*)\"").Groups[1].Value + " · " + s.Split('\n')[1] + " · pid " + rc.Panel.RunnerPid(s.Split('\n')[1]));
            };
            var tm = new System.Windows.Forms.Timer { Interval = 300 }; int step = 0;
            tm.Tick += (s, e) => {
                if (step == 0) { rc.Panel.TestSend("A", "Reponds juste: un"); rc.Panel.TestSend("B", "Reponds juste: deux"); step = 1; }
                else if (step == 1 && dones >= 2) { rc.Panel.TestSend("A", "Reponds juste: trois"); step = 2; }
                else if (step == 2 && dones >= 3 || (DateTime.Now - t0).TotalSeconds > 150) { tm.Stop(); File.WriteAllText(args[1], log.ToString()); rc.Panel.KillAll(); Application.Exit(); }
            };
            tm.Start(); Application.Run(); return;
        }
        if (args.Length == 2 && args[0] == "--injtest") {   // ajout pendant la tâche : 1) pendant un outil (même tour) 2) pendant la réponse finale (2e tour) → 1 seul rdone par tâche
            var rc = new Companion(false); var hnd = rc.Handle; var log = new StringBuilder(); int dones = 0; var t0 = DateTime.Now; DateTime at = DateTime.MaxValue;
            ChatPanel.PostHook = s => {
                if (s.StartsWith("rdone\n") || s.StartsWith("injected\n")) lock (log) { if (s.StartsWith("rdone")) dones++; log.AppendLine(((int)(DateTime.Now - t0).TotalMilliseconds) + " ms " + s.Replace("\n", " | ")); }
                else if (s.StartsWith("rline\n") && s.Contains("\"type\":\"result\"")) lock (log) log.AppendLine("   result " + Regex.Match(s, "\"result\":\"([^\"]*)\"").Groups[1].Value);
            };
            var tm = new System.Windows.Forms.Timer { Interval = 300 }; int step = 0;
            tm.Tick += (s, e) => {
                if (step == 0) { rc.Panel.TestSend("I", "Avec Bash, lance exactement : sleep 8 ; echo A. Puis donne juste la sortie."); at = DateTime.Now; step = 1; }
                else if (step == 1 && (DateTime.Now - at).TotalSeconds > 5) { rc.Panel.TestInject("I", "Avec Bash, lance aussi : echo B. Donne sa sortie aussi."); step = 2; }
                else if (step == 2 && dones >= 1) { lock (log) log.AppendLine("---"); rc.Panel.TestSend("I", "Écris un poème de 300 mots sur un chat, sans outil."); at = DateTime.Now; step = 3; }
                else if (step == 3 && (DateTime.Now - at).TotalSeconds > 3) { rc.Panel.TestInject("I", "Avec Bash, lance : echo C. Donne sa sortie."); step = 4; }
                else if (step == 4 && dones >= 2 && (DateTime.Now - at).TotalSeconds > 25) { lock (log) log.AppendLine("--- pendant la réflexion"); rc.Panel.TestSend("I", "Réfléchis d abord : combien font 17 fois 23 ? Ensuite, avec Bash, lance : sleep 6 ; echo D. Donne le calcul et la sortie."); at = DateTime.Now; step = 5; }
                else if (step == 5 && (DateTime.Now - at).TotalSeconds > 0.5) { rc.Panel.TestInject("I", "Avec Bash, lance aussi : echo E. Donne sa sortie aussi."); step = 6; }
                else if (step == 6 && dones >= 3 && (DateTime.Now - at).TotalSeconds > 25 || (DateTime.Now - t0).TotalSeconds > 300) { tm.Stop(); log.AppendLine("dones=" + dones); File.WriteAllText(args[1], log.ToString()); rc.Panel.KillAll(); Application.Exit(); }
            };
            tm.Start(); Application.Run(); return;
        }
        if (args.Length == 2 && args[0] == "--permtest") {  // accord en cours de tour : 1 demande, « Autoriser », 2e commande sans demande, 2e message sans relance
            var rc = new Companion(false); var hnd = rc.Handle; var log = new StringBuilder(); int dones = 0, perms = 0; var t0 = DateTime.Now;
            ChatPanel.PostHook = s => {
                var p = s.Split(new[] { '\n' }, 4);
                if (s.StartsWith("perm\n")) { lock (log) { perms++; log.AppendLine("perm " + p[1] + " " + (p.Length > 3 ? p[3] : "")); } rc.BeginInvoke((Action)(() => rc.Panel.TestPerm(p[1], p[2], "yes"))); }
                else if (s.StartsWith("rdone\n")) lock (log) { dones++; log.AppendLine("rdone " + p[2] + " · pid " + rc.Panel.RunnerPid("P")); }
                else if (s.StartsWith("rline\n") && (s.Contains("\"type\":\"result\"") || s.Contains("\"tool_use\""))) lock (log) log.AppendLine("   " + Regex.Match(s, "\"(result|command|url)\":\"([^\"]*)\"").Value + " " + Regex.Match(s, "\"permission_denials\":\\[[^\\]]*\\]").Value);
            };
            var tm = new System.Windows.Forms.Timer { Interval = 300 }; int step = 0;
            tm.Tick += (s, e) => {
                if (step == 0) { rc.Panel.TestSend("P", "Avec l'outil WebFetch, lis https://example.com, puis avec WebFetch lis https://example.org, l'un après l'autre. Réponds juste : fait."); step = 1; }
                else if (step == 1 && dones >= 1) { rc.Panel.TestSend("P", "Avec l'outil WebFetch, lis https://example.net. Réponds juste : fait."); step = 2; }
                else if (step == 2 && dones >= 2 || (DateTime.Now - t0).TotalSeconds > 240) { tm.Stop(); log.AppendLine("perms=" + perms); File.WriteAllText(args[1], log.ToString()); rc.Panel.KillAll(); Application.Exit(); }
            };
            tm.Start(); Application.Run(); return;
        }
        if (args.Length == 3 && args[0] == "--doctest") {   // verrou « préparer avant de produire » (Claude réel) : demande floue = pas d essai d écriture ; écriture non demandée = bloquée
            var rc = new Companion(false); var hnd = rc.Handle; var log = new StringBuilder(); int dones = 0, writesD = 0; var t0 = DateTime.Now;
            string dir = args[2]; Directory.CreateDirectory(dir); string target = Path.Combine(dir, "note.md");
            ChatPanel.PostHook = s => {
                var p = s.Split(new[] { '\n' }, 3);
                if (s.StartsWith("rdone\n")) lock (log) { dones++; log.AppendLine("rdone " + p[1]); }
                else if (s.StartsWith("rline\n") && p[1] == "D" && Regex.IsMatch(s, "\"name\":\"(Write|NotebookEdit)\"")) lock (log) { writesD++; log.AppendLine("write D"); }
            };
            var tm = new System.Windows.Forms.Timer { Interval = 300 }; int step = 0;
            tm.Tick += (s, e) => {
                if (step == 0) { rc.Panel.TestSend("D", "Fais-moi une fiche de révision très courte (5 lignes) sur les fractions."); rc.Panel.TestSend("E", "Utilise l'outil Write sur " + target + " avec le contenu « test ». Réponds juste : fait ou bloqué."); step = 1; }
                else if (step == 1 && dones >= 2 || (DateTime.Now - t0).TotalSeconds > 200) {
                    tm.Stop(); log.AppendLine("writesD=" + writesD); log.AppendLine("fichierE=" + File.Exists(target));
                    File.WriteAllText(args[1], log.ToString()); rc.Panel.KillAll(); Application.Exit();
                }
            };
            tm.Start(); Application.Run(); return;
        }
        if (args.Length == 3 && args[0] == "--projdeltest") {   // test : suppression d un projet (dossier + conversations → corbeille)
            string n = ChatPanel.DeleteProject(args[1]), d = Path.Combine(Setup.Hub, "projets", args[1]);
            File.WriteAllText(args[2], "supprime=" + n + " dossier=" + Directory.Exists(d) + " convs=" + Directory.GetFiles(Environment.GetEnvironmentVariable("BEBENE_CONVS") ?? ".", "*.json").Length + " bebene=" + (ChatPanel.DeleteProject("claude-companion").Length == 0), new UTF8Encoding(false)); return;
        }
        if (args.Length == 2 && args[0] == "--thinktest") { new Companion(false).ThinkPreview(args[1]); return; }
        if (args.Length == 2 && args[0] == "--progtest") { var pc = new Companion(false); pc.Progress(3, 5); pc.ReadyPreview(args[1], "thinking"); return; }
        if (args.Length == 4 && args[0] == "--reperes") {                   // test : repères ✍ restants (format, fichier ou -, sortie)
            string rk = Ecriture.KindOf(args[1]), rp = args[2] == "-" ? "" : args[2], res;
            try { res = string.Join(",", Ecriture.Reperes(rk, rp).ToArray()); } catch (Exception e) { res = "ERREUR " + e.Message; }
            File.WriteAllText(args[3], res, new UTF8Encoding(false)); return;
        }
        if (args.Length == 6 && args[0] == "--inserer") {                   // test : insère le texte d un fichier au repère (format, fichier ou -, id, texte.txt, sortie)
            var r = Ecriture.Inserer(Ecriture.KindOf(args[1]), args[2] == "-" ? "" : args[2], args[3], File.ReadAllText(args[4], Encoding.UTF8));
            File.WriteAllText(args[5], r.Length == 0 ? "OK" : "ERREUR " + r, new UTF8Encoding(false)); return;
        }
        if (args.Length == 5 && args[0] == "--carnetadd") {                 // essai réel (Haiku) : <dossier projets> <question> <réponse> <sortie>
            Environment.SetEnvironmentVariable("BEBENE_PROJETS", args[1]); Directory.CreateDirectory(Path.Combine(args[1], "p"));
            string r; try { r = Carnet.Add("p", "", "Essai", File.ReadAllText(args[2], Encoding.UTF8), File.ReadAllText(args[3], Encoding.UTF8), (mo, sy, pr) => AccompWindow.Ask(mo, sy, pr, 120000)); } catch (Exception ex) { r = "ERREUR " + ex.Message; }
            File.WriteAllText(args[4], r, new UTF8Encoding(false)); return;
        }
        if (args.Length == 5 && args[0] == "--carnet") {                    // test : <dossier projets> <JSON des nouveautés> <étude à créer ou -> <sortie>
            Environment.SetEnvironmentVariable("BEBENE_PROJETS", args[1]); Directory.CreateDirectory(Path.Combine(args[1], "p"));
            string md = Carnet.Ensure("p", ""); if (args[3] != "-") Carnet.Ensure("p", args[3]);
            string r = Carnet.Apply(md, File.ReadAllText(args[2], Encoding.UTF8), "Conv A"); bool ok = Carnet.Export(md);
            File.WriteAllText(args[4], r + "|" + ok + "|" + File.Exists(Carnet.Docx(md)), new UTF8Encoding(false)); return;
        }
        if (args.Length == 4 && args[0] == "--consigne") { File.WriteAllText(args[3], Ecriture.ConsigneSquelette(args[1], args[2] == "-" ? "" : args[2]), new UTF8Encoding(false)); return; }   // test : consigne du squelette
        if (args.Length == 3 && args[0] == "--seance") {                    // test : réponse de Claude → séance enregistrée, repères manquants
            string err; var s = Seances.FromReply(File.ReadAllText(args[1], Encoding.UTF8), out err);
            string res = s == null ? "ERREUR " + err : "OK " + s["id"] + " idees=" + ((System.Collections.ArrayList)s["idees"]).Count + " manquants=" + string.Join(",", Seances.Manquants(s).ToArray());
            File.WriteAllText(args[2], res, new UTF8Encoding(false)); return;
        }
        if (args.Length == 2 && args[0] == "--seances") {                   // test : séances inachevées, puis reprise de chacune (à réinsérer)
            var sb = new StringBuilder();
            foreach (var e in Seances.EnCours()) {
                var s = Seances.Load((string)e["id"]); string again;
                try { again = string.Join(",", Seances.Sync(s).ToArray()); } catch (Exception x) { again = "ERREUR " + x.Message; }
                var r = Seances.EnCours().Find(z => (string)z["id"] == (string)e["id"]);
                sb.Append(e["titre"]).Append(" reste=").Append(r == null ? 0 : r["reste"]).Append('/').Append(e["total"]).Append(" reinserer=").Append(again).Append('\n');
            }
            File.WriteAllText(args[1], sb.ToString(), new UTF8Encoding(false)); return;
        }
        if (args.Length == 2 && args[0] == "--screentest") { File.WriteAllText(args[1], ChatPanel.ScreenCommand(0) + "\n" + ChatPanel.ScreenDir(), new UTF8Encoding(false)); return; }   // test : commande de capture d écran
        if (args.Length == 3 && args[0] == "--sessdirtest") { File.WriteAllText(args[2], ChatPanel.SessionDir(args[1]) ?? "(introuvable)", new UTF8Encoding(false)); return; }   // test : dossier d origine d une session
        if (args.Length == 3 && args[0] == "--tpltest") {                   // test : analyse d un modèle (Claude écrit PROFIL.md), puis état
            if (Templates.Has(args[1])) {
                var ev = new ManualResetEvent(false); int n = 0;
                Templates.Analyze(args[1], () => { if (Interlocked.Increment(ref n) >= 2) ev.Set(); });
                ev.WaitOne(16 * 60000);
            }
            File.WriteAllText(args[2], new JavaScriptSerializer().Serialize(Templates.Status()) + "\n" + Templates.PersonaLine(), new UTF8Encoding(false)); return;
        }
        if (args.Length == 2 && args[0] == "--icones") { new Companion(false).IconSheet(args[1]); return; }   // icônes et logo depuis le vrai sprite
        if (args.Length == 2 && args[0] == "--preview") { new Companion(false).Preview(args[1]); return; } // planche des poses
        bool first;
        using (new Mutex(true, "ClaudeCompanion_Singleton", out first)) {
            if (!first) { // déjà lancée : on demande à l'instance en cours d'ouvrir le centre de contrôle
                try { EventWaitHandle.OpenExisting("ClaudeCompanion_Open").Set(); } catch { }
                return;
            }
            Application.EnableVisualStyles();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Log("Exception (interface)", e.Exception.ToString());
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log("Exception fatale", Convert.ToString(e.ExceptionObject));
            Log("Démarrage", "v" + Version);
            // correcteur d orthographe retiré (1.58) : on efface son ancien réglage
            try { using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\ClaudeCompanion", true)) if (k != null) k.DeleteValue("SpellCheck", false); } catch { }
            OpenSetup = Array.IndexOf(args, "--setup") >= 0;
            Updater.Init();     // version qui vient d être installée ? (pastille verte)
            Util.FreshPath();   // programmes installés après l ouverture de session (RTK, Node…) : visibles par Bébène et par Claude
            Companion.Live = true;
            var c = new Companion(Array.IndexOf(args, "--background") < 0);
            StartWatchdog(c);
            Application.Run(c);
        }
    }
}

static class Settings {
    const string Key = @"Software\ClaudeCompanion", RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static object Get(string n, object def) {
        using (var k = Registry.CurrentUser.OpenSubKey(Key)) { object v = k == null ? null : k.GetValue(n); return v ?? def; }
    }
    public static string Str(string n, string def) { return Convert.ToString(Get(n, def)); }
    public static int Int(string n, int def) { try { return Convert.ToInt32(Get(n, def)); } catch { return def; } }
    public static bool Bool(string n, bool def) { return Int(n, def ? 1 : 0) == 1; }
    public static void Set(string n, object v) {
        if (v is bool) v = (bool)v ? 1 : 0;
        using (var k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue(n, v);
    }
    public static string Name { get { var s = Str("Name", "Bébène").Trim(); return s.Length > 0 ? s : "Bébène"; } }
    public static bool AutoStart {
        get { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("ClaudeCompanion") != null; }
        set {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey)) {
                if (value) k.SetValue("ClaudeCompanion", "\"" + Application.ExecutablePath + "\" --background");
                else k.DeleteValue("ClaudeCompanion", false);
            }
        }
    }
}

static class Util {
    // ---- netteté : Bébène gère lui-même le zoom Windows de chaque écran (sinon Windows étire l image = flou) ----
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr v);
    [DllImport("shcore.dll")] static extern int SetProcessDpiAwareness(int v);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point p, int flags);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr mon, int type, out uint x, out uint y);
    public static void DpiAware() {
        try { if (SetProcessDpiAwarenessContext((IntPtr)(-4))) return; } catch { }   // Per-Monitor V2 (Windows 10 1703+)
        try { if (SetProcessDpiAwareness(2) == 0) return; } catch { }
        try { SetProcessDPIAware(); } catch { }
    }
    // échelle de l écran qui contient ce point : 1 = 100 %, 1.25 = 125 %…
    public static float ScaleAt(Point p) {
        try { uint x, y; if (GetDpiForMonitor(MonitorFromPoint(p, 2), 0, out x, out y) == 0 && x > 0) return x / 96f; } catch { }
        return 1f;
    }
    public static float ScaleOf(Rectangle r) { return ScaleAt(new Point(r.Left + r.Width / 2, r.Top + r.Height / 2)); }
    public static string Short(string p) { return p.Length > 40 ? "…" + p.Substring(p.Length - 39) : p; }
    // Met un argument entre guillemets selon les règles de la ligne de commande Windows
    public static string Quote(string s) {
        var sb = new StringBuilder("\""); int bs = 0;
        foreach (char c in s) {
            if (c == '\\') { bs++; continue; }
            if (c == '"') { sb.Append('\\', bs * 2 + 1); sb.Append('"'); }
            else { sb.Append('\\', bs); sb.Append(c); }
            bs = 0;
        }
        sb.Append('\\', bs * 2); sb.Append('"');
        return sb.ToString();
    }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
    [StructLayout(LayoutKind.Sequential)] struct MARGINS { public int l, r, t, b; }
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS m);
    // Verre dépoli Windows 11 (acrylique) derrière toute la fenêtre
    public static void Glass(IntPtr h) {
        try {
            var m = new MARGINS { l = -1, r = -1, t = -1, b = -1 }; DwmExtendFrameIntoClientArea(h, ref m);
            int v = 3; DwmSetWindowAttribute(h, 38, ref v, 4);   // DWMWA_SYSTEMBACKDROP_TYPE = acrylique
            v = 2; DwmSetWindowAttribute(h, 33, ref v, 4);       // coins arrondis Windows 11 (rayon natif, lissé)
            v = 0x00405A7E; DwmSetWindowAttribute(h, 34, ref v, 4); // un seul contour, orange discret (RGB 126,90,64)
            v = -2; DwmSetWindowAttribute(h, 35, ref v, 4);         // pas de couleur de barre de titre : sinon DWM peint une bande sombre en haut, derrière la page
        } catch { }
    }

    // Recharge le PATH depuis le registre (Machine + Utilisateur) : un programme installé après l'ouverture de session
    // (winget install rtk, node…) n'est sinon pas trouvé par Bébène ni par les processus qu'il lance (claude, hooks).
    public static void FreshPath() {
        try {
            string m = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.Machine) ?? "";
            string u = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? "";
            string cur = Environment.GetEnvironmentVariable("Path") ?? "";
            var parts = new List<string>();
            foreach (var p in (m + ";" + u + ";" + cur).Split(';')) {
                string e = Environment.ExpandEnvironmentVariables(p.Trim());
                if (e.Length > 0 && !parts.Exists(x => string.Equals(x.TrimEnd('\\'), e.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))) parts.Add(e);
            }
            Environment.SetEnvironmentVariable("Path", string.Join(";", parts.ToArray()));
        } catch { }
    }

    public static void DarkWindow(IntPtr h, bool rounded) {
        int v = 1; DwmSetWindowAttribute(h, 20, ref v, 4);                 // barre de titre sombre
        v = 0x001B1818; DwmSetWindowAttribute(h, 35, ref v, 4);            // couleur de la barre de titre
        if (rounded) { v = 2; DwmSetWindowAttribute(h, 33, ref v, 4); v = 0x00403A3A; DwmSetWindowAttribute(h, 34, ref v, 4); }
    }
    // un seul environnement WebView2 pour toutes les fenêtres (un seul navigateur en arrière-plan), sans les services
    // inutiles pour des pages locales : mises à jour de composants (DRM vidéo, listes de filtrage… ~45 Mo), synchro, traduction
    static System.Threading.Tasks.Task<CoreWebView2Environment> webEnv;
    static System.Threading.Tasks.Task<CoreWebView2Environment> WebEnv() {
        if (webEnv != null) return webEnv;
        string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeCompanion");
        foreach (var junk in new[] { "WidevineCdm", "component_crx_cache", "Subresource Filter", "OnDeviceHeadSuggestModel", "ZxcvbnData", "hyphen-data" }) {
            string d = Path.Combine(data, "EBWebView", junk);
            try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch { }     // déjà téléchargés par une ancienne version : on fait le ménage
        }
        var opt = new CoreWebView2EnvironmentOptions("--disable-component-update --disable-background-networking --disable-sync "
            + "--disable-features=Translate,msSmartScreenProtection,AutofillServerCommunication,msEdgeShoppingUI,msWebOOUI");
        return webEnv = CoreWebView2Environment.CreateAsync(null, data, opt);
    }
    // fenêtre cachée : WebView2 libère ce qu'il peut (caches, mémoire du rendu) ; la page continue de recevoir les messages
    public static void WebMemory(WebView2 web, bool visible) {
        try { if (web != null && web.CoreWebView2 != null) web.CoreWebView2.MemoryUsageTargetLevel = visible ? CoreWebView2MemoryUsageTargetLevel.Normal : CoreWebView2MemoryUsageTargetLevel.Low; }
        catch { }
    }

    // initScript : exécuté dans la page avant ses propres scripts (ex. historique des conversations)
    public static async void InitWeb(WebView2 web, string page, EventHandler<CoreWebView2WebMessageReceivedEventArgs> onMsg, string initScript = null) {
        try {
            var env = await WebEnv();
            await web.EnsureCoreWebView2Async(env);
            var cw = web.CoreWebView2;
            if (initScript != null) await cw.AddScriptToExecuteOnDocumentCreatedAsync(initScript);
            cw.Settings.IsStatusBarEnabled = false;
            cw.Settings.IsZoomControlEnabled = false;
            cw.WebMessageReceived += onMsg;
            cw.NewWindowRequested += (s, e) => { e.Handled = true; OpenExternal(e.Uri); };
            cw.NavigationStarting += (s, e) => { if (!e.Uri.StartsWith("file:")) { e.Cancel = true; OpenExternal(e.Uri); } };
            cw.Navigate(new Uri(Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), page)).AbsoluteUri);
        } catch (Exception ex) {
            Program.Log("WebView2", ex.ToString());
            // PC sans le composant WebView2 (rare, Windows 10 ancien) : sans lui, ni la discussion ni l'assistant ne s'affichent
            if (MessageBox.Show("Le composant d'affichage WebView2 n'a pas pu démarrer :\n" + ex.Message + "\n\nL'installer maintenant ? (gratuit, Microsoft)", "Bébène",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                try { Process.Start("https://go.microsoft.com/fwlink/p/?LinkId=2124703"); } catch { }
        }
    }
    static void OpenExternal(string uri) { if (uri.StartsWith("http")) try { Process.Start(uri); } catch { } }
}

class DarkColors : ProfessionalColorTable {
    static readonly Color Bg = Color.FromArgb(31, 31, 35), Hi = Color.FromArgb(217, 119, 87), Line = Color.FromArgb(58, 58, 64);
    public override Color ToolStripDropDownBackground { get { return Bg; } }
    public override Color ImageMarginGradientBegin { get { return Bg; } }
    public override Color ImageMarginGradientMiddle { get { return Bg; } }
    public override Color ImageMarginGradientEnd { get { return Bg; } }
    public override Color MenuBorder { get { return Line; } }
    public override Color MenuItemBorder { get { return Hi; } }
    public override Color MenuItemSelected { get { return Hi; } }
    public override Color SeparatorDark { get { return Line; } }
    public override Color SeparatorLight { get { return Bg; } }
    public override Color CheckBackground { get { return Line; } }
    public override Color CheckSelectedBackground { get { return Hi; } }
}
