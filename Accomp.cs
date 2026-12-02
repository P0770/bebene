using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

// Volet d écriture accompagnée (accomp.html) : une idée à la fois, aide progressive, zone « Écris ta version »,
// Vérifier (relecture du fond par Claude Haiku, sans réécrire) et Insérer (texte mot pour mot au repère ✍ du document).
// Collé au bord droit de l écran, au premier plan : le document reste visible à côté.
class AccompWindow : Form {
    readonly WebView2 web;
    Dictionary<string, object> seance;                    // null = liste des séances à reprendre
    List<string> again = new List<string>();
    static readonly System.Web.Script.Serialization.JavaScriptSerializer Js = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = 8 << 20 };

    public AccompWindow(string seanceId) {
        Text = "Bébène · accompagnement";
        Icon = Companion.AppIcon(new Size(32, 32));
        StartPosition = FormStartPosition.Manual; TopMost = true;
        var wa = Screen.FromPoint(Cursor.Position).WorkingArea; float k = Util.ScaleAt(Cursor.Position);
        int w = Math.Min((int)(400 * k), wa.Width / 3);
        Bounds = new Rectangle(wa.Right - w - (int)(8 * k), wa.Top + (int)(8 * k), w, wa.Height - (int)(16 * k));
        MinimumSize = new Size((int)(320 * k), (int)(420 * k));
        BackColor = Color.FromArgb(24, 24, 27);
        web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor };
        Controls.Add(web);
        if (!string.IsNullOrEmpty(seanceId)) seance = Seances.Load(seanceId);
        Util.InitWeb(web, "accomp.html", OnMessage);
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Util.DarkWindow(Handle, false); }

    void Post(string s) {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) { try { BeginInvoke((Action)(() => Post(s))); } catch { } return; }
        try { if (web.CoreWebView2 != null) web.CoreWebView2.PostWebMessageAsString(s); } catch (ObjectDisposedException) { }
    }
    // Travail COM ou Claude hors du fil de l interface (Word peut mettre quelques secondes) ; STA pour les objets Office
    static void Bg(string name, Action a) {
        var t = new Thread(() => { try { a(); } catch (Exception ex) { Program.Log("Accompagnement", ex.ToString()); } }) { IsBackground = true, Name = name };
        t.SetApartmentState(ApartmentState.STA); t.Start();
    }
    void SendSeance() {
        Post("theme\n" + (Settings.Bool("Light", false) ? "light" : "dark"));
        if (seance == null) { Post("seances\n" + Js.Serialize(Seances.EnCours())); return; }
        var s = seance;
        Bg("reprise", () => {
            try { again = Seances.Sync(s); } catch (Exception ex) { Program.Log("Accompagnement", "reprise : " + ex.Message); }   // document inaccessible : on montre quand même
            Post("seance\n" + Js.Serialize(new Dictionary<string, object> { { "seance", s }, { "again", again } }));
        });
    }
    static Dictionary<string, object> Idee(Dictionary<string, object> s, string id) {
        foreach (Dictionary<string, object> i in (System.Collections.ArrayList)s["idees"]) if (Convert.ToString(i["id"]) == id) return i;
        return null;
    }

    void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e) {
        string m; try { m = e.TryGetWebMessageAsString(); } catch { return; }
        var p = m.Split(new[] { '\n' }, 3);
        switch (p[0]) {
            case "ready": SendSeance(); break;
            case "ouvrir": if (p.Length > 1) { seance = Seances.Load(p[1]); SendSeance(); } break;
            case "brouillon": {                                   // brouillon\n<id>\n<texte> : gardé dans la séance (fermeture, reprise)
                var i = seance == null || p.Length < 3 ? null : Idee(seance, p[1]);
                if (i != null) { string b = p[2]; Seances.Edit(seance, () => i["brouillon"] = b); }
                break;
            }
            case "inserer": {                                     // inserer\n<id>\n<texte>
                if (seance == null || p.Length < 3) break;
                var s = seance; string id = p[1], txt = p[2];
                Bg("inserer", () => { var r = Seances.Inserer(s, id, txt); Post("insere\n" + id + "\n" + r.Replace("\n", " ") + "\n" + txt); });
                break;
            }
            case "reinserer": {                                   // passages perdus (document fermé sans enregistrer) : texte gardé remis
                if (seance == null) break;
                var s = seance; var list = new List<string>(again);
                Bg("reinserer", () => {
                    var done = new List<string>();
                    foreach (var id in list) { var i = Idee(s, id); if (i != null && Seances.Inserer(s, id, Convert.ToString(i["texte"])).Length == 0) done.Add(id); }
                    again.RemoveAll(done.Contains);
                    Post("reinsere\n" + Js.Serialize(again) + "\n" + Js.Serialize(done));
                });
                break;
            }
            case "relire": {                                      // relecture finale → enregistrée dans la séance (relecture), puis affichée
                if (seance == null) break;
                var s = seance;
                Bg("relire", () => {
                    var r = Relire(s);
                    var d = Js.DeserializeObject(r) as Dictionary<string, object>;
                    if (d != null && !d.ContainsKey("err")) Seances.Edit(s, () => s["relecture"] = d);
                    Post("relu\n" + r);
                });
                break;
            }
            case "amelio": {                                      // amelio\n<n°>\n<0|1> : amélioration cochée comme faite
                if (seance == null || p.Length < 3 || !seance.ContainsKey("relecture")) break;
                var l = ((Dictionary<string, object>)seance["relecture"])["ameliorations"] as System.Collections.IList; int n;   // object[] juste après la relecture, ArrayList après rechargement
                if (l != null && int.TryParse(p[1], out n) && n >= 0 && n < l.Count) { var it = (Dictionary<string, object>)l[n]; bool v = p[2] == "1"; Seances.Edit(seance, () => it["fait"] = v); }
                break;
            }
            case "rediger": {                                     // rediger\n<id>\n<texte déjà écrit (peut être vide)> → Bébène rédige ou complète
                if (seance == null || p.Length < 2) break;
                var i = Idee(seance, p[1]); if (i == null) break;
                string id = p[1], prompt = RedigePrompt(seance, i, p.Length > 2 ? p[2] : "");
                Bg("rediger", () => Post("redige\n" + id + "\n" + Ask("sonnet", RedigeSystem, prompt, 150000)));
                break;
            }
            case "verifier": {                                    // verifier\n<id>\n<texte>
                if (seance == null || p.Length < 3) break;
                var i = Idee(seance, p[1]); if (i == null) break;
                string id = p[1], prompt = VerifPrompt(seance, i, p[2]);
                Bg("verifier", () => Post("verif\n" + id + "\n" + Verifier(prompt)));
                break;
            }
        }
    }

    // ---- relecture du fond : Claude Haiku, sans outils ni réglages (rapide, peu de quota), réponse JSON ----
    static string VerifPrompt(Dictionary<string, object> s, Dictionary<string, object> i, string texte) {
        var kw = i.ContainsKey("motsCles") && i["motsCles"] is System.Collections.ArrayList ? string.Join(", ", ((System.Collections.ArrayList)i["motsCles"]).ToArray()) : "";
        return "Document : " + Convert.ToString(s["titre"]) + "\nSection : " + Get(i, "section") + "\nIdée attendue : " + Get(i, "idee") +
            "\nMots-clés attendus : " + kw + "\nRéférence (ne pas la recopier) : " + Get(i, "exemple") + "\n\nPassage écrit par l étudiant :\n<<<\n" + texte + "\n>>>";
    }
    static string Get(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v) : ""; }
    const string VerifSystem =
        "Tu relis un passage qu un étudiant rédige lui-même pour un document. Vérifie seulement le FOND : erreur factuelle, contresens, " +
        "idée attendue absente ou incomplète, mot-clé important oublié. Ignore le style et l orthographe, sauf si une faute change le sens. " +
        "Ne réécris jamais le passage et ne donne pas de phrase toute faite : dis quoi revoir, en 1 phrase courte par remarque, au plus 3 remarques. " +
        "Réponds UNIQUEMENT par ce JSON, en français : {\"ok\":true|false,\"remarques\":[\"...\"]} (ok = fond juste, remarques vide si rien à dire).";

    public static string Verifier(string prompt) { return Ask("haiku", VerifSystem, prompt, 90000); }

    // ---- « ✨ Écris-le » : Bébène rédige le passage (ou reprend et complète celui déjà commencé) ; l utilisateur relit puis insère ----
    const string RedigeSystem =
        "Tu rédiges UN passage d un document, à la place de l étudiant qui a demandé de l aide pour celui-ci. Suis l idée, la structure et les mots-clés donnés, " +
        "dans le ton et le niveau des passages déjà écrits, sans répéter ce qu ils disent. Si l étudiant a déjà commencé le passage, GARDE ses phrases et son style : " +
        "corrige seulement les erreurs de fond et complète ce qui manque. Longueur : celle d un paragraphe normal pour ce document (pas de remplissage). " +
        "Texte brut, sans titre, sans Markdown, sans guillemets autour. LaTeX : tu peux utiliser $...$ et les commandes usuelles. PowerPoint : quelques lignes courtes. " +
        "Mail : ton direct et poli. Réponds UNIQUEMENT par ce JSON, en français : {\"texte\":\"<le passage>\"}";
    static string RedigePrompt(Dictionary<string, object> s, Dictionary<string, object> i, string deja) {
        var kw = i.ContainsKey("motsCles") && i["motsCles"] is System.Collections.ArrayList ? string.Join(", ", ((System.Collections.ArrayList)i["motsCles"]).ToArray()) : "";
        var sb = new StringBuilder("Document : " + Get(s, "titre") + " (format " + Get(s, "format") + ")\n");
        var ctx = new StringBuilder();
        foreach (Dictionary<string, object> o in (System.Collections.ArrayList)s["idees"]) {
            string t = Get(o, "texte"); if (t.Length == 0 || o == i) continue;
            ctx.Append("- ").Append(Get(o, "id")).Append(" : ").Append(t.Replace("\n", " ")).Append('\n');
        }
        string c = ctx.ToString(); if (c.Length > 8000) c = c.Substring(c.Length - 8000);
        if (c.Length > 0) sb.Append("Passages déjà écrits (pour le ton et la cohérence) :\n").Append(c).Append('\n');
        sb.Append("Passage à rédiger : ").Append(Get(i, "id")).Append(" · section « ").Append(Get(i, "section")).Append(" »\nIdée : ").Append(Get(i, "idee"))
          .Append("\nStructure conseillée : ").Append(Get(i, "structure")).Append("\nMots-clés à placer : ").Append(kw).Append("\nExemple de référence : ").Append(Get(i, "exemple"));
        if (deja.Trim().Length > 0) sb.Append("\n\nDébut écrit par l étudiant (à garder et compléter) :\n<<<\n").Append(deja).Append("\n>>>");
        return sb.ToString();
    }

    // ---- relecture finale : tout le document + le plan → bilan et améliorations, que l utilisateur applique lui-même ----
    const string RelireSystem =
        "Tu fais la relecture finale d un document qu un étudiant a rédigé lui-même, passage par passage, en suivant un plan. " +
        "Propose au plus 6 améliorations concrètes, les plus utiles d abord : fond (erreur, idée manquante), structure, enchaînements entre passages, clarté, répétitions. " +
        "Ne réécris jamais de passage et ne donne pas de phrase toute faite : dis quoi faire et où. Ignore la mise en page et ce qui n a pas été rédigé par l étudiant. " +
        "Réponds UNIQUEMENT par ce JSON, en français : {\"bilan\":\"<2 phrases : points forts, priorité>\",\"ameliorations\":[{\"idee\":\"<id du passage, ou vide si global>\",\"type\":\"fond|structure|enchaînement|clarté|style\",\"titre\":\"<5 mots>\",\"conseil\":\"<1 à 2 phrases>\"}]}";
    public static string RelirePrompt(Dictionary<string, object> s, string doc) {
        var sb = new StringBuilder("Titre : " + Get(s, "titre") + "\nPlan (passages rédigés par l étudiant) :\n");
        foreach (Dictionary<string, object> i in (System.Collections.ArrayList)s["idees"])
            sb.Append("- ").Append(Get(i, "id")).Append(" [").Append(Get(i, "section")).Append("] ").Append(Get(i, "idee")).Append("\n  Texte : ").Append(Get(i, "texte").Replace("\n", " ")).Append('\n');
        if (doc.Length > 60000) doc = doc.Substring(0, 60000) + "\n[…]";
        return sb.Append("\nDocument complet :\n<<<\n").Append(doc).Append("\n>>>").ToString();
    }
    public static string Relire(Dictionary<string, object> s) {
        string doc;
        try { doc = Ecriture.ReadAll(Get(s, "format"), Get(s, "chemin")); } catch (Exception ex) { return Err("Document illisible : " + ex.Message); }
        return Ask("sonnet", RelireSystem, RelirePrompt(s, doc), 240000);
    }

    // claude -p sans outils, sans réglages ni MCP (rapide, ne touche à rien) ; renvoie le premier objet JSON de la réponse, sinon {"err"}
    internal static string Ask(string model, string system, string prompt, int timeoutMs) {
        try {
            var psi = new ProcessStartInfo("claude", "-p --model " + model + " --setting-sources \"\" --strict-mcp-config --no-session-persistence --tools \"\" --system-prompt \"" + system.Replace("\"", "\\\"") + "\"") {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, WorkingDirectory = Path.GetTempPath() };
            psi.EnvironmentVariables["CAVEMAN_DEFAULT_MODE"] = "off";
            using (var p = Process.Start(psi)) {
                using (var w = new StreamWriter(p.StandardInput.BaseStream, new UTF8Encoding(false))) w.Write(prompt);
                p.ErrorDataReceived += (s, e) => { }; p.BeginErrorReadLine();
                var outTask = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return Err("Bébène a mis trop de temps, réessaie."); }
                var o = outTask.Result;
                var j = Regex.Match(o, @"\{.*\}", RegexOptions.Singleline);
                if (!j.Success) return Err("Réponse illisible, réessaie.");
                Js.DeserializeObject(j.Value);                  // valide
                return j.Value;
            }
        } catch (Exception ex) { return Err("Relecture impossible : " + ex.Message); }
    }
    static string Err(string s) { return Js.Serialize(new Dictionary<string, object> { { "err", s } }); }
}
