# KORVUS IA

Projeto de estudo e aprendizado em visão computacional e inferência em tempo real com C# e .NET 8. Utiliza modelos YOLO (`.onnx`) com ONNX Runtime e DirectML para experimentar captura de tela via DirectX 11 (DXGI), detecção de objetos em baixa latência e controle de movimento/suavização.

- **Responsável / Mantenedor:** [DanielFSDev](https://github.com/DanielFSDev/KORVUS-IA)

> **Aviso de Finalidade Educacional e Ambiente Autorizado:** este projeto foi desenvolvido **exclusivamente para fins de estudo, pesquisa e aprendizado** em visão computacional, ONNX Runtime, DirectX e WPF. Ele é utilizado **apenas em um ambiente de teste controlado e com permissão explícita**. Não é destinado ao uso em jogos online ou ambientes sem autorização.

---

## Como Funciona

1. **Captura de Tela** — captura quadros de um ambiente de teste via DirectX 11 (DXGI) direto da GPU, com baixa sobrecarga.
2. **Detecção por IA** — a imagem capturada é processada por modelos YOLOv8 usando ONNX Runtime com aceleração DirectML na GPU.
3. **Mapeamento de Coordenadas** — as coordenadas detectadas são convertidas para a resolução real do monitor usando escala proporcional.
4. **Suavização de Movimento (EMA)** — opcional (desativada por padrão); quando ativada, aplica Média Móvel Exponencial para suavizar deslocamentos e reduzir tremores.
5. **Ajuste Independente de FPS** — ajusta a resposta do movimento com decaimento exponencial para manter comportamento consistente em diferentes taxas de quadros.
6. **Zona Morta** — quando o ponto de referência já está a menos de 6 pixels do alvo, o movimento para, evitando micro-oscilações.
7. **Estabilização de Alvo** — se a detecção oscila por menos de 160ms, o rastreamento mantém a referência prevista para evitar saltos bruscos.

---

## Escopo e Ambiente de Teste

O KORVUS opera apenas por captura de tela e simulação de entrada em nível de usuário — não injeta código, não lê memória de outros processos e não modifica binários de terceiros.

O foco deste repositório é o aprendizado prático de:

- Captura de tela de baixa latência no Windows (DXGI Desktop Duplication e fallback GDI+)
- Inferência ONNX com aceleração por GPU (DirectML) e pré-processamento em memória
- Filtros temporais, suavização exponencial (EMA), filtro de Kalman e estabilização de rastreamento
- Arquitetura de interface desktop em WPF (.NET 8) e testes automatizados com xUnit

Todos os experimentos e validações são conduzidos **somente em ambientes de teste autorizados e com permissão**.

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

O modo **Redragon (SendInput)** envia movimento relativo e cliques esquerdos pela API padrão do Windows no ambiente de teste.

- **Fallback automático:** valores desconhecidos ou legados (como `LG HUB`, desativado na interface) são normalizados para **Redragon (SendInput)**, e falhas na seleção ou em tempo de execução no **Arduino** degradam automaticamente para **Redragon (SendInput)**.
- **Aceleração do ponteiro:** movimentos relativos via `SendInput` (`MOUSEEVENTF_MOVE`) sofrem influência da velocidade do ponteiro do Windows e da opção *"Aprimorar precisão do ponteiro"* em aplicações que não usam Raw Input. Para ganho consistente nos testes, recomenda-se manter a velocidade do ponteiro em **6/11 (10)** e desativar *"Aprimorar precisão do ponteiro"*.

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

## Autoria e Uso

- **Mantenedor:** [DanielFSDev](https://github.com/DanielFSDev)

Este repositório é mantido exclusivamente para fins de estudo, aprendizado técnico e experimentação em ambientes de teste controlados e autorizados. A venda deste projeto não é permitida sem autorização prévia.
