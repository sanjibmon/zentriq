# AI tool detection — controlled installations (build 176)

Linux CI runner: Ollama (container, model all-minilm loaded), n8n (container), Claude Code (npm, not running), GPT4All (Python runtime, not running), LangGraph in an idle virtual environment, and LangChain in a virtual environment with a running Python process that imported it.

| Case | Signature | Expected | Observed | Result |
|---|---|---|---|---|
| Installed, not running AI application | claude-code | installed only | installed (installed=True, running=False, network=False, executing=False, agent=False), confidence 85%, version 2.1.358 | **PASS** |
| Running AI application (n8n container) | n8n | running | running (installed=True, running=True, network=True, executing=False, agent=True), confidence 95%, version — | **PASS** |
| Installed local LLM runtime (GPT4All, not running) | gpt4all | installed only | installed (installed=True, running=False, network=False, executing=False, agent=False), confidence 85%, version 2.8.2 | **PASS** |
| Running local LLM runtime (Ollama, model loaded) | ollama | running + endpoint + loaded model | execution_observed (installed=True, running=True, network=True, executing=True, agent=False), confidence 99%, version 0.40.26, models all-minilm:latest | **PASS** |
| Installed agent framework (LangGraph, idle environment) | langgraph | installed only | installed (installed=True, running=False, network=False, executing=False, agent=False), confidence 85%, version 1.3.6 | **PASS** |
| Framework used by an executing application (LangChain) | langchain | execution observed | execution_observed (installed=True, running=False, network=False, executing=True, agent=True), confidence 89%, version 1.9.8 | **PASS** |
| AI service reachable over the network | ollama, n8n | network reachable (identified by answer) | ollama 0.40.26, n8n  | **PASS** |
| Open port without an AI service (22, 8000) | — | nothing | nothing | **PASS** |

Accuracy: 8 of 8 cases.

Other detections (not set up by the test; tools and SDKs already on the runner image): none.

False positives: none. Agent instances other than the running LangChain application and n8n: none.

False negatives: none.
