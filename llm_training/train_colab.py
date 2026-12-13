"""Colab GPU üzerinde HelpNest niyet/parametre modelini LoRA ile özelleştirir."""

import argparse
import json
import subprocess
import sys
from pathlib import Path


BASE_MODEL = "Qwen/Qwen3-0.6B"


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", default="/content/helpnest-training")
    parser.add_argument("--epochs", type=int, default=5)
    args = parser.parse_args()

    import torch
    from datasets import load_dataset
    from peft import LoraConfig
    from transformers import AutoModelForCausalLM, AutoTokenizer
    from trl import SFTConfig, SFTTrainer

    if not torch.cuda.is_available():
        raise SystemExit("Colab'da Çalışma zamanı → Çalışma zamanı türünü değiştir → GPU seçin.")

    root = Path(__file__).resolve().parent
    output = Path(args.output)
    output.mkdir(parents=True, exist_ok=True)
    subprocess.run([sys.executable, str(root / "build_dataset.py")], check=True)

    tokenizer = AutoTokenizer.from_pretrained(BASE_MODEL)
    model = AutoModelForCausalLM.from_pretrained(
        BASE_MODEL, torch_dtype=torch.bfloat16 if torch.cuda.is_bf16_supported() else torch.float16,
        device_map="auto")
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
        per_device_train_batch_size=2,
        gradient_accumulation_steps=8,
        num_train_epochs=args.epochs,
        learning_rate=1e-4,
        warmup_steps=5,
        fp16=not torch.cuda.is_bf16_supported(),
        bf16=torch.cuda.is_bf16_supported(),
        gradient_checkpointing=True,
        logging_steps=5,
        save_strategy="no",
        report_to="none",
    )
    trainer = SFTTrainer(
        model=model, args=config, train_dataset=train, processing_class=tokenizer,
        peft_config=LoraConfig(r=16, lora_alpha=32, lora_dropout=0.05,
                               target_modules="all-linear", task_type="CAUSAL_LM"),
    )
    trainer.train()
    adapter = output / "adapter"
    trainer.model.save_pretrained(adapter)
    tokenizer.save_pretrained(adapter)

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
    print(f"Bağımsız niyet doğruluğu: {correct}/{len(results)}; "
          f"alan doğruluğu: {field_correct}/{field_total}; riskli yanlış yönlendirme: {unsafe_routes}")

    merged = trainer.model.merge_and_unload()
    merged_dir = output / "merged"
    merged.save_pretrained(merged_dir, safe_serialization=True)
    tokenizer.save_pretrained(merged_dir)

    llama_cpp = output / "llama.cpp"
    if not llama_cpp.exists():
        subprocess.run(["git", "clone", "--depth", "1", "https://github.com/ggml-org/llama.cpp.git",
                        str(llama_cpp)], check=True)
    gguf = output / "helpnest-qwen3-0.6b-q8_0.gguf"
    subprocess.run([sys.executable, str(llama_cpp / "convert_hf_to_gguf.py"),
                    str(merged_dir), "--outtype", "q8_0", "--outfile", str(gguf)], check=True)
    print(f"Yerel sunum modeli: {gguf}")


if __name__ == "__main__":
    main()
