using System.Globalization;
using System.Text.Json;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;

namespace HelpNestApp;

public sealed record WooOrderLine(long Id, long ProductId, string Name, int Quantity, long TotalKurus);
public sealed record WooOrderDetail(long Id, string Number, long CustomerId, string Status, string CompletedAt, IReadOnlyList<WooOrderLine> Lines);

/// <summary>Sipariş ayrıntısı kaynağı (WooCommerce bağlayıcısı; testlerde sahte uygulama).</summary>
public interface IWooOrderSource
{
    Task<WooOrderDetail> GetOrderDetailAsync(long customerId, long orderId, CancellationToken ct = default);
    Task AddOrderNoteAsync(long orderId, string note, bool customerNote, CancellationToken ct = default);
    Task<(int Customer, int Store)> CountOrdersAsync(long customerId, CancellationToken ct = default);
    /// <summary>Otomatik onaylanan talebi siparişe işaretler. Para iadesi kararı mağazanındır (demo mağazada bakiye eklentisi yapar).</summary>
    Task MarkAutoApprovedAsync(long orderId, long returnId, long lineId, int quantity, CancellationToken ct = default);
    /// <summary>Ürünün mağazadaki görseli; yoksa null.</summary>
    Task<byte[]?> ProductImageAsync(long productId, CancellationToken ct = default) => Task.FromResult<byte[]?>(null);
}

public sealed class WooConnectorOrderSource(WooCommerceConnector c) : IWooOrderSource
{
    public Task<WooOrderDetail> GetOrderDetailAsync(long customerId, long orderId, CancellationToken ct = default) => c.GetOrderDetailAsync(customerId, orderId, ct);
    public Task AddOrderNoteAsync(long orderId, string note, bool customerNote, CancellationToken ct = default) => c.AddOrderNoteAsync(orderId, note, customerNote, ct);
    public Task<(int Customer, int Store)> CountOrdersAsync(long customerId, CancellationToken ct = default) => c.CountOrdersAsync(customerId, ct);
    public Task MarkAutoApprovedAsync(long orderId, long returnId, long lineId, int quantity, CancellationToken ct = default) => c.MarkAutoApprovedAsync(orderId, returnId, lineId, quantity, ct);
    public Task<byte[]?> ProductImageAsync(long productId, CancellationToken ct = default) => c.ProductImageAsync(productId, ct);
}

/// <summary>Model önerisi (para kararı değil). Status: kapsam_disi | model_yok | oneri.</summary>
public sealed record ReturnSuggestion(string Status, bool? Damaged, bool? ProductMatch, double? RotProbability, double? ProductProbability,
    string ModelVersion, string[] Reasons, object[] Photos, string? DetectedProduct = null, double? DetectedProbability = null);

/// <summary>
/// WooCommerce fotoğraflı iade (eklenti seti Prompt 03). Akış: müşteri talebi → görüntü modeli öneri → mağaza sahibi karar →
/// para iadesini sahip WooCommerce'in kendi iade ekranından yapar. HelpNest iade API'sini hiçbir yolda çağırmaz.
/// Model ürünü eşleştirip bozulma görürse talep sahibi beklemeden onaylanır (<see cref="TryAutoApproveAsync"/>); diğer her durumda karar sahibindir.
/// </summary>
public static class WooReturns
{
    public const string Category = "woo-iade";
    public const int MaxPhotos = 3;
    public const long MaxPhotoBytes = 8 * 1024 * 1024;
    public static readonly string[] Reasons = ["curuk", "ezik", "eksik", "yanlis_urun", "diger"];
    public static readonly Dictionary<string, string> ReasonTr = new()
    {
        ["curuk"] = "Çürük", ["ezik"] = "Ezik", ["eksik"] = "Eksik", ["yanlis_urun"] = "Yanlış ürün", ["diger"] = "Diğer",
    };
    public static readonly Dictionary<string, string> StatusTr = new()
    {
        ["inceleniyor"] = "İnceleniyor", ["onaylandi"] = "Onaylandı", ["reddedildi"] = "Reddedildi", ["iade_edildi"] = "İade edildi",
    };

