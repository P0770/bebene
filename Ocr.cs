using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.Data.Pdf;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;

// OCR des pages scannées avec ce que Windows 10/11 fournit déjà (aucune installation) :
// Windows.Data.Pdf dessine la page, Windows.Media.Ocr lit l image (langue du profil : fr-FR ici).
// Compilé avec csc .NET Framework contre C:\Windows\System32\WinMetadata\*.winmd. Pas de System.Runtime.WindowsRuntime
// (il exige Windows.winmd du SDK) : les opérations WinRT sont attendues avec leur gestionnaire Completed.
static class Ocr {
    static T W<T>(IAsyncOperation<T> op) {
        var tcs = new TaskCompletionSource<T>();
        op.Completed = (o, s) => {
            if (s == AsyncStatus.Completed) tcs.TrySetResult(o.GetResults());
            else tcs.TrySetException(o.ErrorCode ?? new Exception("OCR : " + s));
        };
        if (!tcs.Task.Wait(60000)) { try { op.Cancel(); } catch { } throw new TimeoutException("OCR : délai dépassé"); }
        return tcs.Task.Result;
    }
    static void A(IAsyncAction op) {
        var tcs = new TaskCompletionSource<bool>();
        op.Completed = (o, s) => { if (s == AsyncStatus.Completed) tcs.TrySetResult(true); else tcs.TrySetException(o.ErrorCode ?? new Exception("OCR : " + s)); };
        if (!tcs.Task.Wait(60000)) { try { op.Cancel(); } catch { } throw new TimeoutException("OCR : délai dépassé"); }
    }

    static int avail = -1;
    // OCR utilisable : Windows 10+ avec au moins une langue de reconnaissance ; BEBENE_OCR=0 le coupe
    public static bool Available {
        get {
            if (avail < 0) {
                avail = 0;
                if (Environment.GetEnvironmentVariable("BEBENE_OCR") != "0")
                    try { avail = Task.Run(() => Engine() != null).Result ? 1 : 0; } catch { }
            }
            return avail == 1;
        }
    }
    static OcrEngine Engine() {
        try { var e = OcrEngine.TryCreateFromUserProfileLanguages(); if (e != null) return e; } catch { }
        try { var l = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault(); if (l != null) return OcrEngine.TryCreateFromLanguage(l); } catch { }
        return null;
    }

    public static int PageCount(string pdf) {
        return Task.Run(() => (int)W(PdfDocument.LoadFromFileAsync(W(StorageFile.GetFileFromPathAsync(System.IO.Path.GetFullPath(pdf))))).PageCount).Result;
    }

    // lit les pages demandées (numéros à partir de 1) en parallèle, tant que more() est vrai ; renvoie page → texte (lignes)
    // une page absente du résultat n a pas été lue (temps écoulé) ; une page lue mais vide (vraiment blanche) donne ""
    public static Dictionary<int, string> Pages(string pdf, IList<int> pages, Func<bool> more, int threads = 4) {
        var res = new Dictionary<int, string>();
        if (pages.Count == 0) return res;
        string full = System.IO.Path.GetFullPath(pdf);
        int k = Math.Max(1, Math.Min(Math.Min(threads, Environment.ProcessorCount / 2), pages.Count));
        // chaque fil : son propre document et son moteur ; Task.Run = fils MTA (le fil principal de Bébène est STA)
        var tasks = Enumerable.Range(0, k).Select(w => Task.Run(() => {
            var doc = W(PdfDocument.LoadFromFileAsync(W(StorageFile.GetFileFromPathAsync(full))));
            var eng = Engine(); if (eng == null) return;
            for (int j = w; j < pages.Count; j += k) {
                if (!more()) return;
                int p = pages[j]; if (p < 1 || p > doc.PageCount) continue;
                string t;
                using (var page = doc.GetPage((uint)(p - 1)))
                using (var ms = new InMemoryRandomAccessStream()) {
                    A(page.RenderToStreamAsync(ms, new PdfPageRenderOptions { DestinationWidth = 1800u }));   // ~215 dpi en A4 : bon compromis vitesse / précision
                    var dec = W(BitmapDecoder.CreateAsync(ms));
                    using (var bmp = W(dec.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied))) {
                        if (bmp.PixelWidth > OcrEngine.MaxImageDimension || bmp.PixelHeight > OcrEngine.MaxImageDimension) t = "";
                        else t = string.Join("\n", W(eng.RecognizeAsync(bmp)).Lines.Select(l => l.Text));
                    }
                }
                lock (res) res[p] = t;
            }
        })).ToArray();
        try { Task.WaitAll(tasks); } catch { }   // un fil en échec n empêche pas de garder les pages des autres
        return res;
    }
}
