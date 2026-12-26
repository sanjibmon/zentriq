#!/usr/bin/env bash
# Build 176: controlled AI installations on the Linux CI runner for Release176AiLiveTests.
#   * /opt/zq-ai/agent-venv  LangChain (langchain-core) + a running Python process that imported it   → framework in use
#   * /opt/zq-ai/idle-venv   LangGraph, nothing running                                              → framework installed
#   * /opt/zq-ai/rt-venv     GPT4All Python runtime, nothing running                                  → runtime installed
#   * Claude Code (npm, global, /usr/local), not running                                             → AI application installed
#   * Ollama container with the small all-minilm model loaded                                        → runtime running, model loaded
#   * n8n container                                                                                  → AI application running, reachable
# Writes ZENTRIQ_TEST_AI and ZENTRIQ_TEST_AI_REPORT to $GITHUB_ENV when the core parts are up.
set -u
log="${1:-ai-setup.log}"
exec 3>>"$log"
say() { echo "$*" | tee -a "$log"; }
sudo mkdir -p /opt/zq-ai && sudo chown "$(id -u):$(id -g)" /opt/zq-ai
mkvenv() { python3 -m venv "$1" >&3 2>&1 || { sudo apt-get install -y -qq python3-venv >&3 2>&1; python3 -m venv "$1" >&3 2>&1; }; }
mkvenv /opt/zq-ai/agent-venv && /opt/zq-ai/agent-venv/bin/pip install -q langchain-core >&3 2>&1 && say "agent-venv: langchain-core installed"
mkvenv /opt/zq-ai/idle-venv && /opt/zq-ai/idle-venv/bin/pip install -q langgraph >&3 2>&1 && say "idle-venv: langgraph installed"
mkvenv /opt/zq-ai/rt-venv && /opt/zq-ai/rt-venv/bin/pip install -q gpt4all >&3 2>&1 && say "rt-venv: gpt4all installed"
nohup /opt/zq-ai/agent-venv/bin/python -c "import langchain_core.runnables, time; time.sleep(5400)" >/dev/null 2>&1 &
say "langchain process: pid $!"
sudo npm install -g --prefix /usr/local --no-audit --no-fund @anthropic-ai/claude-code >&3 2>&1 && say "claude-code: $(ls /usr/local/lib/node_modules/@anthropic-ai/ 2>/dev/null)"

docker rm -f zq-ollama zq-n8n >/dev/null 2>&1 || true
docker run -d --name zq-ollama -p 127.0.0.1:11434:11434 ollama/ollama >&3 2>&1 || say "ollama: docker run failed"
docker run -d --name zq-n8n -p 127.0.0.1:5678:5678 n8nio/n8n >&3 2>&1 || say "n8n: docker run failed"
ok_ollama=no
for _ in $(seq 1 90); do curl -sf -m 2 http://127.0.0.1:11434/api/version >/dev/null 2>&1 && { ok_ollama=yes; break; }; sleep 2; done
say "ollama api: $ok_ollama $(curl -s -m 2 http://127.0.0.1:11434/api/version)"
if [ "$ok_ollama" = yes ]; then
  timeout 300 docker exec zq-ollama ollama pull all-minilm >&3 2>&1 && say "ollama: all-minilm pulled"
  curl -s -m 120 http://127.0.0.1:11434/api/embed -d '{"model":"all-minilm","input":"zentriq","keep_alive":"90m"}' -o /dev/null -w 'embed %{http_code}\n' | tee -a "$log"
  say "ollama ps: $(curl -s -m 2 http://127.0.0.1:11434/api/ps | head -c 200)"
fi
ok_n8n=no
for _ in $(seq 1 90); do [ "$(curl -s -m 2 -o /dev/null -w '%{http_code}' http://127.0.0.1:5678/)" = 200 ] && { ok_n8n=yes; break; }; sleep 2; done
say "n8n: $ok_n8n $(curl -s -m 2 http://127.0.0.1:5678/ | grep -o '<title>[^<]*' | head -1)"
if [ "$ok_ollama" = yes ]; then
  { echo "ZENTRIQ_TEST_AI=1"; echo "ZENTRIQ_TEST_AI_REPORT=$PWD/ai-detection.md"; } >> "${GITHUB_ENV:-/dev/null}"
  say "AI test installations ready"
fi
