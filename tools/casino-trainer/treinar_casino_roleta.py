"""
Treino e Exportação do KORVUS-CASINO-ROLETA.onnx
================================================
Treina uma CNN compacta (~350 KB, <1ms por frame) para classificar a ROI do
losango de resultado da Roleta do ROB RUN em 38 classes:
  0..36  -> número vencedor
  37     -> 'nenhum' (mesa girando / apostas abertas / sem losango)

Usa as capturas reais de C:\\Users\\danie\\analise-estrategia\\capturas_ao_vivo
(revalidadas com o leitor calibrado NCC) + recortes negativos reais de fundo/mesa.
Exporta para models/casino/KORVUS-CASINO-ROLETA.onnx com metadados nativos
compatíveis com o CasinoOnnxModelEngine do KORVUS IA.
"""

from __future__ import annotations

import argparse
import glob
import os
import random
import sys
import time
from collections import Counter, defaultdict
from pathlib import Path

import numpy as np
import onnx
import onnxruntime as ort
import torch
import torch.nn as nn
import torch.nn.functional as F
from PIL import Image
from torch.utils.data import DataLoader, Dataset, WeightedRandomSampler

SCRIPT_DIR = Path(__file__).resolve().parent
REPO_ROOT = SCRIPT_DIR.parent.parent
DEFAULT_ANALISE_DIR = Path(r"C:\Users\danie\analise-estrategia")
OUTPUT_ONNX = REPO_ROOT / "models" / "casino" / "KORVUS-CASINO-ROLETA.onnx"

IN_H = 64
IN_W = 96
NUM_CLASSES = 38  # 0..36 + 37 ('nenhum')
BG_CLASS = 37


def get_diamond_roi(w: int, h: int) -> tuple[int, int, int, int]:
    cx, cy = int(w * 0.500), int(h * 0.162)
    half_w, half_h = int(h * 0.038), int(h * 0.026)
    x0 = max(0, min(w - 2, cx - half_w))
    y0 = max(0, min(h - 2, cy - half_h))
    x1 = max(x0 + 1, min(w, cx + half_w))
    y1 = max(y0 + 1, min(h, cy + half_h))
    return x0, y0, x1, y1


def crop_to_tensor_hwc(img: Image.Image, box: tuple[int, int, int, int]) -> np.ndarray:
    crop = img.crop(box).resize((IN_W, IN_H), Image.Resampling.BILINEAR)
    return np.asarray(crop, dtype=np.float32) / 255.0


class RouletteRoiNet(nn.Module):
    """CNN leve com pooling espacial (2x3) para preservar ordem esquerda->direita dos dígitos."""

    def __init__(self, num_classes: int = NUM_CLASSES):
        super().__init__()
        self.features = nn.Sequential(
            nn.Conv2d(3, 32, kernel_size=3, padding=1),
            nn.BatchNorm2d(32),
            nn.ReLU(inplace=True),
            nn.MaxPool2d(2),  # 32x48

            nn.Conv2d(32, 64, kernel_size=3, padding=1),
            nn.BatchNorm2d(64),
            nn.ReLU(inplace=True),
            nn.MaxPool2d(2),  # 16x24

            nn.Conv2d(64, 128, kernel_size=3, padding=1),
            nn.BatchNorm2d(128),
            nn.ReLU(inplace=True),
            nn.MaxPool2d(2),  # 8x12

            nn.Conv2d(128, 128, kernel_size=3, padding=1),
            nn.BatchNorm2d(128),
            nn.ReLU(inplace=True),
            nn.AdaptiveAvgPool2d((2, 3)),  # preserva posição esquerda/centro/direita e topo/base
        )
        self.classifier = nn.Sequential(
            nn.Flatten(),
            nn.Dropout(0.25),
            nn.Linear(128 * 2 * 3, 160),
            nn.ReLU(inplace=True),
            nn.Dropout(0.15),
            nn.Linear(160, num_classes),
        )

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        return self.classifier(self.features(x))


