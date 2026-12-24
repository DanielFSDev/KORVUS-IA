"""
Rotulador Rápido Offline para KORVUS-ROBRUN.onnx (OpenCV)
=========================================================
Abre as imagens coletadas em zoom 2x para desenhar caixas YOLO rapidamente,
sem precisar subir para sites externos.

Classes (compatíveis com PredictionFilter do KORVUS IA):
  1 -> player       (verde)    Jogador a pé
  2 -> player_car   (ciano)    Cabeça/ombros de jogador DENTRO do carro
  3 -> head         (vermelho) Cabeça (opcional)
  4 -> animal       (laranja)  Distração — ignorada automaticamente pelo KORVUS
  5 -> statue       (roxo)     Distração — ignorada automaticamente pelo KORVUS

Controles:
  Arrastar botão esquerdo  -> Desenha caixa na classe ativa
  Teclas 1..5              -> Troca classe ativa
  Z                        -> Desfaz última caixa
  C                        -> Limpa todas as caixas (salva como negativo)
  Enter / Espaço / D       -> Salva e vai para próxima imagem
  A                        -> Volta para imagem anterior
  Backspace / Delete       -> Apaga imagem ruim (e label)
  Esc / Q                  -> Salva e sai
"""

from __future__ import annotations

import argparse
from pathlib import Path

import cv2
import numpy as np

SCRIPT_DIR = Path(__file__).resolve().parent
REPO_ROOT = SCRIPT_DIR.parent.parent
RAW_DIR = SCRIPT_DIR / "dataset" / "raw"

CLASSES = {
    0: ("player", (60, 220, 90)),       # BGR verde
    1: ("player_car", (235, 220, 40)),  # BGR ciano
    2: ("head", (70, 70, 245)),         # BGR vermelho
    3: ("animal", (30, 155, 255)),      # BGR laranja
    4: ("statue", (220, 90, 200)),      # BGR roxo
}


def load_labels(txt_path: Path) -> list[tuple[int, float, float, float, float]]:
    boxes = []
    if not txt_path.exists():
        return boxes
    for line in txt_path.read_text(encoding="utf-8").splitlines():
        parts = line.strip().split()
        if len(parts) != 5:
            continue
        try:
            cid = int(parts[0])
            cx, cy, bw, bh = map(float, parts[1:])
            boxes.append((cid, cx, cy, bw, bh))
        except ValueError:
            continue
    return boxes


def save_labels(txt_path: Path, boxes: list[tuple[int, float, float, float, float]]) -> None:
    lines = [f"{cid} {cx:.6f} {cy:.6f} {bw:.6f} {bh:.6f}" for cid, cx, cy, bw, bh in boxes]
    txt_path.write_text(("\n".join(lines) + "\n") if lines else "", encoding="utf-8")


def resolve_label_path(img_path: Path) -> Path:
    if img_path.parent.name.lower() == "diagnostics":
        lbl_dir = img_path.parent / "labels"
        lbl_dir.mkdir(parents=True, exist_ok=True)
        return lbl_dir / f"{img_path.stem}.txt"
    return img_path.with_suffix(".txt")


def collect_target_images(mode: str, only_unlabeled: bool) -> list[Path]:
    folders = []
    if mode in ("all", "pe"):
        folders.append(RAW_DIR / "positivos_pe")
    if mode in ("all", "carro"):
        folders.append(RAW_DIR / "positivos_carro")
    if mode == "negativos":
        folders.append(RAW_DIR / "negativos")
    if mode == "diagnostics":
        for cfg in ("Release", "Debug"):
            folders.append(REPO_ROOT / "src" / "Korvus" / "bin" / cfg / "net8.0-windows" / "bin" / "diagnostics")

    imgs: list[Path] = []
    for folder in folders:
        if not folder.exists():
            continue
        for p in sorted(folder.iterdir()):
            if p.suffix.lower() not in {".jpg", ".jpeg", ".png"}:
                continue
            if only_unlabeled and resolve_label_path(p).exists():
                continue
            imgs.append(p)
    return imgs


