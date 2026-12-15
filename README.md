# NEXUS AI

IA pessoal 100% local para Windows (sem rede, sem telemetria). **v0.2**: núcleo C#/.NET 8 + interface WPF.

- Instalar / compilar: `docs/MANUAL_INSTALACAO.md` · Usar: `docs/MANUAL_USO.md` · Arquitetura: `docs/ARQUITETURA.md`
- O `.exe`, o instalador e o portátil são gerados pelo GitHub Actions (`.github/workflows/build.yml`).
- `python-core/` é o protótipo original (24 testes validados em Linux).

> Estado honesto: o código C# foi escrito **sem compilador disponível no ambiente de criação**. O primeiro build no
> GitHub Actions pode revelar erros de compilação; corrija-os (ou me envie o log) antes de considerar a versão estável.

---
# NEXUS AI — núcleo local (v0.1)

IA pessoal 100% local: memória, aprendizado por demonstração, segurança e automação supervisionada.
Sem rede, sem telemetria, sem APIs externas. Python 3.9+ (somente biblioteca padrão).

## Uso
    cd python-core && python -m unittest discover -s tests        # roda os testes
    cd python-core && python -m nexus stats                        # métricas reais
    cd python-core && python -m nexus allow excel --automate       # permite o app
    cd python-core && python -m nexus mode LEARNER                 # OBSERVER | LEARNER | ASSISTANT | SUPERVISED
    cd python-core && python -m nexus teach organizar '[{"app":"excel","action":"open","target":"planilha"}]'
    cd python-core && python -m nexus routines / approve organizar / audit
    cd python-core && python -m nexus remember long_term "texto" / search "consulta" / forget "consulta" / export arq.json

## Como aprende (e o que NÃO faz)
- Memória: guarda fatos (curta, longa, episódica, semântica). Não treina nada.
- Rotinas: 3+ demonstrações idênticas viram rotina candidata; só roda após aprovação explícita.
  Se o padrão muda, a aprovação é revogada.
- Previsão: contagem de sequências (ordem 2→1), confiança = acertos/(evidência+1). A precisão
  só existe depois de previsões serem confirmadas/negadas; sem dados, é `None`.
- Classificador de comandos: Naive Bayes incremental, com acurácia prequential medida.
- Parâmetros de LLM: NÃO são treinados. O LLM (llama.cpp) é módulo opcional da fase seguinte.

## Segurança
Modos: Observador (só observa) < Aprendiz < Assistente < Automação supervisionada.
Observação só após `start_observation`; pausa e parada de emergência imediatas; apps excluídos e
janelas sensíveis ignorados; CPF/cartão/senha/tokens redigidos; texto da tela é dado (nunca altera
permissões); ações destrutivas/financeiras/mensagens exigem confirmação; trilha de auditoria
encadeada por hash (detecta adulteração).

## Validado (testes automatizados, Linux) × Pendente (precisa do Windows)
Validado: memória, aprendizado, previsão, métricas, permissões, modos, parada de emergência,
redação, auditoria, persistência. Pendente: interface WPF, UI Automation, OCR, captura de tela,
voz (Vosk/Piper), llama.cpp, atalho global, instalador/.exe, medição de RAM no Ryzen alvo.
