"""
Treino e Exportação do KORVUS-ROBRUN.onnx (Local)
=================================================
Treina YOLO11n (ou YOLOv8n) com aumentos de oclusão (carros, muros, noite/dia),
exporta no formato exato aceito pelo AIManager do KORVUS IA (nms=False, [1, 4+C, N]),
valida o ONNX gerado e copia para models/KORVUS-ROBRUN.onnx.

Pré-requisito para treino local:
  pip install ultralytics onnx onnxslim

Observação: em PCs com GPU AMD (ex.: RX 7600 sem CUDA), o treino local roda na CPU.
Para treinar em ~5 min usando GPU T4 gratuita, use preparar_dataset.py --zip + colab_treino_robrun.ipynb.
"""

from __future__ import annotations

import argparse
import shutil
import sys
from pathlib import Path

SCRIPT_DIR = Path(__file__).resolve().parent
REPO_ROOT = SCRIPT_DIR.parent.parent
DEFAULT_DATA_YAML = SCRIPT_DIR / "dataset" / "yolo" / "data.yaml"
OUTPUT_MODEL_NAME = "KORVUS-ROBRUN.onnx"


def verify_korvus_onnx(onnx_path: Path, expected_size: int) -> None:
    import onnxruntime as ort

    sess = ort.InferenceSession(str(onnx_path), providers=["CPUExecutionProvider"])
    inp = sess.get_inputs()[0]
    out = sess.get_outputs()[0]
    meta = sess.get_modelmeta().custom_metadata_map

    print("\n=== Validação de Compatibilidade KORVUS IA ===")
    print(f"  Arquivo  : {onnx_path}")
    print(f"  Entrada  : {inp.name} {inp.shape}")
    print(f"  Saída    : {out.name} {out.shape}")
    print(f"  Classes  : {meta.get('names', 'AUSENTE')}")

    if inp.name != "images":
        raise RuntimeError(f"Nome da entrada esperado 'images', encontrado '{inp.name}'")
    if inp.type != "tensor(float)":
        raise RuntimeError(f"Tipo de entrada esperado 'tensor(float)' (FP32 I/O), encontrado '{inp.type}'")
    if len(inp.shape) != 4 or inp.shape[2] != expected_size or inp.shape[3] != expected_size:
        raise RuntimeError(f"Entrada esperada [1, 3, {expected_size}, {expected_size}], encontrada {inp.shape}")
    if len(out.shape) != 3 or out.shape[1] < 5:
        raise RuntimeError(f"Saída esperada [1, 4+C, N] (nms=False), encontrada {out.shape}")
    if "names" not in meta:
        raise RuntimeError("Metadado 'names' ausente no ONNX!")

    print("  Status   : OK — 100% compatível com KORVUS IA (AIManager + DirectML)!")


def convert_onnx_weights_to_fp16(onnx_path: Path) -> None:
    """Converte operações internas para FP16 mantendo entrada/saída em FP32 (compatível com AIManager)."""
    import onnx
    try:
        from onnxconverter_common import float16 as fp16_mod
    except ImportError:
        from onnxruntime.transformers import float16 as fp16_mod

    model = onnx.load(str(onnx_path))
    model_fp16 = fp16_mod.convert_float_to_float16(model, keep_io_types=True)
    onnx.save(model_fp16, str(onnx_path))
    print(f"[ok] Pesos internos convertidos para FP16 (I/O FP32 preservado): {onnx_path.name}")


