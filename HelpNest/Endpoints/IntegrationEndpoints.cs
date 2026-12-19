namespace HelpNestApp;

// Mağaza vitrini, ticaret araçları ve WooCommerce/WordPress entegrasyon API'leri; katalog ön ısıtma.
sealed partial class HelpNestEndpoints
{
    void MapIntegrations()
    {
        StoreApi.Map(app, projectRoot, dbPath, req =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return null;
            using var db = OpenDb();
            return GetStoreByOwner(db, auth.Value.UserId)?.StoreId;
        }, llmProvider: llmProvider);

        // Eklenti seti Prompt 02: WordPress eklentisiyle tek tıkla bağlanma, imzalı site istekleri, vekil, SSO.
        SecretBox.ConfigureFromEnvironment(app.Environment.IsDevelopment(), Path.GetDirectoryName(Path.GetFullPath(dbPath))!);
        InsightsApi.Map(app, () => new StoreDb(ManavDbPath(), dbPath), projectRoot, req =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return null;
            using var db = OpenDb();
            var st = GetStoreByOwner(db, auth.Value.UserId);
            return st == null ? null : (auth.Value.UserId, st.Value.StoreId);
        }, store =>
        {
            var resolver = new StoreConnectorResolver(() => new StoreDb(ManavDbPath(), dbPath), dbPath);
            try { return resolver.GetConnectionInfo(store).ConnectorType == "woocommerce" ? resolver.Resolve(store) : null; } catch (StoreError) { return null; }
        });
        RecommendApi.Map(app, () => new StoreDb(ManavDbPath(), dbPath), projectRoot, Path.GetDirectoryName(Path.GetFullPath(ManavDbPath()))!, req =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return null;
            using var db = OpenDb();
            var st = GetStoreByOwner(db, auth.Value.UserId);
            return st == null ? null : (auth.Value.UserId, st.Value.StoreId);
        }, store =>
        {
            var resolver = new StoreConnectorResolver(() => new StoreDb(ManavDbPath(), dbPath), dbPath);
            try { return resolver.GetConnectionInfo(store).ConnectorType == "woocommerce" ? resolver.Resolve(store) : null; } catch (StoreError) { return null; }
        });
        // WordPress yönetim paneli: satış özeti, politika içeriği, SSS listesi, NestLM anahtarı, model özeti.
        AdminApi.Map(app, () => new StoreDb(ManavDbPath(), dbPath), OpenDb, projectRoot, req =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return null;
            using var db = OpenDb();
            var st = GetStoreByOwner(db, auth.Value.UserId);
            return st == null ? null : (auth.Value.UserId, st.Value.StoreId);
        }, store =>
        {
            var resolver = new StoreConnectorResolver(() => new StoreDb(ManavDbPath(), dbPath), dbPath);
            try { return resolver.GetConnectionInfo(store).ConnectorType == "woocommerce" ? resolver.Resolve(store) : null; } catch (StoreError) { return null; }
        });
        SiteKnowledgeApi.Map(app, () => new StoreDb(ManavDbPath(), dbPath), dbPath, projectRoot, app.Environment.IsDevelopment(), req =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return null;
            using var db = OpenDb();
            var st = GetStoreByOwner(db, auth.Value.UserId);
            return st == null ? null : (auth.Value.UserId, st.Value.StoreId);
        });
        SiteConnectApi.Map(app, () => new StoreDb(ManavDbPath(), dbPath), dbPath, req =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return null;
            using var db = OpenDb();
            var st = GetStoreByOwner(db, auth.Value.UserId);
            return st == null ? null : (auth.Value.UserId, st.Value.StoreId);
        });
        // Eklenti seti Prompt 03: WooCommerce fotoğraflı iade (öneri modeli, sahip kararı; para iadesi yok).
        var wooVision = new Lazy<VisionService>(() => new VisionService(projectRoot));
        WooReturnsApi.Map(app, () => new StoreDb(ManavDbPath(), dbPath), dbPath, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(ManavDbPath()))!, "uploads"), req =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return null;
            using var db = OpenDb();
            var st = GetStoreByOwner(db, auth.Value.UserId);
            return st == null ? null : (auth.Value.UserId, st.Value.StoreId);
        }, () => wooVision.Value, req =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return null;
            using var db = OpenDb();
            return Identity.MembershipOf(db, auth.Value.UserId)?.Role;
        });
        app.MapGet("/baglan/woocommerce", () => Results.File(Path.Combine(app.Environment.WebRootPath, "baglan.html"), "text/html; charset=utf-8"));

        // Prompt 11: hazır olma denetimi ve ML kayma raporu.
        OpsApi.Map(app, () => new StoreDb(ManavDbPath(), dbPath), projectRoot, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(ManavDbPath()))!, "uploads"), req =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return null;
            using var db = OpenDb();
            return GetStoreByOwner(db, auth.Value.UserId)?.StoreId;
        });

        // Prompt 10: WooCommerce müşteri bağlantısı, işlem seviyesi, denetim kaydı ve webhook.
        WooCustomerApi.Map(app, () => new StoreDb(ManavDbPath(), dbPath), dbPath, req =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return null;
            using var db = OpenDb();
            return GetStoreByOwner(db, auth.Value.UserId)?.StoreId;
        });

        // Sunucu açılışında bağlı WooCommerce mağazalarının ürün kataloğunu arka planda önbelleğe al (ilk sohbet yanıtını hızlandırır).
        app.Lifetime.ApplicationStarted.Register(() => _ = Task.Run(async () =>
        {
            try
            {
                var resolver = new StoreConnectorResolver(() => new StoreDb(ManavDbPath(), dbPath), dbPath);
                using var db = new StoreDb(ManavDbPath(), dbPath);
                if (db.Number("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='store_connections'") == 0) return;
                foreach (var row in db.Rows("SELECT store_id FROM store_connections WHERE connector_type='woocommerce'"))
                {
                    long sid = Convert.ToInt64(row["store_id"]);
                    if (resolver.Resolve(sid) is WooCommerceConnector woo)
                        await ShopAssistant.CatalogAsync(db, sid, woo, app.Lifetime.ApplicationStopping);
                }
            }
            catch { /* Ön ısıtma isteğe bağlıdır; mağaza kapalıysa ilk soruda denenir. */ }
        }));
    }
}