class RoiDataset(Dataset):
    def __init__(self, samples: list[tuple[np.ndarray, int]], augment: bool = False):
        self.samples = samples
        self.augment = augment

    def __len__(self) -> int:
        return len(self.samples)

    def __getitem__(self, idx: int) -> tuple[torch.Tensor, int]:
        hwc, label = self.samples[idx]
        arr = hwc.copy()

        if self.augment:
            # Deslocamento aleatório (simula pequenas variações de janela/DPI)
            dx = random.randint(-5, 5)
            dy = random.randint(-4, 4)
            if dx != 0 or dy != 0:
                shifted = np.zeros_like(arr)
                # Preenche borda com média do fundo para não criar faixa preta artificial
                shifted[:] = arr.mean(axis=(0, 1), keepdims=True)
                y0_s = max(0, -dy)
                y1_s = min(IN_H, IN_H - dy)
                x0_s = max(0, -dx)
                x1_s = min(IN_W, IN_W - dx)
                shifted[y0_s + dy:y1_s + dy, x0_s + dx:x1_s + dx] = arr[y0_s:y1_s, x0_s:x1_s]
                arr = shifted

            # Variação de brilho/contraste
            alpha = random.uniform(0.82, 1.18)
            beta = random.uniform(-0.08, 0.08)
            arr = np.clip(arr * alpha + beta, 0.0, 1.0)

            # Ruído leve
            if random.random() < 0.4:
                arr = np.clip(arr + np.random.normal(0.0, 0.02, arr.shape).astype(np.float32), 0.0, 1.0)

        chw = np.transpose(arr, (2, 0, 1))
        return torch.from_numpy(chw), label


