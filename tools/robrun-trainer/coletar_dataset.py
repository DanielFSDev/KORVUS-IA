"""
Coletor de Dataset para KORVUS-ROBRUN.onnx (ROB RUN)
====================================================
Captura recortes centrais 416x416 (ou tamanho configurado) diretamente da janela
do ROB RUN via Win32 PrintWindow, usando atalhos globais enquanto você joga:

  F6  -> Salva em positivos_pe/      (jogadores a pé)
  F7  -> Salva em positivos_carro/   (jogadores DENTRO de carros)
  F8  -> Salva em negativos/         (HARD NEGATIVES: animais, estátuas, carros vazios, props — gera .txt vazio automaticamente!)
  F9  -> Liga/Desliga captura automática a cada 1.5s (usa a categoria atual: F6/F7/F8)
  F10 -> Encerra e exibe o resumo de balanceamento do dataset

Opcional:
  --prelabel   Usa models/KORVUS-V3.onnx para gerar rascunhos de caixas em positivos_pe/
               (nunca gera caixas em negativos/).
  --size 416   Tamanho do recorte central (padrão: 416; também suporta 640).
  --window "ROB RUN"   Título da janela alvo.
"""

from __future__ import annotations

import argparse
import ctypes
import ctypes.wintypes as wt
import os
import sys
import time
import winsound
from datetime import datetime
from pathlib import Path

import numpy as np
from PIL import Image

SCRIPT_DIR = Path(__file__).resolve().parent
REPO_ROOT = SCRIPT_DIR.parent.parent
RAW_DIR = SCRIPT_DIR / "dataset" / "raw"

CATEGORIES = {
    "pe": RAW_DIR / "positivos_pe",
    "carro": RAW_DIR / "positivos_carro",
    "negativo": RAW_DIR / "negativos",
}

# Win32 constants
VK_F6 = 0x75
VK_F7 = 0x76
VK_F8 = 0x77
VK_F9 = 0x78
VK_F10 = 0x79
DESKTOP_ENUM_ACCESS = 0x0041

user32 = ctypes.windll.user32
gdi32 = ctypes.windll.gdi32
_dpi_set = False


def _ensure_dpi_aware() -> None:
    global _dpi_set
    if not _dpi_set:
        try:
            user32.SetProcessDPIAware()
        except Exception:
            pass
        _dpi_set = True


class BITMAPINFOHEADER(ctypes.Structure):
    _fields_ = [
        ("biSize", wt.DWORD), ("biWidth", wt.LONG), ("biHeight", wt.LONG),
        ("biPlanes", wt.WORD), ("biBitCount", wt.WORD), ("biCompression", wt.DWORD),
        ("biSizeImage", wt.DWORD), ("biXPelsPerMeter", wt.LONG), ("biYPelsPerMeter", wt.LONG),
        ("biClrUsed", wt.DWORD), ("biClrImportant", wt.DWORD),
    ]


class BITMAPINFO(ctypes.Structure):
    _fields_ = [("bmiHeader", BITMAPINFOHEADER), ("bmiColors", wt.DWORD * 3)]


ENUM_PROC = ctypes.WINFUNCTYPE(wt.BOOL, wt.HWND, wt.LPARAM)
user32.OpenDesktopW.argtypes = [wt.LPCWSTR, wt.DWORD, wt.BOOL, wt.DWORD]
user32.OpenDesktopW.restype = wt.HANDLE
user32.CloseDesktop.argtypes = [wt.HANDLE]
user32.CloseDesktop.restype = wt.BOOL
user32.EnumDesktopWindows.argtypes = [wt.HANDLE, ENUM_PROC, wt.LPARAM]
user32.EnumDesktopWindows.restype = wt.BOOL
user32.IsWindowVisible.argtypes = [wt.HWND]
user32.IsWindowVisible.restype = wt.BOOL
user32.GetWindowTextW.argtypes = [wt.HWND, wt.LPWSTR, ctypes.c_int]
user32.GetWindowTextW.restype = ctypes.c_int
user32.GetClassNameW.argtypes = [wt.HWND, wt.LPWSTR, ctypes.c_int]
user32.GetClassNameW.restype = ctypes.c_int
user32.GetWindowRect.argtypes = [wt.HWND, ctypes.POINTER(wt.RECT)]
user32.GetWindowRect.restype = wt.BOOL
user32.PrintWindow.argtypes = [wt.HWND, wt.HDC, wt.UINT]
user32.PrintWindow.restype = wt.BOOL
user32.GetAsyncKeyState.argtypes = [ctypes.c_int]
user32.GetAsyncKeyState.restype = ctypes.c_short

