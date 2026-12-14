using System.Text.Json;

namespace HelpNestApp;

public sealed record AuthorizedFaceRecord(
    long Id,
    long StoreId,
    string AuthorizedName,
    string RoleTitle,
    int Samples,
    string CreatedAt
);
public sealed record PreparedAuthorizedFace(string Name, string Role, string Embedding, int Samples);

public sealed class FaceService(string root, string database) : IDisposable
{
    readonly VisionService vision = new(root);
    const double MatchThreshold = 0.55;

    StoreDb Open() => new(database, database);

    public void Initialize()
    {
        using var db = Open();
        db.Execute("""
            CREATE TABLE IF NOT EXISTS store_authorized_faces (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                store_id INTEGER NOT NULL,
                authorized_name TEXT NOT NULL,
                role_title TEXT NOT NULL DEFAULT '',
                embedding TEXT NOT NULL,
                samples INTEGER NOT NULL DEFAULT 1,
                created_at TEXT NOT NULL
            )
            """);
        db.Execute("CREATE TABLE IF NOT EXISTS face_embeddings(uid INTEGER PRIMARY KEY,embedding TEXT NOT NULL,samples INTEGER NOT NULL)");
        db.Execute("UPDATE users SET face_trained=0,face_samples=0,face_trained_at='' WHERE id NOT IN (SELECT uid FROM face_embeddings) AND id NOT IN (SELECT s.owner_id FROM stores s JOIN store_authorized_faces saf ON saf.store_id = s.id)");
    }

    public object EnrollAuthorizedFace(long storeId, long ownerUserId, string authorizedName, string roleTitle, IEnumerable<string> rawFrames)
    {
        var prepared = PrepareAuthorizedFace(authorizedName, roleTitle, rawFrames);
        var cleanName = prepared.Name;
        var now = DateTime.Now.ToString("yyyy-MM-dd HH:mm");

        using var db = Open();
        db.Begin();
        db.Execute(
            """
            INSERT INTO store_authorized_faces (store_id, authorized_name, role_title, embedding, samples, created_at)
            VALUES ($p0, $p1, $p2, $p3, $p4, $p5)
            """,
            storeId, cleanName, prepared.Role, prepared.Embedding, prepared.Samples, now
        );
        db.Execute(
            """
            UPDATE users
            SET face_trained=1,
                face_samples=(SELECT COALESCE(SUM(samples), 0) FROM store_authorized_faces WHERE store_id=$p0),
                face_trained_at=$p1
            WHERE id=$p2
            """,
            storeId, now, ownerUserId
        );
        db.Commit();

        return new
        {
            authorizedName = cleanName,
            roleTitle = prepared.Role,
            valid_faces = prepared.Samples,
            detail = $"{cleanName} için yüz kaydı eklendi."
        };
    }

    public PreparedAuthorizedFace PrepareAuthorizedFace(string authorizedName, string roleTitle, IEnumerable<string> rawFrames)
    {
        var cleanName = authorizedName.Trim();
        if (cleanName.Length < 2)
            throw new StoreError(400, "Yetkili kişi adı en az 2 karakter olmalıdır.");

        var framesList = ValidateFrames(rawFrames);
        var faces = framesList.Select(vision.Face).ToArray();
        var center = new float[faces[0].Length];

        foreach (var f in faces)
        {
            if (f.Length != center.Length || faces.Any(other => Cosine(f, other) < MatchThreshold))
                throw new StoreError(400, "Kareler aynı yüzle eşleşmiyor.");
            for (int i = 0; i < f.Length; i++)
                center[i] += f[i] / faces.Length;
        }

        return new(cleanName, roleTitle.Trim(), JsonSerializer.Serialize(center), faces.Length);
    }

    public object Enroll(long uid, JsonElement body)
    {
        using var db = Open();
        var storeRows = db.Rows("SELECT id, store_name FROM stores WHERE owner_id=$p0", uid);
        if (storeRows.Count == 0)
            throw new StoreError(404, "Mağaza bulunamadı.");

        long storeId = Convert.ToInt64(storeRows[0]["id"]);
        string fallbackName = CommerceTools.S(body, "authorizedName");
        if (string.IsNullOrWhiteSpace(fallbackName))
        {
            var uRows = db.Rows("SELECT full_name FROM users WHERE id=$p0", uid);
            fallbackName = uRows.Count > 0 ? (string)(uRows[0]["full_name"] ?? "Yetkili") : "Yetkili";
        }
        string roleTitle = CommerceTools.S(body, "roleTitle");
        var frames = Frames(body);

        return EnrollAuthorizedFace(storeId, uid, fallbackName, roleTitle, frames);
    }

    public List<AuthorizedFaceRecord> ListAuthorizedFaces(long storeId)
    {
        using var db = Open();
        var rows = db.Rows(
            "SELECT id, store_id, authorized_name, role_title, samples, created_at FROM store_authorized_faces WHERE store_id=$p0 ORDER BY id DESC",
            storeId
        );
        return rows.Select(r => new AuthorizedFaceRecord(
            Convert.ToInt64(r["id"]),
            Convert.ToInt64(r["store_id"]),
            (string)(r["authorized_name"] ?? ""),
            (string)(r["role_title"] ?? ""),
            Convert.ToInt32(r["samples"] ?? 1),
            (string)(r["created_at"] ?? "")
        )).ToList();
    }

