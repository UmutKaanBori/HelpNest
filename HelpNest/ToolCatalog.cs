namespace HelpNestApp;

public static class ToolCatalog
{
    static object Field(string type,string description)=>new {type,description};
    public static object[] Definitions()
    {
        object Define(string name,string description,Dictionary<string,object> properties,string[] required,bool confirmation=false,string? endpoint=null)
        {
            properties["ticketId"]=Field("string","Müşterinin doğrulanmış destek görüşmesi.");
            return new {type="function",function=new {name,description,parameters=new {type="object",properties,required,additionalProperties=false}},endpoint=endpoint??"/magaza/widget/tools/"+name,requiresConfirmation=confirmation};
        }
        object items=new {type="array",minItems=1,maxItems=100,items=new {type="object",properties=new {urun_id=new {type="integer",minimum=1},adet=new {type="integer",minimum=1,maximum=1000}},required=new[]{"urun_id","adet"},additionalProperties=false}};
        return [
            Define("account","Oturum sahibinin hesap, adres ve bakiyesini getir.",new(),[]),
            Define("orders","Oturum sahibinin siparişlerini ve kalemlerini getir.",new(),[]),
            Define("get_order_items","Oturum sahibinin seçtiği siparişin kalemlerini getir.",new(){["orderId"]=Field("integer","Sipariş numarası.")},["orderId"]),
            Define("returns","Oturum sahibinin iade taleplerini getir.",new(),[]),
            Define("search_products","Mağazada ürün adı veya kategoriye göre arama yap.",new(){["query"]=Field("string","Arama kelimesi."),["limit"]=Field("integer","En fazla döndürülecek ürün sayısı (1–50).")},[]),
            Define("get_product_stock","Belirli bir ürünün fiyatını ve stok durumunu getir.",new(){["productId"]=Field("integer","Ürün numarası.")},["productId"]),
            Define("get_eligible_campaigns","Müşteriye uygun kampanyaları ve ücretsiz kargo eşiğini getir.",new(){["context"]=Field("string","Bağlam (örneğin general, cart, retention).")},[]),
            Define("quote_order","Sepet fiyatı, kargo ve ücretsiz kargo tamamlama önerilerini hesapla.",new(){["kalemler"]=items},["kalemler"]),
            Define("create_order","Müşterinin onayladığı güncel toplamla sipariş oluştur ve bakiyeden düş. Idempotency-Key başlığı gereklidir.",new(){["kalemler"]=items,["expectedTotal"]=Field("integer","Onaylanan toplam (kuruş)."),["confirmed"]=Field("boolean","Müşterinin açık sipariş onayı.")},["kalemler","expectedTotal","confirmed"],true),
            Define("cancel_order","Hazırlanan siparişi iptal et; daha önce iade edilmiş tutarları hariç tutarak kalan ödemeyi iade et.",new(){["orderId"]=Field("integer","Sipariş numarası.")},["orderId"],true),
            Define("change_address","Hesap adresini ve istenirse hazırlanan siparişin adresini güncelle.",new(){["orderId"]=Field("integer","İsteğe bağlı sipariş numarası; hesap adresi için 0."),["address"]=Field("string","10–1000 karakterlik teslimat adresi.")},["address"],true),
            Define("create_return","multipart/form-data ile görsel ve açıklama yükle. Ürün ve politika kontrolünden sonra otomatik onay veya temsilci incelemesi yapılır.",new(){["kalem_id"]=Field("integer","Sipariş kalemi."),["aciklama"]=Field("string","Müşterinin iade açıklaması."),["foto"]=new {type="string",format="binary",description="JPEG/PNG ürün görseli; en fazla 8 MB."}},["kalem_id","aciklama","foto"],true,"/iade"),
            Define("cancel_return","İncelemedeki iade talebinden vazgeç.",new(){["returnId"]=Field("integer","İade numarası.")},["returnId"],true),
            Define("request_account_deletion","Müşteri hesabını silme talebi başlat veya onaylandığında tamamla. Önce en fazla 1 kampanya önerilir; kabul edilmezse silmeyi engellemez.",new(){["confirmed"]=Field("boolean","Hesap silme onay durumu.")},["confirmed"],true)
        ];
    }
}