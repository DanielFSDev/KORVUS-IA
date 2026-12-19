# KORVUS IA

Assistente de mira com inteligência artificial para jogos FPS. Desenvolvido em C# com .NET 8, usa modelos YOLO (`.onnx`) com DirectML para detectar inimigos em tempo real e estabilizar a mira automaticamente.

- **Responsável / Mantenedor:** [DanielFSDev](https://github.com/DanielFSDev/KORVUS-IA)

> **Aviso:** o uso deste tipo de ferramenta pode violar os termos de serviço de jogos e resultar em banimento. Use por sua conta e risco.

---

## Como Funciona

1. **Captura de Tela** — captura a tela do jogo via DirectX 11 (DXGI) direto da GPU, sem impacto perceptível no FPS.
2. **Detecção por IA** — a imagem capturada é processada pelo modelo YOLOv8 usando ONNX Runtime com aceleração DirectML na GPU.
3. **Mapeamento de Coordenadas** — as coordenadas detectadas são convertidas para a resolução real do monitor usando escala proporcional.
4. **Suavização de Mira (EMA)** — opcional (desativada por padrão); quando ativada, aplica Média Móvel Exponencial para suavizar movimentos do mouse e reduzir tremores.
5. **Ajuste Independente de FPS** — ajusta a velocidade do mouse com decaimento exponencial para manter comportamento consistente em diferentes taxas de quadros.
6. **Zona Morta** — quando a mira já está a menos de 6 pixels do alvo, o movimento para, evitando micro-tremores.
7. **Trava de Alvo** — se o inimigo some por menos de 160ms, o sistema mantém a posição prevista e não pula para outro alvo.

---

## Funciona em Qualquer Jogo FPS

O KORVUS opera por captura de tela e movimentação de mouse — não injeta código, não lê memória e não depende de um jogo específico. Funciona em jogos FPS que rodem no Windows, como:

- Counter-Strike 2
- Valorant
- Apex Legends
- Fortnite
- Call of Duty (Warzone, MW, BO6)
- Rainbow Six Siege
- Overwatch 2
- PUBG
- Battlefield
- Outros títulos FPS

---

## Tecnologias

| Tecnologia | Uso |
|---|---|
| C# / .NET 8.0 | Linguagem principal |
| WPF | Interface gráfica |
| DirectX 11 (Vortice DXGI) | Captura de tela de baixa latência |
| ONNX Runtime + DirectML | Inferência YOLOv8 acelerada na GPU |
| YOLOv8 | Detecção de objetos |
| Material Design | Tema visual |

---

## Requisitos

### Para compilar
- Windows 10/11 (64-bit)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

### Para executar
- Windows 10/11 (64-bit)
- GPU compatível com DirectX 11 ou superior
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) (x64)
- Qualquer mouse compatível com Windows (USB, sem fio ou Bluetooth); não exige mouse Redragon nem software/driver proprietário

---

## Métodos de Movimento do Mouse

| Método | Requisitos |
|---|---|
| **Redragon (SendInput)** — padrão | Qualquer mouse compatível com Windows (USB, sem fio ou Bluetooth). Usa a API `SendInput` do Windows; não exige marca Redragon, driver ou software extra. |
| **Arduino** | Arduino Leonardo, Micro ou Pro Micro com firmware compatível e Cabo USB. |

O modo **Redragon (SendInput)** envia movimento relativo e cliques esquerdos pelo Windows. Alguns jogos ou anti-cheats podem bloquear ou ignorar entrada sintética.

- **Fallback automático:** valores desconhecidos ou legados (como `LG HUB`, desativado na interface) são normalizados para **Redragon (SendInput)**, e falhas na seleção ou em tempo de execução no **Arduino** degradam automaticamente para **Redragon (SendInput)**.
- **Aceleração do ponteiro:** movimentos relativos via `SendInput` (`MOUSEEVENTF_MOVE`) sofrem influência da velocidade do ponteiro do Windows e da opção *"Aprimorar precisão do ponteiro"* em jogos que não usam Raw Input. Para ganho consistente, recomenda-se manter a velocidade do ponteiro em **6/11 (10)** e desativar *"Aprimorar precisão do ponteiro"*.

