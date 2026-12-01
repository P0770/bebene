using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

// Écriture accompagnée : repères « à rédiger » laissés dans le document par Bébène, et insertion du texte de l utilisateur.
// Repère : « [✍ 2.1] » dans Word, PowerPoint et un mail Outlook ; ligne « %✍ 2.1 » dans un fichier LaTeX.
// Le texte est inséré MOT POUR MOT (seuls les retours à la ligne sont adaptés au format).
// Formats : word, ppt, mail (fichier ouvert, par COM) ; tex (fichier sur le disque, rechargé par l éditeur).
static class Ecriture {
    public static string Tag(string id) { return "[✍ " + id + "]"; }
    static readonly Regex TagRx = new Regex(@"\[✍ ([0-9]+(?:\.[0-9]+)*)\]");
    static Regex TexLine(string id) { return new Regex(@"^([ \t]*)%[ \t]*✍[ \t]*" + Regex.Escape(id) + @"(?![0-9.]).*$", RegexOptions.Multiline); }
    static readonly Regex TexAny = new Regex(@"^[ \t]*%[ \t]*✍[ \t]*([0-9]+(?:\.[0-9]+)*)", RegexOptions.Multiline);

    // Format d après l extension (ou le nom donné : word, ppt, mail, tex)
    public static string KindOf(string kindOrPath) {
        var k = (kindOrPath ?? "").ToLowerInvariant();
        if (k == "word" || k == "ppt" || k == "mail" || k == "tex") return k;
        var ext = Path.GetExtension(k);
        if (ext == ".doc" || ext == ".docx" || ext == ".docm" || ext == ".rtf") return "word";
        if (ext == ".ppt" || ext == ".pptx" || ext == ".pptm") return "ppt";
        if (ext == ".tex") return "tex";
        return "";
    }

    // Repères encore à remplir, dans l ordre du document
    public static List<string> Reperes(string kind, string path) {
        var res = new List<string>();
        string text = ReadAll(kind, path);
        var rx = kind == "tex" ? TexAny : TagRx;
        foreach (Match m in rx.Matches(text)) if (!res.Contains(m.Groups[1].Value)) res.Add(m.Groups[1].Value);
        return res;
    }

    // Texte complet du document (pour la relecture et le repérage)
    public static string ReadAll(string kind, string path) {
        switch (kind) {
            case "tex": { Encoding enc; return TexRead(path, out enc); }
            case "word": return Norm((string)WordDoc(path).Content.Text);
            case "mail": return Norm((string)MailDoc().Content.Text);
            case "ppt": {
                var sb = new StringBuilder();
                foreach (dynamic sl in PptPres(path).Slides)
                    foreach (dynamic sh in sl.Shapes)
                        if ((int)sh.HasTextFrame != 0) sb.Append((string)sh.TextFrame.TextRange.Text).Append('\n');
                return Norm(sb.ToString());
            }
        }
        throw new Exception("format inconnu : " + kind);
    }

    // Remplace le repère par le texte. Renvoie "" si c est fait, sinon la raison.
    public static string Inserer(string kind, string path, string id, string texte) {
        try {
            texte = (texte ?? "").Replace("\r\n", "\n").TrimEnd('\n');
            switch (kind) {
                case "tex": return InsertTex(path, id, texte);
                case "word": return InsertWord(WordDoc(path), id, texte);
                case "mail": return InsertWord(MailDoc(), id, texte);
                case "ppt": return InsertPpt(path, id, texte);
            }
            return "format inconnu : " + kind;
        } catch (Exception e) { return e.Message; }
    }

