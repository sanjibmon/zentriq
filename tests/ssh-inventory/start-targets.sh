#!/usr/bin/env bash
# Build 175: SSH servers for the live agentless Linux inventory tests (Release175SshLiveTests).
#   runner      the CI runner itself (Ubuntu, systemd: services, unit files, timers; sudo -n for the DMI serial/UUID)
#   debian12    debian:12 container            (dpkg)
#   rocky9      rockylinux:9 container         (rpm, install times)
#   alma9       almalinux:9 container          (rpm)
#   leap15      opensuse/leap:15.6 container   (rpm, zypper)
# A random throw-away account password is made per run (masked in the log); nothing is stored in the repository.
# Writes ZENTRIQ_TEST_SSH, ZENTRIQ_TEST_SSH_USER and ZENTRIQ_TEST_SSH_PASS to $GITHUB_ENV for the reachable targets.
set -u
log="${1:-ssh-targets.log}"
user=zqscan
pw="Zq$(openssl rand -hex 12)!"
echo "::add-mask::$pw"
targets=()

# The runner's own sshd.
{
  sudo apt-get install -y -qq openssh-server >/dev/null 2>&1 || true
  id "$user" >/dev/null 2>&1 || sudo useradd -m -s /bin/bash "$user"
  echo "$user:$pw" | sudo chpasswd
  printf 'PasswordAuthentication yes\nKbdInteractiveAuthentication no\nUsePAM yes\n' | sudo tee /etc/ssh/sshd_config.d/00-zentriq-ci.conf >/dev/null
  # Least privilege: the scan account may run exactly the read-only DMI command with sudo, nothing else.
  printf '%s ALL=(root) NOPASSWD: /usr/bin/cat /sys/class/dmi/id/product_serial, /usr/bin/cat /sys/class/dmi/id/product_uuid\n' "$user" | sudo tee /etc/sudoers.d/zentriq-ci >/dev/null
  sudo chmod 0440 /etc/sudoers.d/zentriq-ci
  echo '17 3 * * * root /bin/true' | sudo tee /etc/cron.d/zq-check >/dev/null
  sudo systemctl restart ssh 2>/dev/null || sudo systemctl restart sshd 2>/dev/null || sudo service ssh restart
} >>"$log" 2>&1
if timeout 3 bash -c 'exec 3<>/dev/tcp/127.0.0.1/22' 2>/dev/null; then targets+=("runner=127.0.0.1:22"); echo "runner sshd: up" | tee -a "$log"; else echo "runner sshd: not reachable" | tee -a "$log"; fi

start() { # name port image install-command
  local name=$1 port=$2 image=$3 install=$4
  docker rm -f "zq-ssh-$name" >/dev/null 2>&1 || true
  docker run -d --name "zq-ssh-$name" -p "127.0.0.1:$port:22" -e ZQ_USER="$user" -e ZQ_PW="$pw" "$image" bash -c "
    set -e
    $install
    id \$ZQ_USER >/dev/null 2>&1 || useradd -m -s /bin/bash \$ZQ_USER
    echo \"\$ZQ_USER:\$ZQ_PW\" | chpasswd
    echo '17 3 * * * root /bin/true' > /etc/cron.d/zq-check
    ssh-keygen -A >/dev/null
    mkdir -p /run/sshd /var/run/sshd
    exec /usr/sbin/sshd -D -e -o PasswordAuthentication=yes -o UsePAM=no" >>"$log" 2>&1 || { echo "$name: docker run failed" >>"$log"; echo "$name: docker run failed" >&2; return; }
  echo "$name:$port"
}

pending=()
pending+=("$(start debian12 2201 debian:12 'export DEBIAN_FRONTEND=noninteractive; apt-get update -qq && apt-get install -y -qq openssh-server procps cron iproute2 >/dev/null')")
pending+=("$(start rocky9 2202 rockylinux:9 'dnf install -y -q openssh-server procps-ng cronie hostname iproute passwd >/dev/null')")
pending+=("$(start alma9 2203 almalinux:9 'dnf install -y -q openssh-server procps-ng cronie hostname iproute passwd >/dev/null')")
pending+=("$(start leap15 2204 opensuse/leap:15.6 'zypper -q -n in openssh procps cron hostname iproute2 shadow >/dev/null')")

# Wait (up to 6 minutes) for each container's sshd to send its banner.
for p in "${pending[@]}"; do
  [ -z "$p" ] && continue
  name=${p%%:*}; port=${p##*:}
  ok=no
  for _ in $(seq 1 120); do
    if banner=$(timeout 3 bash -c "exec 3<>/dev/tcp/127.0.0.1/$port; head -c 64 <&3" 2>/dev/null) && [[ "$banner" == SSH-* ]]; then ok=yes; break; fi
    docker inspect -f '{{.State.Running}}' "zq-ssh-$name" 2>/dev/null | grep -q true || break
    sleep 3
  done
  if [ "$ok" = yes ]; then targets+=("$name=127.0.0.1:$port"); echo "$name sshd: up ($banner)" | tee -a "$log"
  else echo "$name sshd: not ready" | tee -a "$log"; docker logs "zq-ssh-$name" 2>&1 | tail -15 >>"$log"; fi
done

if [ ${#targets[@]} -gt 0 ]; then
  joined=$(IFS=,; echo "${targets[*]}")
  { echo "ZENTRIQ_TEST_SSH_REPORT=$PWD/ssh-inventory.md"; echo "ZENTRIQ_TEST_SSH=$joined"; echo "ZENTRIQ_TEST_SSH_USER=$user"; echo "ZENTRIQ_TEST_SSH_PASS=$pw"; } >> "${GITHUB_ENV:-/dev/null}"
  echo "SSH targets: $joined" | tee -a "$log"
fi