---

## Compilar e executar

```bash
git clone https://github.com/DanielFSDev/KORVUS-IA.git
cd KORVUS-IA
dotnet build Korvus.sln -c Release
```

O build copia automaticamente os modelos de `models/` para a pasta `bin/models` ao lado do executável.

Executável gerado:

```text
src/Korvus/bin/Release/net8.0-windows/Korvus.exe
```

Se preferir, os modelos também podem ser copiados manualmente para:

```text
src/Korvus/bin/Release/net8.0-windows/bin/models/
```

### Pacotes NuGet (restaurados automaticamente)

- Microsoft.ML.OnnxRuntime.DirectML 1.24.4
- Vortice.Direct3D11 / Vortice.DXGI 3.8.2
- MaterialDesignThemes 5.3.0
- Newtonsoft.Json 13.0.4
- MouseKeyHook 5.7.1
- Costura.Fody 6.0.0

---

## Estrutura do Projeto

```text
KORVUS-IA/
├── Korvus.sln                       # Solution
├── .editorconfig                    # Estilo de código
├── .gitignore                       # Build outputs e arquivos privados
├── models/
│   ├── KORVUS-V3.onnx               # Modelo YOLOv8 v3
│   └── KORVUS-V4.onnx               # Modelo YOLOv8 v4
├── src/
│   └── Korvus/
│       ├── AILogic/                 # Motor de IA, captura, predição
│       ├── InputLogic/              # Movimentação do mouse, EMA, zona morta
│       ├── MouseMovementLibraries/  # Suporte Redragon/SendInput, Arduino, G HUB
│       ├── UILibrary/               # Componentes visuais customizados
│       ├── UISections/              # Telas do app
│       ├── Visuality/               # Overlays, FOV, color picker
│       ├── Class/                   # Configurações, dicionários, animações
│       ├── Graphics/                # Ícones e fontes
│       ├── Theme/                   # Tema Material Design
│       └── Korvus.csproj            # Projeto C#
└── README.md
```

---

## Configurações Principais

| Parâmetro | Padrão | Descrição |
|---|---|---|
| EMA Smoothening | Desativado (`false`), fator `0.5` | Suavização EMA opcional (0 = mais lento, 1 = direto) |
| Sensitivity | `35` | Sensibilidade do movimento |
| Dead Zone | `6px` | Raio mínimo para parar de mover |
| Y Offset | `0px` | Correção vertical da mira (valores negativos miram mais alto) |
| Target Lock | `160ms` | Tempo de tolerância para trava de alvo |

---

## Recursos e Segurança

- Estrutura organizada em `src/Korvus` com solution na raiz (`Korvus.sln`), sem binários ou DLLs de framework versionados no repositório.
- Modelos ONNX (`KORVUS-V3.onnx` e `KORVUS-V4.onnx`) incluídos em `models/` e copiados automaticamente para `bin/models` no build.
- Operação 100% offline durante o uso normal, com modelos locais carregados diretamente de `bin/models`.
- Modo padrão **Redragon (SendInput)** com normalização de configurações inválidas, fallback automático em seleção/runtime, proteção contra botão preso e filtragem de eventos injetados (`LLMHF_INJECTED`) nos hooks globais.
- Modo **LG HUB** desativado na interface para evitar desativar a Integridade de Memória do Windows.
- Downloader do Logitech G HUB restrito a domínios HTTPS oficiais da Logitech com revalidação de redirects, verificação de integridade **SHA-256**, diretório privado por download e bloqueio de escrita contra TOCTOU; instalador executado diretamente, sem `cmd.exe`.
- Cliente GitHub com timeout, validação/escape de `owner`/`repo`, allowlist de URLs da API e revalidação de redirects.

---

## Autoria e Licença

- **Mantenedor:** [DanielFSDev](https://github.com/DanielFSDev)

O uso, a modificação e a distribuição são livres para fins de estudo e uso pessoal. A venda deste produto não é permitida sem autorização prévia.