    static string InsertTex(string path, string id, string texte) {
        Encoding enc; var src = TexRead(path, out enc);
        texte = TexSafe(texte);
        var rx = TexLine(id); var m = rx.Match(src);
        if (!m.Success) return enc.CodePage == 1252 ? "le fichier n est pas en UTF-8 (accents anciens) : enregistre-le en UTF-8 dans ton éditeur, puis réessaie" : "repère " + id + " introuvable";
        string indent = m.Groups[1].Value;
        bool crlf = m.Value.EndsWith("\r");                 // « . » avale le \r d une fin de ligne Windows : on le remet
        string nl = crlf ? "\r\n" : "\n";
        string bloc = indent + texte.Replace("\n", nl + indent) + (crlf ? "\r" : "");
        src = src.Substring(0, m.Index) + bloc + src.Substring(m.Index + m.Length);
        File.WriteAllText(path, src, enc);                  // même encodage qu à la lecture (sinon les accents d un fichier Latin-1 sont abîmés)
        return "";
    }
    // Lit un .tex dans son encodage : UTF-8 (avec ou sans BOM, gardé), sinon Windows-1252 (fichiers « latin1 » anciens)
    static string TexRead(string path, out Encoding enc) {
        var b = File.ReadAllBytes(path);
        bool bom = b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;
        try { enc = new UTF8Encoding(bom, true); return enc.GetString(b, bom ? 3 : 0, b.Length - (bom ? 3 : 0)); }
        catch (DecoderFallbackException) { enc = Encoding.GetEncoding(1252); return enc.GetString(b); }
    }
    // Texte de l utilisateur prêt pour LaTeX : % & # _ échappés hors des formules $…$ (sinon la compilation casse ou la fin de ligne disparaît).
    // Ce qui est déjà échappé (%) et les formules restent tels quels ; le reste est mot pour mot.
    public static string TexSafe(string t) {
        var sb = new StringBuilder(t.Length + 8); bool math = false;
        for (int i = 0; i < t.Length; i++) {
            char c = t[i]; bool esc = i > 0 && t[i - 1] == (char)92;
            if (c == (char)36 && !esc) math = !math;
            else if (!math && !esc && "%&#_".IndexOf(c) >= 0) sb.Append((char)92);
            sb.Append(c);
        }
        return sb.ToString();
    }

    static string InsertWord(dynamic doc, string id, string texte) {
        dynamic r = doc.Content; dynamic f = r.Find;
        f.ClearFormatting(); f.MatchWildcards = false; f.Forward = true; f.Wrap = 0;   // wdFindStop
        if (!(bool)f.Execute(Tag(id))) return "repère " + id + " introuvable";
        r.Text = texte.Replace("\n", "\r");                 // r couvre maintenant le texte inséré
        r.HighlightColorIndex = 0;                          // wdNoHighlight : le surlignage du repère ne déborde pas sur le texte
        try { r.Select(); doc.ActiveWindow.ScrollIntoView(r, true); } catch { }   // montre l endroit (fenêtre cachée : sans effet)
        SaveIfFile(doc);
        return "";
    }

    static string InsertPpt(string path, string id, string texte) {
        dynamic pres = PptPres(path);
        foreach (dynamic sl in pres.Slides)
            foreach (dynamic sh in sl.Shapes) {
                if ((int)sh.HasTextFrame == 0) continue;
                dynamic found = sh.TextFrame.TextRange.Find(Tag(id));
                if (found == null) continue;
                found.Text = texte.Replace("\n", "\r");
                try { pres.Windows[1].View.GotoSlide((int)sl.SlideIndex); } catch { }
                SaveIfFile(pres);
                return "";
            }
        return "repère " + id + " introuvable";
    }

    // Enregistre après chaque insertion (rien de perdu si l utilisateur quitte sans enregistrer).
    // Pas pour un mail (WordEditor sans fichier : Outlook garde le brouillon) ni un document jamais enregistré.
    static void SaveIfFile(dynamic doc) {
        try { if (((string)doc.Path).Length > 0) doc.Save(); } catch { }
    }

