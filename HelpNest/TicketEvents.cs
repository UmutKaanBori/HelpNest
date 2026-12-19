using System.Collections.Concurrent;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace HelpNestApp;

/// <summary>
/// Görüşme olayları (SSE): bir görüşmeye mesaj eklendiğinde ya da durumu değiştiğinde widget'taki müşteriye ve paneldeki temsilciye
/// "değişti" sinyali gider; istemci içeriği her zamanki uç noktadan (yetki denetimiyle) çeker. Olayda mesaj metni taşınmaz.
/// Süreç içi çalışır (tek sunucu; yerel kurulum ve Docker için yeterli). Birden fazla sunucuda istemcilerin yedek yoklaması devreye girer.
/// </summary>
public static class TicketEvents
{
    sealed class Subscriber(string? ticketId)
    {
        public readonly string? TicketId = ticketId;
        public readonly Channel<string> Channel = System.Threading.Channels.Channel.CreateBounded<string>(
            new BoundedChannelOptions(32) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    }

    static readonly ConcurrentDictionary<long, ConcurrentDictionary<Subscriber, byte>> Stores = new();

    /// <summary>Abone sayısı (test ve /health için).</summary>
    public static int Subscribers => Stores.Values.Sum(s => s.Count);

    /// <summary>Görüşme değişti: o mağazanın panel abonelerine ve bu görüşmenin widget abonesine bildirilir.</summary>
    public static void Publish(long storeId, string ticketId)
    {
        if (storeId <= 0 || string.IsNullOrEmpty(ticketId) || !Stores.TryGetValue(storeId, out var subs)) return;
        foreach (var s in subs.Keys)
            if (s.TicketId == null || s.TicketId == ticketId) s.Channel.Writer.TryWrite(ticketId);
    }

    /// <summary>
    /// SSE akışı. ticketId verilirse yalnızca o görüşme (widget), null ise mağazanın tüm görüşmeleri (panel).
    /// Bağlantı açılınca bir "ready" olayı, sessizlikte her <paramref name="heartbeat"/> sürede bir "ping" gönderilir (vekil sunucular bağlantıyı kesmesin).
    /// </summary>
    public static async IAsyncEnumerable<SseItem<string>> Stream(long storeId, string? ticketId, [EnumeratorCancellation] CancellationToken ct, TimeSpan? heartbeat = null)
    {
        var sub = new Subscriber(ticketId);
        var subs = Stores.GetOrAdd(storeId, _ => new());
        subs.TryAdd(sub, 0);
        try
        {
            yield return new SseItem<string>("", "ready") { ReconnectionInterval = TimeSpan.FromSeconds(3) };
            var reader = sub.Channel.Reader;
            while (!ct.IsCancellationRequested)
            {
                bool ready;
                using (var wait = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    wait.CancelAfter(heartbeat ?? TimeSpan.FromSeconds(15));
                    try { ready = await reader.WaitToReadAsync(wait.Token); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { ready = false; }
                    catch (OperationCanceledException) { yield break; }
                }
                if (!ready) { yield return new SseItem<string>("", "ping"); continue; }
                // Aynı anda gelen birden çok sinyal tek olayda birleşir (istemci zaten tümünü yeniden çeker).
                var changed = new HashSet<string>();
                while (reader.TryRead(out var t)) changed.Add(t);
                foreach (var t in changed) yield return new SseItem<string>(t, "changed");
            }
        }
        finally
        {
            // Mağaza sözlüğü boşalsa da silinmez: eşzamanlı yeni bir abonenin silinen sözlüğe eklenip kaybolmasını önler (mağaza başına tek küçük nesne).
            subs.TryRemove(sub, out _);
        }
    }
}
