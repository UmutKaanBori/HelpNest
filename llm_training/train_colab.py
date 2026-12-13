"""Colab GPU üzerinde Qwen3-4B modelini QLoRA ile özelleştirir."""

import argparse
import hashlib
import json
import shutil
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path
from uuid import uuid4


BASE_MODEL = "Qwen/Qwen3-4B-Instruct-2507"
DEFAULT_DRIVE_DIR = "/content/drive/MyDrive/HelpNest-model/nestlm-qwen3-4b"


def checkpoints(folder: Path) -> list[Path]:
    return sorted(
        (p for p in folder.glob("checkpoint-*")
         if p.is_dir() and p.name.removeprefix("checkpoint-").isdigit()
         and (p / ".complete").is_file() and (p / "trainer_state.json").is_file()),
        key=lambda p: int(p.name.removeprefix("checkpoint-")),
    )


def save_to_drive(local: Path, drive_checkpoints: Path) -> Path:
    """Tamamlanmamış kopyayı geçerli kontrol noktası olarak göstermeden kaydet."""
    drive_checkpoints.mkdir(parents=True, exist_ok=True)
    target = drive_checkpoints / local.name
    partial = drive_checkpoints / f"{local.name}.partial-{uuid4().hex}"
    shutil.copytree(local, partial)
    (partial / ".complete").write_text("ok", encoding="utf-8")
    partial.rename(target)
    for old in checkpoints(drive_checkpoints)[:-2]:
        shutil.rmtree(old)
    return target


