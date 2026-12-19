using System.Text.Json;

namespace HelpNestApp;

public static partial class StoreApi
{
    // Görüntü modeli işlemleri: deneme alanı, eşik önerisi, gölge model, etiket kuyruğu, ML özeti.
    sealed partial class Routes
    {
        void MapVisionMl()
        {
            // Owner-only model playground: the full softmax, product folding, spoilage probability and photo quality.
            app.MapPost("/api/ml/vision/analyze", async (HttpRequest req) =>
            {
                if (ownerStore(req) == null) throw new StoreError(401, "Mağaza sahibi oturumu gerekli.");
                var bytes = await ReadPhoto(req, "foto");
                return Results.Ok(vision.Analyze(bytes));
            }).DisableAntiforgery();

            // Temsilci kararlarından mağaza eşiği önerisi. Otomatik uygulanmaz; sahip PUT /api/commerce/policy ile onaylar.
            app.MapGet("/api/ml/vision/threshold-suggestion", (double? costRatio, HttpRequest req) =>
            {
                long store = ownerStore(req) ?? throw new StoreError(401, "Mağaza sahibi oturumu gerekli.");
                double ratio = Math.Clamp(costRatio ?? 5, 0.1, 100);
                using var db = Open();
                var decisions = db.Rows("""
                    SELECT i.guven, i.karar FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id
                    WHERE s.store_id=$p0 AND i.aciklama='Temsilci tarafından incelendi.' AND i.karar IN ('ONAYLANDI','REDDEDILDI')
                    """, store).Select(r => (Convert.ToDouble(r["guven"]), Equals(r["karar"], "ONAYLANDI"))).ToList();
                return Results.Ok(VisionMlOps.Suggest(decisions, ratio, CommerceTools.Policy(db, store).Threshold));
            });

            // Gölge model karşılaştırması: aynı iadelerde etkin ve aday modelin uyumu, temsilci kararına göre doğrulukları.
            app.MapGet("/api/ml/vision/shadow", (HttpRequest req) =>
            {
                long store = ownerStore(req) ?? throw new StoreError(401, "Mağaza sahibi oturumu gerekli.");
                using var db = Open();
                var rows = db.Rows("""
                    SELECT p.active_label, p.active_confidence, p.shadow_version, p.shadow_label, p.shadow_confidence, i.karar,
                           i.aciklama='Temsilci tarafından incelendi.' reviewed, u.sinif_anahtari expected
                    FROM vision_shadow_predictions p JOIN iadeler i ON i.id=p.iade_id JOIN siparis_kalemleri k ON k.id=i.kalem_id
                    JOIN siparisler s ON s.id=k.siparis_id JOIN urunler u ON u.id=k.urun_id WHERE s.store_id=$p0
                    """, store);
                bool RottenExpected(object? label, object? expected) => Equals(label, "rotten" + expected);
                var reviewed = rows.Where(r => Convert.ToInt64(r["reviewed"]) == 1).ToList();
                double Acc(string col) => reviewed.Count == 0 ? double.NaN
                    : reviewed.Count(r => RottenExpected(r[col], r["expected"]) == Equals(r["karar"], "ONAYLANDI")) / (double)reviewed.Count;
                var shadow = ModelRegistry.Load(root).Shadow("vision-produce");
                return Results.Ok(new
                {
                    shadowModel = shadow == null ? null : new { shadow.Version, shadow.File },
                    predictions = rows.Count,
                    agreement = rows.Count == 0 ? (double?)null : rows.Count(r => Equals(r["active_label"], r["shadow_label"])) / (double)rows.Count,
                    reviewed = reviewed.Count,
                    activeAccuracyVsAgent = reviewed.Count == 0 ? (double?)null : Acc("active_label"),
                    shadowAccuracyVsAgent = reviewed.Count == 0 ? (double?)null : Acc("shadow_label"),
                });
            });

            // Aday modeli etkinleştir: yalnızca mağaza sahibi (Prompt 08'de platform yöneticisine daraltılacak). Özet doğrulanmadan değişmez.
            app.MapPost("/api/ml/vision/promote", (HttpRequest req) =>
            {
                if (ownerStore(req) == null) throw new StoreError(401, "Mağaza sahibi oturumu gerekli.");
                var promoted = ModelRegistry.Promote(root, "vision-produce");
                return Results.Ok(new { active = promoted.Version, file = promoted.File });
            });

            // Aktif öğrenme kuyruğu: eşiğe yakın veya kapsam dışı fotoğraflar; temsilci gerçek sınıfı etiketler.
            app.MapGet("/api/ml/vision/label-queue", (HttpRequest req) =>
            {
                long store = ownerStore(req) ?? throw new StoreError(401, "Mağaza sahibi oturumu gerekli.");
                using var db = Open();
                return Results.Ok(db.Rows("""
                    SELECT q.id, q.iade_id, q.reason, q.model_label, q.model_confidence, q.label, q.labeled_at, u.ad urun_ad
                    FROM vision_label_queue q JOIN iadeler i ON i.id=q.iade_id JOIN siparis_kalemleri k ON k.id=i.kalem_id
                    JOIN siparisler s ON s.id=k.siparis_id JOIN urunler u ON u.id=k.urun_id WHERE s.store_id=$p0 ORDER BY q.label IS NOT NULL, q.id DESC LIMIT 200
                    """, store));
            });
            app.MapPost("/api/ml/vision/label-queue/{id:long}", (long id, JsonElement b, HttpRequest req) =>
            {
                long store = ownerStore(req) ?? throw new StoreError(401, "Mağaza sahibi oturumu gerekli.");
                string label = CommerceTools.S(b, "label");
                var classes = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(root, "model", "best_classes.json")))!.Values;
                if (!classes.Contains(label) && label != "out_of_scope") throw new StoreError(400, "Geçersiz sınıf etiketi.");
                using var db = Open();
                long n = db.Number("""
                    SELECT count(*) FROM vision_label_queue q JOIN iadeler i ON i.id=q.iade_id JOIN siparis_kalemleri k ON k.id=i.kalem_id
                    JOIN siparisler s ON s.id=k.siparis_id WHERE q.id=$p0 AND s.store_id=$p1
                    """, id, store);
                if (n != 1) throw new StoreError(404, "Kuyruk kaydı bulunamadı.");
                db.Execute("UPDATE vision_label_queue SET label=$p0, labeled_at=datetime('now') WHERE id=$p1", label, id);
                return Results.Ok(new { ok = true });
            });

