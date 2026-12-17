# Veri işleyen sözleşmesi şablonu (taslak, avukat onayı gerekir)

Taraflar: **[Mağaza]** (veri sorumlusu) ve **HelpNest** (veri işleyen). Bu şablon, sözleşmede bulunması gereken konuları kodun bugünkü davranışına göre listeler. Hukuki metin değildir.

1. **Konu ve süre:** HelpNest, mağazanın müşteri destek görüşmelerini mağaza adına işler. Süre, hizmet sözleşmesinin süresidir.
2. **İşlenen veri ve kişi grupları:** `veri-envanteri.md` dosyasındaki tablo sözleşmenin ekidir.
3. **Talimat:** HelpNest veriyi yalnızca destek hizmeti için işler. Mağazanın verisi başka mağazalarla karışmaz; bu, izolasyon test takımıyla (`--isolation`) doğrulanır.
4. **Teknik ve idari tedbirler:** şifreler PBKDF2 ile, oturum belirteçleri SHA-256 özetiyle saklanır. Roller (sahip, temsilci, izleyici) vardır. İşlemler denetim kaydına yazılır. Loglarda mesaj içeriği bulunmaz. HTTPS ve güvenlik başlıkları uygulanır. Ayrıntılar `docs/guvenlik.md` dosyasında.
5. **Alt işleyenler:** [barındırma sağlayıcısı], [e-posta servisi, seçilirse], [hata takibi servisi, seçilirse]. Bugün hiçbiri seçilmedi.
6. **İhlal bildirimi:** HelpNest, fark ettiği veri ihlalini [süre] içinde mağazaya bildirir.
7. **İlgili kişi talepleri:** silme talebi için `DELETE /me` akışı ve mağaza sahibinin talebiyle HelpNest tarafındaki kayıtların silinmesi.
8. **Sözleşme sonu:** mağaza verisi [süre] içinde iade edilir veya silinir. Yedekler de dahildir (`docs/yedekleme.md`).
9. **Denetim hakkı:** mağaza, denetim kaydını panelden görebilir.
