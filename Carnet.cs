using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

// Carnet de bord : document qui se construit au fil des échanges d un projet. Il RECENSE (sources, points critiques, journal,
// questions), rangé par thèmes, sans conclusion. On n ajoute que : une entrée écrite n est jamais réécrite ; une précision
// s ajoute sous l entrée concernée (« ↳ »). Source = Markdown (projets/<p>/carnet.md, études : projets/<p>/carnet/<étude>.md),
// copie Word (.docx) régénérée à chaque ajout, sans Word (OpenXML écrit à la main). Word ouvert sur le fichier = copie en attente,
// réessayée à chaque ajout et toutes les minutes.
static class Carnet {
    static readonly JavaScriptSerializer Js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
    public static readonly string[] Sections = { "Sources et état de l'art", "Points critiques", "Journal de l'avancement", "Questions ouvertes" };
    const string EtudesSec = "Études";
    static readonly object Lk = new object();

    static string Root { get { var d = Environment.GetEnvironmentVariable("BEBENE_PROJETS"); return string.IsNullOrEmpty(d) ? Path.Combine(Setup.Hub, "projets") : d; } }
    static string Safe(string s) { s = Regex.Replace((s ?? "").Trim(), @"[\\/:*?""<>|]", "-"); return s.Length > 60 ? s.Substring(0, 60).Trim() : s; }
    public static string Md(string project, string etude) {
        string d = Path.Combine(Root, project);
        return string.IsNullOrEmpty(etude) ? Path.Combine(d, "carnet.md") : Path.Combine(d, "carnet", Safe(etude) + ".md");
    }
    public static string Docx(string md) { return Path.ChangeExtension(md, ".docx"); }
    public static bool Exists(string project) { return !string.IsNullOrEmpty(project) && File.Exists(Md(project, "")); }
    public static List<string> Etudes(string project) {
        var r = new List<string>();
        try { foreach (var f in Directory.GetFiles(Path.Combine(Root, project, "carnet"), "*.md")) r.Add(Path.GetFileNameWithoutExtension(f)); } catch { }
        r.Sort(StringComparer.CurrentCultureIgnoreCase); return r;
    }
    static string Today { get { return DateTime.Now.ToString("dd.MM.yyyy"); } }

    // ---- création ----
    static string Skeleton(string project, string etude) {
        var sb = new StringBuilder();
        sb.Append(string.IsNullOrEmpty(etude) ? "# Carnet de bord · " + project : "# Étude · " + etude).Append("\n\n");
        sb.Append("*" + (string.IsNullOrEmpty(etude) ? "Projet « " + project + " »" : "Projet « " + project + " »") + " · commencé le " + Today
            + ". Recensement des échanges, complété au fil de l'eau ; rien n'est corrigé, une précision s'ajoute sous l'entrée concernée (↳).*\n\n");
        foreach (var s in Sections) sb.Append("## ").Append(s).Append("\n\n");
        if (string.IsNullOrEmpty(etude)) sb.Append("## ").Append(EtudesSec).Append("\n\n");
        return sb.ToString();
    }
    public static string Ensure(string project, string etude) {
        string md = Md(project, etude);
        lock (Lk) {
            if (!File.Exists(md)) {
                Directory.CreateDirectory(Path.GetDirectoryName(md));
                Write(md, Skeleton(project, etude));
                if (!string.IsNullOrEmpty(etude)) {              // le carnet du projet garde une ligne par étude (pas son contenu)
                    string pm = Md(project, "");
                    if (!File.Exists(pm)) Write(pm, Skeleton(project, ""));
                    var L = Load(pm);
                    InsertIn(L, EtudesSec, null, new[] { "- **" + Path.GetFileNameWithoutExtension(md) + "** · commencée le " + Today + " (carnet/" + Path.GetFileName(Docx(md)) + ")" });
                    Write(pm, string.Join("\n", L));
                }
            }
        }
        return md;
    }