def main() -> None:
    parser = argparse.ArgumentParser(description="Treina e exporta KORVUS-ROBRUN.onnx")
    parser.add_argument("--data", type=Path, default=DEFAULT_DATA_YAML, help="Caminho para data.yaml")
    parser.add_argument("--base", type=str, default="yolo11n.pt", help="Modelo base (yolo11n.pt ou yolov8n.pt)")
    parser.add_argument("--imgsz", type=int, default=320, help="Resolução principal do modelo (320 rápido p/ PvP ou 416/640)")
    parser.add_argument("--also-export-416", action="store_true", help="Exporta também uma cópia em 416px (KORVUS-ROBRUN-416.onnx) p/ comparação A/B")
    parser.add_argument("--half", action="store_true", help="Exporta ONNX em FP16 (mais rápido em GPU/DirectML; requer GPU compatível na exportação)")
    parser.add_argument("--epochs", type=int, default=100, help="Número de épocas")
    parser.add_argument("--batch", type=int, default=16, help="Batch size")
    parser.add_argument("--device", type=str, default="auto", help="Dispositivo: auto, cpu, 0")
    args = parser.parse_args()

    if not args.data.exists():
        print(f"[ERRO] {args.data} não encontrado. Rode preparar_dataset.py primeiro!")
        sys.exit(1)

    try:
        import torch
        from ultralytics import YOLO
    except ImportError as exc:
        print(f"[ERRO] Dependência ausente: {exc}")
        print("Instale com: pip install ultralytics onnx onnxslim")
        sys.exit(1)

    device = args.device
    if device == "auto":
        device = "0" if torch.cuda.is_available() else "cpu"

    print(f"[info] Iniciando treino: base={args.base}, imgsz={args.imgsz}, epochs={args.epochs}, device={device}")
    model = YOLO(args.base)

    results = model.train(
        data=str(args.data),
        imgsz=args.imgsz,
        epochs=args.epochs,
        batch=args.batch,
        device=device,
        project=str(SCRIPT_DIR / "runs"),
        name="robrun",
        exist_ok=True,
        patience=25,
        cos_lr=True,
        # Augmentations calibrados para ROB RUN (CQB colado, oclusão de carro, dia/noite, variação de distância)
        mosaic=1.0,
        close_mosaic=15,
        mixup=0.10,
        copy_paste=0.15,
        erasing=0.25,
        hsv_h=0.015,
        hsv_s=0.6,
        hsv_v=0.50,
        scale=0.65,
        translate=0.1,
        fliplr=0.5,
        degrees=5.0,
        workers=4 if device != "cpu" else 2,
    )

    best_pt = Path(results.save_dir) / "weights" / "best.pt"
    if not best_pt.exists():
        raise FileNotFoundError(f"best.pt não encontrado em {best_pt}")

    print(f"\n[info] Exportando {best_pt} -> ONNX (opset=12, nms=False, imgsz={args.imgsz}, fp16={args.half})...")
    best_model = YOLO(str(best_pt))
    exported = Path(
        best_model.export(
            format="onnx",
            imgsz=args.imgsz,
            opset=12,
            simplify=True,
            dynamic=False,
            nms=False,
        )
    )
    if args.half:
        convert_onnx_weights_to_fp16(exported)

    verify_korvus_onnx(exported, args.imgsz)

    dest_repo = REPO_ROOT / "models" / OUTPUT_MODEL_NAME
    dest_repo.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(exported, dest_repo)
    print(f"[ok] Copiado para: {dest_repo}")

    dest_release = REPO_ROOT / "src" / "Korvus" / "bin" / "Release" / "net8.0-windows" / "bin" / "models" / OUTPUT_MODEL_NAME
    if dest_release.parent.exists():
        shutil.copy2(exported, dest_release)
        print(f"[ok] Copiado para Release pronto: {dest_release}")

    if args.also_export_416 and args.imgsz != 416:
        print("\n[info] Exportando versão extra 416px (KORVUS-ROBRUN-416.onnx)...")
        exp416 = Path(
            YOLO(str(best_pt)).export(
                format="onnx",
                imgsz=416,
                opset=12,
                simplify=True,
                dynamic=False,
                nms=False,
            )
        )
        if args.half:
            convert_onnx_weights_to_fp16(exp416)
        verify_korvus_onnx(exp416, 416)
        extra_name = "KORVUS-ROBRUN-416.onnx"
        shutil.copy2(exp416, REPO_ROOT / "models" / extra_name)
        if dest_release.parent.exists():
            shutil.copy2(exp416, dest_release.parent / extra_name)
        print(f"[ok] Versão 416px salva como {extra_name} para Comparação A/B.")


if __name__ == "__main__":
    main()
