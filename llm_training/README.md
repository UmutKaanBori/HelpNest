# HelpNest yerel konuşma modeli

Bu çalışma, [Qwen3-0.6B](https://huggingface.co/Qwen/Qwen3-0.6B) açık modelini HelpNest'in Türkçe niyet ve parametre yönlendirmesi için LoRA ile özelleştirir. Sıfırdan dil modeli eğitimi değildir. Eğitim verisi sentetiktir; müşteri konuşmaları, API anahtarları ve mağaza veritabanları Colab'a gönderilmez.

## Colab'da eğitim

1. [HelpNest_Colab.ipynb](HelpNest_Colab.ipynb) dosyasını Colab'da açın; çalışma zamanı olarak **GPU** seçin.
2. Hücreleri sırayla çalıştırın. Eğitim tamamlanınca `evaluation.json` içindeki bağımsız niyet doğruluğunu, parametre doğruluğunu ve riskli yanlış yönlendirme sayısını inceleyin. Özellikle sonuncusu sıfır olmalıdır.
3. Son hücre `helpnest-qwen3-0.6b-q8_0.gguf` ve değerlendirmeyi Google Drive `HelpNest-model` klasörüne kopyalar. GGUF dosyasını sunum bilgisayarına indirin; modele ait büyük dosyayı Git'e eklemeyin.

## İnternetsiz çalıştırma

[`llama.cpp` Windows sürümündeki](https://github.com/ggml-org/llama.cpp/releases) `llama-server.exe` ile modeli yalnızca yerel adreste başlatın:

```powershell
llama-server.exe -m C:\model\helpnest-qwen3-0.6b-q8_0.gguf --alias helpnest --host 127.0.0.1 --port 8080 --ctx-size 2048
```

Ardından HelpNest'i aynı terminalden başlatın:

```powershell
$env:HELPNEST_LLM_BACKEND = 'llamacpp'
$env:HELPNEST_LLM_URL = 'http://127.0.0.1:8080'
.\baslat.bat
```

Yerel model erişilemezse mevcut C# yönlendirmesi ve güvenli temsilci aktarımı çalışır. Model yalnızca araç adı ve parametre önerir; müşteri yetkisi, fiyat, stok, sipariş onayı ve iade kararı C# servislerinde doğrulanır. PDF kural önerileri mağaza sahibi onayı olmadan etkinleşmez.