gdi32.CreateCompatibleDC.argtypes = [wt.HDC]
gdi32.CreateCompatibleDC.restype = wt.HDC
gdi32.CreateDIBSection.argtypes = [
    wt.HDC, ctypes.POINTER(BITMAPINFO), wt.UINT,
    ctypes.POINTER(ctypes.c_void_p), wt.HANDLE, wt.DWORD,
]
gdi32.CreateDIBSection.restype = wt.HBITMAP
gdi32.SelectObject.argtypes = [wt.HDC, wt.HGDIOBJ]
gdi32.SelectObject.restype = wt.HGDIOBJ
gdi32.DeleteObject.argtypes = [wt.HGDIOBJ]
gdi32.DeleteObject.restype = wt.BOOL
gdi32.DeleteDC.argtypes = [wt.HDC]
gdi32.DeleteDC.restype = wt.BOOL


def capture_window(target_title: str, target_class: str = "UnityWndClass") -> Image.Image | None:
    _ensure_dpi_aware()
    needle = target_title.strip().upper()
    result: list[Image.Image | None] = [None]
    hdesk = user32.OpenDesktopW("Default", 0, False, DESKTOP_ENUM_ACCESS)
    if not hdesk:
        return None
    try:
        buf = ctypes.create_unicode_buffer(256)
        cls = ctypes.create_unicode_buffer(256)

        def cb(hwnd, _):
            if user32.IsWindowVisible(hwnd):
                user32.GetWindowTextW(hwnd, buf, 256)
                user32.GetClassNameW(hwnd, cls, 256)
                title = buf.value.strip().upper()
                match_title = title == needle or (needle in title)
                match_cls = (not target_class) or (cls.value == target_class)
                if match_title and (match_cls or title == needle):
                    rect = wt.RECT()
                    if user32.GetWindowRect(hwnd, ctypes.byref(rect)):
                        w, h = rect.right - rect.left, rect.bottom - rect.top
                        if w > 200 and h > 200:
                            hdc_mem = gdi32.CreateCompatibleDC(None)
                            if hdc_mem:
                                bmi = BITMAPINFO()
                                bmi.bmiHeader.biSize = ctypes.sizeof(BITMAPINFOHEADER)
                                bmi.bmiHeader.biWidth = w
                                bmi.bmiHeader.biHeight = -h
                                bmi.bmiHeader.biPlanes = 1
                                bmi.bmiHeader.biBitCount = 32
                                bmi.bmiHeader.biCompression = 0
                                bits = ctypes.c_void_p()
                                hbmp = gdi32.CreateDIBSection(
                                    hdc_mem, ctypes.byref(bmi), 0, ctypes.byref(bits), None, 0
                                )
                                if hbmp and bits.value:
                                    old = gdi32.SelectObject(hdc_mem, hbmp)
                                    try:
                                        if user32.PrintWindow(hwnd, hdc_mem, 2) or user32.PrintWindow(hwnd, hdc_mem, 0):
                                            raw = ctypes.string_at(bits.value, w * h * 4)
                                            result[0] = Image.frombuffer("RGB", (w, h), raw, "raw", "BGRX", 0, 1).copy()
                                    finally:
                                        gdi32.SelectObject(hdc_mem, old)
                                        gdi32.DeleteObject(hbmp)
                                gdi32.DeleteDC(hdc_mem)
                            return False
            return True

        user32.EnumDesktopWindows(hdesk, ENUM_PROC(cb), 0)
    finally:
        user32.CloseDesktop(hdesk)
    return result[0]


