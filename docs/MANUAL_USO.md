# NEXUS AI — Manual de utilização

## 1. Primeiros passos (5 minutos)
1. **Privacidade e permissões** → em "Aplicativos autorizados", abra a lista e escolha um app aberto
   (ex.: `excel`, `winword`, `chrome`, `notepad`). Marque **observar** e clique **Autorizar**.
2. Escolha o **modo** (comece por *Aprendiz*).
3. Clique em **Iniciar observação** no topo. A faixa fica azul: "OBSERVANDO somente aplicativos autorizados".
4. Use o computador normalmente. O NEXUS registra quais apps autorizados você usa e quando, reconhece telas e lê o texto delas.
5. Converse na aba **Conversação** (digite `ajuda`).

## 2. Parar a qualquer momento
| Controle | Efeito |
|---|---|
| **Pausar** | Suspende a captura até clicar em Continuar. |
| **Encerrar observação** | Desliga a observação. |
| **PARAR TUDO** ou **Ctrl+Alt+F12** (funciona com o NEXUS em segundo plano) | Interrompe captura, automação em andamento, gravação e microfone **imediatamente**. Clique em **Retomar** para voltar. |

A faixa no topo está sempre visível: azul = observando, amarelo = pausada, vermelho = parada, cinza = desligada.
Etiquetas vermelhas/amarelas mostram quando o **microfone** está ativo ou uma **demonstração** está sendo gravada.

## 3. Os quatro modos
1. **Observador** — só observa as janelas autorizadas (hábitos, telas, texto).
2. **Aprendiz** — também aprende demonstrações e correções.
3. **Assistente** — também sugere atividades (conforme a proatividade configurada) e pede autorização.
4. **Automação supervisionada** — pode executar **somente rotinas aprovadas**, **somente** em apps com permissão de
   *automatizar* e **somente** em pastas permitidas. Apagar/mover arquivos, enviar mensagens, pagar ou instalar sempre pede confirmação.

## 4. Conversa
Comandos úteis (pode escrever do seu jeito, com ou sem acento):
- `lembre que eu tenho dentista sexta às 15h` → memória de longo prazo
- `aprenda: SLA é o prazo de atendimento` → conceito (memória semântica)
- `o que você sabe sobre dentista?` → busca por significado
- `corrija: SLA => SLA é o acordo de nível de serviço` → corrige um conhecimento
- `esqueça dentista` → pede confirmação e apaga
- `ensine: organiza meus downloads => organizar downloads` → associa frase a ação/rotina
- `rotinas`, `execute a rotina organizar downloads` (pede confirmação)
- `hábitos`, `o que devo fazer?`, `status`, `que horas são`
- `certo` / `errado` ou os botões 👍/👎 → feedback que entra nas métricas

Sem modelo de linguagem, o NEXUS responde com regras e memórias. Com um modelo local configurado,
perguntas livres vão para o modelo junto com as memórias relevantes (o modelo nunca executa ações).

**Voz:** botão 🎤 para falar (se houver reconhecedor instalado); com "palavra-chave" ativa, comece a frase com "Nexus…".
Marque "Responder em voz" para ouvir as respostas.

## 5. Ensinar uma tarefa (aprendizado por demonstração)
1. Modo **Aprendiz** ou superior, observação ligada, apps da tarefa autorizados.
2. **Central de aprendizado** → nome da tarefa → **● Gravar**.
3. Faça a tarefa: trocas de janela, cliques em botões/menus e textos digitados em campos são registrados
   (campos de senha nunca). Você pode remover passos ou adicionar manualmente (ex.: `open` com o caminho do programa).
4. **Salvar demonstração**. Repita a **mesma** sequência mais 2 vezes.
5. Com 3 demonstrações iguais a rotina aparece em **Automações**. Revise os passos e **Aprovar**.
6. No modo 4, **▶ Executar** (ou peça na conversa). Se falhar 2 vezes seguidas, a aprovação é revogada automaticamente
   e o erro vira memória — demonstre de novo.

Automação de arquivos (sem demonstração): em **Privacidade** adicione **pastas permitidas**; em **Automações** você pode
organizar por tipo (com prévia), criar documentos (.txt/.md/.csv) e ordenar planilhas CSV (gera uma cópia `_ordenado`).
Nada é apagado nem sobrescrito.

## 6. Hábitos e previsões
Depois de alguns dias, a **Central de aprendizado** mostra hábitos (ex.: "Dias úteis, por volta das 08h: outlook").
Confirme os verdadeiros. A **taxa de acerto** do Dashboard é medida de verdade: antes de cada troca de app,
o NEXUS tenta prever qual será; o acerto ou erro entra na conta. Ela melhora com as semanas de uso.

## 7. Memórias e conhecimentos
- **Memórias**: filtre por tipo, busque por significado, edite, exclua, esqueça por assunto, consolide e exporte em JSON.
  Memórias de curto prazo expiram; as consultadas 3+ vezes são promovidas para longo prazo na consolidação (a cada hora).
- **Conhecimentos**: conceitos e o classificador de comandos (frase → ação), com o acerto medido.

## 8. Personalidade
Nome da IA, seu nome, tratamento, humor, formalidade, proatividade, frequência de sugestões, objetivos e preferências.
Fica salvo entre sessões. O NEXUS é um programa e diz isso: não alega consciência nem emoções.

## 9. Configurações de desempenho
- **Modo econômico**: analisa com metade da frequência, sem OCR, sem animações.
- **Limite de CPU**: acima dele, as análises ficam mais espaçadas automaticamente.
- **Intervalo de captura**: mínimo/máximo; o intervalo cresce quando a tela não muda.
- **Limite de armazenamento**: ao atingir, o NEXUS para de guardar texto novo e só atualiza contagens.
- **Manutenção agora**: limpa expirados e temporários e compacta o banco.

## 10. Privacidade
Tudo fica no seu computador. Sem telemetria, sem envio de dados, sem execução escondida, sem iniciar sozinho
(a não ser que você ative "Iniciar com o Windows" — e mesmo assim a observação não começa sozinha).
Imagens de tela não são gravadas. CPF, CNPJ, cartões, senhas e tokens são removidos antes de gravar.
Bancos, gerenciadores de senha e janelas com "senha", "login", "paciente", "prontuário", "exame", "PIX" etc. no título são ignorados.
O texto das memórias é criptografado (AES-256, chave protegida pela sua conta do Windows).
**Histórico de atividades** mostra cada ação, com verificação de integridade (detecta adulteração).
