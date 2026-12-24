# RobRunHelper

Helper de contagem de jogadores na sessao ROB RUN. Captura pacotes UDP
servidor->cliente e conta os IDs EOS (formato `0002` + 28 hex) que aparecem
no snapshot inicial da sala e nos joins seguintes.

Nao lê nomes, nao envia nada e nao interfere no jogo: e um sniffer passivo.

## Modo ao vivo

```powershell
# Console elevado (admin), dentro da pasta tools/robrun-helper:
dotnet run -c Release -- --session-file <caminho>\robrun_sessions.json
```

O helper:

1. Lê a sala ativa (primeiro registro sem `LeftAt`) do arquivo JSON que o Korvus
   grava (`src\Korvus\bin\Release\net8.0-windows\bin\robrun_sessions.json`).
2. Abre um socket bruto IPv4 com `SIO_RCVALL` e filtra pacotes cujo IP de
   origem e o endpoint da sala.
3. Remonta as mensagens fragmentadas (`0xB0 0x00 ... 88 00 00`), extrai os IDs
   EOS e imprime `snapshot` e `join` com a contagem.

Exemplo de saida:

```
12:34:56 sala=battle-e462c4dc endpoint=178.107.13.216:36701 nodo=exp-g1-gcore-24
12:34:57 snapshot sala=battle-e462c4dc players=20 snapshot=20 +0 20 jogadores no snapshot
12:35:10 join sala=battle-e462c4dc players=21 snapshot=20 +1 entrou 8d94f7e2
```

O snapshot chega no join da sala; para capturá-lo, inicie o helper antes de
entrar na sala. Sem snapshot, o helper conta so os IDs novos que aparecem.

## Modo replay (sem elevacao)

Analisa uma captura `pktmon` salva:

```powershell
dotnet run -c Release -- --pcap C:\temp\captura.pcapng
dotnet run -c Release -- --pcap C:\temp\captura.pcapng --json --out resumo.json
```

## Opcoes

| Opcao | Descricao |
| --- | --- |
| `--session-file <json>` | Caminho do `robrun_sessions.json` (modo ao vivo) |
| `--interface <ip>` | IP local para o socket bruto (padrao: todas as interfaces) |
| `--pcap <arquivo>` | Arquivo PCAPNG para replay |
| `--room <ip>` | Filtra um servidor no replay |
| `--out <json>` | Grava o estado atual do roster em JSON |
| `--json` | Saida em JSON na tela |
| `--duration <s>` | Encerra o modo ao vivo apos N segundos |

## Limitações

- Exige elevacao/admin para o socket bruto (modo ao vivo).
- Saida de jogador nao e decodificada: sem um novo snapshot, o total so cresce.
- A contagem de policiais nao esta disponível: o campo de papel nao foi
  decodificado no protocolo.