def crop_center(img: Image.Image, size: int) -> Image.Image:
    w, h = img.size
    crop_w = min(w, size)
    crop_h = min(h, size)
    x0 = (w - crop_w) // 2
    y0 = (h - crop_h) // 2
    cropped = img.crop((x0, y0, x0 + crop_w, y0 + crop_h))
    if cropped.size != (size, size):
        cropped = cropped.resize((size, size), Image.Resampling.BILINEAR)
    return cropped


def compute_dhash64(img: Image.Image) -> int:
    """Hash perceptual 64-bit (dHash 9x8) para ignorar frames quase idênticos no modo burst."""
    gray = img.convert("L").resize((9, 8), Image.Resampling.BILINEAR)
    arr = np.asarray(gray, dtype=np.int16)
    diff = arr[:, :-1] > arr[:, 1:]
    bits = diff.flatten()
    h = 0
    for i, b in enumerate(bits):
        if b:
            h |= 1 << i
    return h


def is_near_duplicate(candidate_hash: int, recent_hashes: list[int], max_hamming: int) -> bool:
    if max_hamming < 0:
        return False
    return any((candidate_hash ^ prev).bit_count() <= max_hamming for prev in recent_hashes)


class OptionalPrelabeler:
    """Usa KORVUS-V3.onnx para gerar rascunho de caixas (classe 0 = player) em positivos_pe/."""

    def __init__(self, model_path: Path, min_conf: float = 0.45):
        import onnxruntime as ort

        self.session = ort.InferenceSession(str(model_path), providers=["CPUExecutionProvider"])
        inp = self.session.get_inputs()[0]
        self.input_name = inp.name
        dim_h = inp.shape[2] if len(inp.shape) >= 4 else None
        self.img_size = int(dim_h) if isinstance(dim_h, int) and dim_h > 0 else 320
        self.min_conf = min_conf

    def predict_yolo_lines(self, crop: Image.Image, default_class_id: int = 0) -> list[str]:
        resized = crop.resize((self.img_size, self.img_size), Image.Resampling.BILINEAR)
        arr = np.asarray(resized, dtype=np.float32) / 255.0
        nchw = np.transpose(arr, (2, 0, 1))[None, ...]
        out = self.session.run(None, {self.input_name: nchw})[0]
        # Shape: (1, 4+C, N)
        preds = out[0]
        if preds.shape[0] < preds.shape[1]:
            preds = preds.T  # (N, 4+C)
        boxes = []
        for row in preds:
            cx, cy, bw, bh = row[:4]
            scores = row[4:]
            best_cid = int(np.argmax(scores))
            conf = float(scores[best_cid])
            if conf < self.min_conf or bw <= 4 or bh <= 6:
                continue
            cid = best_cid if scores.shape[0] > 1 else default_class_id
            boxes.append((conf, cx / self.img_size, cy / self.img_size, bw / self.img_size, bh / self.img_size, cid))
        boxes.sort(key=lambda b: b[0], reverse=True)
        kept = []
        for b in boxes:
            if all(_iou(b, k) < 0.45 for k in kept):
                kept.append(b)
                if len(kept) >= 8:
                    break
        lines = []
        for _, cx, cy, bw, bh, cid in kept:
            cx = min(max(cx, 0.0), 1.0)
            cy = min(max(cy, 0.0), 1.0)
            bw = min(max(bw, 0.0), 1.0)
            bh = min(max(bh, 0.0), 1.0)
            lines.append(f"{cid} {cx:.6f} {cy:.6f} {bw:.6f} {bh:.6f}")
        return lines


def _iou(a, b) -> float:
    ax0, ay0, ax1, ay1 = a[1] - a[3] / 2, a[2] - a[4] / 2, a[1] + a[3] / 2, a[2] + a[4] / 2
    bx0, by0, bx1, by1 = b[1] - b[3] / 2, b[2] - b[4] / 2, b[1] + b[3] / 2, b[2] + b[4] / 2
    iw = max(0.0, min(ax1, bx1) - max(ax0, bx0))
    ih = max(0.0, min(ay1, by1) - max(ay0, by0))
    inter = iw * ih
    union = a[3] * a[4] + b[3] * b[4] - inter
    return inter / union if union > 1e-6 else 0.0