    public static void EnsureSchema(StoreDb db) => SchemaOnce.Run(db, "WooReturns", () => db.Execute("""
        CREATE TABLE IF NOT EXISTS hn.woo_returns(
            id INTEGER PRIMARY KEY, store_id INTEGER NOT NULL, customer_id INTEGER NOT NULL, order_id INTEGER NOT NULL, order_number TEXT NOT NULL,
            line_id INTEGER NOT NULL, product_id INTEGER NOT NULL, product_name TEXT NOT NULL, quantity INTEGER NOT NULL, line_total_kurus INTEGER NOT NULL,
            reason TEXT NOT NULL, description TEXT NOT NULL DEFAULT '', status TEXT NOT NULL DEFAULT 'inceleniyor',
            photo_count INTEGER NOT NULL DEFAULT 0, class_key TEXT NOT NULL DEFAULT '', suggestion_json TEXT NOT NULL DEFAULT '{}',
            suggestion_status TEXT NOT NULL DEFAULT '', suggestion_damaged INTEGER, model_version TEXT NOT NULL DEFAULT '',
            decision_reason TEXT NOT NULL DEFAULT '', decided_by TEXT NOT NULL DEFAULT '', decided_at TEXT, refunded_at TEXT, photos_deleted_at TEXT,
            source TEXT NOT NULL DEFAULT 'hesabim', ticket_id TEXT NOT NULL DEFAULT '',
            created_at TEXT NOT NULL DEFAULT (datetime('now')));
        CREATE UNIQUE INDEX IF NOT EXISTS hn.ux_woo_returns_open ON woo_returns(store_id, order_id, line_id) WHERE status IN ('inceleniyor','onaylandi');
        CREATE TABLE IF NOT EXISTS hn.woo_product_classes(
            store_id INTEGER NOT NULL, product_id INTEGER NOT NULL, product_name TEXT NOT NULL, class_key TEXT NOT NULL,
            updated_at TEXT NOT NULL DEFAULT (datetime('now')), PRIMARY KEY(store_id, product_id));
        """));

    // ---------- Ürün → model sınıfı ----------
    static readonly Dictionary<string, string[]> Synonyms = new()
    {
        ["apple"] = ["elma"], ["banana"] = ["muz"], ["bellpepper"] = ["dolmalik biber", "dolma biber", "biber"], ["bittergourd"] = ["kudret nari"],
        ["carrot"] = ["havuc"], ["cucumber"] = ["salatalik", "hiyar"], ["mango"] = ["mango"], ["okra"] = ["bamya"], ["orange"] = ["portakal"],
        ["potato"] = ["patates"], ["strawberry"] = ["cilek"], ["tomato"] = ["domates"],
    };
    public static IReadOnlyCollection<string> Classes => Synonyms.Keys;

    /// <summary>Ürün adından sınıf önerisi ("Domates (kg)" → tomato). Eşleşme yoksa boş; sahip onaylamadan kullanılmaz.</summary>
    public static string SuggestClass(string productName)
    {
        string f = " " + PolicyMlEngine.FoldTurkishAscii(PolicyMlEngine.NormalizeTurkish(productName)) + " ";
        foreach (var (cls, words) in Synonyms.OrderByDescending(kv => kv.Value.Max(w => w.Length)))
            if (words.Any(w => f.Contains(" " + w + " ") || f.Contains(" " + w + "(") || f.Contains(" " + w + ",") || f.Contains(" " + w + "lar") || f.Contains(" " + w + "ler")))
                return cls;
        return "";
    }

    public static string ConfirmedClass(StoreDb db, long store, long productId)
    {
        EnsureSchema(db);
        return db.Text("SELECT coalesce((SELECT class_key FROM hn.woo_product_classes WHERE store_id=$p0 AND product_id=$p1),'')", store, productId);
    }

    public static void SetClass(StoreDb db, long store, long productId, string productName, string classKey)
    {
        EnsureSchema(db);
        if (classKey != "" && !Synonyms.ContainsKey(classKey)) throw new StoreError(400, "Bilinmeyen model sınıfı.");
        if (classKey == "") { db.Execute("DELETE FROM hn.woo_product_classes WHERE store_id=$p0 AND product_id=$p1", store, productId); return; }
        db.Execute("""
            INSERT INTO hn.woo_product_classes(store_id,product_id,product_name,class_key) VALUES($p0,$p1,$p2,$p3)
            ON CONFLICT(store_id,product_id) DO UPDATE SET product_name=excluded.product_name, class_key=excluded.class_key, updated_at=datetime('now')
            """, store, productId, productName.Length > 200 ? productName[..200] : productName, classKey);
    }

