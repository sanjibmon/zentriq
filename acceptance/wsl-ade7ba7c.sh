set -e
pkill -f 'zentriq-agent --run' || true; zentriq-agent --uninstall 7N2H-R2EZ-68GS-06TB 2>&1 || true; test -e /opt/zentriq-agent/zentriq-agent && echo STILL || echo GONE