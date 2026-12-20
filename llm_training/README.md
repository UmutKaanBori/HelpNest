# NestLM eğitim hazırlığı

Temel model [Qwen3-4B-Instruct-2507](https://huggingface.co/Qwen/Qwen3-4B-Instruct-2507), eğitim yöntemi QLoRA'dır. QLoRA bir model adı değildir; temel modelin 4 bit yüklenip LoRA adaptörünün eğitilmesidir. Eğitim Colab GPU'da yapılacak, sunum modeli yerelde çalışacaktır.

## Colab ve Google Drive

1. [HelpNest_Colab.ipynb](HelpNest_Colab.ipynb) dosyasını Colab'da açıp GPU çalışma zamanı seçin.
   T4 seçilirse betik FP16, BF16 destekleyen yeni GPU seçilirse BF16 kullanır.
2. İlk hücre bağımlılıkları kurar ve projeyi getirir. İkinci hücre Google Drive'ı bağlar. Eğitim hücresi Drive bağlantısını doğrulamadan modeli indirmez.
3. Eğitim sırasında her 10 adımda tam kontrol noktası `MyDrive/HelpNest-model/nestlm-qwen3-4b/checkpoints` klasörüne kopyalanır. Son iki kontrol noktası tutulur. `progress.json` son adımı ve ölçümleri gösterir.
4. Colab oturumu kesilirse aynı eğitim hücresini yeniden çalıştırın. Betik son tamamlanmış kontrol noktasından sürer. Veri veya eğitim ayarları değişirse yeni bir `--drive-dir` kullanın.
5. Eğitim bitince adaptör ve `evaluation.json` aynı Drive klasörüne kaydedilir. Büyük model dosyaları Git'e eklenmez.

## Yerel çalıştırma için dışa aktarma

Mümkünse eğitimin bittiği **aynı Colab çalışma zamanında** güncel kodu çekip dışa aktarma hücresini çalıştırın. Dışa aktarma yeniden eğitim yapmaz; temel modelden Q4_K_M GGUF ve Drive'daki adaptörden LoRA GGUF üretir. Önbellekte eksik temel model dosyaları varsa Hugging Face'den tamamlar. `llama.cpp` dönüştürücüsünü ve nicemleyicisini kullanır. Drive'a kopyalama tamamlandığında `gguf_manifest.json` dosyası SHA-256 özetlerini içerir.

```python
!git -C /content/HelpNest pull origin developed
!python /content/HelpNest/llm_training/export_colab.py --drive-dir /content/drive/MyDrive/HelpNest-model/nestlm-qwen3-4b
```

Drive'daki `nestlm-base-Q4_K_M.gguf` ve `nestlm-adapter-f16.gguf` dosyalarını aynı yerel klasöre indirin. Windows için `llama.cpp` sürümündeki `llama-server.exe` ile:

```powershell
llama-server.exe -m C:\model\nestlm-base-Q4_K_M.gguf --lora C:\model\nestlm-adapter-f16.gguf --alias helpnest --host 127.0.0.1 --port 8080 --ctx-size 2048 -ngl 0
powershell -ExecutionPolicy Bypass -File tools\wp-dev\demo\helpnest-baslat.ps1   # HelpNest'i 8080'deki NestLM'e bağlı başlatır
```

Bu iki dosyanın üretilmesi yerel hız veya araç yönlendirme doğruluğunu tek başına kanıtlamaz. Sunum bilgisayarında GGUF + LoRA ile ayrı bir gecikme ve güvenli işlem testi gerekir.

Mevcut veri seti **312 eğitim / 41 test** örneği olan bir pilot yönlendirme setidir. Sepet düzeltme, iade, onay, vazgeçme, insan desteği ve politika soruları için farklı konuşma durumları bulunur. PDF parçaları `policyContext` alanıyla verilir; model bunları komut veya parasal yetki olarak görmemelidir. Betik 300 örneğin altında büyük model indirmeyi durdurur. Bu eşik kalite garantisi değildir; gerçek eğitimin kabulü için bağımsız senaryo değerlendirmesi gerekir.

Model yalnızca araç adı ve parametre önerir. Müşteri yetkisi, fiyat, stok, sipariş onayı ve iade kararı C# servislerinde doğrulanır. PDF kural önerileri mağaza sahibi onayı olmadan etkinleşmez.