    public void DeleteAuthorizedFace(long storeId, long ownerUserId, long faceId)
    {
        using var db = Open();
        db.Begin();
        db.Execute("DELETE FROM store_authorized_faces WHERE id=$p0 AND store_id=$p1", faceId, storeId);
        var rem = db.Rows("SELECT COUNT(*) AS cnt FROM store_authorized_faces WHERE store_id=$p0", storeId);
        int count = rem.Count > 0 ? Convert.ToInt32(rem[0]["cnt"]) : 0;
        if (count == 0)
        {
            db.Execute("UPDATE users SET face_trained=0, face_samples=0, face_trained_at='' WHERE id=$p0", ownerUserId);
        }
        db.Commit();
    }

    public (long UserId, string AuthorizedName, double Confidence) Verify(JsonElement body)
    {
        var identifier = CommerceTools.S(body, "username").Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(identifier))
            throw new StoreError(400, "Yüz doğrulaması için kullanıcı adı veya mağaza bilgisi girin.");

        var inputFaces = Frames(body).Select(vision.Face).ToArray();
        if (inputFaces.Any(face => inputFaces.Any(other => Cosine(face, other) < MatchThreshold)))
            throw new StoreError(400, "Doğrulama karelerinde aynı yüz net biçimde görünmelidir.");

        using var db = Open();
        var candidates = db.Rows(
            """
            SELECT f.id, f.store_id, f.authorized_name, f.embedding, u.id AS owner_id, s.store_name, u.username
            FROM store_authorized_faces f
            JOIN stores s ON s.id = f.store_id
            JOIN users u ON u.id = s.owner_id
            WHERE lower(u.username) = $p0 OR lower(s.store_name) = $p0
            """,
            identifier
        );

        string bestName = "";
        long bestOwnerId = 0;
        double bestScore = -1;
        double secondScore = -1;

        foreach (var row in candidates)
        {
            var saved = JsonSerializer.Deserialize<float[]>((string)row["embedding"]!);
            if (saved == null || saved.Length == 0) continue;

            var scores = inputFaces.Select(f => Cosine(saved, f)).ToArray();
            if (scores.Any(s => !double.IsFinite(s))) continue;

            double avgScore = scores.Average();
            double minScore = scores.Min();
            if (minScore >= MatchThreshold && avgScore > bestScore)
            {
                secondScore = bestScore;
                bestScore = avgScore;
                bestName = (string)(row["authorized_name"] ?? "Yetkili");
                bestOwnerId = Convert.ToInt64(row["owner_id"]);
            }
            else if (minScore >= MatchThreshold && avgScore > secondScore)
                secondScore = avgScore;
        }

        if (bestOwnerId > 0 && bestScore - secondScore >= 0.04)
            return (bestOwnerId, bestName, Math.Clamp(bestScore, 0, 1));
        if (bestOwnerId > 0)
            throw new StoreError(401, "Birden fazla yetkili yüzü benzer görünüyor. Şifreyle giriş yapın veya yüz kayıtlarını yeniden düzenleyin.");

        var legacyRows = db.Rows(
            "SELECT f.uid, f.embedding, u.full_name FROM face_embeddings f JOIN users u ON u.id=f.uid WHERE lower(u.username)=$p0 AND u.face_trained=1",
            identifier
        );
        if (legacyRows.Count == 1)
        {
            var saved = JsonSerializer.Deserialize<float[]>((string)legacyRows[0]["embedding"]!)!;
            var scores = inputFaces.Select(f => Cosine(saved, f)).ToArray();
            if (scores.Any(s => !double.IsFinite(s) || s < MatchThreshold))
                throw new StoreError(401, "Yüz doğrulaması başarısız.");
            return (
                Convert.ToInt64(legacyRows[0]["uid"]),
                (string)(legacyRows[0]["full_name"] ?? "Yetkili"),
                scores.Min()
            );
        }

        throw new StoreError(401, "Eşleşen yetkili yüz kaydı bulunamadı veya yüz doğrulaması başarısız.");
    }

    static string[] ValidateFrames(IEnumerable<string> rawFrames)
    {
        var frames = rawFrames.Select(x => x ?? "").Where(x => x.Length > 0).ToArray();
        if (frames.Length < 4 || frames.Length > 20)
            throw new StoreError(400, "4–20 yüz karesi gerekli.");
        if (frames.Distinct().Count() < 4)
            throw new StoreError(400, "Farklı kamera kareleri gerekli.");
        return frames;
    }

    static string[] Frames(JsonElement b)
    {
        if (!b.TryGetProperty("frames", out var a) || a.ValueKind != JsonValueKind.Array)
            throw new StoreError(400, "4–20 yüz karesi gerekli.");
        return ValidateFrames(a.EnumerateArray().Select(x => x.GetString() ?? ""));
    }

    static double Cosine(float[] a, float[] b)
    {
        if (a.Length != b.Length) return 0;
        return a.Zip(b, (x, y) => (double)x * y).Sum() / Math.Sqrt(a.Sum(x => (double)x * x) * b.Sum(x => (double)x * x));
    }

    public void Reset(long uid)
    {
        using var db = Open();
        var storeRows = db.Rows("SELECT id FROM stores WHERE owner_id=$p0", uid);
        db.Begin();
        if (storeRows.Count > 0)
        {
            long storeId = Convert.ToInt64(storeRows[0]["id"]);
            db.Execute("DELETE FROM store_authorized_faces WHERE store_id=$p0", storeId);
        }
        db.Execute("DELETE FROM face_embeddings WHERE uid=$p0", uid);
        db.Execute("UPDATE users SET face_trained=0,face_samples=0,face_trained_at='' WHERE id=$p0", uid);
        db.Commit();
    }

    public void Dispose() => vision.Dispose();
}
