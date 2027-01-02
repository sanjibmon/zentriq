set -e
curl -fsSLk --pinnedpubkey 'sha256//YXvW+LEitWvFccUtgGsQJNjIoJNgOD8hq3QJFUofCYQ=' https://localhost:8444/api/agent/v1/linux/install.sh | sudo sh -s -- --server https://localhost:8444 --code TFTDF-FMCVY-Q1PWB-AZMV8 --checkin 2 --inventory 30 --pin 'YXvW+LEitWvFccUtgGsQJNjIoJNgOD8hq3QJFUofCYQ='
zentriq-agent --identify
zentriq-agent --status || true