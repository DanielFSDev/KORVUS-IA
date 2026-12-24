"""
Preparador de Dataset YOLO para KORVUS-ROBRUN.onnx
==================================================
- Valida todos os arquivos .txt em dataset/raw/{positivos_pe, positivos_carro, negativos}
- Faz split estratificado train (85%) / val (15%) mantendo a proporção de pé, carro e hard negatives
- Gera dataset/yolo/data.yaml pronto para treino local ou Google Colab
- Opcionalmente gera dataset_robrun.zip (--zip) pronto para subir no Colab (GPU T4)
"""

from __future__ import annotations

import argparse
import random
import re
import shutil
import zipfile
from collections import Counter
from datetime import datetime
from pathlib import Path

SCRIPT_DIR = Path(__file__).resolve().parent
REPO_ROOT = SCRIPT_DIR.parent.parent
RAW_DIR = SCRIPT_DIR / "dataset" / "raw"
YOLO_DIR = SCRIPT_DIR / "dataset" / "yolo"
TS_IN_NAME_RE = re.compile(r"(\d{8}_\d{6})")

CLASS_NAMES = {
    0: "player",
    1: "player_car",
    2: "head",
    3: "animal",
    4: "statue",
}


def validate_label_file(txt_path: Path) -> tuple[bool, list[str], list[int]]:
    if not txt_path.exists():
        return False, ["arquivo .txt ausente"], []

    errors: list[str] = []
    class_ids: list[int] = []
    text = txt_path.read_text(encoding="utf-8").strip()
    if not text:
        return True, [], []  # Hard negative válido!

    for line_no, raw_line in enumerate(text.splitlines(), start=1):
        line = raw_line.strip()
        if not line:
            continue
        if "," in line:
            errors.append(f"linha {line_no}: vírgula detectada (use ponto decimal)")
            continue
        parts = line.split()
        if len(parts) != 5:
            errors.append(f"linha {line_no}: esperado 5 colunas, encontrado {len(parts)}")
            continue
        try:
            cid = int(parts[0])
            cx, cy, bw, bh = map(float, parts[1:])
        except ValueError:
            errors.append(f"linha {line_no}: valor numérico inválido")
            continue

        if cid not in CLASS_NAMES:
            errors.append(f"linha {line_no}: class_id={cid} fora de 0..{max(CLASS_NAMES)}")
            continue
        if not (0.0 <= cx <= 1.0 and 0.0 <= cy <= 1.0 and 0.0 < bw <= 1.0 and 0.0 < bh <= 1.0):
            errors.append(f"linha {line_no}: coordenadas fora de [0..1]")
            continue

        class_ids.append(cid)

    return len(errors) == 0, errors, class_ids


def write_data_yaml(target_dir: Path, path_field: str) -> Path:
    yaml_lines = [
        f"path: {path_field}",
        "train: images/train",
        "val: images/val",
        "",
        "names:",
    ]
    for cid, name in CLASS_NAMES.items():
        yaml_lines.append(f"  {cid}: {name}")
    yaml_path = target_dir / "data.yaml"
    yaml_path.write_text("\n".join(yaml_lines) + "\n", encoding="utf-8")
    return yaml_path


def extract_timestamp_seconds(img_path: Path) -> float:
    m = TS_IN_NAME_RE.search(img_path.stem)
    if m:
        try:
            return datetime.strptime(m.group(1), "%Y%m%d_%H%M%S").timestamp()
        except ValueError:
            pass
    try:
        return img_path.stat().st_mtime
    except OSError:
        return 0.0


