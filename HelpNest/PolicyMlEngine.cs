using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HelpNestApp;

public record PolicyInput(string Key, string Title, string PolicyText);
public record FaqInput(long Id, string Question, string Answer);

public class TrainedPolicyClass
{
    public string ClassId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Answer { get; set; } = "";
    public bool IsEscalate { get; set; }
    public Dictionary<int, double> Centroid { get; set; } = new();
}

public class TrainedStoreModel
{
    public long StoreId { get; set; }
    public string StoreName { get; set; } = "";
    public string TrainedAt { get; set; } = "";
    public int SampleCount { get; set; }
    public int VocabularySize { get; set; }
    public int Epochs { get; set; }
    public double FinalLoss { get; set; }
    public double TrainAccuracy { get; set; }
    public long DurationMs { get; set; }
    public Dictionary<string, int> Vocabulary { get; set; } = new();
    public double[] Idf { get; set; } = Array.Empty<double>();
    public List<TrainedPolicyClass> Classes { get; set; } = new();
    public double[][] Weights { get; set; } = Array.Empty<double[]>();
    public double[] Biases { get; set; } = Array.Empty<double>();
}

public record PolicyPrediction(
    bool Escalate,
    string Reason,
    string CategoryTitle,
    string Answer,
    double Confidence
);

