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
        ["best.onnx"]="vision-produce", ["face_detection_yunet_2023mar.onnx"]="vision-face-detect", ["face_recognition_sface_2021dec.onnx"]="vision-face-embed",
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
    float[] Infer(string model,Image<Rgb24> source,int size,bool face=false)
    {
        var session=Session(model);
        using var image=source.Clone(c=>c.Resize(new ResizeOptions { Size=new Size(size,size),Mode=ResizeMode.Crop }));
        var input=new DenseTensor<float>(new[]{1,3,size,size});
        for(int y=0;y<size;y++) for(int x=0;x<size;x++) { var p=image[x,y]; input[0,0,y,x]=face?(p.R-127.5f)/127.5f:p.R/255f; input[0,1,y,x]=face?(p.G-127.5f)/127.5f:p.G/255f; input[0,2,y,x]=face?(p.B-127.5f)/127.5f:p.B/255f; }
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
        if (Math.Min(source.Width, source.Height) < 160) issues.Add("Çözünürlük çok düşük.");
        return new ImageQuality(Math.Round(mean, 1), Math.Round(contrast, 1), Math.Round(sharpness, 1), issues.ToArray());
    }

    // YuNet detection, five-point similarity alignment and SFace embedding run in ONNX Runtime.
    public float[] Face(string data)
    {
        byte[] bytes;
        try { bytes=Convert.FromBase64String(data.Contains(',')?data[(data.IndexOf(',')+1)..]:data); } catch { throw new StoreError(400,"Geçersiz yüz karesi."); }
        using var image=Decode(bytes);
        if (Math.Min(image.Width,image.Height)<240)
            throw new StoreError(400,"Yüz karesi çok küçük. Kameraya yaklaşın ve yeniden deneyin.");
        var quality=Quality(image);
        if (quality.Brightness<45||quality.Brightness>230)
            throw new StoreError(400,"Yüz karesi çok karanlık veya aşırı parlak. Daha dengeli ışıkta yeniden deneyin.");
        const int size=640;
        using var resized=image.Clone(c=>c.Resize(size,size));
        var tensor=new DenseTensor<float>(new[]{1,3,size,size});
        for(int y=0;y<size;y++) for(int x=0;x<size;x++){var px=resized[x,y];tensor[0,0,y,x]=px.B;tensor[0,1,y,x]=px.G;tensor[0,2,y,x]=px.R;}
        var detector=Session("face_detection_yunet_2023mar.onnx");
        using var outputs=detector.Run(new[]{NamedOnnxValue.CreateFromTensor(detector.InputMetadata.Keys.First(),tensor)});
        var values=outputs.ToDictionary(v=>v.Name,v=>v.AsEnumerable<float>().ToArray());
        var candidates=new List<(RectangleF Box,double Score,PointF[] Points)>();
        foreach(int stride in new[]{8,16,32})
        {
            var classes=values["cls_"+stride];var objects=values["obj_"+stride];var boxes=values["bbox_"+stride];var landmarks=values["kps_"+stride];
            for(int i=0;i<classes.Length;i++)
            {
                double score=Math.Sqrt(Math.Clamp(classes[i],0,1)*Math.Clamp(objects[i],0,1));if(!double.IsFinite(score)||score<0.9)continue;
                int col=i%(size/stride),row=i/(size/stride);
                float width=MathF.Exp(boxes[i*4+2])*stride,height=MathF.Exp(boxes[i*4+3])*stride;
                var box=new RectangleF((col+boxes[i*4])*stride-width/2,(row+boxes[i*4+1])*stride-height/2,width,height);
                var points=Enumerable.Range(0,5).Select(j=>new PointF((col+landmarks[i*10+2*j])*stride*image.Width/size,(row+landmarks[i*10+2*j+1])*stride*image.Height/size)).ToArray();
                candidates.Add((box,score,points));
            }
        }
        var selected=new List<(RectangleF Box,double Score,PointF[] Points)>();
        foreach(var c in candidates.OrderByDescending(c=>c.Score))
            if(selected.All(s=>Overlap(s.Box,c.Box)<0.3))selected.Add(c);
        if(selected.Count!=1||selected[0].Box.Width<40||selected[0].Box.Height<40)throw new StoreError(400,"Karede tek, yeterince yakın ve net bir yüz bulunmalıdır.");
        using var aligned=Align(image,selected[0].Points);
        var input=new DenseTensor<float>(new[]{1,3,112,112});
        for(int y=0;y<112;y++)for(int x=0;x<112;x++){var px=aligned[x,y];input[0,0,y,x]=px.R;input[0,1,y,x]=px.G;input[0,2,y,x]=px.B;}
        var recognizer=Session("face_recognition_sface_2021dec.onnx");
        using var result=recognizer.Run(new[]{NamedOnnxValue.CreateFromTensor(recognizer.InputMetadata.Keys.First(),input)});
        var embedding=result.First().AsEnumerable<float>().ToArray();var norm=Math.Sqrt(embedding.Sum(x=>(double)x*x));
        if(embedding.Length!=128||!double.IsFinite(norm)||norm<0.001)throw new StoreError(503,"Yüz modeli çıktısı geçersiz.");
        return embedding.Select(x=>(float)(x/norm)).ToArray();
    }
    static double Overlap(RectangleF a,RectangleF b)
    {
        var intersection=RectangleF.Intersect(a,b);double area=Math.Max(0,intersection.Width)*Math.Max(0,intersection.Height);
        return area/(a.Width*a.Height+b.Width*b.Height-area);
    }
    static Image<Rgb24> Align(Image<Rgb24> source,PointF[] points)
    {
        // Least-squares similarity transform (scale, rotation, translation) over all five landmarks.
        PointF[] target=[new(38.2946f,51.6963f),new(73.5318f,51.5014f),new(56.0252f,71.7366f),new(41.5493f,92.3655f),new(70.7299f,92.2041f)];
        double sx=points.Average(p=>p.X),sy=points.Average(p=>p.Y),dx=target.Average(p=>p.X),dy=target.Average(p=>p.Y);
        double a=0,b=0,denominator=0;
        for(int i=0;i<5;i++){double x=points[i].X-sx,y=points[i].Y-sy,u=target[i].X-dx,v=target[i].Y-dy;a+=x*u+y*v;b+=x*v-y*u;denominator+=x*x+y*y;}
        if(denominator<1)throw new StoreError(400,"Yüz hizalanamadı.");a/=denominator;b/=denominator;
        double tx=dx-a*sx+b*sy,ty=dy-b*sx-a*sy,det=a*a+b*b;
        if(!double.IsFinite(det)||det<0.000001)throw new StoreError(400,"Yüz hizalanamadı.");
        var aligned=new Image<Rgb24>(112,112);
        for(int y=0;y<112;y++)for(int x=0;x<112;x++)
        {
            double px=(a*(x-tx)+b*(y-ty))/det,py=(-b*(x-tx)+a*(y-ty))/det;
            int ix=(int)Math.Floor(px),iy=(int)Math.Floor(py);if(ix<0||iy<0||ix+1>=source.Width||iy+1>=source.Height)continue;
            double fx=px-ix,fy=py-iy;var p=source[ix,iy];var q=source[ix+1,iy];var r=source[ix,iy+1];var s=source[ix+1,iy+1];
            byte Mix(byte c,byte d,byte e,byte f)=>(byte)Math.Clamp(Math.Round(c*(1-fx)*(1-fy)+d*fx*(1-fy)+e*(1-fx)*fy+f*fx*fy),0,255);
            aligned[x,y]=new(Mix(p.R,q.R,r.R,s.R),Mix(p.G,q.G,r.G,s.G),Mix(p.B,q.B,r.B,s.B));
        }
        return aligned;
    }    public void Dispose() { foreach(var session in sessions.Values) session.Dispose(); }
}