def beep(freq: int, dur_ms: int = 75) -> None:
    try:
        winsound.Beep(freq, dur_ms)
    except Exception:
        pass


def count_images(folder: Path) -> int:
    if not folder.exists():
        return 0
    return sum(1 for p in folder.iterdir() if p.suffix.lower() in {".jpg", ".jpeg", ".png"})


def print_summary() -> None:
    n_pe = count_images(CATEGORIES["pe"])
    n_car = count_images(CATEGORIES["carro"])
    n_neg = count_images(CATEGORIES["negativo"])
    total = n_pe + n_car + n_neg
    print("\n=== Resumo do Dataset Coletado ===")
    print(f"  positivos_pe/    : {n_pe:4d}  (meta sugerida: 200-350)")
    print(f"  positivos_carro/ : {n_car:4d}  (meta sugerida: 150-250)")
    print(f"  negativos/       : {n_neg:4d}  (meta sugerida: 150-250 — animais, estátuas, carros vazios)")
    print(f"  TOTAL            : {total:4d}")
    if total > 0:
        print(f"  Proporção atual  : pé={n_pe/total:.0%} | carro={n_car/total:.0%} | negativos={n_neg/total:.0%}")
    print("==================================\n")


def save_sample(
    category: str,
    size: int,
    target_window: str,
    target_class: str,
    prelabeler: OptionalPrelabeler | None,
    recent_hashes: list[int],
    dedup_threshold: int,
    is_burst: bool = False,
) -> bool:
    img = capture_window(target_window, target_class)
    if img is None:
        print(f"[aviso] Janela '{target_window}' não encontrada.", flush=True)
        beep(320, 120)
        return False

    crop = crop_center(img, size)
    if dedup_threshold >= 0:
        h = compute_dhash64(crop)
        if is_burst and is_near_duplicate(h, recent_hashes, dedup_threshold):
            print(f"[{datetime.now().strftime('%H:%M:%S')}] [dedup] Frame repetido ignorado (dHash <= {dedup_threshold}).", flush=True)
            return False
        recent_hashes.append(h)
        if len(recent_hashes) > 32:
            del recent_hashes[0]

    folder = CATEGORIES[category]
    folder.mkdir(parents=True, exist_ok=True)

    ts = datetime.now().strftime("%Y%m%d_%H%M%S_%f")[:-3]
    stem = f"{category}_{ts}"
    img_path = folder / f"{stem}.jpg"
    crop.save(img_path, quality=95)

    lbl_path = folder / f"{stem}.txt"
    extra = ""
    if category == "negativo":
        # Hard negative: arquivo .txt vazio ensina o YOLO que não há inimigos na imagem
        lbl_path.write_text("", encoding="utf-8")
        extra = " (label vazio salvo)"
        beep(660, 70)
    elif category in ("pe", "carro") and prelabeler is not None:
        default_cid = 1 if category == "carro" else 0
        lines = prelabeler.predict_yolo_lines(crop, default_class_id=default_cid)
        if lines:
            lbl_path.write_text("\n".join(lines) + "\n", encoding="utf-8")
            extra = f" (pré-rotulado: {len(lines)} caixa(s))"
        beep(1180 if category == "carro" else 980, 65)
    else:
        beep(1180 if category == "carro" else 980, 65)

    total_cat = count_images(folder)
    print(f"[{datetime.now().strftime('%H:%M:%S')}] Salvo {category}: {img_path.name} (total {category}={total_cat}){extra}", flush=True)
    return True