public static class PolicyMlEngine
{
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "bir", "ile", "icin", "için", "nasil", "nasıl", "mi", "mı", "mu", "mü",
        "ne", "ve", "veya", "da", "de", "bu", "su", "şu", "o", "ben", "benim",
        "var", "yok", "olur", "oluyor", "acaba", "lütfen", "lutfen", "bana",
        "daha", "cok", "çok", "kadar", "gibi", "ama", "fakat", "ise", "ki", "miyim"
    };

    private static readonly Dictionary<string, string[]> DomainSeedQueries = new()
    {
        ["iade"] = new[]
        {
            "ürünü nasıl iade edebilirim",
            "iade koşulları ve süresi nedir kaç gün içinde iade var",
            "iade için fatura veya fiş gerekiyor mu faturasız iade",
            "gelen meyve sebze çürük ezik hasarlı bozuk çıktı iade etmek istiyorum",
            "para iadesi geri ödeme nereye ve ne zaman yapılır cüzdana mı",
            "hasarlı ürün fotoğrafı yükleyerek iade talebi oluşturma",
            "aldığım üründen memnun kalmadım geri göndermek istiyorum",
            "iade politikası şartları nelerdir ücret iadesi",
            "ürün kusurlu geldi paramı geri alabilir miyim",
            "iade kargo süreci ve geri ödeme politikası"
        },
        ["iptal"] = new[]
        {
            "siparişimi nasıl iptal edebilirim",
            "verdiğim siparişi iptal etmek istiyorum vazgeçtim",
            "sipariş iptali hangi aşamaya kadar yapılır kargoya verilmeden iptal",
            "yanlışlıkla sipariş verdim hemen iptal olur mu",
            "iptal edilen siparişin ücreti ne zaman geri ödenir",
            "hazırlanıyor aşamasındaki siparişi durdurabilir miyim",
            "kargoya çıkan sipariş iptal edilir mi iptal politikası",
            "siparişten vazgeçme ve iptal şartları nelerdir",
            "siparişimi durdurmak ve paramı geri almak istiyorum"
        },
        ["kargo_muafiyeti"] = new[]
        {
            "kargo ücreti ne kadar kaç tl",
            "kaç tl üzeri alışverişte kargo bedava ücretsiz oluyor",
            "kargo ücreti muafiyeti alt limiti sınırı nedir",
            "ücretsiz kargo kampanyası şartı kaç lira",
            "teslimat ücreti ödeyecek miyim kargo parası",
            "sepet tutarım kaç tl olursa kargo ücreti ödemem",
            "bedava kargo fırsatı hangi tutarda geçerli",
            "kargo muafiyeti politikası ve teslimat ücreti bilgisi",
            "kargo bedeli ne zaman sıfır olur muafiyet"
        },
        ["kampanyalar"] = new[]
        {
            "güncel kampanyalar ve indirimler nelerdir",
            "şu an aktif bir kampanya promosyon fırsatı var mı",
            "indirim kodu kupon veya sepet indirimi kampanyası",
            "ilk siparişe özel indirim kampanyası bulunuyor mu",
            "haftalık meyve sebze fırsatları kampanya koşulları",
            "toplu alışverişte veya belirli tutar üzerinde indirim var mı",
            "mağazanızdaki kampanya politikası ve avantajlar neler",
            "promosyonlardan ve indirimlerden nasıl yararlanabilirim"
        },
        ["adres_degisikligi"] = new[]
        {
            "teslimat adresimi değiştirmek istiyorum",
            "sipariş verdikten sonra adres değişikliği yapılır mı",
            "yanlış adres seçtim sipariş adresini nasıl güncellerim",
            "kargoya verilmeden önce adresimi düzeltebilir miyim",
            "kargoya çıktıktan sonra teslimat adresi değişir mi",
            "farklı bir adrese yönlendirme ve adres güncelleme politikası",
            "ev adresi yerine iş adresime gelsin adres değişikliği",
            "siparişimdeki açık adresi mahalle sokak bilgisini değiştirmek"
        }
    };

    private static readonly string[] EscalateSeedQueries =
    {
        "kurye paketi kapıya fırlatıp gitti şikayetçiyim",
        "kredi kartımdan aynı tutar iki kere çekilmiş mükerrer çekim",
        "hesabıma giriş yapamıyorum şifrem bloke oldu teknik arıza",
        "siparişim teslim edildi görünüyor ama bana hiçbir şey gelmedi kayıp paket",
        "kurumsal toptan satın alma ve özel fiyat teklifi görüşmek istiyorum",
        "faturamdaki vergi numarası ve şirket unvanı hatalı kesilmiş",
        "sistemde ödeme hatası alıyorum sayfa donuyor",
        "komşuma bırakılan paket açılmış içinden ürünler eksik çıkmış",
        "alerjen madde ve sertifika raporu hakkında uzman bilgisi lazım",
        "avukatımla tüketici hakem heyetine başvuracağım özel inceleme istiyorum"
    };

    public static string NormalizeTurkish(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (char ch in text)
        {
            char lower = ch switch
            {
                'İ' => 'i',
                'I' => 'ı',
                'Ğ' => 'ğ',
                'Ü' => 'ü',
                'Ş' => 'ş',
                'Ö' => 'ö',
                'Ç' => 'ç',
                _ => char.ToLowerInvariant(ch)
            };
            if (char.IsLetterOrDigit(lower) || char.IsWhiteSpace(lower))
                sb.Append(lower);
            else
                sb.Append(' ');
        }
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

    public static List<string> ExtractFeatures(string rawText)
    {
        string norm = NormalizeTurkish(rawText);
        if (string.IsNullOrEmpty(norm)) return new List<string>();

        var rawTokens = norm.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length >= 2 && !StopWords.Contains(w))
            .ToList();

        var features = new List<string>();
        for (int i = 0; i < rawTokens.Count; i++)
        {
            string w = rawTokens[i];
            // ASCII-folded alias so users typing without Turkish chars ("kargo ucreti", "degisiklik") match seamlessly
            string ascii = FoldTurkishAscii(w);

            features.Add("w:" + w);
            if (ascii != w) features.Add("a:" + ascii);

            // Turkish stem approximations (4 and 5 char prefixes handle agglutinative suffixes)
            if (w.Length >= 4) features.Add("p4:" + w[..4]);
            if (w.Length >= 5) features.Add("p5:" + w[..5]);
            if (ascii.Length >= 4) features.Add("ap4:" + ascii[..4]);

            // Word bigrams
            if (i + 1 < rawTokens.Count)
            {
                string next = FoldTurkishAscii(rawTokens[i + 1]);
                features.Add($"bg:{ (ascii.Length >= 4 ? ascii[..4] : ascii) }_{ (next.Length >= 4 ? next[..4] : next) }");
            }

            // Character 3-grams inside word
            string padded = $"^{ascii}$";
            for (int c = 0; c <= padded.Length - 3; c++)
            {
                features.Add("c3:" + padded.Substring(c, 3));
            }
        }
        return features;
    }

    public static string FoldTurkishAscii(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            sb.Append(c switch
            {
                'ı' => 'i',
                'ğ' => 'g',
                'ü' => 'u',
                'ş' => 's',
                'ö' => 'o',
                'ç' => 'c',
                _ => c
            });
        }
        return sb.ToString();
    }

    public static TrainedStoreModel Train(
        long storeId,
        string storeName,
        List<PolicyInput> policies,
        List<FaqInput> faqs,
        string modelsDir)
    {
        var sw = Stopwatch.StartNew();
        var classes = new List<TrainedPolicyClass>();
        var rawSamples = new List<(int ClassIdx, string Text)>();

        foreach (var pol in policies.Where(p => !string.IsNullOrWhiteSpace(p.PolicyText)))
        {
            int idx = classes.Count;
            classes.Add(new TrainedPolicyClass
            {
                ClassId = "policy:" + pol.Key,
                Title = pol.Title,
                Answer = pol.PolicyText.Trim(),
                IsEscalate = false
            });

            // 1. Domain seed variations
            if (DomainSeedQueries.TryGetValue(pol.Key, out var seeds))
            {
                foreach (var seed in seeds)
                {
                    rawSamples.Add((idx, seed));
                    rawSamples.Add((idx, FoldTurkishAscii(seed)));
                }
            }

            // 2. Store policy text sentences & title variations
            rawSamples.Add((idx, $"{pol.Title} {pol.PolicyText}"));
            rawSamples.Add((idx, $"{pol.Title} nedir hakkında bilgi"));
            foreach (var sentence in pol.PolicyText.Split(new[] { '.', '!', '?', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (sentence.Trim().Length >= 6)
                {
                    rawSamples.Add((idx, sentence.Trim()));
                }
            }
        }

        // 3. Also train each custom FAQ so specific FAQ phrasings can be answered accurately
        foreach (var faq in faqs.Where(f => !string.IsNullOrWhiteSpace(f.Question) && !string.IsNullOrWhiteSpace(f.Answer)))
        {
            int idx = classes.Count;
            classes.Add(new TrainedPolicyClass
            {
                ClassId = "faq:" + faq.Id,
                Title = "SSS: " + faq.Question.Trim(),
                Answer = faq.Answer.Trim(),
                IsEscalate = false
            });
            rawSamples.Add((idx, faq.Question));
            rawSamples.Add((idx, FoldTurkishAscii(faq.Question)));
            rawSamples.Add((idx, $"{faq.Question} {faq.Answer}"));
        }

        // 4. Negative / Escalation class for out-of-policy or complex problems
        int escIdx = classes.Count;
        classes.Add(new TrainedPolicyClass
        {
            ClassId = "__escalate__",
            Title = "Müşteri Temsilcisi Yönlendirmesi",
            Answer = "",
            IsEscalate = true
        });
        foreach (var esc in EscalateSeedQueries)
        {
            rawSamples.Add((escIdx, esc));
            rawSamples.Add((escIdx, FoldTurkishAscii(esc)));
        }

        // Build Vocabulary & Document Frequency
        var docFeatures = new List<(int ClassIdx, Dictionary<string, int> Counts)>();
        var df = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var (cIdx, text) in rawSamples)
        {
            var feats = ExtractFeatures(text);
            if (feats.Count == 0) continue;
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var f in feats)
            {
                counts[f] = counts.TryGetValue(f, out int cur) ? cur + 1 : 1;
            }
            foreach (var uniqueFeat in counts.Keys)
            {
                df[uniqueFeat] = df.TryGetValue(uniqueFeat, out int d) ? d + 1 : 1;
            }
            docFeatures.Add((cIdx, counts));
        }

        var vocab = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var kv in df.OrderByDescending(k => k.Value).Take(3500))
        {
            vocab[kv.Key] = vocab.Count;
        }

        int V = Math.Max(1, vocab.Count);
        int N = Math.Max(1, docFeatures.Count);
        int C = classes.Count;

        var idf = new double[V];
        foreach (var (term, idx) in vocab)
        {
            idf[idx] = 1.0 + Math.Log((1.0 + N) / (1.0 + df[term]));
        }

        // Vectorize & L2-normalize training samples
        var dataset = new List<(int Label, Dictionary<int, double> Vec)>();
        var classAccum = Enumerable.Range(0, C).Select(_ => new Dictionary<int, double>()).ToArray();
        var classCounts = new int[C];

        foreach (var (cIdx, counts) in docFeatures)
        {
            var vec = VectorizeCounts(counts, vocab, idf);
            if (vec.Count == 0) continue;
            dataset.Add((cIdx, vec));
            classCounts[cIdx]++;
            foreach (var (fIdx, val) in vec)
            {
                classAccum[cIdx][fIdx] = classAccum[cIdx].TryGetValue(fIdx, out double prev) ? prev + val : val;
            }
        }

        // Compute normalized class centroids for open-set cosine verification
        for (int c = 0; c < C; c++)
        {
            double normSq = 0;
            foreach (var val in classAccum[c].Values) normSq += val * val;
            double norm = Math.Sqrt(normSq);
            if (norm > 0)
            {
                classes[c].Centroid = classAccum[c].ToDictionary(k => k.Key, v => v.Value / norm);
            }
        }

        // Train Multinomial Logistic Regression (Softmax) via SGD + L2 Regularization
        var weights = Enumerable.Range(0, C).Select(_ => new double[V]).ToArray();
        var biases = new double[C];
        var rng = new Random(42);
        const int epochs = 85;
        const double initialLr = 0.85;
        const double l2 = 0.0004;
        double finalLoss = 0.0;

        var indices = Enumerable.Range(0, dataset.Count).ToArray();
        for (int ep = 0; ep < epochs; ep++)
        {
            // Fisher-Yates shuffle
            for (int i = indices.Length - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                (indices[i], indices[j]) = (indices[j], indices[i]);
            }

            double lr = initialLr / (1.0 + 0.03 * ep);
            double epochLoss = 0.0;

            foreach (int sampleIdx in indices)
            {
                var (label, vec) = dataset[sampleIdx];
                var probs = PredictProbs(vec, weights, biases);
                epochLoss += -Math.Log(Math.Max(1e-9, probs[label]));

                for (int c = 0; c < C; c++)
                {
                    double err = probs[c] - (c == label ? 1.0 : 0.0);
                    biases[c] -= lr * err * 0.25;
                    foreach (var (fIdx, xVal) in vec)
                    {
                        weights[c][fIdx] -= lr * (err * xVal + l2 * weights[c][fIdx]);
                    }
                }
            }
            finalLoss = dataset.Count > 0 ? epochLoss / dataset.Count : 0.0;
        }

        // Evaluate training accuracy
        int correct = 0;
        foreach (var (label, vec) in dataset)
        {
            var probs = PredictProbs(vec, weights, biases);
            int pred = ArgMax(probs);
            if (pred == label) correct++;
        }

        sw.Stop();
        var model = new TrainedStoreModel
        {
            StoreId = storeId,
            StoreName = storeName,
            TrainedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            SampleCount = dataset.Count,
            VocabularySize = V,
            Epochs = epochs,
            FinalLoss = Math.Round(finalLoss, 4),
            TrainAccuracy = dataset.Count > 0 ? Math.Round(100.0 * correct / dataset.Count, 1) : 100.0,
            DurationMs = Math.Max(1, sw.ElapsedMilliseconds),
            Vocabulary = vocab,
            Idf = idf,
            Classes = classes,
            Weights = weights,
            Biases = biases
        };

        Directory.CreateDirectory(modelsDir);
        string path = Path.Combine(modelsDir, $"store_{storeId}_model.json");
        File.WriteAllText(path, JsonSerializer.Serialize(model));
        return model;
    }

    public static TrainedStoreModel? Load(long storeId, string modelsDir)
    {
        string path = Path.Combine(modelsDir, $"store_{storeId}_model.json");
        if (!File.Exists(path)) return null;
        // Dosya değişmedikçe her widget mesajında yeniden okunup çözülmez.
        var stamp = File.GetLastWriteTimeUtc(path);
        if (ModelCache.TryGetValue(path, out var cached) && cached.Stamp == stamp) return cached.Model;
        var model = JsonSerializer.Deserialize<TrainedStoreModel>(File.ReadAllText(path));
        ModelCache[path] = (stamp, model);
        return model;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime Stamp, TrainedStoreModel? Model)> ModelCache = new();

    public static PolicyPrediction Predict(TrainedStoreModel? model, string userMessage)
    {
        string norm = NormalizeTurkish(userMessage);
        string ascii = FoldTurkishAscii(norm);

        // 1. Polite greeting handling without wasting escalation (strictly using loaded store topics)
        var words = ascii.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string[] greetings = { "merhaba", "selam", "selamlar", "iyi gunler", "gunaydin", "iyi aksamlar", "hey" };
        if (words.Length <= 3 && greetings.Any(g => ascii == g || words.Contains(g)))
        {
            var loadedTopics = model?.Classes
                .Where(c => !c.IsEscalate && !c.ClassId.StartsWith("faq:"))
                .Select(c => c.Title)
                .Distinct()
                .Take(5)
                .ToList() ?? new List<string>();
            string topicSummary = loadedTopics.Count > 0
                ? $"Size {string.Join(", ", loadedTopics)} konularında mağaza politikalarımıza göre yardımcı olabilirim."
                : "Sorunuzu yazabilir veya sık sorulan soruları seçebilirsiniz.";
            return new PolicyPrediction(
                Escalate: false,
                Reason: "Selamlama",
                CategoryTitle: "Karşılama Asistanı",
                Answer: $"Merhaba! {model?.StoreName ?? "Mağazamız"} şirket politikalarına göre eğitilmiş yapay zeka destek modeliyim. {topicSummary}",
                Confidence: 0.99
            );
        }

        // 2. Bare manual agent demand without describing an issue: explain automatic handoff rule
        string[] manualAgentWords = { "temsilci", "musteri hizmetleri", "canli destek", "insanla", "gercek kisi", "operator" };
        if (words.Length <= 5 && manualAgentWords.Any(t => ascii.Contains(t)))
        {
            return new PolicyPrediction(
                Escalate: false,
                Reason: "Otomatik aktarım bilgilendirmesi",
                CategoryTitle: "Destek Yönlendirme Kuralı",
                Answer: "Canlı müşteri temsilcisine manuel bağlanma seçeneği bulunmamaktadır. Lütfen sorunuzu veya yaşadığınız sorunu yazın; mağaza politikalarımız ve işlem araçlarımızla çözülemeyen durumlarda konuşmanız tüm bağlamıyla otomatik olarak canlı müşteri temsilcimize aktarılır.",
                Confidence: 0.95
            );
        }

        if (model == null || model.Classes.Count == 0 || model.Classes.All(c => c.IsEscalate))
        {
            return new PolicyPrediction(
                Escalate: true,
                Reason: "Mağaza için henüz yüklenmiş bir politika bilgi tabanı bulunamadı.",
                CategoryTitle: "Temsilci Aktarımı",
                Answer: "",
                Confidence: 0.0
            );
        }

        var feats = ExtractFeatures(userMessage);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        int wordFeatureMatches = 0;
        foreach (var f in feats)
        {
            counts[f] = counts.TryGetValue(f, out int cur) ? cur + 1 : 1;
            if ((f.StartsWith("w:") || f.StartsWith("a:") || f.StartsWith("p4:") || f.StartsWith("ap4:"))
                && model.Vocabulary.ContainsKey(f))
            {
                wordFeatureMatches++;
            }
        }

        var vec = VectorizeCounts(counts, model.Vocabulary, model.Idf);
        if (vec.Count == 0 || wordFeatureMatches == 0)
        {
            return new PolicyPrediction(
                Escalate: true,
                Reason: "Soru mağaza politikası dağarcığı dışında kaldı (eşleşen anahtar öznitelik yok).",
                CategoryTitle: "Temsilci Aktarımı",
                Answer: "",
                Confidence: 0.12
            );
        }

        var probs = PredictProbs(vec, model.Weights, model.Biases);
        int bestIdx = ArgMax(probs);
        double bestProb = probs[bestIdx];
        var bestClass = model.Classes[bestIdx];

        // Compute cosine similarity with the winning class centroid for open-set safety
        double cosine = 0.0;
        foreach (var (fIdx, val) in vec)
        {
            if (bestClass.Centroid.TryGetValue(fIdx, out double cVal))
                cosine += val * cVal;
        }

        // Combined calibrated score (70% Softmax probability + 30% Centroid Cosine scaling)
        double calibrated = 0.70 * bestProb + 0.30 * Math.Min(1.0, cosine * 2.2);

        if (bestClass.IsEscalate)
        {
            return new PolicyPrediction(
                Escalate: true,
                Reason: $"Politika dışı veya özel inceleme gerektiren talep tespit edildi (Güven: %{Math.Round(bestProb * 100)}).",
                CategoryTitle: "Temsilci Aktarımı",
                Answer: "",
                Confidence: Math.Round(calibrated, 3)
            );
        }

        if (bestProb < 0.42 || cosine < 0.14 || calibrated < 0.44)
        {
            return new PolicyPrediction(
                Escalate: true,
                Reason: $"Model güven skoru çözüm eşiğinin altında kaldı (%{Math.Round(calibrated * 100)}).",
                CategoryTitle: bestClass.Title,
                Answer: "",
                Confidence: Math.Round(calibrated, 3)
            );
        }

        return new PolicyPrediction(
            Escalate: false,
            Reason: "Şirket politikası modeli tarafından yanıtlandı.",
            CategoryTitle: bestClass.Title,
            Answer: bestClass.Answer,
            Confidence: Math.Round(Math.Min(0.99, calibrated), 3)
        );
    }

    /// <summary>
    /// Explainability for the policy classifier: the softmax over every class and the vocabulary features
    /// that pushed the winning class up (weight × TF-IDF value). Used by the ML lab, never for decisions.
    /// </summary>
    public static object Explain(TrainedStoreModel? model, string userMessage)
    {
        if (model == null || model.Classes.Count == 0 || model.Weights.Length == 0)
            return new { classes = Array.Empty<object>(), terms = Array.Empty<object>(), matchedFeatures = 0, totalFeatures = 0 };
        var feats = ExtractFeatures(userMessage);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var f in feats) counts[f] = counts.TryGetValue(f, out int cur) ? cur + 1 : 1;
        var vec = VectorizeCounts(counts, model.Vocabulary, model.Idf);
        if (vec.Count == 0)
            return new { classes = Array.Empty<object>(), terms = Array.Empty<object>(), matchedFeatures = 0, totalFeatures = counts.Count };
        var probs = PredictProbs(vec, model.Weights, model.Biases);
        int best = ArgMax(probs);
        var reverse = model.Vocabulary.ToDictionary(kv => kv.Value, kv => kv.Key);
        var classes = model.Classes.Select((c, i) => new { title = c.Title, escalate = c.IsEscalate, p = Math.Round(probs[i], 4) })
            .GroupBy(c => c.title).Select(g => new { title = g.Key, escalate = g.First().escalate, p = Math.Round(g.Sum(x => x.p), 4) })
            .OrderByDescending(c => c.p).Take(6).ToArray();
        var terms = vec.Select(kv => (term: reverse.TryGetValue(kv.Key, out var t) ? t : "", score: model.Weights[best][kv.Key] * kv.Value))
            .Where(x => x.score > 0 && (x.term.StartsWith("w:") || x.term.StartsWith("a:")))
            .GroupBy(x => x.term[(x.term.IndexOf(':') + 1)..])
            .Select(g => new { term = g.Key, score = Math.Round(g.Sum(x => x.score), 4) })
            .OrderByDescending(x => x.score).Take(8).ToArray();
        return new { classes, terms, matchedFeatures = vec.Count, totalFeatures = counts.Count };
    }

    private static Dictionary<int, double> VectorizeCounts(
        Dictionary<string, int> counts,
        Dictionary<string, int> vocab,
        double[] idf)
    {
        var vec = new Dictionary<int, double>();
        double normSq = 0.0;
        foreach (var (term, cnt) in counts)
        {
            if (!vocab.TryGetValue(term, out int idx)) continue;
            // Weight word/stem features higher than character trigrams
            double boost = term.StartsWith("c3:") ? 0.55 : 1.35;
            double tf = 1.0 + Math.Log(cnt);
            double val = tf * idf[idx] * boost;
            vec[idx] = val;
            normSq += val * val;
        }
        double norm = Math.Sqrt(normSq);
        if (norm > 0)
        {
            foreach (var k in vec.Keys.ToList())
                vec[k] /= norm;
        }
        return vec;
    }

    private static double[] PredictProbs(Dictionary<int, double> vec, double[][] weights, double[] biases)
    {
        int C = weights.Length;
        var logits = new double[C];
        double maxLogit = double.NegativeInfinity;
        for (int c = 0; c < C; c++)
        {
            double sum = biases[c];
            foreach (var (fIdx, val) in vec)
            {
                sum += weights[c][fIdx] * val;
            }
            // Scale logits slightly for sharper calibrated softmax on L2-normalized vectors
            logits[c] = sum * 3.2;
            if (logits[c] > maxLogit) maxLogit = logits[c];
        }

        double expSum = 0.0;
        var probs = new double[C];
        for (int c = 0; c < C; c++)
        {
            probs[c] = Math.Exp(logits[c] - maxLogit);
            expSum += probs[c];
        }
        for (int c = 0; c < C; c++)
        {
            probs[c] /= expSum;
        }
        return probs;
    }

    private static int ArgMax(double[] arr)
    {
        int best = 0;
        for (int i = 1; i < arr.Length; i++)
        {
            if (arr[i] > arr[best]) best = i;
        }
        return best;
    }
}
