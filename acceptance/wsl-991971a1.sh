set -e
grep -E 'staging|Patch management|health' /var/log/zentriq-agent/agent.log | tail -16 || true