    // ---------- Fotoğraf ----------
    /// <summary>İçerikten tür doğrulama (uzantıya bakılmaz) ve yeniden kodlama: EXIF, konum ve diğer meta veriler atılır.</summary>
    public static byte[] SanitizePhoto(byte[] bytes)
    {
        if (bytes.Length == 0 || bytes.Length > MaxPhotoBytes) throw new StoreError(400, "Her fotoğraf en fazla 8 MB olabilir.");
        SixLabors.ImageSharp.Formats.IImageFormat format;
        try { format = Image.DetectFormat(bytes); }
        catch (UnknownImageFormatException) { throw new StoreError(400, "Dosya JPEG, PNG veya WebP fotoğrafı değil."); }
        if (format.Name is not ("JPEG" or "PNG" or "Webp" or "WEBP")) throw new StoreError(400, "Yalnızca JPEG, PNG veya WebP fotoğrafı yüklenebilir.");
        using var image = VisionService.Decode(bytes);
        // EXIF (konum dahil), XMP, IPTC ve ICC profilleri açıkça silinir; ImageSharp 3.2'de SkipMetadata tek başına EXIF'i atmadı (testle görüldü).
        image.Metadata.ExifProfile = null;
        image.Metadata.XmpProfile = null;
        image.Metadata.IptcProfile = null;
        image.Metadata.IccProfile = null;
        image.Metadata.CicpProfile = null;
        using var ms = new MemoryStream();
        image.SaveAsJpeg(ms, new JpegEncoder { Quality = 88, SkipMetadata = true });
        return ms.ToArray();
    }

    // ---------- Model önerisi ----------
    /// <summary>
    /// Birden fazla fotoğrafın birleştirilmesi: kapsam içindeki fotoğraflar arasında bozulma olasılığı için EN YÜKSEK değer
    /// (bir fotoğrafta bile bozukluk görünüyorsa sahip görsün), ürün eşleşmesi için beklenen ürünün EN YÜKSEK olasılığı alınır.
    /// Bütün fotoğraflar kapsam dışıysa öneri verilmez.
    /// </summary>
    public static ReturnSuggestion Suggest(Func<byte[], VisionAnalysis> analyze, string classKey, IReadOnlyList<byte[]> photos)
    {
        if (classKey == "")
            return new("model_yok", null, null, null, null, "", ["Bu ürün görsel modelin kapsamında değil; fotoğraflar yalnızca insan incelemesi içindir."], []);
        var per = photos.Select(analyze).ToList();
        var inScope = per.Where(a => a.ModelOk && !a.OutOfScope).ToList();
        object[] perPhoto = per.Select((a, i) => (object)new
        {
            n = i + 1, ok = a.ModelOk, outOfScope = a.OutOfScope, reasons = a.OodReasons, label = a.Label, confidence = a.Confidence,
            rotProbability = a.RotProbability, expectedProductP = a.Products.FirstOrDefault(p => p.Product == classKey)?.P ?? 0, a.Temperature,
            shadow = a.Shadow,
        }).ToArray();
        string version = per.FirstOrDefault(a => a.ModelOk)?.ModelVersion ?? "";
        if (inScope.Count == 0)
            return new("kapsam_disi", null, null, null, null, version,
                ["Fotoğraflar modelin güvenle değerlendirebileceği türde değil: " + string.Join("; ", per.SelectMany(a => a.ModelOk ? a.OodReasons : [a.Message]).Distinct())], perPhoto);
        double rot = inScope.Max(a => a.Products.FirstOrDefault(p => p.Product == classKey)?.RotP ?? a.RotProbability);
        double prodP = inScope.Max(a => a.Products.FirstOrDefault(p => p.Product == classKey)?.P ?? 0);
        var topOther = inScope.SelectMany(a => a.Products.Where(p => p.Product != classKey))
            .OrderByDescending(p => p.P).FirstOrDefault();
        string? detectedProduct = topOther != null && topOther.P >= 0.5 ? topOther.Product : null;
        double? detectedProb = topOther != null && topOther.P >= 0.5 ? Math.Round(topOther.P, 4) : null;
        bool match = prodP >= 0.5, damaged = rot >= 0.5;
        string tr = ProduceNames.Turkish(classKey);
        var reasons = new List<string>
        {
            match ? $"Fotoğraftaki ürün sipariş edilen ürünle uyumlu ({tr}, %{prodP * 100:0})."
                : detectedProduct != null
                    ? $"Fotoğrafta sipariş edilen ürün ({tr}) yerine farklı ürün ({ProduceNames.Turkish(detectedProduct)}, %{detectedProb * 100:0}) görülüyor."
                    : $"Fotoğrafta sipariş edilen ürün ({tr}) güvenle görülmüyor (%{prodP * 100:0}).",
            damaged ? $"Bozulma olasılığı %{rot * 100:0} (en yüksek fotoğraf)." : $"Bozulma görünmüyor: en yüksek bozulma olasılığı %{rot * 100:0}.",
        };
        if (inScope.Count < per.Count) reasons.Add($"{per.Count - inScope.Count} fotoğraf kapsam dışı sayıldı ve birleştirmeye katılmadı.");
        return new("oneri", damaged && match, match, Math.Round(rot, 4), Math.Round(prodP, 4), version, [.. reasons], perPhoto, detectedProduct, detectedProb);
    }

