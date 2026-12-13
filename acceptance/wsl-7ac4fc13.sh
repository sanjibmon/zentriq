set -e
curl -fsSLk --pinnedpubkey 'sha256//P8oaB09IEu5Chi0wp3G4lDfq+qn8C0z1pVR96RcJ6Mc=' https://localhost:8444/api/agent/v1/linux/install.sh | sudo sh -s -- --server https://localhost:8444 --code 282CG-EAC1Q-YW4VH-GKTGN --checkin 2 --inventory 30 --pin 'P8oaB09IEu5Chi0wp3G4lDfq+qn8C0z1pVR96RcJ6Mc='
zentriq-agent --identify
zentriq-agent --status || true