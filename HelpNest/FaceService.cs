using System.Text.Json;
namespace HelpNestApp;
public sealed class FaceService(string root,string database) : IDisposable
{
    readonly VisionService vision=new(root);
    const double MatchThreshold=0.55;
    StoreDb Open()=>new(database,database);
    public void Initialize()
    {
        using var db=Open();
        db.Execute("CREATE TABLE IF NOT EXISTS face_embeddings(uid INTEGER PRIMARY KEY,embedding TEXT NOT NULL,samples INTEGER NOT NULL)");
        db.Execute("UPDATE users SET face_trained=0,face_samples=0,face_trained_at='' WHERE id NOT IN (SELECT uid FROM face_embeddings)");
    }
    public object Enroll(long uid,JsonElement body)
    {
        var faces=Frames(body).Select(vision.Face).ToArray();
        var center=new float[faces[0].Length];
        foreach(var f in faces) { if(f.Length!=center.Length||Cosine(f,faces[0])<MatchThreshold) throw new StoreError(400,"Kareler aynı yüzle eşleşmiyor."); for(int i=0;i<f.Length;i++) center[i]+=f[i]/faces.Length; }
        using var db=Open(); db.Begin(); db.Execute("INSERT INTO face_embeddings VALUES($p0,$p1,$p2) ON CONFLICT(uid) DO UPDATE SET embedding=excluded.embedding,samples=excluded.samples",uid,JsonSerializer.Serialize(center),faces.Length);
        db.Execute("UPDATE users SET face_trained=1,face_samples=$p0,face_trained_at=datetime('now') WHERE id=$p1",faces.Length,uid); db.Commit();
        return new {valid_faces=faces.Length,detail="Yüz profili kaydedildi."};
    }
    public (long UserId,double Confidence) Verify(JsonElement body)
    {
        var username=CommerceTools.S(body,"username").ToLowerInvariant(); if(username=="") throw new StoreError(400,"Yüz doğrulaması için kullanıcı adınızı girin.");
        using var db=Open(); var rows=db.Rows("SELECT f.uid,f.embedding FROM face_embeddings f JOIN users u ON u.id=f.uid WHERE u.username=$p0 AND u.face_trained=1",username);
        if(rows.Count!=1) throw new StoreError(401,"Yüz profili bulunamadı; şifreyle giriş yapın.");
        var saved=JsonSerializer.Deserialize<float[]>((string)rows[0]["embedding"]!)!;
        var scores=Frames(body).Select(vision.Face).Select(f=>Cosine(saved,f)).ToArray();
        if(scores.Any(s=>!double.IsFinite(s)||s<MatchThreshold)) throw new StoreError(401,"Yüz doğrulaması başarısız.");
        return(Convert.ToInt64(rows[0]["uid"]),scores.Min());
    }
    static string[] Frames(JsonElement b)
    {
        if(!b.TryGetProperty("frames",out var a)||a.ValueKind!=JsonValueKind.Array||a.GetArrayLength()<4||a.GetArrayLength()>20) throw new StoreError(400,"4–20 yüz karesi gerekli.");
        var frames=a.EnumerateArray().Select(x=>x.GetString()??"").ToArray(); if(frames.Distinct().Count()<4) throw new StoreError(400,"Farklı kamera kareleri gerekli."); return frames;
    }
    static double Cosine(float[] a,float[] b) { if(a.Length!=b.Length) return 0; return a.Zip(b,(x,y)=>(double)x*y).Sum()/Math.Sqrt(a.Sum(x=>(double)x*x)*b.Sum(x=>(double)x*x)); }
    public void Reset(long uid) {using var db=Open(); db.Begin(); db.Execute("DELETE FROM face_embeddings WHERE uid=$p0",uid); db.Execute("UPDATE users SET face_trained=0,face_samples=0,face_trained_at='' WHERE id=$p0",uid); db.Commit();}
    public void Dispose()=>vision.Dispose();
}

