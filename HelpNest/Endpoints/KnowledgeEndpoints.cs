using System.Text.Json;

namespace HelpNestApp;

// Bilgi bankası: politikalar, SSS, PDF politika belgeleri, kural önerileri, önizleme ve indeks durumu.
sealed partial class HelpNestEndpoints
{
    void MapKnowledge()
    {
        app.MapPost("/api/policies/save", (JsonElement body, HttpRequest req) =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return Results.Unauthorized();
            if (!body.TryGetProperty("policies", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return Results.BadRequest(new { detail = "Geçersiz politika verisi." });

            using var db = OpenDb();
            var st = GetStoreByOwner(db, auth.Value.UserId);
            if (st == null) return Results.NotFound();

            string now = NowStr();
            using (var delManual = db.CreateCommand())
            {
                delManual.CommandText = "DELETE FROM store_policy_chunks WHERE store_id=$s AND document_id=0";
                delManual.Parameters.AddWithValue("$s", st.Value.StoreId);
                delManual.ExecuteNonQuery();
            }

            int manualIdx = 0;
            foreach (var item in arr.EnumerateArray())
            {
                string key = StrProp(item, "key").Trim();
                string title = StrProp(item, "title").Trim();
                string text = StrProp(item, "policyText").Trim();
                if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(title) || string.IsNullOrEmpty(text))
                    continue;

                using (var cmd = db.CreateCommand())
                {
                    cmd.CommandText = """
                        INSERT INTO store_policies (store_id, policy_key, title, policy_text, updated_at)
                        VALUES ($s, $k, $t, $p, $u)
                        ON CONFLICT(store_id, policy_key)
                        DO UPDATE SET title=excluded.title, policy_text=excluded.policy_text, updated_at=excluded.updated_at
                        """;
                    cmd.Parameters.AddWithValue("$s", st.Value.StoreId);
                    cmd.Parameters.AddWithValue("$k", key);
                    cmd.Parameters.AddWithValue("$t", title);
                    cmd.Parameters.AddWithValue("$p", text);
                    cmd.Parameters.AddWithValue("$u", now);
                    cmd.ExecuteNonQuery();
                }

                // If store has no PDF chunks for this section, mirror manual policy edits into vector chunks
                using var chkChunk = db.CreateCommand();
                chkChunk.CommandText = "SELECT COUNT(*) FROM store_policy_chunks WHERE store_id=$s AND document_id>0 AND section_key=$k";
                chkChunk.Parameters.AddWithValue("$s", st.Value.StoreId);
                chkChunk.Parameters.AddWithValue("$k", key);
                if (Convert.ToInt32(chkChunk.ExecuteScalar()) == 0)
                {
                    using var insChunk = db.CreateCommand();
                    insChunk.CommandText = """
                        INSERT INTO store_policy_chunks
                        (store_id, document_id, chunk_index, page_number, section_key, section_title, chunk_text, vector_json, created_at)
                        VALUES ($s, 0, $idx, 1, $k, $t, $p, '{}', $cr)
                        """;
                    insChunk.Parameters.AddWithValue("$s", st.Value.StoreId);
                    insChunk.Parameters.AddWithValue("$idx", manualIdx++);
                    insChunk.Parameters.AddWithValue("$k", key);
                    insChunk.Parameters.AddWithValue("$t", title);
                    insChunk.Parameters.AddWithValue("$p", text);
                    insChunk.Parameters.AddWithValue("$cr", now);
                    insChunk.ExecuteNonQuery();
                }
            }

            PdfKnowledgeService.RebuildStoreChunkVectors(db, st.Value.StoreId);
            var trained = TrainAndPersistStoreModel(db, st.Value.StoreId, st.Value.StoreName);
            return Results.Ok(new
            {
                ok = true,
                trainedAt = trained.TrainedAt,
                sampleCount = trained.SampleCount,
                vocabularySize = trained.VocabularySize,
                epochs = trained.Epochs,
                finalLoss = trained.FinalLoss,
                trainAccuracy = trained.TrainAccuracy,
                durationMs = trained.DurationMs
            });
        });

        app.MapPost("/api/faqs", (JsonElement body, HttpRequest req) =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return Results.Unauthorized();

            string question = StrProp(body, "question").Trim();
            string answer = StrProp(body, "answer").Trim();
            if (question.Length < 4 || answer.Length < 4)
                return Results.BadRequest(new { detail = "Soru ve cevap en az 4 karakter olmalıdır." });

            using var db = OpenDb();
            var st = GetStoreByOwner(db, auth.Value.UserId);
            if (st == null) return Results.NotFound();

            using var cmd = db.CreateCommand();
            if (body.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number && idEl.GetInt64() > 0)
            {
                cmd.CommandText = "UPDATE store_faqs SET question=$q, answer=$a WHERE id=$id AND store_id=$s";
                cmd.Parameters.AddWithValue("$id", idEl.GetInt64());
                cmd.Parameters.AddWithValue("$q", question);
                cmd.Parameters.AddWithValue("$a", answer);
                cmd.Parameters.AddWithValue("$s", st.Value.StoreId);
                cmd.ExecuteNonQuery();
            }
            else
            {
                cmd.CommandText = "INSERT INTO store_faqs (store_id, question, answer, sort_order) VALUES ($s, $q, $a, 99)";
                cmd.Parameters.AddWithValue("$s", st.Value.StoreId);
                cmd.Parameters.AddWithValue("$q", question);
                cmd.Parameters.AddWithValue("$a", answer);
                cmd.ExecuteNonQuery();
            }

            TrainAndPersistStoreModel(db, st.Value.StoreId, st.Value.StoreName);
            return Results.Ok(new { ok = true });
        });