    // ---- insertion : jamais de réécriture, seulement des lignes ajoutées en fin de section / sous-section ----
    static List<string> Load(string md) { return File.ReadAllText(md, Encoding.UTF8).Replace("\r\n", "\n").TrimEnd('\n').Split('\n').ToList(); }
    static int Find(List<string> L, string prefix, string title, int from, int to) {
        for (int i = from; i < to; i++) if (L[i].StartsWith(prefix) && string.Equals(L[i].Substring(prefix.Length).Trim(), title, StringComparison.CurrentCultureIgnoreCase)) return i;
        return -1;
    }
    static int End(List<string> L, int start, int level) {                // fin du bloc ouvert par un titre de niveau level (## = 2)
        for (int i = start + 1; i < L.Count; i++) { var m = Regex.Match(L[i], @"^(#{1,6}) "); if (m.Success && m.Groups[1].Length <= level) return i; }
        return L.Count;
    }
    // ajoute des lignes à la fin de la section (et de la sous-section « ### sub », créée au besoin) ; renvoie false si la section manque
    static void InsertIn(List<string> L, string section, string sub, IList<string> lines) {
        int s = Find(L, "## ", section, 0, L.Count);
        if (s < 0) { while (L.Count > 0 && L[L.Count - 1] == "") L.RemoveAt(L.Count - 1); L.Add(""); L.Add("## " + section); L.Add(""); s = L.Count - 2; }
        int e = End(L, s, 2), at;
        if (!string.IsNullOrEmpty(sub)) {
            int h = Find(L, "### ", sub, s + 1, e);
            if (h < 0) { at = Trim(L, s, e); var hd = L[at - 1] == "" ? new[] { "### " + sub, "" } : new[] { "", "### " + sub, "" }; L.InsertRange(at, hd); at += hd.Length; L.InsertRange(at, lines); Pad(L, at + lines.Count); return; }
            e = End(L, h, 3); s = h;
        }
        at = Trim(L, s, e);
        var add = new List<string>();
        if (lines.Count > 0 && lines[0].StartsWith("#") && L[at - 1] != "") add.Add("");   // un titre d entrée est précédé d une ligne vide
        add.AddRange(lines);
        L.InsertRange(at, add); Pad(L, at + add.Count);
    }
    static int Trim(List<string> L, int s, int e) { int at = e; while (at - 1 > s && L[at - 1] == "") at--; if (at == s + 1) { L.Insert(at, ""); at++; } return at; }
    static void Pad(List<string> L, int i) { if (i < L.Count && L[i] != "") L.Insert(i, ""); }
    // précision sous une entrée existante : PC-n, titre de source (#### …) ou début d une question
    static bool Under(List<string> L, string cible, string line) {
        cible = (cible ?? "").Trim(); if (cible.Length < 3) return false;
        int qs = Find(L, "## ", Sections[3], 0, L.Count), qe = qs < 0 ? -1 : End(L, qs, 2);   // une question ne se cherche que dans « Questions ouvertes »
        for (int i = 0; i < L.Count; i++) {
            string t = L[i];
            bool hit = Regex.IsMatch(cible, @"^PC-\d+$") ? t.StartsWith("- **" + cible + "**")
                : t.StartsWith("#### ") ? t.Substring(5).Trim().StartsWith(cible, StringComparison.CurrentCultureIgnoreCase)
                : i > qs && i < qe && t.StartsWith("- ") && t.Substring(2).StartsWith(cible, StringComparison.CurrentCultureIgnoreCase);
            if (!hit) continue;
            int j = i + 1;
            if (t.StartsWith("#### ")) { while (j < L.Count && !L[j].StartsWith("#")) j++; while (j - 1 > i && L[j - 1] == "") j--; L.Insert(j, "- ↳ " + line); }
            else { while (j < L.Count && L[j].StartsWith("  ")) j++; L.Insert(j, "  - ↳ " + line); }
            return true;
        }
        return false;
    }