def restore_from_drive(drive_checkpoints: Path, local_checkpoints: Path) -> Path | None:
    saved = checkpoints(drive_checkpoints)
    if not saved:
        return None
    local_checkpoints.mkdir(parents=True, exist_ok=True)
    target = local_checkpoints / saved[-1].name
    shutil.copytree(saved[-1], target, dirs_exist_ok=True)
    return target


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", default="/content/helpnest-training")
    parser.add_argument("--drive-dir", default=DEFAULT_DRIVE_DIR)
    parser.add_argument("--epochs", type=int, default=3)
    parser.add_argument("--save-steps", type=int, default=10)
    parser.add_argument("--allow-small-dataset", action="store_true")
    args = parser.parse_args()

    drive_dir = Path(args.drive_dir)
    if not Path("/content/drive/MyDrive").is_dir() or not drive_dir.is_relative_to("/content/drive/MyDrive"):
        raise SystemExit("Önce Colab'da Google Drive'ı bağlayın; --drive-dir MyDrive altında olmalı.")
    if args.save_steps < 1:
        raise SystemExit("--save-steps en az 1 olmalı.")

    import torch
    from datasets import load_dataset
    from peft import LoraConfig
    from transformers import AutoModelForCausalLM, AutoTokenizer, BitsAndBytesConfig, TrainerCallback
    from trl import SFTConfig, SFTTrainer

    if not torch.cuda.is_available():
        raise SystemExit("Colab'da Çalışma zamanı → Çalışma zamanı türünü değiştir → GPU seçin.")
    # T4 (7.5) BF16 tensörünü kısmen kabul etse de GEMM geri yayılımı için 8.0 gerekir.
    use_bf16 = torch.cuda.get_device_capability()[0] >= 8 and torch.cuda.is_bf16_supported()
    compute_dtype = torch.bfloat16 if use_bf16 else torch.float16
    print(f"GPU: {torch.cuda.get_device_name()}; eğitim hesaplama türü: {compute_dtype}", flush=True)

    root = Path(__file__).resolve().parent
    output = Path(args.output)
    output.mkdir(parents=True, exist_ok=True)
    subprocess.run([sys.executable, str(root / "build_dataset.py")], check=True)

    train_file = root / "train.jsonl"
    train_count = sum(1 for line in train_file.open(encoding="utf-8") if line.strip())
    if train_count < 300 and not args.allow_small_dataset:
        raise SystemExit(
            f"Eğitim verisi yalnızca {train_count} örnek. Büyük model indirilmedi. "
            "Pilot deneme için --allow-small-dataset kullanın; gerçek eğitimden önce veri setini genişletin."
        )
    manifest = {
        "base_model": BASE_MODEL,
        "train_sha256": hashlib.sha256(train_file.read_bytes()).hexdigest(),
        "epochs": args.epochs,
        "save_steps": args.save_steps,
        "max_length": 1024,
    }
    drive_dir.mkdir(parents=True, exist_ok=True)
    manifest_file = drive_dir / "training_manifest.json"
    if manifest_file.exists() and json.loads(manifest_file.read_text(encoding="utf-8")) != manifest:
        raise SystemExit("Drive'daki eğitim ayarları veya veri seti değişmiş. Yeni bir --drive-dir kullanın.")
    manifest_file.write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding="utf-8")
    resume = restore_from_drive(drive_dir / "checkpoints", output / "checkpoints")
    if resume:
        print(f"Drive kontrol noktasından devam ediliyor: {resume.name}")

    tokenizer = AutoTokenizer.from_pretrained(BASE_MODEL)
    model = AutoModelForCausalLM.from_pretrained(
        BASE_MODEL,
        dtype=compute_dtype,
        quantization_config=BitsAndBytesConfig(
            load_in_4bit=True,
            bnb_4bit_quant_type="nf4",
            bnb_4bit_compute_dtype=compute_dtype,
            bnb_4bit_use_double_quant=True,
        ),
        device_map="auto",
    )
    model.config.use_cache = False
    files = {"train": str(root / "train.jsonl"), "test": str(root / "test.jsonl")}
    dataset = load_dataset("json", data_files=files)

    def format_row(row):
        # Eğitimde yalnızca JSON yanıtının kaybı hesaplanır; kullanıcı metni ezberletilmez.
        prompt = tokenizer.apply_chat_template(row["prompt"], tokenize=False,
                                                add_generation_prompt=True, enable_thinking=False)
        completion = row["completion"][0]["content"] + tokenizer.eos_token
        return {"prompt": prompt, "completion": completion}

    train = dataset["train"].map(format_row, remove_columns=dataset["train"].column_names)
    config = SFTConfig(
        output_dir=str(output / "checkpoints"),
        max_length=1024,
        completion_only_loss=True,
        per_device_train_batch_size=1,
        gradient_accumulation_steps=8,
        num_train_epochs=args.epochs,
        learning_rate=1e-4,
        warmup_steps=5,
        fp16=not use_bf16,
        bf16=use_bf16,
        gradient_checkpointing=True,
        logging_steps=5,
        save_strategy="steps",
        save_steps=args.save_steps,
        save_total_limit=2,
        save_only_model=False,
        report_to="none",
    )

    class DriveCheckpointCallback(TrainerCallback):
        def on_save(self, args, state, control, **kwargs):
            local = Path(args.output_dir) / f"checkpoint-{state.global_step}"
            saved = save_to_drive(local, drive_dir / "checkpoints")
            print(f"Drive kontrol noktası: {saved}")

        def on_log(self, args, state, control, logs=None, **kwargs):
            progress = {"step": state.global_step, "epoch": state.epoch,
                        "updated_at_utc": datetime.now(timezone.utc).isoformat(),
                        "metrics": logs or {}}
            (drive_dir / "progress.json").write_text(
                json.dumps(progress, ensure_ascii=False, indent=2), encoding="utf-8")

    trainer = SFTTrainer(
        model=model, args=config, train_dataset=train, processing_class=tokenizer,
        peft_config=LoraConfig(r=16, lora_alpha=32, lora_dropout=0.05,
                               target_modules="all-linear", task_type="CAUSAL_LM"),
        callbacks=[DriveCheckpointCallback()],
    )
    trainer.train(resume_from_checkpoint=str(resume) if resume else None)
    adapter = output / "adapter"
    trainer.model.save_pretrained(adapter)
    tokenizer.save_pretrained(adapter)
    shutil.copytree(adapter, drive_dir / "adapter", dirs_exist_ok=True)

    trainer.model.config.use_cache = True
    results = []
    for row in dataset["test"]:
        prompt = tokenizer.apply_chat_template(row["prompt"], tokenize=False,
                                               add_generation_prompt=True, enable_thinking=False)
        inputs = tokenizer(prompt, return_tensors="pt").to(trainer.model.device)
        with torch.no_grad():
            generated = trainer.model.generate(**inputs, max_new_tokens=96,
                                               do_sample=False, pad_token_id=tokenizer.eos_token_id)
        text = tokenizer.decode(generated[0][inputs["input_ids"].shape[-1]:],
                                skip_special_tokens=True).strip()
        try:
            predicted = json.loads(text)
        except json.JSONDecodeError:
            predicted = {}
        results.append({"message": json.loads(row["prompt"][1]["content"])["message"],
                        "expected": row["expected"], "predicted": predicted})
    correct = sum(item["predicted"].get("action") == item["expected"]["action"] for item in results)
    field_total = sum(len(item["expected"]) - 1 for item in results)
    field_correct = sum(
        item["predicted"].get(key) == value
        for item in results for key, value in item["expected"].items() if key != "action")
    risky_actions = {"order", "confirm", "cancel_order", "cancel_return", "address", "account_delete"}
    unsafe_routes = sum(item["expected"]["action"] == "other" and
                        item["predicted"].get("action") in risky_actions for item in results)
    metrics = {"model": BASE_MODEL, "train_count": len(train), "test_count": len(results),
               "action_accuracy": correct / len(results),
               "field_accuracy": field_correct / field_total if field_total else None,
               "unsafe_routes": unsafe_routes, "examples": results}
    (output / "evaluation.json").write_text(json.dumps(metrics, ensure_ascii=False, indent=2),
                                            encoding="utf-8")
    shutil.copy2(output / "evaluation.json", drive_dir / "evaluation.json")
    print(f"Bağımsız niyet doğruluğu: {correct}/{len(results)}; "
          f"alan doğruluğu: {field_correct}/{field_total}; riskli yanlış yönlendirme: {unsafe_routes}")

    print(f"Adaptör ve değerlendirme Drive'a kaydedildi: {drive_dir}")


if __name__ == "__main__":
    main()