        app.MapDelete("/api/faqs/{faqId:long}", (long faqId, HttpRequest req) =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return Results.Unauthorized();

            using var db = OpenDb();
            var st = GetStoreByOwner(db, auth.Value.UserId);
            if (st == null) return Results.NotFound();

            using var cmd = db.CreateCommand();
            cmd.CommandText = "DELETE FROM store_faqs WHERE id=$id AND store_id=$s";
            cmd.Parameters.AddWithValue("$id", faqId);
            cmd.Parameters.AddWithValue("$s", st.Value.StoreId);
            if (cmd.ExecuteNonQuery() == 0)
                return Results.NotFound(new { detail = "SSS kaydı bulunamadı." });

            TrainAndPersistStoreModel(db, st.Value.StoreId, st.Value.StoreName);
            return Results.Ok(new { ok = true });
        });

        // Bilgi bankası önizleme ("yayımlamadan önce dene"): ilk 3 aday cümle, skorlar, cevaplanabilirlik ve asistanın cevabı.
        // draftText verilirse yayımlanmış belge yerine yalnızca taslak üzerinde çalışır; hiçbir şey kaydedilmez, müşteriye etkisi yoktur.
        app.MapPost("/api/knowledge/preview", (JsonElement body, HttpRequest req) =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return Results.Unauthorized();
            string question = StrProp(body, "question").Trim();
            string draft = StrProp(body, "draftText");
            if (question.Length is 0 or > 500) return Results.BadRequest(new { detail = "Soru 1–500 karakter olmalıdır." });
            if (draft.Length > 200_000) return Results.BadRequest(new { detail = "Taslak metin çok uzun." });
            using var db = OpenDb();
            var st = GetStoreByOwner(db, auth.Value.UserId);
            if (st == null) return Results.NotFound();
            var ans = AnswerabilityModel.TryLoad(projectRoot, out var ansStatus);
            var index = draft.Length > 0 ? KnowledgeService.DraftIndex(draft, projectRoot, ans) : KnowledgeService.Index(db, st.Value.StoreId, projectRoot, ans);
            var result = KnowledgeService.Answer(index, ans, question, KnowledgeService.Mode.Strict);
            return Results.Ok(new
            {
                source = draft.Length > 0 ? "draft" : "published",
                embedding = index?.UsesEmbedding ?? false,
                answerabilityModel = ansStatus,
                candidates = result.Candidates.Select(c => new { text = c.Sentence.Text, section = c.Sentence.Section, page = c.Sentence.Page, bm25 = c.Bm25, cosine = c.Cosine, score = c.Fused, rank = c.Rank }),
                probability = result.Probability,
                threshold = result.Threshold,
                answered = result.Answered,
                answer = result.Answered ? result.Text : "Bu sorunun cevabını belgede bulamadım; müşteriye temsilciye aktarım önerilir.",
                reason = result.Reason,
            });
        });

        // Bilgi bankası arama indeksi durumu (arka plan işi): panel PDF yüklendikten sonra "İndeksleniyor…" gösterir.
        app.MapGet("/api/knowledge/index-status", (HttpRequest req) =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return Results.Unauthorized();
            using var db = OpenDb();
            var st = GetStoreByOwner(db, auth.Value.UserId);
            return st == null ? Results.NotFound() : Results.Ok(KnowledgeService.IndexStatus(st.Value.StoreId));
        });

        // ================= PDF POLICY KNOWLEDGE BASE ENDPOINTS =================
        app.MapGet("/api/policies/sample-pdf", (string? store) =>
        {
            string label = string.IsNullOrWhiteSpace(store) ? "Örnek Mağaza" : store.Trim();
            byte[] bytes = PdfKnowledgeService.BuildSamplePolicyPdf(label);
            return Results.File(bytes, "application/pdf", "ornek_magaza_politikalari.pdf");
        });

        app.MapGet("/api/policies/documents", (HttpRequest req) =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return Results.Unauthorized();
            using var db = OpenDb();
            var st = GetStoreByOwner(db, auth.Value.UserId);
            if (st == null) return Results.NotFound();
            return Results.Ok(new
            {
                chunkCount = PdfKnowledgeService.CountStoreChunks(db, st.Value.StoreId),
                documents = PdfKnowledgeService.ListStoreDocuments(db, st.Value.StoreId)
            });
        });

        app.MapPost("/api/policies/pdf", async (HttpRequest req) =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return Results.Unauthorized();
            using var db = OpenDb();
            var st = GetStoreByOwner(db, auth.Value.UserId);
            if (st == null) return Results.NotFound();

            var form = await req.ReadFormAsync();
            var file = form.Files.GetFile("file") ?? form.Files.GetFile("policyPdf");
            if (file == null || file.Length == 0 || file.Length > 10 * 1024 * 1024)
                throw new StoreError(400, "En fazla 10 MB boyutunda geçerli bir PDF yükleyin.");

            bool replaceExisting = string.Equals(form["replace"].ToString(), "true", StringComparison.OrdinalIgnoreCase);

            using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer);
            var indexed = PdfKnowledgeService.IndexPdfForStore(
                db,
                st.Value.StoreId,
                file.FileName,
                buffer.ToArray(),
                NowStr(),
                replaceExistingStoreKnowledge: replaceExisting
            );

            // İlk PDF işlendiğinde entegrasyon anahtarını etkinleştir; kayıt aşamasında bağlantı kurulamaz.
            using (var activate = db.CreateCommand())
            {
                activate.CommandText = "UPDATE stores SET widget_key=$key WHERE id=$id AND widget_key LIKE 'PENDING-%'";
                activate.Parameters.AddWithValue("$key", GenerateWidgetKey());
                activate.Parameters.AddWithValue("$id", st.Value.StoreId);
                activate.ExecuteNonQuery();
            }

            long proposalId = await PolicyRuleProposalService.CreateAsync(db, st.Value.StoreId, indexed, llmProvider, req.HttpContext.RequestAborted);
            var trained = TrainAndPersistStoreModel(db, st.Value.StoreId, st.Value.StoreName);

            return Results.Ok(new
            {
                ok = true,
                documentId = indexed.DocumentId,
                fileName = indexed.FileName,
                pageCount = indexed.PageCount,
                chunkCount = indexed.ChunkCount,
                characters = indexed.TotalCharacters,
                extractedRules = indexed.ExtractedRules,
                proposalId,
                trainAccuracy = trained.TrainAccuracy,
                detail = $"PDF ayrıştırıldı ({indexed.PageCount} sayfa, {indexed.ChunkCount} bilgi parçası) ve mağaza vektör bilgi tabanına aktarıldı."
            });
        }).DisableAntiforgery();

        app.MapGet("/api/policies/proposals", (HttpRequest req) =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return Results.Unauthorized();
            using var db = OpenDb();
            var store = GetStoreByOwner(db, auth.Value.UserId);
            return store == null ? Results.NotFound() : Results.Ok(PolicyRuleProposalService.List(db, store.Value.StoreId));
        });

        app.MapPost("/api/policies/proposals/{id:long}/approve", (long id, JsonElement body, HttpRequest req) =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return Results.Unauthorized();
            using var db = OpenDb();
            var store = GetStoreByOwner(db, auth.Value.UserId);
            if (store == null) return Results.NotFound();
            var proposal = PolicyRuleProposalService.Get(db, store.Value.StoreId, id);
            if (proposal == null) return Results.NotFound();
            if (proposal.Value.Status != "PENDING") return Results.Conflict(new { detail = "Kural önerisi artık beklemede değil." });
            bool acceptConflicts = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("acceptConflicts", out var flag) && flag.ValueKind == JsonValueKind.True;
            if (proposal.Value.Uncertainty.Contains("çelişen", StringComparison.OrdinalIgnoreCase) && !acceptConflicts)
                return Results.Conflict(new { detail = "Çelişen kuralları inceleyin; kabul ediyorsanız acceptConflicts=true gönderin." });
            var rules = proposal.Value.Rules;
            // LLM güven eşiği kalibre edilmeden parasal iade kararına bağlanmaz.
            ApplyExtractedRulesToCommercePolicy(store.Value.StoreId,
                new ExtractedCommerceRules(rules.ReturnDays, rules.FreeShippingKurus, rules.ShippingKurus, null, rules.ReturnsEnabled));
            PolicyRuleProposalService.SetStatus(db, store.Value.StoreId, id, "PENDING", "APPROVED");
            return Results.Ok(new { ok = true, proposalId = id, status = "APPROVED", confidenceThresholdApplied = false });
        });

        app.MapPost("/api/policies/proposals/{id:long}/reject", (long id, HttpRequest req) =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return Results.Unauthorized();
            using var db = OpenDb();
            var store = GetStoreByOwner(db, auth.Value.UserId);
            if (store == null) return Results.NotFound();
            PolicyRuleProposalService.SetStatus(db, store.Value.StoreId, id, "PENDING", "REJECTED");
            return Results.Ok(new { ok = true, proposalId = id, status = "REJECTED" });
        });
    }
}