            // Data for the threshold calibration lab: every return with the model's confidence and, where an agent
            // reviewed it, the human decision that serves as ground truth.
            app.MapGet("/api/ml/overview", (HttpRequest req) =>
            {
                long store = ownerStore(req) ?? throw new StoreError(401, "Mağaza sahibi oturumu gerekli.");
                using var db = Open();
                var policy = CommerceTools.Policy(db, store);
                var returns = db.Rows(
                    "SELECT i.id,i.ai_tahmin,i.guven,i.karar,i.tarih,i.aciklama='Temsilci tarafından incelendi.' insan_inceledi,u.ad urun_ad,u.sinif_anahtari beklenen FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id JOIN urunler u ON u.id=k.urun_id WHERE s.store_id=$p0 ORDER BY i.id",
                    store);
                var modelDir = Path.Combine(root, "model");
                object ModelFile(string path, string name, string title, string task, string input, string runtime) {
                    var f = new FileInfo(path);
                    return new { name, title, task, input, runtime, present = f.Exists, sizeMb = f.Exists ? Math.Round(f.Length / 1048576.0, 1) : 0 };
                }
                string[] llmCandidates = [
                    Path.Combine(root, "nestlm-base-Q4_K_M.gguf"),
                    Path.Combine(modelDir, "nestlm-base-Q4_K_M.gguf"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "NestLM", "nestlm-base-Q4_K_M.gguf")
                ];
                string llmPath = llmCandidates.FirstOrDefault(File.Exists) ?? llmCandidates[0];
                return Results.Ok(new
                {
                    threshold = policy.Threshold,
                    returnsEnabled = policy.ReturnsEnabled,
                    returns,
                    models = new[]
                    {
                        ModelFile(Path.Combine(modelDir, "best.onnx"), "best.onnx", "Ürün tazelik sınıflandırıcısı", "12 ürün × sağlam/bozulmuş = 24 sınıf", "224×224 RGB", "ONNX Runtime · CPU"),
                        ModelFile(llmPath, "nestlm-base-Q4_K_M.gguf", "NestLM Yerel Dil Modeli (LLM)", "Türkçe niyet yönlendirme & PDF kural önerisi (Qwen3-4B + LoRA)", "JSON araç şeması · ctx 2048", "llama.cpp · Yerel Sunucu (8080)"),
                    }
                });
            });
        }
    }
}
