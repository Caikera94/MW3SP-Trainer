# MW3SP Trainer

Trainer para o **singleplayer** do *Call of Duty: Modern Warfare 3* (PC, `iw5sp.exe`).
Funciona tanto na versão **32 bits** (2011) quanto na versão **64 bits** do jogo — o mesmo executável
detecta sozinho qual está aberta. Janela pequena que fica por cima do jogo, com teclas de atalho e um
bip ao ligar/desligar cada opção.

> ⚠️ Use **somente no singleplayer**. Alterar a memória do jogo no multiplayer pode resultar em ban.

## Download

Baixe o `MW3SP_Trainer.exe` pronto na página de **[Releases](../../releases/latest)**.
Requer Windows 64 bits com .NET Framework 4 (já incluso no Windows 10/11).

## Como usar

1. Abra o Modern Warfare 3 e entre numa missão.
2. Abra o `MW3SP_Trainer.exe`. Em alguns segundos ele mostra
   *"Conectado ao iw5sp.exe 64 bits (11/11 dvars)"* (ou 32 bits).
3. Ligue/desligue as opções pelas teclas abaixo (funcionam com o jogo em foco) ou clicando na janela.

| Tecla | Opção | O que faz |
|---|---|---|
| F5 | Vida infinita | Zera o dano recebido; no 64 bits também trava a vida no máximo e desliga o dano de queda |
| F6 | Munição e granadas infinitas | Pente, reserva, granadas e flash não diminuem |
| F7 | Sprint infinito | Corrida sem cansar |
| F8 | Sem tranco ao levar tiro | Remove o "chute" da câmera quando você é atingido (não remove o recuo da arma ao atirar) |
| F9 | Super pulo | Pulo cerca de 3,5× mais alto; no 64 bits também desliga o dano de queda |

**Dica (F6):** recarregue a arma antes de ligar. A munição é travada no maior valor visto para cada
arma — se ligar com o pente pela metade, basta recarregar uma vez.

Ao desligar uma opção (ou fechar o trainer), os valores originais do jogo são restaurados.

Se aparecer *"Falha ao abrir processo"*, execute o trainer como administrador.

## Como funciona

O trainer não usa endereços fixos:

- **Dvars pelo nome**: lê a memória do `iw5sp.exe` e localiza as variáveis internas do motor
  (`player_damageMultiplier`, `player_sprintUnlimited`, `jump_height`, ...) pelo nome, reescrevendo os
  valores a cada 100 ms. A estrutura do dvar muda entre as versões (32 bits: valor em `+0xC`;
  64 bits: ponteiros de 8 bytes e valor em `+0x10`) e o trainer trata as duas.
- **Munição (F6)**: o MW3 não tem `player_sustainAmmo`. O trainer procura as tabelas de munição do
  estado do jogador (15 entradas `{tipo, reserva}` seguidas de 15 `{tipo, pente, pente_esq}`) — há
  várias cópias na memória — e trava pente e reserva no maior valor visto. No 64 bits os IDs de pente e
  de reserva de uma mesma arma são diferentes; a tabela é reconhecida por ter os slots ocupados no
  início e o fim vazio.
- **Vida (F5, 64 bits)**: a vida fica no estado do jogador, logo antes da tabela de munição; o trainer
  a mantém no máximo, cobrindo os instantes em que o script de dificuldade reajusta o multiplicador
  de dano.
- **Dano de queda (F5/F9, 64 bits)**: troca 1 byte no cálculo de dano de queda (`jae` → `jmp`) e
  restaura ao desligar. Só mexe se encontrar exatamente o padrão de código esperado.

## Compilar a partir do código

Não precisa de Visual Studio: o compilador C# já vem com o Windows.

```bat
build.cmd
```

Isso gera o `MW3SP_Trainer.exe` (AnyCPU — roda como 64 bits no Windows 64 bits, o que é necessário para
acessar o jogo de 64 bits) com o ícone `mw3.ico`.

## Licença

Código distribuído sob a licença [MIT](LICENSE).

## Aviso

Projeto não oficial, sem relação com a Activision, a Infinity Ward ou a Sledgehammer Games.
*Call of Duty* é marca registrada da Activision Publishing, Inc.