def group_by_time_window(items: list[tuple[Path, Path]], window_seconds: float) -> list[list[tuple[Path, Path]]]:
    """Agrupa frames capturados dentro da mesma janela temporal para evitar vazamento entre train e val."""
    if not items:
        return []
    if window_seconds <= 0:
        return [[it] for it in items]

    ordered = sorted(items, key=lambda pair: extract_timestamp_seconds(pair[0]))
    groups: list[list[tuple[Path, Path]]] = [[ordered[0]]]
    last_ts = extract_timestamp_seconds(ordered[0][0])

    for pair in ordered[1:]:
        ts = extract_timestamp_seconds(pair[0])
        if (ts - last_ts) <= window_seconds:
            groups[-1].append(pair)
        else:
            groups.append([pair])
        last_ts = ts
    return groups


def import_korvus_labeled_captures() -> int:
    """Importa imagens já rotuladas em bin/diagnostics/labels e bin/images + bin/labels para dataset/raw."""
    imported = 0
    for build_cfg in ("Release", "Debug"):
        bin_root = REPO_ROOT / "src" / "Korvus" / "bin" / build_cfg / "net8.0-windows" / "bin"
        sources = [
            (bin_root / "diagnostics", bin_root / "diagnostics" / "labels"),
            (bin_root / "images", bin_root / "labels"),
        ]
        for img_dir, lbl_dir in sources:
            if not img_dir.exists() or not lbl_dir.exists():
                continue
            for img_path in sorted(img_dir.iterdir()):
                if img_path.suffix.lower() not in {".jpg", ".jpeg", ".png"}:
                    continue
                lbl_path = lbl_dir / f"{img_path.stem}.txt"
                if not lbl_path.exists():
                    continue
                ok, _, cids = validate_label_file(lbl_path)
                if not ok:
                    continue
                if not cids:
                    bucket = "negativos"
                elif 1 in cids:
                    bucket = "positivos_carro"
                else:
                    bucket = "positivos_pe"

                target_dir = RAW_DIR / bucket
                target_dir.mkdir(parents=True, exist_ok=True)
                dst_img = target_dir / img_path.name
                dst_lbl = target_dir / f"{img_path.stem}.txt"
                if not dst_img.exists():
                    shutil.copy2(img_path, dst_img)
                    shutil.copy2(lbl_path, dst_lbl)
                    imported += 1
    return imported


