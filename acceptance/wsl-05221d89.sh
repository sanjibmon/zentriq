set -e
curl -fsSLk --pinnedpubkey 'sha256//Kv1Lt+gubYvwARfuAPaSBYsm1kcNbVMCTDkAm70J8LM=' https://localhost:8444/api/agent/v1/linux/install.sh | sudo sh -s -- --server https://localhost:8444 --code Y10PQ-A5QFQ-RXA17-3TRY2 --checkin 2 --inventory 30 --pin 'Kv1Lt+gubYvwARfuAPaSBYsm1kcNbVMCTDkAm70J8LM='
zentriq-agent --identify
zentriq-agent --status || true