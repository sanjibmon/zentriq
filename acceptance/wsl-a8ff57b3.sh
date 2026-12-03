set -e
if [ -f /tmp/zqrepo.pid ]; then kill "$(cat /tmp/zqrepo.pid)" 2>/dev/null || true; rm -f /tmp/zqrepo.pid; fi
rm -f /etc/apt/sources.list.d/zq-ci.list
if [ -f /tmp/zq-apt-saved/sources.list ]; then mv /tmp/zq-apt-saved/sources.list /etc/apt/sources.list; fi
for x in /tmp/zq-apt-saved/*; do if [ -f "$x" ]; then mv "$x" /etc/apt/sources.list.d/; fi; done
dpkg -r zq-ci-staged >/dev/null 2>&1 || true