set -e
pkill -f 'zentriq-agent --run' || true; zentriq-agent --uninstall 7B1M-G7GR-DW98-ZCNH 2>&1 || true; test -e /opt/zentriq-agent/zentriq-agent && echo STILL || echo GONE