def main() -> None:
    parser = argparse.ArgumentParser(description="Prepara split train/val e data.yaml para KORVUS-ROBRUN")
    parser.add_argument("--val-ratio", type=float, default=0.15, help="Fração de validação (padrão: 0.15)")
    parser.add_argument("--group-seconds", type=float, default=30.0, help="Janela (s) p/ agrupar frames do mesmo tiroteio no mesmo split (evita leakage; 0 desliga)")
    parser.add_argument("--import-korvus", action="store_true", help="Importa frames rotulados de bin/diagnostics e bin/images antes do split")
    parser.add_argument("--seed", type=int, default=42, help="Seed aleatória para reprodutibilidade")
    parser.add_argument("--zip", action="store_true", help="Gera dataset_robrun.zip pronto para o Google Colab")
    args = parser.parse_args()

    if args.import_korvus:
        n_imp = import_korvus_labeled_captures()
        print(f"[info] Importadas {n_imp} imagem(ns) rotulada(s) das capturas do KORVUS IA.")

    rng = random.Random(args.seed)
    categories = ["positivos_pe", "positivos_carro", "negativos"]

    valid_by_cat: dict[str, list[tuple[Path, Path]]] = {c: [] for c in categories}
    skipped_unlabeled = 0
    invalid_files = 0
    class_counter: Counter[int] = Counter()
    negative_count = 0

    for cat in categories:
        folder = RAW_DIR / cat
        if not folder.exists():
            continue
        for img_path in sorted(folder.iterdir()):
            if img_path.suffix.lower() not in {".jpg", ".jpeg", ".png"}:
                continue
            txt_path = img_path.with_suffix(".txt")
            if cat == "negativos" and not txt_path.exists():
                txt_path.write_text("", encoding="utf-8")

            if not txt_path.exists():
                skipped_unlabeled += 1
                continue

            ok, errs, cids = validate_label_file(txt_path)
            if not ok:
                invalid_files += 1
                print(f"[ERRO] {txt_path.name}: {'; '.join(errs)}")
                continue

            if not cids:
                negative_count += 1
            else:
                class_counter.update(cids)
            valid_by_cat[cat].append((img_path, txt_path))

    total_valid = sum(len(v) for v in valid_by_cat.values())
    if total_valid == 0:
        print("Nenhuma imagem rotulada encontrada em dataset/raw/.")
        print("1) Rode coletar_dataset.py para capturar imagens")
        print("2) Rode rotular_rapido.py para marcar as caixas nos positivos")
        return

    if YOLO_DIR.exists():
        shutil.rmtree(YOLO_DIR)

    for split in ("train", "val"):
        (YOLO_DIR / "images" / split).mkdir(parents=True, exist_ok=True)
        (YOLO_DIR / "labels" / split).mkdir(parents=True, exist_ok=True)

    train_total = 0
    val_total = 0

    for cat, items in valid_by_cat.items():
        if not items:
            continue
        groups = group_by_time_window(items, args.group_seconds)
        rng.shuffle(groups)
        target_val = max(1, int(round(len(items) * args.val_ratio))) if len(items) >= 5 else 0

        val_items: list[tuple[Path, Path]] = []
        train_items: list[tuple[Path, Path]] = []
        for grp in groups:
            if len(val_items) < target_val and (len(train_items) > 0 or len(groups) > 1):
                val_items.extend(grp)
            else:
                train_items.extend(grp)

        if not train_items and val_items:
            train_items, val_items = val_items, []

        for split_name, split_items in (("train", train_items), ("val", val_items)):
            for img_path, txt_path in split_items:
                shutil.copy2(img_path, YOLO_DIR / "images" / split_name / img_path.name)
                shutil.copy2(txt_path, YOLO_DIR / "labels" / split_name / txt_path.name)
                if split_name == "train":
                    train_total += 1
                else:
                    val_total += 1

    yaml_path = write_data_yaml(YOLO_DIR, str(YOLO_DIR.resolve()).replace("\\", "/"))

    print("\n=== Dataset Preparado com Sucesso ===")
    print(f"  Imagens válidas  : {total_valid} (train={train_total}, val={val_total})")
    print(f"  Hard negatives   : {negative_count} ({negative_count / total_valid:.0%})")
    if skipped_unlabeled:
        print(f"  Sem .txt (puladas): {skipped_unlabeled} — rode rotular_rapido.py para marcá-las")
    if invalid_files:
        print(f"  Inválidas        : {invalid_files}")
    print("  Instâncias por classe:")
    for cid, name in CLASS_NAMES.items():
        print(f"    {cid}: {name:<12} -> {class_counter[cid]}")
    print(f"  data.yaml        : {yaml_path}")

    if args.zip:
        zip_path = SCRIPT_DIR / "dataset_robrun.zip"
        # No zip do Colab, data.yaml usa path relativo "."
        colab_yaml = YOLO_DIR / "data_colab.yaml"
        write_data_yaml(YOLO_DIR, ".")
        shutil.copy2(YOLO_DIR / "data.yaml", colab_yaml)
        write_data_yaml(YOLO_DIR, str(YOLO_DIR.resolve()).replace("\\", "/"))

        with zipfile.ZipFile(zip_path, "w", compression=zipfile.ZIP_DEFLATED) as zf:
            for file_path in YOLO_DIR.rglob("*"):
                if not file_path.is_file() or file_path.name == "data.yaml":
                    continue
                arcname = "data.yaml" if file_path.name == "data_colab.yaml" else str(file_path.relative_to(YOLO_DIR))
                zf.write(file_path, arcname)
        colab_yaml.unlink(missing_ok=True)
        print(f"  ZIP para Colab   : {zip_path} ({zip_path.stat().st_size / (1024*1024):.2f} MB)")


if __name__ == "__main__":
    main()
