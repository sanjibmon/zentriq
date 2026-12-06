set -e
pkill -f 'zentriq-agent --run' || true; zentriq-agent --uninstall 5VZW-Z1V7-CFFD-Z57H 2>&1 || true; test -e /opt/zentriq-agent/zentriq-agent && echo STILL || echo GONE