    // ---- documents ouverts (COM) ----
    static dynamic App(string progId, string nom) {
        try { return Marshal.GetActiveObject(progId); }
        catch { throw new Exception(nom + " n est pas ouvert"); }
    }
    static bool Same(string a, string b) {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); } catch { return false; }
    }
    // Application ouverte ; si on connaît le fichier et qu elle est fermée, on la lance (reprise d une séance plus tard)
    static dynamic AppOrStart(string progId, string nom, string path) {
        try { return Marshal.GetActiveObject(progId); } catch { }
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) throw new Exception(nom + " n est pas ouvert");
        dynamic app = Activator.CreateInstance(Type.GetTypeFromProgID(progId));
        app.Visible = true; return app;
    }
    static dynamic WordDoc(string path) {
        dynamic app = AppOrStart("Word.Application", "Word", path);
        if (!string.IsNullOrEmpty(path)) {
            foreach (dynamic d in app.Documents) if (Same((string)d.FullName, path)) return d;
            if (File.Exists(path)) return app.Documents.Open(Path.GetFullPath(path));   // fermé entre-temps : on le rouvre
            throw new Exception("document introuvable : " + path);
        }
        if ((int)app.Documents.Count == 0) throw new Exception("aucun document ouvert dans Word");
        return app.ActiveDocument;
    }
    static dynamic PptPres(string path) {
        dynamic app = AppOrStart("PowerPoint.Application", "PowerPoint", path);
        if (!string.IsNullOrEmpty(path)) {
            foreach (dynamic p in app.Presentations) if (Same((string)p.FullName, path)) return p;
            if (File.Exists(path)) return app.Presentations.Open(Path.GetFullPath(path));
            throw new Exception("présentation introuvable : " + path);
        }
        if ((int)app.Presentations.Count == 0) throw new Exception("aucune présentation ouverte");
        return app.ActivePresentation;
    }
    // Mail en cours de rédaction : fenêtre de message, sinon réponse dans le volet de lecture
    static dynamic MailDoc() {
        dynamic app = App("Outlook.Application", "Outlook");
        dynamic insp = null; try { insp = app.ActiveInspector(); } catch { }
        if (insp != null) return insp.WordEditor;
        dynamic ex = null; try { ex = app.ActiveExplorer(); } catch { }
        if (ex != null) { dynamic d = null; try { d = ex.ActiveInlineResponseWordEditor; } catch { } if (d != null) return d; }
        throw new Exception("aucun mail en cours de rédaction dans Outlook");
    }
    static string Norm(string s) { return (s ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace('\v', '\n'); }

    // ---- squelette : consigne envoyée à Claude (option « Je rédige, Bébène m accompagne ») ----
    // Claude crée le document SANS le contenu important, avec un repère par idée, puis renvoie le plan dans un bloc ```seance-bebene```.
    // (Le gardien interdit à Claude d écrire dans les données de Bébène : c est Bébène qui extrait le bloc et enregistre la séance.)
    public static string ConsigneSquelette(string format, string chemin) {
        string rep = format == "tex"
            ? "une ligne seule « %✍ <id> » (commentaire LaTeX, ex. « %✍ 2.1 ») à l endroit exact du passage"
            : "le texte exact « [✍ <id>] » (ex. « [✍ 2.1] »), seul dans son paragraphe" + (format == "ppt" ? " ou sa zone de texte" : "") + ", surligné en jaune";
        string doc = format == "mail" ? "le mail en cours de rédaction dans Outlook (ou un nouveau brouillon)" :
            "le document " + (format == "word" ? "Word (.docx)" : format == "ppt" ? "PowerPoint (.pptx)" : "LaTeX (.tex)") + (string.IsNullOrEmpty(chemin) ? "" : " « " + chemin + " »");
        return
"MODE ACCOMPAGNEMENT, étape « squelette ». Reprends le plan validé dans cette conversation.\n" +
"1. Crée " + doc + " avec TOUT SAUF le contenu important : page de titre, titres et sous-titres, mise en page, figures et légendes, tableaux, schémas, références, préambule, formules déjà données par la source.\n" +
"2. À la place de chaque passage que l utilisateur doit rédiger lui-même (une idée = un paragraphe court), mets " + rep + ". Ids numérotés comme le plan (1.1, 1.2, 2.1…), uniques, dans l ordre du document. N écris AUCUNE phrase de ces passages, ni brouillon, ni exemple dans le document.\n" +
(format == "tex" ? "Fichier en UTF-8 (pas d accents codés en Latin-1).\n" : "") +
"3. Ne crée aucun autre fichier. Ouvre le document à la fin pour que l utilisateur le voie.\n" +
"4. Termine ta réponse par une phrase courte, puis le plan de la séance dans un bloc de code ```seance-bebene contenant UNIQUEMENT ce JSON :\n" +
"{\"titre\":\"…\",\"format\":\"" + format + "\",\"chemin\":\"<chemin complet du document, vide pour un mail>\",\"idees\":[{\"id\":\"1.1\",\"section\":\"<titre de la section>\",\"idee\":\"<ce que le passage doit dire, une phrase>\",\"motsCles\":[\"…\"],\"structure\":\"<plan de la phrase : cause → conséquence → exemple…>\",\"exemple\":\"<une phrase exemple, montrée seulement en dernier recours>\",\"schema\":\"<facultatif : diagramme mermaid qui aide à rédiger>\"}]}\n" +
"Une entrée par repère, mêmes ids. Mots-clés : 3 à 6, tirés de la source. Tout en français.";
    }
}