    // ---------- Talep ----------
    public sealed record CreateInput(long Store, long CustomerId, long OrderId, long LineId, int Quantity, string Reason, string Description,
        IReadOnlyList<byte[]> Photos, string Source, string TicketId);

    public static async Task<long> CreateAsync(StoreDb db, CreateInput input, IWooOrderSource orders, Func<byte[], VisionAnalysis> analyze, IFileStore files,
        int returnDays, DateTimeOffset now, CancellationToken ct = default)
    {
        WooReturnAlerts.EnsureSchema(db);
        if (!Reasons.Contains(input.Reason)) throw new StoreError(400, "İade nedeni seçin.");
        if (input.Photos.Count is < 1 or > MaxPhotos) throw new StoreError(400, "1–3 fotoğraf yükleyin.");
        string description = input.Description.Trim();
        if (description.Length > 1000) throw new StoreError(400, "Açıklama en fazla 1000 karakter olabilir.");
        var clean = input.Photos.Select(SanitizePhoto).ToList();
        // Sahiplik sunucuda WooCommerce'ten doğrulanır; formdaki sipariş numarasına güvenilmez (başkasının siparişi 404).
        var order = await orders.GetOrderDetailAsync(input.CustomerId, input.OrderId, ct);
        if (order.CustomerId != input.CustomerId) throw new StoreError(404, "Sipariş bulunamadı.");
        if (order.Status != "completed") throw new StoreError(409, "İade talebi yalnızca teslim edilmiş (tamamlanmış) siparişler için açılabilir.");
        if (!DateTimeOffset.TryParse(order.CompletedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var completed)
            || completed.AddDays(returnDays) < now)
            throw new StoreError(409, $"İade süresi ({returnDays} gün) dolmuş.");
        var line = order.Lines.FirstOrDefault(l => l.Id == input.LineId) ?? throw new StoreError(404, "Sipariş kalemi bulunamadı.");
        int quantity = input.Quantity == 0 ? line.Quantity : input.Quantity; // 0: kalemin tamamı (biri çürükse hepsi iade)
        if (quantity < 1 || quantity > line.Quantity) throw new StoreError(400, $"Miktar 1–{line.Quantity} arasında olmalı.");
        if (db.Number("SELECT count(*) FROM hn.woo_returns WHERE store_id=$p0 AND order_id=$p1 AND line_id=$p2 AND status IN ('inceleniyor','onaylandi','iade_edildi')",
                input.Store, input.OrderId, input.LineId) > 0)
            throw new StoreError(409, "Bu ürün için zaten iade talebi açılmış veya iadesi tamamlanmış.");
        string classKey = ConfirmedClass(db, input.Store, line.ProductId);
        var suggestion = Suggest(analyze, classKey, clean);
        db.Execute("""
            INSERT INTO hn.woo_returns(store_id,customer_id,order_id,order_number,line_id,product_id,product_name,quantity,line_total_kurus,reason,description,
                photo_count,class_key,suggestion_json,suggestion_status,suggestion_damaged,model_version,source,ticket_id,completed_at)
            VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8,$p9,$p10,$p11,$p12,$p13,$p14,$p15,$p16,$p17,$p18,$p19)
            """, input.Store, input.CustomerId, input.OrderId, order.Number, line.Id, line.ProductId, line.Name, quantity,
            line.Quantity > 0 ? line.TotalKurus * quantity / line.Quantity : line.TotalKurus, input.Reason, PiiMasker.Mask(description),
            clean.Count, classKey, JsonSerializer.Serialize(suggestion), suggestion.Status, suggestion.Damaged is { } d ? (d ? 1 : 0) : null,
            suggestion.ModelVersion, input.Source, input.TicketId, order.CompletedAt);
        long id = db.Number("SELECT last_insert_rowid()");
        for (int i = 0; i < clean.Count; i++) await files.SaveAsync(input.Store, Category, PhotoName(id, i + 1), clean[i], ct);
        AuditLog.Write(db, input.Store, "customer", "woo:" + input.CustomerId, "woo_return_create", "order:" + input.OrderId, "ok",
            $"kalem {line.Id}, {clean.Count} fotoğraf, öneri {suggestion.Status}");
        // Prompt 04: kötüye kullanım uyarıları (yalnızca bilgi; talebin durumu değişmez). Hata talebi engellemez.
        try { await WooReturnAlerts.AnalyzeAsync(db, input.Store, id, clean, orders, now, ct); }
        catch (Exception e) when (e is not OperationCanceledException) { AuditLog.Write(db, input.Store, "system", "", "woo_return_alerts", "return:" + id, "error", e.GetType().Name); }
        return id;
    }

