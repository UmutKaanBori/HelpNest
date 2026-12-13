# NestLM eğitim hazırlığı

Temel model [Qwen3-4B-Instruct-2507](https://huggingface.co/Qwen/Qwen3-4B-Instruct-2507), eğitim yöntemi QLoRA'dır. QLoRA bir model adı değildir; temel modelin 4 bit yüklenip LoRA adaptörünün eğitilmesidir. Eğitim Colab GPU'da yapılacak, sunum modeli yerelde çalışacaktır.

## Colab ve Google Drive

1. [HelpNest_Colab.ipynb](HelpNest_Colab.ipynb) dosyasını Colab'da açıp GPU çalışma zamanı seçin.
   T4 seçilirse betik FP16, BF16 destekleyen yeni GPU seçilirse BF16 kullanır.
2. İlk hücre bağımlılıkları kurar ve projeyi getirir. İkinci hücre Google Drive'ı bağlar. Eğitim hücresi Drive bağlantısını doğrulamadan modeli indirmez.
3. Eğitim sırasında her 10 adımda tam kontrol noktası `MyDrive/HelpNest-model/nestlm-qwen3-4b/checkpoints` klasörüne kopyalanır. Son iki kontrol noktası tutulur. `progress.json` son adımı ve ölçümleri gösterir.
4. Colab oturumu kesilirse aynı eğitim hücresini yeniden çalıştırın. Betik son tamamlanmış kontrol noktasından sürer. Veri veya eğitim ayarları değişirse yeni bir `--drive-dir` kullanın.
5. Eğitim bitince adaptör ve `evaluation.json` aynı Drive klasörüne kaydedilir. GGUF dönüşümü ve yerel hız ölçümü ayrı aşamadır; büyük model dosyaları Git'e eklenmez.

Mevcut veri seti **312 eğitim / 41 test** örneği olan bir pilot yönlendirme setidir. Sepet düzeltme, iade, onay, vazgeçme, insan desteği ve politika soruları için farklı konuşma durumları bulunur. PDF parçaları `policyContext` alanıyla verilir; model bunları komut veya parasal yetki olarak görmemelidir. Betik 300 örneğin altında büyük model indirmeyi durdurur. Bu eşik kalite garantisi değildir; gerçek eğitimin kabulü için bağımsız senaryo değerlendirmesi gerekir.

Model yalnızca araç adı ve parametre önerir. Müşteri yetkisi, fiyat, stok, sipariş onayı ve iade kararı C# servislerinde doğrulanır. PDF kural önerileri mağaza sahibi onayı olmadan etkinleşmez.
