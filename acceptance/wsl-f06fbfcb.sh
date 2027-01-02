set -e
mkdir -p /srv/zqrepo /tmp/zqs1/DEBIAN /tmp/zqs2/DEBIAN /tmp/zq-apt-saved /tmp/zqs1/usr/share/zq-ci-staged /tmp/zqs2/usr/share/zq-ci-staged
printf 'Package: zq-ci-staged\nVersion: 1.0\nArchitecture: all\nMaintainer: Zentriq CI <ci@example.com>\nDescription: Zentriq CI staging test package\n' > /tmp/zqs1/DEBIAN/control
printf 'Package: zq-ci-staged\nVersion: 1.1\nArchitecture: all\nMaintainer: Zentriq CI <ci@example.com>\nDescription: Zentriq CI staging test package\n' > /tmp/zqs2/DEBIAN/control
echo 1.0 > /tmp/zqs1/usr/share/zq-ci-staged/version
echo 1.1 > /tmp/zqs2/usr/share/zq-ci-staged/version
dpkg-deb --build /tmp/zqs1 /tmp/zq-ci-staged_1.0_all.deb >/dev/null
dpkg-deb --build /tmp/zqs2 /srv/zqrepo/zq-ci-staged_1.1_all.deb >/dev/null
dpkg -i /tmp/zq-ci-staged_1.0_all.deb >/dev/null
cd /srv/zqrepo
f=zq-ci-staged_1.1_all.deb
printf 'Package: zq-ci-staged\nVersion: 1.1\nArchitecture: all\nMaintainer: Zentriq CI <ci@example.com>\nFilename: %s\nSize: %s\nSHA256: %s\nDescription: Zentriq CI staging test package\n\n' "$f" "$(stat -c %s $f)" "$(sha256sum $f | cut -d' ' -f1)" > Packages
if [ -f /etc/apt/sources.list ]; then mv /etc/apt/sources.list /tmp/zq-apt-saved/; fi
for x in /etc/apt/sources.list.d/*; do if [ -f "$x" ]; then mv "$x" /tmp/zq-apt-saved/; fi; done
echo 'deb [trusted=yes] http://127.0.0.1:8099/ ./' > /etc/apt/sources.list.d/zq-ci.list
setsid nohup python3 -m http.server 8099 --bind 127.0.0.1 --directory /srv/zqrepo >/tmp/zqrepo.log 2>&1 < /dev/null &
echo $! > /tmp/zqrepo.pid
sleep 2
apt-get update -q >/dev/null 2>&1
apt list --upgradable 2>/dev/null | grep -q 'zq-ci-staged'