    // applique la réponse JSON (nouveautés) au Markdown ; renvoie le résumé « +1 source, +2 points critiques »
    public static string Apply(string md, string json, string conv) {
        var o = Js.DeserializeObject(json) as Dictionary<string, object>;
        if (o == null) return "";
        int ns = 0, nc = 0, np = 0, nj = 0, nq = 0;
        string from = string.IsNullOrEmpty(conv) ? "" : " · " + conv.Replace("*", "");
        lock (Lk) {
            var L = Load(md);
            foreach (var s in Items(o, "sources")) {
                string refe = Get(s, "ref"); if (refe.Length == 0) continue;
                if (L.Any(l => l.StartsWith("#### ") && string.Equals(l.Substring(5).Trim(), refe, StringComparison.CurrentCultureIgnoreCase))) continue;   // déjà recensée
                var lines = new List<string> { "#### " + refe, "*Ajoutée le " + Today + from + "*", "" };
                foreach (var f in new[] { new[] { "apport", "Apport" }, new[] { "retenir", "À retenir" }, new[] { "proprietes", "Propriétés et valeurs" }, new[] { "limites", "Limites signalées" } })
                    if (Get(s, f[0]).Length > 0) lines.Add("- **" + f[1] + "** : " + Get(s, f[0]));
                if (lines.Count == 3) continue;
                InsertIn(L, Sections[0], Cap(Get(s, "theme"), "Divers"), lines); ns++;
            }
            int pc = L.Select(l => Regex.Match(l, @"^- \*\*PC-(\d+)\*\*")).Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value)).DefaultIfEmpty(0).Max();
            foreach (var c in Items(o, "critiques")) {
                string t = Get(c, "texte"); if (t.Length == 0) continue;
                string src = Get(c, "source");
                InsertIn(L, Sections[1], Cap(Get(c, "categorie"), "Autre"), new[] { "- **PC-" + (++pc) + "** · " + t + " *(" + (src.Length > 0 ? "source : " + src + " · " : "") + Today + ")*" }); nc++;
            }
            foreach (var p in Items(o, "precisions")) {
                string t = Get(p, "texte"); if (t.Length == 0) continue;
                if (Under(L, Get(p, "cible"), "*" + Today + "* : " + t)) np++;
                else { InsertIn(L, Sections[2], Today, new[] { "- ↳ " + (Get(p, "cible").Length > 0 ? Get(p, "cible") + " : " : "") + t }); np++; }
            }
            var jl = Strings(o, "journal");
            if (jl.Count > 0) { InsertIn(L, Sections[2], Today, jl.Select(x => "- " + x + (from.Length > 0 ? " *(" + from.Substring(3) + ")*" : "")).ToList()); nj = jl.Count; }
            foreach (var q in Strings(o, "questions")) { InsertIn(L, Sections[3], null, new[] { "- " + q + " *(" + Today + ")*" }); nq++; }
            if (ns + nc + np + nj + nq == 0) return "";
            Write(md, string.Join("\n", L));
        }
        var r = new List<string>();
        if (ns > 0) r.Add("+" + ns + " source" + (ns > 1 ? "s" : ""));
        if (nc > 0) r.Add("+" + nc + " point" + (nc > 1 ? "s" : "") + " critique" + (nc > 1 ? "s" : ""));
        if (np > 0) r.Add("+" + np + " précision" + (np > 1 ? "s" : ""));
        if (nj > 0) r.Add("+" + nj + " au journal");
        if (nq > 0) r.Add("+" + nq + " question" + (nq > 1 ? "s" : ""));
        return string.Join(", ", r.ToArray());
    }
    public static void Note(string md, string text) {                  // note à la main → journal du jour
        lock (Lk) { var L = Load(md); InsertIn(L, Sections[2], Today, new[] { "- ✏️ " + text.Trim().Replace("\n", " ") }); Write(md, string.Join("\n", L)); }
    }
    static string Cap(string s, string def) { s = (s ?? "").Trim(); if (s.Length == 0) return def; return char.ToUpper(s[0]) + s.Substring(1); }
    static string Get(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v != null ? Regex.Replace(v.ToString(), @"\s+", " ").Trim() : ""; }
    static IEnumerable<Dictionary<string, object>> Items(Dictionary<string, object> o, string k) {
        object v; if (!o.TryGetValue(k, out v) || !(v is IList)) yield break;
        foreach (var x in (IList)v) if (x is Dictionary<string, object>) yield return (Dictionary<string, object>)x;
    }
    static List<string> Strings(Dictionary<string, object> o, string k) {
        object v; var r = new List<string>();
        if (o.TryGetValue(k, out v) && v is IList) foreach (var x in (IList)v) { var s = Regex.Replace((x ?? "").ToString(), @"\s+", " ").Trim(); if (s.Length > 0) r.Add(s); }
        return r;
    }

    // ---- après chaque échange : Haiku relève les nouveautés ----
    const string System_ =
        "Tu tiens le CARNET DE BORD d un projet. Tu RECENSES ce qui apparaît dans le dernier échange, sans rien conclure, déduire, juger, résumer en avis ni recommander. " +
        "Tu ne réécris rien : renvoie seulement ce qui est NOUVEAU par rapport au carnet actuel. Range par thème, pas dans l ordre de la conversation. " +
        "sources : chaque papier, article, norme, livre, cours, site, document ou état de l art cité ou lu, avec ce qu il contient : theme (court ; reprends un thème existant si possible), " +
        "ref (auteurs, titre, année, ou chemin / URL), apport (ce que dit la source), retenir (ce qui concerne ce projet), proprietes (propriétés physiques, géométriques, matériaux, " +
        "valeurs chiffrées avec unités, telles qu elles sont données), limites (limites ou conditions de validité mentionnées) ; champ vide si absent. " +
        "critiques : ce à quoi il faut faire attention (contrainte, risque, tolérance, valeur limite, condition, incompatibilité) : categorie (Physique, Géométrie, Matériaux, " +
        "Fabrication, Mesure, Sécurité, Logiciel, Organisation ou Autre ; reprends les catégories existantes), texte, source (le papier ou document d où vient le point, en quelques mots ; vide s il vient seulement de la discussion ; jamais de date). " +
        "precisions : complément ou changement sur une entrée DÉJÀ dans le carnet : cible (exactement « PC-n », le titre exact d une source, ou le début exact d une question ouverte), texte. " +
        "journal : ce qui a été fait, lu, essayé, mesuré, choisi ou laissé en suspens dans cet échange, une ligne factuelle par élément (pense-bête de l avancement). " +
        "questions : questions soulevées et restées sans réponse. " +
        "Rien de notable (salutations, question banale, petite retouche) : listes vides. Français, phrases courtes, chiffres et unités exacts, aucune invention. " +
        "Réponds UNIQUEMENT par ce JSON : {\"sources\":[{\"theme\":\"\",\"ref\":\"\",\"apport\":\"\",\"retenir\":\"\",\"proprietes\":\"\",\"limites\":\"\"}]," +
        "\"critiques\":[{\"categorie\":\"\",\"texte\":\"\",\"source\":\"\"}],\"precisions\":[{\"cible\":\"\",\"texte\":\"\"}],\"journal\":[\"\"],\"questions\":[\"\"]}";
    static string Digest(string md) {                                  // carnet trop long : titres, points critiques et questions suffisent pour éviter les doublons
        string t = File.ReadAllText(md, Encoding.UTF8);
        if (t.Length <= 16000) return t;
        var L = t.Replace("\r\n", "\n").Split('\n'); var sb = new StringBuilder(); bool q = false;
        foreach (var l in L) {
            if (l.StartsWith("## ")) q = l.Substring(3).Trim() == Sections[3];
            if (l.StartsWith("#") || l.StartsWith("- **PC-") || (q && l.StartsWith("- "))) sb.Append(l).Append('\n');
        }
        return sb.ToString();
    }
    static string Clip(string s, int n) { s = s ?? ""; return s.Length <= n ? s : s.Substring(0, n / 2) + "\n[…]\n" + s.Substring(s.Length - n / 2); }
    // renvoie le résumé des ajouts ("" = rien), ou lève une exception
    public static string Add(string project, string etude, string conv, string question, string answer, Func<string, string, string, string> ask) {
        string md = Ensure(project, etude);
        string prompt = "Carnet actuel :\n<<<\n" + Digest(md) + "\n>>>\n\nConversation : " + (conv ?? "") + "\n\nMessage de l utilisateur :\n<<<\n" + Clip(question, 6000)
            + "\n>>>\n\nRéponse de l assistant :\n<<<\n" + Clip(answer, 14000) + "\n>>>";
        string json = ask("haiku", System_, prompt);
        var o = Js.DeserializeObject(json) as Dictionary<string, object>;
        if (o != null && o.ContainsKey("err")) throw new Exception(o["err"].ToString());
        string r = Apply(md, json, conv);
        if (r.Length > 0 || Pending.Count > 0) Export(md);
        return r;
    }

    // ---- copie Word ----
    static readonly HashSet<string> Pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    static Timer retry;
    public static bool Export(string md) {
        bool ok = true;
        lock (Pending) {
            Pending.Add(md);
            foreach (var m in Pending.ToList()) {
                try { if (File.Exists(m)) WriteDocx(File.ReadAllText(m, Encoding.UTF8), Docx(m)); Pending.Remove(m); }
                catch (IOException) { if (m == md) ok = false; }                 // ouvert dans Word : on réessaie plus tard
                catch (UnauthorizedAccessException) { if (m == md) ok = false; }
            }
            if (Pending.Count > 0 && retry == null) retry = new Timer(_ => { lock (Pending) if (Pending.Count == 0) return; try { Export(Pending.First()); } catch { } }, null, 60000, 60000);
        }
        return ok;
    }
    static void Write(string path, string text) { File.WriteAllText(path, text.TrimEnd('\n') + "\n", new UTF8Encoding(false)); }

    static string X(string s) { s = Regex.Replace(s, @"[\x00-\x08\x0B\x0C\x0E-\x1F]", ""); return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;"); }
    static string Runs(string s) {                                    // **gras**, *italique*
        var sb = new StringBuilder();
        foreach (Match m in Regex.Matches(s, @"\*\*(.+?)\*\*|\*(.+?)\*|[^*]+|\*")) {
            string t = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Value;
            string pr = m.Groups[1].Success ? "<w:rPr><w:b/></w:rPr>" : m.Groups[2].Success ? "<w:rPr><w:i/><w:color w:val=\"6B6B6B\"/></w:rPr>" : "";
            sb.Append("<w:r>").Append(pr).Append("<w:t xml:space=\"preserve\">").Append(X(t)).Append("</w:t></w:r>");
        }
        return sb.ToString();
    }
    static string P(string style, string text) { return "<w:p>" + (style == null ? "" : "<w:pPr><w:pStyle w:val=\"" + style + "\"/></w:pPr>") + Runs(text) + "</w:p>"; }
    public static void WriteDocx(string md, string path) {
        var body = new StringBuilder();
        foreach (var raw in md.Replace("\r\n", "\n").Split('\n')) {
            string l = raw.TrimEnd();
            if (l.Length == 0) continue;
            if (l.StartsWith("#### ")) body.Append(P("Heading3", l.Substring(5)));
            else if (l.StartsWith("### ")) body.Append(P("Heading2", l.Substring(4)));
            else if (l.StartsWith("## ")) body.Append(P("Heading1", l.Substring(3)));
            else if (l.StartsWith("# ")) body.Append(P("Title", l.Substring(2)));
            else if (l.StartsWith("  - ")) body.Append(P("Puce2", "◦ " + l.Substring(4)));
            else if (l.StartsWith("- ")) body.Append(P("Puce", "• " + l.Substring(2)));
            else body.Append(P(null, l));
        }
        string doc = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>"
            + body + "<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:pgMar w:top=\"1134\" w:right=\"1134\" w:bottom=\"1134\" w:left=\"1134\" w:header=\"567\" w:footer=\"567\" w:gutter=\"0\"/></w:sectPr></w:body></w:document>";
        Func<string, string, string, string> st = (id, name, x) => "<w:style w:type=\"paragraph\" w:styleId=\"" + id + "\"><w:name w:val=\"" + name + "\"/><w:basedOn w:val=\"Normal\"/><w:next w:val=\"Normal\"/>" + x + "</w:style>";
        string styles = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:styles xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">"
            + "<w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii=\"Calibri\" w:hAnsi=\"Calibri\" w:cs=\"Calibri\"/><w:sz w:val=\"22\"/><w:lang w:val=\"fr-CH\"/></w:rPr></w:rPrDefault>"
            + "<w:pPrDefault><w:pPr><w:spacing w:after=\"100\" w:line=\"264\" w:lineRule=\"auto\"/></w:pPr></w:pPrDefault></w:docDefaults>"
            + "<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/></w:style>"
            + st("Title", "Title", "<w:pPr><w:spacing w:after=\"200\"/></w:pPr><w:rPr><w:b/><w:color w:val=\"1F3864\"/><w:sz w:val=\"40\"/></w:rPr>")
            + st("Heading1", "heading 1", "<w:pPr><w:keepNext/><w:spacing w:before=\"360\" w:after=\"120\"/><w:pBdr><w:bottom w:val=\"single\" w:sz=\"6\" w:space=\"2\" w:color=\"8EAADB\"/></w:pBdr><w:outlineLvl w:val=\"0\"/></w:pPr><w:rPr><w:b/><w:color w:val=\"1F3864\"/><w:sz w:val=\"30\"/></w:rPr>")
            + st("Heading2", "heading 2", "<w:pPr><w:keepNext/><w:spacing w:before=\"240\" w:after=\"80\"/><w:outlineLvl w:val=\"1\"/></w:pPr><w:rPr><w:b/><w:color w:val=\"2F5496\"/><w:sz w:val=\"25\"/></w:rPr>")
            + st("Heading3", "heading 3", "<w:pPr><w:keepNext/><w:spacing w:before=\"180\" w:after=\"40\"/><w:outlineLvl w:val=\"2\"/></w:pPr><w:rPr><w:b/><w:sz w:val=\"22\"/></w:rPr>")
            + st("Puce", "Puce", "<w:pPr><w:spacing w:after=\"60\"/><w:ind w:left=\"357\" w:hanging=\"227\"/></w:pPr>")
            + st("Puce2", "Puce 2", "<w:pPr><w:spacing w:after=\"40\"/><w:ind w:left=\"714\" w:hanging=\"227\"/></w:pPr><w:rPr><w:sz w:val=\"20\"/></w:rPr>")
            + "</w:styles>";
        string types = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
            + "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>"
            + "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>"
            + "<Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/></Types>";
        string rels = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
            + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>";
        string drels = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
            + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>";
        string tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create))
        using (var z = new ZipArchive(fs, ZipArchiveMode.Create)) {
            foreach (var e in new[] { new[] { "[Content_Types].xml", types }, new[] { "_rels/.rels", rels }, new[] { "word/document.xml", doc }, new[] { "word/_rels/document.xml.rels", drels }, new[] { "word/styles.xml", styles } })
                using (var w = new StreamWriter(z.CreateEntry(e[0]).Open(), new UTF8Encoding(false))) w.Write(e[1]);
        }
        try { if (File.Exists(path)) File.Delete(path); File.Move(tmp, path); }   // Word ouvert dessus : Delete lève IOException → en attente
        catch { try { File.Delete(tmp); } catch { } throw; }
    }

    public static string PersonaLine(string project) {
        if (!Exists(project)) return "";
        return "CARNET DE BORD : ce projet a un carnet (" + Md(project, "") + ", études dans le dossier carnet\\). Bébène le tient TOUT SEUL après chaque échange : "
            + "ne le crée, ne l'écris et ne le modifie JAMAIS toi-même (ni le .md ni le .docx). Lis-le si tu as besoin de l'historique du projet (sources, points critiques, avancement). ";
    }
}
