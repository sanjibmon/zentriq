set -e
curl -fsSLk --pinnedpubkey 'sha256//xI+9DgvtUVFYpwN8COeFoIruNiezEJp7/rdpD14047I=' https://localhost:8444/api/agent/v1/linux/install.sh | sudo sh -s -- --server https://localhost:8444 --code QG3MM-3JQYV-5Z9XP-BFJDN --checkin 2 --inventory 30 --pin 'xI+9DgvtUVFYpwN8COeFoIruNiezEJp7/rdpD14047I='
zentriq-agent --identify
zentriq-agent --status || true