using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using System.Text.Json;

namespace HelpNestApp;

public interface IProductAnalyzer { (string Label,double Confidence) Classify(byte[] bytes); }
public sealed class VisionService(string root) : IDisposable, IProductAnalyzer
{
    readonly Dictionary<string,InferenceSession> sessions = new();
    readonly object gate = new();
    // Kayıt defteri adları; dosya → ad eşlemesi. Kayıt varsa SHA-256 doğrulanmadan model yüklenmez.
    static readonly Dictionary<string,string> RegistryNames = new()
    {
        ["best.onnx"]="vision-produce",
    };
    InferenceSession Session(string name)
    {
        var entry = RegistryNames.TryGetValue(name, out var regName) ? ModelRegistry.Load(root).Active(regName) : null;
        string path = entry != null ? Path.Combine(root, entry.File) : Path.Combine(root, "model", name);
        return SessionAt(path, entry);
    }
    InferenceSession SessionAt(string path, RegistryEntry? entry)
    {
        if (entry != null && !ModelRegistry.Verify(root, entry, out var status)) throw new StoreError(503, $"{entry.Name} yüklenmedi: {status}");
        lock(gate) { if(sessions.TryGetValue(path,out var s)) return s; if(!File.Exists(path)) throw new StoreError(503,$"{Path.GetFileName(path)} modeli yüklü değil."); return sessions[path]=new InferenceSession(path,new Microsoft.ML.OnnxRuntime.SessionOptions {LogSeverityLevel=OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR}); }
    }
    static double Temperature(RegistryEntry? e) =>
        e?.Calibration is { ValueKind: JsonValueKind.Object } cal && cal.TryGetProperty("temperature", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetDouble() : 1.0;
    float[] InferAt(string path, RegistryEntry? entry, Image<Rgb24> source, int size)
    {
        var session = SessionAt(path, entry);
        using var image=source.Clone(c=>c.Resize(new ResizeOptions { Size=new Size(size,size),Mode=ResizeMode.Crop }));
        var input=new DenseTensor<float>(new[]{1,3,size,size});
        for(int y=0;y<size;y++) for(int x=0;x<size;x++) { var p=image[x,y]; input[0,0,y,x]=p.R/255f; input[0,1,y,x]=p.G/255f; input[0,2,y,x]=p.B/255f; }
        using var output=session.Run(new[]{NamedOnnxValue.CreateFromTensor(session.InputMetadata.Keys.First(),input)});
        return output.First().AsEnumerable<float>().ToArray();
    }
    /// <summary>Gölge (aday) model: kararı etkilemez, yalnızca kaydedilir. Hata olursa sessizce atlanır.</summary>
    VisionShadowPrediction? ShadowPredict(Image<Rgb24> image, Dictionary<string,string> labels)
    {
        var shadow = ModelRegistry.Load(root).Shadow("vision-produce");
        if (shadow == null) return null;
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var raw = InferAt(Path.Combine(root, shadow.File), shadow, image, 224);
            if (raw.Length != labels.Count) return null;
            var p = VisionMlOps.ApplyTemperature(raw, Temperature(shadow));
            int i = Array.IndexOf(p, p.Max());
            return new(shadow.Version, labels[i.ToString()], Math.Round(p[i], 4), sw.ElapsedMilliseconds);
        }
        catch (Exception e) when (e is StoreError or OnnxRuntimeException or IOException) { return null; }
    }
    public static Image<Rgb24> Decode(byte[] bytes)
    {
        if(bytes.Length==0||bytes.Length>8*1024*1024) throw new StoreError(400,"Görsel en fazla 8 MB olmalıdır.");
        try { var info=Image.Identify(bytes); if(info.Width>6000||info.Height>6000||((long)info.Width*info.Height)>20000000) throw new StoreError(400,"Görsel boyutları çok büyük."); return Image.Load<Rgb24>(bytes); }
        catch(UnknownImageFormatException) { throw new StoreError(400,"Geçerli JPEG veya PNG görseli yükleyin."); }
        catch(InvalidImageContentException) { throw new StoreError(400,"Görsel bozuk veya okunamıyor."); }
    }
    // Ürün görselini 224x224 RGB tensörüne dönüştürüp ONNX sınıflandırıcıda çalıştırır.
    float[] Infer(string model,Image<Rgb24> source,int size)
    {
        var session=Session(model);
        using var image=source.Clone(c=>c.Resize(new ResizeOptions { Size=new Size(size,size),Mode=ResizeMode.Crop }));
        var input=new DenseTensor<float>(new[]{1,3,size,size});
        for(int y=0;y<size;y++) for(int x=0;x<size;x++) { var p=image[x,y]; input[0,0,y,x]=p.R/255f; input[0,1,y,x]=p.G/255f; input[0,2,y,x]=p.B/255f; }
        using var output=session.Run(new[]{NamedOnnxValue.CreateFromTensor(session.InputMetadata.Keys.First(),input)});
        return output.First().AsEnumerable<float>().ToArray();
    }
    /// <summary>İade kararına giren etiket ve kalibre güven; kapsam dışı fotoğrafta güven 0.</summary>
    public (string Label,double Confidence) Classify(byte[] bytes) => VisionMlOps.DecisionInput(Analyze(bytes));
    /// <summary>Full, explainable analysis: softmax over 24 classes folded into product match and spoilage.</summary>
    public VisionAnalysis Analyze(byte[] bytes)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        using var image = Decode(bytes);
        var quality = Quality(image);
        try
        {
            var entry = ModelRegistry.Load(root).Active("vision-produce");
            var raw = InferAt(entry != null ? Path.Combine(root, entry.File) : Path.Combine(root, "model", "best.onnx"), entry, image, 224);
            var labels = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(root, "model", "best_classes.json")))!;
            if (raw.Length != labels.Count || raw.Any(x => !float.IsFinite(x) || x < 0 || x > 1) || Math.Abs(raw.Sum() - 1) > 0.02)
                return Failed("Model çıktısı doğrulanamadı.", quality, watch.ElapsedMilliseconds);
            double temperature = Temperature(entry);
            var scores = VisionMlOps.ApplyTemperature(raw, temperature);
            var shadow = ShadowPredict(image, labels);
            var classes = scores.Select((p, i) =>
            {
                var label = labels[i.ToString()];
                var (product, rotten) = ProduceNames.Split(label);
                return new VisionClassScore(label, product, ProduceNames.Turkish(product), rotten, Math.Round(p, 4));
            }).OrderByDescending(c => c.P).ToArray();
            var products = classes.GroupBy(c => c.Product)
                .Select(g => new VisionProductScore(g.Key, ProduceNames.Turkish(g.Key), Math.Round(g.Sum(c => c.P), 4),
                    Math.Round(g.Sum(c => c.P) > 0 ? g.Where(c => c.Rotten).Sum(c => c.P) / g.Sum(c => c.P) : 0, 4)))
                .OrderByDescending(p => p.P).ToArray();
            double entropy = -scores.Where(p => p > 0).Sum(p => p * Math.Log(p)) / Math.Log(scores.Length);
            var best = classes[0];
            var ood = VisionMlOps.OutOfScopeReasons(quality, best.P, entropy);
            return new VisionAnalysis(true, "", best.Label, best.P, best.Product, best.ProductTr, best.Rotten,
                Math.Round(classes.Where(c => c.Rotten).Sum(c => c.P), 4), Math.Round(entropy, 4),
                classes.Take(5).ToArray(), products.Take(5).ToArray(), quality, watch.ElapsedMilliseconds)
            {
                OutOfScope = ood.Length > 0, OodReasons = ood, Temperature = temperature, ModelVersion = entry?.Version ?? "kayıtsız", Shadow = shadow,
            };
        }
        catch (StoreError) { return Failed("Görsel modeli yüklü değil.", quality, watch.ElapsedMilliseconds); }
        catch (OnnxRuntimeException) { return Failed("Görsel çıkarımı başarısız.", quality, watch.ElapsedMilliseconds); }
        catch (IOException) { return Failed("Model dosyaları okunamadı.", quality, watch.ElapsedMilliseconds); }
        catch (JsonException) { return Failed("Sınıf bilgileri okunamadı.", quality, watch.ElapsedMilliseconds); }
    }

    static VisionAnalysis Failed(string message, ImageQuality quality, long ms) =>
        new(false, message, "", 0, "", "", false, 0, 1, [], [], quality, ms);

    /// <summary>Cheap photo-quality gate: exposure, contrast and Laplacian-variance sharpness on a 256px grayscale copy.</summary>
    public static ImageQuality Quality(Image<Rgb24> source)
    {
        using var small = source.Clone(c => c.Resize(new ResizeOptions { Size = new Size(256, 256), Mode = ResizeMode.Max }));
        int w = small.Width, h = small.Height;
        var gray = new double[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { var p = small[x, y]; gray[y * w + x] = 0.299 * p.R + 0.587 * p.G + 0.114 * p.B; }
        double mean = gray.Average();
        double contrast = Math.Sqrt(gray.Sum(v => (v - mean) * (v - mean)) / gray.Length);
        double lapSum = 0, lapSq = 0; int n = 0;
        for (int y = 1; y < h - 1; y++) for (int x = 1; x < w - 1; x++)
        {
            double lap = gray[(y - 1) * w + x] + gray[(y + 1) * w + x] + gray[y * w + x - 1] + gray[y * w + x + 1] - 4 * gray[y * w + x];
            lapSum += lap; lapSq += lap * lap; n++;
        }
        double sharpness = n > 0 ? lapSq / n - Math.Pow(lapSum / n, 2) : 0;
        var issues = new List<string>();
        if (mean < 55) issues.Add("Fotoğraf çok karanlık.");
        if (mean > 225) issues.Add("Fotoğraf aşırı parlak.");
        if (contrast < 18) issues.Add("Kontrast çok düşük; ürün arka plandan ayrışmıyor.");
        if (sharpness < 40) issues.Add("Fotoğraf bulanık görünüyor.");
        // Model 224 px'e ölçekler; telefondan kırpılmış küçük fotoğraflar (ör. 247×152) da güvenle sınıflanıyor, sınır 120 px.
        if (Math.Min(source.Width, source.Height) < 120) issues.Add("Çözünürlük çok düşük.");
        return new ImageQuality(Math.Round(mean, 1), Math.Round(contrast, 1), Math.Round(sharpness, 1), issues.ToArray());
    }

    public void Dispose() { foreach(var session in sessions.Values) session.Dispose(); }
}




