# NEXUS AI — Documentação técnica (v1.0.0)

## Decisões para o hardware alvo (Ryzen 5 PRO 3400GE, 8 GB, Vega 11, SSD com ~5 GB livres)
| Necessidade | Escolha | Por quê |
|---|---|---|
| Linguagem/UI | C# .NET 8 + WPF | nativo, aceleração por GPU, sem runtime extra (exe autocontido) |
| Banco | SQLite **nativo do Windows** (`winsqlite3.dll`) via P/Invoke | zero dependências, zero MB extras |
| Busca vetorial | vetores esparsos por *hashing* (palavras + trigramas), cache em memória | ~4 ms em 5.000 memórias, sem modelo neural na RAM |
| OCR | `Windows.Media.Ocr` | já vem no Windows, offline, sem RAM extra |
| Elementos de UI e automação | Windows UI Automation | lê botões/menus/campos e executa sem simular mouse |
| Voz | System.Speech (SAPI) | offline, sem modelos baixados |
| LLM | llama.cpp (`llama-server`, só 127.0.0.1), opcional, carregado sob demanda | não pesa quando não usado; RAM verificada antes |
| Criptografia | AES-256-GCM, chave protegida por DPAPI | só a conta do usuário abre |

OpenCV e ONNX Runtime foram avaliados e **não** incluídos: aumentariam o executável em centenas de MB e a RAM,
sem ganho para as tarefas implementadas (detecção de mudança usa assinatura de luminância 32×24; leitura de interface usa UI Automation).

## Arquitetura
```
src/Nexus.Core   (net8.0, sem pacotes NuGet, testado em Linux e Windows)
  Data/        Sqlite (P/Invoke), Database (lock, transações, settings, contadores), Schema, Cipher (AES-GCM)
  Text/        TextUtil (normalização pt-BR, stopwords), Embedding (SparseVector)
  Memory/      MemoryStore: curto/longo prazo, episódica, semântica; busca; correção; consolidação; exportação
  Learning/    RoutineLearner (demonstrações→rotinas, erros), PatternMiner, HabitModel (hábitos, previsão prequential),
               NaiveBayes (comandos), Learner (previsão de passos, feedback, métricas)
  Security/    Redactor (dados sensíveis, injeção), Guard (modos, permissões, pastas, parada), Audit (cadeia SHA-256)
  Vision/      Frame, FrameSignature, AdaptiveScheduler, ScreenMemory (telas conhecidas)
  Automation/  Step, IExecutor, CompositeExecutor, FileExecutor (organizar, criar documento, ordenar CSV)
  Assistant/   Brain (conversa pt-BR: regras + classificador + memórias + LLM opcional)
  Llm/         LlamaServerModel (processo local, descarregamento ocioso, checagem de RAM)
  Persona/     Personality
  Resources/   ResourceGovernor (CPU/RAM reais, modo econômico, limite de CPU e de armazenamento)
  Platform/    Win32 (janela ativa, captura de janela via PrintWindow, RAM), DPAPI, inicialização com o Windows
  NexusEngine  orquestra tudo

src/Nexus.App    (net8.0-windows10.0.19041.0, WPF)
  Services/    ObservationService (laço adaptativo), OcrService, UiaInspector/UiaExecutor/DemoRecorder, VoiceService, SelfTest
  MainWindow   12 páginas, núcleo holográfico animado, faixa de estado permanente, atalho global Ctrl+Alt+F12

tests/Nexus.Tests  55 testes automatizados (executor próprio, sem pacotes)
```

## Fluxo de observação
`ObservationService` (thread de fundo) → se `Guard.CaptureActive` e app autorizado e título não sensível →
captura **só a janela ativa** → assinatura visual → se mudou: OCR + elementos UI → `NexusEngine.ProcessObservation`:
redação de dados sensíveis, detecção de texto de "injeção" (marcado e tratado só como dado), registro de atividade
(hábitos), `ScreenMemory` (tela nova/conhecida), memória curta + episódica (apenas para telas novas), auditoria.
O intervalo se adapta à mudança da tela, ao limite de CPU e ao modo econômico.

## Aprendizado: o que é treinado e o que não é
1. **Memória** (fatos): guardada e recuperada por similaridade. Não é treino.
2. **Modelos estatísticos treinados incrementalmente**: Naive Bayes de comandos; cadeias de Markov de passos e de apps;
   estatística de hábitos por horário; rotinas por consenso de demonstrações; confiabilidade de rotinas por execuções reais.
3. **Parâmetros do LLM**: **nunca** são alterados. O LLM só recebe memórias relevantes como contexto.

Métricas são calculadas de eventos reais (nenhum número aleatório): acerto prequential do classificador e das previsões de
atividade (prevê antes de ver), acerto das previsões de passos confirmadas, taxa de sucesso das rotinas, correções e feedback.

## Segurança
- Guard é a única porta para permissões; nenhuma API aceita texto da tela. A conversa recusa pedidos de mudar modo/permissão.
- Rotina executa só se: modo 4, aprovada, app com "automatizar" (ou pasta permitida), sem parada; ações sensíveis pedem
  confirmação; ações proibidas nunca executam. Mudança no padrão aprendido revoga a aprovação; 2 falhas seguidas também.
- `IsPathAllowed` resolve o caminho completo (bloqueia `..` e pastas "irmãs").
- Auditoria encadeada por SHA-256; "Esquecer tudo" apaga os dados aprendidos e mantém o registro da exclusão.

## Testes e validação
| Onde | O quê |
|---|---|
| Linux (ambiente de desenvolvimento) | 55 testes do núcleo — todos passando |
| Windows (GitHub Actions, a cada envio) | os mesmos 55 testes com o SQLite do Windows; compilação da interface; `NexusAI.exe --autoteste` (DPAPI, SQLite nativo, motor, conversa, auditoria, RAM < 300 MB, e — como aviso — captura, UI Automation, OCR, vozes, reconhecedores) |
| Só no seu PC | aparência e fluidez da interface, gravação de demonstrações com UI Automation em apps reais, OCR em português, voz, llama.cpp, consumo real de RAM no Ryzen |

Metas de desempenho medidas nos testes: RAM em repouso < 300 MB (~160 MB medidos com 5.000 memórias);
observação simulada de 300 quadros 1080p < 1 GB (~160 MB medidos); busca em 5.000 memórias < 500 ms (~4 ms medidos).

## Limitações conhecidas
- Gravação de demonstrações depende de os apps exporem UI Automation (Office, apps Win32/WPF/UWP: sim; alguns jogos e apps
  com interface desenhada à mão: não). Ações não suportadas são recusadas, nunca simuladas.
- Reconhecimento de fala offline em português depende de reconhecedor SAPI instalado (raro). Vosk pode ser adicionado como módulo futuro.
- Sem avatar 3D: o "avatar" é o núcleo holográfico animado (WPF vetorial, 30 fps, desligado no modo econômico).
- Executável sem assinatura digital (aviso do SmartScreen).
