using System.Numerics;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace HelpNestApp;

/// <summary>
/// Algısal fotoğraf özetleri (eklenti seti Prompt 04). Python karşılığı: ml/fraud/hashes.py (aynı tanım; eşitlik testi var).
/// Gri ton: L = (299R + 587G + 114B) / 1000. Küçültme: kutu ortalaması (her çıktı pikseli, kapsadığı giriş piksellerinin
/// ortalaması) — kütüphane yeniden boyutlandırma farklarından bağımsız olsun diye elle yapılır.
/// dHash: 9×8 küçültme, yatay komşu karşılaştırması (64 bit). pHash: 32×32 küçültme, 2B DCT-II, sol üst 8×8 katsayı,
/// DC hariç medyandan büyükse 1 (64 bit). Ayna (yatay çevirme) için ayrıca çevrilmiş görüntünün özeti saklanır.
/// </summary>
public static class PhotoHash
{
    public sealed record Hashes(ulong DHash, ulong PHash, ulong DHashMirror, ulong PHashMirror);

    public static double[,] Gray(Image<Rgb24> img)
    {
        var g = new double[img.Height, img.Width];
        img.ProcessPixelRows(acc =>
        {
            for (int y = 0; y < acc.Height; y++)
            {
                var row = acc.GetRowSpan(y);
                for (int x = 0; x < row.Length; x++) g[y, x] = (299 * row[x].R + 587 * row[x].G + 114 * row[x].B) / 1000.0;
            }
        });
        return g;
    }

    public static double[,] BoxResize(double[,] src, int w, int h)
    {
        int H = src.GetLength(0), W = src.GetLength(1);
        var dst = new double[h, w];
        for (int j = 0; j < h; j++)
        {
            int y0 = j * H / h, y1 = Math.Max(y0 + 1, (j + 1) * H / h);
            for (int i = 0; i < w; i++)
            {
                int x0 = i * W / w, x1 = Math.Max(x0 + 1, (i + 1) * W / w);
                double s = 0;
                for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++) s += src[y, x];
                dst[j, i] = s / ((y1 - y0) * (x1 - x0));
            }
        }
        return dst;
    }

    static double[,] Mirror(double[,] a)
    {
        int H = a.GetLength(0), W = a.GetLength(1);
        var m = new double[H, W];
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) m[y, x] = a[y, W - 1 - x];
        return m;
    }

    public static ulong DHash(double[,] gray)
    {
        var s = BoxResize(gray, 9, 8);
        ulong h = 0;
        for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++) h = (h << 1) | (s[y, x + 1] > s[y, x] ? 1UL : 0UL);
        return h;
    }

    public static ulong PHash(double[,] gray)
    {
        const int N = 32;
        var s = BoxResize(gray, N, N);
        var c = new double[8, 8];
        for (int u = 0; u < 8; u++)
            for (int v = 0; v < 8; v++)
            {
                double sum = 0;
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++)
                        sum += s[y, x] * Math.Cos((2 * y + 1) * u * Math.PI / (2 * N)) * Math.Cos((2 * x + 1) * v * Math.PI / (2 * N));
                c[u, v] = sum;
            }
        var vals = new List<double>(63);
        for (int u = 0; u < 8; u++) for (int v = 0; v < 8; v++) if (u + v > 0) vals.Add(c[u, v]);
        vals.Sort();
        double median = vals[31]; // 63 değerin ortancası
        ulong h = 0;
        for (int u = 0; u < 8; u++) for (int v = 0; v < 8; v++) h = (h << 1) | (c[u, v] > median ? 1UL : 0UL);
        return h;
    }

    public static Hashes Compute(byte[] jpeg)
    {
        using var img = Image.Load<Rgb24>(jpeg);
        var g = Gray(img);
        var m = Mirror(g);
        return new(DHash(g), PHash(g), DHash(m), PHash(m));
    }

    public static int Hamming(ulong a, ulong b) => BitOperations.PopCount(a ^ b);

    /// <summary>Yeni fotoğrafla kayıtlı fotoğraf arasındaki en küçük uzaklık (ayna dahil).</summary>
    public static int Distance(Hashes query, ulong storedPHash) =>
        Math.Min(Hamming(query.PHash, storedPHash), Hamming(query.PHashMirror, storedPHash));
}
