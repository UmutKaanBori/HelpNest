"""YOLO sınıflandırma verisi: python ml/vision/augment_train.py dataset/train yeni_train

Önce farklı ürün/çekim gruplarını train, val ve test olarak ayırın. Yalnızca
train kopyalanır. Değişmemiş val/test ile sınıf bazında sonuçları karşılaştırın.
"""
import argparse
import shutil
from pathlib import Path
import cv2
import numpy as np

def augment(source, destination, seed=42):
    source,destination=source.resolve(),destination.resolve()
    if source.name.lower()!="train" or not source.is_dir() or destination.is_relative_to(source):
        raise ValueError("Kaynak train klasörü, hedef ise dışında yeni bir klasör olmalı.")
    destination.mkdir(parents=True,exist_ok=False)
    rng=np.random.default_rng(seed)
    for label in sorted(p for p in source.iterdir() if p.is_dir()):
        target=destination/label.name
        target.mkdir()
        for file in sorted(label.iterdir()):
            if file.suffix.lower() not in {".jpg",".jpeg",".png"}: continue
            im=cv2.imdecode(np.fromfile(file,dtype=np.uint8),cv2.IMREAD_COLOR)
            if im is None: raise ValueError(f"Okunamayan görsel: {file}")
            h,w=im.shape[:2]
            m=cv2.getRotationMatrix2D((w/2,h/2),rng.uniform(-5,5),rng.uniform(.98,1.02))
            variant=cv2.warpAffine(im,m,(w,h),borderMode=cv2.BORDER_REFLECT_101)
            variant=np.clip(variant.astype(np.float32)*rng.uniform(.95,1.05),0,255).astype(np.uint8)
            # Her orijinale bir varyant. Ton ve doygunluk korunur.
            shutil.copy2(file,target/file.name)
            variant_path=target/(file.name+".aug.jpg")
            if (label/variant_path.name).exists(): raise ValueError("Varyant adı kaynakla çakıştı.")
            ok,encoded=cv2.imencode(".jpg",variant)
            if not ok: raise ValueError("Görsel kodlanamadı.")
            encoded.tofile(variant_path)

if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source",type=Path)
    parser.add_argument("destination",type=Path)
    args=parser.parse_args()
    augment(args.source,args.destination)