// Séances d écriture accompagnée : %LOCALAPPDATA%\ClaudeCompanion\seances\<id>.json
// { id, titre, format, chemin, cree, idees:[{id, section, idee, motsCles[], structure, exemple, schema, texte, fait}] }
static class Seances {
    public static string Dir {
        get { var d = Environment.GetEnvironmentVariable("BEBENE_SEANCES"); return string.IsNullOrEmpty(d) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeCompanion", "seances") : d; }
    }
    static readonly System.Web.Script.Serialization.JavaScriptSerializer Js = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = 8 << 20 };
    static readonly Regex Bloc = new Regex(@"```seance-bebene[ \t]*\r?\n(.*?)\r?\n```", RegexOptions.Singleline);

    // Extrait le bloc de la réponse de Claude, le vérifie et l enregistre. Renvoie la séance (null + raison si invalide).
    public static Dictionary<string, object> FromReply(string reply, out string err) {
        err = "";
        var m = Bloc.Match(reply ?? "");
        if (!m.Success) { err = "pas de bloc seance-bebene"; return null; }
        Dictionary<string, object> s;
        try { s = Js.Deserialize<Dictionary<string, object>>(m.Groups[1].Value); } catch (Exception e) { err = "JSON invalide : " + e.Message; return null; }
        string fmt = S(s, "format");
        if (fmt != "word" && fmt != "ppt" && fmt != "mail" && fmt != "tex") { err = "format inconnu : " + fmt; return null; }
        if (fmt != "mail" && S(s, "chemin").Length == 0) { err = "chemin manquant"; return null; }
        var idees = s.ContainsKey("idees") ? s["idees"] as System.Collections.ArrayList : null;
        if (idees == null || idees.Count == 0) { err = "aucune idée"; return null; }
        var vus = new HashSet<string>();
        foreach (var o in idees) {
            var i = o as Dictionary<string, object>;
            if (i == null || S(i, "id").Length == 0 || !vus.Add(S(i, "id"))) { err = "idée sans id ou id en double"; return null; }
            i["texte"] = ""; i["fait"] = false;
        }
        s["id"] = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        s["cree"] = DateTime.Now.ToString("s");
        Save(s);
        return s;
    }
    // Repères du plan absents du document (squelette incomplet) ; vide = tout est en place
    public static List<string> Manquants(Dictionary<string, object> s) {
        var doc = Ecriture.Reperes(S(s, "format"), S(s, "chemin"));
        var res = new List<string>();
        foreach (Dictionary<string, object> i in (System.Collections.ArrayList)s["idees"]) if (!(bool)i["fait"] && !doc.Contains(S(i, "id"))) res.Add(S(i, "id"));
        return res;
    }
    // Insère le texte de l utilisateur et marque l idée faite
    public static string Inserer(Dictionary<string, object> s, string id, string texte) {
        var r = Ecriture.Inserer(S(s, "format"), S(s, "chemin"), id, texte);
        if (r.Length > 0) return r;
        lock (L) foreach (Dictionary<string, object> i in (System.Collections.ArrayList)s["idees"]) if (S(i, "id") == id) { i["texte"] = texte; i["fait"] = true; i["brouillon"] = ""; }
        Save(s); return "";
    }
    // Reprise : le document fait foi. Repère disparu = idée faite (écrite directement dans le document) ;
    // repère revenu alors que l idée était faite (document fermé sans enregistrer) = à réinsérer, le texte est gardé dans la séance.
    // Renvoie les ids à réinsérer.
    public static List<string> Sync(Dictionary<string, object> s) {
        var doc = Ecriture.Reperes(S(s, "format"), S(s, "chemin"));
        var again = new List<string>();
        // mail : c est le mail ACTIF qu on lit ; s il n a aucun repère de la séance, ce n est sans doute pas le bon → on ne touche à rien
        if (S(s, "format") == "mail") {
            bool any = false;
            foreach (Dictionary<string, object> i in (System.Collections.ArrayList)s["idees"]) if (doc.Contains(S(i, "id"))) { any = true; break; }
            if (!any) throw new Exception("ce mail ne contient aucun repère de la séance (ouvre le bon brouillon)");
        }
        lock (L)
        foreach (Dictionary<string, object> i in (System.Collections.ArrayList)s["idees"]) {
            bool there = doc.Contains(S(i, "id")), fait = i.ContainsKey("fait") && (bool)i["fait"];
            if (!there && !fait) i["fait"] = true;
            else if (there && fait) { i["fait"] = false; if (S(i, "texte").Length > 0) again.Add(S(i, "id")); }
        }
        lock (L) s["vu"] = DateTime.Now.ToString("s");
        Save(s); return again;
    }
    // Séances pas finies, la plus récemment utilisée d abord : [{id, titre, format, chemin, reste, total, vu}]
    public static List<Dictionary<string, object>> EnCours() {
        var res = new List<Dictionary<string, object>>();
        if (!Directory.Exists(Dir)) return res;
        foreach (var f in Directory.GetFiles(Dir, "*.json")) {
            Dictionary<string, object> s; try { s = Js.Deserialize<Dictionary<string, object>>(File.ReadAllText(f, Encoding.UTF8)); } catch { continue; }
            var idees = s.ContainsKey("idees") ? s["idees"] as System.Collections.ArrayList : null; if (idees == null) continue;
            int reste = 0; foreach (Dictionary<string, object> i in idees) if (!(i.ContainsKey("fait") && (bool)i["fait"])) reste++;
            if (reste == 0) continue;
            res.Add(new Dictionary<string, object> { { "id", S(s, "id") }, { "titre", S(s, "titre") }, { "format", S(s, "format") }, { "chemin", S(s, "chemin") },
                { "reste", reste }, { "total", idees.Count }, { "vu", S(s, "vu").Length > 0 ? S(s, "vu") : S(s, "cree") } });
        }
        res.Sort((a, b) => string.CompareOrdinal((string)b["vu"], (string)a["vu"]));
        return res;
    }
    static readonly object L = new object();              // le volet enregistre les brouillons pendant qu une insertion se termine en arrière-plan
    // modifie la séance puis l enregistre, sous le même verrou que les fils d arrière-plan (sinon « Collection was modified » pendant l enregistrement)
    public static void Edit(Dictionary<string, object> s, Action a) { lock (L) { a(); Save(s); } }
    public static void Save(Dictionary<string, object> s) {
        lock (L) {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(Path.Combine(Dir, S(s, "id") + ".json"), Js.Serialize(s), new UTF8Encoding(false));
        }
    }
    public static Dictionary<string, object> Load(string id) {
        var f = Path.Combine(Dir, Path.GetFileName(id) + ".json");
        return File.Exists(f) ? Js.Deserialize<Dictionary<string, object>>(File.ReadAllText(f, Encoding.UTF8)) : null;
    }
    static string S(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v) : ""; }
}
