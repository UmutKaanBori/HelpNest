# Sunum için TEK KOMUTLA tekrar üretilebilir demo mağaza: WordPress + WooCommerce + HelpNest eklentisi, bağlanmış ve siteyi öğrenmiş.
#   powershell -ExecutionPolicy Bypass -File tools\wp-dev\demo-kur.ps1 [-Sifirla] [-SiparisSayisi 7074]
# Adımlar: (1) temiz WordPress kurulumu (kur.ps1; yerel kaynaklar önce kullanılır, bulunamazsa resmî paketler indirilir), (2) örnek mağaza ayarları ve
# Manavınız deneyimi (demo bakiye ile ödeme, kargo, kuponlar, pilot vitrin; ağ gerekmez), (3) görsel modelin tanıdığı 10 ürün + gerçek fotoğraflar, (4) sayfalar ve tarifler, (5) demo hesapları,
# (6) SENTETİK 12 aylık sipariş geçmişi ve ürün yorumları, (7) HelpNest'i başlat, (8) tek tıkla bağlanma (betikle), politika PDF'i, siteyi öğren,
# (9) sentetik görüşme geçmişi ve talep/öneri modelleri. Toplam süre ölçülür ve .test-runs\demo-kur-sure.json'a yazılır.
# Giriş bilgileri (varsayılan basit, -RastgeleSifre ile rastgele) .test-runs\wp-demo-hesaplar.txt dosyasına (git dışı) yazılır.
param([switch]$Sifirla, [int]$SiparisSayisi = 0, [switch]$RastgeleSifre, [switch]$Baglanmadan)
# -Baglanmadan: sunumda mağaza sahibinin HelpNest'e canlı kayıt olup bağlanması için site HelpNest'e BAĞLANMADAN bırakılır
# (eklenti etkin ama bağlı değil; HelpNest hesabı, sentetik görüşme geçmişi ve model hazırlığı yok). Mağaza tarafı aynıdır:
# ürünler, sayfalar, müşteriler, 12 aylık sipariş geçmişi ve yorumlar. Sonra: tools\wp-dev\sunum-durumu.ps1 -Kaydet
# İnternetsiz sunum kolaylığı: varsayılan olarak basit, sabit şifreler (yalnızca bu bilgisayardaki demo içindir; internete açık bir sitede kullanmayın).
# -RastgeleSifre verilirse hepsi rastgele üretilir.
$Basit = -not $RastgeleSifre
$AdminSifre = 'admin123'; $MusteriSifre = 'musteri123'; $SahipKullanici = 'admin'; $SahipSifre = 'admin123'
. "$PSScriptRoot\ortak.ps1"
$total = [Diagnostics.Stopwatch]::StartNew(); $steps = [ordered]@{}
function Step([string]$name, [scriptblock]$body) { $sw = [Diagnostics.Stopwatch]::StartNew(); Write-Host "== $name"; & $body; $steps[$name] = [math]::Round($sw.Elapsed.TotalSeconds, 1) }
$Py = Join-Path $Repo '.venv\Scripts\python.exe'
if (-not (Test-Path $Py)) { $Py = (Get-Command python -ErrorAction Stop).Source }
$Accounts = Join-Path $Repo '.test-runs\wp-demo-hesaplar.txt'
New-Item -ItemType Directory -Force (Split-Path $Accounts) | Out-Null
Remove-Item $Accounts -ErrorAction SilentlyContinue
$Data = Join-Path $Repo '.test-runs\demo-veri'
if ($Sifirla -or (Test-Path $WpSite)) {
    Step 'Eski demo kurulumunu sil' { & "$PSScriptRoot\sifirla.ps1" -Onayla; & "$PSScriptRoot\demo\helpnest-baslat.ps1" -Durdur; if (Test-Path $Data) { Remove-Item $Data -Recurse -Force } }
}
Step 'WordPress ve WooCommerce kurulumu' { $env:HELPNEST_SKIP_SEED = '1'; if ($Basit) { $env:HELPNEST_WP_ADMIN_SIFRE = $AdminSifre }; & "$PSScriptRoot\kur.ps1" | Out-Null; Remove-Item Env:HELPNEST_SKIP_SEED; Remove-Item Env:HELPNEST_WP_ADMIN_SIFRE -ErrorAction SilentlyContinue }
$env:HELPNEST_WP_URL = $WpUrl
function Wp([string[]]$a) { & $Php @PhpArgs "$PSScriptRoot\wp-kur.php" $WpSite @a | Select-Object -Last 1 }
Step 'Ürün görselleri (sade çizim, telifsiz)' { & $Py "$PSScriptRoot\demo\gorsel_uret.py" | Out-Null }
Step 'Mağaza ayarları ve çevrimdışı ödeme' { Wp @('demo-ayar') | Out-Host }
Step 'Ürünler (görsel modelin tanıdığı 10 ürün) ve görseller' { & $Py "$Repo\ml\data\generate_orders.py" --sample-products "$Repo\adapters\woocommerce-plugin\sample-products.csv" | Out-Null; Wp @('demo-urunler', "$Repo\adapters\woocommerce-plugin\sample-products.csv", "$PSScriptRoot\demo\gorseller") | Out-Host }
Step 'Sayfalar, tarifler ve KVKK metni' { Wp @('demo-sayfalar') | Out-Host }
Step 'Türkçe arayüz, sade menü, ana sayfa mağaza' { Wp @('demo-gorunum', (Join-Path $SourceWp 'wp-content\languages')) | Out-Host }
Step 'Resmî Türkçe dil paketleri (internet varsa)' { Wp @('dil-paketi') | Out-Host }
Step 'Manavınız deneyimi: demo bakiye, kargo, kuponlar, gerçek fotoğraflar ve pilot vitrin' { Wp @('demo-manav', "$PSScriptRoot\demo\fotograflar") | Out-Host }
Step 'Demo müşteri hesapları' { Wp @('demo-hesaplar', $Accounts, $(if ($Basit) { $MusteriSifre } else { '' })) | Out-Host }
Step 'Sentetik sipariş geçmişi (12 ay)' {
    $json = Join-Path $Repo '.test-runs\demo-siparisler.json'
    # Geçmiş bugüne kadar uzanır: son 12 tam ay (talep tahmini en az 8 haftalık yakın geçmiş ister; sabit 2025 başlangıcı yıllar geçtikçe eskir).
    $basla = (Get-Date -Day 1).AddMonths(-12).ToString('yyyy-MM-dd')
    & $Py "$Repo\ml\data\generate_orders.py" --start $basla --out "$Repo\ml\data\out" --woo-json $json --woo-limit 0 | Out-Null
    $args2 = @('demo-siparisler', $json); if ($SiparisSayisi -gt 0) { $args2 += $SiparisSayisi }
    Wp $args2 | Out-Host
}
Step 'Sentetik ürün yorumları' { & $Py "$Repo\ml\insights\make_sample.py" | Out-Null; Wp @('demo-yorumlar', "$Repo\ml\insights\sample.json") | Out-Host }
Step 'Sohbet anlam modeli (e5, ~118 MB; yoksa indirilir)' { if (-not (Test-Path "$Repo\model\embedding\multilingual-e5-small\model_int8.onnx")) { & $Py "$Repo\ml\retrieval\download_model.py"; if ($LASTEXITCODE) { Write-Warning 'e5 modeli indirilemedi: sohbet yalnızca kelime eşleşmesiyle cevaplar (internet gerekir).' } } }
Step 'HelpNest başlat' { & "$PSScriptRoot\demo\helpnest-baslat.ps1" -Veri $Data }
if (-not $Baglanmadan) { Step 'Tek tıkla bağlanma, politika PDF ve siteyi öğren (betikle)' { $env:PYTHONIOENCODING = 'utf-8'; $own = if ($Basit) { @('--owner-user', $SahipKullanici, '--owner-pass', $SahipSifre) } else { @() }; & $Py "$PSScriptRoot\demo\baglan.py" --accounts $Accounts @own; if ($LASTEXITCODE) { throw 'baglan.py başarısız' } } }
if (-not $Baglanmadan) { Step 'Sentetik görüşme geçmişi' { & $Py "$PSScriptRoot\demo\gecmis_uret.py" (Join-Path $Data 'helpnest.db') | Out-Host } }
if (-not $Baglanmadan) { Step 'Modeller (öneri yeniden eğitimi, talep ve yorum modelleri)' { $env:PYTHONIOENCODING = 'utf-8'; & $Py "$PSScriptRoot\demo\modeller.py" --accounts $Accounts } }
$total.Stop()
$report = [ordered]@{ toplam_saniye = [math]::Round($total.Elapsed.TotalSeconds, 1); hedef_saniye = 600; adimlar = $steps; siparis_sayisi = if ($SiparisSayisi -gt 0) { $SiparisSayisi } else { 'tamami (12 ay)' } }
$report | ConvertTo-Json | Set-Content (Join-Path $Repo '.test-runs\demo-kur-sure.json') -Encoding UTF8
if ($Baglanmadan) {
    $yon = if ($Basit) { $AdminSifre } else { ((Get-Content $AdminFile | Where-Object { $_ -like 'sifre=*' }) -replace '^sifre=', '') }
    Add-Content $Accounts "wordpress_yonetici=admin sifre=$yon"
    if ($Basit) { Add-Content $Accounts "helpnest_sahip (sunumda canlı kayıt olunacak)=$SahipKullanici sifre=$SahipSifre" }
}
if ($Baglanmadan) { Write-Host "HelpNest'e bağlanmadan bırakıldı. Sunumda: WordPress → HelpNest → Kurulum → HelpNest'e bağlan → kayıt ol. Prova öncesi durumu kaydetmek için: tools\wp-dev\sunum-durumu.ps1 -Kaydet" }
Write-Host ("Demo hazır ({0:N0} sn; hedef 600). Site: $WpUrl  HelpNest: http://127.0.0.1:5095  Hesaplar: .test-runs\wp-demo-hesaplar.txt" -f $total.Elapsed.TotalSeconds)
