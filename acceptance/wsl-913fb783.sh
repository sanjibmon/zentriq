set -e
pkill -f 'zentriq-agent --run' || true; zentriq-agent --uninstall EQ39-TTAA-4ZNS-Q0E0 2>&1 || true; test -e /opt/zentriq-agent/zentriq-agent && echo STILL || echo GONE