def main() -> None:
    parser = argparse.ArgumentParser(description="Rotulador rápido offline para KORVUS-ROBRUN")
    parser.add_argument("--pasta", choices=["all", "pe", "carro", "negativos", "diagnostics"], default="all")
    parser.add_argument("--somente-novas", action="store_true", help="Pula imagens que já possuem .txt")
    parser.add_argument("--zoom", type=float, default=2.0, help="Fator de zoom na janela (padrão: 2.0)")
    args = parser.parse_args()

    images = collect_target_images(args.pasta, args.somente_novas)
    if not images:
        print("Nenhuma imagem encontrada para rotular. Rode coletar_dataset.py primeiro!")
        return

    win_name = "KORVUS-ROBRUN Rotulador (1:player 2:player_car 3:head 4:animal 5:statue | Z:undo D/Space:next Esc:sair)"
    cv2.namedWindow(win_name, cv2.WINDOW_AUTOSIZE)

    idx = 0
    active_cls = 0
    drawing = False
    start_pt = (0, 0)
    cur_pt = (0, 0)
    boxes: list[tuple[int, float, float, float, float]] = []
    img_w = img_h = 416
    disp_w = disp_h = 832

    def on_mouse(event, x, y, flags, param):
        nonlocal drawing, start_pt, cur_pt
        x = max(0, min(disp_w - 1, x))
        y = max(0, min(disp_h - 1, y))
        if event == cv2.EVENT_LBUTTONDOWN:
            drawing = True
            start_pt = (x, y)
            cur_pt = (x, y)
        elif event == cv2.EVENT_MOUSEMOVE and drawing:
            cur_pt = (x, y)
        elif event == cv2.EVENT_LBUTTONUP and drawing:
            drawing = False
            cur_pt = (x, y)
            x0, x1 = sorted([start_pt[0], cur_pt[0]])
            y0, y1 = sorted([start_pt[1], cur_pt[1]])
            if (x1 - x0) >= 6 and (y1 - y0) >= 6:
                cx = ((x0 + x1) * 0.5) / disp_w
                cy = ((y0 + y1) * 0.5) / disp_h
                bw = (x1 - x0) / disp_w
                bh = (y1 - y0) / disp_h
                boxes.append((active_cls, cx, cy, bw, bh))

    cv2.setMouseCallback(win_name, on_mouse)

    while 0 <= idx < len(images):
        img_path = images[idx]
        txt_path = resolve_label_path(img_path)
        if img_path.parent.name == "positivos_carro" and active_cls == 0 and not txt_path.exists():
            active_cls = 1  # Facilita ao rotular pasta de carros

        raw = cv2.imread(str(img_path))
        if raw is None:
            idx += 1
            continue

        img_h, img_w = raw.shape[:2]
        disp_w = int(round(img_w * args.zoom))
        disp_h = int(round(img_h * args.zoom))
        base = cv2.resize(raw, (disp_w, disp_h), interpolation=cv2.INTER_LINEAR)
        boxes = load_labels(txt_path)

        while True:
            canvas = base.copy()
            for cid, cx, cy, bw, bh in boxes:
                name, color = CLASSES.get(cid, (f"cls_{cid}", (255, 255, 255)))
                x0 = int(round((cx - bw / 2) * disp_w))
                y0 = int(round((cy - bh / 2) * disp_h))
                x1 = int(round((cx + bw / 2) * disp_w))
                y1 = int(round((cy + bh / 2) * disp_h))
                cv2.rectangle(canvas, (x0, y0), (x1, y1), color, 2)
                cv2.putText(canvas, name, (x0, max(14, y0 - 4)), cv2.FONT_HERSHEY_SIMPLEX, 0.5, color, 1, cv2.LINE_AA)

            if drawing:
                _, color = CLASSES[active_cls]
                cv2.rectangle(canvas, start_pt, cur_pt, color, 1)

            # Barra superior de status
            cls_name, cls_color = CLASSES[active_cls]
            hud = f"[{idx+1}/{len(images)}] {img_path.parent.name}/{img_path.name} | Classe: [{active_cls+1}] {cls_name} | Caixas: {len(boxes)}"
            cv2.rectangle(canvas, (0, 0), (disp_w, 28), (15, 15, 20), -1)
            cv2.putText(canvas, hud, (8, 19), cv2.FONT_HERSHEY_SIMPLEX, 0.52, cls_color, 1, cv2.LINE_AA)

            cv2.imshow(win_name, canvas)
            key = cv2.waitKey(20) & 0xFF
            if key == 255:
                continue
            if key in (27, ord("q"), ord("Q")):
                save_labels(txt_path, boxes)
                cv2.destroyAllWindows()
                print("Rotulação salva. Até logo!")
                return
            if key in (ord("1"), ord("2"), ord("3"), ord("4"), ord("5")):
                active_cls = key - ord("1")
            elif key in (ord("z"), ord("Z")) and boxes:
                boxes.pop()
            elif key in (ord("c"), ord("C")):
                boxes.clear()
            elif key in (13, 32, ord("d"), ord("D")):  # Enter / Space / D
                save_labels(txt_path, boxes)
                idx += 1
                break
            elif key in (ord("a"), ord("A")):
                save_labels(txt_path, boxes)
                idx = max(0, idx - 1)
                break
            elif key == 8:  # Backspace = apagar imagem ruim
                img_path.unlink(missing_ok=True)
                txt_path.unlink(missing_ok=True)
                images.pop(idx)
                break

    cv2.destroyAllWindows()
    print("Todas as imagens foram revisadas!")


if __name__ == "__main__":
    main()