def main() -> None:
    parser = argparse.ArgumentParser(description="Coletor de dataset para KORVUS-ROBRUN.onnx")
    parser.add_argument("--size", type=int, default=416, help="Tamanho do recorte central (320, 416 ou 480; padrão: 416)")
    parser.add_argument("--window", type=str, default="ROB RUN", help="Título da janela alvo")
    parser.add_argument("--window-class", type=str, default="UnityWndClass", help="Classe Win32 da janela")
    parser.add_argument("--interval", type=float, default=1.5, help="Intervalo (s) no modo burst F9")
    parser.add_argument("--prelabel", action="store_true", help="Pré-rotular positivos_pe/ e positivos_carro/ usando ONNX")
    parser.add_argument("--model", type=Path, default=None, help="Modelo ONNX opcional para --prelabel (padrão: KORVUS-ROBRUN.onnx ou KORVUS-V3.onnx)")
    parser.add_argument("--dedup-threshold", type=int, default=6, help="Distância Hamming dHash p/ ignorar duplicados no burst (-1 desliga; padrão: 6)")
    args = parser.parse_args()

    for folder in CATEGORIES.values():
        folder.mkdir(parents=True, exist_ok=True)

    prelabeler = None
    if args.prelabel:
        candidates = [args.model] if args.model else [
            REPO_ROOT / "models" / "KORVUS-ROBRUN.onnx",
            REPO_ROOT / "models" / "KORVUS-V3.onnx",
        ]
        chosen = next((p for p in candidates if p is not None and p.exists()), None)
        if chosen is not None:
            print(f"[info] Carregando pré-rotulador: {chosen}")
            prelabeler = OptionalPrelabeler(chosen)
        else:
            print("[aviso] Nenhum modelo ONNX encontrado para --prelabel; continuando sem pré-rotulagem.")

    print("====================================================")
    print(f" COLETOR KORVUS-ROBRUN ({args.size}x{args.size}) — Janela: {args.window}")
    print("====================================================")
    print("  F6  -> Capturar JOGADOR A PÉ         (positivos_pe/)")
    print("  F7  -> Capturar JOGADOR NO CARRO     (positivos_carro/)")
    print("  F8  -> Capturar HARD NEGATIVE        (negativos/: animal, estátua, carro vazio)")
    print(f"  F9  -> Ligar/Desligar Burst ({args.interval:.1f}s na última categoria escolhida, dedup dHash<={args.dedup_threshold})")
    print("  F10 -> Encerrar e mostrar resumo")
    print("====================================================")
    print_summary()

    prev_down = {k: False for k in (VK_F6, VK_F7, VK_F8, VK_F9, VK_F10)}
    recent_hashes: list[int] = []
    burst_enabled = False
    active_category = "pe"
    last_burst = 0.0

    def pressed_once(vk: int) -> bool:
        now_down = bool(user32.GetAsyncKeyState(vk) & 0x8000)
        fired = now_down and not prev_down[vk]
        prev_down[vk] = now_down
        return fired

    try:
        while True:
            if pressed_once(VK_F10):
                print("\n[info] Encerrando coletor...")
                beep(520, 120)
                break

            if pressed_once(VK_F6):
                active_category = "pe"
                save_sample("pe", args.size, args.window, args.window_class, prelabeler, recent_hashes, args.dedup_threshold, is_burst=False)

            if pressed_once(VK_F7):
                active_category = "carro"
                save_sample("carro", args.size, args.window, args.window_class, prelabeler, recent_hashes, args.dedup_threshold, is_burst=False)

            if pressed_once(VK_F8):
                active_category = "negativo"
                save_sample("negativo", args.size, args.window, args.window_class, prelabeler, recent_hashes, args.dedup_threshold, is_burst=False)

            if pressed_once(VK_F9):
                burst_enabled = not burst_enabled
                last_burst = 0.0
                state = "LIGADO" if burst_enabled else "DESLIGADO"
                print(f"[burst] {state} — categoria atual: {active_category}", flush=True)
                beep(1320 if burst_enabled else 440, 90)

            if burst_enabled and (time.time() - last_burst) >= args.interval:
                last_burst = time.time()
                save_sample(active_category, args.size, args.window, args.window_class, prelabeler, recent_hashes, args.dedup_threshold, is_burst=True)

            time.sleep(0.03)
    except KeyboardInterrupt:
        pass
    finally:
        print_summary()


if __name__ == "__main__":
    main()