def build_samples(analise_dir: Path) -> tuple[list[tuple[np.ndarray, int]], list[tuple[np.ndarray, int]]]:
    sys.path.insert(0, str(analise_dir))
    import monitor_roleta_ao_vivo as monitor

    data = np.load(analise_dir / "digit_templates.npz")
    templates = {k: data[k] for k in data.files}

    live_files = sorted(glob.glob(str(analise_dir / "capturas_ao_vivo" / "giro_*.png")))
    extra_files = sorted(glob.glob(str(analise_dir / "capturas" / "*.png")))

    by_class: dict[int, list[np.ndarray]] = defaultdict(list)
    neg_samples: list[np.ndarray] = []

    print(f"[info] Carregando e validando {len(live_files)} capturas ao vivo...", flush=True)
    verified = 0
    skipped_corrupt = 0
    for fpath in live_files:
        try:
            img = Image.open(fpath).convert("RGB")
        except Exception:
            skipped_corrupt += 1
            continue
        w, h = img.size
        det = monitor.detect_spin(img, templates)
        if det is not None and det[1] >= 0.82:
            num = int(det[0])
            roi_box = get_diamond_roi(w, h)
            by_class[num].append(crop_to_tensor_hwc(img, roi_box))
            verified += 1

            # Extrai 1 recorte negativo real de outra área da mesma tela (mesa / topo / lateral)
            if len(neg_samples) < 260:
                rx0, ry0, rx1, ry1 = roi_box
                rw, rh = rx1 - rx0, ry1 - ry0
                offsets = [
                    (int(w * 0.25), ry0),
                    (int(w * 0.72), ry0),
                    (int(w * 0.50) - rw // 2, int(h * 0.05)),
                    (int(w * 0.50) - rw // 2, int(h * 0.35)),
                    (int(w * 0.32), int(h * 0.55)),
                ]
                ox, oy = offsets[verified % len(offsets)]
                ox = max(0, min(w - rw - 1, ox))
                oy = max(0, min(h - rh - 1, oy))
                neg_samples.append(crop_to_tensor_hwc(img, (ox, oy, ox + rw, oy + rh)))

    # Verifica capturas extras (especialmente frames SEM losango na ROI real!)
    real_empty_rois = 0
    for fpath in extra_files[:200]:
        try:
            img = Image.open(fpath).convert("RGB")
            w, h = img.size
            det = monitor.detect_spin(img, templates)
            roi_box = get_diamond_roi(w, h)
            if det is None:
                neg_samples.append(crop_to_tensor_hwc(img, roi_box))
                real_empty_rois += 1
            elif det[1] >= 0.90:
                by_class[int(det[0])].append(crop_to_tensor_hwc(img, roi_box))
        except Exception:
            continue

    # Adiciona alguns fade-ins / telas escuras / uniformes na classe 'nenhum'
    rng = np.random.default_rng(42)
    for _ in range(30):
        base_color = rng.uniform(0.02, 0.35, size=(1, 1, 3)).astype(np.float32)
        noise = rng.normal(0.0, 0.03, size=(IN_H, IN_W, 3)).astype(np.float32)
        neg_samples.append(np.clip(base_color + noise, 0.0, 1.0))

    by_class[BG_CLASS] = neg_samples

    print(
        f"[info] Amostras verificadas: {sum(len(v) for k, v in by_class.items() if k < 37)} positivos (37 números) "
        f"+ {len(neg_samples)} negativos ({real_empty_rois} ROIs reais vazias).",
        flush=True,
    )

    missing = [n for n in range(37) if len(by_class[n]) == 0]
    if missing:
        raise RuntimeError(f"Números ausentes no dataset: {missing}")

    train_list: list[tuple[np.ndarray, int]] = []
    val_list: list[tuple[np.ndarray, int]] = []
    py_rng = random.Random(42)

    for cls_id in range(NUM_CLASSES):
        items = list(by_class[cls_id])
        py_rng.shuffle(items)
        n_val = max(1, int(round(len(items) * 0.18))) if len(items) >= 3 else 0
        for arr in items[:n_val]:
            val_list.append((arr, cls_id))
        for arr in items[n_val:]:
            train_list.append((arr, cls_id))

    return train_list, val_list


def export_onnx_with_metadata(model: nn.Module, out_path: Path) -> None:
    out_path.parent.mkdir(parents=True, exist_ok=True)
    model.eval()
    dummy = torch.randn(1, 3, IN_H, IN_W)

    torch.onnx.export(
        model,
        dummy,
        str(out_path),
        input_names=["images"],
        output_names=["logits"],
        opset_version=12,
        do_constant_folding=True,
        dynamo=False,
    )

    onnx_model = onnx.load(str(out_path))
    names_dict = {i: str(i) for i in range(37)}
    names_dict[BG_CLASS] = "nenhum"

    meta = {
        "names": repr(names_dict),
        "input_region": "roi_diamond",
        "task": "classify",
        "author": "DanielFSDev",
        "description": "KORVUS IA Casino - Classificador CNN Roleta Europeia (0..36 + nenhum)",
    }
    for k, v in meta.items():
        entry = onnx_model.metadata_props.add()
        entry.key = k
        entry.value = v

    onnx.checker.check_model(onnx_model)
    onnx.save(onnx_model, str(out_path))


def validate_onnx(onnx_path: Path, val_samples: list[tuple[np.ndarray, int]]) -> tuple[float, float]:
    sess = ort.InferenceSession(str(onnx_path), providers=["CPUExecutionProvider"])
    inp_name = sess.get_inputs()[0].name
    correct = 0
    pos_correct = 0
    pos_total = 0
    neg_correct = 0
    neg_total = 0

    t0 = time.perf_counter()
    for arr, label in val_samples:
        x = np.transpose(arr, (2, 0, 1))[None, ...]
        logits = sess.run(None, {inp_name: x})[0][0]
        pred = int(np.argmax(logits))
        if pred == label:
            correct += 1
        if label == BG_CLASS:
            neg_total += 1
            if pred == label:
                neg_correct += 1
        else:
            pos_total += 1
            if pred == label:
                pos_correct += 1
    elapsed_ms = (time.perf_counter() - t0) * 1000.0 / max(1, len(val_samples))

    acc = correct / max(1, len(val_samples))
    pos_acc = pos_correct / max(1, pos_total)
    neg_acc = neg_correct / max(1, neg_total)
    print(f"\n=== Validação ONNX ({onnx_path.name}) ===")
    print(f"  Tamanho      : {onnx_path.stat().st_size / 1024:.1f} KB")
    print(f"  Entrada      : {sess.get_inputs()[0].name} {sess.get_inputs()[0].shape}")
    print(f"  Saída        : {sess.get_outputs()[0].name} {sess.get_outputs()[0].shape}")
    print(f"  Metadados    : input_region={sess.get_modelmeta().custom_metadata_map.get('input_region')}")
    print(f"  Acurácia Val : {acc:.2%} ({correct}/{len(val_samples)})")
    print(f"    Números    : {pos_acc:.2%} ({pos_correct}/{pos_total})")
    print(f"    Negativos  : {neg_acc:.2%} ({neg_correct}/{neg_total})")
    print(f"  Latência CPU : {elapsed_ms:.2f} ms/frame")
    return acc, elapsed_ms


def main() -> None:
    parser = argparse.ArgumentParser(description="Treina e exporta KORVUS-CASINO-ROLETA.onnx")
    parser.add_argument("--analise-dir", type=Path, default=DEFAULT_ANALISE_DIR)
    parser.add_argument("--epochs", type=int, default=35)
    parser.add_argument("--batch", type=int, default=48)
    parser.add_argument("--out", type=Path, default=OUTPUT_ONNX)
    args = parser.parse_args()

    torch.manual_seed(42)
    np.random.seed(42)
    random.seed(42)

    train_samples, val_samples = build_samples(args.analise_dir)
    print(f"[info] Split: train={len(train_samples)}, val={len(val_samples)}", flush=True)

    # Sampler balanceado para que números raros tenham o mesmo peso dos frequentes
    class_counts = Counter(lbl for _, lbl in train_samples)
    sample_weights = [1.0 / class_counts[lbl] for _, lbl in train_samples]
    sampler = WeightedRandomSampler(sample_weights, num_samples=max(len(train_samples), 1400), replacement=True)

    train_loader = DataLoader(RoiDataset(train_samples, augment=True), batch_size=args.batch, sampler=sampler)
    val_loader = DataLoader(RoiDataset(val_samples, augment=False), batch_size=64, shuffle=False)

    model = RouletteRoiNet(NUM_CLASSES)
    optimizer = torch.optim.AdamW(model.parameters(), lr=1.8e-3, weight_decay=1e-4)
    scheduler = torch.optim.lr_scheduler.CosineAnnealingLR(optimizer, T_max=args.epochs)
    criterion = nn.CrossEntropyLoss(label_smoothing=0.03)

    best_val_acc = 0.0
    best_state = None

    for epoch in range(1, args.epochs + 1):
        model.train()
        total_loss = 0.0
        for x, y in train_loader:
            optimizer.zero_grad()
            logits = model(x)
            loss = criterion(logits, y)
            loss.backward()
            optimizer.step()
            total_loss += float(loss.item()) * len(y)
        scheduler.step()

        model.eval()
        val_correct = 0
        val_total = 0
        with torch.no_grad():
            for x, y in val_loader:
                preds = model(x).argmax(dim=1)
                val_correct += int((preds == y).sum().item())
                val_total += len(y)
        val_acc = val_correct / max(1, val_total)

        if val_acc >= best_val_acc:
            best_val_acc = val_acc
            best_state = {k: v.detach().cpu().clone() for k, v in model.state_dict().items()}

        if epoch == 1 or epoch % 5 == 0 or epoch == args.epochs:
            print(
                f"  Epoch {epoch:02d}/{args.epochs} | loss={total_loss/len(train_loader.dataset):.4f} | "
                f"val_acc={val_acc:.2%} (best={best_val_acc:.2%})",
                flush=True,
            )

    if best_state is not None:
        model.load_state_dict(best_state)

    export_onnx_with_metadata(model, args.out)
    validate_onnx(args.out, val_samples)

    # Copia também para a pasta Release se já existir
    rel_dest = REPO_ROOT / "src" / "Korvus" / "bin" / "Release" / "net8.0-windows" / "bin" / "models" / "casino" / args.out.name
    if rel_dest.parent.parent.exists():
        rel_dest.parent.mkdir(parents=True, exist_ok=True)
        import shutil
        shutil.copy2(args.out, rel_dest)
        print(f"[ok] Copiado também para Release: {rel_dest}")


if __name__ == "__main__":
    main()