    public static string PhotoName(long id, int n) => $"{id}-{n}.jpg";

    /// <summary>Sahip kararı. Onayda siparişe not düşülür (isterse müşteriye e-posta); para iadesi yapılmaz.</summary>
    public static async Task DecideAsync(StoreDb db, long store, long id, bool approve, string reason, bool notifyCustomer, string actor,
        IWooOrderSource orders, CancellationToken ct = default)
    {
        EnsureSchema(db);
        var rows = db.Rows("SELECT order_id, product_name, status, suggestion_status, suggestion_damaged, class_key FROM hn.woo_returns WHERE id=$p0 AND store_id=$p1", id, store);
        if (rows.Count == 0) throw new StoreError(404, "İade talebi bulunamadı.");
        var r = rows[0];
        if (Convert.ToString(r["status"]) != "inceleniyor") throw new StoreError(409, "Bu talep zaten sonuçlandırılmış.");
        reason = reason.Trim();
        if (!approve && reason.Length < 3) throw new StoreError(400, "Ret gerekçesi zorunludur; müşteriye gösterilir.");
        if (reason.Length > 500) throw new StoreError(400, "Gerekçe en fazla 500 karakter olabilir.");
        long orderId = Convert.ToInt64(r["order_id"]);
        string product = Convert.ToString(r["product_name"])!;
        string note = approve
            ? $"HelpNest: {product} için iade talebi mağaza tarafından onaylandı. Para iadesi WooCommerce iade ekranından ayrıca yapılır."
            : $"HelpNest: {product} için iade talebi reddedildi. Gerekçe: {reason}";
        await orders.AddOrderNoteAsync(orderId, note, notifyCustomer, ct);
        db.Execute("UPDATE hn.woo_returns SET status=$p2, decision_reason=$p3, decided_by=$p4, decided_at=datetime('now') WHERE id=$p0 AND store_id=$p1",
            id, store, approve ? "onaylandi" : "reddedildi", reason, actor);
        // Etiket: sahibin kararı, model önerisiyle birlikte aktif öğrenme kuyruğuna (demo iadelerinden ayrılsın diye eksi kimlikle).
        VisionMlOps.EnsureSchema(db);
        if (Convert.ToString(r["suggestion_status"]) == "oneri")
            db.Execute("INSERT OR IGNORE INTO vision_label_queue(iade_id,reason,model_label,model_confidence,label,labeled_at) VALUES($p0,$p1,$p2,$p3,$p4,datetime('now'))",
                -id, "woo_owner_decision", (Convert.ToInt64(r["suggestion_damaged"] ?? 0L) == 1 ? "rotten" : "fresh") + Convert.ToString(r["class_key"]), 0.0,
                approve ? "rotten" + Convert.ToString(r["class_key"]) : null);
        AuditLog.Write(db, store, "owner", actor, approve ? "woo_return_approve" : "woo_return_reject", "return:" + id, "ok");
    }

    /// <summary>Otomatik kararı veren (decided_by). Sahip kararlarından ayrılır: uyuşma oranına ve etiket kuyruğuna girmez.</summary>
    public const string AutoActor = "ai";
    static readonly string[] AutoReasons = ["curuk", "ezik"];

    /// <summary>
    /// Para iadesinden önceki denetim: müşteri mağazanın kendi ürün görselini yüklediyse ya da model bu ürünün (sağlam) mağaza görselini de
    /// bozuk görüyorsa modelin kararına güvenilmez. Dönen metin insana bırakma nedenidir; sorun yoksa (ya da ürünün görseli yoksa) null.
    /// </summary>
    static async Task<string?> CatalogImageDoubtAsync(StoreDb db, long store, long id, IWooOrderSource orders, Func<byte[], VisionAnalysis> analyze, CancellationToken ct)
    {
        var r = db.Rows("SELECT product_id, class_key FROM hn.woo_returns WHERE id=$p0 AND store_id=$p1", id, store)[0];
        try
        {
            if (await orders.ProductImageAsync(Convert.ToInt64(r["product_id"]), ct) is not { } image) return null;
            var catalog = PhotoHash.Compute(image);
            if (db.Rows("SELECT phash FROM hn.woo_return_photo_hashes WHERE store_id=$p0 AND return_id=$p1", store, id)
                .Any(h => PhotoHash.Distance(catalog, unchecked((ulong)Convert.ToInt64(h["phash"]))) <= WooReturnAlerts.MaxHamming))
                return "fotoğraf mağazanın ürün görseliyle aynı";
            return Suggest(analyze, Convert.ToString(r["class_key"])!, [image]) is { Status: "oneri", RotProbability: >= 0.5 }
                ? "model bu ürünün mağaza görselini de bozuk görüyor" : null;
        }
        catch (Exception e) when (e is StoreError or HttpRequestException or SixLabors.ImageSharp.ImageFormatException || e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            return "ürün görseli okunamadı";
        }
    }

