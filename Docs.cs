using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

// Recherche et carte d un dossier de documents, 100 % en local (aucun modèle, aucun token) : Claude lance
// cherche.cmd / carte.cmd (BebeneOutils) au lieu d ouvrir tous les PDF, puis ne lit que les pages indiquées.
// Texte extrait une fois (pdftotext, docx/pptx lus comme des zip, txt/md/tex) et gardé en cache par fichier
// (%LOCALAPPDATA%\ClaudeCompanion\index\<dossier>\<fichier>.txt), réextrait seulement si le fichier change.
static class Docs {
    class Unit { public string Loc, Title, Text; public bool Ocr; }   // Ocr : page scannée déjà passée à l OCR (texte reconnu, peut-être vide)
    class Doc { public string Path, Rel, Kind; public List<Unit> Units = new List<Unit>(); }
    class Hit { public Doc D; public Unit U; public string F; public List<string> W, T; public double S; public int Found; public List<string> Also = new List<string>(); }
    static readonly string[] Exts = { ".pdf", ".docx", ".pptx", ".txt", ".md", ".tex" };
    static readonly HashSet<string> SkipDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "node_modules", "$RECYCLE.BIN", "bin", "obj", "__pycache__", "conversations" };
    const int MaxFiles = 3000; const long MaxSize = 80L << 20;
    const char RS = '\u001E', US = '\u001F';

    static string Md5(string s) { using (var m = MD5.Create()) return BitConverter.ToString(m.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-", "").Substring(0, 16); }
    static string CacheDir(string folder) {
        var d = Environment.GetEnvironmentVariable("BEBENE_INDEX");
        if (string.IsNullOrEmpty(d)) d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeCompanion", "index");
        return Path.Combine(d, Md5(Path.GetFullPath(folder).TrimEnd('\\').ToLowerInvariant()));
    }

    // ---- texte normalisé (minuscules, sans accents) de MÊME longueur que l original : les positions servent aux extraits ----
    static char[] fold;                                               // table caractère → minuscule sans accent (demi-paires Unicode gardées telles quelles)
    static string Fold(string s) {
        if (fold == null) {
            var t = new char[65536];
            for (int i = 0; i < 65536; i++) {
                char c = (char)i, b = c;
                if (!char.IsSurrogate(c)) try { string d = c.ToString().Normalize(NormalizationForm.FormD); if (d.Length > 0 && CharUnicodeInfo.GetUnicodeCategory(d[0]) != UnicodeCategory.NonSpacingMark) b = d[0]; } catch { }
                t[i] = char.ToLowerInvariant(c == 'œ' || c == 'Œ' ? 'o' : c == 'æ' || c == 'Æ' ? 'a' : b);
            }
            fold = t;
        }
        var r = new char[s.Length];
        for (int i = 0; i < s.Length; i++) r[i] = fold[s[i]];
        return new string(r);
    }
    static readonly HashSet<string> Stop = new HashSet<string>("le la les un une des du de d l et ou en au aux a ce ces cet cette pour par sur dans avec sans est sont que qui quoi dont il elle ils elles on se sa son ses leur leurs plus moins ne pas tres peut fait etre avoir comme entre tout tous toute aussi alors donc ainsi mais si non oui nous vous je tu y the of and or to in on for with is are be by an as at it this that from".Split(' '));
    static string Stem(string w) { if (w.Length > 4 && (w.EndsWith("s") || w.EndsWith("x"))) w = w.Substring(0, w.Length - 1); return w; }
    static IEnumerable<string> Words(string folded) {
        foreach (Match m in Regex.Matches(folded, @"[\p{L}\p{N}]+")) { var w = m.Value; if (w.Length >= 2 && !Stop.Contains(w)) yield return Stem(w); }
    }

    // ---- extraction ----
    static string pdftotext;
    static string FindPdfToText() {
        if (pdftotext != null) return pdftotext;
        var c = new List<string>();
        foreach (var p in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')) if (p.Length > 0) c.Add(Path.Combine(p.Trim('"'), "pdftotext.exe"));
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        c.Add(Path.Combine(pf, @"Git\ucrt64\bin\pdftotext.exe")); c.Add(Path.Combine(pf, @"Git\mingw64\bin\pdftotext.exe"));
        c.Add(Path.Combine(pf, @"MiKTeX\miktex\bin\x64\pdftotext.exe"));
        try { foreach (var t in Directory.GetDirectories(@"C:\texlive")) c.Add(Path.Combine(t, @"bin\windows\pdftotext.exe")); } catch { }
        foreach (var x in c) try { if (File.Exists(x)) return pdftotext = x; } catch { }
        return pdftotext = "";
    }
    static List<Unit> Extract(string f) {
        string ext = Path.GetExtension(f).ToLowerInvariant();
        if (ext == ".pdf") return Pdf(f);
        if (ext == ".docx") return Docx(f);
        if (ext == ".pptx") return Pptx(f);
        return Plain(f);
    }
    static List<Unit> Pdf(string f) {
        var r = new List<Unit>(); string exe = FindPdfToText();
        if (exe.Length == 0) {                                          // sans pdftotext : pages vides, toutes lues ensuite par l OCR de Windows
            if (Ocr.Available) { int np = Ocr.PageCount(f); for (int i = 0; i < np; i++) r.Add(new Unit { Loc = "p. " + (i + 1), Title = "", Text = "" }); }
            return r;
        }
        var psi = new ProcessStartInfo(exe, "-enc UTF-8 -q " + Util.Quote(f) + " -") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
        string txt;
        using (var p = Process.Start(psi)) {
            p.ErrorDataReceived += (s, e) => { }; p.BeginErrorReadLine();
            var t = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(60000)) { try { p.Kill(); } catch { } return r; }
            txt = t.Result;
        }
        var pages = txt.Split('\f');
        int n = pages.Length > 1 && pages[pages.Length - 1].Trim().Length == 0 ? pages.Length - 1 : pages.Length;   // un \f par page : le dernier morceau est vide
        for (int i = 0; i < n; i++) r.Add(new Unit { Loc = "p. " + (i + 1), Title = PdfTitle(pages[i]), Text = Squeeze(pages[i]) });   // page sans texte gardée vide (scannée)
        DropRepeated(r);
        return r;
    }
    // page à passer à l OCR : pas encore faite et sans aucun mot (rien, ou seulement un numéro de page)
    static bool Scanned(Unit u) { return !u.Ocr && !Regex.IsMatch(u.Text, @"\p{L}{3}"); }
    // en-têtes et pieds de page répétés : pas des titres
    static void DropRepeated(List<Unit> r) {
        var rep = r.Where(u => u.Title.Length > 0).GroupBy(u => Regex.Replace(u.Title, @"\d+", "")).Where(g => g.Count() > 2).Select(g => g.Key).ToList();
        foreach (var u in r) if (rep.Contains(Regex.Replace(u.Title, @"\d+", ""))) u.Title = "";
    }
    // titre de page : « 2.3 Matrices de rotation », « Chapitre 4 … », « III. … » ou une ligne en MAJUSCULES ; numéro ≤ 40 (sinon c est un n° de page)
    static readonly Regex Heading = new Regex(@"^[ \t]*((?<n>\d{1,2}(\.\d{1,2}){0,3})\.?|[IVX]{1,4}\.|Chapitre \d+|Chapter \d+)[ \t]+(?<t>\p{Lu}[\p{L}'’ ,()-]{3,70})[ \t]*$|^[ \t]*(?<c>\p{Lu}[\p{Lu} '’-]{5,60})[ \t]*$", RegexOptions.Multiline);
    static string PdfTitle(string page, bool ocr = false) {
        foreach (Match m in Heading.Matches(page)) {
            string v = Regex.Replace(m.Value.Trim(), @"\s+", " ");
            if (m.Groups["n"].Success && m.Groups["n"].Value.IndexOf('.') < 0 && int.Parse(m.Groups["n"].Value) > 40) continue;
            if (!Regex.IsMatch(v, @"\p{L}{4,}") || v.Contains("www") || v.Contains("http")) continue;
            if (ocr && m.Groups["c"].Success && !Regex.IsMatch(v, @"^\p{L}{3,}( \p{L}{2,})*( \p{L}{3,})$")) continue;   // OCR : formule lue en majuscules (« AP BORG ») : au moins 2 vrais mots
            return v;
        }
        return "";
    }
    static string Squeeze(string s) { return Regex.Replace(Regex.Replace(s, @"[ \t]+", " "), @"\n\s*\n+", "\n").Trim(); }
    static string Entry(ZipArchive z, string name) { var e = z.GetEntry(name); if (e == null) return null; using (var r = new StreamReader(e.Open(), Encoding.UTF8)) return r.ReadToEnd(); }
    static string XText(string x, string tag) {
        var sb = new StringBuilder();
        foreach (Match m in Regex.Matches(x, "<" + tag + @"(?: [^>]*)?>([^<]*)</" + tag + ">")) sb.Append(System.Net.WebUtility.HtmlDecode(m.Groups[1].Value));
        return sb.ToString();
    }
    static List<Unit> Docx(string f) {
        var r = new List<Unit>(); string xml;
        using (var z = ZipFile.OpenRead(f)) xml = Entry(z, "word/document.xml");
        if (xml == null) return r;
        var cur = new Unit { Loc = "début", Title = "", Text = "" }; var sb = new StringBuilder(); int n = 0;
        foreach (Match p in Regex.Matches(xml, @"<w:p[ >].*?</w:p>", RegexOptions.Singleline)) {
            string t = XText(p.Value, "w:t").Trim(); if (t.Length == 0) continue;
            var st = Regex.Match(p.Value, @"<w:pStyle w:val=""([^""]+)""");
            bool head = st.Success && Regex.IsMatch(st.Groups[1].Value, @"^(Heading|Titre|Title|berschrift)\d*$", RegexOptions.IgnoreCase);
            if (head) { if (sb.Length > 0) { cur.Text = sb.ToString(); r.Add(cur); } sb.Clear(); n++; cur = new Unit { Loc = "§ " + t, Title = t, Text = "" }; }
            sb.Append(t).Append('\n');
        }
        if (sb.Length > 0) { cur.Text = sb.ToString(); r.Add(cur); }
        return r;
    }
    static List<Unit> Pptx(string f) {
        var r = new List<Unit>();
        using (var z = ZipFile.OpenRead(f)) {
            var slides = z.Entries.Select(e => Regex.Match(e.FullName, @"^ppt/slides/slide(\d+)\.xml$")).Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value)).OrderBy(i => i);
            foreach (int i in slides) {
                string x = Entry(z, "ppt/slides/slide" + i + ".xml");
                var parts = Regex.Matches(x, @"<a:p>.*?</a:p>", RegexOptions.Singleline).Cast<Match>().Select(m => XText(m.Value, "a:t").Trim()).Where(s => s.Length > 0).ToList();
                if (parts.Count > 0) r.Add(new Unit { Loc = "diapo " + i, Title = parts[0], Text = string.Join("\n", parts) });
            }
        }
        return r;
    }
    static List<Unit> Plain(string f) {
        var r = new List<Unit>(); var L = File.ReadAllText(f, Encoding.UTF8).Replace("\r\n", "\n").Split('\n');
        var head = new Regex(@"^(#{1,4} .+|\\(chapter|section|subsection)\*?\{.+\})");
        int start = 0; string title = "";
        Action<int> flush = end => {
            var t = string.Join("\n", L, start, end - start).Trim();
            if (t.Length > 0) r.Add(new Unit { Loc = "l. " + (start + 1), Title = title, Text = t });
        };
        for (int i = 0; i < L.Length; i++) {
            bool h = head.IsMatch(L[i]);
            if ((h || i - start >= 80) && i > start) { flush(i); start = i; title = h ? "" : title; }
            if (h) title = Regex.Replace(L[i], @"^#+ |\\\w+\*?\{|\}$", "").Trim();
        }
        flush(L.Length);
        return r;
    }

    // ---- cache ----
    static Doc Load(string cache, string file, string rel) {
        try {
            if (!File.Exists(cache)) return null;
            var fi = new FileInfo(file); string all = File.ReadAllText(cache, Encoding.UTF8);
            int nl = all.IndexOf('\n'); if (nl < 0) return null;
            string head = all.Substring(0, nl), sig = "|" + fi.LastWriteTimeUtc.Ticks + "|" + fi.Length;
            if (head != "v3" + sig && head != "v4" + sig) return null;   // v3 : toutes les pages gardées (scannées = vides) ; v4 : + marque OCR
            var d = new Doc { Path = file, Rel = rel, Kind = Path.GetExtension(file).TrimStart('.').ToLowerInvariant() };
            foreach (var u in all.Substring(nl + 1).Split(RS)) { var p = u.Split(US); if (p.Length >= 3) d.Units.Add(new Unit { Loc = p[0], Title = p[1], Text = p[2], Ocr = p.Length > 3 && p[3] == "o" }); }
            return d;
        } catch { return null; }
    }
    static void Save(string cache, string file, List<Unit> units) {
        var fi = new FileInfo(file); var sb = new StringBuilder("v4|" + fi.LastWriteTimeUtc.Ticks + "|" + fi.Length + "\n");
        Func<string, string> c = s => (s ?? "").Replace(RS, ' ').Replace(US, ' ');
        sb.Append(string.Join(RS.ToString(), units.Select(u => c(u.Loc) + US + c(u.Title) + US + c(u.Text) + (u.Ocr ? US + "o" : "")).ToArray()));
        File.WriteAllText(cache, sb.ToString(), new UTF8Encoding(false));
    }
    static IEnumerable<string> Files(string folder) {
        var st = new Stack<string>(); st.Push(folder); int n = 0;
        while (st.Count > 0) {
            string d = st.Pop(); string[] fs, ds;
            try { fs = Directory.GetFiles(d); ds = Directory.GetDirectories(d); } catch { continue; }
            foreach (var f in fs.OrderBy(x => x)) {
                string name = Path.GetFileName(f);
                if (name.StartsWith("~$") || name.StartsWith(".") || Array.IndexOf(Exts, Path.GetExtension(f).ToLowerInvariant()) < 0) continue;
                if (++n > MaxFiles) yield break;
                yield return f;
            }
            foreach (var s in ds.OrderByDescending(x => x)) { string nm = Path.GetFileName(s); if (!nm.StartsWith(".") && !SkipDirs.Contains(nm)) st.Push(s); }
        }
    }
    // indexe le dossier (seulement les fichiers nouveaux ou modifiés, au plus ~80 s) ; renvoie les documents + le nombre restant
    // un seul indexeur par dossier à la fois (recherche de Claude et travail de fond de Bébène) : verrou nommé
    static System.Threading.Mutex Lock(string folder) { return new System.Threading.Mutex(false, @"Local\BebeneIndex_" + Md5(Path.GetFullPath(folder).TrimEnd('\\').ToLowerInvariant())); }
    static bool Take(System.Threading.Mutex m, int ms) { try { return m.WaitOne(ms); } catch (System.Threading.AbandonedMutexException) { return true; } }
    static List<Doc> Index(string folder, out int left, out bool noPdf, out int ocrLeft) {
        Remember(folder);
        using (var mx = Lock(folder)) {
            bool got = Take(mx, 40000);                                 // le fond travaille par tranches de 20 s : on l attend au plus 40 s
            try { return Index(folder, out left, out noPdf, out ocrLeft, 80, 4, () => true); }
            finally { if (got) mx.ReleaseMutex(); }
        }
    }
    static List<Doc> Index(string folder, out int left, out bool noPdf, out int ocrLeft, double budget, int ocrThreads, Func<bool> go) {
        string cd = CacheDir(folder); Directory.CreateDirectory(cd);
        var files = Files(folder).ToList(); var docs = new Doc[files.Count]; var todo = new List<int>();
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < files.Count; i++) {
            string rel = files[i].Substring(folder.Length).TrimStart('\\', '/'), cache = Path.Combine(cd, Md5(rel.ToLowerInvariant()) + ".txt");
            keep.Add(Path.GetFileName(cache));
            docs[i] = Load(cache, files[i], rel);
            if (docs[i] == null) todo.Add(i);
        }
        noPdf = FindPdfToText().Length == 0 && !Ocr.Available && files.Any(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase));
        var sw = Stopwatch.StartNew(); int done = 0;
        Parallel.ForEach(todo, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Math.Min(6, Environment.ProcessorCount / 2)) }, (i, state) => {
            if (sw.Elapsed.TotalSeconds > budget || !go()) { state.Stop(); return; }
            string f = files[i], rel = f.Substring(folder.Length).TrimStart('\\', '/');
            try {
                if (new FileInfo(f).Length > MaxSize) return;
                var u = Extract(f);
                if (u.Count == 0 && f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && FindPdfToText().Length == 0 && !Ocr.Available) return;
                Save(Path.Combine(cd, Md5(rel.ToLowerInvariant()) + ".txt"), f, u);
                docs[i] = new Doc { Path = f, Rel = rel, Kind = Path.GetExtension(f).TrimStart('.').ToLowerInvariant(), Units = u };
            } catch { }
            System.Threading.Interlocked.Increment(ref done);
        });
        left = todo.Count(i => docs[i] == null && new FileInfo(files[i]).Length <= MaxSize);
        // pages scannées (PDF sans texte) : OCR de Windows avec le temps qui reste, un document après l autre ; la suite à l appel suivant
        ocrLeft = 0;
        if (Ocr.Available) foreach (var d in docs.Where(x => x != null && x.Kind == "pdf")) {
            var pend = d.Units.Select((u, n) => new { u, n }).Where(x => Scanned(x.u)).ToList();
            if (pend.Count == 0) continue;
            if (sw.Elapsed.TotalSeconds > budget - 5 || !go()) { ocrLeft += pend.Count; continue; }
            Dictionary<int, string> got;
            try { got = Ocr.Pages(d.Path, pend.Select(x => x.n + 1).ToList(), () => sw.Elapsed.TotalSeconds < budget && go(), ocrThreads); }
            catch { got = pend.ToDictionary(x => x.n + 1, x => ""); }   // PDF illisible par Windows : ne pas réessayer à chaque appel
            foreach (var x in pend) {
                string t; if (!got.TryGetValue(x.n + 1, out t)) { ocrLeft++; continue; }
                x.u.Ocr = true; x.u.Text = Squeeze(t); x.u.Title = PdfTitle(t, true);
            }
            DropRepeated(d.Units);
            if (got.Count > 0) try { Save(Path.Combine(cd, Md5(d.Rel.ToLowerInvariant()) + ".txt"), d.Path, d.Units); } catch { }
        }
        if (left == 0) foreach (var c in Directory.GetFiles(cd)) if (!keep.Contains(Path.GetFileName(c))) try { File.Delete(c); } catch { }   // documents supprimés
        return docs.Where(d => d != null).ToList();
    }

    // ---- recherche ----
    public static string Search(string folder, string query) {
        folder = Path.GetFullPath(folder.Trim().Trim('"')).TrimEnd('\\');
        if (!Directory.Exists(folder)) return "Dossier introuvable : " + folder;
        int left, ocrLeft; bool noPdf; var docs = Index(folder, out left, out noPdf, out ocrLeft);
        var terms = Words(Fold(query)).Distinct().ToList();
        var sb = new StringBuilder();
        if (terms.Count == 0) return "Requête vide : donne quelques mots-clés.";
        var units = docs.SelectMany(d => d.Units.Where(u => u.Text.Length > 0).Select(u => { string f = Fold(u.Text); return new Hit { D = d, U = u, F = f, W = Words(f).ToList(), T = Words(Fold(u.Title ?? "")).ToList() }; })).ToList();
        Func<string, string, bool> one = (w, v) => v.Length >= 5 ? w.StartsWith(v) : w == v;
        // mot absent des documents : variantes à une lettre près (deux pour les mots longs) : faute de frappe, OCR, « Denavit » / « Denawit »
        var alt = terms.ToDictionary(t => t, t => new List<string> { t }); var near = new List<string>();
        HashSet<string> vocab = null;
        foreach (var t in terms) {
            if (t.Length < 5 || units.Any(x => x.W.Any(w => one(w, t)))) continue;
            if (vocab == null) vocab = new HashSet<string>(units.SelectMany(x => x.W));
            int max = t.Length >= 9 ? 2 : 1;
            var v = vocab.Where(w => Math.Abs(w.Length - t.Length) <= max && Lev(w, t, max) <= max).Take(5).ToList();
            if (v.Count > 0) { alt[t].AddRange(v); near.Add(t + " → " + string.Join("/", v)); }
        }
        Func<string, string, bool> hit = (w, t) => alt[t].Any(v => one(w, v));
        var df = terms.ToDictionary(t => t, t => units.Count(x => x.W.Any(w => hit(w, t))));
        int N = Math.Max(1, units.Count); string phrase = string.Join(" ", Regex.Matches(Fold(query), @"[\p{L}\p{N}]+").Cast<Match>().Select(m => m.Value));
        foreach (var x in units) {
            double s = 0; int found = 0;
            foreach (var t in terms) {
                int tf = x.W.Count(w => hit(w, t)); if (tf == 0) continue;
                found++; double idf = Math.Log(1 + (double)N / (1 + df[t]));
                s += idf * (tf * 2.2 / (tf + 1.2)) + (x.T.Any(w => hit(w, t)) ? 2 * idf : 0);
            }
            if (found == terms.Count && terms.Count > 1) s *= 1.5;
            if (phrase.Contains(' ') && Regex.Replace(x.F, @"[^\p{L}\p{N}]+", " ").Contains(phrase)) s *= 1.5;
            x.S = s; x.Found = found;
        }
        var scored = units.Where(o => o.S > 0).OrderByDescending(o => o.Found).ThenByDescending(o => o.S).ToList();
        var perFile = new Dictionary<string, int>(); var top = new List<Hit>();
        var seen = new Dictionary<string, Hit>();                      // même passage dans plusieurs fichiers (polycopié + série) : une ligne
        foreach (var o in scored) {
            string key = Regex.Replace(o.F, @"[^\p{L}\p{N}]+", " ").Trim(); key = key.Substring(0, Math.Min(160, key.Length));
            Hit first; if (seen.TryGetValue(key, out first)) { first.Also.Add(o.D.Rel + " " + o.U.Loc); continue; }
            int c; perFile.TryGetValue(o.D.Rel, out c); if (c >= 3) continue;
            perFile[o.D.Rel] = c + 1; seen[key] = o; top.Add(o); if (top.Count >= 8) break;
        }
        sb.Append("Recherche « ").Append(query.Trim()).Append(" » dans ").Append(folder).Append(" (").Append(docs.Count).Append(" documents indexés")
          .Append(left > 0 ? ", " + left + " pas encore indexés : relance la même commande pour compléter" : "")
          .Append(ocrLeft > 0 ? ", " + ocrLeft + " pages scannées pas encore lues par OCR : relance la même commande pour compléter" : "").Append(")\n");
        if (near.Count > 0) sb.Append("Orthographe rapprochée : ").Append(string.Join(", ", near)).Append('\n');
        if (noPdf) sb.Append("Attention : pdftotext introuvable, les PDF ne sont pas indexés.\n");
        if (top.Count == 0) { sb.Append("Aucun passage trouvé. Essaie d autres mots (synonymes, terme anglais, notion plus large).\n"); return sb.ToString(); }
        int k = 0;
        foreach (var o in top) {
            Doc d = o.D; Unit u = o.U; string f = o.F;
            sb.Append(++k).Append(". ").Append(d.Rel).Append(" · ").Append(u.Loc).Append(string.IsNullOrEmpty(u.Title) || u.Loc.StartsWith("§") ? "" : " · « " + u.Title + " »")
              .Append(" · ").Append(o.Found).Append('/').Append(terms.Count).Append(" mots\n");
            int pos = -1; foreach (var t in terms.SelectMany(q => alt[q])) { var m = Regex.Match(f, @"(?<![\p{L}\p{N}])" + Regex.Escape(t)); if (m.Success && (pos < 0 || m.Index < pos)) pos = m.Index; }
            if (pos < 0) pos = 0;
            int a = Math.Max(0, pos - 90), b = Math.Min(u.Text.Length, pos + 210);
            sb.Append("   « ").Append(a > 0 ? "…" : "").Append(Regex.Replace(u.Text.Substring(a, b - a), @"\s+", " ").Trim()).Append(b < u.Text.Length ? "…" : "").Append(" »\n");
            if (o.Also.Count > 0) sb.Append("   aussi dans : ").Append(string.Join(" ; ", o.Also.Take(4))).Append('\n');
            if (d.Kind == "pdf") sb.Append("   lire : \"").Append(Tool("lire")).Append("\" \"").Append(d.Path).Append("\" ").Append(u.Loc.Substring(3))
                .Append(u.Ocr ? "   (page scannée : texte OCR, erreurs possibles ; formules et figures : regarder la page en image)" : "").Append('\n');
        }
        return sb.ToString();
    }

    static int Lev(string a, string b, int max) {                   // distance d édition, arrêtée au-delà de max
        var p = new int[b.Length + 1]; var c = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) p[j] = j;
        for (int i = 1; i <= a.Length; i++) {
            c[0] = i; int best = c[0];
            for (int j = 1; j <= b.Length; j++) { c[j] = Math.Min(Math.Min(c[j - 1] + 1, p[j] + 1), p[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1)); best = Math.Min(best, c[j]); }
            if (best > max) return max + 1;
            var tmp = p; p = c; c = tmp;
        }
        return p[b.Length];
    }

    // ---- carte : chaque document, ses titres et ses mots-clés propres (fréquents chez lui, rares ailleurs) ----
    public static string Map(string folder) {
        folder = Path.GetFullPath(folder.Trim().Trim('"')).TrimEnd('\\');
        if (!Directory.Exists(folder)) return "Dossier introuvable : " + folder;
        int left, ocrLeft; bool noPdf; var docs = Index(folder, out left, out noPdf, out ocrLeft);
        var bags = docs.Select(d => Words(Fold(string.Join("\n", d.Units.Select(u => u.Text)))).Where(w => w.Length >= 4 && !Regex.IsMatch(w, @"^\d+$"))
            .GroupBy(w => w).ToDictionary(g => g.Key, g => g.Count())).ToList();
        var dfs = new Dictionary<string, int>();
        foreach (var b in bags) foreach (var w in b.Keys) { int c; dfs.TryGetValue(w, out c); dfs[w] = c + 1; }
        var sb = new StringBuilder("# Carte de " + folder + "\n" + docs.Count + " documents" + (left > 0 ? " (" + left + " pas encore indexés : relance pour compléter)" : "") + (ocrLeft > 0 ? " (" + ocrLeft + " pages scannées pas encore lues par OCR : relance pour compléter)" : "") + (noPdf ? " · pdftotext introuvable : PDF non indexés" : "") + "\n");
        string lastDir = null;
        for (int i = 0; i < docs.Count; i++) {
            var d = docs[i]; string dir = Path.GetDirectoryName(d.Rel);
            if (dir != lastDir) { sb.Append("\n## ").Append(dir.Length == 0 ? "(racine)" : dir).Append('\n'); lastDir = dir; }
            string unit = d.Kind == "pdf" ? " p." : d.Kind == "pptx" ? " diapos" : d.Kind == "docx" ? " sections" : " parties";
            var kw = bags[i].OrderByDescending(p => p.Value * Math.Log(1 + (double)docs.Count / dfs[p.Key])).Take(10).Select(p => p.Key);
            var titles = d.Units.Where(u => !string.IsNullOrEmpty(u.Title)).Select(u => u.Title + (d.Kind == "pdf" ? " (" + u.Loc + ")" : "")).Distinct().Take(8);
            int vide = d.Kind == "pdf" ? d.Units.Count(Scanned) : d.Units.Count(u => u.Text.Trim().Length == 0), ocr = d.Units.Count(u => u.Ocr);
            sb.Append("- **").Append(Path.GetFileName(d.Rel)).Append("** · ").Append(d.Units.Count).Append(unit)
              .Append(vide == 0 ? "" : Ocr.Available && d.Kind == "pdf" ? " · " + vide + " scannées en attente d OCR"
                    : vide == d.Units.Count ? " · AUCUN TEXTE (scanné : à lire en image)" : " · " + vide + " sans texte (scannées)")
              .Append(ocr > 0 ? " · " + ocr + " scannées lues par OCR" : "").Append('\n');
            if (titles.Any()) sb.Append("  titres : ").Append(string.Join(" ; ", titles)).Append('\n');
            if (kw.Any()) sb.Append("  mots-clés : ").Append(string.Join(", ", kw)).Append('\n');
        }
        return sb.ToString();
    }

    // ---- lire des pages d un PDF : texte OCR gardé pour les pages scannées (gratuit, sans image), sinon pdftotext -layout ----
    public static string Read(string file, string pages) {
        file = Path.GetFullPath(file.Trim().Trim('"'));
        if (!File.Exists(file)) return "Fichier introuvable : " + file;
        if (!file.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) return "lire.cmd ne lit que les PDF : ouvre ce fichier avec Read.";
        var m = Regex.Match(pages ?? "", @"^\s*(\d+)\s*(?:-\s*(\d+))?\s*$");
        if (!m.Success) return "Pages : un numéro (81) ou un intervalle (80-82), après le fichier.";
        int p0 = int.Parse(m.Groups[1].Value), p1 = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : p0;
        if (p1 < p0) { int t = p0; p0 = p1; p1 = t; }
        bool cut = p1 - p0 >= 20; if (cut) p1 = p0 + 19;
        // pages en cache : remonter les dossiers parents jusqu à l index qui contient ce fichier
        List<Unit> units = null;
        for (string dir = Path.GetDirectoryName(file); dir != null && units == null; dir = Path.GetDirectoryName(dir)) {
            string cd = CacheDir(dir); if (!Directory.Exists(cd)) continue;
            string rel = file.Substring(dir.TrimEnd('\\').Length).TrimStart('\\');
            var d = Load(Path.Combine(cd, Md5(rel.ToLowerInvariant()) + ".txt"), file, rel);
            if (d != null) units = d.Units;
        }
        string exe = FindPdfToText(); var sb = new StringBuilder();
        for (int p = p0; p <= p1; p++) {
            if (units != null && p > units.Count) { sb.Append("(le document n a que ").Append(units.Count).Append(" pages)\n"); break; }
            string txt = null; bool ocr = false;
            if (units != null && units[p - 1].Ocr) { txt = units[p - 1].Text; ocr = true; }
            else {
                if (exe.Length > 0) txt = Run(exe, "-layout -enc UTF-8 -q -f " + p + " -l " + p + " " + Util.Quote(file) + " -");
                if ((txt == null || !Regex.IsMatch(txt, @"\p{L}{3}")) && Ocr.Available) {   // page scannée pas encore passée : OCR tout de suite
                    try { string t; if (Ocr.Pages(file, new[] { p }, () => true, 1).TryGetValue(p, out t)) { txt = t; ocr = true; } } catch { }
                }
            }
            sb.Append("=== p. ").Append(p).Append(ocr ? " · page scannée, texte reconnu par OCR (erreurs possibles ; formules et figures : regarder la page en image)" : "").Append('\n')
              .Append(txt == null ? "(illisible : ni pdftotext ni OCR disponibles)" : txt.Trim().Length == 0 ? "(page vide)" : txt.TrimEnd()).Append("\n\n");
        }
        if (cut) sb.Append("(au plus 20 pages par appel)\n");
        return sb.ToString();
    }
    static string Run(string exe, string args) {
        var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
        using (var p = Process.Start(psi)) {
            p.ErrorDataReceived += (s, e) => { }; p.BeginErrorReadLine();
            var t = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(30000)) { try { p.Kill(); } catch { } return null; }
            return t.Result;
        }
    }

    // ---- travail de fond : Bébène finit l indexation et l OCR des dossiers consultés quand le PC est inactif ----
    static string Root() { return Path.GetDirectoryName(CacheDir("C:\\x")); }
    static string RecentFile() { return Path.Combine(Root(), "dossiers.txt"); }   // une ligne par dossier : date d utilisation (ticks) TAB dossier
    static Dictionary<string, long> Recent() {
        var r = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        try { foreach (var l in File.ReadAllLines(RecentFile(), Encoding.UTF8)) { var p = l.Split('\t'); long t; if (p.Length == 2 && long.TryParse(p[0], out t)) r[p[1]] = t; } } catch { }
        return r;
    }
    static void Remember(string folder) {
        try {
            using (var mx = new System.Threading.Mutex(false, @"Local\BebeneIndexRecent")) {
                bool got = Take(mx, 3000);
                try {
                    var r = Recent(); r[folder] = DateTime.UtcNow.Ticks; Directory.CreateDirectory(Root());
                    File.WriteAllLines(RecentFile(), r.OrderByDescending(x => x.Value).Take(30).Select(x => x.Value + "\t" + x.Key).ToArray(), new UTF8Encoding(false));
                } finally { if (got) mx.ReleaseMutex(); }
            }
        } catch { }
    }
    static readonly Dictionary<string, DateTime> doneAt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
    // une tranche de travail (≤ 20 s) sur un dossier consulté depuis moins de 30 jours ; renvoie false s il n y a plus rien à faire
    // un dossier fini n est revérifié (fichiers ajoutés ou modifiés) qu au bout d une heure
    public static bool Background(Func<bool> keep) {
        long since = DateTime.UtcNow.AddDays(-30).Ticks;
        foreach (var kv in Recent().Where(x => x.Value > since).OrderByDescending(x => x.Value)) {
            if (!keep()) return true;
            string folder = kv.Key; DateTime t;
            if (doneAt.TryGetValue(folder, out t) && DateTime.UtcNow - t < TimeSpan.FromHours(1)) continue;
            if (!Directory.Exists(folder)) { doneAt[folder] = DateTime.UtcNow; continue; }
            using (var mx = Lock(folder)) {
                if (!Take(mx, 0)) return true;                          // Claude cherche dans ce dossier en ce moment : plus tard
                int left, ocrLeft; bool noPdf;
                try { Index(folder, out left, out noPdf, out ocrLeft, 20, 2, keep); }
                catch { left = ocrLeft = 0; }
                finally { mx.ReleaseMutex(); }
                if (left == 0 && ocrLeft == 0) doneAt[folder] = DateTime.UtcNow; else return true;
            }
        }
        return false;
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize, dwTime; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO li);
    public static double IdleSeconds() {
        var li = new LASTINPUTINFO { cbSize = 8 };
        return GetLastInputInfo(ref li) ? unchecked((uint)Environment.TickCount - li.dwTime) / 1000.0 : 0;
    }

    // ---- lanceurs pour Claude, hors des dossiers de Bébène (le gardien bloque toute commande qui les mentionne) ----
    public static string Tool(string name) {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BebeneOutils");
        Directory.CreateDirectory(dir);
        string f = Path.Combine(dir, name + ".cmd");
        string body = "@echo off\r\nchcp 65001 >nul\r\nset \"o=%TEMP%\\BebeneDocs-%RANDOM%%RANDOM%.txt\"\r\n\"" + System.Windows.Forms.Application.ExecutablePath + "\" --" + name + " \"%o%\" %*\r\n"
            + "if exist \"%o%\" (type \"%o%\" & del \"%o%\") else echo Bebene ne repond pas.\r\n";
        try { if (!File.Exists(f) || File.ReadAllText(f) != body) File.WriteAllText(f, body, new UTF8Encoding(false)); } catch { }
        return f.Replace('\\', '/');
    }
    public static string PersonaLine() {
        return "CHERCHER DANS DES DOCUMENTS (index local, gratuit, aucun token) : pour savoir OÙ un sujet est traité dans un dossier de documents (cours, PDF, Word, PowerPoint, rapports), "
            + "lance D'ABORD \"" + Tool("cherche") + "\" \"<dossier>\" mots clés (pages et extraits les plus pertinents), puis lis SEULEMENT les pages indiquées (commande « lire » donnée). "
            + "Pour voir ce que contient un dossier : \"" + Tool("carte") + "\" \"<dossier>\" (chaque document, ses titres, ses mots-clés). N'ouvre pas tous les fichiers un par un. "
            + "La première fois, l'indexation d'un gros dossier peut prendre une minute (les pages scannées sont lues par OCR) ; ensuite c'est instantané. "
            + "Si la réponse dit « relance la même commande pour compléter », relance-la. "
            + "Pour lire des pages d'un PDF : \"" + Tool("lire") + "\" \"<fichier.pdf>\" 81 (ou 80-82) : texte de la page, y compris d'une page scannée (OCR, gratuit) ; "
            + "regarde la page en image seulement pour une formule ou une figure. ";
    }
}
