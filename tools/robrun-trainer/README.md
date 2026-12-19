# Kit de Coleta e Treino — `KORVUS-ROBRUN.onnx`

Pipeline completo para criar um modelo YOLO (`416×416`) específico do **ROB RUN**, eliminando falsos positivos em **animais/estátuas/carros vazios** e detectando **jogadores dentro de carros**.

---

## Classes do Modelo (já integradas ao `PredictionFilter` do KORVUS IA)

| ID | Classe | Uso | Comportamento no KORVUS IA |
|---:|---|---|---|
| `0` | `player` | Jogador a pé | Alvo principal (usa Y-Offset / alinhamento normal) |
| `1` | `player_car` | Cabeça/ombros dentro do carro | Alvo compacto (não é bloqueado pelo `SmartTargetFilter`, mira no centro exposto) |
| `2` | `head` | Cabeça (opcional) | Alvo compacto |
| `3` | `animal` | Animais do mapa | **Ignorado automaticamente** em `Best Confidence` |
| `4` | `statue` | Estátuas/manequins | **Ignorado automaticamente** em `Best Confidence` |

---

## Passo 1 — Coletar imagens jogando ROB RUN

Abra o **ROB RUN** e rode:

```powershell
cd tools\robrun-trainer
python coletar_dataset.py --prelabel
```

> `--prelabel` usa o `KORVUS-V3.onnx` para gerar um rascunho de caixa nas fotos de jogador a pé (economiza bastante tempo na rotulagem).

**Atalhos globais enquanto joga:**
- **`F6`** → Salva jogador **a pé** (`positivos_pe/`)
- **`F7`** → Salva jogador **dentro de carro** (`positivos_carro/`)
- **`F8`** → Salva **Hard Negative** (`negativos/`): aponte para **animais, estátuas, carros vazios, civis/props** onde hoje dá falso positivo! Já cria o `.txt` vazio automaticamente.
- **`F9`** → Liga/desliga captura automática a cada 1.5s na última categoria usada.
- **`F10`** → Encerra e mostra o balanceamento.

**Meta recomendada para um modelo muito preciso (~500–800 imagens):**
- ~40% `positivos_pe` (200–320 imgs: perto, médio, longe, dia/noite)
- ~30% `positivos_carro` (150–240 imgs: frente, lateral, traseira, vidros diferentes)
- ~30% `negativos` (150–240 imgs: animais, estátuas, carros vazios!)

---

## Passo 2 — Rotular os positivos (offline no seu PC)

```powershell
python rotular_rapido.py --somente-novas
```

- **Arrastar com botão esquerdo:** desenha a caixa.
- **Teclas `1`..`5`:** escolhe a classe (`1=player`, `2=player_car`, `3=head`, `4=animal`, `5=statue`).
- **Para jogadores no carro:** marque **apenas a cabeça/ombros visíveis no vidro** com a classe **`2` (`player_car`)** — nunca marque o carro inteiro!
- **`Z`** desfaz | **`C`** limpa todas | **`Espaço`/`D`/`Enter`** salva e avança | **`Backspace`** apaga foto ruim | **`Esc`** sai.

*(Os arquivos em `negativos/` já têm `.txt` vazio e não precisam ser rotulados — a menos que você queira marcar explicitamente `4=animal` ou `5=statue`.)*

---

## Passo 3 — Preparar dataset (e ZIP para Colab)

```powershell
python preparar_dataset.py --zip
```

Valida todos os `.txt`, gera `dataset/yolo/data.yaml` (85% treino / 15% validação) e cria `dataset_robrun.zip`.

---

## Passo 4 — Treinar e exportar `KORVUS-ROBRUN.onnx`

### Opção A — Mais rápida (Google Colab com GPU T4 gratuita, ~5 min)
*Recomendado para GPUs AMD no Windows (como RX 7600, que não usa CUDA no PyTorch).*
1. Abra [colab_treino_robrun.ipynb](colab_treino_robrun.ipynb) no Google Colab com **GPU T4**.
2. Suba o `dataset_robrun.zip` e rode as células.
3. Coloque o `KORVUS-ROBRUN.onnx` baixado em `models/KORVUS-ROBRUN.onnx` (e `bin/models/` ao lado do `Korvus.exe`).

### Opção B — Treino local no PC
```powershell
pip install ultralytics onnx onnxslim
python treinar_robrun.py
```
Ao terminar, o script valida o ONNX automaticamente e já copia `KORVUS-ROBRUN.onnx` para `models/` e para a pasta `Release/bin/models/`.
