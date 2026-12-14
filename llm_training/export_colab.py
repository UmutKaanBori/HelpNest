"""Eğitilmiş adaptör ve aynı temel modeli llama.cpp için GGUF olarak dışa aktarır."""

import argparse
import hashlib
import json
import shutil
import subprocess
import sys
from pathlib import Path

BASE_MODEL = "Qwen/Qwen3-4B-Instruct-2507"
DEFAULT_DRIVE_DIR = "/content/drive/MyDrive/HelpNest-model/nestlm-qwen3-4b"


def run(*args: str) -> None:
    subprocess.run(args, check=True)


def file_hash(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as source:
        for block in iter(lambda: source.read(4 * 1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def publish(source: Path, target: Path) -> None:
    """Eksik kopyayı bitmiş model dosyası olarak göstermeden Drive'a aktar."""
    if target.exists():
        if file_hash(source) != file_hash(target):
            raise SystemExit(f"Drive'da farklı içerikli dosya zaten var: {target}")
        print(f"Drive dosyası hazır: {target}", flush=True)
        return
    partial = target.with_name(target.name + ".partial")
    shutil.copy2(source, partial)
    if file_hash(source) != file_hash(partial):
        raise SystemExit(f"Drive kopyasının özeti uyuşmuyor: {partial}")
    partial.rename(target)
    print(f"Drive'a kaydedildi: {target}", flush=True)


def complete_base_snapshot(folder: Path) -> bool:
    """Dönüştürücü için gereken yapılandırma, tokenizer ve bütün ağırlıkları doğrula."""
    if not (folder / "config.json").is_file() or not (folder / "tokenizer.json").is_file():
        return False
    index = folder / "model.safetensors.index.json"
    if index.is_file():
        shards = set(json.loads(index.read_text(encoding="utf-8"))["weight_map"].values())
        return bool(shards) and all((folder / shard).is_file() for shard in shards)
    return (folder / "model.safetensors").is_file()


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--drive-dir", default=DEFAULT_DRIVE_DIR)
    parser.add_argument("--work-dir", default="/content/helpnest-export")
    args = parser.parse_args()

    drive_dir = Path(args.drive_dir)
    if not Path("/content/drive/MyDrive").is_dir() or not drive_dir.is_relative_to("/content/drive/MyDrive"):
        raise SystemExit("Google Drive'ı bağlayın; --drive-dir MyDrive altında olmalı.")
    adapter = drive_dir / "adapter"
    if not (adapter / "adapter_config.json").is_file() or not (adapter / "adapter_model.safetensors").is_file():
        raise SystemExit("Drive'da eğitim adaptörü bulunamadı. Önce train_colab.py tamamlanmalı.")
    evaluation_file = drive_dir / "evaluation.json"
    if not evaluation_file.is_file():
        raise SystemExit("Drive'da evaluation.json bulunamadı.")
    evaluation = json.loads(evaluation_file.read_text(encoding="utf-8"))
    if evaluation.get("model") != BASE_MODEL:
        raise SystemExit("Adaptörün değerlendirildiği temel model beklenenden farklı.")

    # Önce eğitim önbelleğini kullan; eksik shard varsa yalnızca eksiği Hub'dan al.
    from huggingface_hub import snapshot_download
    patterns = ["*.json", "*.safetensors", "*.model", "*.txt"]
    try:
        base = Path(snapshot_download(repo_id=BASE_MODEL, allow_patterns=patterns, local_files_only=True))
    except Exception:
        base = None
    if base is None or not complete_base_snapshot(base):
        print("Temel model önbelleği eksik; Hugging Face eksik dosyaları indiriyor.", flush=True)
        base = Path(snapshot_download(repo_id=BASE_MODEL, allow_patterns=patterns))
    if not complete_base_snapshot(base):
        raise SystemExit("Temel model dosyaları eksik; GGUF dönüşümü başlatılmadı.")

    work = Path(args.work_dir)
    work.mkdir(parents=True, exist_ok=True)
    llama = work / "llama.cpp"
    if not (llama / "convert_hf_to_gguf.py").is_file():
        run("git", "clone", "--depth", "1", "https://github.com/ggml-org/llama.cpp.git", str(llama))

    base_f16 = work / "qwen3-4b-base-f16.gguf"
    if not base_f16.is_file():
        partial = work / "qwen3-4b-base-f16.partial.gguf"
        run(sys.executable, str(llama / "convert_hf_to_gguf.py"), str(base),
            "--outtype", "f16", "--outfile", str(partial))
        partial.rename(base_f16)

    quantizer = llama / "build" / "bin" / "llama-quantize"
    if not quantizer.is_file():
        run("cmake", "-S", str(llama), "-B", str(llama / "build"), "-DCMAKE_BUILD_TYPE=Release", "-DLLAMA_CURL=OFF")
        run("cmake", "--build", str(llama / "build"), "--target", "llama-quantize", "-j", "2")

    base_q4 = work / "nestlm-base-Q4_K_M.gguf"
    if not base_q4.is_file():
        partial = work / "nestlm-base-Q4_K_M.partial.gguf"
        run(str(quantizer), str(base_f16), str(partial), "Q4_K_M")
        partial.rename(base_q4)

    lora = work / "nestlm-adapter-f16.gguf"
    if not lora.is_file():
        partial = work / "nestlm-adapter-f16.partial.gguf"
        run(sys.executable, str(llama / "convert_lora_to_gguf.py"), str(adapter),
            "--base", str(base), "--outtype", "f16", "--outfile", str(partial))
        partial.rename(lora)

    publish(base_q4, drive_dir / base_q4.name)
    publish(lora, drive_dir / lora.name)
    revision = subprocess.check_output(["git", "-C", str(llama), "rev-parse", "HEAD"], text=True).strip()
    manifest = {
        "base_model": BASE_MODEL,
        "base_gguf": base_q4.name,
        "base_sha256": file_hash(base_q4),
        "adapter_gguf": lora.name,
        "adapter_sha256": file_hash(lora),
        "llama_cpp_revision": revision,
        "evaluation": {
            "action_accuracy": evaluation.get("action_accuracy"),
            "field_accuracy": evaluation.get("field_accuracy"),
            "unsafe_routes": evaluation.get("unsafe_routes"),
        },
    }
    (drive_dir / "gguf_manifest.json").write_text(
        json.dumps(manifest, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"Yerel model dosyaları hazır: {base_q4.name}, {lora.name}", flush=True)


if __name__ == "__main__":
    main()