    /// <summary>HELPNEST_RETURN_AUTO_APPROVE=off otomatik onayı kapatır; her talep sahibin incelemesine düşer.</summary>
    public static bool AutoApproveEnabled => !string.Equals(Environment.GetEnvironmentVariable("HELPNEST_RETURN_AUTO_APPROVE"), "off", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Model ürünü eşleştirip mağazanın güven eşiğinin üstünde bozulma gördüyse çürük/ezik talebini onaylar ve siparişi işaretler. Fotoğraf başka bir siparişin iadesinde
    /// kullanılmışsa onaylamaz. Dönen değer talebin son durumudur. WooCommerce'e ulaşılamazsa onay kalır, para iadesini sahip yapar.
    /// </summary>
    public static async Task<string> TryAutoApproveAsync(StoreDb db, long store, long id, IWooOrderSource orders, CancellationToken ct = default,
        Func<byte[], VisionAnalysis>? analyze = null)
    {
        WooReturnAlerts.EnsureSchema(db);
        string Status() => db.Text("SELECT status FROM hn.woo_returns WHERE id=$p0 AND store_id=$p1", id, store);
        var rows = db.Rows("SELECT order_id, line_id, quantity, product_name, class_key, reason, suggestion_status, suggestion_damaged, suggestion_json FROM hn.woo_returns WHERE id=$p0 AND store_id=$p1", id, store);
        if (rows.Count == 0) throw new StoreError(404, "İade talebi bulunamadı.");
        var r = rows[0];
        var s = JsonSerializer.Deserialize<ReturnSuggestion>(Convert.ToString(r["suggestion_json"])!);
        string classKey = Convert.ToString(r["class_key"]) ?? "";
        double threshold = CommerceTools.Policy(db, store).Threshold;
        // Müşteri farklı bir ürünün fotoğrafını yüklediyse ve model bunu güven eşiğinin üzerinde algıladıysa talep onaylanmaz; nedeni kısaca kaydedilir.
        if (Convert.ToString(r["suggestion_status"]) == "oneri" && s is { ProductMatch: false, DetectedProduct: { Length: > 0 } other }
            && other != classKey && (s.DetectedProbability ?? 0) >= threshold && AutoReasons.Contains(Convert.ToString(r["reason"])))
        {
            string expectedTr = classKey != "" ? ProduceNames.Turkish(classKey) : Convert.ToString(r["product_name"]) ?? "sipariş edilen ürün";
            string detectedTr = ProduceNames.Turkish(other);
            string rejectReason = $"Beklenen ürün: {expectedTr}, fotoğrafta algılanan ürün: {detectedTr} (%{(s.DetectedProbability ?? 0) * 100:0}). Ürünler uyuşmadığı için iade onaylanmadı.";
            if (db.Execute("UPDATE hn.woo_returns SET status='reddedildi', decision_reason=$p2, decided_by=$p3, decided_at=datetime('now') WHERE id=$p0 AND store_id=$p1 AND status='inceleniyor'",
                    id, store, rejectReason, AutoActor) > 0)
            {
                AuditLog.Write(db, store, "system", AutoActor, "woo_return_reject", "return:" + id, "ok", $"farklı ürün: {other} ({s.DetectedProbability}), beklenen: {classKey}");
                try { await orders.AddOrderNoteAsync(Convert.ToInt64(r["order_id"]), $"HelpNest: {r["product_name"]} iade talebi reddedildi ({rejectReason})", false, ct); }
                catch (Exception e) when (e is StoreError or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { }
            }
            return Status();
        }
        if (Convert.ToString(r["suggestion_status"]) != "oneri" || Convert.ToInt64(r["suggestion_damaged"] ?? 0L) != 1 || s?.ProductMatch != true
            || !AutoReasons.Contains(Convert.ToString(r["reason"]))) return Status();
        // Mağazanın "otomatik onay güven eşiği" (panel → Ticaret kuralları, varsayılan %80): bozulma olasılığı bunun altındaysa karar sahibindir.
        if ((s.RotProbability ?? 0) < threshold) return Status();
        // Uyarı incelemesi tamamlanmadıysa (özet yok) fotoğraf tekrarı bilinemez: insana bırakılır.
        if (db.Number("SELECT count(*) FROM hn.woo_return_photo_hashes WHERE store_id=$p0 AND return_id=$p1", store, id) == 0
            || db.Number("SELECT count(*) FROM hn.woo_return_alerts WHERE store_id=$p0 AND return_id=$p1 AND kind='foto_tekrari'", store, id) > 0) return Status();
        if (analyze != null && await CatalogImageDoubtAsync(db, store, id, orders, analyze, ct) is { } doubt)
        {
            AuditLog.Write(db, store, "system", AutoActor, "woo_return_approve", "return:" + id, "denied", doubt);
            return Status();
        }
        if (db.Execute("UPDATE hn.woo_returns SET status='onaylandi', decided_by=$p2, decided_at=datetime('now') WHERE id=$p0 AND store_id=$p1 AND status='inceleniyor'",
                id, store, AutoActor) == 0) return Status();
        AuditLog.Write(db, store, "system", AutoActor, "woo_return_approve", "return:" + id, "ok", $"bozulma {s.RotProbability}, ürün {s.ProductProbability}, model {s.ModelVersion}");
        long orderId = Convert.ToInt64(r["order_id"]);
        try
        {
            await orders.AddOrderNoteAsync(orderId, $"HelpNest: {r["product_name"]} için iade talebini yapay zekâ onayladı (bozulma olasılığı %{s.RotProbability * 100:0}).", false, ct);
            await orders.MarkAutoApprovedAsync(orderId, id, Convert.ToInt64(r["line_id"]), Convert.ToInt32(r["quantity"]), ct);
        }
        catch (Exception e) when (e is StoreError or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            AuditLog.Write(db, store, "system", AutoActor, "woo_return_auto_mark", "return:" + id, "error", e.GetType().Name);
        }
        return Status();
    }

    /// <summary>Fotoğraf kalitesi ya da farklı ürün reddi varsa müşteriye kısa nedeni eklenir, yoksa durum aynen döner.</summary>
    public static string WithQuality(StoreDb db, long store, long id, string status)
    {
        if (status == "reddedildi")
        {
            string why = db.Text("SELECT coalesce(decision_reason,'') FROM hn.woo_returns WHERE id=$p0 AND store_id=$p1", id, store).Trim();
            return why == "" ? status : "reddedildi:" + why;
        }
        if (status != "inceleniyor") return status;
        var r = db.Rows("SELECT suggestion_status, suggestion_json FROM hn.woo_returns WHERE id=$p0 AND store_id=$p1", id, store);
        if (r.Count == 0 || Convert.ToString(r[0]["suggestion_status"]) != "kapsam_disi") return status;
        var s = JsonSerializer.Deserialize<ReturnSuggestion>(Convert.ToString(r[0]["suggestion_json"])!);
        string qwhy = s?.Reasons.FirstOrDefault() is { } t && t.Contains(':') ? t[(t.IndexOf(':') + 1)..].Replace(".;", ";").Trim().TrimEnd('.') : "";
        return qwhy == "" ? status : "kalite:" + qwhy.ToLowerInvariant();
    }

    /// <summary>Talep açılınca müşteriye gösterilen sonuç.</summary>
    public static string CustomerMessage(string status) => status switch
    {
        _ when status.StartsWith("reddedildi:") => "İade talebiniz otomatik olarak reddedildi. " + status["reddedildi:".Length..],
        "reddedildi" => "İade talebiniz onaylanmadı.",
        _ when status.StartsWith("kalite:") => "İade talebiniz alındı, ancak fotoğraf yapay zekânın değerlendirmesi için yeterince net değil ("
            + status["kalite:".Length..] + "). Mağaza fotoğrafları inceleyip size dönecek.",
        "iade_edildi" => "Yapay zekâ onayladı: iade tutarı bakiyenize geri yüklendi.",
        "onaylandi" => "Yapay zekâ onayladı: iade talebiniz kabul edildi. İade tutarı bakiyenize geri yüklendi.",
        _ => "İade talebiniz alındı. Mağaza fotoğrafları inceleyip size dönecek.",
    };

    /// <summary>WooCommerce'te iade kaydı oluşunca (eklenti kancası ya da webhook) onaylı talepler "iade edildi" olur.</summary>
    public static int MarkRefunded(StoreDb db, long store, long orderId)
    {
        EnsureSchema(db);
        int n = db.Execute("UPDATE hn.woo_returns SET status='iade_edildi', refunded_at=datetime('now') WHERE store_id=$p0 AND order_id=$p1 AND status='onaylandi'", store, orderId);
        if (n > 0) AuditLog.Write(db, store, "system", "woocommerce", "woo_return_refunded", "order:" + orderId, "ok", $"{n} talep");
        return n;
    }

    /// <summary>Son N günde öneri verilmiş ve karara bağlanmış taleplerde model önerisi ile sahip kararının uyuşma oranı.</summary>
    public static object Agreement(StoreDb db, long store, int days = 30)
    {
        EnsureSchema(db);
        var rows = db.Rows("""
            SELECT suggestion_damaged d, status s FROM hn.woo_returns
            WHERE store_id=$p0 AND suggestion_status='oneri' AND decided_by<>'ai' AND status IN ('onaylandi','reddedildi','iade_edildi') AND decided_at >= datetime('now', $p1)
            """, store, $"-{days} days");
        int n = rows.Count, agree = rows.Count(r => (Convert.ToInt64(r["d"] ?? 0L) == 1) == (Convert.ToString(r["s"]) != "reddedildi"));
        long noModel = db.Number("SELECT count(*) FROM hn.woo_returns WHERE store_id=$p0 AND suggestion_status<>'oneri' AND decided_at >= datetime('now', $p1)", store, $"-{days} days");
        return new { days, decided = n, agree, rate = n == 0 ? (double?)null : Math.Round((double)agree / n, 3), withoutSuggestion = noModel };
    }

    public static List<Dictionary<string, object?>> ListForOwner(StoreDb db, long store)
    {
        WooReturnAlerts.EnsureSchema(db);
        return db.Rows("""
            SELECT id, customer_id customerId, order_id orderId, order_number orderNumber, product_name productName, quantity, line_total_kurus lineTotalKurus,
                   reason, status, suggestion_status suggestionStatus, suggestion_json suggestion, photo_count photoCount, created_at createdAt, decided_at decidedAt, (decided_by='ai') autoApproved,
                   (SELECT count(*) FROM hn.woo_return_alerts a WHERE a.return_id=woo_returns.id) alertCount
            FROM hn.woo_returns WHERE store_id=$p0
            ORDER BY CASE status WHEN 'inceleniyor' THEN 0 WHEN 'onaylandi' THEN 1 ELSE 2 END, id DESC LIMIT 200
            """, store);
    }

    public static List<Dictionary<string, object?>> ListForCustomer(StoreDb db, long store, long customerId)
    {
        EnsureSchema(db);
        return db.Rows("""
            SELECT id, order_number orderNumber, product_name productName, quantity, reason, status,
                   CASE WHEN status='reddedildi' THEN decision_reason ELSE '' END decisionReason, created_at createdAt, (decided_by='ai') autoApproved
            FROM hn.woo_returns WHERE store_id=$p0 AND customer_id=$p1 ORDER BY id DESC LIMIT 50
            """, store, customerId);
    }

    /// <summary>Saklama: sonuçlanmış talebin fotoğrafları karar tarihinden N gün sonra silinir; talep kaydı kalır.</summary>
    public static int DeleteExpiredPhotos(StoreDb db, IFileStore files, int days, DateTime nowUtc)
    {
        EnsureSchema(db);
        string cut = nowUtc.AddDays(-days).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var rows = db.Rows("""
            SELECT id, store_id, photo_count FROM hn.woo_returns
            WHERE photos_deleted_at IS NULL AND photo_count > 0 AND status IN ('reddedildi','iade_edildi','onaylandi') AND coalesce(refunded_at, decided_at) < $p0
            """, cut);
        foreach (var r in rows)
        {
            long id = Convert.ToInt64(r["id"]), store = Convert.ToInt64(r["store_id"]);
            for (int n = 1; n <= Convert.ToInt32(r["photo_count"]); n++)
                try { files.Delete(store, Category, PhotoName(id, n)); } catch (IOException) { }
            db.Execute("UPDATE hn.woo_returns SET photos_deleted_at=datetime('now') WHERE id=$p0", id);
            WooReturnAlerts.DeleteHashes(db, id); // özetler de fotoğraflarla birlikte silinir (KVKK)
        }
        return rows.Count;
    }
}
