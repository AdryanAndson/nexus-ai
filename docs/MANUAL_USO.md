# Manual de uso

## Primeiros passos
1. Abra o NEXUS AI. A faixa superior mostra sempre o estado: **observação desligada**, **observando**, **pausada** ou **parada**.
2. Em **Privacidade e permissões**, escolha o modo e autorize aplicativos pelo **nome do processo** (ex.: `notepad`, `excel`).
   Nada é observado ou automatizado fora dessa lista.
3. Clique em **Iniciar observação**. Só a janela ativa (nome do programa + título) é lida, e só se o app estiver autorizado.

## Parar a qualquer momento
- **Pausar**: suspende a captura.
- **PARAR TUDO** ou **Ctrl+Alt+F12**: interrompe captura e automação imediatamente. Clique em *Retomar* para voltar.

## Modos
1. Observador — só observa. 2. Aprendiz — aprende com demonstrações. 3. Assistente — sugere. 4. Automação supervisionada — executa somente rotinas **aprovadas** e apps com permissão de automação.

## Ensinando uma rotina
1. Modo Aprendiz (ou superior), observação ligada, apps autorizados.
2. Aba **Aprendizado e automações**: dê um nome, **Gravar demonstração**, alterne entre as janelas na ordem desejada, **Finalizar gravação**.
3. Repita **3 vezes** a mesma sequência: a rotina aparece. **Aprove** para permitir execução.
4. Em modo 4, selecione e **Executar**. Ações sensíveis (apagar, enviar, pagar, instalar…) pedem confirmação.
> Limite desta versão: a gravação captura **trocas de janela** (ação `focus`). O executor sabe `open`, `focus`, `click` e `type`; ações de outro tipo são recusadas.

## Memórias e conversa
- **Memórias**: buscar por similaridade, adicionar, editar, excluir, esquecer por busca, consolidar, exportar JSON.
- **Conversa**: `lembre: texto`, `ensinar: frase => ação`, `feedback+` / `feedback-`. Não há modelo generativo nesta versão.

## Métricas
O Dashboard mostra CPU/RAM/banco medidos e taxas de acerto **reais** (ou "sem dados").
