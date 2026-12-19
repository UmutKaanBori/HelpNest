using System.Text.Json;

namespace HelpNestApp;

// Makine öğrenmesi: mağaza modeli eğitimi, model testi ve model sağlık ekranı.
sealed partial class HelpNestEndpoints
{
    void MapMl()
    {
        app.MapPost("/api/model/train", (HttpRequest req) =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return Results.Unauthorized();

            using var db = OpenDb();
            var st = GetStoreByOwner(db, auth.Value.UserId);
            if (st == null) return Results.NotFound();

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

        app.MapPost("/api/model/test", (JsonElement body, HttpRequest req) =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return Results.Unauthorized();
            string question = StrProp(body, "question").Trim();
            if (string.IsNullOrEmpty(question))
                return Results.BadRequest(new { detail = "Test sorusu girin." });

            using var db = OpenDb();
            var st = GetStoreByOwner(db, auth.Value.UserId);
            if (st == null) return Results.NotFound();

            var model = GetOrLoadStoreModel(db, st.Value.StoreId, st.Value.StoreName);
            var pred = PdfKnowledgeService.AnswerFromStoreKnowledge(db, st.Value.StoreId, st.Value.StoreName, model, question);
            return Results.Ok(new
            {
                escalate = pred.Escalate,
                reason = pred.Reason,
                categoryTitle = pred.CategoryTitle,
                answer = pred.Answer,
                confidence = pred.Confidence,
                explain = PolicyMlEngine.Explain(model, question)
            });
        });

        // Model sağlık ekranı: kayıt defterindeki her modelin özet doğrulaması.
        app.MapGet("/api/ml/health", (HttpRequest req) =>
        {
            if (RequireAuth(req) == null) return Results.Unauthorized();
            EmbeddingModel.TryLoad(projectRoot, out var emb);
            AnswerabilityModel.TryLoad(projectRoot, out var ans);
            IntentModel.TryLoad(projectRoot, out var intent);
            return Results.Ok(new { models = ModelRegistry.Health(projectRoot).ToList(), intent, embedding = emb, answerability = ans,
                retrievalFallback = emb.StartsWith("hazır") ? "hibrit (BM25 + embedding)" : "yalnızca BM25" });
        });
    }
}
