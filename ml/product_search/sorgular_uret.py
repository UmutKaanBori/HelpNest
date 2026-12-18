"""Prompt 06 ürün arama sorgu seti: 150 Türkçe sorgu, dereceli ilgi (2 = tam uygun, 1 = kısmen).
Yazan: geliştirme asistanı (bir dil modeli); katalog (ml/data/catalog.csv) görülerek yazıldı. Körlemesine 30 sorgu BEKLEMEDE.
Türler: ad, yazim, amac, ozellik, olumsuz (25'er) ve katalogda_yok (25; hiçbir ürün ilgili değil, "bulamadım" beklenir).
Çalıştırma: .venv\\Scripts\\python.exe ml\\product_search\\sorgular_uret.py -> sorgular.jsonl
"""
import json
from pathlib import Path

def R(full="", part=""):
    g = {s: 2 for s in full.split()}
    g.update({s: 1 for s in part.split() if s not in g})
    return g

Q = {
 "ad": [
  ("domates", R("domates")), ("elma", R("elma")), ("muz", R("muz")), ("portakal", R("portakal")), ("salatalık", R("salatalik")),
  ("patates", R("patates")), ("çilek", R("cilek")), ("havuç", R("havuc")), ("maydanoz", R("maydanoz")), ("kırmızı mercimek", R("mercimek")),
  ("biber", R("dolmalik-biber sivri-biber")), ("dolmalık biber", R("dolmalik-biber", "sivri-biber")), ("ceviz", R("ceviz")), ("bal", R("bal")), ("zeytin", R("zeytin")),
  ("mandalina", R("mandalina", "portakal")), ("kivi", R("kivi")), ("bamya", R("bamya")), ("mantar", R("mantar")), ("roka", R("roka")),
  ("2 kilo domates", R("domates")), ("1 kg patates", R("patates")), ("bir demet dereotu", R("dereotu")), ("pirinç", R("pirinc")), ("kuru kayısı", R("kayisi")),
 ],
 "yazim": [
  ("domatez", R("domates")), ("salatlık", R("salatalik")), ("patatez", R("patates")), ("portakl", R("portakal")), ("cilek", R("cilek")),
  ("mandelina", R("mandalina")), ("havuc", R("havuc")), ("maydonoz", R("maydanoz")), ("brokolı", R("brokoli")), ("ıspanak", R("ispanak")),
  ("karnıbahar", R("karnabahar")), ("pırasa", R("pirasa")), ("patlıcam", R("patlican")), ("sarmısak", R("sarimsak")), ("avakado", R("avokado")),
  ("bulgr", R("bulgur")), ("mercimk", R("mercimek")), ("kudretnarı", R("kudret-nari")), ("greyfrut", R("greyfurt")), ("seftali", R("seftali")),
  ("karpz", R("karpuz")), ("armt", R("armut")), ("uzum", R("uzum")), ("kirazz", R("kiraz")), ("limonn", R("limon")),
 ],
 "amac": [
  ("salata için ne alayım", R("domates salatalik marul", "maydanoz roka yesil-sogan limon nar dereotu")),
  ("çoban salatası malzemeleri", R("domates salatalik maydanoz", "sogan sivri-biber limon")),
  ("kahvaltılık bir şeyler", R("zeytin bal domates salatalik", "avokado ceviz sivri-biber muz kivi greyfurt yesil-sogan")),
  ("menemen yapacağım", R("domates sivri-biber", "sogan")),
  ("çorba için sebze", R("havuc patates pirasa", "domates sogan brokoli mercimek")),
  ("mercimek çorbası", R("mercimek", "sogan havuc limon")),
  ("smoothie için meyve", R("muz mango", "cilek")),
  ("taze sıkma meyve suyu", R("portakal", "greyfurt nar limon")),
  ("limonata yapmak istiyorum", R("limon", "nane")),
  ("cacık için", R("salatalik", "dereotu sarimsak nane")),
  ("dolma yapacağım", R("dolmalik-biber pirinc")),
  ("kızartma için", R("patates", "karnabahar")),
  ("pilav için", R("pirinc bulgur")),
  ("reçel yapmak için meyve", R("cilek seftali")),
  ("pasta ve tatlı yapımı", R("cilek", "ceviz elma")),
  ("fırın yemeği için sebze", R("patates kabak patlican", "dolmalik-biber karnabahar mantar")),
  ("karnıyarık malzemesi", R("patlican", "domates sogan dolmalik-biber")),
  ("mücver yapacağım", R("kabak", "dereotu")),
  ("pizza malzemesi", R("mantar", "roka domates")),
  ("guacamole", R("avokado", "limon")),
  ("tabule için", R("maydanoz bulgur", "domates limon nane")),
  ("kısır yapacağım", R("bulgur", "maydanoz domates nane yesil-sogan")),
  ("çocuğumun beslenme çantası için", R("mandalina elma kayisi", "muz uzum havuc")),
  ("atıştırmalık bir şey", R("elma uzum kayisi ceviz", "havuc kiraz")),
  ("meyve sepeti hazırlayacağım", R("elma", "muz portakal mandalina armut uzum")),
 ],
 "ozellik": [
  ("tatlı bir meyve", R("muz mango uzum karpuz seftali armut", "cilek elma mandalina kiraz")),
  ("c vitamini yüksek", R("portakal kivi limon mandalina", "cilek greyfurt brokoli dolmalik-biber")),
  ("ekşi meyve", R("limon kivi nar greyfurt")),
  ("çocuklar için tatlı meyve", R("muz mandalina elma", "cilek uzum armut kayisi")),
  ("yaz meyvesi", R("karpuz seftali kiraz", "cilek")),
  ("kış meyvesi", R("portakal mandalina kivi greyfurt", "nar")),
  ("acı sebze", R("sivri-biber kudret-nari", "roka")),
  ("serinletici bir şey", R("karpuz salatalik", "nane")),
  ("kolay soyulan meyve", R("mandalina", "muz")),
  ("çekirdeksiz üzüm", R("uzum")),
  ("yumuşak meyve", R("muz armut")),
  ("turunçgil", R("portakal mandalina limon greyfurt")),
  ("tropikal meyve", R("mango", "avokado")),
  ("yeşillik", R("maydanoz dereotu roka marul nane yesil-sogan")),
  ("bakliyat", R("mercimek bulgur", "pirinc")),
  ("kuruyemiş", R("ceviz", "kayisi")),
  ("kuru meyve", R("kayisi")),
  ("sağlıklı sebze", R("brokoli", "ispanak")),
  ("demir içeren sebze", R("ispanak")),
  ("çıtır yeşillik", R("marul", "salatalik")),
  ("sulu meyve", R("karpuz seftali portakal", "uzum nar")),
  ("sonbahar meyvesi", R("armut nar", "uzum")),
  ("egzotik meyve", R("mango", "kudret-nari avokado")),
  ("zeytinyağlı yemeklik sebze", R("bamya pirasa", "kabak")),
  ("şifalı sebze", R("kudret-nari")),
 ],
 "olumsuz": [
  ("acı olmayan biber", R("dolmalik-biber")),
  ("acısız biber", R("dolmalik-biber")),
  ("ekşi olmayan meyve", R("muz mango uzum armut karpuz", "seftali elma kiraz")),
  ("50 TL altı meyve", R("elma portakal mandalina karpuz limon greyfurt nar avokado", "")),
  ("30 liradan ucuz sebze", R("havuc patates sogan salatalik pirasa kabak sarimsak")),
  ("20 TL altı yeşillik", R("maydanoz dereotu roka marul nane yesil-sogan")),
  ("tatlı olmayan meyve", R("limon greyfurt", "kivi nar avokado")),
  ("çekirdeksiz meyve", R("uzum", "muz")),
  ("40 TL altı c vitamini yüksek meyve", R("portakal mandalina limon")),
  ("100 TL altı kuru gıda", R("mercimek bulgur pirinc")),
  ("yaz meyvesi olmayan meyve", R("portakal mandalina kivi greyfurt", "elma muz armut nar")),
  ("acı olmayan yeşillik", R("maydanoz dereotu marul nane yesil-sogan")),
  ("en fazla 15 lira sebze", R("sogan")),
  ("pahalı olmayan kahvaltılık", R("domates salatalik", "zeytin")),
  ("kızartma olmayan patates yemeği", R("patates")),
  ("şekersiz atıştırmalık", R("havuc ceviz", "elma")),
  ("tuzsuz kuruyemiş", R("ceviz")),
  ("sütsüz smoothie meyvesi", R("muz mango", "cilek")),
  ("50 TL üstü kuru gıda", R("ceviz kayisi zeytin bal pirinc")),
  ("acısız kahvaltılık sebze", R("domates salatalik", "dolmalik-biber")),
  ("ekşi olmayan turunçgil", R("mandalina portakal")),
  ("30 TL altı meyve", R("karpuz limon")),
  ("10 TL altı yeşillik", R("maydanoz dereotu nane yesil-sogan")),
  ("pahalı olmayan meyve", R("karpuz limon mandalina portakal")),
  ("acı olmayan sebze", R("domates salatalik dolmalik-biber havuc patates", "kabak")),
 ],
 "katalogda_yok": [
  ("ekmek", {}), ("tavuk göğsü", {}), ("deterjan", {}), ("süt", {}), ("yoğurt", {}), ("beyaz peynir", {}), ("kahve", {}), ("çay", {}), ("çikolata", {}),
  ("dana kıyma", {}), ("ananas", {}), ("hindistan cevizi", {}), ("kuşkonmaz", {}), ("enginar", {}), ("bezelye", {}), ("mısır", {}), ("fasulye", {}),
  ("şeker", {}), ("un", {}), ("makarna", {}), ("salça", {}), ("tereyağı", {}), ("dondurma", {}), ("kola", {}), ("bebek maması", {}),
 ],
}
out = Path(__file__).with_name("sorgular.jsonl")
n = 0
with out.open("w", encoding="utf-8", newline="\n") as f:
    for kind, items in Q.items():
        for i, (q, rel) in enumerate(items):
            f.write(json.dumps({"id": f"{kind}-{i:02d}", "type": kind, "query": q, "relevance": rel, "split": "dev" if i % 2 == 0 else "test"}, ensure_ascii=False) + "\n")
            n += 1
print(n, "sorgu ->", out)
